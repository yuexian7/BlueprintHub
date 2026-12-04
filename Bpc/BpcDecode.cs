using System.Collections.Generic;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// bpc1 的**读取侧解释**：把 <see cref="BpcCodec.CapturedTable"/> 的定长字节变成一条条纯数据行。
    ///
    /// 为什么单独一个文件：偏移量是格式的一部分。写侧在 BpcCodec 里一条条 `Write`，读侧在这里一条条
    /// `I16/U16/M` —— 两边同序改才是改格式，只改一边就是产出一堆看起来正常、解出来歪掉的蓝图。
    /// 字段顺序与上面的 k* 常量注释逐条对照（kNode / kEdge / kCurve / kObject / kUpgrade / kBlock / kCell / kRing / kBBox）。
    ///
    /// 这里**不出现任何游戏类型**（硬规则 14）：套用端拿到的是米、四元数分量、资产下标，
    /// 换成 float3 / quaternion / prefab 实体是 Systems/Apply 那一层的事。
    /// 同样也不在这里认资产：认不出 prefab 是「本机装了哪些模组」的运行时事实，同一张蓝图在别人的机器上
    /// 可能全认得，一行代码都不该写死在这里。
    /// </summary>
    public static class BpcDecode
    {
        /// <summary>一次分节解码的容器。哪个节没有就是空表，读取端一律不抛。</summary>
        public sealed class Section
        {
            public readonly List<NetNodeRow> Nodes = new List<NetNodeRow>();
            public readonly List<NetEdgeRow> Edges = new List<NetEdgeRow>();
            public readonly List<ObjectRow> Objects = new List<ObjectRow>();
            public readonly List<UpgradeRow> Upgrades = new List<UpgradeRow>();
            public readonly List<ZoneBlockRow> Blocks = new List<ZoneBlockRow>();
            public readonly List<ZoneCellRow> Cells = new List<ZoneCellRow>();
            public readonly List<AreaRingRow> Ring = new List<AreaRingRow>();
            public BBoxRow BBox;
        }

        /// <summary>
        /// 把一张 blob 解出来的表**按表名**灌进容器。未知表名直接跳过（需求：新增表不得让旧版读取端拒绝加载）。
        /// </summary>
        public static void Read(List<BpcCodec.CapturedTable> tables, Section into)
        {
            if (tables == null || into == null) return;
            for (int t = 0; t < tables.Count; t++)
            {
                BpcCodec.CapturedTable tb = tables[t];
                if (tb == null || tb.Bytes == null || tb.Count < 0) continue;
                switch (tb.Name)
                {
                    case "node": ReadNodes(tb, into); break;
                    case "edge": ReadEdges(tb, into); break;
                    case "curve": ApplyCurves(tb, into); break;
                    case "obj": ReadObjects(tb, into); break;
                    case "upg": ReadUpgrades(tb, into); break;
                    case "blk": ReadBlocks(tb, into); break;
                    case "cell": ReadCells(tb, into); break;
                    case "ring": ReadRing(tb, into); break;
                    case "bbox": into.BBox = ReadBBox(tb); break;
                    default: break;      // meta / h 由 TerrainKit 处理；其余不认识的名字照设计文档忽略
                }
            }
        }

        // ---------------- nets ----------------

        private static void ReadNodes(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                NetNodeRow n = new NetNodeRow
                {
                    X = (float)tb.M(i, 0),
                    Z = (float)tb.M(i, 4),
                    GroundY = tb.I16(i, 8) / 100f,      // 相对蓝图中心地面高，厘米
                    Elevation = tb.I16(i, 10) / 100f,
                    Qx = tb.I16(i, 12),
                    Qy = tb.I16(i, 14),
                    Qz = tb.I16(i, 16),
                    Qw = tb.I16(i, 18),
                    Flags = tb.U32(i, 20),
                };
                into.Nodes.Add(n);
            }
        }

        private static void ReadEdges(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                NetEdgeRow e = new NetEdgeRow
                {
                    Start = (int)tb.U32(i, 0),
                    End = (int)tb.U32(i, 4),
                    Asset = Asset(tb.U16(i, 8)),
                    LengthM = tb.I32(i, 12) / 100f,     // 厘米
                    Flags = tb.U32(i, 16),
                };
                into.Edges.Add(e);
            }
        }

        /// <summary>
        /// curve 表按 `edge` 下标回填（采集侧只有中心线一条真曲线，见 DistrictCapture.FillBezier 的注释：
        /// 后 12 个是前 12 个的重复，所以这里只取前四点，别把重复的那半当第二车道）。
        /// </summary>
        private static void ApplyCurves(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                int edge = (int)tb.U32(i, 0);
                if (edge < 0 || edge >= into.Edges.Count) continue;
                float[] p = new float[12];
                int o = 4;
                for (int k = 0; k < 4; k++)
                {
                    p[k * 3 + 0] = (float)tb.M(i, o);              // x 米
                    p[k * 3 + 1] = tb.I16(i, o + 4) / 100f;        // y 厘米
                    p[k * 3 + 2] = (float)tb.M(i, o + 6);          // z 米
                    o += 10;
                }
                into.Edges[edge].Bezier = p;
            }
        }

        // ---------------- objects ----------------

        private static void ReadObjects(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                ObjectRow o = new ObjectRow
                {
                    X = (float)tb.M(i, 0),
                    Z = (float)tb.M(i, 4),
                    GroundY = tb.I16(i, 8) / 100f,
                    Elevation = tb.I16(i, 10) / 100f,
                    Qx = tb.I16(i, 12),
                    Qy = tb.I16(i, 14),
                    Qz = tb.I16(i, 16),
                    Qw = tb.I16(i, 18),
                    Asset = Asset(tb.U16(i, 20)),
                    Kind = tb.U8(i, 22),
                    ColorIndex = tb.U8(i, 23),
                    ColorValue = tb.U8(i, 24),
                    SubColor = tb.U8(i, 25) != 0,
                    // v0.13.16：26 是物体记录里原来的留白低位，现在放颜色变体号（见 BpcCodec.EncodeObjects）。
                    // 旧包这里恒为 0 ⇒ 读回 0 = 没有变体；旧版读新包时根本不读这个偏移，所以两个方向都安全。
                    ColorVariation = tb.U8(i, 26),
                    Option = tb.U32(i, 28),
                };
                into.Objects.Add(o);
            }
        }

        private static void ReadUpgrades(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                UpgradeRow u = new UpgradeRow
                {
                    Object = (int)tb.U32(i, 0),
                    Asset = Asset(tb.U16(i, 4)),
                    Option = tb.U32(i, 8),
                };
                into.Upgrades.Add(u);
            }
        }

        // ---------------- zones ----------------

        private static void ReadBlocks(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                ZoneBlockRow b = new ZoneBlockRow
                {
                    X = (float)tb.M(i, 0),
                    Z = (float)tb.M(i, 4),
                    GroundY = tb.I16(i, 8) / 100f,
                    DirX = tb.I16(i, 12) / 10000f,      // 写侧按 1e4 定点存方向
                    DirY = tb.I16(i, 14) / 10000f,
                    SizeX = tb.U16(i, 16),
                    SizeZ = tb.U16(i, 18),
                };
                into.Blocks.Add(b);
            }
        }

        private static void ReadCells(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                ZoneCellRow c = new ZoneCellRow
                {
                    Block = (int)tb.U32(i, 0),
                    CX = tb.U8(i, 4),
                    CZ = tb.U8(i, 5),
                    State = tb.U16(i, 6),
                    HeightCm = tb.I16(i, 8),
                    Asset = Asset(tb.U16(i, 10)),
                    ZoneIndex = tb.U16(i, 12),
                };
                into.Cells.Add(c);
            }
        }

        // ---------------- areas ----------------

        private static void ReadRing(BpcCodec.CapturedTable tb, Section into)
        {
            for (int i = 0; i < tb.Count; i++)
            {
                into.Ring.Add(new AreaRingRow
                {
                    X = (float)tb.M(i, 0),
                    Z = (float)tb.M(i, 4),
                    Y = tb.I16(i, 8) / 100f,
                });
            }
        }

        private static BBoxRow ReadBBox(BpcCodec.CapturedTable tb)
        {
            BBoxRow b = new BBoxRow
            {
                MinX = (float)tb.M(0, 0),
                MinZ = (float)tb.M(0, 4),
                MaxX = (float)tb.M(0, 8),
                MaxZ = (float)tb.M(0, 12),
                GroundYcm = tb.I16(0, 16),
                Approximate = tb.U8(0, 18) != 0,
            };
            return b;
        }

        /// <summary>u16 资产下标 → int；0xFFFF = 采集时没认出来（BpcCodec.kNoAsset）。</summary>
        private static int Asset(ushort raw)
        {
            return raw == BpcCodec.kNoAsset ? CaptureModel.NOT_FOUND : (int)raw;
        }

        /// <summary>四元数分量存的是 i16（1/32767）；NaN 保护放在读取侧，坏字节不该把整条记录废掉。</summary>
        public static float Q(short raw)
        {
            return raw / 32767f;
        }

        // ---------------- 行（纯数据） ----------------

        public sealed class NetNodeRow
        {
            public float X, Z;               // 米，相对蓝图中心
            public float GroundY;            // 相对中心地面高，米
            public float Elevation;
            public short Qx, Qy, Qz, Qw;
            public uint Flags;
        }

        public sealed class NetEdgeRow
        {
            public int Start, End;           // Nodes 下标
            public int Asset;                // Assets 下标；NOT_FOUND = 采集时没认出来
            public float LengthM;
            public uint Flags;
            public float[] Bezier;           // 4 点 ×(x,y,z)，米；没有曲线就 null
        }

        public sealed class ObjectRow
        {
            public float X, Z, GroundY, Elevation;
            public short Qx, Qy, Qz, Qw;
            public int Asset;
            public int Kind;                 // BpcCodec.KindCode：0 未知 1 建筑 2 道具 3 树
            public byte ColorIndex, ColorValue;
            public bool SubColor;
            /// <summary>v0.13.16（游戏 1.7）：颜色变体号；0 = 没有变体（旧蓝图恒为 0）。</summary>
            public byte ColorVariation;
            public uint Option;
        }

        public sealed class UpgradeRow
        {
            public int Object;
            public int Asset;
            public uint Option;
        }

        public sealed class ZoneBlockRow
        {
            public float X, Z, GroundY;
            public float DirX, DirY;
            public int SizeX, SizeZ;
        }

        public sealed class ZoneCellRow
        {
            public int Block;
            public int CX, CZ;
            public ushort State;
            public int HeightCm;
            public int Asset;
            public int ZoneIndex;
        }

        public sealed class AreaRingRow
        {
            public float X, Z, Y;
        }

        public sealed class BBoxRow
        {
            public float MinX, MinZ, MaxX, MaxZ;
            public short GroundYcm;
            public bool Approximate;
        }
    }
}
