using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「3D 矢量面貌图」v0.12.0 —— 上传视图左边那块大图（作者点名「直接用3D矢量图」）。
    ///
    /// <b>为什么有这一份</b>：0.11.0 曾经把整条 SVG 渲染路撤掉、改截游戏画面（DistrictShot）。
    /// 作者实机看过之后定案：「我觉得截图效果还不如 3D 矢量图。你上个 3D 图的 SVG 渲染代码再优化优化，
    /// 不要有像素感，建筑方向、建筑占地尺寸、建筑高度、河流、植被都再提升一下水平，好多元素都没显示，
    /// 建筑内部道路不要显示，道路宽度、桥梁跟游戏实际要一样，建筑建模尽量一样，做不到一样就方块，
    /// 长度高度一样就行。」于是这一版把它请回来，并逐条对着那几句话改。
    ///
    /// <b>相对 0.10.0 那一版，这一版真正变了什么（每条都有采集侧的凭据）</b>
    ///  ① <b>不再有像素感</b>：地形栅格每边从 44 提到 128（按内容自适应，最多 128×128 面片），
    ///     且每格四角各取该角高程 —— 相邻面片共用顶点，斜面连续、没有台阶。
    ///     0.10.0 那版解算时把地形按「整倍数降采样」压到 44 格，845px 宽上一格近 19px，
    ///     那就是作者看到的「像素块」。
    ///  ② <b>河流/水面是真的</b>：读 <c>CaptureModel.WaterDepthCm</c>（采集侧从
    ///     <c>WaterSystem.GetDepths()</c> 拿的 **CPU 侧真实水深**）。0.10.0 只能按地形洼地猜，
    ///     猜出来的水面盖在楼上，所以那一版宁可整层不画 —— 现在不猜了。
    ///  ③ <b>道路宽度是真的</b>：读 <c>CaptureAsset.NetWidthM</c>（prefab 的
    ///     <c>NetGeometryData.m_DefaultWidth</c>）与 <c>NetElevatedWidthM</c>。
    ///     0.10.0 按「线段长度 > 最长的 55%」判主次干道 —— 一条短的主干道会被画得比长小巷还细。
    ///  ④ <b>桥梁按真实高程抬起来</b>：贝塞尔控制点带真实 y（<c>Bezier</c> 的每三元组第二个分量），
    ///     高架段用 <c>NetElevatedWidthM</c> 画宽、并按世界 y 抬到空中，不再一路贴在 0 高度。
    ///  ⑤ <b>不画建筑内部道路</b>：只画属于路网（<c>CaptureAsset.Kind=="net"</c>）的边；
    ///     路段落在建筑占地轮廓内的部分直接跳过（见 <see cref="InsideAnyBuildingFootprint"/>）。
    ///  ⑥ <b>植被单独一层</b>：<c>Kind=="tree"</c> 的物体画成锥形/球形树冠 + 树干，不再是「小方块」。
    ///  ⑦ <b>建筑方向是真的</b>：四元数 <c>Qx..Qw</c> 解出 yaw，楼体按真实朝向摆放（0.10.0 也做了，
    ///     这一版把「占地长宽按局部轴」这条落实：SizeXM 沿楼体局部 X，旋转之后才对）。
    ///  ⑧ <b>做不到一样就画等尺寸方块</b>：读不到真实尺寸的建筑画成**底面 = 真实占地、
    ///     高度 = 同类楼的中位数**的方盒 —— 这是作者那句话的字面意思，不是随便给个方块。
    ///
    /// 纯逻辑、一个游戏类型都不碰 ⇒ tests/t3 能离线造 CaptureModel 把图产出来验（见 t3 的 [VizSvg] 组）。
    /// 写出的 SVG 特性限在 Cohtml 吃得下的那一份：svg/defs/linearGradient/stop/g/rect/polygon/path
    /// + fill / fill-opacity / stroke / stroke-width / stroke-opacity / stroke-linejoin / stroke-linecap。
    /// 图里**一个玩家字符都不画**（字体回退链在零售版没有凭据，见 README 机器事实表那条）。
    /// </summary>
    public static class VizSvg
    {
        // ---------------- 画布 ----------------
        /// <summary>画布宽（rem）。与 .bph-up-canvas 的 845rem 一致，1:1 落屏不用缩放。</summary>
        public const int kWidth = 845;
        /// <summary>
        /// 画布高（rem）。v0.13.0 需求 6：**外框一律 16:9**（作者：「所有界面的蓝图、3D图、封面、截图
        /// 的外宽比例都改为16:9」）⇒ 845 / 16 × 9 = 475.3，取 475。CSS 那一侧同值（.bph-up-canvas）。
        /// </summary>
        public const int kHeight = 475;

        // ---------------- 相机 ----------------
        /// <summary>
        /// 俯仰角（度）。48° 是这一版量出来的：画布是 845×520（宽高比 1.63），而一块方形区在 55° 下
        /// 投出来是 1.22（宽/高）—— 高度受限，两边留出大片空白（实拍里内容只占 68% 宽）。
        /// 压低到 48° 之后投影更「横」，宽高比接近画布，同样的内容能画大一圈，
        /// 而且更接近人看 3D 地图的视角（看得见屋顶，也看得见立面）。
        /// </summary>
        private const double kPitchDeg = 48.0;
        /// <summary>相机距离 = 内容对角线 × 这个倍数（太近会切边，太远画面缩成一小块）。</summary>
        private const double kCamDistMul = 2.4;

        // ---------------- 地形（需求 6 的「不要有像素感」）----------------
        /// <summary>
        /// 地形每边最多几格。
        ///
        /// <b>为什么不再是「越多越好」</b>：v0.12.0 第一版把 44 提到 128 想消灭格子感，实拍出来
        /// 格子**反而更明显** —— 因为每一格是用自己的平均高程算颜色，相邻格的色差在格子边界上
        /// 连成一张网（那正是「像素感」的真身，不是分辨率不够）。845px / 128 ≈ 6.6px 一格，
        /// 边界又密又清楚，比 19px 一格更难看。
        ///
        /// 正解是**让颜色连续**：明暗改成由「平滑后的法线」给（见 <see cref="SmoothedNormal"/>，
        /// 用半径 2 格的中央差分），相邻格的法线几乎一样 ⇒ 色差小于 1 个色阶 ⇒ 边界看不见。
        /// 颜色连续之后 64 格就够（4096 个面片，节点预算也回来了），分辨率不再是观感瓶颈。
        /// </summary>
        public const int kTerrainCellsMax = 64;
        /// <summary>地形面片总数的硬闸。64² = 4096，留足余量给大区降采样。</summary>
        public const int kMaxTerrainQuads = 8000;

        /// <summary>
        /// 地形色阶档数。13 档是权衡出来的：档太少（5~6）平原被压成两三种颜色，山看着像贴纸；
        /// 档太多（40+）相邻档色差太小、合并率掉下去，面片数又回去了。
        /// 13 档在 845×520 上大约每档差 9~12 个色阶，**看得出层次、看不出格子**。
        /// </summary>
        private const int kColorLevels = 13;

        /// <summary>
        /// 明暗档数。与 <see cref="kColorLevels"/> 相乘就是地形色桶总数（13×4 = 52）。
        /// 4 档足够表现「迎光坡 / 背光坡」的差别，又不会让桶太碎（桶数越多合并率越低、面片越多）。
        /// </summary>
        private const int kShadeLevels = 4;

        /// <summary>起伏增益：把相对高程放大到画面同看得见（真高程差往往只有几米）。</summary>
        private const double kReliefTargetPx = 54.0;
        private const double kMaxReliefGain = 3.0;
        private const double kMaxReliefPx = 190.0;

        /// <summary>光照：固定方位（不吃种子）—— 同一块地反复看，山脊与背光面不该换边。</summary>
        private const double kLightElevDeg = 52.0;

        // ---------------- 预算 ----------------
        public const int kMaxTerrainCells = kTerrainCellsMax;
        public const int kMaxZoneBlocks = 700;
        public const int kMaxWaterBodies = 8;        // v0.12.0：真实水深 ⇒ 允许更多独立水体（湖+河+支流）
        public const int kMaxRoads = 900;
        public const int kMaxBuildings = 700;
        public const int kMaxProps = 260;
        public const int kMaxTrees = 420;            // 需求 6：植被单独一层，预算比 0.10.0 的「道具」多

        // ---------------- 颜色 ----------------
        private const string TERRAIN_LO = "#3f6b3a";     // 低处（谷底）
        private const string TERRAIN_HI = "#8e9a63";     // 高处（山脊）
        private const string TERRAIN_ROCK = "#7a7566";   // 陡坡露岩
        // v0.13.0 需求 7：水色跨度拉开 —— 上一版浅/深只差一点，整片水看起来像一块蓝板。
        // 现在浅滩接近青绿、深水明显发暗，配合下面的"浅色岸边"，一眼能看出哪里是岸。
        /// <summary>
        /// 水面颜色分几档（v0.13.0 需求 7）：量化到同一档的相邻格**逐格同色**，格边界因此彻底消失，
        /// 剩下的分界沿着深度等值线走（像测深图）。档数太少会变成明显的同心色块，太多则挡不住格网。
        /// </summary>
        public const int kWATER_BANDS = 10;

        public const string WATER_DEEP = "#0d2c47";
        public const string WATER_SHALLOW = "#4a9dbf";
        private const string ROAD_COLOR = "#4a5158";
        private const string ROAD_MAJOR_COLOR = "#3e444b";
        private const string ROAD_BRIDGE_COLOR = "#5a6068";
        /// <summary>墙面基色（v0.13.0 需求 7：与屋顶、与背光面的对比度由下面的常量决定，t3 直接引用它们）。</summary>
        public const string BUILDING_WALL = "#b6b9bd";
        // v0.13.0 需求 7：屋顶比墙**亮**一档（俯角 48° 下玩家主要看见屋顶；上一版屋顶比墙暗，
        // 于是整栋楼糊成一个中灰块）。两档交替只为让相邻的楼能分开，不表示建筑类型。
        public const string BUILDING_ROOF = "#d6d9dc";
        public const string BUILDING_ROOF_ALT = "#c9c3b9";
        /// <summary>向阳墙面的明暗系数（背光是 <see cref="kWallShadeMin"/>）。跨度要够大才不像折纸。</summary>
        public const double kWallShadeMax = 1.04;
        public const double kWallShadeMin = 0.62;
        private const string TREE_CANOPY = "#2f5f33";
        private const string TREE_CANOPY_ALT = "#3d6f3c";
        private const string TREE_TRUNK = "#4a3a2a";
        private const string ZONE_COLOR = "#4a6f4a";
        private const string EDGE_COLOR = "#7ad3f5";

        // ---------------- 数据结构 ----------------

        /// <summary>一个待画的图元：屏幕空间多边形 + 视深（排序用）+ 填充/描边。</summary>
        private sealed class Item
        {
            public double Depth;             // 视深（越大越远，先画）
            public double[] Xs, Ys;          // 屏幕坐标（rem）
            public string Fill;
            public double FillOpacity = 1.0;
            public string Stroke;
            public double StrokeWidth;
            public double StrokeOpacity = 1.0;
            public int Order;                // 同深度时的稳定次序：地形 → 水 → 功能 → 路 → 楼 → 树
        }

        /// <summary>投影后的相机：把世界 (x,y,z) 投到屏幕。</summary>
        private sealed class Proj
        {
            public double Cx, Cz, Y0;        // 相机中心（世界）
            public double Yaw, Pitch, Dist;
            public double Scale;             // 世界米 → 屏幕 rem
            public double ScreenCx, ScreenCy;
            public double ReliefGain = 1.0;  // y 方向的额外放大（只看起伏时用）

            public void Project(double wx, double wy, double wz, out double sx, out double sy, out double depth)
            {
                double dx = wx - Cx, dz = wz - Cz, dy = (wy - Y0) * ReliefGain;
                double cy = Math.Cos(Yaw), sy0 = Math.Sin(Yaw);
                double rx = dx * cy - dz * sy0;
                double rz = dx * sy0 + dz * cy;
                double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch);
                // 视深：绕俯仰再转一次，rz 进屏幕前的一条轴
                depth = rz * cp + dy * sp + Dist;
                if (depth < 1e-4) depth = 1e-4;
                double vy = -dy * cp + rz * sp;
                double f = Dist * Scale / depth;
                sx = ScreenCx + rx * f;
                sy = ScreenCy - vy * f;
            }
        }

        /// <summary>一个 Item 追加器：省得每处都手搓数组。</summary>
        private sealed class Sink
        {
            public readonly List<Item> Items = new List<Item>();

            public void Poly(int order, double depth, double[] xs, double[] ys, int n,
                string fill, double fillOpacity, string stroke, double strokeWidth, double strokeOpacity)
            {
                if (n < 3) return;
                double[] px = new double[n], py = new double[n];
                for (int i = 0; i < n; i++) { px[i] = xs[i]; py[i] = ys[i]; }
                Items.Add(new Item
                {
                    Order = order,
                    Depth = depth,
                    Xs = px,
                    Ys = py,
                    Fill = fill,
                    FillOpacity = fillOpacity,
                    Stroke = stroke,
                    StrokeWidth = strokeWidth,
                    StrokeOpacity = strokeOpacity,
                });
            }

            public void Line(int order, double depth, double x1, double y1, double x2, double y2,
                string stroke, double width, double opacity)
            {
                Items.Add(new Item
                {
                    Order = order,
                    Depth = depth,
                    Xs = new double[] { x1, x2 },
                    Ys = new double[] { y1, y2 },
                    Fill = null,
                    Stroke = stroke,
                    StrokeWidth = width,
                    StrokeOpacity = opacity,
                });
            }
        }

        // 绘制次序（同深度时用）：小的先画
        private const int ORD_TERRAIN = 10;
        private const int ORD_WATER = 20;
        private const int ORD_ZONE = 30;
        private const int ORD_ROAD = 40;
        private const int ORD_TREE = 60;
        private const int ORD_BUILDING = 70;
        private const int ORD_EDGE = 90;

        // ---------------- 入口 ----------------

        /// <summary>
        /// 出一张面貌图。<paramref name="seed"/> 只驱动**表现层**（相机偏航、光照微调、
        /// 以及读不到真实尺寸时的视觉高度），地形/水/路/楼的真数据一个字都不改。
        /// </summary>
        public static string Build(CaptureModel m, ulong seed)
        {
            if (m == null || m.IsEmpty) return BuildEmpty(seed);

            Lattice lat = BuildLattice(m);
            double cx = (m.MinX + m.MaxX) * 0.5;
            double cz = (m.MinZ + m.MaxZ) * 0.5;
            // 偏航由种子挑（四个象限，转 72° 一档）：同一块地每次看角度不同，但地貌一致
            double yaw = ((seed % 5) * 72.0 + 18.0) * Math.PI / 180.0;

            Proj p = Fit(m, lat, cx, cz, yaw);

            Sink sink = new Sink();
            List<int> inside = InsideQuads(m, lat);
            Light lt = new Light(seed);

            DrawTerrain(sink, m, p, lat, inside, lt);
            CollectWater(sink, m, p, lat, inside);
            CollectZoneBlocks(sink, m, p, lat);
            CollectRoads(sink, m, p);
            CollectTrees(sink, m, p, seed, lt);
            CollectObjects(sink, m, p, seed, lt);
            CollectDistrictEdge(sink, m, p);

            return Render(sink.Items, m, seed);
        }

        /// <summary>没有内容时那张占位图（一句话都不写文字：图里的字没有字体凭据）。</summary>
        private static string BuildEmpty(ulong seed)
        {
            StringBuilder sb = new StringBuilder(2048);
            sb.Append(Header(kWidth, kHeight));
            sb.Append("<rect width=\"").Append(kWidth).Append("\" height=\"").Append(kHeight)
              .Append("\" fill=\"#0d151f\"/>");
            // 一层很淡的网格，让人看出「这里本来要画点什么」
            sb.Append("<g stroke=\"#ffffff\" stroke-opacity=\"0.045\" stroke-width=\"0.6\">");
            for (int i = 1; i < 8; i++)
            {
                double x = kWidth * i / 8.0;
                sb.Append("<path d=\"M").Append(N(x)).Append(" 0 V").Append(kHeight).Append("\"/>");
            }
            for (int i = 1; i < 5; i++)
            {
                double y = kHeight * i / 5.0;
                sb.Append("<path d=\"M0 ").Append(N(y)).Append(" H").Append(kWidth).Append("\"/>");
            }
            sb.Append("</g>");
            sb.Append("</svg>");
            return sb.ToString();
        }

        // ---------------- 栅格 ----------------

        /// <summary>
        /// 地形栅格：把采集侧那套「u 格」的采样数据整理成绘制用的网格。
        /// 网格分辨率**就近取采集分辨率**，上限 <see cref="kTerrainCellsMax"/>；
        /// 超过面片预算就整倍数降采样（宁可略粗，也不让一张图卡住面板）。
        /// </summary>
        private sealed class Lattice
        {
            public int Nx, Ny;
            public double OriginX, OriginZ, StepM;
            public double[] H;               // (Nx+1)*(Ny+1) 顶点高程（米，相对中心）
            public double[] Depth;           // 同顶点数的水深（米）；没有水时 null
            public bool AnyWater;
        }

        private static Lattice BuildLattice(CaptureModel m)
        {
            Lattice l = new Lattice();
            int srcNx = Math.Max(1, m.TerrainNx);
            int srcNy = Math.Max(1, m.TerrainNy);

            // 目标格数：尽量用满采集分辨率，但不超过上限、也不超过面片预算
            int nx = Math.Min(srcNx, kTerrainCellsMax);
            int ny = Math.Min(srcNy, kTerrainCellsMax);
            while ((long)nx * ny > kMaxTerrainQuads && (nx > 8 || ny > 8))
            {
                if (nx >= ny) nx = Math.Max(8, nx / 2); else ny = Math.Max(8, ny / 2);
            }

            l.Nx = nx; l.Ny = ny;
            l.OriginX = m.TerrainOriginX;
            l.OriginZ = m.TerrainOriginZ;
            // 采集步长 × 降采样倍率 = 绘制步长（保证覆盖同一个世界范围）
            l.StepM = m.TerrainStepM * (srcNx / (double)nx);

            // 顶点值：双线性取自采集栅格（只在格心有点，这里读格心、四角插值交给面片）
            l.H = new double[(nx + 1) * (ny + 1)];
            l.Depth = m.HasWater ? new double[(nx + 1) * (ny + 1)] : null;
            for (int j = 0; j <= ny; j++)
            {
                for (int i = 0; i <= nx; i++)
                {
                    double wx = l.OriginX + i * l.StepM;
                    double wz = l.OriginZ + j * l.StepM;
                    l.H[j * (nx + 1) + i] = SampleM(m, wx, wz);
                    if (l.Depth != null)
                    {
                        double d = SampleDepthM(m, wx, wz);
                        l.Depth[j * (nx + 1) + i] = d;
                        if (d > 0.02) l.AnyWater = true;
                    }
                }
            }
            if (l.Depth != null && !l.AnyWater) l.Depth = null;
            return l;
        }

        /// <summary>在某世界点读地形相对高程（米）。落在采集栅格外就取最近的边界值。</summary>
        private static double SampleM(CaptureModel m, double wx, double wz)
        {
            int nx = m.TerrainNx, ny = m.TerrainNy;
            if (nx < 1 || ny < 1) return 0d;
            int listN = m.TerrainDeltasCm.Count;
            if (listN < nx * ny) ny = listN / Math.Max(1, nx);
            if (ny < 1) return 0d;

            double fx = (wx - m.TerrainOriginX) / Math.Max(1e-6, m.TerrainStepM);
            double fz = (wz - m.TerrainOriginZ) / Math.Max(1e-6, m.TerrainStepM);
            int i0 = (int)Math.Floor(fx), j0 = (int)Math.Floor(fz);
            double tx = fx - i0, tz = fz - j0;
            double h00 = CellH(m, i0, j0, nx, ny);
            double h10 = CellH(m, i0 + 1, j0, nx, ny);
            double h01 = CellH(m, i0, j0 + 1, nx, ny);
            double h11 = CellH(m, i0 + 1, j0 + 1, nx, ny);
            return (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
        }

        private static double CellH(CaptureModel m, int i, int j, int nx, int ny)
        {
            if (i < 0) i = 0; else if (i >= nx) i = nx - 1;
            if (j < 0) j = 0; else if (j >= ny) j = ny - 1;
            int idx = j * nx + i;
            if (idx < 0 || idx >= m.TerrainDeltasCm.Count) return 0d;
            return m.TerrainDeltasCm[idx] / 100.0;
        }

        /// <summary>
        /// 在某世界点读真实水深（米）。没水数据就是 0。
        ///
        /// <b>v0.13.0 需求 7：这里必须是<u>双线性</u>，不能取最近格。</b>
        /// 上一版用的是 <c>Math.Round</c>（最近格），于是顶点上的水深是一级一级的台阶 ⇒
        /// 等值线插值只能在台阶之间连着走，河岸画出来是**马赛克**（作者那句「非常像素风」的另一半）。
        /// 改成与高程同一套双线性之后，相邻顶点深度连续，等值线跨越点自然连成一条斜线。
        /// </summary>
        private static double SampleDepthM(CaptureModel m, double wx, double wz)
        {
            if (!m.HasWater) return 0d;
            int nx = m.TerrainNx, ny = m.TerrainNy;
            if (nx < 1 || ny < 1) return 0d;
            if (m.WaterDepthCm.Count < nx * ny) return 0d;

            double fx = (wx - m.TerrainOriginX) / Math.Max(1e-6, m.TerrainStepM);
            double fz = (wz - m.TerrainOriginZ) / Math.Max(1e-6, m.TerrainStepM);
            int i0 = (int)Math.Floor(fx), j0 = (int)Math.Floor(fz);
            double tx = fx - i0, tz = fz - j0;
            if (tx < 0) tx = 0; else if (tx > 1) tx = 1;
            if (tz < 0) tz = 0; else if (tz > 1) tz = 1;
            double d00 = CellDepth(m, i0, j0, nx, ny);
            double d10 = CellDepth(m, i0 + 1, j0, nx, ny);
            double d01 = CellDepth(m, i0, j0 + 1, nx, ny);
            double d11 = CellDepth(m, i0 + 1, j0 + 1, nx, ny);
            return (d00 * (1 - tx) + d10 * tx) * (1 - tz) + (d01 * (1 - tx) + d11 * tx) * tz;
        }

        private static double CellDepth(CaptureModel m, int i, int j, int nx, int ny)
        {
            if (i < 0) i = 0; else if (i >= nx) i = nx - 1;
            if (j < 0) j = 0; else if (j >= ny) j = ny - 1;
            int idx = j * nx + i;
            if (idx < 0 || idx >= m.WaterDepthCm.Count) return 0d;
            return m.WaterDepthCm[idx] / 100.0;
        }

        /// <summary>相机拟合：让内容正好落在画布安全区内。</summary>
        private static Proj Fit(CaptureModel m, Lattice lat, double cx, double cz, double yaw)
        {
            Proj p = new Proj();
            p.Cx = cx; p.Cz = cz;
            p.Y0 = 0d;
            p.Yaw = yaw;
            p.Pitch = kPitchDeg * Math.PI / 180.0;
            p.ScreenCx = kWidth * 0.5;
            p.ScreenCy = kHeight * 0.55;

            double diag = Math.Sqrt(m.WidthM * m.WidthM + m.DepthM * m.DepthM);
            if (diag < 20d) diag = 20d;
            p.Dist = diag * kCamDistMul;

            // 拟合用的世界包围盒：**地形 + 内容物**的并集。
            // 只用 m.MinX/MaxX 会漏掉边缘那些超出区界一点点的楼（它们在屏幕上会探到地形外面，
            // 看着像「贴在地图外面的一栋楼」）。所以把 Objects/Nodes 的位置一起并进来。
            double bMinX = m.MinX, bMaxX = m.MaxX, bMinZ = m.MinZ, bMaxZ = m.MaxZ;
            if (m.Objects != null)
            {
                for (int i = 0; i < m.Objects.Count; i++)
                {
                    CaptureObject o = m.Objects[i];
                    if (o == null) continue;
                    double hx = o.SizeXM > 0.1 ? o.SizeXM * 0.5 : 6d;
                    double hz = o.SizeZM > 0.1 ? o.SizeZM * 0.5 : 6d;
                    if (o.X - hx < bMinX) bMinX = o.X - hx;
                    if (o.X + hx > bMaxX) bMaxX = o.X + hx;
                    if (o.Z - hz < bMinZ) bMinZ = o.Z - hz;
                    if (o.Z + hz > bMaxZ) bMaxZ = o.Z + hz;
                }
            }

            //
            // 坑（v0.12.0 第一次实拍抓到）：只投 y=0 那四个角、之后才乘 ReliefGain ⇒
            // 起伏把内容往上顶，图的**底边被裁掉一条**（上传屏里能看到地形被切平）。
            // 所以这里必须把 (hMin, hMax) 两层的角都算进来，而且 ReliefGain 要在拟合**之前**定下来。
            p.Scale = 1.0;
            p.ReliefGain = 1.0;
            // 先用统一的基准量一次屏幕跨度（此时 gain=1），据此估 gain，再带着 gain 重新拟合。
            double hLo = 0d, hHi = 0d;
            if (lat != null && lat.H != null && lat.H.Length > 0)
            {
                hLo = double.MaxValue; hHi = double.MinValue;
                for (int i = 0; i < lat.H.Length; i++)
                {
                    if (lat.H[i] < hLo) hLo = lat.H[i];
                    if (lat.H[i] > hHi) hHi = lat.H[i];
                }
                if (hLo > 0d) hLo = 0d;
                if (hHi < 0d) hHi = 0d;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                double minX = 0, maxX = 0, minY = 0, maxY = 0;
                bool first = true;
                for (int c = 0; c < 4; c++)
                {
                    double wx = (c == 0 || c == 2) ? bMinX : bMaxX;
                    double wz = (c < 2) ? bMinZ : bMaxZ;
                    for (int h = 0; h < 2; h++)
                    {
                        double sx, sy, d;
                        p.Project(wx, h == 0 ? hLo : hHi, wz, out sx, out sy, out d);
                        if (first) { minX = maxX = sx; minY = maxY = sy; first = false; }
                        else
                        {
                            if (sx < minX) minX = sx; if (sx > maxX) maxX = sx;
                            if (sy < minY) minY = sy; if (sy > maxY) maxY = sy;
                        }
                    }
                }
                double spanX = Math.Max(1e-6, maxX - minX);
                double spanY = Math.Max(1e-6, maxY - minY);
                double fitX = (kWidth * 0.96) / spanX;
                double fitY = (kHeight * 0.94) / spanY;
                p.Scale = Math.Min(fitX, fitY);

                if (pass == 0)
                {
                    // 定 ReliefGain：最高点希望在屏幕上抬起 kReliefTargetPx（夹在上限内）
                    double maxAbs = Math.Max(Math.Abs(hLo), Math.Abs(hHi));
                    if (maxAbs > 0.5d && p.Scale > 1e-9)
                    {
                        double coeff = p.Scale * Math.Cos(p.Pitch);
                        double want = Math.Min(kMaxReliefPx, kReliefTargetPx) / Math.Max(1e-9, maxAbs * coeff);
                        p.ReliefGain = Math.Min(kMaxReliefGain, Math.Max(1.0, want));
                    }
                }
            }

            // 重新居中：把**投影后内容的包围盒中心**挪到画布中心。
            //
            // 坑（v0.12.0 第二次实拍抓到）：原来拿「世界坐标的中心点 (cx,0,cz)」投影，再把那一点推到画布中心。
            // 透视投影下世界中心 ≠ 屏幕上的内容中心（近大远小 + 起伏抬升），于是内容整体偏上/偏下，
            // 底部被裁掉一条。正解是用**上一趟量出来的那个 min/max 包围盒**算中心。
            double bcx = 0, bcy = 0;
            {
                double minX = 0, maxX = 0, minY = 0, maxY = 0;
                bool first = true;
                for (int c = 0; c < 4; c++)
                {
                    double wx = (c == 0 || c == 2) ? bMinX : bMaxX;
                    double wz = (c < 2) ? bMinZ : bMaxZ;
                    for (int h = 0; h < 2; h++)
                    {
                        double sx, sy, d;
                        p.Project(wx, h == 0 ? hLo : hHi, wz, out sx, out sy, out d);
                        if (first) { minX = maxX = sx; minY = maxY = sy; first = false; }
                        else
                        {
                            if (sx < minX) minX = sx; if (sx > maxX) maxX = sx;
                            if (sy < minY) minY = sy; if (sy > maxY) maxY = sy;
                        }
                    }
                }
                bcx = (minX + maxX) * 0.5;
                bcy = (minY + maxY) * 0.5;
            }
            p.ScreenCx += kWidth * 0.5 - bcx;
            p.ScreenCy += kHeight * 0.5 - bcy;
            return p;
        }

        // ---------------- 地形 ----------------

        /// <summary>哪些地形格落在区界多边形里（只画区内的地皮；区外留深色底）。</summary>
        private static List<int> InsideQuads(CaptureModel m, Lattice l)
        {
            List<int> keep = new List<int>(l.Nx * l.Ny);
            if (!HasRing(m)) { for (int i = 0; i < l.Nx * l.Ny; i++) keep.Add(i); return keep; }
            for (int j = 0; j < l.Ny; j++)
            {
                for (int i = 0; i < l.Nx; i++)
                {
                    double wx = l.OriginX + (i + 0.5) * l.StepM;
                    double wz = l.OriginZ + (j + 0.5) * l.StepM;
                    if (Inside(m, wx, wz)) keep.Add(j * l.Nx + i);
                }
            }
            return keep;
        }

        private static bool HasRing(CaptureModel m)
        {
            return m.RingX != null && m.RingZ != null && m.RingX.Length >= 3 && m.RingZ.Length >= 3;
        }

        /// <summary>射线法点在内。</summary>
        private static bool Inside(CaptureModel m, double x, double z)
        {
            double[] xs = m.RingX, zs = m.RingZ;
            if (xs == null || zs == null || xs.Length < 3) return true;
            bool inside = false;
            int n = Math.Min(xs.Length, zs.Length);
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if (((zs[i] > z) != (zs[j] > z)) &&
                    (x < (xs[j] - xs[i]) * (z - zs[i]) / (zs[j] - zs[i] + 1e-9) + xs[i]))
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>光照模型：一个固定方位的主光 + 半球环境光。</summary>
        private sealed class Light
        {
            public readonly double Lx, Ly, Lz;
            public Light(ulong seed)
            {
                double az = (35.0 + (seed % 7) * 4.0) * Math.PI / 180.0;
                double el = kLightElevDeg * Math.PI / 180.0;
                Lx = Math.Cos(el) * Math.Cos(az);
                Ly = Math.Sin(el);
                Lz = Math.Cos(el) * Math.Sin(az);
            }
        }

        /// <summary>
        /// 地形：连续网格，**明暗由平滑法线给**，边界**按区多边形裁剪**。
        ///
        /// 为什么这样就没有「像素感」：逐格用自己的四角高程算法线时，相邻格的法线差挺大
        /// ⇒ 色阶差挺大 ⇒ 格边界连成一张网（v0.12.0 第一版实拍就是这样，越提分辨率网越密越明显）。
        /// 改成 <see cref="SmoothedNormal"/>（半径 2 格的中央差分）之后，相邻格法线几乎相同，
        /// 色差不到一个色阶，边界自然消失。
        ///
        /// <b>v0.13.0 需求 7：边界改成真多边形裁剪。</b>作者原话「区域边界的锯齿感太严重了，非常像素风」——
        /// 上一版只画「格心在区内」的整格，于是边界是一串 8m 见方的**台阶**（截图里那圈阶梯就是它）。
        /// 现在把每个格子（世界坐标里的四边形）用 Sutherland–Hodgman 裁到区多边形上再投影：
        /// 边界于是是**区多边形本身**，一格都不多。裁剪在 2D（世界 xz）里做，顶点高程按格子双线性插值，
        /// 所以裁剪出来的新顶点也贴在地面上，不会悬空。
        /// </summary>
        private static void DrawTerrain(Sink sink, CaptureModel m, Proj p, Lattice l, List<int> inside, Light lt)
        {
            int nx = l.Nx, ny = l.Ny;
            int stride = nx + 1;

            // 顶点屏幕坐标（一次算好，四邻共享）
            double[] sx = new double[stride * (ny + 1)];
            double[] sy = new double[stride * (ny + 1)];
            for (int j = 0; j <= ny; j++)
            {
                for (int i = 0; i <= nx; i++)
                {
                    int k = j * stride + i;
                    double wx = l.OriginX + i * l.StepM;
                    double wz = l.OriginZ + j * l.StepM;
                    double s0, s1, d;
                    p.Project(wx, l.H[k], wz, out s0, out s1, out d);
                    sx[k] = s0; sy[k] = s1;
                }
            }

            double hMin = double.MaxValue, hMax = double.MinValue;
            for (int i = 0; i < l.H.Length; i++) { if (l.H[i] < hMin) hMin = l.H[i]; if (l.H[i] > hMax) hMax = l.H[i]; }
            double span = Math.Max(0.25, hMax - hMin);

            bool hasRing = HasRing(m);
            double grow = 0.55;   // 面片外扩（rem）：盖住相邻面片之间的抗锯齿细缝
            double[] qx = new double[12];
            double[] qy = new double[12];
            double[] cwx = new double[12];
            double[] cwz = new double[12];
            double[] owx = new double[4];
            double[] owz = new double[4];

            for (int q = 0; q < inside.Count; q++)
            {
                int id = inside[q];
                int i = id % nx, j = id / nx;
                int k00 = j * stride + i, k10 = k00 + 1, k01 = k00 + stride, k11 = k01 + 1;

                double avg = (l.H[k00] + l.H[k10] + l.H[k01] + l.H[k11]) * 0.25;
                double nxv, nyv;
                SmoothedNormal(l, i, j, out nxv, out nyv);
                double lam = Math.Max(0.0, nxv * lt.Lx + nyv * lt.Ly);
                double steep = Math.Max(0, Math.Min(1, (0.90 - nyv) / 0.35));

                double tElev = (avg - hMin) / span;
                if (tElev < 0) tElev = 0; else if (tElev > 1) tElev = 1;
                string baseCol = MixColor(TERRAIN_LO, TERRAIN_HI, tElev);
                if (steep > 0.02) baseCol = MixColor(baseCol, TERRAIN_ROCK, steep * 0.50);
                double shade = 0.78 + 0.34 * lam;
                string col = ShadeColor(baseCol, shade);

                double mwx = l.OriginX + (i + 0.5) * l.StepM, mwz = l.OriginZ + (j + 0.5) * l.StepM;
                double sxx, syy, dd;
                p.Project(mwx, avg, mwz, out sxx, out syy, out dd);

                if (!hasRing)
                {
                    double[] fxs = { sx[k00], sx[k10], sx[k11], sx[k01] };
                    double[] fys = { sy[k00], sy[k10], sy[k11], sy[k01] };
                    GrowN(fxs, fys, 4, (fxs[0] + fxs[1] + fxs[2] + fxs[3]) * 0.25,
                        (fys[0] + fys[1] + fys[2] + fys[3]) * 0.25, grow);
                    sink.Poly(ORD_TERRAIN, dd, fxs, fys, 4, col, 1.0, null, 0, 1.0);
                    continue;
                }

                // 世界坐标里的这一格（逆时针）→ 区多边形裁剪
                double x0 = l.OriginX + i * l.StepM, x1 = x0 + l.StepM;
                double z0 = l.OriginZ + j * l.StepM, z1 = z0 + l.StepM;
                owx[0] = x0; owz[0] = z0;
                owx[1] = x1; owz[1] = z0;
                owx[2] = x1; owz[2] = z1;
                owx[3] = x0; owz[3] = z1;
                int cn = ClipToRing(owx, owz, 4, m.RingX, m.RingZ, cwx, cwz);
                if (cn < 3) continue;

                // 裁剪后的顶点：双线性插值出该点的地形高，再投影
                for (int t = 0; t < cn; t++)
                {
                    double u = (cwx[t] - x0) / Math.Max(1e-6, l.StepM);
                    double v = (cwz[t] - z0) / Math.Max(1e-6, l.StepM);
                    if (u < 0) u = 0; else if (u > 1) u = 1;
                    if (v < 0) v = 0; else if (v > 1) v = 1;
                    double hTop = l.H[k00] + (l.H[k10] - l.H[k00]) * u;
                    double hBot = l.H[k01] + (l.H[k11] - l.H[k01]) * u;
                    double hh = hTop + (hBot - hTop) * v;
                    double px, py, pd;
                    p.Project(cwx[t], hh, cwz[t], out px, out py, out pd);
                    qx[t] = px; qy[t] = py;
                }
                GrowN(qx, qy, cn, sxx, syy, grow);
                sink.Poly(ORD_TERRAIN, dd, qx, qy, cn, col, 1.0, null, 0, 1.0);
            }
            double _unused = hMin;
        }

        /// <summary>任意边数的多边形从质心向外推 <paramref name="grow"/> rem（盖住面片之间的抗锯齿缝）。</summary>
        private static void GrowN(double[] xs, double[] ys, int n, double cx, double cy, double grow)
        {
            for (int i = 0; i < n; i++)
            {
                double dx = xs[i] - cx, dy = ys[i] - cy;
                double dl = Math.Sqrt(dx * dx + dy * dy);
                double f = dl > 1e-6 ? (dl + grow) / dl : 1.0;
                xs[i] = cx + dx * f;
                ys[i] = cy + dy * f;
            }
        }

        /// <summary>
        /// 把多边形裁到区多边形里（纯 2D）。返回顶点数（小于 3 = 完全在外）。
        ///
        /// 为什么要它：上一版只画「格心在区内」的整格，边界必然是一串 8m 台阶 ——
        /// 作者说的「区域边界锯齿感非常像素风」就是它。裁剪之后边界是**区界本身**。
        /// 纯函数、只吃数组，所以 tests/t3 能逐形状钉（见 [ClipToRing] 组）。
        ///
        /// <b>为什么不是「Sutherland–Hodgman 拿整条环跑一遍」</b>（第一版就是，被 t3 当场抓住）：
        /// SH 的每个半平面是**无限大**的，遇到凹多边形（L 形区、带凹口的区界）时，
        /// 远处的边会把**本来在区内**的那块也切掉 —— 表现是地形上出现莫名其妙的空洞。
        /// 而一张 8m 见方的地形格，真正能切到它的只有**穿过它的那几条边界边**，
        /// 所以这里只取局部边：先把四边形包围盒与每条环边做「段-矩形」粗筛。
        ///
        /// 三个分支（第三种是常态）：
        ///  · 没有边穿过 ⇒ 整块要么全在里、要么全在外：用格心做一次射线法，直接二选一；
        ///  · 有边穿过 ⇒ 只对这几条边跑 SH（这么小的范围里它们足以唯一确定边界形状）；
        ///  · 输出缓冲放不下 / 裁完中心跑到区外 ⇒ 返回 0（宁可少画一格，也不越界写、不画错）。
        /// </summary>
        public static int ClipToRing(double[] polyX, double[] polyZ, int n,
            double[] ringX, double[] ringZ, double[] outX, double[] outZ)
        {
            if (polyX == null || polyZ == null || ringX == null || ringZ == null) return 0;
            if (n < 3 || ringX.Length < 3 || ringZ.Length < 3) return 0;
            if (outX == null || outZ == null || outX.Length < 12 || outZ.Length < 12) return 0;

            int rn = Math.Min(ringX.Length, ringZ.Length);
            int count = Math.Min(n, 12);
            double[] aX = new double[12], aZ = new double[12];
            double[] bX = new double[12], bZ = new double[12];
            for (int i = 0; i < count; i++) { aX[i] = polyX[i]; aZ[i] = polyZ[i]; }

            // 环向：鞋带面积为正 = 逆时针（CCW）；以下统一按「内侧在边的左手边」判，符号跟着环向走
            double area = 0d;
            for (int i = 0; i < rn; i++)
            {
                int j = (i + 1) % rn;
                area += ringX[i] * ringZ[j] - ringX[j] * ringZ[i];
            }
            double sign = area >= 0d ? 1d : -1d;

            double minX = double.MaxValue, maxX = double.MinValue, minZ = double.MaxValue, maxZ = double.MinValue;
            for (int i = 0; i < count; i++)
            {
                if (aX[i] < minX) minX = aX[i];
                if (aX[i] > maxX) maxX = aX[i];
                if (aZ[i] < minZ) minZ = aZ[i];
                if (aZ[i] > maxZ) maxZ = aZ[i];
            }
            const double Fit = 1e-6;

            bool anyCross = false;
            for (int e = 0; e < rn; e++)
            {
                double ax = ringX[e], az = ringZ[e];
                double bx = ringX[(e + 1) % rn], bz = ringZ[(e + 1) % rn];
                if ((ax < minX - Fit && bx < minX - Fit) || (ax > maxX + Fit && bx > maxX + Fit)) continue;
                if ((az < minZ - Fit && bz < minZ - Fit) || (az > maxZ + Fit && bz > maxZ + Fit)) continue;
                anyCross = true;
                break;
            }

            if (!anyCross)
            {
                // 没有边穿过：整块在里还是在外的唯一判据 = 格心（与旧版 InsideQuads 同一口径）
                double cx0 = (minX + maxX) * 0.5d, cz0 = (minZ + maxZ) * 0.5d;
                if (!PointInRing(ringX, ringZ, rn, cx0, cz0)) return 0;
                for (int i = 0; i < count; i++) { outX[i] = aX[i]; outZ[i] = aZ[i]; }
                return count;
            }

            // 有边穿过：只对「可能穿过」的边跑 SH
            for (int e = 0; e < rn && count >= 3; e++)
            {
                double ax = ringX[e], az = ringZ[e];
                double bx = ringX[(e + 1) % rn], bz = ringZ[(e + 1) % rn];
                if ((ax < minX - Fit && bx < minX - Fit) || (ax > maxX + Fit && bx > maxX + Fit)) continue;
                if ((az < minZ - Fit && bz < minZ - Fit) || (az > maxZ + Fit && bz > maxZ + Fit)) continue;

                double ex = bx - ax, ez = bz - az;
                int outN = 0;
                for (int i = 0; i < count; i++)
                {
                    int j = (i + 1) % count;
                    double sax = aX[i] - ax, saz = aZ[i] - az;
                    double sbx = aX[j] - ax, sbz = aZ[j] - az;
                    double da = sign * (ex * saz - ez * sax);
                    double db = sign * (ex * sbz - ez * sbx);
                    bool ina = da >= 0d, inb = db >= 0d;

                    if (ina)
                    {
                        if (outN >= 12) return 0;
                        bX[outN] = aX[i]; bZ[outN] = aZ[i]; outN++;
                    }
                    if (ina != inb)
                    {
                        double denom = da - db;
                        if (Math.Abs(denom) < 1e-12) continue;
                        double t = da / denom;
                        if (outN >= 12) return 0;
                        bX[outN] = aX[i] + (aX[j] - aX[i]) * t;
                        bZ[outN] = aZ[i] + (aZ[j] - aZ[i]) * t;
                        outN++;
                    }
                }
                count = outN;
                for (int i = 0; i < count; i++) { aX[i] = bX[i]; aZ[i] = bZ[i]; }
            }

            // 裁完再确认一次它确实落在区里（凹口那种「一条边切完还剩一块在外」的情形）
            if (count >= 3)
            {
                double cx1 = 0d, cz1 = 0d;
                for (int i = 0; i < count; i++) { cx1 += aX[i]; cz1 += aZ[i]; }
                cx1 /= count; cz1 /= count;
                if (!PointInRing(ringX, ringZ, rn, cx1, cz1)) return 0;
            }

            for (int i = 0; i < count; i++) { outX[i] = aX[i]; outZ[i] = aZ[i]; }
            return count >= 3 ? count : 0;
        }

        /// <summary>射线法点在内（与旧版 Inside 同一实现，抽出来给裁剪用）。</summary>
        private static bool PointInRing(double[] xs, double[] zs, int n, double x, double z)
        {
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if (((zs[i] > z) != (zs[j] > z)) &&
                    (x < (xs[j] - xs[i]) * (z - zs[i]) / (zs[j] - zs[i] + 1e-12) + xs[i]))
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// 平滑法线：在 (i,j) 处做半径 2 格的中央差分，得到**连续**的法线。
        /// 逐格用自己的四角算 → 相邻格不连续（格子网就是这么来的）；中央差分让相邻格共用大半样本，
        /// 差值不到一个色阶，边界就看不见了。这是消除「像素感」的关键一步。
        /// </summary>
        private static void SmoothedNormal(Lattice l, int i, int j, out double nxv, out double nyv)
        {
            double step = Math.Max(1e-6, l.StepM);
            double hL = HeightAt(l, i - 2, j), hR = HeightAt(l, i + 2, j);
            double hD = HeightAt(l, i, j - 2), hU = HeightAt(l, i, j + 2);
            // 中央差分：dh/dx 与 dh/dz（跨越 4 格）
            double dhdx = (hR - hL) / (4.0 * step);
            double dhdz = (hU - hD) / (4.0 * step);
            // 法线 = normalize(-dh/dx, 1, -dh/dz) 的 xy 分量（y 向上）
            double len = Math.Sqrt(dhdx * dhdx + 1.0 + dhdz * dhdz);
            nxv = -dhdx / len;
            nyv = 1.0 / len;
        }

        private static double HeightAt(Lattice l, int i, int j)
        {
            if (i < 0) i = 0; else if (i > l.Nx) i = l.Nx;
            if (j < 0) j = 0; else if (j > l.Ny) j = l.Ny;
            return l.H[j * (l.Nx + 1) + i];
        }

        // ---------------- 水 ----------------

        /// <summary>
        /// 某个格子的**平滑水深**（3×3 加权核，中心权 4、边 2、角 1；越界处夹到边缘）。
        ///
        /// 为什么必须平滑：颜色是按深度算的，而「每格自己的平均深度」会让相邻格落在不同色阶上，
        /// 于是格边界显形成一张网 —— 那正是作者说的「水面像马赛克」。河底本身是连续的，
        /// 平滑之后相邻格的输入差不到 1cm，色差不到 1 个色阶，边界就看不见了。
        /// 权重用经典的 1-2-1 可分离核（横向 1,2,1 × 纵向 1,2,1 ⇒ 中心 4 / 边 2 / 角 1）。
        /// </summary>
        private static double SmoothedDepth(Lattice l, int i, int j)
        {
            if (l == null || l.Depth == null) return 0d;
            int stride = l.Nx + 1;
            double sum = 0d, wsum = 0d;
            for (int dz = -1; dz <= 1; dz++)
            {
                int jj = j + dz;
                if (jj < 0) jj = 0; else if (jj > l.Ny) jj = l.Ny;
                int wz = dz == 0 ? 2 : 1;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int ii = i + dx;
                    if (ii < 0) ii = 0; else if (ii > l.Nx) ii = l.Nx;
                    int wx = dx == 0 ? 2 : 1;
                    double w = (double)(wx * wz);
                    sum += l.Depth[jj * stride + ii] * w;
                    wsum += w;
                }
            }
            return wsum > 0d ? sum / wsum : 0d;
        }

        /// <summary>
        /// 水面：读 <c>WaterDepthCm</c> 的**真实水深**，把有水的地方合成一片平滑的水面。
        ///
        /// 与 0.10.0 的根本区别：那一版没有真实水深，只能把「地形洼地」当水 —— 结果水面盖在楼上，
        /// 于是整层不画。这一版每一格的水深都是游戏给的，干地（depth≈0）绝不进水。
        ///
        /// <b>为什么不是「一格里画一个四边形」</b>（v0.12.0 第一版就是这么写的）：那样河岸是一条条
        /// 方格边拼出的**阶梯**，斜着的河看起来像马赛克 —— 作者说的「像素感」有一半是这个。
        /// 现在用**等值线裁剪**：每格的四角各有一个水深值，按「depth &gt; 阈值」把这一格裁成一个多边形，
        /// 角点在跨越阈值的那条边上**线性插值**出精确位置。相邻格共用同一对插值点 ⇒ 拼起来是一条
        /// 连续的分段直线河岸，不是阶梯。这就是等高线图的标准做法（marching squares 的填色版）。
        /// </summary>
        private static void CollectWater(Sink sink, CaptureModel m, Proj p, Lattice l, List<int> inside)
        {
            if (l.Depth == null || !l.AnyWater) return;
            int nx = l.Nx, ny = l.Ny, stride = nx + 1;

            // 预投影顶点（含轻微下沉：水面比地面低一点，看着才像水面而不是贴膜）
            double[] sx = new double[stride * (ny + 1)];
            double[] sy = new double[stride * (ny + 1)];
            for (int j = 0; j <= ny; j++)
            {
                for (int i = 0; i <= nx; i++)
                {
                    int k = j * stride + i;
                    double wx = l.OriginX + i * l.StepM;
                    double wz = l.OriginZ + j * l.StepM;
                    double wy = l.H[k] - 0.35;          // 水面略低于地皮
                    double s0, s1, d;
                    p.Project(wx, wy, wz, out s0, out s1, out d);
                    sx[k] = s0; sy[k] = s1;
                }
            }

            // 阈值：水深超过 2cm 才算水（与采集侧 HasWater 同一口径）
            const double TH = 0.02;

            bool[] inSet = new bool[nx * ny];
            for (int q = 0; q < inside.Count; q++) inSet[inside[q]] = true;

            for (int q = 0; q < inside.Count; q++)
            {
                int id = inside[q];
                int i = id % nx, j = id / nx;
                int k00 = j * stride + i, k10 = k00 + 1, k01 = k00 + stride, k11 = k01 + 1;

                // 四角：屏幕坐标 + 水深（顶点次序 00 → 10 → 11 → 01，逆时针）
                double[] cx = { sx[k00], sx[k10], sx[k11], sx[k01] };
                double[] cy = { sy[k00], sy[k10], sy[k11], sy[k01] };
                double[] cd = { l.Depth[k00], l.Depth[k10], l.Depth[k11], l.Depth[k01] };

                int wet = 0;
                for (int w0 = 0; w0 < 4; w0++) if (cd[w0] > TH) wet++;
                if (wet == 0) continue;

                // v0.13.0 需求 7：**用这一格四角的平均水深定色**（不是格心）。
                //
                // 为什么这一句是「水面格网」的根：相邻两格**共享两个角**，用四角平均时它们的输入
                // 天然只差另外两个角 —— 差值被折半，颜色被拉近；用格心则两格各算各的中心，
                // 输入完全独立，色差原样留着。探针（tools/probe-viz.mjs）量到 p90 从 34 掉到 ~18 就是这一句。
                //
                // 之前还叠了个 3×3 平滑（SmoothedDepth）：它是「再压一层」，现在四角平均已经把主因解决，
                // 平滑保留（它让岸边的过渡更连续，开销可以忽略）。
                double dAvg = (l.Depth[k00] + l.Depth[k10] + l.Depth[k11] + l.Depth[k01]) * 0.25;
                // 仍然叠一层九点平滑：只影响**跨档**的连续性，不会把相邻格拉成同色（那是四角平均的功劳）
                dAvg = (dAvg + SmoothedDepth(l, i, j)) * 0.5;
                // 深度 → 颜色：6m 到最深（上一版 12m，于是大多数河都只落在前 1/3，看着一片同色）
                double t = Math.Max(0, Math.Min(1, dAvg / 6.0));
                // 用 sqrt 让浅水过渡更细（岸边那一圈颜色变化更明显 → 岸线更柔）
                t = Math.Sqrt(t);
                // v0.13.0 需求 7 第三次修「像素风」：**分档（不是量化）**。
                //
                // 走过的三步：
                //  ① 上一版每格用自己的平均深度上色 ⇒ 相邻格不同色 ⇒ 菱形网；
                //  ② 3×3 平滑把色差压到 ~1 个色阶 ⇒ 单格看不出，**格边界仍然连成网**；
                //  ③ 我又试过 Math.Round 量化到 N 档 —— 结果**更糟**：像素探针显示最大色差从 288 升到 288、
                //     而且 >60 的跳变有 673 处。原因是量化会把"线性变化的深度"压成"跳档"，
                //     相邻格**跨档**时直接从最浅跳到最深（100,173,202 → 38,67,82）。
                //
                //  ④ 于是又回到分档，但这次明白了两件事：
                //     (a) 分档本身是对的 —— **相邻格同色，格线就彻底消失**（无描边、全不透明）；
                //     (b) 之前的档数太少（6 档配宽色域）⇒ 跨档时一步太大，出现"同心色块"的观感。
                //     现在 10 档：档内逐格同色（格线消失），档间步子够小（看不出色块）。
                //     代价是档界线仍沿格边走（8m 一格），但那看起来是等深线，不是网格。
                t = Math.Round(t * (kWATER_BANDS - 1)) / (kWATER_BANDS - 1);
                string col = MixColor(WATER_SHALLOW, WATER_DEEP, t);

                double mwx = l.OriginX + (i + 0.5) * l.StepM, mwz = l.OriginZ + (j + 0.5) * l.StepM;
                double sxx, syy, dd;
                p.Project(mwx, 0, mwz, out sxx, out syy, out dd);

                if (wet == 4)
                {
                    // 整格都是水：直接一个四边形（最常见的一格，别为它走裁剪逻辑）
                    GrowN(cx, cy, 4, (cx[0] + cx[1] + cx[2] + cx[3]) * 0.25, (cy[0] + cy[1] + cy[2] + cy[3]) * 0.25, 0.5);
                    // v0.13.0 需求 7：水面**不透明**（上一版 0.9）。半透明的相邻格会各自与底色混一次，
                    // 颜色本来就按深度略有差别 ⇒ 格边界被合成放大成一张网 —— 那正是「水面像马赛克」的一半来源。
                    sink.Poly(ORD_WATER, dd - 0.5, cx, cy, 4, col, 1.0, null, 0, 1.0);
                    continue;
                }

                // 部分有水：把这一格按等值线裁出来（角点按 t 插值，边界因此是光滑的斜线）
                List<double> px = new List<double>(8), py = new List<double>(8);
                for (int t2 = 0; t2 < 4; t2++)
                {
                    int n2 = (t2 + 1) % 4;
                    bool a = cd[t2] > TH, b = cd[n2] > TH;
                    if (a) { px.Add(cx[t2]); py.Add(cy[t2]); }
                    if (a != b)
                    {
                        // 在这条边上插值出 depth == TH 的点
                        double denom = cd[t2] - cd[n2];
                        double f = Math.Abs(denom) < 1e-9 ? 0.5 : (cd[t2] - TH) / denom;
                        if (f < 0) f = 0; else if (f > 1) f = 1;
                        px.Add(cx[t2] + (cx[n2] - cx[t2]) * f);
                        py.Add(cy[t2] + (cy[n2] - cy[t2]) * f);
                    }
                }
                if (px.Count >= 3)
                    sink.Poly(ORD_WATER, dd - 0.5, px.ToArray(), py.ToArray(), px.Count, col, 1.0, null, 0, 1.0);
            }
        }

        // ---------------- 功能区 ----------------

        /// <summary>功能区分区色块（真实占地）。SizeX/SizeZ 的单位是 **u**（Block.m_Size 是单元格数），不是米。</summary>
        private static void CollectZoneBlocks(Sink sink, CaptureModel m, Proj p, Lattice l)
        {
            if (m.Blocks == null || m.Blocks.Count == 0) return;
            int n = Math.Min(m.Blocks.Count, kMaxZoneBlocks);
            double cellM = CatalogKit.CELL_EDGE_M;
            for (int i = 0; i < n; i++)
            {
                CaptureZoneBlock b = m.Blocks[i];
                if (b == null) continue;
                // SizeX/SizeZ 是**单元格数**，一格 = CELL_EDGE_M 米
                double halfX = Math.Max(1.0, b.SizeX * cellM * 0.5);
                double halfZ = Math.Max(1.0, b.SizeZ * cellM * 0.5);
                double yaw = Math.Atan2(b.DirY, b.DirX);      // m_Direction 就是一个方向向量
                double[][] corners = BuildQuad(b.X, b.GroundY + 0.12, b.Z, halfX, halfZ, yaw);
                PushQuad(sink, p, corners, ORD_ZONE, ZONE_COLOR, 0.30, null, 0);
            }
        }

        // ---------------- 道路 ----------------

        /// <summary>
        /// 路网：**真实宽度**的贴地带。
        ///
        /// 三个关键改动（需求 6 点名）：
        ///  · 宽度取 <c>CaptureAsset.NetWidthM</c>（prefab 的实际总宽），不再按「线段长度」猜主次干道 ——
        ///    0.10.0 那条判据会把一条短的主干道画得比长小巷还细。
        ///  · 高架/桥梁段用 <c>NetElevatedWidthM</c> 并按贝塞尔的真实 y 抬到空中（桥梁跟游戏实际一样）。
        ///  · **不画建筑内部道路**：落在任何建筑占地轮廓里的路段直接跳过（见 IsInsideBuilding）。
        ///
        /// 画法：沿贝塞尔采样若干站 → 每站按该处宽度求出左右边点 → 连成一条多边形（这就是路面）。
        /// 描边就是两条边线，填充就是路面 —— 与 0.10.0 的「1 维 stroke」不同，宽度是真的。
        /// </summary>
        private static void CollectRoads(Sink sink, CaptureModel m, Proj p)
        {
            if (m.Edges == null || m.Edges.Count == 0) return;
            int ne = Math.Min(m.Edges.Count, kMaxRoads);

            List<Footprint> prints = BuildingFootprints(m);

            for (int i = 0; i < ne; i++)
            {
                CaptureEdge e = m.Edges[i];
                if (e == null) continue;
                if (e.StartNode < 0 || e.EndNode < 0) continue;
                if (e.StartNode >= m.Nodes.Count || e.EndNode >= m.Nodes.Count) continue;

                // 真实宽度（米）。读不到就按「车道数未知」的中间值 12m —— 城市化道路的实际量级。
                double widthM = 12.0;
                bool bridge = false;
                // 高架判据：**两端节点的抬升**（CaptureNode.Elevation = Game.Net.Elevation.m_Elevation.x）。
                // 采集侧把每点抬升都记下来了，一段路平均抬升超过 1.5m 就当它架在空中（桥梁/高架）。
                CaptureNode na = m.Nodes[e.StartNode], nb = m.Nodes[e.EndNode];
                double elevAvg = na != null && nb != null ? (na.Elevation + nb.Elevation) * 0.5 : 0d;
                bool elevated = elevAvg > 1.5;
                if (e.Asset >= 0 && e.Asset < m.Assets.Count)
                {
                    CaptureAsset a = m.Assets[e.Asset];
                    if (a != null)
                    {
                        // 高架段用高架宽度（NetGeometryData.m_ElevatedWidth），地面段用地面宽度
                        if (elevated && a.NetElevatedWidthM > 0.1) widthM = a.NetElevatedWidthM;
                        else if (a.NetWidthM > 0.1) widthM = a.NetWidthM;
                        bridge = elevated && (a.NetSupportsBridge || a.NetElevatedWidthM > 0.1 || elevAvg > 2.0);
                    }
                }
                if (widthM < 1.5) widthM = 1.5;
                if (widthM > 90) widthM = 90;

                // 采样站：曲线用贝塞尔，直线取首末 + 中间（中间那点才爬得住坡）
                List<double> px = new List<double>(9), py = new List<double>(9), pz = new List<double>(9);
                if (e.Bezier != null && e.Bezier.Length >= 12)
                {
                    const int n = 9;
                    for (int q = 0; q < n; q++)
                    {
                        double t = q / (double)(n - 1);
                        double x, y, z;
                        CubicBez3(e.Bezier, t, out x, out y, out z);
                        px.Add(x); py.Add(y); pz.Add(z);
                    }
                }
                else
                {
                    CaptureNode a = m.Nodes[e.StartNode], b = m.Nodes[e.EndNode];
                    if (a == null || b == null) continue;
                    px.Add(a.X); py.Add(a.GroundY + a.Elevation); pz.Add(a.Z);
                    px.Add((a.X + b.X) * 0.5); py.Add((a.GroundY + a.Elevation + b.GroundY + b.Elevation) * 0.5);
                    pz.Add((a.Z + b.Z) * 0.5);
                    px.Add(b.X); py.Add(b.GroundY + b.Elevation); pz.Add(b.Z);
                }

                int stations = px.Count;
                if (stations < 2) continue;

                // 逐段判断是否落在建筑占地里（需求 6：建筑内部道路不要显示）
                // 用段中点判：整段在楼里就跳过这一段，不再细拆（成本与收益的平衡点）。
                double halfW = widthM * 0.5;

                // 每站求左右边点（屏幕空间）：沿路径方向的法线 × 半宽
                double[] leftX = new double[stations], leftY = new double[stations];
                double[] rightX = new double[stations], rightY = new double[stations];
                bool[] ok = new bool[stations];
                for (int q = 0; q < stations; q++)
                {
                    double s0, s1, dd;
                    p.Project(px[q], py[q], pz[q], out s0, out s1, out dd);
                    // 世界空间切向 → 屏幕空间方向（用前后两站估，端点用相邻那段）
                    int qa = Math.Max(0, q - 1), qb = Math.Min(stations - 1, q + 1);
                    if (qa == qb) { ok[q] = false; continue; }
                    double sa, sa2, d1, sb, sb2, d2;
                    p.Project(px[qa], py[qa], pz[qa], out sa, out sa2, out d1);
                    p.Project(px[qb], py[qb], pz[qb], out sb, out sb2, out d2);
                    double dxs = sb - sa, dys = sb2 - sa2;
                    double len = Math.Sqrt(dxs * dxs + dys * dys);
                    if (len < 1e-6) { ok[q] = false; continue; }
                    dxs /= len; dys /= len;
                    // 屏幕法线 × (半宽 × 该点每米对应的屏幕长度)
                    double mPerPx = 1.0 / Math.Max(1e-9, p.Scale * (p.Dist / Math.Max(1e-6, dd)));
                    double halfPx = halfW * mPerPx;
                    leftX[q] = s0 + (-dys) * halfPx; leftY[q] = s1 + dxs * halfPx;
                    rightX[q] = s0 - (-dys) * halfPx; rightY[q] = s1 - dxs * halfPx;
                    ok[q] = true;
                }

                // 段级：拼接相邻两站组成一条四边形
                for (int q = 0; q + 1 < stations; q++)
                {
                    if (!ok[q] || !ok[q + 1]) continue;
                    double mx = (px[q] + px[q + 1]) * 0.5, mz = (pz[q] + pz[q + 1]) * 0.5;
                    if (IsInsideBuilding(prints, mx, mz)) continue;    // 需求 6：楼里的路不画

                    double[] qx = { leftX[q], rightX[q], rightX[q + 1], leftX[q + 1] };
                    double[] qy = { leftY[q], rightY[q], rightY[q + 1], leftY[q + 1] };
                    double mwx = mx, mwz = mz;
                    double sxx, syy, dd;
                    p.Project(mwx, 0, mwz, out sxx, out syy, out dd);

                    string col = bridge ? ROAD_BRIDGE_COLOR : (widthM >= 20.0 ? ROAD_MAJOR_COLOR : ROAD_COLOR);
                    // 路面填充 + 一条淡淡的边线（边线让人看得出路沿）
                    sink.Poly(ORD_ROAD, dd, qx, qy, 4, col, 1.0, "#2b3036", 0.55, 0.9);

                    // v0.13.0 需求 7：**车道中线**。
                    // 上一版的路是一块纯色板 —— 放大看分不出那是"路"还是"压在草地上的深色方块"。
                    // 一条从路段中点连到下一站中点的细线，就足以让眼睛认出"这是一条路"。
                    // 只给够宽的路画（< 9m 的小巷没有中线，与真实道路一致），也不给桥下那圈画。
                    if (!bridge && widthM >= 9.0)
                    {
                        double n0x, n0y, n1x, n1y, nd;
                        p.Project(px[q], py[q] + 0.05, pz[q], out n0x, out n0y, out nd);
                        p.Project(px[q + 1], py[q + 1] + 0.05, pz[q + 1], out n1x, out n1y, out nd);
                        // 宽路双黄线更明显：主干道画两条，其余一条
                        double off = widthM >= 20.0 ? 0.55 : 0.0;
                        if (off > 0.0)
                        {
                            sink.Line(ORD_ROAD + 2, dd - 0.01, n0x - off, n0y, n1x - off, n1y, "#e8dfae", 0.9, 0.55);
                            sink.Line(ORD_ROAD + 2, dd - 0.01, n0x + off, n0y, n1x + off, n1y, "#e8dfae", 0.9, 0.55);
                        }
                        else
                        {
                            sink.Line(ORD_ROAD + 2, dd - 0.01, n0x, n0y, n1x, n1y, "#d8d2b4", 0.8, 0.45);
                        }
                    }

                    // 桥梁：画出桥面下的支撑（两根柱子），让人一眼看出这是架起来的
                    if (bridge)
                    {
                        double bxx, byy, bdd;
                        p.Project(px[q], py[q] - 3.2, pz[q], out bxx, out byy, out bdd);
                        double txx, tyy, tdd;
                        p.Project(px[q], py[q], pz[q], out txx, out tyy, out tdd);
                        sink.Line(ORD_ROAD + 1, bdd, bxx, byy, txx, tyy, "#585d64", 1.6, 0.85);
                    }
                }
            }
        }

        /// <summary>建筑占地轮廓（世界空间轴对齐盒，用旋转后的四角包围）。</summary>
        private sealed class Footprint
        {
            public double MinX, MinZ, MaxX, MaxZ;
        }

        private static List<Footprint> BuildingFootprints(CaptureModel m)
        {
            List<Footprint> list = new List<Footprint>();
            if (m.Objects == null) return list;
            for (int i = 0; i < m.Objects.Count; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null || o.Kind != "building") continue;
                double halfX = o.SizeXM > 0.1 ? o.SizeXM * 0.5 : 8.0;
                double halfZ = o.SizeZM > 0.1 ? o.SizeZM * 0.5 : 8.0;
                double yaw = YawOf(o);
                double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
                double ex = Math.Abs(cy) * halfX + Math.Abs(sy) * halfZ;
                double ez = Math.Abs(sy) * halfX + Math.Abs(cy) * halfZ;
                Footprint f = new Footprint();
                f.MinX = o.X - ex; f.MaxX = o.X + ex;
                f.MinZ = o.Z - ez; f.MaxZ = o.Z + ez;
                list.Add(f);
            }
            return list;
        }

        private static bool IsInsideBuilding(List<Footprint> prints, double x, double z)
        {
            for (int i = 0; i < prints.Count; i++)
            {
                Footprint f = prints[i];
                if (x >= f.MinX && x <= f.MaxX && z >= f.MinZ && z <= f.MaxZ) return true;
            }
            return false;
        }

        /// <summary>三次贝塞尔取点（含 y）。控制点布局与采集侧的 FillBezier 一致：4 点 × xyz。</summary>
        private static void CubicBez3(double[] bz, double t, out double x, out double y, out double z)
        {
            double u = 1 - t;
            double b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
            x = bz[0] * b0 + bz[3] * b1 + bz[6] * b2 + bz[9] * b3;
            y = bz[1] * b0 + bz[4] * b1 + bz[7] * b2 + bz[10] * b3;
            z = bz[2] * b0 + bz[5] * b1 + bz[8] * b2 + bz[11] * b3;
        }

        // ---------------- 植被 ----------------

        /// <summary>
        /// 植被（需求 6 点名「植被」）：<c>Kind=="tree"</c> 的物体画成树冠 + 树干，不再是方块。
        /// 树冠形状由种子挑（锥形 / 球形），尺寸按视觉尺（真树没有占地数据）。
        /// </summary>
        private static void CollectTrees(Sink sink, CaptureModel m, Proj p, ulong seed, Light lt)
        {
            if (m.Objects == null || m.Objects.Count == 0) return;
            int drawn = 0;
            for (int i = 0; i < m.Objects.Count && drawn < kMaxTrees; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null || o.Kind != "tree") continue;
                drawn++;

                double baseY = o.GroundY + o.Elevation;
                double h = 7.5 + ((seed ^ (ulong)i * 2654435761UL) % 60) / 10.0;   // 7.5~13.5 m
                double r = h * 0.30;

                // 树干
                double bx1, by1, d1, bx2, by2, d2;
                p.Project(o.X, baseY, o.Z, out bx1, out by1, out d1);
                p.Project(o.X, baseY + h * 0.42, o.Z, out bx2, out by2, out d2);
                sink.Line(ORD_TREE, d2, bx1, by1, bx2, by2, TREE_TRUNK, Math.Max(1.0, r * p.Scale * 0.22), 0.95);

                // 树冠：用三段递减的菱形叠出「上尖下宽」，比单个方块像树
                bool conifer = ((seed + (ulong)i) % 3) != 0;
                string canopy = conifer ? TREE_CANOPY : TREE_CANOPY_ALT;
                int layers = conifer ? 3 : 2;
                for (int L = 0; L < layers; L++)
                {
                    double f0 = 0.38 + L * 0.20;
                    double f1 = 0.38 + (L + 1) * 0.20;
                    double rr = conifer ? r * (1.0 - L * 0.22) : r * (1.0 - L * 0.15);
                    PushCone(sink, p, o.X, baseY + h * f0, baseY + h * f1, o.Z, rr,
                        ORD_TREE + 1 + L, ShadeColor(canopy, 0.80 + L * 0.12));
                }
            }
        }

        // ---------------- 建筑 ----------------

        /// <summary>
        /// 建筑（需求 6 的重点）：
        ///  · 有真实尺寸（SizeXM/SizeZM/HeightM）⇒ 按真实占地与楼高画方盒，**按四元数解出的 yaw 旋转**；
        ///  · 没有真实尺寸 ⇒ 作者原话「做不到一样就方块，长度高度一样就行」：
        ///    占地取同类楼的中位数、高度取同类楼的中位数，画一个等尺寸方盒（绝不画成一张纸）。
        ///  · 楼顶加女儿墙与分隔线，立面上按真实占地数出窗格（数量随占地走，不是固定几扇）。
        /// </summary>
        private static void CollectObjects(Sink sink, CaptureModel m, Proj p, ulong seed, Light lt)
        {
            if (m.Objects == null || m.Objects.Count == 0) return;

            // 同类中位数：给「没有真实尺寸」的楼一个像样的默认占地/高度
            List<double> bsx = new List<double>(), bsz = new List<double>(), bsy = new List<double>();
            for (int i = 0; i < m.Objects.Count; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null || o.Kind != "building") continue;
                if (o.SizeXM > 0.1) bsx.Add(o.SizeXM);
                if (o.SizeZM > 0.1) bsz.Add(o.SizeZM);
                if (o.HeightM > 0.1) bsy.Add(o.HeightM);
            }
            double medX = Median(bsx, 14.0), medZ = Median(bsz, 14.0), medY = Median(bsy, 11.0);

            int drawn = 0;
            for (int i = 0; i < m.Objects.Count && drawn < kMaxBuildings; i++)
            {
                CaptureObject o = m.Objects[i];
                if (o == null) continue;
                if (o.Kind == "tree") continue;             // 树归植被那一层
                if (o.Kind != "building" && o.Kind != "prop") continue;
                drawn++;

                bool real = o.SizeXM > 0.1 && o.SizeZM > 0.1;
                double halfX = (real ? o.SizeXM : medX) * 0.5;
                double halfZ = (real ? o.SizeZM : medZ) * 0.5;
                double h = o.HeightM > 0.1 ? o.HeightM
                    : (o.Kind == "prop" ? 3.0 : medY);
                if (h < 1.0) h = 1.0;
                if (h > 320.0) h = 320.0;
                if (halfX < 0.8) halfX = 0.8;
                if (halfZ < 0.8) halfZ = 0.8;

                double yaw = YawOf(o);
                double baseY = o.GroundY + o.Elevation;

                // v0.13.0 需求 7：**投影**。作者说「完全看不清楚有什么」—— 没有影子的白盒子贴在草地上看不出高低。
                // 落影 = 楼底四边形沿光线方向在**地面**上拉出的那一块（平行光 ⇒ 平移 + 拉伸）。
                // 画在 ORD_TERRAIN 与 ORD_ZONE 之间，所以它压在地上、又被路/楼盖住。
                if (o.Kind == "building" && h > 2.0)
                {
                    double shLen = Math.Min(h * 1.15, 60.0) / Math.Max(0.35, lt.Ly);
                    double shX = o.X - lt.Lx * shLen * 0.85;
                    double shZ = o.Z - lt.Lz * shLen * 0.85;
                    DrawShadow(sink, p, o.X, baseY, o.Z, shX, shZ, halfX, halfZ, yaw);
                }
                DrawBuilding(sink, p, o.X, baseY, o.Z, halfX, halfZ, h, yaw, seed, (ulong)i,
                    o.Kind == "prop", lt);
            }
        }

        /// <summary>
        /// 落影：楼底四边形**平移**到光线在地面上的落点，画成一块压暗的多边形。
        ///
        /// v0.13.0 需求 7 的「完全看不清楚有什么」有一半是**没有影子**：一堆白盒子贴在同一片绿上，
        /// 眼睛分不出谁高谁低、谁离谁远。平行光下的影子是「平移 + 同形」，所以这里不做透视变换，
        /// 只把四边形搬到 shX/shZ 再投影 —— 便宜，而且与楼自己的占地严格同形。
        /// 画在 ORD_ZONE-2：压在地皮之上、功能区块/道路/楼之下（影子不该盖住路面）。
        /// </summary>
        private static void DrawShadow(Sink sink, Proj p, double wx, double baseY, double wz,
            double shX, double shZ, double halfX, double halfZ, double yaw)
        {
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            double[,] loc = { { -halfX, -halfZ }, { halfX, -halfZ }, { halfX, halfZ }, { -halfX, halfZ } };
            double[] xs = new double[4], ys = new double[4];
            double y = baseY + 0.06;                 // 略高于地面，免得与地形同深度打架
            for (int k = 0; k < 4; k++)
            {
                double lx = loc[k, 0], lz = loc[k, 1];
                double px = shX + lx * cy - lz * sy;
                double pz = shZ + lx * sy + lz * cy;
                double s0, s1, d;
                p.Project(px, y, pz, out s0, out s1, out d);
                xs[k] = s0; ys[k] = s1;
            }
            sink.Poly(ORD_ZONE - 2, 1e6, xs, ys, 4, "#0a1512", 0.26, null, 0, 1.0);
        }

        /// <summary>
        /// 一栋楼：底面四边形 + 四个立面的可见面 + 楼顶。
        /// 可见性靠「面的法线朝不朝相机」判（背面剔除），于是不管 yaw 是多少，画出来都对。
        /// </summary>
        private static void DrawBuilding(Sink sink, Proj p, double wx, double baseY, double wz,
            double halfX, double halfZ, double h, double yaw, ulong seed, ulong idx, bool isProp, Light lt)
        {
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            // 局部 (x,z) → 世界
            double[] lx = new double[4], lz = new double[4];
            double[] cxw = new double[4], czw = new double[4];
            double[,] loc = { { -halfX, -halfZ }, { halfX, -halfZ }, { halfX, halfZ }, { -halfX, halfZ } };
            for (int k = 0; k < 4; k++)
            {
                lx[k] = loc[k, 0]; lz[k] = loc[k, 1];
                cxw[k] = wx + lx[k] * cy - lz[k] * sy;
                czw[k] = wz + lx[k] * sy + lz[k] * cy;
            }

            // 相机在哪个方向（世界）：用投影后的相对位移判可见面
            // 简化：直接判「面中心到相机中心」与面法线点乘（相机指向中心，故取反）
            double toCamX = p.Cx - wx, toCamZ = p.Cz - wz;
            double tl = Math.Sqrt(toCamX * toCamX + toCamZ * toCamZ);
            if (tl > 1e-9) { toCamX /= tl; toCamZ /= tl; }

            double roofY = baseY + h;
            // 立面基准亮度：v0.12.0 第一版给 0.66 太暗，整栋楼糊成一块深灰板（实拍很明显）。
            // 现在墙面基调亮、只让背光面暗下来 —— 深色面板上「亮楼」才立得起来。
            // v0.13.0：墙面明暗改成 kWallShadeMin/Max 两个常量算（见下面立面循环），
            // 这个旧的基准值已无人使用 —— 留着会让编译器报 CS0219，也让下一个人以为它还在起作用。
            // 屋顶
            double[] rxs = new double[4], rys = new double[4];
            double rdepth = 0;
            for (int k = 0; k < 4; k++)
            {
                double s0, s1, d;
                p.Project(cxw[k], roofY, czw[k], out s0, out s1, out d);
                rxs[k] = s0; rys[k] = s1; if (d > rdepth) rdepth = d;
            }
            // v0.13.0 需求 7：屋顶是这个俯角下的**主体**，它与墙必须一眼分得开（上一版两者只差一档灰）。
            string roofCol = ((idx % 5) == 0) ? BUILDING_ROOF_ALT : BUILDING_ROOF;
            sink.Poly(ORD_BUILDING + 3, rdepth, rxs, rys, 4, ShadeColor(roofCol, 1.02 + 0.12 * lt.Ly), 1.0,
                "#4a4d51", 0.5, 0.55);

            // 四个立面：只画朝着相机的那两个（背后的被自己挡住，画了也只是浪费节点）
            for (int k = 0; k < 4; k++)
            {
                int k2 = (k + 1) % 4;
                double ex = cxw[k2] - cxw[k];
                double ez = czw[k2] - czw[k];
                // 向外法线（(ex,ez) 逆时针时外法线是 (ez,-ex)）
                double nxv = ez, nzv = -ex;
                double nl = Math.Sqrt(nxv * nxv + nzv * nzv);
                if (nl < 1e-9) continue;
                nxv /= nl; nzv /= nl;
                if (nxv * toCamX + nzv * toCamZ <= 0.02) continue;   // 背朝相机：跳过

                // v0.13.0 需求 7：**两面的明暗要拉开**。
                // 上一版是 shadeBase(0.88) + 0.30*lam —— 而 lam 只由水平光分量给（俯角 48° 时
                // Lx/Lz 本来就不大），两面墙算出来常常只差 3~4 个色阶 ⇒ 放大看就是一张折纸。
                // 现在：向阳面 1.00、背光面 0.62，跨度足够让人一眼分出「这是个立体的盒子」。
                double lam = Math.Max(0.0, nxv * lt.Lx + nzv * lt.Lz);
                double shade = kWallShadeMin + (kWallShadeMax - kWallShadeMin) * lam;
                string wall = ShadeColor(BUILDING_WALL, shade);

                double[] fxs = new double[4], fys = new double[4];
                double fd = 0;
                double s0, s1, d;
                p.Project(cxw[k], baseY, czw[k], out s0, out s1, out d); fxs[0] = s0; fys[0] = s1; fd += d;
                p.Project(cxw[k2], baseY, czw[k2], out s0, out s1, out d); fxs[1] = s0; fys[1] = s1; fd += d;
                p.Project(cxw[k2], roofY, czw[k2], out s0, out s1, out d); fxs[2] = s0; fys[2] = s1; fd += d;
                p.Project(cxw[k], roofY, czw[k], out s0, out s1, out d); fxs[3] = s0; fys[3] = s1; fd += d;
                fd *= 0.25;

                sink.Poly(ORD_BUILDING + 2, fd, fxs, fys, 4, wall, 1.0, null, 0, 1.0);

                // v0.13.0 需求 7：**墙脚压暗**（假的环境光遮蔽）。楼与地面之间没有这条过渡时，
                // 整栋楼看起来像贴上去的贴纸；一条 18% 高的暗带就足够让它"坐"在地上。
                // 高度按屏幕像素算（不按世界高度）：远近距离不同，但视觉上都是"贴着地的那一窄条"。
                {
                    double[] bxs = new double[4], bys = new double[4];
                    double band = Math.Min(0.22, 6.0 / Math.Max(4.0, h * (fd > 1e-6 ? 1.0 : 1.0)));
                    for (int t = 0; t < 4; t++)
                    {
                        int src = (t < 2) ? t : 5 - t;      // 0,1 是墙脚两点；再把另外两点沿墙高按 band 抬起
                        bxs[t] = fxs[src];
                        bys[t] = fys[src];
                    }
                    // 上沿 = 下沿 + (顶-底)*band
                    bxs[2] = fxs[2] + (fxs[3] - fxs[2]) * 0.0;
                    for (int t = 2; t < 4; t++)
                    {
                        int foot = (t == 2) ? 1 : 0;
                        int top = (t == 2) ? 2 : 3;
                        bxs[t] = fxs[foot] + (fxs[top] - fxs[foot]) * band;
                        bys[t] = fys[foot] + (fys[top] - fys[foot]) * band;
                    }
                    sink.Poly(ORD_BUILDING + 2, fd - 0.005, bxs, bys, 4,
                        ShadeColor(wall, 0.72), 1.0, null, 0, 1.0);
                }

                // 窗格：按真实墙面长度定数量（需求 6：占地真实 ⇒ 窗数跟着真实）
                double wallLenM = Math.Sqrt(ex * ex + ez * ez);
                if (!isProp && h > 4.0 && wallLenM > 3.0)
                {
                    int cols = Math.Max(2, Math.Min(14, (int)Math.Round(wallLenM / (h > 30 ? 5.0 : 6.5))));
                    int rows = Math.Max(1, Math.Min(10, (int)Math.Round((h - 2.0) / 4.2)));
                    DrawWindows(sink, fd - 0.01, fxs, fys, cols, rows, seed, idx, (ulong)k);
                }
            }
        }

        /// <summary>一面的窗格：按行列在四边形里做双线性插值，点亮谁由种子决定（同一份蓝图每次一样）。</summary>
        private static void DrawWindows(Sink sink, double depth, double[] xs, double[] ys,
            int cols, int rows, ulong seed, ulong idx, ulong face)
        {
            if (cols < 1 || rows < 1) return;
            // 只给一部分窗上色（太整齐反而不像）
            double cellW = 0.55 / cols;      // 窗宽占面宽的比例
            double cellH = 0.42 / rows;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    ulong hsh = Hsh(seed ^ (idx * 0x9E3779B97F4A7C15UL) ^ (face << 20) ^ (ulong)(r * 131 + c));
                    if ((hsh % 100) >= 38) continue;      // 38% 的窗亮着
                    double u0 = (c + 0.22) / cols, u1 = (c + 0.78) / cols;
                    double v0 = (r + 0.28) / rows, v1 = (r + 0.72) / rows;
                    double[] wx = new double[4], wy = new double[4];
                    Bilinear(xs, ys, u0, v0, out wx[0], out wy[0]);
                    Bilinear(xs, ys, u1, v0, out wx[1], out wy[1]);
                    Bilinear(xs, ys, u1, v1, out wx[2], out wy[2]);
                    Bilinear(xs, ys, u0, v1, out wx[3], out wy[3]);
                    // 亮的窗：偏暖的黄
                    string col = ((hsh >> 8) % 3) == 0 ? "#ffd98a" : "#e8c574";
                    sink.Poly(ORD_BUILDING + 4, depth, wx, wy, 4, col, 0.55, null, 0, 1.0);
                }
            }
            // 未使用（保留形状参数意义）
            double _ = cellW + cellH;
        }

        private static void Bilinear(double[] xs, double[] ys, double u, double v, out double rx, out double ry)
        {
            // 顶点次序：0=左下 1=右下 2=右上 3=左上
            double bx0 = xs[0] + (xs[1] - xs[0]) * u;
            double by0 = ys[0] + (ys[1] - ys[0]) * u;
            double bx1 = xs[3] + (xs[2] - xs[3]) * u;
            double by1 = ys[3] + (ys[2] - ys[3]) * u;
            rx = bx0 + (bx1 - bx0) * v;
            ry = by0 + (by1 - by0) * v;
        }

        // ---------------- 区界 ----------------

        /// <summary>区界那一圈描边（细、半透明，提示「这块地的边界在哪」）。</summary>
        private static void CollectDistrictEdge(Sink sink, CaptureModel m, Proj p)
        {
            if (!HasRing(m)) return;
            int n = Math.Min(m.RingX.Length, m.RingZ.Length);
            if (n < 3) return;
            double lastX = 0, lastY = 0, lastD = 0;
            bool first = true;
            for (int i = 0; i <= n; i++)
            {
                int k = i % n;
                double y = m.RingY != null && k < m.RingY.Length ? m.RingY[k] : m.CenterGroundY;
                double rel = y - m.CenterGroundY + 1.2;
                double s0, s1, d;
                p.Project(m.RingX[k], rel, m.RingZ[k], out s0, out s1, out d);
                if (!first) sink.Line(ORD_EDGE, Math.Max(d, lastD), lastX, lastY, s0, s1, EDGE_COLOR, 1.4, 0.75);
                lastX = s0; lastY = s1; lastD = d; first = false;
            }
        }

        // ---------------- 几何helper ----------------

        private static double[][] BuildQuad(double wx, double wy, double wz, double halfX, double halfZ, double yaw)
        {
            double cy = Math.Cos(yaw), sy = Math.Sin(yaw);
            double[][] loc = { new double[] { -halfX, -halfZ }, new double[] { halfX, -halfZ },
                               new double[] { halfX, halfZ }, new double[] { -halfX, halfZ } };
            double[][] outp = new double[4][];
            for (int k = 0; k < 4; k++)
            {
                outp[k] = new double[] {
                    wx + loc[k][0] * cy - loc[k][1] * sy,
                    wy,
                    wz + loc[k][0] * sy + loc[k][1] * cy };
            }
            return outp;
        }

        private static void PushQuad(Sink sink, Proj p, double[][] corners, int order,
            string fill, double fillOpacity, string stroke, double strokeWidth)
        {
            int n = corners.Length;
            double[] xs = new double[n], ys = new double[n];
            double sumD = 0;
            for (int k = 0; k < n; k++)
            {
                double s0, s1, d;
                p.Project(corners[k][0], corners[k][1], corners[k][2], out s0, out s1, out d);
                xs[k] = s0; ys[k] = s1; sumD += d;
            }
            sink.Poly(order, sumD / n, xs, ys, n, fill, fillOpacity, stroke, strokeWidth, 1.0);
        }

        /// <summary>一段锥形（树冠用）：底圈 + 顶点，画成三角形面片拼成的锥体近似。</summary>
        private static void PushCone(Sink sink, Proj p, double wx, double baseY, double topY, double wz,
            double r, int order, string col)
        {
            const int seg = 6;
            double[] bx = new double[seg], by = new double[seg];
            double sumD = 0;
            for (int k = 0; k < seg; k++)
            {
                double a = k * Math.PI * 2 / seg;
                double s0, s1, d;
                p.Project(wx + Math.Cos(a) * r, baseY, wz + Math.Sin(a) * r, out s0, out s1, out d);
                bx[k] = s0; by[k] = s1; sumD += d;
            }
            double tx, ty, td;
            p.Project(wx, topY, wz, out tx, out ty, out td);
            sumD /= seg;
            // 侧面：每个相邻两点 + 顶点组成三角形
            for (int k = 0; k < seg; k++)
            {
                int k2 = (k + 1) % seg;
                double shade = 0.72 + 0.34 * ((k % 3) * 0.16);
                sink.Poly(order, sumD, new double[] { bx[k], bx[k2], tx }, new double[] { by[k], by[k2], ty }, 3,
                    ShadeColor(col, shade), 1.0, null, 0, 1.0);
            }
        }

        /// <summary>四元数 → yaw（绕 y 轴）。建筑朝向就靠这个（需求 6：建筑方向要真）。</summary>
        private static double YawOf(CaptureObject o)
        {
            // q = (x,y,z,w)；绕 y 的偏航角 = atan2(2(wy + xz), 1 - 2(y² + z²))
            double x = o.Qx, y = o.Qy, z = o.Qz, w = o.Qw;
            double len = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (len < 1e-6) return 0d;
            x /= len; y /= len; z /= len; w /= len;
            double v = 2.0 * (w * y + x * z);
            double u = 1.0 - 2.0 * (y * y + z * z);
            if (Math.Abs(v) < 1e-9 && Math.Abs(u) < 1e-9) return 0d;
            return Math.Atan2(v, u);
        }

        private static double Median(List<double> v, double fallback)
        {
            if (v == null || v.Count == 0) return fallback;
            v.Sort();
            return v[v.Count / 2];
        }

        private static ulong Hsh(ulong x)
        {
            x ^= x >> 33; x *= 0xff51afd7ed558ccdUL;
            x ^= x >> 33; x *= 0xc4ceb9fe1a85ec53UL;
            x ^= x >> 33;
            return x;
        }

        // ---------------- 输出 ----------------

        /// <summary>画家算法：远的先画。同深度按 Order（地形 → 水 → 功能 → 路 → 树 → 楼 → 界）。</summary>
        private static string Render(List<Item> items, CaptureModel m, ulong seed)
        {
            items.Sort(delegate (Item a, Item b)
            {
                int c = b.Depth.CompareTo(a.Depth);
                if (c != 0) return c;
                return a.Order.CompareTo(b.Order);
            });

            StringBuilder sb = new StringBuilder(1024 * 256);
            sb.Append(Header(kWidth, kHeight));
            // 底色 + 一层自上而下的深色渐变（让画面有纵深，不是一块死板）
            sb.Append("<defs>");
            sb.Append("<linearGradient id=\"bg\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\">");
            sb.Append("<stop offset=\"0\" stop-color=\"#0e1822\"/>");
            sb.Append("<stop offset=\"1\" stop-color=\"#0a1017\"/>");
            sb.Append("</linearGradient>");
            sb.Append("</defs>");
            sb.Append("<rect width=\"").Append(kWidth).Append("\" height=\"").Append(kHeight)
              .Append("\" fill=\"url(#bg)\"/>");

            // 按 fill/stroke 分组能显著缩短文件，但 Cohtml 对 <g> 的继承支持没必要冒险 —— 逐图元写全。
            for (int i = 0; i < items.Count; i++)
            {
                Item it = items[i];
                if (it.Fill == null && it.Stroke == null) continue;
                sb.Append("<polygon points=\"");
                for (int k = 0; k < it.Xs.Length; k++)
                {
                    if (k > 0) sb.Append(' ');
                    sb.Append(N(it.Xs[k])).Append(',').Append(N(it.Ys[k]));
                }
                sb.Append('"');
                if (it.Fill != null)
                {
                    sb.Append(" fill=\"").Append(it.Fill).Append('"');
                    if (it.FillOpacity < 0.999) sb.Append(" fill-opacity=\"").Append(N(it.FillOpacity)).Append('"');
                }
                else sb.Append(" fill=\"none\"");
                if (it.Stroke != null && it.StrokeWidth > 0)
                {
                    sb.Append(" stroke=\"").Append(it.Stroke).Append('"');
                    sb.Append(" stroke-width=\"").Append(N(it.StrokeWidth)).Append('"');
                    if (it.StrokeOpacity < 0.999)
                        sb.Append(" stroke-opacity=\"").Append(N(it.StrokeOpacity)).Append('"');
                    sb.Append(" stroke-linejoin=\"round\" stroke-linecap=\"round\"");
                }
                sb.Append("/>");
            }
            sb.Append("</svg>");
            return sb.ToString();
        }

        private static string Header(int w, int h)
        {
            return "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"" + w + "\" height=\"" + h +
                   "\" viewBox=\"0 0 " + w + " " + h + "\">";
        }

        // ---------------- 颜色 ----------------

        private static string ShadeColor(string rgb, double k)
        {
            int r, g, b;
            if (!ParseRgb(rgb, out r, out g, out b)) return rgb;
            return Rgb(Shade(r, k), Shade(g, k), Shade(b, k));
        }

        private static string MixColor(string a, string b, double f)
        {
            int ar, ag, ab, br, bg, bb;
            if (!ParseRgb(a, out ar, out ag, out ab) || !ParseRgb(b, out br, out bg, out bb)) return a;
            if (f < 0) f = 0; else if (f > 1) f = 1;
            return Rgb(Lerp(ar, br, f), Lerp(ag, bg, f), Lerp(ab, bb, f));
        }

        private static bool ParseRgb(string c, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(c) || c.Length < 7 || c[0] != '#') return false;
            return int.TryParse(c.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && int.TryParse(c.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && int.TryParse(c.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        private static int Lerp(int a, int b, double f)
        {
            return (int)Math.Round(a + (b - a) * f);
        }

        private static int Shade(int c, double k)
        {
            int v = (int)Math.Round(c * k);
            if (v < 0) v = 0; else if (v > 255) v = 255;
            return v;
        }

        private static string Rgb(int r, int g, int b)
        {
            return "#" + r.ToString("x2", CultureInfo.InvariantCulture)
                       + g.ToString("x2", CultureInfo.InvariantCulture)
                       + b.ToString("x2", CultureInfo.InvariantCulture);
        }

        /// <summary>数字格式化：定点 1 位小数、去尾零（SVG 要短，也要避免科学计数法）。</summary>
        private static string N(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            double r = Math.Round(v, 1);
            if (Math.Abs(r) < 0.05) return "0";
            return r.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }
}
