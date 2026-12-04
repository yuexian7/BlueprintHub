using System;
using System.Collections.Generic;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 一张蓝图采集下来的东西（纯数据，一个游戏类型都不碰 —— 硬规则 14，tests/t3 能离线直接构造它并跑编解码往返）。
    ///
    /// 坐标口径（需求 9：全程不出现「海拔」）：
    ///  · x/z 一律是**世界米**；写 blob 时才减区域中心点，所以这里的 Ring* 与 Center* 并存是有意的
    ///  · y 分两种：GroundY 是采集现场的地面绝对高（只用来做减法），而进 blob 的一切高度都是**相对中心点地面**的差值
    ///    （中心点处记 0，其余点是它的高差），量化 1cm —— CatalogKit.QuantizeCm16 / ToRelativeHeight
    ///  · 单元格 u：1u = 8m × 8m（FACT：Game.Zones.ZoneUtils.CELL_SIZE = 8f / CELL_AREA = 64f），功能区格的边长就是这个
    /// </summary>
    public sealed class CaptureModel
    {
        // ---- 区域本身（市辖区多边形）----
        public double[] RingX = new double[0];       // 顶点世界坐标
        public double[] RingZ = new double[0];
        public double[] RingY = new double[0];       // 顶点处地面绝对高
        public bool RingClosed;                       // 首尾是否重复了一点（写环时要去掉）

        public double CenterX;
        public double CenterZ;
        public double CenterGroundY;                  // 中心点地面绝对高 = 一切 y 的零点
        public bool CenterApproximate;                // 质心退化（共线 / 顶点不足 3）时为真

        public double MinX, MinZ, MaxX, MaxZ;         // 内容物+多边形的并集包围盒（世界米）
        public double AreaM2;                         // 多边形面积（鞋带公式）

        // ---- 地形：按 u（8m）栅格采的高差 ----
        public int TerrainNx;
        public int TerrainNy;
        public double TerrainOriginX;                 // 栅格第 0 列的世界 x
        public double TerrainOriginZ;
        public double TerrainStepM = CatalogKit.CELL_EDGE_M;
        public readonly List<short> TerrainDeltasCm = new List<short>();   // nx*ny，行主序（沿 z 逐行）

        // ---- 水面（v0.12.0 需求 6）----
        /// <summary>
        /// 每个地形格的水深（厘米），与 <see cref="TerrainDeltasCm"/> **同一条栅格**、同一个下标。
        /// 0 = 干地。
        ///
        /// 0.10.0/0.11.0 两版都写着「WaterSystem 没有只读的水面高度入口，只能按地形洼地猜」，
        /// 于是那两版干脆不画水 —— 作者这一版点名要「河流」。查反编译发现那句结论是**错的**：
        /// <c>Game.Simulation.WaterSystem</c> 有 <c>GetDepths(out JobHandle)</c> 与
        /// <c>GetSurfaceData(out JobHandle)</c>，返回的是 **CPU 侧的 NativeArray&lt;SurfaceWater&gt;**
        /// （`research/dumps-apply/fullasm/Game.Simulation/WaterSystem.cs:758` 起），
        /// 而 <c>SurfaceWater</c> 的第一个字段就是 <c>float m_Depth</c>
        /// （同目录 SurfaceWater.cs）。所以真实水深拿得到，不需要猜。
        ///
        /// 只给渲染用，**不进 BPC1 编码**（与 SizeXM/SizeZM/HeightM 同一口径）——
        /// 分节哈希与跨玩家一致性都不受影响。
        /// </summary>
        public readonly List<short> WaterDepthCm = new List<short>();

        /// <summary>这套栅格里有没有一格是水（false ⇒ 渲染侧整层跳过，省一堆判断）。</summary>
        public bool HasWater;

        // ---- 资产表：blob 记录里的 asset 字段就是它的下标 ----
        public readonly List<CaptureAsset> Assets = new List<CaptureAsset>();
        private readonly Dictionary<string, int> m_AssetIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        public const int MAX_ASSETS = 2000;           // 与 schema 的 assets.maxItems 同步
        public const int NOT_FOUND = -1;

        /// <summary>取（或登记）一个资产下标。键用「类型\名字」—— 与 PrefabID 的两个字符串字段一致，跨玩家稳定。</summary>
        /// <returns>下标，或 NOT_FOUND（资产表已满 —— 调用方必须把这一项计入「没采到」，不能静默塞 0）</returns>
        public int Asset(string prefabType, string prefabName, string kind, int modId, string modName)
        {
            string key = (prefabType ?? string.Empty) + "\\" + (prefabName ?? string.Empty);
            int idx;
            if (m_AssetIndex.TryGetValue(key, out idx)) return idx;
            if (Assets.Count >= MAX_ASSETS) return NOT_FOUND;
            idx = Assets.Count;
            Assets.Add(new CaptureAsset
            {
                Name = string.IsNullOrEmpty(prefabName) ? (prefabType ?? string.Empty) : prefabName,
                PrefabName = key,
                Kind = string.IsNullOrEmpty(kind) ? "other" : kind,
                ModId = modId,
                ModName = modName,
            });
            m_AssetIndex[key] = idx;
            return idx;
        }

        // ---- 路网 ----
        public readonly List<CaptureNode> Nodes = new List<CaptureNode>();
        public readonly List<CaptureEdge> Edges = new List<CaptureEdge>();

        // ---- 建筑 / 道具 / 树 ----
        public readonly List<CaptureObject> Objects = new List<CaptureObject>();
        public readonly List<CaptureUpgrade> Upgrades = new List<CaptureUpgrade>();

        // ---- 功能区 ----
        public readonly List<CaptureZoneBlock> Blocks = new List<CaptureZoneBlock>();
        public readonly List<CaptureZoneCell> Cells = new List<CaptureZoneCell>();

        // ---- 数量硬闸：超了就不上传，给玩家一句人话，别把公开仓库写爆 ----
        public const int MAX_OBJECTS = 60000;
        public const int MAX_NODES = 30000;
        public const int MAX_EDGES = 30000;
        public const int MAX_BLOCKS = 20000;
        public const int MAX_CELLS = 400000;
        public const int MAX_TERRAIN_SAMPLES = 1024 * 1024;
        public const double MAX_SIDE_M = 8000d;       // 与 schema bounds.widthM/depthM 的上限一致

        /// <summary>哪个维度爆了。what 是给日志用的英文键，界面按它取词条。</summary>
        public bool Oversize(out string what, out int count, out int limit)
        {
            what = null; count = 0; limit = 0;
            if (WidthM > MAX_SIDE_M) { what = "width"; count = (int)Math.Ceiling(WidthM); limit = (int)MAX_SIDE_M; return true; }
            if (DepthM > MAX_SIDE_M) { what = "depth"; count = (int)Math.Ceiling(DepthM); limit = (int)MAX_SIDE_M; return true; }
            if (Objects.Count > MAX_OBJECTS) { what = "objects"; count = Objects.Count; limit = MAX_OBJECTS; return true; }
            if (Nodes.Count > MAX_NODES) { what = "nodes"; count = Nodes.Count; limit = MAX_NODES; return true; }
            if (Edges.Count > MAX_EDGES) { what = "edges"; count = Edges.Count; limit = MAX_EDGES; return true; }
            if (Blocks.Count > MAX_BLOCKS) { what = "blocks"; count = Blocks.Count; limit = MAX_BLOCKS; return true; }
            if (Cells.Count > MAX_CELLS) { what = "cells"; count = Cells.Count; limit = MAX_CELLS; return true; }
            if (TerrainDeltasCm.Count > MAX_TERRAIN_SAMPLES) { what = "terrain"; count = TerrainDeltasCm.Count; limit = MAX_TERRAIN_SAMPLES; return true; }
            return false;
        }

        /// <summary>有没有采到任何东西（全空的蓝图不许上传，也别让玩家以为成功了）。</summary>
        public bool IsEmpty
        {
            get
            {
                return Objects.Count == 0 && Nodes.Count == 0 && Blocks.Count == 0 && Cells.Count == 0
                    && TerrainDeltasCm.Count == 0 && (RingX == null || RingX.Length < 3);
            }
        }

        /// <summary>
        /// v0.13.0 需求 5/9：区内路网总长（米）。上传页的「蓝图信息」与详情页的同一行都用它 ——
        /// 作者点名要「道路总长」这一个数，而它只能从这里算（路由 <see cref="Edges"/> 的 LengthM 累加）。
        /// 采集侧给的是曲线真长（<c>Game.Net.Curve.m_Length</c>），不是直线距离，所以立交/弯道不会被算短。
        /// </summary>
        public double TotalRoadLengthM
        {
            get
            {
                double sum = 0d;
                for (int i = 0; i < Edges.Count; i++)
                {
                    CaptureEdge e = Edges[i];
                    if (e == null || e.LengthM <= 0d) continue;
                    sum += e.LengthM;
                }
                return sum;
            }
        }

        public double WidthM { get { return Math.Max(1d, MaxX - MinX); } }
        public double DepthM { get { return Math.Max(1d, MaxZ - MinZ); } }

        /// <summary>跨多少个地图区块（向上取整，schema 的 tilesX/tilesY 最小为 1）。</summary>
        public int TilesX { get { return Math.Max(1, (int)Math.Ceiling(WidthM / CatalogKit.TILE_EDGE_M)); } }
        public int TilesY { get { return Math.Max(1, (int)Math.Ceiling(DepthM / CatalogKit.TILE_EDGE_M)); } }

        /// <summary>累计包围盒。第一点负责把框铺开（不铺开的话初值 0 会把框一路拉到原点）。</summary>
        public void Grow(double x, double z)
        {
            if (!HasBounds) { GrowFirst(x, z); return; }
            if (x < MinX) MinX = x;
            if (z < MinZ) MinZ = z;
            if (x > MaxX) MaxX = x;
            if (z > MaxZ) MaxZ = z;
        }

        /// <summary>包围盒有没有铺开过（采集层不用管，Grow 自己会初始化）。</summary>
        public bool HasBounds { get; private set; }

        public void GrowFirst(double x, double z)
        {
            MinX = MaxX = x;
            MinZ = MaxZ = z;
            HasBounds = true;
        }

        /// <summary>鞋带公式算多边形面积 + 质心（复用 CatalogKit.PolygonCentroid，退化时中心点标 approximate）。</summary>
        public void FinishPolygon()
        {
            if (RingX == null || RingX.Length < 1) return;
            double cx, cz; bool approx;
            if (!CatalogKit.PolygonCentroid(RingX, RingZ, out cx, out cz, out approx)) return;
            CenterX = cx;
            CenterZ = cz;
            CenterApproximate = approx;
            AreaM2 = Math.Abs(PolygonArea(RingX, RingZ));
            for (int i = 0; i < RingX.Length; i++) Grow(RingX[i], RingZ[i]);
        }

        private static double PolygonArea(double[] xs, double[] zs)
        {
            int n = xs.Length;
            if (n < 3) return 0d;
            double a = 0d;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                a += xs[i] * zs[j] - xs[j] * zs[i];
            }
            return a * 0.5d;
        }
    }

    public sealed class CaptureAsset
    {
        public string Name;
        public string PrefabName;
        public string Kind;          // net / building / prop / tree / zone / areaStyle / other
        public int ModId;            // 0 = 原版资产（人人可套）
        public string ModName;

        // ---- v0.12.0 需求 6：路网资产的**真实几何**（只给渲染用，不进 BPC1 编码）----
        // 出处：Game.Prefabs.NetGeometryData（ilspycmd 实测，本机 Game.dll）
        //   public float m_DefaultWidth;    // 地面道路的实际总宽（米，含车道与两侧人行道）
        //   public float m_ElevatedWidth;   // 高架/桥梁的实际总宽（米）
        //   public GeometryFlags m_Flags;   // RaisedIsElevated=0x20 / LoweredIsTunnel=0x10 等
        // 0 = 不是路网资产，或没读到 —— 渲染侧退回按比例估计（但绝不再按「线段长度」猜，
        // 那是 0.11.0 及以前那套的错：一条短的城市主干道会被画得比长的小巷还细）。
        public double NetWidthM;         // m_DefaultWidth
        public double NetElevatedWidthM; // m_ElevatedWidth
        public bool NetSupportsBridge;   // m_Flags 含 RaisedIsElevated
    }

    public sealed class CaptureNode
    {
        public double X, Z;          // 世界米
        public double GroundY;       // 地面绝对高（世界米）
        public double Elevation;     // 相对地面的抬升（Game.Net.Elevation.m_Elevation.x）
        public float Qx, Qy, Qz, Qw;
        public uint Flags;
    }

    public sealed class CaptureEdge
    {
        public int StartNode;        // CaptureModel.Nodes 下标
        public int EndNode;
        public int Asset;            // Assets 下标（-1 = 没认出来，照实记进 missing）
        public uint Flags;
        public double LengthM;
        public double[] Bezier;      // 8 个控制点 ×(x,y,z) = 24 个 double，世界米；没有就 null
    }

    public sealed class CaptureObject
    {
        public double X, Z;
        public double GroundY;
        public double Elevation;
        public float Qx, Qy, Qz, Qw;
        public int Asset;
        public string Kind;          // building / prop / tree
        public byte ColorIndex;
        public byte ColorValue;
        public bool SubColor;
        public uint OptionMask;

        /// <summary>
        /// v0.13.16（游戏 1.7）：颜色变体号。0 = 没有变体。
        ///
        /// 出处：`Game.Tools.ObjectDefinition` 在 1.7.0f1 末尾新增了一个 `byte m_ColorVariationNumber`
        /// （ilspycmd 实测），而 `GenerateObjectsSystem.TryGetMeshColorVariation` 的判据是
        /// `if (objectDefinition.m_ColorVariationNumber != 0)` 才给实体加 `Game.Rendering.MeshColorVariation`
        /// 组件 —— 所以 0 与「没有那个组件」在游戏里是**同一件事**（玩家手里的工具 `ObjectToolSystem.m_ColorVariationNumber`
        /// 默认就是 0，`RenderingUtils.TryGetColorVariationColors` 也把 0 当「没有变体」）。
        /// 这也正是旧蓝图（这个字节一直是 0）在新版里天然等价于「没有变体」的原因。
        ///
        /// 采集侧读的是实体上的 `MeshColorVariation.m_Number`（ECS 组件，只能在 Workshop/DistrictCapture.cs 读）；
        /// 这里只留一个纯数字（Bpc/ 零游戏类型的硬规则 14）。
        /// 取值范围由游戏夹住：`RenderingUtils.GetMaxColorVariationNumber` 返回 `min(..., 255)`，所以 u8 够。
        /// </summary>
        public byte ColorVariation;

        // ---- 下面三个字段**只给渲染用**（Bpc/VizSvg.cs 画「3D 面貌图」时读），一个都不进 BPC1 编码格式：
        //      BpcCodec / BpcDecode 不认识它们，所以蓝图分节哈希、跨玩家一致性、套用结果都不受影响。
        //      谁负责填：Workshop/DistrictCapture.cs 在 ECS 侧从 prefab 实体的几何数据读（ObjectGeometryData
        //      的 m_Bounds/m_Size 在 prefab 实体上，见 research/api-Prefab.txt:7980）。
        //      取值口径：**0（或没填）= 不知道** ⇒ 渲染退回视觉算法（按种子的视觉楼高 + 按像素的地盘），
        //      负数与离谱的大数由渲染侧夹住当不知道处理。绝不许因为"字段没填"就漏画一栋楼。----
        public double SizeXM;        // 占地长（米，沿 prefab 局部 X 轴）；0 = 未知
        public double SizeZM;        // 占地宽（米，沿 prefab 局部 Z 轴）；0 = 未知
        public double HeightM;       // 楼高（米，从楼底到檐口，不含地形高差）；0 = 未知
    }

    public sealed class CaptureUpgrade
    {
        public int Object;           // Objects 下标
        public int Asset;
        public uint OptionMask;
    }

    public sealed class CaptureZoneBlock
    {
        public double X, Z;          // 块中心（世界米）
        public double GroundY;
        public double DirX, DirY;    // Game.Zones.Block.m_Direction
        public int SizeX;            // 单位 = u（单元格数，FACT：Block.m_Size 就是这个）
        public int SizeZ;
    }

    public sealed class CaptureZoneCell
    {
        public int Block;            // Blocks 下标
        public byte CX;
        public byte CZ;
        public ushort State;         // Game.Zones.CellFlags 原样存，套用端按需解释
        public short HeightCm;       // Cell.m_Height 换算成相对中心点地面的 cm
        public int Asset;            // 该格的功能区 prefab（-1 = 空格）
        public ushort ZoneIndex;     // 现场的 Game.Zones.ZoneType.m_Index：只作诊断，绝不当跨玩家键
    }
}
