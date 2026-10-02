using System;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 地形节的解码与「晕渲预览」（0.5.5 需求 5）。
    ///
    /// 为什么要有这个东西：游戏里道路 / 建筑 / 摆件的放置预览是各自工具自带的 gizmo，
    /// 而**地形没有可编程的预览钩子** —— <c>Game.Tools.TerrainToolSystem</c> 的预览是跟着鼠标走的
    /// 笔刷圈（TerraformingBrushValues / TerrainToolTooltipSystem），没有任何入口接受一张外部高程图
    /// 去「先看看」。所以预览只能自己带：蓝图的地形节本来就存了一张 cm 精度的高差网格
    /// （meta: nx/ny/stepCm/origin + h: i16 高差，见 BpcCodec.EncodeTerrain），把它解出来画成
    /// 晕渲图，玩家在详情页就能先看清这块地是要堆山还是挖湖，再决定要不要套用。
    ///
    /// 纯函数、零 Unity 依赖：tests/t3 离线钉死解析与晕渲的确定性（同一份字节两次结果逐字节相同）。
    /// </summary>
    public static class TerrainKit
    {
        /// <summary>晕渲格的边长：24×24 = 576 个 rect，Cohtml 吃得下，也够看出地形走势。</summary>
        public const int PreviewCells = 24;

        /// <summary>详情页愿意为此下载的地形节上限：超过就如实说「预览略过」，不偷偷拖慢打开速度。</summary>
        public const long MaxPreviewBytes = 512L * 1024L;

        public sealed class Grid
        {
            public int Nx;
            public int Ny;
            public int StepCm;
            public int OriginXCm;
            public int OriginZCm;
            public short[] D;          // 相对中心点地面的高差（cm），行优先 ny 行 × nx 列
        }

        /// <summary>
        /// 从地形节 blob 解出高程网格。坏数据一律 false（少表 / 记录尺寸不对 / 条数对不上），
        /// 绝不抛：这一段跑在详情页的后台任务里，抛出去就是整页详情失败。
        /// </summary>
        public static bool TryParseGrid(byte[] blob, out Grid grid)
        {
            grid = null;
            if (blob == null || blob.Length == 0) return false;
            int code;
            var tables = BpcCodec.Decode(blob, out code);
            if (tables == null || tables.Count == 0) return false;
            BpcCodec.CapturedTable meta = null, h = null;
            for (int i = 0; i < tables.Count; i++)
            {
                if (tables[i].Name == "meta" && meta == null) meta = tables[i];
                else if (tables[i].Name == "h" && h == null) h = tables[i];
            }
            if (meta == null || h == null) return false;
            if (meta.RecordSize != BpcCodec.kTerrainMeta || meta.Count < 1) return false;
            if (h.RecordSize != BpcCodec.kTerrainSample) return false;

            int nx = meta.U16(0, 0);
            int ny = meta.U16(0, 2);
            int stepCm = meta.U16(0, 4);
            if (nx <= 0 || ny <= 0 || stepCm <= 0) return false;
            if ((long)nx * ny != h.Count) return false;          // 条数与网格对不上 = 坏节
            if (h.Count > 4 * 1024 * 1024) return false;         // 兜底：别为一张预览图开这么大的数组

            short[] d = new short[h.Count];
            for (int i = 0; i < h.Count; i++) d[i] = h.I16(i, 0);
            grid = new Grid
            {
                Nx = nx,
                Ny = ny,
                StepCm = stepCm,
                OriginXCm = (int)Math.Round(meta.M(0, 8) * 100d),
                OriginZCm = (int)Math.Round(meta.M(0, 12) * 100d),
                D = d,
            };
            return true;
        }

        /// <summary>网格高差的最小 / 最大值（cm）；空网格返回 0/0。</summary>
        public static void MinMaxCm(Grid g, out int minCm, out int maxCm)
        {
            minCm = 0; maxCm = 0;
            if (g == null || g.D == null || g.D.Length == 0) return;
            int lo = g.D[0], hi = g.D[0];
            for (int i = 1; i < g.D.Length; i++)
            {
                if (g.D[i] < lo) lo = g.D[i];
                if (g.D[i] > hi) hi = g.D[i];
            }
            minCm = lo; maxCm = hi;
        }

        /// <summary>
        /// 把高程网格降采样成 cells×cells 的晕渲灰度（base64，每格一字节 0..255）。
        ///
        /// 做法：先按面积平均降采样（保真于「这块地整体是升是降」），再用中心差分求坡度，
        /// 按西北方向的光做 Lambert 着色 —— 山脊亮、山谷暗，玩家一眼能看出走势。
        /// 全平的地（高差全 0）给中灰而不是全黑：「没有地形改动」和「黑乎乎一张」是两回事。
        /// </summary>
        public static string HillshadeBase64(Grid g, int cells, out int minCm, out int maxCm)
        {
            MinMaxCm(g, out minCm, out maxCm);
            if (g == null || cells <= 0) return string.Empty;
            int n = cells;
            double[] hm = new double[n * n];              // 降采样后的高程（米）
            for (int cy = 0; cy < n; cy++)
            {
                int y0 = cy * g.Ny / n, y1 = Math.Max(y0 + 1, (cy + 1) * g.Ny / n);
                for (int cx = 0; cx < n; cx++)
                {
                    int x0 = cx * g.Nx / n, x1 = Math.Max(x0 + 1, (cx + 1) * g.Nx / n);
                    double sum = 0d; int cnt = 0;
                    for (int y = y0; y < y1 && y < g.Ny; y++)
                    {
                        for (int x = x0; x < x1 && x < g.Nx; x++)
                        {
                            sum += g.D[y * g.Nx + x] / 100d; cnt++;
                        }
                    }
                    hm[cy * n + cx] = cnt > 0 ? sum / cnt : 0d;
                }
            }

            double stepM = Math.Max(0.01d, g.StepCm / 100d) * Math.Max(1, g.Nx / n);
            byte[] outBytes = new byte[n * n];
            for (int cy = 0; cy < n; cy++)
            {
                for (int cx = 0; cx < n; cx++)
                {
                    double l = hm[cy * n + Math.Max(0, cx - 1)];
                    double r = hm[cy * n + Math.Min(n - 1, cx + 1)];
                    double u = hm[Math.Max(0, cy - 1) * n + cx];
                    double d = hm[Math.Min(n - 1, cy + 1) * n + cx];
                    double dx = (r - l) / (2d * stepM);
                    double dy = (d - u) / (2d * stepM);
                    // 法线 (-dx, -dy, 1) 与光向 (-0.6, -0.6, 0.53) 的点积，归一到 0..1
                    double dot = (0.6d * dx + 0.6d * dy + 0.53d) / Math.Sqrt(dx * dx + dy * dy + 1d);
                    double v = 0.5d + 0.9d * (dot - 0.53d);
                    if (v < 0d) v = 0d;
                    if (v > 1d) v = 1d;
                    outBytes[cy * n + cx] = (byte)(int)Math.Round(v * 255d);
                }
            }
            return Convert.ToBase64String(outBytes);
        }
    }
}
