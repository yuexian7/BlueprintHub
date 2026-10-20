using System;
using System.Collections.Generic;
using System.Globalization;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.13.0 需求 5/9：**「蓝图信息」这一栏的唯一口径**（纯逻辑，一个游戏类型都不碰）。
    ///
    /// 作者原话（需求 5）：「下面的属性板块，标题改为『蓝图信息』，不要显示封面截图的文件大小什么的，
    /// 你要显示蓝图的建筑数量、道具数量、道路总长、树木数量等等，下面再列出所有资产清单。」
    /// 需求 9 又要求详情页与上传页**保持一致** —— 两页的字段、顺序、单位只允许有一份定义，就是这里。
    ///
    /// 两个数据源合并成同一种形状：
    ///  · 上传页手里有 <see cref="CaptureModel"/>（本次采集的原始数据）；
    ///  · 详情页只有仓库里的 meta.json（<c>counts</c> + <c>assets</c>）。
    /// 两边都先化成 <see cref="Summary"/>，界面只认这一份 —— 否则「上传时 12 栋楼、发布后详情页 11 栋」
    /// 这种数字打架永远查不出来是谁算错的。
    ///
    /// 行序（作者点名「建筑数量、道具数量、道路总长、树木数量等等」，其余按相关度排）：
    ///   建筑 · 道具 · 树木 · 道路总长 · 路段数 · 功能区格 · 面积 · 数据包
    /// 这是**界面顺序**，不是数据顺序：<see cref="Rows"/> 直接吐 (slug 参数, 值) 的清单给前端。
    /// </summary>
    public static class BlueprintInfo
    {
        /// <summary>资产清单最多列多少条（详情页那份 200 的上限由 C# 桥层再压一次）。</summary>
        public const int MAX_ASSETS = 200;

        /// <summary>一件资产：名字 + 类别 + 是不是来自模组（决定界面上要不要打「需模组」的标记）。</summary>
        public sealed class Asset
        {
            public string Name = string.Empty;
            public string Kind = string.Empty;
            public string ModId = string.Empty;
            public string ModName = string.Empty;
            public bool FromMod;

            public Asset Clone()
            {
                return new Asset { Name = Name, Kind = Kind, ModId = ModId, ModName = ModName, FromMod = FromMod };
            }
        }

        /// <summary>界面上那几行数字。全部是「已经算好的数」，界面不做任何再计算。</summary>
        public sealed class Summary
        {
            public long Buildings;
            public long Props;
            public long Trees;
            public long Zones;
            public long Segments;
            public long Nodes;
            /// <summary>路网总长（米）。0 = 这张蓝图没有路。</summary>
            public double RoadsM;
            /// <summary>蓝图数据包大小（字节）。0 = 还不知道（上传页在采集完成前就是这样）。</summary>
            public long PackageBytes;
            public readonly List<Asset> Assets = new List<Asset>();
            /// <summary>资产表被截断（超过 <see cref="MAX_ASSETS"/>）时为真，界面据此说「另有 N 项」。</summary>
            public bool AssetsTruncated;

            /// <summary>一模一样的一份（桥层换引用发布，读的人不必担心被改）。</summary>
            public Summary Clone()
            {
                Summary s = new Summary
                {
                    Buildings = Buildings, Props = Props, Trees = Trees, Zones = Zones,
                    Segments = Segments, Nodes = Nodes, RoadsM = RoadsM,
                    PackageBytes = PackageBytes, AssetsTruncated = AssetsTruncated,
                };
                for (int i = 0; i < Assets.Count; i++) s.Assets.Add(Assets[i].Clone());
                return s;
            }
        }

        /// <summary>从一次采集的结果算（上传页那一侧）。<paramref name="packageBytes"/> 由调用方给（编码后才知道）。</summary>
        public static Summary FromModel(CaptureModel c, long packageBytes)
        {
            Summary s = new Summary();
            if (c == null) return s;
            s.PackageBytes = packageBytes;
            s.Nodes = c.Nodes.Count;
            s.Segments = c.Edges.Count;
            s.Zones = c.Cells.Count;
            s.RoadsM = c.TotalRoadLengthM;
            // 建筑 / 道具 / 树：采集侧已经把 Kind 分好（"building" / "prop" / "tree"），这里只数，不猜。
            for (int i = 0; i < c.Objects.Count; i++)
            {
                CaptureObject o = c.Objects[i];
                if (o == null) continue;
                string kind = o.Kind ?? string.Empty;
                if (kind == "building") s.Buildings++;
                else if (kind == "tree") s.Trees++;
                else s.Props++;                       // prop 与「认不出来的其它物件」都算道具（宁可多数一件，不要漏）
            }
            for (int i = 0; i < c.Assets.Count && s.Assets.Count < MAX_ASSETS; i++)
            {
                CaptureAsset a = c.Assets[i];
                if (a == null) continue;
                s.Assets.Add(new Asset
                {
                    Name = a.Name ?? string.Empty,
                    Kind = a.Kind ?? string.Empty,
                    ModId = a.ModId > 0 ? a.ModId.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    ModName = a.ModName ?? string.Empty,
                    FromMod = a.ModId > 0 || !string.IsNullOrEmpty(a.ModName),
                });
            }
            s.AssetsTruncated = c.Assets.Count > s.Assets.Count;
            return s;
        }

        /// <summary>
        /// 从仓库里的 meta.json 那两块（<c>counts</c> / <c>assets</c>）算（详情页那一侧）。
        /// 缺字段一律当 0（0.12.0 及更早的 meta 没有 roadsM）。
        /// </summary>
        public static Summary FromMeta(double roadsM, long buildings, long props, long trees, long zones,
            long segments, long nodes, long packageBytes)
        {
            Summary s = new Summary();
            s.Buildings = Math.Max(0L, buildings);
            s.Props = Math.Max(0L, props);
            s.Trees = Math.Max(0L, trees);
            s.Zones = Math.Max(0L, zones);
            s.Segments = Math.Max(0L, segments);
            s.Nodes = Math.Max(0L, nodes);
            s.PackageBytes = Math.Max(0L, packageBytes);
            if (roadsM > 0d && !double.IsNaN(roadsM) && !double.IsInfinity(roadsM)) s.RoadsM = roadsM;
            return s;
        }

        /// <summary>
        /// 界面那一栏的行序与「有没有这一行」的唯一判据。
        /// 返回 (slug 后缀, 数值字符串)，前端用 <c>INFO_&lt;suffix&gt;</c> 取标签、把值塞进同一条句子里。
        /// **0 也显示**（一栋楼都没有的公园区，写 0 比留空诚实；留空会让人以为没加载出来）。
        /// </summary>
        public static List<KeyValuePair<string, string>> Rows(Summary s)
        {
            List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
            if (s == null) return rows;
            rows.Add(new KeyValuePair<string, string>("BUILDINGS", s.Buildings.ToString(CultureInfo.InvariantCulture)));
            rows.Add(new KeyValuePair<string, string>("PROPS", s.Props.ToString(CultureInfo.InvariantCulture)));
            rows.Add(new KeyValuePair<string, string>("TREES", s.Trees.ToString(CultureInfo.InvariantCulture)));
            // 道路总长：≥1000m 用 km（一位小数），否则用 m（整数）—— 一张区级蓝图的路长通常在 1~20km。
            rows.Add(new KeyValuePair<string, string>("ROADS", RoadLength(s.RoadsM)));
            rows.Add(new KeyValuePair<string, string>("SEGMENTS", s.Segments.ToString(CultureInfo.InvariantCulture)));
            rows.Add(new KeyValuePair<string, string>("ZONES", s.Zones.ToString(CultureInfo.InvariantCulture)));
            // v0.13.0 需求 5 的**字面要求**：「面积右边再加个蓝图的数据包大小（也就是蓝图下载大小）」。
            // 所以数据包**不在这张表里** —— 它跟着面积走，两页都画在「面积」右边，单独一格。
            // 放在这里会变成「蓝图内容」那一栏的最后一行，位置就不对了（作者点名的是「面积右边」）。
            return rows;
        }

        /// <summary>
        /// 路长归一：先把米四舍五入到整米，再判档 —— **数字与单位必须同源**。
        /// 分开各算一次的坑在 t3 里被当场抓住过：999.6m 按「≥1000 才用 km」判成米档，
        /// 而米档又要四舍五入，于是界面写出「1000 m」—— 一句自己打自己脸的文案。
        /// </summary>
        public static long RoadMeters(double meters)
        {
            if (meters <= 0d) return 0L;
            return (long)Math.Round(meters, MidpointRounding.AwayFromZero);
        }

        /// <summary>路长：≥1000 m 用 km（一位小数），否则整数米。数字部分只有一处出处。</summary>
        public static string RoadLength(double meters)
        {
            long m = RoadMeters(meters);
            if (m <= 0L) return "0";
            if (m >= 1000L) return (m / 1000d).ToString("0.0", CultureInfo.InvariantCulture);
            return m.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>路长用的单位档：true = 显示成 km（前端据此取 KM 那条词）。与 <see cref="RoadLength"/> 同一个判据。</summary>
        public static bool RoadIsKm(double meters) { return RoadMeters(meters) >= 1000L; }

        /// <summary>字节数：< 1 KB 写 B，< 1 MB 写 KB，再往上写 MB（两位小数）。</summary>
        public static string Bytes(long n)
        {
            if (n <= 0L) return "0";
            if (n < 1024L) return n.ToString(CultureInfo.InvariantCulture);
            if (n < 1024L * 1024L) return (n / 1024L).ToString(CultureInfo.InvariantCulture);
            return (n / 1048576d).ToString("0.00", CultureInfo.InvariantCulture);
        }

        /// <summary>字节数的单位档：0 = B，1 = KB，2 = MB（前端按它取词条）。</summary>
        public static int ByteUnit(long n)
        {
            if (n <= 0L) return 0;
            if (n < 1024L) return 0;
            if (n < 1024L * 1024L) return 1;
            return 2;
        }
    }
}
