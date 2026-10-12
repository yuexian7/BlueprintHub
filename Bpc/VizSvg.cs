using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「3D 面貌图」：把一个区的采集结果画成一张**带透视的矢量面貌图**（SVG）。
    ///
    /// 用途只有一个 —— 上传视图左边那块大图，以及那颗「和3D面貌图一样」按钮指的同一张图。
    /// 所以这个类必须住在 <c>Bpc/</c>（纯逻辑、一个游戏类型都不碰），这样 tests/t3 能离线
    /// 造一个 <see cref="CaptureModel"/> 把图直接产出来看 —— 见 README《本地怎么测》那一行。
    ///
    /// 三条口径：
    ///  · **画的是真数据**：地形起伏取 <c>TerrainDeltasCm</c>，道路取 <c>Edges</c> 的真实走向，
    ///    建筑取 <c>Objects</c> 的真实位置与（采到时的）真实占地/楼高。形状与细节刻意不追求精确
    ///    （需求原话），要的是「一眼看出这块地长什么样」。
    ///  · **种子只驱动表现层**：相机偏航、光照方向、以及**读不到真实尺寸时的视觉楼高**由 seed 决定
    ///    （换种子 ⇒ 每次长得不一样），而地形与路网本身一个字都不改 —— 变的只是怎么看它。
    ///  · **全本地、零位图**：不连任何地图服务，也没有 canvas / WebGL / Texture2D（csproj 连
    ///    ImageConversionModule 都没引用），输入只有 <see cref="CaptureModel"/> 与 seed。
    ///    写出来的每个 SVG 特性都限在 Cohtml 吃得下的那一份集合里：svg/defs/linearGradient/stop/
    ///    rect/polygon + fill/fill-opacity/stroke/stroke-width/stroke-opacity/stroke-linejoin。
    ///
    /// 画法：画家算法 + 真透视相机。世界点绕中心转偏航 θ、按俯仰 55° 压到像平面上，再**除以视深**
    /// 得到屏幕坐标（这就是「近大远小」的全部来源；节点数与正交等距版一模一样，一个都没多）。
    /// 所有图元按视深从大到小排（远的先画、近的后画）—— 透视之后遮挡顺序必须跟着改，否则近处的
    /// 地皮会盖住远处的楼，反过来也会让楼飘在山前面。
    ///
    /// 0.9.0 那一版把地形画成**体素**（一格一根柱子：顶面 + 朝相机的竖墙 + 每格一个纯色），
    /// 作者实机的评价是「像素块」。v0.10.0 换掉渲染范式（开发计划 §3.2 的 ①~⑤）：
    ///  ① 地形 = 连续网格：每格一个四边形、**四角各取该角的高程**，相邻面片共用顶点 ⇒ 斜面连续、
    ///    没有缝，侧面整层省掉（节点数因此比体素版**更低**）；明暗由面片法线与光照点乘给（Lambert），
    ///    色带按高程连续插值。
    ///  ② 建筑用真实占地/楼高（<c>CaptureObject.SizeXM/SizeZM/HeightM</c>、功能区的
    ///    <c>CaptureZoneBlock.SizeX/SizeZ</c>，单位 u=8m），**读不到就退回视觉尺寸**：这几个字段是
    ///    可选的，0 / 缺失 ⇒ 老算法；绝不能因为没填就画出一张纸、或一栋零高度的楼。
    ///  ③ 正交等距 ⇒ 真透视（相机位置 + 俯仰约 55° + 偏航四象限仍由种子挑），只改投影函数。
    ///  ④ 质感：楼顶分隔线与女儿墙、按真实占地数出来的亮窗、楼底假 AO、按视深雾化。
    ///  ⑤ 道路从 1 维 stroke 变成**贴地的带**（一条多边形：描边就是两条边、填充就是路面）。
    /// 水面见 <see cref="CollectWater"/>：游戏里没有只读的水面高度入口，只能从地形推断，所以宁可不画。
    /// </summary>
    public static class VizSvg
    {
        // ---------------- 画布 ----------------
        /// <summary>画布宽（rem）。与 .bph-up-canvas 的 845rem 一致，1:1 落屏不用缩放。</summary>
        public const int kWidth = 845;
        /// <summary>画布高（rem）。与 .bph-up-canvas 的 520rem 一致。</summary>
        public const int kHeight = 520;

        // ---------------- 相机 ----------------
        /// <summary>俯仰角（相机抬离地平面的角度，度）。计划 §3.2 ③ 点名的 55°：再平就贴地、再陡就近似俯视图。</summary>
        private const double kPitchDeg = 55.0;
        /// <summary>
        /// 相机距离 = 这个系数 × 模型半径（米）。太小会把远处的格子拉成夸张的梯形（观感像鱼眼），
        /// 太大就退化成等距（纵深没了）。3 倍是「看得出近大远小、又不晕」的那一档。
        /// </summary>
        private const double kCamDistMul = 3.0;
        /// <summary>地形落差在屏幕上的目标高度（px）：太平的地按这个略微夸张，避免画成一张平纸。</summary>
        private const double kReliefTargetPx = 46.0;
        /// <summary>夸张上限（倍）与落差上限（px）：山顶不顶出画布，也不把 3m 的缓坡拍成悬崖。</summary>
        private const double kMaxReliefGain = 3.0;
        private const double kMaxReliefPx = 170.0;
        /// <summary>光源俯角（度）：给法线明暗用的第三个轴，纯表现层。</summary>
        private const double kLightElevDeg = 50.0;

        /// <summary>
        /// 建筑的视觉高度区间（**像素**，不是米）：只有 <c>HeightM</c> 读不到时才用它。
        /// 为什么按像素给：比例尺是按真实落差反推的，平地会被放大、山地会被压小，按米给的兜底楼高
        /// 就会变成几百 px 的针（0.9.0 实拍踩过）。按像素 ⇒ 与地形夸张程度无关。
        /// </summary>
        private const double kBldMinPx = 7.0;
        private const double kBldMaxPx = 22.0;
        /// <summary>兜底地盘：屏幕上至少这么宽（0.9.0 的口径是「6~7px 宽配 7~22px 高才像房子」）。</summary>
        private const double kMinFootPx = 7.0;
        /// <summary>真实尺寸字段的合理性夹取：负数/离谱值当「没采到」处理，绝不放大成山。</summary>
        private const double kMinFootM = 1.5;
        private const double kMaxFootM = 600.0;
        private const double kMinHeightM = 1.2;
        private const double kMaxHeightM = 320.0;

        // ---------------- 数量硬闸（与 CoverSvg 同一套口径：一律先画前 N 个，别让一张图几 MB）----------------
        public const int kMaxTerrainCells = 44;      // 地形栅格每边节点数（整倍数降采样）
        public const int kMaxRoads = 900;           // 道路条数
        public const int kMaxBuildings = 2200;      // 建筑栋数
        public const int kMaxProps = 1200;          // 道具 / 树
        public const int kMaxRingPts = 200;
        public const int kMaxZoneBlocks = 700;      // 功能区占地色块
        public const int kMaxWaterBodies = 4;       // 推断出来的水体个数上限
        /// <summary>
        /// 整张图的**节点总数**闸。地形/路/楼/道具/功能区是结构层（各自有上限，必画），
        /// 亮窗 / 女儿墙 / 假 AO 是细节层：先按结构层的实际用量算出余额，余额用完就不再追加细节 ——
        /// 超限时该降采样（地形）、该少画细节（楼），而不是无限画下去。
        ///
        /// 这个数与上面那些上限是**联立**的：最坏情况 = 44×44 面片 + 1 圈区界 + 900 条路
        /// + 700 个块 + 1200 个道具 + 2200 栋楼 × 3 个省不掉的图元（两个侧面 + 顶面）≈ 10737，
        /// 所以细节层再怎么给也不会越过 11000 —— 改上面任何一条上限都要回来重算这里。
        /// </summary>
        public const int kMaxNodes = 11000;
        private const int kMaxWindowsPerBuilding = 14;
        private const int kBldBaseNodes = 3;

        // ---------------- 水面推断（§3.3：只能从地形猜，所以处处保守）----------------
        /// <summary>
        /// 这一版**不画水**（样张看完拍的板，2026-10-13）。三条理由叠在一起：
        ///  · 游戏里没有只读的水面高度（机器事实：`WaterSystem` 只给材质参数），所以每一片"水"都是按地形洼猜的；
        ///  · 猜出来的洼地盖不住一个事实：**真实的滨水地块上有楼**。样张里那片斜穿的"湖"上面站着一排排房子，
        ///     比没有水更像假图（把水盖在楼上、或把楼从水里删掉，两条都是在拿猜的当真的给玩家看）；
        ///  · 面貌图会被当成蓝图封面发到工坊，那里没有地方挂"水面为推断"这句免责。
        /// 下面四条推断参数与 <c>CollectWater</c> 整段**留着不删**：等哪天拿到真实水体（存档里的 water 组件或玩家标注），
        /// 把这一句改回 true 就能上线，不用再写一遍洪填 + 描圈。
        /// （写成 <c>static readonly</c> 而不是 <c>const</c>：const false 会让调用点变成编译期不可达代码，
        /// 编模组时冒一条 CS0162 警告 —— 本项目的口径是 0 警告 0 错误。）
        /// </summary>
        private static readonly bool kDrawWater = false;
        private const double kMinWaterSpanCm = 120.0;   // 高差不到 1.2m ⇒ 一张平纸，不许凭空造湖
        private const double kWaterBandFrac = 0.22;     // 洼地水位 = 最低点 + 高差 × 这个分位
        private const int kMinWaterCells = 6;           // 连片不足 6 格 ⇒ 是一个坑，不是一片水
        private const double kMaxWetFrac = 0.45;        // 低地占了四成五以上 ⇒ 那是一整片坡，不是洼地

        private const double kPadX = 40.0;
        private const double kPadTop = 18.0;
        private const double kPadBottom = 22.0;

        // 道路带宽（米，两档）：net 记录里没有只读的车道数/宽度入口，所以按「主路 / 支路」分两档。
        private const double kRoadMajorM = 11.0;
        private const double kRoadMinorM = 6.0;

        /// <summary>
        /// seed 的四个相机偏航（度）。仍取 45° 的四个象限而不是任意角：四个朝向各自把区界的一条
        /// 对角线对准相机，画面重心稳定；任意角会让同一块地在不同种子下忽大忽小（定标的框不一样）。
        /// </summary>
        private static readonly double[] AZIMUTH_DEG = { 45.0, 135.0, 225.0, 315.0 };

        /// <summary>
        /// 层间偏置（米，加在视深排序键上）：同一处地表上谁该压在谁上面。
        /// 数值远小于一个区的尺度（几百米），只用来打破「地皮 vs 立在其上的东西」这种平局，
        /// 不会把真正远近不同的东西排错。
        /// </summary>
        private const double kBiasTerrain = 0.0;
        private const double kBiasWater = 0.3;
        private const double kBiasRing = 0.5;
        private const double kBiasZone = 0.8;
        private const double kBiasRoad = 1.1;
        private const double kBiasProp = 1.4;
        private const double kBiasBuilding = 1.7;

        /// <summary>
        /// **分层带**（v0.10.0 批次 C，样张改出来的）：贴地的东西（水 / 功能区色块 / 路带 / 区界描边）
        /// 与立体的东西（楼 / 道具）不能放在同一个排序键里比。
        /// 根因在样张里看得见：一条路横跨半张图，它只有**一个**视深，按「最近那一端」排序
        /// 就等于宣布「整条路都在所有楼前面」⇒ 路画成一排悬空的灰木板；湖同理，一整片贴花盖住湖底的楼。
        /// 一条路拆成几十段各自排序当然最准，但 900 条路 × 每路 3~6 段直接把 <see cref="kMaxNodes"/> 撑爆。
        /// 所以这里退一步用「层」：带内仍按各自的视深从远到近排，带与带之间**先地皮、再贴花、最后立体物**。
        /// 代价照实说：近处的高地皮不再能挡住它后面的楼（楼永远画在地皮之后）—— 与「一排木板压在楼上」比，
        /// 这一条几乎看不出来。步长远大于一个区的尺度（最深也就几千米），所以带与带绝不会互相咬进来。
        /// </summary>
        private const double kBandStep = 1000000d;
        private const double kBandTerrain = 5d;     // 连续地形网格：最先画，是所有贴花的底
        private const double kBandWater = 4d;       // 推断出来的水面贴花
        private const double kBandZone = 3d;        // 功能区占地色块
        private const double kBandRoad = 2d;        // 道路带
        private const double kBandRing = 1d;        // 区界描边：贴花里最上面一层，玩家要靠它认边界
        private const double kBandObject = 0d;      // 楼 / 道具：按各自视深从远到近，压在所有贴花之上

        // ---------------- 调色板 ----------------
        // 地形色带（低 → 高）：草绿 → 土黄 → 近雪。与详情页地形晕渲那套（UI/src/detail.tsx）同源，
        // 免得同一块地在两个界面里一个绿一个蓝。**连续插值**（TerrainColor 在标数之间再插一次），
        // 不是每格取一个离散纯色 —— 后者正是 0.9.0「像素块」的第二个来源。
        private static readonly int[] TERRAIN_RAMP =
        {
            0x35, 0x6E, 0x4C,   // #356e4c 深草绿
            0x55, 0x84, 0x54,   // #558454
            0x93, 0x8E, 0x57,   // #938e57 土黄
            0xAD, 0x96, 0x60,   // #ad9660
            0xDA, 0xDE, 0xE3,   // #dadee3 近雪
        };

        /// <summary>色带上的颜色标数（TERRAIN_RAMP 每 3 个一组，共 kSegments 个）。</summary>
        private const int kSegments = 5;

        private const string SKY_TOP = "#0a1018";
        private const string SKY_BOTTOM = "#17232f";
        private const string ROAD_COLOR = "#e6edf5";
        private const string ROAD_MAJOR_COLOR = "#fbf3d2";
        private const string EDGE_COLOR = "#4bc3f1";
        private const string WATER_COLOR = "#2f6f8f";
        private const string WATER_SHORE = "#8fd0e8";   // 岸线：填色会被雾化插成 rgb()，认这条固定的亮边才认得出「这是水」
        private const string WINDOW_LIT = "#ffe6a2";
        private const string SHADOW_COLOR = "#05080c";
        private const string ZONE_TINT = "#8a8570";

        /// <summary>楼顶色板（按种子的确定性哈希挑一个）：0.9.0 只有一种米黄，一条街看下来是同一栋楼。</summary>
        private static readonly string[] ROOF_COLORS =
        {
            "#e8c98a",   // 米黄
            "#d9d4c8",   // 石灰
            "#c2a98f",   // 陶土
            "#a8b7bd",   // 冷灰（公共/工业）
        };

        /// <summary>
        /// 出一张图。<paramref name="seed"/> 相同 ⇒ 逐字节相同（t3 有断言）；不同 ⇒ 相机偏航 / 光照 /
        /// 兜底楼高不同。输入为 null 或空采集不抛，产出一张有底板的图 —— 界面上仍然是一幅画，不是破图。
        /// </summary>
        public static string Build(CaptureModel m, ulong seed)
        {
            if (m == null) return BuildEmpty(seed);
            // 一块什么都没有的空地：走占位图那条路，而不是画一张只有天空的空 SVG。
            // 判据与 CaptureModel.IsEmpty 同口径（区界不足 3 点 + 地形/路网/楼/功能区全空）。
            bool nothing = (m.RingX == null || m.RingX.Length < 3)
                && m.TerrainDeltasCm.Count == 0 && m.Edges.Count == 0
                && m.Objects.Count == 0 && m.Blocks.Count == 0 && m.Cells.Count == 0;
            if (nothing) return BuildEmpty(seed);

            double w = Math.Max(1d, m.MaxX - m.MinX);
            double h = Math.Max(1d, m.MaxZ - m.MinZ);
            double cx = (m.MinX + m.MaxX) * 0.5d;
            double cz = (m.MinZ + m.MaxZ) * 0.5d;

            // 相机：偏航由种子在四个象限里挑，俯仰固定 55°，距离按模型半径反推（近大远小的强弱就在这个比值里）
            int azIdx = (int)(seed % (ulong)AZIMUTH_DEG.Length);
            double theta = AZIMUTH_DEG[azIdx] * Math.PI / 180d;
            double ct = Math.Cos(theta), st = Math.Sin(theta);
            double phi = kPitchDeg * Math.PI / 180d;
            double cp = Math.Cos(phi), sp = Math.Sin(phi);
            double radius = 0.5d * Math.Sqrt(w * w + h * h);
            double dist = Math.Max(12d, radius * kCamDistMul);

            // 光照方向：种子决定（世界方位角 + 固定俯角）。换一幅 ⇒ 山体的受光面/背光面换一边。
            double lightAngle = ((seed / (ulong)AZIMUTH_DEG.Length) % 8UL) * (Math.PI / 4d);
            double cel = Math.Cos(kLightElevDeg * Math.PI / 180d);
            double sel = Math.Sin(kLightElevDeg * Math.PI / 180d);
            Light lt = new Light(Math.Cos(lightAngle) * cel, sel, Math.Sin(lightAngle) * cel);

            // 地形降采样成一套节点（连续网格的骨架）；没有高程就是 null ⇒ 不画面、也不画水
            Lattice lat = BuildLattice(m);
            double spanM = lat == null ? 0d : lat.Hi - lat.Lo;

            // 真实楼高的最大值只用来给视野留头顶余量（扫一遍物体，采集数据一个字都不改）
            double realTop = MaxRealHeightM(m);

            // 定标要跑两趟：第一趟按真实高程算出 px/m，才知道「这块地的落差错多少像素」，
            // 第二趟带着夸张系数重新夹框 —— 不然要么平得像纸，要么最高的山顶出画布。
            Proj p = Fit(m, lat, cx, cz, ct, st, cp, sp, dist, 1.0d, realTop);
            double gain = 1.0d;
            if (lat != null && spanM > 1e-6)
            {
                double reliefPx = spanM * p.PxPerM;
                if (reliefPx < kReliefTargetPx) gain = Math.Min(kMaxReliefGain, kReliefTargetPx / Math.Max(1e-6, reliefPx));
                if (reliefPx * gain > kMaxReliefPx) gain = kMaxReliefPx / Math.Max(1e-6, reliefPx);
                if (gain < 1.0d) gain = 1.0d;
                p = Fit(m, lat, cx, cz, ct, st, cp, sp, dist, gain, realTop);
            }

            StringBuilder sb = new StringBuilder(96 * 1024);
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(kWidth)
              .Append("\" height=\"").Append(kHeight)
              .Append("\" viewBox=\"0 0 ").Append(kWidth).Append(' ').Append(kHeight).Append("\">");

            // 天空：一层竖直渐变当底，比纯色更像「一张地图」（透视之后地平线附近还要靠它做雾化底色）
            sb.Append("<defs><linearGradient id=\"vsky\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\">")
              .Append("<stop offset=\"0\" stop-color=\"").Append(SKY_TOP).Append("\"/>")
              .Append("<stop offset=\"1\" stop-color=\"").Append(SKY_BOTTOM).Append("\"/>")
              .Append("</linearGradient></defs>");
            sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"url(#vsky)\"/>");

            // ---- 裁剪到区界的地形面片：先算出来，因为它决定结构层用量，也就决定细节层还剩多少预算 ----
            List<int> inside = InsideQuads(m, lat);

            // ---- 预算：结构层必画，细节层（亮窗 / 女儿墙 / 假 AO）按余额给 ----
            int bldN = 0, propN = 0;
            CountObjects(m, ref bldN, ref propN);
            int structural = inside.Count + 1 + bldN * kBldBaseNodes + propN
                           + Math.Min(m.Edges == null ? 0 : m.Edges.Count, kMaxRoads)
                           + CountBlocks(m);
            Budget bud = new Budget();
            bud.Left = kMaxNodes - structural;
            if (bud.Left < 0) bud.Left = 0;

            var items = new List<Item>(structural + 64);
            DrawTerrain(items, m, p, lat, inside, lt);
            if (kDrawWater) CollectWater(items, p, lat, inside, bud);   // 水面这一版**不画**，理由写在 kDrawWater 那条注释上
            CollectDistrictEdge(items, m, p);
            CollectRoads(items, m, p);
            CollectZoneBlocks(items, m, p, lat);
            CollectObjects(items, m, p, seed, lt, bud);

            // 画家算法：视深大的（远）先画。层间偏置负责同一处地表上的上下关系。
            items.Sort(delegate (Item a, Item b) { return b.Key.CompareTo(a.Key); });
            for (int i = 0; i < items.Count; i++) sb.Append(items[i].Body);

            sb.Append("</svg>");
            return sb.ToString();
        }

        /// <summary>连区都没选时的那张占位图（同样是一幅画，不是空白框）。</summary>
        private static string BuildEmpty(ulong seed)
        {
            StringBuilder sb = new StringBuilder(2048);
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(kWidth)
              .Append("\" height=\"").Append(kHeight)
              .Append("\" viewBox=\"0 0 ").Append(kWidth).Append(' ').Append(kHeight).Append("\">");
            sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"").Append(SKY_BOTTOM).Append("\"/>");
            double cx = kWidth * 0.5d, cy = kHeight * 0.5d;
            double r = 150.0;
            for (int i = 0; i < 6; i++)
            {
                double a = i * Math.PI / 3d + (seed % 12UL) * 0.05d;
                sb.Append("<polygon points=\"")
                  .Append(N(cx + Math.Cos(a) * r)).Append(',').Append(N(cy + Math.Sin(a) * r * 0.5d - 20))
                  .Append(' ').Append(N(cx + Math.Cos(a + 0.5d) * r * 0.6d)).Append(',').Append(N(cy + Math.Sin(a + 0.5d) * r * 0.3d - 20))
                  .Append(' ').Append(N(cx + Math.Cos(a - 0.5d) * r * 0.6d)).Append(',').Append(N(cy + Math.Sin(a - 0.5d) * r * 0.3d - 20))
                  .Append("\" fill=\"#2b3d4f\" fill-opacity=\"0.55\"/>");
            }
            sb.Append("</svg>");
            return sb.ToString();
        }

        // ================= 投影 =================

        /// <summary>光照方向（世界系单位向量：水平分量按种子转，y 分量就是 sin(光俯角)）。</summary>
        private sealed class Light
        {
            public Light(double x, double y, double z) { X = x; Y = y; Z = z; }
            public double X, Y, Z;
        }

        /// <summary>细节层预算：余额用完就不再追加亮窗/女儿墙/假 AO（结构层不受它管）。</summary>
        private sealed class Budget
        {
            public int Left;
            public bool Take(int n)
            {
                if (Left < n) return false;
                Left -= n;
                return true;
            }
        }

        /// <summary>
        /// 真透视相机：世界 (x,y,z) → 屏幕 (sx,sy) + 视深。
        ///
        /// 相机在目标点（区中心、地面）后方：水平偏向 (sinθ, cosθ) 那一侧、抬高 sinφ，距离 <c>dist</c>。
        /// 一个世界点的相机坐标是
        ///   u = dx·ct − dz·st                 （屏幕横向）
        ///   v = y·cp − (dx·st + dz·ct)·sp     （屏幕纵向，向上为正）
        ///   z = dist − (dx·st + dz·ct)·cp − y·sp（视深，越大越远）
        /// 屏幕坐标 = 焦点 × (u/z, −v/z)。**相对正交等距只是多了那道除法**：图元种类与节点数一个没变，
        /// 代价是排序必须改成按 z 从大到小（远的先画），否则近处的楼会被远处的地皮压住。
        ///
        /// <c>gain</c> 只作用于**地形高程**（地形图那种夸张），建筑楼高按真实米数立在夸张后的地面上 ——
        /// 否则地形被放大 3 倍时，30m 的楼会长成 90m 的方尖碑。
        /// </summary>
        private sealed class Proj
        {
            private readonly CaptureModel m;
            private readonly double cx, cz, ct, st, cp, sp;
            private readonly double focal, dist, ox, oy, gain;
            private readonly double zNear, zFar;

            public Proj(CaptureModel m, double cx, double cz, double ct, double st, double cp, double sp,
                        double focal, double dist, double ox, double oy, double gain, double zNear, double zFar,
                        double footLimit, double heightLimit)
            {
                this.m = m; this.cx = cx; this.cz = cz; this.ct = ct; this.st = st;
                this.cp = cp; this.sp = sp;
                this.focal = focal; this.dist = dist; this.ox = ox; this.oy = oy; this.gain = gain;
                this.zNear = zNear; this.zFar = zFar;
                FootLimit = footLimit; HeightLimit = heightLimit;
                CamX = cx + dist * cp * st;
                CamY = dist * sp;
                CamZ = cz + dist * cp * ct;
            }

            /// <summary>楼占地能长到多大（米）：由区的尺度反推，防止一个离谱字段把整张图撑没。</summary>
            public double FootLimit { get; private set; }
            /// <summary>楼高能到多高（米）：由画布与比例尺反推，防止一栋楼顶穿画布。</summary>
            public double HeightLimit { get; private set; }

            /// <summary>相机世界坐标（判侧面朝不朝向相机用）。</summary>
            public double CamX { get; private set; }
            public double CamY { get; private set; }
            public double CamZ { get; private set; }

            /// <summary>地面比例尺：目标点附近 1 米 ≈ 多少像素（兜底楼高与兜底地盘都由它换算）。</summary>
            public double PxPerM { get { return focal / Math.Max(1e-6, dist); } }

            /// <summary>给一段视觉高度（像素），换回世界米 —— 读不到真实楼高时走这条路。</summary>
            public double MetersFor(double px) { return px / Math.Max(1e-6, PxPerM); }

            /// <summary>水平高差夸张系数（只许用于地形）。</summary>
            public double Gain { get { return gain; } }

            public void Map(double wx, double wy, double wz, out double sx, out double sy, out double depth)
            {
                double dx = wx - cx, dz = wz - cz;
                double u = dx * ct - dz * st;
                double fwd = dx * st + dz * ct;                    // 朝相机那一侧为正
                double v = wy * cp - fwd * sp;
                double z = dist - fwd * cp - wy * sp;
                if (z < 1e-3) z = 1e-3;                             // 绝不许出现除零（贴脸 / 退化输入）
                depth = z;
                sx = ox + focal * u / z;
                sy = oy - focal * v / z;
            }

            public double X(double wx, double wy, double wz)
            {
                double sx, sy, z;
                Map(wx, wy, wz, out sx, out sy, out z);
                return sx;
            }

            public double Y(double wx, double wy, double wz)
            {
                double sx, sy, z;
                Map(wx, wy, wz, out sx, out sy, out z);
                return sy;
            }

            public double Depth(double wx, double wy, double wz)
            {
                double sx, sy, z;
                Map(wx, wy, wz, out sx, out sy, out z);
                return z;
            }

            /// <summary>地表高度（米，相对中心点地面，**已含夸张系数**）：一切贴地东西的 y。</summary>
            public double Ground(double wx, double wz) { return HeightM(wx, wz) * gain; }

            /// <summary>地表高度（米，未夸张）。楼高要在它上面按真实米数累加。</summary>
            public double HeightM(double wx, double wz) { return SampleM(m, wx, wz); }

            /// <summary>这个视深该雾化成什么样（0 = 最近，1 = 最远）。雾化只是插值系数，不加节点。</summary>
            public double Fog(double depth)
            {
                double t = (depth - zNear) / Math.Max(1e-6, zFar - zNear);
                if (t < 0d) t = 0d; else if (t > 1d) t = 1d;
                return t;
            }

            /// <summary>绕环 (x0,z0)→(x1,z1) 这条边的外法线（n = (ez,−ex)）朝不朝向相机。</summary>
            public bool FacesCamera(double x0, double z0, double x1, double z1, double midX, double midZ)
            {
                double ex = x1 - x0, ez = z1 - z0;
                double nx = ez, nz = -ex;
                double l = Math.Sqrt(nx * nx + nz * nz);
                if (l < 1e-9) return false;
                nx /= l; nz /= l;
                return nx * (CamX - midX) + nz * (CamZ - midZ) > 0d;
            }
        }

        /// <summary>把包围盒的八个角投一遍，反解出焦点距离与屏幕原点，让整块地正好落在画布留白里。</summary>
        private static Proj Fit(CaptureModel m, Lattice lat, double cx, double cz,
                                double ct, double st, double cp, double sp, double dist, double gain, double realTop)
        {
            double yLo = lat == null ? 0d : lat.Lo * gain;
            double yHi = lat == null ? 0d : lat.Hi * gain;
            if (realTop > 0d) yHi += realTop;
            // 定标的框要**把真正会被画出来的地形范围也算进去**：面片是从节点格的一角铺到下一角的，
            // 只按内容物包围盒定标，最外一面片会顶出画布。但也不能整个栅格照单全收 ——
            // 采集栅格向来比区界大一圈（真采集留 24m 余量），把它原样塞进框里会把整块地缩掉三成。
            // 有区界时取「区界 ∩ 栅格」：区界外的那些面片一个都不画，本来就不该占视野。
            double minX = m.MinX, maxX = m.MaxX, minZ = m.MinZ, maxZ = m.MaxZ;
            double lx0 = 0d, lx1 = 0d, lz0 = 0d, lz1 = 0d;
            if (lat != null)
            {
                lx0 = lat.OriginX; lx1 = lat.OriginX + lat.Cols * lat.CellM;
                lz0 = lat.OriginZ; lz1 = lat.OriginZ + lat.Rows * lat.CellM;
                if (m.RingX != null && m.RingX.Length >= 3)
                {
                    double rx0 = double.MaxValue, rx1 = double.MinValue, rz0 = double.MaxValue, rz1 = double.MinValue;
                    for (int i = 0; i < m.RingX.Length; i++)
                    {
                        if (m.RingX[i] < rx0) rx0 = m.RingX[i];
                        if (m.RingX[i] > rx1) rx1 = m.RingX[i];
                        if (m.RingZ[i] < rz0) rz0 = m.RingZ[i];
                        if (m.RingZ[i] > rz1) rz1 = m.RingZ[i];
                    }
                    if (rx0 > lx0) lx0 = rx0;
                    if (rx1 < lx1) lx1 = rx1;
                    if (rz0 > lz0) lz0 = rz0;
                    if (rz1 < lz1) lz1 = rz1;
                }
                if (lx0 < minX) minX = lx0;
                if (lx1 > maxX) maxX = lx1;
                if (lz0 < minZ) minZ = lz0;
                if (lz1 > maxZ) maxZ = lz1;
            }

            // 定标的点集 = **会真画出来的那些轮廓点**（区界的顶点 + 裁到区界内的栅格角），
            // 而不是包围盒的四个空角：区界常常是个斜的凹多边形，拿空角去框会把整块地缩掉三成。
            var fitX = new List<double>();
            var fitZ = new List<double>();
            int rn = m.RingX == null ? 0 : m.RingX.Length;
            if (rn >= 3)
            {
                int stride = Math.Max(1, rn / 24);                     // 24 个点足够框住形状，又不至于每帧算几百次
                for (int i = 0; i < rn; i += stride)
                {
                    fitX.Add(m.RingX[i]); fitZ.Add(m.RingZ[i]);
                }
            }
            else
            {
                fitX.Add(minX); fitZ.Add(minZ);
                fitX.Add(maxX); fitZ.Add(minZ);
                fitX.Add(maxX); fitZ.Add(maxZ);
                fitX.Add(minX); fitZ.Add(maxZ);
            }
            if (lat != null && rn < 3)
            {
                // 没有区界时（全采）栅格角就是最外侧的画点；有区界时它们多半在区界外、一个都不画，
                // 把它们塞进定标的框里等于给一片永远不会出现的空地留位置。
                fitX.Add(lx0); fitZ.Add(lz0);
                fitX.Add(lx1); fitZ.Add(lz0);
                fitX.Add(lx1); fitZ.Add(lz1);
                fitX.Add(lx0); fitZ.Add(lz1);
            }

            double aMin = double.MaxValue, aMax = double.MinValue;
            double bMin = double.MaxValue, bMax = double.MinValue;
            double zMin = double.MaxValue, zMax = double.MinValue;
            for (int i = 0; i < fitX.Count; i++)
            {
                // 每个轮廓点用**它自己那一处的地表高**（再抬一个最高楼顶的余量），而不是「全场最低/最高 × 每点」：
                // 后者把根本不存在的高低组合也框进来，白亏两三成的画面尺度 —— 图小一号，「像不像真实地图」就淡一号。
                double gy = Clampd(SampleM(m, fitX[i], fitZ[i]) * gain, yLo, yHi - (realTop > 0d ? realTop : 0d));
                for (int k = 0; k < 2; k++)
                {
                    double wy = k == 0 ? gy : gy + realTop;
                    double dx = fitX[i] - cx, dz = fitZ[i] - cz;
                    double u = dx * ct - dz * st;
                    double fwd = dx * st + dz * ct;
                    double v = wy * cp - fwd * sp;
                    double z = dist - fwd * cp - wy * sp;
                    if (z < 1e-3) z = 1e-3;
                    double px = u / z, py = -v / z;
                    if (px < aMin) aMin = px;
                    if (px > aMax) aMax = px;
                    if (py < bMin) bMin = py;
                    if (py > bMax) bMax = py;
                    if (z < zMin) zMin = z;
                    if (z > zMax) zMax = z;
                }
            }
            double availW = kWidth - kPadX * 2d;
            double availH = kHeight - kPadTop - kPadBottom;
            double focal = Math.Min(availW / Math.Max(1e-6, aMax - aMin), availH / Math.Max(1e-6, bMax - bMin));
            if (double.IsNaN(focal) || focal <= 0d) focal = 1d;

            double ox = kWidth * 0.5d - focal * (aMin + aMax) * 0.5d;
            double oy = (kPadTop + availH * 0.5d) - focal * (bMin + bMax) * 0.5d;
            double extent = Math.Max(maxX - minX, maxZ - minZ);
            // 两道上限按「这块地本身有多大」来定：真实字段离谱（或者小区里冒出一栋巨楼）时，
            // 夹到画布与区的尺度以内 —— 顶穿画布的楼和把整张图撑没的楼一样是废图。
            double footLimit = Math.Max(8d, Math.Min(kMaxFootM, extent * 0.5d));
            double heightLimit = Math.Max(6d, Math.Min(kMaxHeightM, availH * 0.5d / Math.Max(1e-6, focal / Math.Max(1e-6, dist))));
            return new Proj(m, cx, cz, ct, st, cp, sp, focal, dist, ox, oy, gain, zMin, zMax, footLimit, heightLimit);
        }

        /// <summary>真实楼高里的最大值（只用来给视野留头顶余量；采集数据一个数都不改）。</summary>
        private static double MaxRealHeightM(CaptureModel m)
        {
            double hi = 0d;
            if (m.Objects != null)
            {
                int n = Math.Min(m.Objects.Count, kMaxBuildings + kMaxProps);
                for (int i = 0; i < n; i++)
                {
                    CaptureObject o = m.Objects[i];
                    if (o == null || o.Kind != "building") continue;
                    if (o.HeightM > hi) hi = o.HeightM;
                }
            }
            if (hi > kMaxHeightM) hi = kMaxHeightM;
            return hi;
        }

        /// <summary>高程栅格的双线性取样（米，相对中心点地面）。栅格不在 / 出界一律 0。</summary>
        private static double SampleM(CaptureModel m, double wx, double wz)
        {
            int nx = m.TerrainNx, ny = m.TerrainNy;
            if (nx <= 0 || ny <= 0 || m.TerrainDeltasCm.Count < nx * ny) return 0d;
            double fx = (wx - m.TerrainOriginX) / Math.Max(1e-6, m.TerrainStepM);
            double fz = (wz - m.TerrainOriginZ) / Math.Max(1e-6, m.TerrainStepM);
            if (fx < 0d) fx = 0d; else if (fx > nx - 1) fx = nx - 1;
            if (fz < 0d) fz = 0d; else if (fz > ny - 1) fz = ny - 1;
            int i0 = (int)fx, j0 = (int)fz;
            int i1 = i0 + 1 < nx ? i0 + 1 : i0, j1 = j0 + 1 < ny ? j0 + 1 : j0;
            double tx = fx - i0, tz = fz - j0;
            double a = m.TerrainDeltasCm[j0 * nx + i0], b = m.TerrainDeltasCm[j0 * nx + i1];
            double c = m.TerrainDeltasCm[j1 * nx + i0], d = m.TerrainDeltasCm[j1 * nx + i1];
            double cm = (a * (1 - tx) + b * tx) * (1 - tz) + (c * (1 - tx) + d * tx) * tz;
            return cm / 100d;
        }

        // ================= 地形（连续网格）=================

        private sealed class Item
        {
            public double Key;        // 排序键：视深 − 层间偏置，大的先画
            public string Body;
        }

        /// <summary>
        /// 连续网格的骨架：降采样后的**节点**栅格（cols+1 × rows+1），每个节点一个高程。
        /// 面片 = 相邻四个节点围成的四边形 ⇒ 相邻面片天然共用一条边（两个顶点），
        /// 这正是「连续斜面、没有栅格缝」的定义所在；节点落在原始栅格采样点上，
        /// 所以 step=1 时高程就是原值，step&gt;1 时是双线性取样。
        /// 每边最多 kMaxTerrainCells 个节点（整倍数降采样）：大区不至于把节点数撑爆。
        /// </summary>
        private sealed class Lattice
        {
            public int Cols, Rows;                // 面片数
            public int NdX, NdY;                  // 节点数 = Cols+1 / Rows+1
            public double CellM, OriginX, OriginZ;
            public double[] H;                    // 节点高程（米，未夸张）
            public double Lo, Hi;

            public double NodeX(int i) { return OriginX + i * CellM; }
            public double NodeZ(int j) { return OriginZ + j * CellM; }
            public double HAt(int i, int j) { return H[j * NdX + i]; }
        }

        private static Lattice BuildLattice(CaptureModel m)
        {
            int nx = m.TerrainNx, ny = m.TerrainNy;
            if (nx <= 0 || ny <= 0 || m.TerrainDeltasCm.Count < nx * ny) return null;

            int step = Math.Max(1, (int)Math.Ceiling(Math.Max(nx, ny) / (double)kMaxTerrainCells));
            Lattice l = new Lattice();
            l.Cols = Math.Max(1, nx / step);
            l.Rows = Math.Max(1, ny / step);
            l.NdX = l.Cols + 1;
            l.NdY = l.Rows + 1;
            l.CellM = Math.Max(1e-3, m.TerrainStepM * step);
            l.OriginX = m.TerrainOriginX;
            l.OriginZ = m.TerrainOriginZ;
            l.H = new double[l.NdX * l.NdY];
            l.Lo = double.MaxValue;
            l.Hi = double.MinValue;
            for (int j = 0; j < l.NdY; j++)
            {
                double wz = l.NodeZ(j);
                for (int i = 0; i < l.NdX; i++)
                {
                    double hm = SampleM(m, l.NodeX(i), wz);
                    l.H[j * l.NdX + i] = hm;
                    if (hm < l.Lo) l.Lo = hm;
                    if (hm > l.Hi) l.Hi = hm;
                }
            }
            return l;
        }

        /// <summary>中心落在区界内的面片。「裁剪」与「画满」是同一次判定的两面，所以先算出来、给水体复用。</summary>
        private static List<int> InsideQuads(CaptureModel m, Lattice l)
        {
            var list = new List<int>();
            if (l == null) return list;
            bool clip = m.RingX != null && m.RingX.Length >= 3;
            for (int j = 0; j < l.Rows; j++)
            {
                double mz = l.OriginZ + (j + 0.5d) * l.CellM;
                for (int i = 0; i < l.Cols; i++)
                {
                    double mx = l.OriginX + (i + 0.5d) * l.CellM;
                    if (clip && !Inside(m, mx, mz)) continue;
                    list.Add(j * l.Cols + i);
                }
            }
            return list;
        }

        /// <summary>
        /// 每格一个四边形：四角各取该角的高程 ⇒ 相邻格连成连续斜面。**面片一律不描边** ——
        /// 描边会把刚省下来的栅格缝又原样画回去（0.9.0 的「像素块」有一半就是这个）。
        /// 明暗 = Lambert（面片法线 · 光照方向），颜色 = 高程在色带上连续插值，再按视深往天空底色插一点。
        /// </summary>
        private static void DrawTerrain(List<Item> items, CaptureModel m, Proj p, Lattice l, List<int> inside, Light lt)
        {
            if (l == null || inside.Count == 0) return;
            double lo = l.Lo;
            double span = l.Hi - l.Lo;
            if (span < 1e-6) span = 1e-6;

            for (int n = 0; n < inside.Count; n++)
            {
                int k = inside[n];
                int i = k % l.Cols, j = k / l.Cols;
                double x0 = l.NodeX(i), x1 = l.NodeX(i + 1), z0 = l.NodeZ(j), z1 = l.NodeZ(j + 1);
                double h00 = l.HAt(i, j), h10 = l.HAt(i + 1, j), h11 = l.HAt(i + 1, j + 1), h01 = l.HAt(i, j + 1);

                // 面片法线（世界系，未归一化）：e1=(cell,Δh_x,0)、e2=(0,Δh_z,cell) ⇒ n=(-Δh_x, cell, −Δh_z)
                double nx = -(h10 - h00), ny = l.CellM, nz = -(h01 - h00);
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl < 1e-9) nl = 1e-9;
                double dot = (nx * lt.X + ny * lt.Y + nz * lt.Z) / nl;
                if (dot < 0d) dot = 0d; else if (dot > 1d) dot = 1d;
                double shade = 0.40 + 0.72 * dot;

                double avg = (h00 + h10 + h11 + h01) * 0.25d;
                double x1s, y1s, d1, x2s, y2s, d2, x3s, y3s, d3, x4s, y4s, d4;
                p.Map(x0, h00 * p.Gain, z0, out x1s, out y1s, out d1);
                p.Map(x1, h10 * p.Gain, z0, out x2s, out y2s, out d2);
                p.Map(x1, h11 * p.Gain, z1, out x3s, out y3s, out d3);
                p.Map(x0, h01 * p.Gain, z1, out x4s, out y4s, out d4);
                double far = Math.Max(Math.Max(d1, d2), Math.Max(d3, d4));

                string col = TerrainColor((avg - lo) / span);
                col = ShadeColor(col, shade);
                double fog = p.Fog(far) * 0.55d;
                if (fog > 0.01d) col = MixColor(col, SKY_BOTTOM, fog);

                var sb = new StringBuilder(120);
                Poly(sb, x1s, y1s, x2s, y2s, x3s, y3s, x4s, y4s, col, null);
                // 排序键用**四角里最远的那个**：楼脚下的那块地皮因此一定先画，楼不会被自己站的格子盖掉一半；
                // 而真正挡在前面的山坳（它四角的最远点仍然比远处的东西近）照旧把后面的东西盖住。
                items.Add(new Item { Key = kBandTerrain * kBandStep + far - kBiasTerrain, Body = sb.ToString() });
            }
        }

        /// <summary>
        /// 射线法：点是否落在区界多边形内（地形裁剪、楼在不在区里、功能区色块都走它）。
        ///
        /// 分母那个 eps **必须用绝对值判断，不能拿它去夹除数**：
        /// 写成 <c>Math.Max(1e-12, rz[j]-rz[i])</c> 会把所有负的 dz 顶成 +1e-12 ——
        /// 而边有一半是 z 递减的，那些交点 x 全部算错，点在多边形内外判反，
        /// 于是地形被啃掉一块块（0.9.0 实拍就是这个：区界描边是个完整六边形，地形却只剩一条斜带）。
        /// </summary>
        private static bool Inside(CaptureModel m, double x, double z)
        {
            double[] rx = m.RingX, rz = m.RingZ;
            int n = rx.Length;
            bool inPoly = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if ((rz[i] > z) == (rz[j] > z)) continue;          // 这条边不跨水平射线
                double dz = rz[j] - rz[i];
                if (dz > -1e-12 && dz < 1e-12) continue;          // 水平边：与射线平行，不计
                double xCross = (rx[j] - rx[i]) * (z - rz[i]) / dz + rx[i];
                if (x < xCross) inPoly = !inPoly;
            }
            return inPoly;
        }

        private static string TerrainColor(double t)
        {
            if (t < 0d) t = 0d;
            if (t > 1d) t = 1d;
            double f = t * (kSegments - 1);
            int seg = (int)Math.Floor(f);
            if (seg < 0) seg = 0;
            if (seg > kSegments - 2) seg = kSegments - 2;
            f -= seg;
            int o = seg * 3;
            return "rgb(" + Lerp(TERRAIN_RAMP[o], TERRAIN_RAMP[o + 3], f)
                     + "," + Lerp(TERRAIN_RAMP[o + 1], TERRAIN_RAMP[o + 4], f)
                     + "," + Lerp(TERRAIN_RAMP[o + 2], TERRAIN_RAMP[o + 5], f) + ")";
        }

        /// <summary>把一个颜色按系数调明暗（同时吃得下 #rrggbb 与 rgb()，输出一律 rgb()）。</summary>
        private static string ShadeColor(string rgb, double k)
        {
            if (rgb == null || k <= 0d) return rgb;
            int r, g, b;
            if (!ParseRgb(rgb, out r, out g, out b)) return rgb;
            return "rgb(" + Shade(r, k) + "," + Shade(g, k) + "," + Shade(b, k) + ")";
        }

        /// <summary>往另一个颜色插值（雾化靠它；插出来是不透明的，省掉叠色沿缝变深的问题）。</summary>
        private static string MixColor(string rgb, string target, double f)
        {
            if (rgb == null || target == null) return rgb;
            int r, g, b, tr, tg, tb;
            if (!ParseRgb(rgb, out r, out g, out b)) return rgb;
            if (!ParseRgb(target, out tr, out tg, out tb)) return rgb;
            if (f < 0d) f = 0d; else if (f > 1d) f = 1d;
            return "rgb(" + Lerp(r, tr, f) + "," + Lerp(g, tg, f) + "," + Lerp(b, tb, f) + ")";
        }

        private static bool ParseRgb(string c, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(c)) return false;
            if (c[0] == '#')
            {
                string hex = c.Substring(1);
                if (hex.Length == 3) hex = "" + hex[0] + hex[0] + hex[1] + hex[1] + hex[2] + hex[2];
                if (hex.Length != 6) return false;
                int rv, gv, bv;
                if (!int.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rv)) return false;
                if (!int.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out gv)) return false;
                if (!int.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bv)) return false;
                r = rv; g = gv; b = bv;
                return true;
            }
            if (!c.StartsWith("rgb(", StringComparison.Ordinal)) return false;
            int c1 = c.IndexOf(',');
            int c2 = c.IndexOf(',', c1 + 1);
            int close = c.IndexOf(')');
            if (c1 < 0 || c2 < 0 || close < c2) return false;
            if (!int.TryParse(c.Substring(4, c1 - 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return false;
            if (!int.TryParse(c.Substring(c1 + 1, c2 - c1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out g)) return false;
            if (!int.TryParse(c.Substring(c2 + 1, close - c2 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out b)) return false;
            return true;
        }

        private static int Lerp(int a, int b, double f)
        {
            return (int)Math.Round(a + (b - a) * f);
        }

        private static int Shade(int c, double k)
        {
            int v = (int)Math.Round(c * k);
            return v < 0 ? 0 : v > 255 ? 255 : v;
        }

        private static double Clampd(double v, double lo, double hi)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return lo;
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        // ================= 水面（从地形推断，§3.3）=================

        /// <summary>
        /// 游戏里没有只读的水面高度入口（<c>WaterSystem</c> 只给材质参数，机器事实已确认），
        /// 所以水**只能从地形推断**：把「四角都低于洼地水位」的地格连成片，够大的一片才铺上半透明色。
        ///
        /// 三条保守判据（宁可不画，也不许凭空造湖）：
        ///  · 没有高程栅格 / 高差不足 1.2m ⇒ 一个字都不画；
        ///  · 低地连片不足 <see cref="kMinWaterCells"/> 格 ⇒ 那是个坑不是湖；
        ///  · 低地占了面片的四成五以上 ⇒ 那是一整片坡，不是洼地（把坡脚铺满水是最假的错）。
        ///
        /// 每个水体画成**一个**多边形（沿格子边界描一圈），而不是逐格铺半透明面 ——
        /// 相邻半透明面沿缝会叠出深色网格线，那又是栅格缝，只是换了个颜色回来。
        /// </summary>
        private static void CollectWater(List<Item> items, Proj p, Lattice l, List<int> inside, Budget bud)
        {
            if (l == null || inside.Count == 0 || bud.Left <= 0) return;
            double spanM = l.Hi - l.Lo;
            if (spanM * 100d < kMinWaterSpanCm) return;

            double level = l.Lo + spanM * kWaterBandFrac;
            int quads = l.Cols * l.Rows;
            bool[] wet = new bool[quads];
            int wetCount = 0;
            for (int n = 0; n < inside.Count; n++)
            {
                int k = inside[n];
                int i = k % l.Cols, j = k / l.Cols;
                if (l.HAt(i, j) > level || l.HAt(i + 1, j) > level || l.HAt(i + 1, j + 1) > level || l.HAt(i, j + 1) > level) continue;
                wet[k] = true;
                wetCount++;
            }
            if (wetCount == 0) return;
            if (wetCount > inside.Count * kMaxWetFrac) return;

            // 连片：洪填一遍，把格子按片归组（描圈只需要一片的格子，洞才不会跨片混在一起）
            int[] lab = new int[quads];
            for (int i = 0; i < quads; i++) lab[i] = -1;
            var comps = new List<List<int>>();
            var stack = new List<int>();
            for (int n = 0; n < inside.Count; n++)
            {
                int seedCell = inside[n];
                if (!wet[seedCell] || lab[seedCell] >= 0) continue;
                int id = comps.Count;
                var cells = new List<int>();
                stack.Clear();
                stack.Add(seedCell);
                lab[seedCell] = id;
                while (stack.Count > 0)
                {
                    int k = stack[stack.Count - 1];
                    stack.RemoveAt(stack.Count - 1);
                    cells.Add(k);
                    int ci = k % l.Cols, cj = k / l.Cols;
                    PushWet(wet, lab, stack, l.Cols, l.Rows, ci + 1, cj, id);
                    PushWet(wet, lab, stack, l.Cols, l.Rows, ci - 1, cj, id);
                    PushWet(wet, lab, stack, l.Cols, l.Rows, ci, cj + 1, id);
                    PushWet(wet, lab, stack, l.Cols, l.Rows, ci, cj - 1, id);
                }
                comps.Add(cells);
            }

            var picked = new List<List<int>>();
            for (int c = 0; c < comps.Count; c++) if (comps[c].Count >= kMinWaterCells) picked.Add(comps[c]);
            if (picked.Count == 0) return;
            int loops = Math.Min(picked.Count, kMaxWaterBodies);
            for (int s = 0; s < loops; s++)
            {
                List<long> ring = TraceBoundary(picked[s], l.Cols, l.Rows);
                if (ring == null || ring.Count < 4) continue;

                var xs = new double[ring.Count];
                var ys = new double[ring.Count];
                double sumX = 0d, sumZ = 0d;
                double far = 0d, near = double.MaxValue;
                for (int q = 0; q < ring.Count; q++)
                {
                    int vi = (int)(ring[q] & 0xFFFFL), vj = (int)(ring[q] >> 16);
                    double wx = l.NodeX(vi), wz = l.NodeZ(vj);
                    double wy = level * p.Gain;
                    double sx, sy, d;
                    p.Map(wx, wy, wz, out sx, out sy, out d);
                    xs[q] = sx; ys[q] = sy;
                    sumX += wx; sumZ += wz;
                    if (d > far) far = d;
                    if (d < near) near = d;
                }
                if (!bud.Take(1)) break;
                string fill = MixColor(WATER_COLOR, SKY_BOTTOM, p.Fog(far) * 0.35d);
                var sb = new StringBuilder(64 + ring.Count * 12);
                FlatPolygon(sb, xs, ys, ring.Count, fill, "0.62", WATER_SHORE, "1", "0.4");
                // 排序键：先落进「水面」这一带，带内按这片水**最近**的那个顶点排。
                // 为什么不再靠 near 去和楼比深度：见 <see cref="kBandRoad"/> 那段 —— 一整片湖只有一个视深，
                // 让它和楼混排的结果就是样张里「湖盖住湖底的楼」。
                items.Add(new Item { Key = kBandWater * kBandStep + (near < 1e-3 ? 1e-3 : near) - kBiasWater, Body = sb.ToString() });
            }
        }

        private static void PushWet(bool[] wet, int[] lab, List<int> stack, int cols, int rows, int i, int j, int id)
        {
            if (i < 0 || j < 0 || i >= cols || j >= rows) return;
            int k = j * cols + i;
            if (!wet[k] || lab[k] >= 0) return;
            lab[k] = id;
            stack.Add(k);
        }

        /// <summary>
        /// 沿格子边界描一圈：把每格的四条边里「邻格不在水里」的那条按逆时针（区域在左手侧）记成有向边，
        /// 再用「每条边只用一次、回到起点就收口」串成闭环；只留顶点最多的那一圈（外圈）。
        /// 洞（水里的小岛）因此会被当成水填掉 —— 为它引 even-odd 与 mask 不值当，
        /// 而且「水多一格」比「水少一块」在观感上更接近真实湖面。
        /// </summary>
        private static List<long> TraceBoundary(List<int> cells, int cols, int rows)
        {
            bool[] inSet = new bool[cols * rows];
            for (int i = 0; i < cells.Count; i++) inSet[cells[i]] = true;

            var outs = new Dictionary<long, List<long>>();
            for (int c = 0; c < cells.Count; c++)
            {
                int k = cells[c];
                int i = k % cols, j = k / cols;
                long a = VKey(i, j), b = VKey(i + 1, j), d = VKey(i + 1, j + 1), e = VKey(i, j + 1);
                if (!Wet(inSet, cols, rows, i, j - 1)) AddEdge(outs, a, b);
                if (!Wet(inSet, cols, rows, i + 1, j)) AddEdge(outs, b, d);
                if (!Wet(inSet, cols, rows, i, j + 1)) AddEdge(outs, d, e);
                if (!Wet(inSet, cols, rows, i - 1, j)) AddEdge(outs, e, a);
            }
            if (outs.Count == 0) return null;

            List<long> best = null;
            var keys = new List<long>(outs.Keys);
            for (int s = 0; s < keys.Count; s++)
            {
                long start = keys[s];
                var loop = new List<long>();
                long cur = start;
                int guard = 0;
                while (guard++ < inSet.Length * 4 + 8)
                {
                    List<long> list;
                    if (!outs.TryGetValue(cur, out list) || list.Count == 0) break;
                    long nxt = list[list.Count - 1];
                    list.RemoveAt(list.Count - 1);
                    loop.Add(nxt);            // 回到 start 时最后一点就是 start：多边形自动闭合，不再补一次
                    cur = nxt;
                    if (cur == start) break;
                }
                if (loop.Count >= 4 && (best == null || loop.Count > best.Count)) best = loop;
            }
            return best;
        }

        private static void AddEdge(Dictionary<long, List<long>> outs, long from, long to)
        {
            List<long> list;
            if (!outs.TryGetValue(from, out list))
            {
                list = new List<long>(2);
                outs[from] = list;
            }
            list.Add(to);
        }

        private static bool Wet(bool[] inSet, int cols, int rows, int i, int j)
        {
            if (i < 0 || j < 0 || i >= cols || j >= rows) return false;
            return inSet[j * cols + i];
        }

        private static long VKey(int i, int j) { return (long)i + ((long)j << 16); }

        // ================= 区界描边 =================

        /// <summary>
        /// 区界轮廓顺着地表描一道亮线：它是「这一坨是哪块地」的答案。
        /// 逐点取地表高程 ⇒ 贴着山脊走，不是一条飘在空中的直边。
        ///
        /// 排序键取**所有顶点里最近的那个**再减一点偏置：一整圈只能是一个图元（拆成线段会让每一段
        /// 各自被近处的地皮盖住，描边就断成渣）。代价是远处的边界线会压在更远的楼上，换来的是
        /// 「这块地的形状」永远完整可读 —— 两害相权取前者。
        /// </summary>
        private static void CollectDistrictEdge(List<Item> items, CaptureModel m, Proj p)
        {
            int n = m.RingX == null ? 0 : m.RingX.Length;
            if (n < 3) return;
            if (m.RingClosed && n > 1
                && Math.Abs(m.RingX[0] - m.RingX[n - 1]) < 1e-4 && Math.Abs(m.RingZ[0] - m.RingZ[n - 1]) < 1e-4) n--;
            int stride = n > kMaxRingPts ? (n + kMaxRingPts - 1) / kMaxRingPts : 1;

            var pts = new StringBuilder(n * 12);
            double minDepth = double.MaxValue;
            for (int i = 0; i < n; i += stride)
            {
                double x = m.RingX[i], z = m.RingZ[i];
                double wy = p.Ground(x, z);
                double sx, sy, d;
                p.Map(x, wy, z, out sx, out sy, out d);
                if (d < minDepth) minDepth = d;
                if (pts.Length > 0) pts.Append(' ');
                pts.Append(N(sx)).Append(',').Append(N(sy));
            }
            if (pts.Length == 0) return;
            string body = "<polygon points=\"" + pts.ToString() + "\" fill=\"none\""
                + " stroke=\"" + EDGE_COLOR + "\" stroke-opacity=\"0.9\" stroke-width=\"2\" stroke-linejoin=\"round\"/>";
            items.Add(new Item { Key = kBandRing * kBandStep + (minDepth < 1e-3 ? 1e-3 : minDepth) - kBiasRing, Body = body });
        }

        // ================= 道路（线 → 带）=================

        /// <summary>
        /// 道路画成**贴地的带**：沿中线采样若干站，每站按切线取法向、左右各让出半个路宽，
        /// 站的 y 一律取该点的地表高 ⇒ 路是**爬坡**的而不是悬空直线。
        /// 一条带就是一个多边形：它的描边天然就是「两条边」、填充就是路面，节点数与 0.9.0 的一条 stroke 相同。
        ///
        /// 宽度：net 记录里没有只读的车道数入口，所以按「主路 / 支路」两档（主路判据沿用长度分位），
        /// 并按地面比例尺夹一个下限 —— 不然远处的路会细到断线。
        /// </summary>
        private static void CollectRoads(List<Item> items, CaptureModel m, Proj p)
        {
            int ne = Math.Min(m.Edges.Count, kMaxRoads);
            if (ne <= 0) return;
            double maxLen = 0d;
            for (int i = 0; i < ne; i++) if (m.Edges[i].LengthM > maxLen) maxLen = m.Edges[i].LengthM;
            if (maxLen <= 0d) maxLen = 1d;

            for (int i = 0; i < ne; i++)
            {
                CaptureEdge e = m.Edges[i];
                if (e.StartNode < 0 || e.EndNode < 0 || e.StartNode >= m.Nodes.Count || e.EndNode >= m.Nodes.Count) continue;
                bool major = e.LengthM > maxLen * 0.55;
                string edgeColor = major ? ROAD_MAJOR_COLOR : ROAD_COLOR;
                double halfM = (major ? kRoadMajorM : kRoadMinorM) * 0.5d;
                double minHalf = 0.7d / Math.Max(1e-6, p.PxPerM);
                if (halfM < minHalf) halfM = minHalf;

                // 采样站：曲线走 cubic Bézier（与 CoverSvg 同一份曲线口径），直线取三点（中间那点才爬得住坡）
                double[] pathX, pathZ;
                if (e.Bezier != null && e.Bezier.Length >= 24)
                {
                    const int n = 7;
                    pathX = new double[n]; pathZ = new double[n];
                    for (int q = 0; q < n; q++)
                    {
                        double t = q / (double)(n - 1);
                        CubicBez(e.Bezier, t, out pathX[q], out pathZ[q]);
                    }
                }
                else
                {
                    CaptureNode a = m.Nodes[e.StartNode], b = m.Nodes[e.EndNode];
                    pathX = new double[] { a.X, (a.X + b.X) * 0.5d, b.X };
                    pathZ = new double[] { a.Z, (a.Z + b.Z) * 0.5d, b.Z };
                }
                int st = pathX.Length;

                var xs = new double[st * 2];
                var ys = new double[st * 2];
                double far = 0d, near = double.MaxValue;
                for (int q = 0; q < st; q++)
                {
                    int pi = q > 0 ? q - 1 : 0;
                    int ni = q < st - 1 ? q + 1 : st - 1;
                    double tx = pathX[ni] - pathX[pi], tz = pathZ[ni] - pathZ[pi];
                    double tl = Math.Sqrt(tx * tx + tz * tz);
                    if (tl < 1e-6) { tx = 1d; tz = 0d; tl = 1d; }
                    // 单位法向（水平面内）× 半宽：路的左右两边
                    double oxq = -tz / tl * halfM, ozq = tx / tl * halfM;
                    double wxL = pathX[q] + oxq, wzL = pathZ[q] + ozq;
                    double wxR = pathX[q] - oxq, wzR = pathZ[q] - ozq;
                    double sxL, syL, dL, sxR, syR, dR;
                    p.Map(wxL, p.Ground(wxL, wzL), wzL, out sxL, out syL, out dL);
                    p.Map(wxR, p.Ground(wxR, wzR), wzR, out sxR, out syR, out dR);
                    xs[q] = sxL; ys[q] = syL;
                    xs[2 * st - 1 - q] = sxR; ys[2 * st - 1 - q] = syR;
                    if (dL > far) far = dL;
                    if (dR > far) far = dR;
                    if (dL < near) near = dL;
                    if (dR < near) near = dR;
                }

                string fill = MixColor(edgeColor, SKY_BOTTOM, 0.25d + p.Fog(far) * 0.45d);
                string op = major ? "0.95" : "0.8";
                var sb = new StringBuilder(64 + 2 * st * 12);
                FlatPolygon(sb, xs, ys, 2 * st, fill, op, edgeColor, major ? "0.8" : "0.6", "0.9");
                // 排序键：落在「道路」这一带，带内按这条路最近的一端排（远的先画）。
                // 不再拿它去和楼比视深 —— 一条路横跨半张图却只有一个排序键，混排的结果就是样张里
                // 那一排压在楼上的悬空灰木板（根因与解法都写在 <see cref="kBandRoad"/> 那段）。
                items.Add(new Item { Key = kBandRoad * kBandStep + (near < 1e-3 ? 1e-3 : near) - kBiasRoad, Body = sb.ToString() });
            }
        }

        /// <summary>三次 Bézier 上取一点（8 个控制点 ×(x,y,z)，只用 x/z —— 与 CoverSvg 同一份曲线口径）。</summary>
        private static void CubicBez(double[] bz, double t, out double x, out double z)
        {
            // 八点是等距存的，取首、两个内分点、尾（下标 0/2/5/7）当三次曲线的四个控制点用：
            // 端点必须对齐，否则路带会在节点处断开或戳出去。
            double mt = 1d - t;
            double a0 = mt * mt * mt, a1 = 3 * mt * mt * t, a2 = 3 * mt * t * t, a3 = t * t * t;
            double x0 = bz[0], z0 = bz[2];
            double x1 = bz[6], z1 = bz[8];
            double x2 = bz[15], z2 = bz[17];
            double x3 = bz[21], z3 = bz[23];
            x = a0 * x0 + a1 * x1 + a2 * x2 + a3 * x3;
            z = a0 * z0 + a1 * z1 + a2 * z2 + a3 * z3;
        }

        // ================= 功能区（真实占地色块）=================

        /// <summary>
        /// 功能区的真实占地直接来自 <c>CaptureZoneBlock.SizeX/SizeZ</c>（单位 u，1u=8m）与 <c>DirX/DirY</c>：
        /// 画成贴地的色块，让「这一块是哪片小区」在楼还没尺寸的时候就已经看得出来。
        /// 一个块一个多边形、**不描边**（同一片功能区的块彼此共边，描边就是栅格缝），
        /// 颜色往地形色带插一点暖调 ⇒ 与地形同调，不像贴了张纸。
        /// </summary>
        private static void CollectZoneBlocks(List<Item> items, CaptureModel m, Proj p, Lattice l)
        {
            int nb = m.Blocks == null ? 0 : Math.Min(m.Blocks.Count, kMaxZoneBlocks);
            if (nb <= 0) return;
            bool clip = m.RingX != null && m.RingX.Length >= 3;
            double u = CatalogKit.CELL_EDGE_M;
            double lo = l == null ? 0d : l.Lo;
            double span = l == null ? 1d : Math.Max(1e-6, l.Hi - l.Lo);

            for (int i = 0; i < nb; i++)
            {
                CaptureZoneBlock b = m.Blocks[i];
                if (b == null) continue;
                if (b.SizeX <= 0 || b.SizeZ <= 0) continue;              // 尺寸读不到 = 连占地都不知道，不猜
                if (clip && !Inside(m, b.X, b.Z)) continue;
                double hx = Math.Min(600d, b.SizeX * u * 0.5d);
                double hz = Math.Min(600d, b.SizeZ * u * 0.5d);

                // 块的朝向：m_Direction 存的是局部 X 轴在世界 (x,z) 里的方向；全零就退回轴对齐
                double ax = b.DirX, az = b.DirY;
                double al = Math.Sqrt(ax * ax + az * az);
                if (al < 1e-6) { ax = 1d; az = 0d; al = 1d; }
                ax /= al; az /= al;

                var wx = new double[4];
                var wz = new double[4];
                var wy = new double[4];
                var ox = new double[] { -hx, hx, hx, -hx };
                var oz = new double[] { -hz, -hz, hz, hz };
                double avgH = 0d;
                var xs = new double[4];
                var ys = new double[4];
                double far = 0d, near = double.MaxValue;
                for (int k = 0; k < 4; k++)
                {
                    wx[k] = b.X + ox[k] * ax - oz[k] * az;
                    wz[k] = b.Z + ox[k] * az + oz[k] * ax;
                    wy[k] = SampleM(m, wx[k], wz[k]);
                    avgH += wy[k];
                }
                avgH *= 0.25d;
                for (int k = 0; k < 4; k++)
                {
                    double hh = wy[k] * p.Gain;
                    double sxk, syk, d;
                    p.Map(wx[k], hh, wz[k], out sxk, out syk, out d);
                    xs[k] = sxk; ys[k] = syk;
                    if (d > far) far = d;
                    if (d < near) near = d;
                }
                string fill = MixColor(TerrainColor((avgH - lo) / span), ZONE_TINT, 0.5d);
                fill = MixColor(fill, SKY_BOTTOM, p.Fog(far) * 0.45d);
                var sb = new StringBuilder(96);
                FlatPolygon(sb, xs, ys, 4, fill, "0.5", null, null, null);
                items.Add(new Item { Key = kBandZone * kBandStep + (near < 1e-3 ? 1e-3 : near) - kBiasZone, Body = sb.ToString() });  // 贴花色块：功能区这一带，带内按最近的一端排
            }
        }

        private static int CountBlocks(CaptureModel m)
        {
            if (m.Blocks == null) return 0;
            return Math.Min(m.Blocks.Count, kMaxZoneBlocks);
        }

        // ================= 建筑 / 道具 =================

        private static void CountObjects(CaptureModel m, ref int buildings, ref int props)
        {
            if (m.Objects == null) return;
            bool clip = m.RingX != null && m.RingX.Length >= 3;
            int no = Math.Min(m.Objects.Count, kMaxBuildings + kMaxProps);
            for (int i = 0; i < no; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null) continue;
                if (clip && !Inside(m, o.X, o.Z)) continue;
                if (o.Kind == "building") { if (buildings < kMaxBuildings) buildings++; }
                else if (o.Kind == "tree" || o.Kind == "prop") { if (props < kMaxProps) props++; }
            }
        }

        /// <summary>
        /// 建筑：**真实占地与真实楼高优先**，读不到（0 / 缺失 / 离谱）才退回 0.9.0 的视觉算法。
        /// 这是「像不像真实地图」的那一步 —— 一条街的楼不再是同一个方盒加种子抖动。
        ///
        /// 一栋楼 = 楼底假 AO + 朝相机的两个侧面 + 按真实占地数出来的亮窗 + 顶面（带分隔线）+ 女儿墙内圈。
        /// 侧面可见性不再靠「45° 象限下哪两条边朝相机」这套等距特权，而是**真的**跟相机位置做点乘，
        /// 所以偏航角不在整 45° 上时也不会多画或少画一个面。
        /// </summary>
        private static void CollectObjects(List<Item> items, CaptureModel m, Proj p, ulong seed, Light lt, Budget bud)
        {
            ulong s = seed * 6364136223846793005UL + 1442695040888963407UL;
            int no = Math.Min(m.Objects.Count, kMaxBuildings + kMaxProps);
            bool clip = m.RingX != null && m.RingX.Length >= 3;
            int drawnB = 0, drawnP = 0;

            for (int i = 0; i < no; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null) continue;
                s ^= (ulong)(i * 2654435761u + 1u);
                double r1 = (double)((s >> 17) & 0xFFFF) / 65535.0;
                double gy = p.HeightM(o.X, o.Z);                          // 未夸张的地表高（楼按真实米数立在上面）
                if (clip && !Inside(m, o.X, o.Z)) continue;               // 站在区外的楼不画（区界裁过的地形才是一整块）

                if (o.Kind == "building")
                {
                    if (drawnB >= kMaxBuildings) continue;
                    drawnB++;
                    DrawBuilding(items, m, p, o, i, r1, gy, lt, bud, seed);
                }
                else if (o.Kind == "tree" || o.Kind == "prop")
                {
                    if (drawnP >= kMaxProps) continue;
                    drawnP++;
                    if (!bud.Take(1)) continue;
                    double wy = gy * p.Gain;
                    double x = p.X(o.X, wy, o.Z), y = p.Y(o.X, wy, o.Z);
                    double depth = p.Depth(o.X, wy, o.Z);
                    double sz = o.Kind == "tree" ? 3.2 : 2.0;
                    string col = MixColor(o.Kind == "tree" ? "#4f9d5d" : "#9fc7e8", SKY_BOTTOM, p.Fog(depth) * 0.5d);
                    var sb = new StringBuilder(96);
                    sb.Append("<polygon points=\"")
                      .Append(N(x)).Append(',').Append(N(y - sz))
                      .Append(' ').Append(N(x - sz * 0.7)).Append(',').Append(N(y))
                      .Append(' ').Append(N(x + sz * 0.7)).Append(',').Append(N(y))
                      .Append("\" fill=\"").Append(col).Append("\" fill-opacity=\"0.85\"/>");
                    items.Add(new Item { Key = depth - kBiasProp, Body = sb.ToString() });
                }
            }
        }

        private static void DrawBuilding(List<Item> items, CaptureModel m, Proj p, CaptureObject o,
                                        int objIdx, double r1, double gy, Light lt, Budget bud, ulong seed)
        {
            // ---- 尺寸：真实优先，读不到一律退回视觉算法（**绝不能画出一栋零高度 / 没有占地的楼**）----
            bool realFoot = o.SizeXM > 0d && o.SizeZM > 0d;
            bool realHeight = o.HeightM > 0d;
            double fx, fz, yaw;
            if (realFoot)
            {
                fx = Clampd(o.SizeXM, kMinFootM, p.FootLimit);
                fz = Clampd(o.SizeZM, kMinFootM, p.FootLimit);
                yaw = YawOf(o);
            }
            else
            {
                // 兜底地盘按**屏幕像素**给（再除以地面比例尺换回米）：7px 宽配 7~22px 高，视觉上才像房子
                double halfM = Math.Max(2.0d, kMinFootPx * 0.5d / Math.Max(1e-6, p.PxPerM));
                fx = fz = halfM * 2d;
                yaw = 0d;
            }
            double hM = realHeight
                ? Clampd(o.HeightM, kMinHeightM, p.HeightLimit)
                : p.MetersFor(kBldMinPx + r1 * (kBldMaxPx - kBldMinPx));
            if (hM < 1.0d) hM = 1.0d;

            // 四个角（绕环 A→B→C→D 与地形格同向 ⇒ 外法线还是 (ez,−ex) 那套）
            double hx = fx * 0.5d, hz = fz * 0.5d;
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            var ox = new double[] { -hx, hx, hx, -hx };
            var oz = new double[] { -hz, -hz, hz, hz };
            var wx = new double[4];
            var wz = new double[4];
            var baseY = new double[4];
            for (int k = 0; k < 4; k++)
            {
                wx[k] = o.X + ox[k] * cy - oz[k] * sy;
                wz[k] = o.Z + ox[k] * sy + oz[k] * cy;
                baseY[k] = SampleM(m, wx[k], wz[k]) * p.Gain;    // 底面跟着地表走（坡上的楼不悬空也不埋半截）
            }
            var px = new double[4];   // 檐口（楼顶四角）
            var py = new double[4];
            var qx = new double[4];   // 勒脚（楼底四角）
            var qy = new double[4];
            double near = double.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                double wyTop = baseY[k] + hM;                    // 顶面是平的：底面跟着坡、檐口齐高
                px[k] = p.X(wx[k], wyTop, wz[k]);
                py[k] = p.Y(wx[k], wyTop, wz[k]);
                double dBase;
                p.Map(wx[k], baseY[k], wz[k], out qx[k], out qy[k], out dBase);
                if (dBase < near) near = dBase;
            }
            // 排序键：**楼底四角里最近的那个**。拿楼高中点或最远点排都会出错 ——
            // 中点排法把高塔判成「更远的东西」，塔身被它前面的地皮整段埋掉；
            // 最远点排法又让楼站着的格子后画出来，把楼的下半截盖掉。这是透视改造最容易踩的一个坑。
            if (near < 1e-3) near = 1e-3;
            double depth = near;
            double fog = p.Fog(near);

            string roof = ROOF_COLORS[(int)(r1 * ROOF_COLORS.Length) % ROOF_COLORS.Length];
            string wall = ShadeColor(roof, 0.74d);
            roof = MixColor(roof, SKY_BOTTOM, fog * 0.45d);
            wall = MixColor(wall, SKY_BOTTOM, fog * 0.45d);

            var sb = new StringBuilder(512);

            // ---- 楼底假 AO：贴地往背光那一侧推一点的一块暗影（没有真阴影管线，观感先赢一半）----
            if (bud.Take(1))
            {
                double push = Math.Max(fx, fz) * 0.22d;
                double shx = -lt.X * push, shz = -lt.Z * push;
                var ax = new double[4];
                var ay = new double[4];
                for (int k = 0; k < 4; k++)
                {
                    double wx2 = wx[k] + shx + ox[k] * 0.12d, wz2 = wz[k] + shz + oz[k] * 0.12d;
                    double wy = SampleM(m, wx2, wz2) * p.Gain + 0.15d;
                    ax[k] = p.X(wx2, wy, wz2);
                    ay[k] = p.Y(wx2, wy, wz2);
                }
                FlatPolygon(sb, ax, ay, 4, SHADOW_COLOR, "0.3", null, null, null);
            }

            // ---- 侧面（朝向相机的那些）+ 按真实占地数出来的亮窗 ----
            for (int k = 0; k < 4; k++)
            {
                int n2 = (k + 1) & 3;
                double midX = (wx[k] + wx[n2]) * 0.5d, midZ = (wz[k] + wz[n2]) * 0.5d;
                if (!p.FacesCamera(wx[k], wz[k], wx[n2], wz[n2], midX, midZ)) continue;

                double ex = wx[n2] - wx[k], ez = wz[n2] - wz[k];
                double el = Math.Sqrt(ex * ex + ez * ez);
                if (el < 1e-6) continue;
                double nx = ez / el, nz = -ex / el;
                double dot = nx * lt.X + nz * lt.Z;
                if (dot < 0d) dot = 0d; else if (dot > 1d) dot = 1d;
                string face = ShadeColor(wall, 0.55 + 0.6d * dot);

                Poly(sb, px[k], py[k], px[n2], py[n2], qx[n2], qy[n2], qx[k], qy[k], face, null);

                double faceWpx = Math.Abs(px[n2] - px[k]) + Math.Abs(py[n2] - py[k]) * 0.5d;
                double faceHpx = Math.Abs(qy[k] - py[k]);
                DrawWindows(sb, px[k], py[k], px[n2], py[n2], qx[k], qy[k], qx[n2], qy[n2],
                            el, hM, faceWpx, faceHpx, objIdx, k, seed, bud);
            }

            // ---- 顶面 + 楼顶分隔线 + 女儿墙内圈 ----
            Poly(sb, px[0], py[0], px[1], py[1], px[2], py[2], px[3], py[3], roof, ShadeColor(roof, 0.6d));
            double roofPx = Math.Abs(px[1] - px[0]) + Math.Abs(px[2] - px[1]);
            if (roofPx > 7.0d && bud.Take(1))
            {
                double cxp = (px[0] + px[1] + px[2] + px[3]) * 0.25d;
                double cyp = (py[0] + py[1] + py[2] + py[3]) * 0.25d;
                var ix = new double[4];
                var iy = new double[4];
                for (int k = 0; k < 4; k++)
                {
                    ix[k] = cxp + (px[k] - cxp) * 0.76d;
                    iy[k] = cyp + (py[k] - cyp) * 0.76d;
                }
                FlatPolygon(sb, ix, iy, 4, ShadeColor(roof, 1.12d), "0.85", null, null, null);
            }

            items.Add(new Item { Key = depth - kBiasBuilding, Body = sb.ToString() });
        }

        /// <summary>
        /// 亮窗：格数由**真实占地与真实楼高**算（不是固定值 —— 20m 宽的和 60m 宽的不该是一样多的窗），
        /// 再按屏幕尺寸与节点预算各夹一道；每个窗是透视面上的一个四边形（不是矩形），才贴得住那面墙。
        /// </summary>
        private static void DrawWindows(StringBuilder sb, double tx0, double ty0, double tx1, double ty1,
                                       double bx0, double by0, double bx1, double by1,
                                       double faceM, double hM, double faceWpx, double faceHpx,
                                       int objIdx, int face, ulong seed, Budget bud)
        {
            if (faceWpx < 5.0d || faceHpx < 5.0d) return;
            int cols = (int)Math.Round(faceM / 7.0d);
            int rows = (int)Math.Round(hM / 4.5d);
            if (cols < 1) cols = 1; else if (cols > 4) cols = 4;
            if (rows < 1) rows = 1; else if (rows > 5) rows = 5;
            while (cols > 1 && faceWpx / cols < 2.4d) cols--;
            while (rows > 1 && faceHpx / rows < 2.6d) rows--;
            int want = cols * rows;
            if (want > kMaxWindowsPerBuilding) want = kMaxWindowsPerBuilding;
            int allowed = want < bud.Left ? want : bud.Left;
            if (allowed <= 0) return;

            int drawn = 0;
            double wx0, wy0, wx1, wy1, wx2, wy2, wx3, wy3;
            for (int r = 0; r < rows && drawn < allowed; r++)
            {
                for (int c = 0; c < cols && drawn < allowed; c++)
                {
                    if (!LitWindow(objIdx, face, r, c, seed)) continue;      // 全是亮窗就成了贴片
                    double s0 = (c + 0.30d) / cols, s1 = (c + 0.70d) / cols;
                    double t0 = (r + 0.32d) / rows, t1 = (r + 0.68d) / rows;
                    FacePoint(tx0, ty0, tx1, ty1, bx0, by0, bx1, by1, s0, t0, out wx0, out wy0);
                    FacePoint(tx0, ty0, tx1, ty1, bx0, by0, bx1, by1, s1, t0, out wx1, out wy1);
                    FacePoint(tx0, ty0, tx1, ty1, bx0, by0, bx1, by1, s1, t1, out wx2, out wy2);
                    FacePoint(tx0, ty0, tx1, ty1, bx0, by0, bx1, by1, s0, t1, out wx3, out wy3);
                    Poly(sb, wx0, wy0, wx1, wy1, wx2, wy2, wx3, wy3, WINDOW_LIT, null);
                    drawn++;
                    bud.Left--;
                }
            }
        }

        /// <summary>
        /// 这一扇（objIdx 号物体的第 face 面、第 row 行第 col 列）亮不亮灯。
        /// 哈希只吃「下标 + 种子」，不吃预算 ⇒ 预算怎么变，亮的窗还是同一批（同种子逐字节稳定的前提）。
        /// </summary>
        private static bool LitWindow(int objIdx, int face, int row, int col, ulong seed)
        {
            uint h = (uint)objIdx * 2654435761u ^ (uint)(face * 40503) ^ (uint)(row * 8191 + col * 131071) ^ (uint)seed;
            h ^= h >> 15;
            h *= 2246822519u;
            h ^= h >> 13;
            return (h & 0xFFFFu) < 0x6666u;        // 约 4 成亮着
        }

        /// <summary>四边面（檐口两点 + 勒脚两点）上按 (s,t) 取屏幕点：窗口要跟着透视面走，画成矩形就飘了。</summary>
        private static void FacePoint(double tx0, double ty0, double tx1, double ty1,
                                      double bx0, double by0, double bx1, double by1,
                                      double s, double t, out double x, out double y)
        {
            double xt = tx0 + (tx1 - tx0) * s;
            double yt = ty0 + (ty1 - ty0) * s;
            double xb = bx0 + (bx1 - bx0) * s;
            double yb = by0 + (by1 - by0) * s;
            x = xt + (xb - xt) * t;
            y = yt + (yb - yt) * t;
        }

        /// <summary>四元数里取偏航（绕 Y 的转角）。没有旋转信息就是 0 ⇒ 轴对齐，跟 0.9.0 一样稳。</summary>
        private static double YawOf(CaptureObject o)
        {
            double qx = o.Qx, qy = o.Qy, qz = o.Qz, qw = o.Qw;
            double n = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (n < 1e-6) return 0d;
            qx /= n; qy /= n; qz /= n; qw /= n;
            double y = Math.Atan2(2d * (qw * qy + qx * qz), 1d - 2d * (qy * qy + qx * qx));
            if (double.IsNaN(y) || double.IsInfinity(y)) return 0d;
            return y;
        }

        // ================= 底层小工具 =================

        private static void Poly(StringBuilder sb,
            double x1, double y1, double x2, double y2, double x3, double y3, double x4, double y4,
            string fill, string stroke)
        {
            sb.Append("<polygon points=\"")
              .Append(N(x1)).Append(',').Append(N(y1)).Append(' ')
              .Append(N(x2)).Append(',').Append(N(y2)).Append(' ')
              .Append(N(x3)).Append(',').Append(N(y3)).Append(' ')
              .Append(N(x4)).Append(',').Append(N(y4))
              .Append("\" fill=\"").Append(fill).Append("\"");
            if (!string.IsNullOrEmpty(stroke)) sb.Append(" stroke=\"").Append(stroke).Append("\" stroke-width=\"0.6\"");
            sb.Append("/>");
        }

        /// <summary>任意点数的多边形（路带 / 水体 / 功能区色块走它）。fillOpacity 传 null 就是完全不透明。</summary>
        private static void FlatPolygon(StringBuilder sb, double[] xs, double[] ys, int n,
                                        string fill, string fillOpacity, string stroke, string strokeWidth, string strokeOpacity)
        {
            sb.Append("<polygon points=\"");
            for (int i = 0; i < n; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(N(xs[i])).Append(',').Append(N(ys[i]));
            }
            sb.Append("\" fill=\"").Append(fill).Append("\"");
            if (!string.IsNullOrEmpty(fillOpacity)) sb.Append(" fill-opacity=\"").Append(fillOpacity).Append("\"");
            if (!string.IsNullOrEmpty(stroke))
            {
                sb.Append(" stroke=\"").Append(stroke).Append("\" stroke-width=\"")
                  .Append(string.IsNullOrEmpty(strokeWidth) ? "0.6" : strokeWidth).Append("\"");
                if (!string.IsNullOrEmpty(strokeOpacity)) sb.Append(" stroke-opacity=\"").Append(strokeOpacity).Append("\"");
            }
            sb.Append("/>");
        }

        /// <summary>坐标一律保留 1 位小数（与 CoverSvg.N 同口径：再细就是白费字节）。</summary>
        private static string N(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            return v.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }
}
