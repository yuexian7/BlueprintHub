using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「3D 面貌图」：把一个区的采集结果画成一张**等距 3D 矢量图**（SVG）。
    ///
    /// 用途只有一个 —— 上传视图左边那块大图，以及那颗「和3D面貌图一样」按钮指的同一张图。
    /// 所以这个类必须住在 <c>Bpc/</c>（纯逻辑、一个游戏类型都不碰），这样 tests/t3 能离线
    /// 造一个 <see cref="CaptureModel"/> 把图直接产出来看 —— 见 README《本地怎么测》那一行。
    ///
    /// 三条口径：
    ///  · **画的是真数据**：地形起伏取 <c>TerrainDeltasCm</c>，道路取 <c>Edges</c> 的真实走向，
    ///    建筑取 <c>Objects</c> 的真实位置。形状与细节刻意不追求精确（需求原话），要的是
    ///    「一眼看出这块地长什么样」。
    ///  · **种子只驱动表现层**：相机方位角、建筑高度、光照方向由 seed 决定（每次生成换新种子 ⇒
    ///    每次长得不一样），而地形与路网本身一个字都不改 —— 变的只是怎么看它。
    ///  · **全本地**：不连任何地图服务，输入只有 <see cref="CaptureModel"/> 与 seed。
    ///
    /// 画法：画家算法。等距投影（绕 Y 转 45° 的整数倍 → 地面按 kTilt 压扁 → 按高度上抬），
    /// 地形按格子画棱柱（顶面 + 朝相机的侧面），路网与建筑**贴在地形表面上**（按高程网格取高），
    /// 按「离视点远近」从后往前画。侧面的可见性不是拍脑袋定的：对每条边算外法线，
    /// 和视线方向点乘 > 0 才是朝着相机的那一面。
    ///
    /// **高度比例尺是这里最容易踩的坑**（0.9.0 实拍踩过一次）：
    /// 地形比例尺若按「最大高差铺满 kMaxColumn」反推，一片几乎全平的地会得到几十~上百 px/m，
    /// 于是按米给的楼高被放大成几百像素的针。所以比例尺先**夹在 [kMinPxPerM, kMaxPxPerM]**，
    /// 而楼高一律**用像素给**（再除以比例尺换回米）—— 楼永远只有那么高，与地形夸张程度无关。
    /// </summary>
    public static class VizSvg
    {
        // ---------------- 画布 ----------------
        /// <summary>画布宽（rem）。与 .bph-up-canvas 的 845rem 一致，1:1 落屏不用缩放。</summary>
        public const int kWidth = 845;
        /// <summary>画布高（rem）。与 .bph-up-canvas 的 520rem 一致。</summary>
        public const int kHeight = 520;

        /// <summary>地面平面在屏幕上的纵向压缩。0.5 就是教科书那个 2:1 等距。</summary>
        private const double kTilt = 0.5;
        /// <summary>高度比例尺（px/m）的上下限。夹住它，平地才不会被放大成针林、 深谷才顶不出画布。</summary>
        private const double kMinPxPerM = 0.45;
        private const double kMaxPxPerM = 6.0;
        /// <summary>最大地形落差（px）：比例尺上限之外的第二个保险。</summary>
        private const double kMaxReliefPx = 170.0;
        /// <summary>柱子最小视觉厚度（px）：完全平的格子也要看得见一块面，不然整张图看着是空的。</summary>
        private const double kMinColumn = 4.0;
        /// <summary>建筑的视觉高度区间（**像素**，不是米 —— 见类注释里那段「最容易踩的坑」）。</summary>
        private const double kBldMinPx = 7.0;
        private const double kBldMaxPx = 22.0;

        // ---------------- 数量硬闸（与 CoverSvg 同一套口径：一律先画前 N 个，别让一张图几 MB）----------------
        public const int kMaxTerrainCells = 44;      // 地形栅格每边采样数
        public const int kMaxRoads = 900;           // 道路条数
        public const int kMaxBuildings = 2200;      // 建筑栋数
        public const int kMaxProps = 1200;          // 道具 / 树
        public const int kMaxRingPts = 200;

        private const double kPadX = 40.0;
        private const double kPadTop = 18.0;
        private const double kPadBottom = 22.0;

        /// <summary>
        /// seed 的四个相机方位（度）。取 45° 的四个象限而不是任意角：
        /// 只有正等距才正好露出**两个**侧面（教科书那种菱形盒子的观感），角度乱取会多画或少画一个面。
        /// </summary>
        private static readonly double[] AZIMUTH_DEG = { 45.0, 135.0, 225.0, 315.0 };

        // ---------------- 调色板 ----------------
        // 地形色带（低 → 高）：草绿 → 土黄 → 近雪。与详情页地形晕渲那套（UI/src/detail.tsx）同源，
        // 免得同一块地在两个界面里一个绿一个蓝。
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

        /// <summary>
        /// 出一张图。<paramref name="seed"/> 相同 ⇒ 逐字节相同（t3 有断言）；不同 ⇒ 相机方位 / 楼高 / 光照不同。
        /// 输入为 null 或空采集不抛，产出一张有底板的图 —— 界面上仍然是一幅画，而不是一个破图。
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

            // 相机方位：种子决定四个方位里挑哪一个
            int azIdx = (int)(seed % (ulong)AZIMUTH_DEG.Length);
            double theta = AZIMUTH_DEG[azIdx] * Math.PI / 180d;
            double ct = Math.Cos(theta), st = Math.Sin(theta);

            // 旋转后的投影跨度 → 缩放。顶部留出落差的余量，不然最高的山会顶出画布。
            double spanU = w * Math.Abs(ct) + h * Math.Abs(st);
            double spanV = w * Math.Abs(st) + h * Math.Abs(ct);
            double availW = kWidth - kPadX * 2d;
            double availH = kHeight - kPadTop - kPadBottom - kMaxReliefPx * 0.6d;
            double scale = Math.Min(availW / Math.Max(1d, spanU), availH / Math.Max(1d, spanV * kTilt));
            if (double.IsNaN(scale) || scale <= 0d) scale = 0.05d;

            double originX = kWidth * 0.5d;
            double originY = kPadTop + (availH + kMaxReliefPx * 0.6d) * 0.5d + kMaxReliefPx * 0.30d;

            // 高度比例尺：按真实落差反推，**然后夹住**。这行 clamp 是平地不被画成针林的关键。
            bool hasTerrain = m.TerrainNx > 0 && m.TerrainNy > 0 && m.TerrainDeltasCm.Count >= m.TerrainNx * m.TerrainNy;
            double spanCm = hasTerrain ? TerrainSpanCm(m) : 0d;
            double pxPerM = kMaxPxPerM;
            if (spanCm > 1e-6)
            {
                pxPerM = Math.Min(kMaxReliefPx / (spanCm / 100d), kMaxPxPerM);
                if (pxPerM < kMinPxPerM) pxPerM = kMinPxPerM;
            }

            Proj p = new Proj(m, cx, cz, ct, st, scale, originX, originY, pxPerM);

            StringBuilder sb = new StringBuilder(96 * 1024);
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(kWidth)
              .Append("\" height=\"").Append(kHeight)
              .Append("\" viewBox=\"0 0 ").Append(kWidth).Append(' ').Append(kHeight).Append("\">");

            // 天空：一层竖直渐变当底，比纯色更像「一张地图」
            sb.Append("<defs><linearGradient id=\"vsky\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\">")
              .Append("<stop offset=\"0\" stop-color=\"").Append(SKY_TOP).Append("\"/>")
              .Append("<stop offset=\"1\" stop-color=\"").Append(SKY_BOTTOM).Append("\"/>")
              .Append("</linearGradient></defs>");
            sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"url(#vsky)\"/>");

            // 光照方向：种子决定。8 个朝向轮流，每次换一幅，山体的受光面/背光面就换了一边。
            double lightAngle = ((seed / (ulong)AZIMUTH_DEG.Length) % 8UL) * (Math.PI / 4d);
            double lx = Math.Cos(lightAngle), lz = Math.Sin(lightAngle);

            // ---- 地形棱柱（已按区界裁剪，所以那一坨的形状就是这块地的形状）----
            DrawTerrain(sb, m, p, lx, lz);

            // ---- 区界描边：贴着地形表面走，一眼看出「这一块是哪」 ----
            DrawDistrictEdge(sb, m, p);

            // ---- 路网 / 建筑 / 道具：按离视点的远近从后往前画 ----
            var items = new List<Item>();
            CollectRoads(m, p, items);
            CollectObjects(m, p, seed, items);
            items.Sort((a, b) => a.V.CompareTo(b.V));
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

        /// <summary>
        /// 等距投影 + 地形取高。
        /// 世界 (x,z) 绕中心转 θ 落到 (u,v)，屏幕 x = u，屏幕 y = v·kTilt − 高度·pxPerM。
        /// v 大的那一侧离相机更近（画家算法里后画 = 压在上面）。
        /// <see cref="HeightM"/> 是双线性取高程网格：路网与建筑必须贴着地表走，不能埋进山里。
        /// </summary>
        private sealed class Proj
        {
            private readonly CaptureModel m;
            private readonly double cx, cz, ct, st, scale, ox, oy, pxPerM;

            public Proj(CaptureModel m, double cx, double cz, double ct, double st,
                        double scale, double ox, double oy, double pxPerM)
            {
                this.m = m; this.cx = cx; this.cz = cz; this.ct = ct; this.st = st;
                this.scale = scale; this.ox = ox; this.oy = oy; this.pxPerM = pxPerM;
                Cx = cx; Cz = cz; Ct = ct; St = st;
            }
            public double Cx { get; private set; }
            public double Cz { get; private set; }
            public double Ct { get; private set; }
            public double St { get; private set; }
            /// <summary>高度比例尺：1 米 = 多少像素。楼高就是用它换算的。</summary>
            public double PxPerM { get { return pxPerM; } }
            /// <summary>地面比例尺：1 米 = 多少像素（不含高度夸张）。楼的地盘大小用它。</summary>
            public double ScaleOf() { return scale; }

            public double U(double wx, double wz) { return ((wx - cx) * ct - (wz - cz) * st) * scale; }
            public double V(double wx, double wz) { return ((wx - cx) * st + (wz - cz) * ct) * scale; }
            public double X(double wx, double wz) { return ox + U(wx, wz); }
            public double Y(double wx, double wz, double wy) { return oy + V(wx, wz) * kTilt - wy * pxPerM; }

            /// <summary>给一段视觉高度（像素），换回世界米 —— 楼高就走这条路，所以与地形夸张程度无关。</summary>
            public double MetersFor(double px) { return px / Math.Max(1e-6, pxPerM); }

            /// <summary>地表高度（米，相对中心点地面）。双线性；没有网格或出界时给 0。</summary>
            public double HeightM(double wx, double wz)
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
        }

        private static double TerrainSpanCm(CaptureModel m)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = 0; i < m.TerrainDeltasCm.Count; i++)
            {
                double v = m.TerrainDeltasCm[i];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            return lo > hi ? 0d : hi - lo;
        }

        // ================= 地形 =================

        private sealed class Item
        {
            public double V;
            public string Body;
        }

        /// <summary>
        /// 地形按 (u,v) 网格重采样成 ≤ kMaxTerrainCells 见方（整倍数降采样，大区不会把节点数撑爆），
        /// 每格画一根柱子：一块地皮 + 朝相机的侧面。颜色由高程在色带上取，侧面上色 = 顶面 × 光照系数。
        ///
        /// **只画格子中心落在区界里的那些**（点在多边形内）—— 那一坨的轮廓因此就是这块地的形状，
        /// 而不是一圈矩形。这也是「生成所选市辖区的面貌」这句话的字面意思。
        /// </summary>
        private static void DrawTerrain(StringBuilder sb, CaptureModel m, Proj p, double lx, double lz)
        {
            int nx = m.TerrainNx, ny = m.TerrainNy;
            if (nx <= 0 || ny <= 0 || m.TerrainDeltasCm.Count < nx * ny) return;

            int step = Math.Max(1, (int)Math.Ceiling(Math.Max(nx, ny) / (double)kMaxTerrainCells));
            int cols = nx / step, rows = ny / step;
            if (cols < 1 || rows < 1) return;

            double lo = double.MaxValue, hi = double.MinValue;
            for (int i = 0; i < m.TerrainDeltasCm.Count; i++)
            {
                double v = m.TerrainDeltasCm[i];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            double span = hi - lo;
            if (span < 1e-6) span = 1e-6;

            double stepM = m.TerrainStepM * step;
            double minThickM = p.MetersFor(kMinColumn);
            var items = new List<Item>(cols * rows);

            for (int j = 0; j < rows; j++)
            {
                for (int i = 0; i < cols; i++)
                {
                    int si = i * step, sj = j * step;
                    double x0 = m.TerrainOriginX + si * m.TerrainStepM;
                    double z0 = m.TerrainOriginZ + sj * m.TerrainStepM;
                    double x1 = x0 + stepM, z1 = z0 + stepM;
                    double mx = (x0 + x1) * 0.5d, mz = (z0 + z1) * 0.5d;

                    // 裁剪到区界：中心落在区外的格子不画。没有区界（全采）就全画。
                    if (m.RingX != null && m.RingX.Length >= 3 && !Inside(m, mx, mz)) continue;

                    double hCm = m.TerrainDeltasCm[sj * nx + si];
                    double hM = hCm / 100d;
                    // 厚度下限：完全平的格子也要有一块面，不然整张图看着是空的
                    double topM = hM + minThickM;

                    string col = TerrainColor((hCm - lo) / span);
                    string dark = ShadeColor(col, 0.7);

                    // 四角按绕环 A→B→C→D（外法线分别是背面/右/正/左）
                    double ax = p.X(x0, z0), ay = p.Y(x0, z0, topM);
                    double bx = p.X(x1, z0), by = p.Y(x1, z0, topM);
                    double cx2 = p.X(x1, z1), cy2 = p.Y(x1, z1, topM);
                    double dx2 = p.X(x0, z1), dy2 = p.Y(x0, z1, topM);
                    double gx0 = p.Y(x0, z0, 0d), gx1 = p.Y(x1, z0, 0d), gy2 = p.Y(x1, z1, 0d), gy3 = p.Y(x0, z1, 0d);

                    var b = new StringBuilder(320);
                    if (Visible(p.Ct, p.St, 1, 0))       // A→B，背面
                        Poly(b, ax, ay, bx, by, bx, gx1, ax, gx0, ShadeColor(col, LightFactor(p.Ct, p.St, 1, 0, lx, lz)), null);
                    if (Visible(p.Ct, p.St, 0, 1))       // B→C，右侧面
                        Poly(b, bx, by, cx2, cy2, cx2, gy2, bx, gx1, ShadeColor(col, LightFactor(p.Ct, p.St, 0, 1, lx, lz)), null);
                    if (Visible(p.Ct, p.St, -1, 0))      // C→D，正面
                        Poly(b, cx2, cy2, dx2, dy2, dx2, gy3, cx2, gy2, ShadeColor(col, LightFactor(p.Ct, p.St, -1, 0, lx, lz)), null);
                    if (Visible(p.Ct, p.St, 0, -1))      // D→A，左侧面
                        Poly(b, dx2, dy2, ax, ay, ax, gx0, dx2, gy3, ShadeColor(col, LightFactor(p.Ct, p.St, 0, -1, lx, lz)), null);
                    Poly(b, ax, ay, bx, by, cx2, cy2, dx2, dy2, col, dark);

                    items.Add(new Item { V = p.V(mx, mz), Body = b.ToString() });
                }
            }

            items.Sort((a, b) => a.V.CompareTo(b.V));
            for (int i = 0; i < items.Count; i++) sb.Append(items[i].Body);
        }

        /// <summary>
        /// 射线法：点是否落在区界多边形内（地形裁剪与「楼在不在区里」都用它）。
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

        /// <summary>
        /// 一条边的外法线朝向相机吗。
        /// 屏幕 y = 视图的 v·kTilt − 高度，**v 大的那一侧画得靠下**（离相机近），
        /// 所以相机在 +v 方向 ⇒ 可见 ⇔ 外法线的 v 分量为正。
        ///
        /// 边的绕环顺序固定是 A(x0,z0)→B(x1,z0)→C(x1,z1)→D(x0,z1)，这个顺序下外法线是 (ez, -ex)：
        ///   A→B dir(+1,0) → (0,-1) 背面   B→C dir(0,+1) → (+1,0) 右侧面
        ///   C→D dir(-1,0) → (0,+1) 正面   D→A dir(0,-1) → (-1,0) 左侧面
        /// 方位角取 45° 的四个象限（真等距）时，B→C 与 C→D 同时可见 —— 正好是等距图那两个可见侧面。
        /// </summary>
        private static bool Visible(double ct, double st, int ex, int ez)
        {
            double nx = ez, nz = -ex;
            return (nx * st + nz * ct) > 0d;
        }

        /// <summary>
        /// 这一面被光照到多少：法线与光照方向点乘映射到 0.45~1.0 的明暗系数。
        /// 光照方向由种子决定 ⇒ 每次生成换一幅，山体的受光面/背光面就换了一边。
        /// </summary>
        private static double LightFactor(double ct, double st, int ex, int ez, double lx, double lz)
        {
            double nx = ez, nz = -ex;
            double dot = nx * (lx * ct - lz * st) + nz * (lx * st + lz * ct);
            return 0.45 + 0.55 * (0.5 + 0.5 * dot);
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

        /// <summary>把一个 rgb() 串按系数调明暗。解析不了就原样返回（宁可少个明暗，不要一张破图）。</summary>
        private static string ShadeColor(string rgb, double k)
        {
            if (rgb == null || k <= 0d) return rgb;
            if (!rgb.StartsWith("rgb(", StringComparison.Ordinal)) return rgb;
            int c1 = rgb.IndexOf(',');
            int c2 = rgb.IndexOf(',', c1 + 1);
            int close = rgb.IndexOf(')');
            if (c1 < 0 || c2 < 0 || close < c2) return rgb;
            int r, g, b;
            if (!int.TryParse(rgb.Substring(4, c1 - 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return rgb;
            if (!int.TryParse(rgb.Substring(c1 + 1, c2 - c1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out g)) return rgb;
            if (!int.TryParse(rgb.Substring(c2 + 1, close - c2 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out b)) return rgb;
            return "rgb(" + Shade(r, k) + "," + Shade(g, k) + "," + Shade(b, k) + ")";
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

        // ================= 区界描边 =================

        /// <summary>
        /// 区界轮廓顺着地表描一道亮线。它是「这一坨是哪块地」的答案，所以画在地形**之上**、路网之下，
        /// 而且逐点取地表高程 —— 贴着山脊走，不是一条飘在空中的直边。
        /// </summary>
        private static void DrawDistrictEdge(StringBuilder sb, CaptureModel m, Proj p)
        {
            int n = m.RingX == null ? 0 : m.RingX.Length;
            if (n < 3) return;
            if (m.RingClosed && n > 1
                && Math.Abs(m.RingX[0] - m.RingX[n - 1]) < 1e-4 && Math.Abs(m.RingZ[0] - m.RingZ[n - 1]) < 1e-4) n--;
            int stride = n > kMaxRingPts ? (n + kMaxRingPts - 1) / kMaxRingPts : 1;

            var pts = new StringBuilder(n * 12);
            for (int i = 0; i < n; i += stride)
            {
                double x = m.RingX[i], z = m.RingZ[i];
                if (pts.Length > 0) pts.Append(' ');
                pts.Append(N(p.X(x, z))).Append(',').Append(N(p.Y(x, z, p.HeightM(x, z) + p.MetersFor(kMinColumn))));
            }
            if (pts.Length == 0) return;
            sb.Append("<polygon points=\"").Append(pts).Append("\" fill=\"none\"")
              .Append(" stroke=\"#4bc3f1\" stroke-opacity=\"0.9\" stroke-width=\"2\" stroke-linejoin=\"round\"/>");
        }

        // ================= 路网 =================

        /// <summary>
        /// 道路按真实走向画成带状，逐点贴地（按高程网格取高），所以路是**爬坡**的而不是悬空直线。
        /// 主路（长度分位靠前）粗而亮，其余细而淡。Bezier 在的时候走曲线，没有就两点连线
        /// —— 与 CoverSvg 同一口径，不另立一套。
        /// </summary>
        private static void CollectRoads(CaptureModel m, Proj p, List<Item> items)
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
                string stroke = major ? ROAD_MAJOR_COLOR : ROAD_COLOR;
                string w = major ? "2.8" : "1.6";
                string op = major ? "0.95" : "0.75";

                var sb = new StringBuilder(512);
                if (e.Bezier != null && e.Bezier.Length >= 24)
                {
                    sb.Append("<path d=\"M");
                    for (int k = 0; k < 4; k++)
                    {
                        double bx = e.Bezier[k * 3], bz = e.Bezier[k * 3 + 2];
                        sb.Append(k == 0 ? "" : "C" + (k == 3 ? "" : " "));
                        sb.Append(N(p.X(bx, bz))).Append(' ').Append(N(p.Y(bx, bz, p.HeightM(bx, bz))));
                        if (k < 3) sb.Append(' ');
                    }
                    sb.Append("\" fill=\"none\" stroke=\"").Append(stroke).Append("\" stroke-opacity=\"").Append(op)
                      .Append("\" stroke-width=\"").Append(w).Append("\" stroke-linecap=\"round\"/>");
                    items.Add(new Item { V = p.V((e.Bezier[0] + e.Bezier[9]) * 0.5d, (e.Bezier[2] + e.Bezier[11]) * 0.5d), Body = sb.ToString() });
                }
                else
                {
                    CaptureNode a = m.Nodes[e.StartNode], b2 = m.Nodes[e.EndNode];
                    sb.Append("<path d=\"M").Append(N(p.X(a.X, a.Z))).Append(' ').Append(N(p.Y(a.X, a.Z, p.HeightM(a.X, a.Z))))
                      .Append("L").Append(N(p.X(b2.X, b2.Z))).Append(' ').Append(N(p.Y(b2.X, b2.Z, p.HeightM(b2.X, b2.Z))))
                      .Append("\" fill=\"none\" stroke=\"").Append(stroke).Append("\" stroke-opacity=\"").Append(op)
                      .Append("\" stroke-width=\"").Append(w).Append("\" stroke-linecap=\"round\"/>");
                    items.Add(new Item { V = p.V((a.X + b2.X) * 0.5d, (a.Z + b2.Z) * 0.5d), Body = sb.ToString() });
                }
            }
        }

        // ================= 建筑 / 道具 =================

        /// <summary>
        /// 建筑：一栋一根柱子（顶面 + 两个朝相机的侧面），**视觉高度按像素给**（kBldMinPx..kBldMaxPx），
        /// 再用 <see cref="Proj.MetersFor"/> 换回米 —— 所以不管地形被夸张成什么样，楼永远就那么高。
        /// 需求里「建筑的形状不追求精确」，所以位置是真的、高度是示意。
        /// 道具与树画成小三角，同样贴地。
        /// </summary>
        private static void CollectObjects(CaptureModel m, Proj p, ulong seed, List<Item> items)
        {
            ulong s = seed * 6364136223846793005UL + 1442695040888963407UL;
            int no = Math.Min(m.Objects.Count, kMaxBuildings + kMaxProps);
            int drawnB = 0, drawnP = 0;

            for (int i = 0; i < no; i++)
            {
                CaptureObject o = m.Objects[i];
                s ^= (ulong)(i * 2654435761u + 1u);
                double r1 = (double)((s >> 17) & 0xFFFF) / 65535.0;
                double gy = p.HeightM(o.X, o.Z);
                // 站在区外的楼不画（地形已经按区界裁了，楼跟着裁才是一整块）
                if (m.RingX != null && m.RingX.Length >= 3 && !Inside(m, o.X, o.Z)) continue;

                if (o.Kind == "building")
                {
                    if (drawnB >= kMaxBuildings) continue;
                    drawnB++;
                    double pxH = kBldMinPx + r1 * (kBldMaxPx - kBldMinPx);
                    double hM = p.MetersFor(pxH);
                    // 底面半边长按地面比例尺给（不是像素），保证楼在屏幕上是个**方块**而不是一根针 ——
                    // 6~7px 宽配 7~22px 高，视觉上才像房子。早先按 2.4/scale 给出来全是细线。
                    double halfM = Math.Max(4.0, 7.0 / Math.Max(1e-6, p.ScaleOf()));
                    double x0 = o.X - halfM, x1 = o.X + halfM, z0 = o.Z - halfM, z1 = o.Z + halfM;
                    double ax = p.X(x0, z0), ay = p.Y(x0, z0, gy + hM);
                    double bx = p.X(x1, z0), by = p.Y(x1, z0, gy + hM);
                    double cx2 = p.X(x1, z1), cy2 = p.Y(x1, z1, gy + hM);
                    double dx2 = p.X(x0, z1), dy2 = p.Y(x0, z1, gy + hM);
                    double gx0 = p.Y(x0, z0, gy), gx1 = p.Y(x1, z0, gy), gy2 = p.Y(x1, z1, gy), gy3 = p.Y(x0, z1, gy);
                    string col = "#e8c98a", dark = "#a8875a";

                    var sb = new StringBuilder(360);
                    if (Visible(p.Ct, p.St, 1, 0))       // A→B
                        Poly(sb, ax, ay, bx, by, bx, gx1, ax, gx0, dark, null);
                    if (Visible(p.Ct, p.St, 0, 1))       // B→C
                        Poly(sb, bx, by, cx2, cy2, cx2, gy2, bx, gx1, dark, null);
                    Poly(sb, ax, ay, bx, by, cx2, cy2, dx2, dy2, col, dark);
                    items.Add(new Item { V = p.V(o.X, o.Z), Body = sb.ToString() });
                }
                else if (o.Kind == "tree" || o.Kind == "prop")
                {
                    if (drawnP >= kMaxProps) continue;
                    drawnP++;
                    double x = p.X(o.X, o.Z), y = p.Y(o.X, o.Z, gy);
                    double sz = o.Kind == "tree" ? 3.2 : 2.0;
                    string col = o.Kind == "tree" ? "#4f9d5d" : "#9fc7e8";
                    var sb = new StringBuilder(96);
                    sb.Append("<polygon points=\"")
                      .Append(N(x)).Append(',').Append(N(y - sz))
                      .Append(' ').Append(N(x - sz * 0.7)).Append(',').Append(N(y))
                      .Append(' ').Append(N(x + sz * 0.7)).Append(',').Append(N(y))
                      .Append("\" fill=\"").Append(col).Append("\" fill-opacity=\"0.85\"/>");
                    items.Add(new Item { V = p.V(o.X, o.Z), Body = sb.ToString() });
                }
            }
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

        /// <summary>坐标一律保留 1 位小数（与 CoverSvg.N 同口径：再细就是白费字节）。</summary>
        private static string N(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            return v.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }
}