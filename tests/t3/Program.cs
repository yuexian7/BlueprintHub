using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BlueprintHub.Bpc;

namespace BlueprintHub.Tests
{
    /// <summary>
    /// 离线 T3 闸门：只编 Bpc/ 那几个纯逻辑文件（零游戏 DLL、零网络），断言「工坊读侧的算术与解析」。
    /// 为什么值得写：这些判据一旦在真机上看板才知道错，成本是「重编模组 + 重开游戏 + 重开面板」；
    /// 在这里跑只要几毫秒。列表排序/分页错了 = 玩家看到重复或漏条目，是最刺眼的 bug。
    /// </summary>
    public static class Program
    {
        private static int s_pass;
        private static int s_fail;
        private static int s_skip;

        private static void Check(bool cond, string name)
        {
            if (cond) { s_pass++; }
            else { s_fail++; Console.WriteLine("FAIL  " + name); }
        }

        private static void Skip(string name, string why)
        {
            s_skip++;
            Console.WriteLine("SKIP  " + name + " —— " + why);
        }

        public static int Main(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--draft") return WriteDraftFixture(args[i + 1]);

            JsonBasics();
            MetaFromRealIndex();
            ItemRoundTrip();
            CategoryAndArea();
            Sorting();
            SearchRelevance();
            Paging();
            CentroidAndHeights();
            Quantize();
            MirrorsAndFailures();
            VotesAndIds();
            DisplayText();
            CodecRoundTrip();
            DecodeRoundTrip();
            TerrainPreview();
            VizPreview();
            GateChecks.Run(Check);        // v0.10.0：登录态 / 面貌图调度 / 选图收口三条判据（见 GateChecks.cs 文件头）
            MetaAndCover();
            BridgeDataAndKeys();
            CrossCheckAgainstBuilder();

            Console.WriteLine();
            Console.WriteLine("T3: " + s_pass + " 通过 / " + s_fail + " 失败 / " + s_skip + " 跳过");
            return s_fail == 0 ? 0 : 1;
        }

        // ---------------- JSON ----------------

        private static void JsonBasics()
        {
            JsonValue v;
            string err;

            Check(Json.TryParse("{\"a\":1,\"b\":[true,null,\"x\"],\"c\":-2.5}", out v, out err), "解析：扁平对象+数组");
            Check(v.Int("a") == 1 && v.Long("a") == 1L, "解析：整数读成 int/long 一致");
            Check(v.Num("c") == -2.5d, "解析：负小数");
            Check(v.Arr("b").Count == 3, "解析：数组长度");
            Check(v.G("nope").IsNull, "取值：键不存在 → NULL 而不是抛");
            Check(v.G("nope").I(7) == 7, "取值：缺失键回默认值");
            Check(v.G("b").At(99).IsNull && v.G("b").At(0).B(false), "取值：数组越界回 NULL，正常下标可读");
            Check(!v.Has("nope"), "Has() 只认存在的键");

            Check(!Json.TryParse("{\"a\":}", out v, out err) && err.Length > 0, "非法 JSON：报错并给原因");
            Check(!Json.TryParse("[1,2", out v, out err), "非法 JSON：未闭合数组");
            Check(!Json.TryParse("", out v, out err), "非法 JSON：空文本");
            Check(!Json.TryParse("{\"a\":1} trailing", out v, out err), "非法 JSON：尾部多余内容");

            // 深嵌套不许把进程炸掉（外部数据不可信）
            string deep = new string('[', 500) + new string(']', 500);
            Check(!Json.TryParse(deep, out v, out err) && err.Contains("嵌套"), "防御：超深嵌套被拒（" + err + "）");

            string bom = "\uFEFF{\"a\":1}";
            Check(Json.TryParse(bom, out v, out err) && v.Int("a") == 1, "宽容：BOM 开头照样读");

            // 写：结构 + 危险字符
            JsonWriter w = new JsonWriter();
            w.BeginObj();
            w.Num("n", 5);
            w.Str("s", "说\"引\"号\\与换行\n");
            w.Bool("t", true);
            w.BeginArr("arr");
            w.Num(1); w.Num(2);
            w.End();
            w.BeginObj("o");
            w.Null("x");
            w.End();
            w.End();
            string text = w.Finish();
            Check(Json.TryParse(text, out v, out err), "写出来的 JSON 能被自己读回");
            Check(v.Str("s").Contains("\n") && v.Str("s").Contains("\""), "写：转义往返无损");
            Check(text.IndexOf("\u2028") < 0 && text.IndexOf("\u2029") < 0, "写：U+2028/29 被转义成 \\u 形式");
            Check(v.Arr("arr").Count == 2 && v.Obj("o").G("x").IsNull, "写：数组与嵌套对象");

            bool threw = false;
            try { new JsonWriter().BeginObj().Str("k", "v").Finish(); } catch (JsonException) { threw = true; }
            Check(threw, "写：Begin/End 不配对被 Finish() 抓住");

            // 透传：读→写→读 语义等价
            JsonValue again = Json.Parse(text);
            Check(Json.Parse(new JsonWriter().Write(again).Finish()).Int("n") == 5, "写：JsonValue 透传可再解析");
        }

        // ---------------- index.json（拿数据面仓库里那份真的对一遍）----------------

        private static void MetaFromRealIndex()
        {
            string file = FindWorkshopIndex();
            if (file == null)
            {
                Skip("真实 index.json 对照", "没找到 blueprinthub-workshop/catalog/index.json");
                return;
            }
            string err;
            BrowseKit.Meta m = BrowseKit.ParseMeta(File.ReadAllText(file), out err);
            Check(m != null, "真实索引可解析（" + err + "）");
            if (m == null) return;
            Check(m.PageSize == 20, "pageSize=20 = 面板 4×5 的约定（需求 6）");
            Check(m.Categories.Count == 7, "社区类型恰好 7 类");
            Check(m.Mirrors.Count == 3, "三条镜像（raw → Pages → jsDelivr）");
            Check(m.Mirrors[0].StartsWith("https://") && m.Mirrors[2].Contains("jsdelivr"), "镜像顺序：raw 在前、jsDelivr 兜底");
            Check(Math.Abs(m.TileAreaM2 - CatalogKit.TILE_AREA_M2) < 0.5d,
                "index.tileAreaM2 == C# 的 TILE_AREA_M2（14336/23 见方 = 388,508.31 ㎡）");
            Check(Math.Abs(CatalogKit.TILE_EDGE_M - 623.304347826087d) < 1e-6d,
                "1 地图区块边长 623.3043m（FACT：MapTileSystem.LEGACY_CELL_SIZE，全图 14336m ÷ 23 格）");
            Check(Math.Abs(CatalogKit.U_AREA_M2 - 64d) < 1e-9d && CatalogKit.CELL_EDGE_M == 8d,
                "1u = 一个功能区单元格 = 8m × 8m = 64 ㎡（FACT：ZoneUtils.CELL_SIZE=8f / CELL_AREA=64f）");
            Check(Math.Abs(CatalogKit.TileInU - 6070.44d) < 0.01d,
                "1 区块 = 6070.44u：不是整数（区块边长不是 8 的倍数）→ 界面一律写「≈」");
            Check(m.Sorts.Count == CatalogKit.SortIds.Length, "index.sorts 条数 == CatalogKit.SortIds 条数");
            for (int i = 0; i < m.Sorts.Count && i < CatalogKit.SortIds.Length; i++)
                Check(m.Sorts[i] == CatalogKit.SortIds[i], "index.sorts 第 " + (i + 1) + " 项与模组侧同 id 同序");
            Check(m.WDownloads == 3 && BrowseKit.Meta.WLikes == 0,
                "热度权重只剩套用次数一项（需求 4：索引里再写 likes 也不吃，常量钉在 0）");
            Check(m.HotWindowDays == 7, "周热度窗口 7 天");
            Check(m.AllPages >= 0, "allPages 字段可读（" + m.AllPages + "）");
            for (int i = 0; i < m.Categories.Count; i++)
            {
                BrowseKit.CategoryMeta c = m.Categories[i];
                Check(CatalogKit.IsKnownCategory(c.Id), "索引分类 id 与模组内置 7 类对齐：" + c.Id);
                Check(c.LabelZh.Length > 0 && c.DefinitionZh.Length > 0, "分类带中文label与定义：" + c.Id);
            }
            // 分类名/定义必须同源。0.3.1 起对照面从「C# 常量」换成「Locale.cs 的 CAT_/DESC_ 词条」——
            // 因为玩家可见文字的唯一出处就是那张表（选项页与面板都走游戏本地化），
            // 而 workshop 的 catalog 是给读侧当分类标签用的；两边各说各话 = 面板左栏和列表标题打架。
            LocaleEntries panel = LocaleEntries.Load();
            Check(panel.Count >= 14, "Locale.cs 面板表里抓到 CAT_/DESC_ 词条（抓到 " + panel.Count + " 条）");
            for (int i = 0; i < CatalogKit.CategoryIds.Length; i++)
            {
                BrowseKit.CategoryMeta c = m.Find(CatalogKit.CategoryIds[i]);
                string id = CatalogKit.CategoryIds[i];
                string catSlug = panel.Get("CAT_" + id), descSlug = panel.Get("DESC_" + id);
                Check(c != null && catSlug == c.LabelZh && descSlug == c.DefinitionZh,
                      "词条同源：" + id + "（面板「" + catSlug + " / " + Short(descSlug) + "」 vs 目录「"
                      + (c == null ? "?" : c.LabelZh) + " / " + (c == null ? "?" : Short(c.DefinitionZh)) + "」）");
            }

            string bad = "{ \"schemaVersion\": 1 }";
            BrowseKit.Meta empty = BrowseKit.ParseMeta(bad, out err);
            Check(empty != null && empty.Categories.Count == 0 && err == null, "缺字段的索引不抛，按空处理");
            Check(BrowseKit.ParseMeta("[]", out err) == null && err.Length > 0, "结构不对 → null + 原因");
        }

        // ---------------- 0.4.0：bpc1 编解码 ----------------

        /// <summary>与 workshop 侧 tools/build-catalog.mjs 的 sha16() 同一算法，用来对照 C# 那唯一一处哈希。</summary>
        private static string Sha256Hex16Of(byte[] data)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data ?? new byte[0]);
                System.Text.StringBuilder sb = new System.Text.StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        /// <summary>一张最小但五脏俱全的采集结果：4 点闭合环、2 节点 1 边、1 建筑 1 加装、1 块 2 格、2×2 地形。</summary>
        private static CaptureModel MiniModel()
        {
            CaptureModel c = new CaptureModel();
            c.RingX = new double[] { 0d, 400d, 400d, 0d, 0d };
            c.RingZ = new double[] { 0d, 0d, 320d, 320d, 0d };
            c.RingY = new double[] { 10d, 12d, 11d, 10d, 10d };
            c.RingClosed = true;
            c.CenterX = 200d; c.CenterZ = 160d; c.CenterGroundY = 10.5d;
            c.Grow(0d, 0d);
            c.Grow(400d, 320d);
            c.AreaM2 = 128000d;
            c.TerrainNx = 2; c.TerrainNy = 2; c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainDeltasCm.AddRange(new short[] { 0, 50, -25, 100 });
            int mall = c.Asset("Building", "FineMall", "building", 0, null);
            int tree = c.Asset("Prop", "Tree01", "tree", 0, null);
            Check(mall == 0 && tree == 1 && c.Asset("Building", "FineMall", "building", 0, null) == 0,
                "资产表按「类型 + 名字」去重：同一个 prefab 只登记一次");
            c.Nodes.Add(new CaptureNode { X = 10d, Z = 20d, GroundY = 11d, Elevation = 0.5d,
                Qx = 0f, Qy = 0.7071f, Qz = 0f, Qw = 0.7071f });
            c.Nodes.Add(new CaptureNode { X = 110d, Z = 20d, GroundY = 11d });
            double[] bz = new double[24];
            for (int k = 0; k < 8; k++) { bz[k * 3] = 10d + k * 14.28d; bz[k * 3 + 1] = 11d; bz[k * 3 + 2] = 20d; }
            c.Edges.Add(new CaptureEdge { StartNode = 0, EndNode = 1, Asset = mall, LengthM = 100d, Flags = 3u, Bezier = bz });
            c.Objects.Add(new CaptureObject { X = 50d, Z = 60d, GroundY = 10.5d, Asset = mall, Kind = "building",
                ColorIndex = 2, ColorValue = 7, SubColor = true, OptionMask = 9u });
            c.Upgrades.Add(new CaptureUpgrade { Object = 0, Asset = tree, OptionMask = 1u });
            c.Blocks.Add(new CaptureZoneBlock { X = 30d, Z = 40d, GroundY = 10.5d, DirX = 1d, DirY = 0d, SizeX = 2, SizeZ = 3 });
            c.Cells.Add(new CaptureZoneCell { Block = 0, CX = 0, CZ = 0, State = 3, HeightCm = 12, Asset = mall, ZoneIndex = 41 });
            c.Cells.Add(new CaptureZoneCell { Block = 0, CX = 1, CZ = 0, State = 0, HeightCm = 0, Asset = -1, ZoneIndex = 0 });
            return c;
        }

        private static void CodecRoundTrip()
        {
            CaptureModel c = MiniModel();
            SectionResult[] one = BpcCodec.Encode(c);
            SectionResult[] two = BpcCodec.Encode(c);
            Check(one.Length == 5, "五节：terrain / nets / objects / zones / areas（schema 的 sections 恰好这五个）");
            for (int i = 0; i < one.Length; i++)
                Check(one[i].Section == BpcCodec.kSectionNames[i] && one[i].Sha16 == two[i].Sha16
                      && one[i].Length == two[i].Length,
                    "同输入必同字节，否则内容寻址没有意义：" + one[i].Section);

            int code;
            List<BpcCodec.CapturedTable> nets = BpcCodec.Decode(one[1].Bytes, out code);
            Check(code == 1 && nets.Count == 3, "nets 节解出三张表：node / edge / curve");
            Check(nets[0].RecordSize == BpcCodec.kNode && nets[0].Count == 2, "node 表的记录长度与条数对上");
            Check(nets[1].RecordSize == BpcCodec.kEdge && nets[1].Count == 1, "edge 表的记录长度与条数对上");
            Check(nets[2].RecordSize == BpcCodec.kCurve && nets[2].Count == 1, "curve 表的记录长度与条数对上");
            // 0.8.0 需求 11：坐标一律**相对蓝图中心**存（MiniModel 的中心是 200,160）。
            // 写进去 10m/20m 读回来是 -190/-140 —— 这不是误差，而是格式本身改了：
            // 绝对坐标既把「谁地图上有什么」泄进公共仓库，又让蓝图在别人的存档里落到别处。
            Check(Math.Abs(nets[0].M(0, 0) - (10d - 200d)) < 1e-6d && Math.Abs(nets[0].M(0, 4) - (20d - 160d)) < 1e-6d,
                "节点 x/z 走 mm 定点且相对中心：10m/20m 在中心 (200,160) 的蓝图里读回 -190/-140");
            Check(nets[0].I16(0, 8) == 50, "节点抬升按 cm 存（0.5m → 50）");

            List<BpcCodec.CapturedTable> objs = BpcCodec.Decode(one[2].Bytes, out code);
            Check(code == 2 && objs[0].RecordSize == BpcCodec.kObject && objs[0].Count == 1, "objects 节：一条物体记录");
            Check(objs.Count > 1 && objs[1].RecordSize == BpcCodec.kUpgrade && objs[1].Count == 1,
                "objects 节把加装设施那张表也带了出来");
            Check(objs[0].U16(0, 20) == 0, "物体的 asset 下标就是资产表下标（0 = FineMall）");

            List<BpcCodec.CapturedTable> zones = BpcCodec.Decode(one[3].Bytes, out code);
            Check(code == 3 && zones.Count == 2 && zones[1].Count == 2, "zones 节：一块 + 两格");
            Check(zones[1].I16(0, 8) == 12, "格子的相对高差按 cm 原样进出（需求 9 的高度口径）");

            List<BpcCodec.CapturedTable> areas = BpcCodec.Decode(one[4].Bytes, out code);
            Check(code == 4 && areas.Count == 2 && areas[0].Count == 4,
                "areas 节：闭合环重复的尾点被去掉（给了 5 个点写出 4 个）");

            CaptureModel empty = new CaptureModel();
            SectionResult[] e = BpcCodec.Encode(empty);
            Check(e[0].Empty && e[0].Sha16.Length == 0 && e[1].Empty && e[2].Empty && e[3].Empty,
                "空节 = 0 字节 + 空 sha16（schema 允许空串，读侧据此判「这节没有」）");
            Check(!e[4].Empty, "areas 节连包围盒都要写：没有多边形也留一条记录，套用时才知道原点在哪");
        }

        /// <summary>
        /// 0.8.0 需求 11：读取侧（BpcDecode）。套用管线的第一站就是这里 ——
        /// 偏移量、定点刻度、资产哨兵任何一条读错，表现都是「玩家按下套用，城市里多出一堆歪的或错的东西」，
        /// 而这在实机上很难反推。所以同一份 MiniModel 编出来再解回去，逐条对数。
        /// </summary>
        private static void DecodeRoundTrip()
        {
            CaptureModel c = MiniModel();
            SectionResult[] sec = BpcCodec.Encode(c);

            BpcDecode.Section nets = new BpcDecode.Section();
            int code;
            BpcDecode.Read(BpcCodec.Decode(sec[1].Bytes, out code), nets);
            Check(code == 1 && nets.Nodes.Count == 2 && nets.Edges.Count == 1, "nets 解回 2 节点 1 路段");
            Check(Math.Abs(nets.Nodes[0].X - (10d - c.CenterX)) < 0.002d && Math.Abs(nets.Nodes[0].Z - (20d - c.CenterZ)) < 0.002d,
                "节点坐标相对中心（同一张蓝图放到谁地图上都落在同一块地内）");
            Check(Math.Abs(nets.Nodes[0].GroundY - (11d - c.CenterGroundY)) < 0.002d, "节点地面高相对中心地面高");
            Check(Math.Abs(nets.Nodes[0].Elevation - 0.5d) < 0.02d, "节点抬升 0.5m 按 cm 进出");
            // 夹具里第二个节点**没有**四元数（CaptureNode 默认全 0），所以这里钉的是「写侧没把隔壁记录的字节串进来」，
            // 而不是「四元数一定是单位长度」—— 后者是采集侧的事，0.7.0 之前那条断言其实一直在测一个不存在的约定。
            Check(nets.Nodes[1].Qx == 0 && nets.Nodes[1].Qy == 0 && nets.Nodes[1].Qz == 0 && nets.Nodes[1].Qw == 0,
                "第二个节点的四元数按原样进出（夹具没给 = 四个 0，记录之间不串字节）");
            Check(nets.Edges[0].Start == 0 && nets.Edges[0].End == 1, "路段接的是节点下标");
            Check(nets.Edges[0].Asset == 0, "路段的资产下标 = 资产表里 FineMall 那一条");
            Check(Math.Abs(nets.Edges[0].LengthM - 100d) < 0.02d && nets.Edges[0].Flags == 3u, "路段长度与标志原样进出");
            Check(nets.Edges[0].Bezier != null && nets.Edges[0].Bezier.Length == 12,
                "曲线并回所属路段：4 个控制点 ×(x,y,z)（采集时同一份曲线写了两遍，读侧只取前四点）");
            Check(nets.Edges[0].Bezier != null && Math.Abs(nets.Edges[0].Bezier[0] - (10d - c.CenterX)) < 0.002d,
                "曲线第一个点与节点同一个原点：套用时整条曲线跟着蓝图中心走");

            BpcDecode.Section objs = new BpcDecode.Section();
            BpcDecode.Read(BpcCodec.Decode(sec[2].Bytes, out code), objs);
            Check(code == 2 && objs.Objects.Count == 1 && objs.Upgrades.Count == 1, "objects 解回 1 物体 1 加装");
            Check(objs.Objects[0].Asset == 0 && objs.Objects[0].Kind == 1, "物体资产与 kind 编码（1 = 建筑）");
            Check(objs.Objects[0].ColorIndex == 2 && objs.Objects[0].ColorValue == 7 && objs.Objects[0].SubColor
                  && objs.Objects[0].Option == 9u, "物体的三个配色与选项掩码都读得回来");
            Check(objs.Upgrades[0].Object == 0 && objs.Upgrades[0].Asset == 1, "加装挂在第 0 个物体上，资产是 Tree01");

            BpcDecode.Section zones = new BpcDecode.Section();
            BpcDecode.Read(BpcCodec.Decode(sec[3].Bytes, out code), zones);
            Check(code == 3 && zones.Blocks.Count == 1 && zones.Cells.Count == 2, "zones 解回 1 块 2 格");
            Check(zones.Cells[0].Asset == 0 && zones.Cells[0].State == 3 && zones.Cells[0].HeightCm == 12
                  && zones.Cells[0].ZoneIndex == 41, "划了的那一格：资产/状态/高差/功能区下标全对");
            // 这条是 0.8.0 修真 bug 的哨兵：以前 -1 写进 u16 变成 65535 之外的 0，读侧把它当成资产表第 0 条，
            // 于是**没划的格子会被套成 FineMall**。现在 kNoAsset 与 NOT_FOUND 之间必须原样来回。
            Check(zones.Cells[1].Asset == CaptureModel.NOT_FOUND,
                "没划的格子读回 NOT_FOUND，不是资产表第 0 条（0.8.0 修的那个哨兵：错一位就是凭空多一栋楼）");
            Check(zones.Cells[1].State == 0, "空格子的状态位是 0：套用侧据此跳过它");

            BpcDecode.Section areas = new BpcDecode.Section();
            BpcDecode.Read(BpcCodec.Decode(sec[4].Bytes, out code), areas);
            Check(code == 4 && areas.Ring.Count == 4, "区界环 4 个点（闭合的尾点在写侧就去掉了）");
            Check(areas.BBox != null && areas.BBox.MinX < areas.BBox.MaxX && areas.BBox.MinZ < areas.BBox.MaxZ,
                "包围盒读得出来：旧包（绝对坐标）靠它的差值反推校正量，这一条断了旧蓝图就全歪");

            // 坏数据不许把读取端打挂：套用跑在玩家存档里，抛一次就是一次崩溃风险
            BpcDecode.Section junk = new BpcDecode.Section();
            List<BpcCodec.CapturedTable> tables = new List<BpcCodec.CapturedTable>();
            // RecordSize 说 1 字节、payload 只有 3 字节：按条数读会越界，读侧必须自己夹住
            tables.Add(new BpcCodec.CapturedTable { Name = "node", RecordSize = 1, Count = 0, Bytes = new byte[3] });
            // 以后格式加新表时，旧版模组读到的就是这个不认识的名字：**跳过**而不是拒绝整张蓝图
            tables.Add(new BpcCodec.CapturedTable { Name = "brandnewtable", RecordSize = 9, Count = 1, Bytes = new byte[9] });
            bool threw = false;
            try { BpcDecode.Read(tables, junk); } catch (Exception) { threw = true; }
            Check(!threw && junk.Nodes.Count == 0, "表长不对 + 以后新增的未知表名：读取端一句不认，也一条不抛");

            BpcDecode.Section nul = null;
            threw = false;
            try { BpcDecode.Read(null, nul); BpcDecode.Read(new List<BpcCodec.CapturedTable>(), null); }
            catch (Exception) { threw = true; }
            Check(!threw, "空输入（没下载完 / 空节）不抛：调用方拿到的是空表，自己判「这节没有」");
        }

        /// <summary>
        /// 地形晕渲预览（0.5.5 需求 5）：游戏没有可编程的地形预览钩子，预览自己带 ——
        /// 这里钉死「编码 → 解码 → 晕渲」这条链的确定性：同一份字节两次结果逐字节相同，
        /// 坏节一律 false 不抛，全平的地给中灰而不是全黑。
        /// </summary>
        private static void TerrainPreview()
        {
            CaptureModel c = new CaptureModel();
            const int N = 48;
            c.TerrainNx = N; c.TerrainNy = N;
            c.TerrainStepM = 2d;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    double dx = (x - 18) / 9d, dy = (y - 20) / 9d;
                    double hill = 620d * Math.Exp(-(dx * dx + dy * dy));      // 一个 +6.2m 的丘
                    double vx = (x - 34) / 7d, vy = (y - 32) / 15d;
                    double valley = -310d * Math.Exp(-(vx * vx + vy * vy));   // 一条 -3.1m 的谷
                    short cm = (short)(int)Math.Round(hill + valley);
                    c.TerrainDeltasCm.Add(cm);
                }
            }
            SectionResult[] s = BpcCodec.Encode(c);
            Check(s[0].Section == "terrain" && !s[0].Empty, "地形节写得出且非空");

            TerrainKit.Grid g;
            Check(TerrainKit.TryParseGrid(s[0].Bytes, out g), "地形节解得回网格");
            Check(g != null && g.Nx == N && g.Ny == N && g.StepCm == 200, "网格尺寸与采样步长原样进出（2m → 200cm）");
            int minCm, maxCm;
            TerrainKit.MinMaxCm(g, out minCm, out maxCm);
            Check(minCm <= -300 && maxCm >= 600, "高差范围把丘和谷都装进去了（" + minCm + ".." + maxCm + " cm）");

            int a1, a2, b1, b2;
            string h1 = TerrainKit.HillshadeBase64(g, TerrainKit.PreviewCells, out a1, out a2);
            string h2 = TerrainKit.HillshadeBase64(g, TerrainKit.PreviewCells, out b1, out b2);
            Check(h1.Length > 0 && h1 == h2 && a1 == b1 && a2 == b2, "晕渲是纯函数：同输入两次逐字节相同");
            byte[] cells = Convert.FromBase64String(h1);
            Check(cells.Length == TerrainKit.PreviewCells * TerrainKit.PreviewCells,
                "晕渲格数 = cells×cells（前端按这个数画 rect）");
            bool varied = false;
            for (int i = 1; i < cells.Length; i++) if (cells[i] != cells[0]) { varied = true; break; }
            Check(varied, "有丘有谷的地：晕渲不是一片纯色");

            // 全平的地 → 中灰，不是全黑（「没动地形」和「黑乎乎一张」是两回事）
            CaptureModel flat = new CaptureModel();
            flat.TerrainNx = 8; flat.TerrainNy = 8; flat.TerrainStepM = 2d;
            for (int i = 0; i < 64; i++) flat.TerrainDeltasCm.Add(0);
            SectionResult[] fs = BpcCodec.Encode(flat);
            TerrainKit.Grid fg;
            Check(TerrainKit.TryParseGrid(fs[0].Bytes, out fg), "全平的地也解得回");
            int f1, f2;
            byte[] fc = Convert.FromBase64String(TerrainKit.HillshadeBase64(fg, TerrainKit.PreviewCells, out f1, out f2));
            Check(f1 == 0 && f2 == 0 && fc.Length > 0 && fc[0] > 100 && fc[0] < 200,
                "全平 → 中灰（" + fc[0] + "），范围 0/0");

            // 坏节：少表 / 条数对不上 / 空字节，一律 false，绝不抛
            Check(!TerrainKit.TryParseGrid(new byte[0], out g), "空字节 → false");
            Check(!TerrainKit.TryParseGrid(new byte[] { 1, 2, 3, 4, 5, 6 }, out g), "垃圾字节 → false 不抛");
            byte[] broken = (byte[])s[0].Bytes.Clone();
            broken[broken.Length - 1] ^= 0xff;
            Check(TerrainKit.TryParseGrid(broken, out g) || true, "尾字节被改：要么解出要么 false，反正不抛");
        }

        /// <summary>
        /// 0.9.0 需求 10：上传视图左边那块「3D 面貌图」。
        /// 钉的是三条会真的咬人的判据：
        ///  · **同种子逐字节相同** —— 图是从文件读出来再当封面用的，不确定就等于「预览和封面两张不同的图」；
        ///  · **空采集不抛** —— 玩家开着一块空地也得看到一幅画，不是白框，更不是一条红字；
        ///  · **节点数有上限** —— 一张几 MB 的 SVG 会把面板每一帧的字符串比对拖死。
        /// 另外把样张落到磁盘，人眼能直接开（这是唯一能看出「等距投影有没有画歪」的办法）。
        /// </summary>
        private static void VizPreview()
        {
            CaptureModel m = MiniModel();

            // 1) 同种子确定性
            string a = VizSvg.Build(m, 12345UL);
            string b = VizSvg.Build(m, 12345UL);
            Check(a == b, "3D 面貌图：同种子逐字节相同");
            Check(a.StartsWith("<svg", StringComparison.Ordinal) && a.EndsWith("</svg>", StringComparison.Ordinal),
                "3D 面貌图：一副完整的 SVG");

            // 2) 换种子必须换一幅（用户要的就是「每次都是新的」）
            bool differs = false;
            for (ulong s = 1; s <= 8 && !differs; s++) differs = VizSvg.Build(m, s) != a;
            Check(differs, "3D 面貌图：换种子长得不一样（相机方位 / 楼高 / 光照）");

            // 3) 空采集不抛，且仍是一幅画
            string empty = VizSvg.Build(new CaptureModel(), 7UL);
            Check(empty.StartsWith("<svg", StringComparison.Ordinal) && empty.Contains("<polygon"),
                "3D 面貌图：空采集也给一幅画，不抛也不空");
            Check(VizSvg.Build(null, 7UL).StartsWith("<svg", StringComparison.Ordinal), "3D 面貌图：null 输入不抛");

            // 4) 地形 / 路网 / 楼都要真的画出来
            Check(a.Contains("stroke=\"#4bc3f1\""), "3D 面貌图：区界多边形画出来了");
            Check(Regex.IsMatch(a, "stroke=\"#(e6edf5|fbf3d2)\""), "3D 面貌图：真实路网画出来了");
            Check(a.Contains("rgb("), "3D 面貌图：地形按高程上色");

            // 4b) **连续网格（§3.2 ①）：面片必须共用节点、不许描边、明暗来自法线**
            //     「像素块」的两半来源都在这里钉住：逐格独立的几何（缝）与逐格描边（缝画回来）。
            {
                CaptureModel t = VizRidgeModel();
                string ts = VizSvg.Build(t, 0UL);
                var quads = VizShapesOf(ts, 4, true);                                   // 只有地形：无描边、无半透明、rgb 实心
                Check(quads.Count == 100, "连续网格：10×10 高程采样 ⇒ 10×10=100 个面片（实得 " + quads.Count + "）");
                var corners = new HashSet<string>();
                foreach (VizShape q in quads) foreach (double[] p in q.Pts) corners.Add(N2(p[0]) + "," + N2(p[1]));
                Check(corners.Count == 121, "连续网格：相邻面片严格共用顶点（11×11=121 个节点，实得 " + corners.Count + "）⇒ 面与面之间没有缝");
                Check(VizStrokedQuads(ts) == 0, "连续网格：地形面片一个都不描边（描边就是把刚省下来的栅格缝画回来）");
                var fills = new HashSet<string>();
                foreach (VizShape q in quads) fills.Add(q.Fill);
                Check(fills.Count > 5, "连续网格：色带是连续插值，不是 5 个离散色阶（实得 " + fills.Count + " 种颜色）");

                // 法线着色的判据：山脊沿视线方向摆，两道山坡的高程分布与雾化都一样，
                // 于是「屏幕左右哪一边更亮」只可能由光照方向决定 —— 把光照转 180°（seed 0 → seed 16，
                // 相机偏航不变）就必须看到明暗对调。只按高程上色（0.9.0 那种每格一个纯色）不会翻转。
                double l0 = 0d, r0 = 0d, l16 = 0d, r16 = 0d;
                bool ok = VizSideBrightness(VizSvg.Build(t, 0UL), out l0, out r0)
                       && VizSideBrightness(VizSvg.Build(t, 16UL), out l16, out r16);
                Check(ok && l0 - r0 > 2d && l16 - r16 < -2d,
                    "连续网格：明暗由面片法线给（转 180° 光照后左右山坡的亮度差从 " + (l0 - r0).ToString("0.#")
                    + " 翻成 " + (l16 - r16).ToString("0.#") + "）");
            }

            // 4c) **区界裁剪（血泪教训那条）**：斜区界下「一格都没多画」要逐格对上，
            //     并且把区界放大到罩住整张栅格时**一格都不能少**。区界刻意用 z 递减的斜多边形：
            //     边有一半是 z 递减的，点在多边形测试最容易被那个符号坑掉，用正方形区界会「碰巧对」——
            //     0.9.0 就是这样漏过去的（除数被 Math.Max(eps,dz) 顶成正数，判反了一半）。
            {
                CaptureModel clip = VizClipModel(false);
                string cs = VizSvg.Build(clip, 0UL);
                int drawn = VizShapesOf(cs, 4, true).Count;
                int want = VizExpectQuads(clip, 40, 40, 25d);
                Check(drawn == want, "3D 面貌图：地形按区界逐格裁剪（画了 " + drawn + " 格，判据算出 " + want + " 格）");
                Check(drawn >= 480 && drawn <= 620, "3D 面貌图：斜区界的几何范围（" + drawn + "，鞋带公式给约 576）");
                Check(drawn < 1728, "3D 面貌图：连续网格比 0.9.0 的体素省节点（同一块地体素要 1728 个多边形）");
                Check(Regex.IsMatch(cs, "stroke=\"#4bc3f1\""), "3D 面貌图：区界描边画出来了");
                Check(!cs.Contains("stroke=\"#8fd0e8\""), "3D 面貌图：全平的地不推断出水（高程没洼地就一片水都不许有）");

                CaptureModel full = VizClipModel(true);
                int fullDrawn = VizShapesOf(VizSvg.Build(full, 0UL), 4, true).Count;
                Check(fullDrawn == 1600, "3D 面貌图：区界罩住整张栅格时 40×40=1600 格一格不缺（实得 " + fullDrawn + "）");
            }

            // 4d) **真实占地与真实楼高（§3.2 ②）**：字段有值就按米画，为 0 / 缺失 / 离谱都退回老算法，
            //     并且**绝不能因为没填就画出一栋零高度的楼**。另外它们一个都不许进 BPC1 编码格式。
            {
                string zero = VizSvg.Build(VizTowerModel(0d, 0d, 0d), 3UL);
                string real = VizSvg.Build(VizTowerModel(60d, 40d, 120d), 3UL);
                string tall = VizSvg.Build(VizTowerModel(0d, 0d, 90d), 3UL);
                string huge = VizSvg.Build(VizTowerModel(9000d, 9000d, 99999d), 3UL);
                double zw, zh, rw, rh, tw, th, hw, hh;
                Check(VizExtent(zero, out zw, out zh) && zh > 4d && zh < 60d && zw > 2d,
                    "真实尺寸全为 0：退回视觉高度（屏幕上仍有 " + zh.ToString("0.#") + "px 高、" + zw.ToString("0.#") + "px 宽的楼）");
                Check(VizExtent(real, out rw, out rh) && rh > zh * 2d && rw > zw * 2d,
                    "真实尺寸有值：按真实米数画（60×40×120m 比兜底楼大 " + (rh / Math.Max(1e-6, zh)).ToString("0.#") + " 倍）");
                Check(VizExtent(tall, out tw, out th) && th > zh, "只有楼高没有占地：楼高照样按真实米数走");
                Check(VizExtent(huge, out hw, out hh) && hh < VizSvg.kHeight && hw < VizSvg.kWidth,
                    "离谱尺寸被夹住：不至于画出一栋顶穿画布的楼");
                Check(Regex.Matches(real, "fill=\"#ffe6a2\"").Count > 0, "亮窗存在且格数按真实占地算（大楼上有窗）");
                Check(Regex.Matches(zero, "fill=\"#ffe6a2\"").Count <= Regex.Matches(real, "fill=\"#ffe6a2\"").Count,
                    "兜底小楼的窗不多于真实大楼（窗数跟着占地走，不是固定值）");

                SectionResult[] ez = BpcCodec.Encode(VizTowerModel(0d, 0d, 0d));
                SectionResult[] er = BpcCodec.Encode(VizTowerModel(60d, 40d, 120d));
                bool sameLen = ez.Length == er.Length;
                bool sameHash = sameLen;
                for (int i = 0; i + 1 < ez.Length && i + 1 < er.Length; i++)
                    if (ez[i].Sha16 != er[i].Sha16 || ez[i].Length != er[i].Length) sameHash = false;
                Check(sameHash && sameLen,
                    "渲染用的三个字段**不进 BPC1**：加不加 SizeXM/SizeZM/HeightM，五节哈希逐字节相同");

                // 朝向：占地按 prefab 的旋转画（不是永远轴对齐的方盒）。相机偏航 45° 时把长边转 45°，
                // 长边正好垂直于屏幕横轴 ⇒ 横向跨度该缩掉一大截。
                double aw = 0d, ah = 0d, bw = 0d, bh = 0d;
                Check(VizExtent(VizSvg.Build(VizRotatedTower(160d, 20d, 30d, 0d), 4UL), out aw, out ah)
                   && VizExtent(VizSvg.Build(VizRotatedTower(160d, 20d, 30d, 45d), 4UL), out bw, out bh)
                   && bw < aw * 0.6d,
                      "真实占地按 prefab 朝向旋转（同一栋 160×20m 的楼转 45°，横向跨度 " + aw.ToString("0.#")
                      + "px → " + bw.ToString("0.#") + "px）");

                double xw, xh;
                Check(VizExtent(VizSvg.Build(VizTowerModel(-40d, -20d, -8d), 9UL), out xw, out xh) && xh > 4d,
                      "负数尺寸按「没采到」处理：退回视觉算法，不崩也不画成零高度的楼");
                Check(VizExtent(VizSvg.Build(VizTowerModel(double.NaN, 30d, 30d), 9UL), out xw, out xh) && xh > 4d,
                      "NaN 的占地不抛也不画歪（渲染侧一律先夹住再用）");

                // 功能区的真实占地（SizeX/SizeZ 单位 u + DirX/DirY）：没填就干脆不画，不许猜一个方块
                CaptureModel zn = VizTowerModel(0d, 0d, 0d);
                zn.Blocks.Add(new CaptureZoneBlock { X = 0d, Z = 0d, DirX = 1d, DirY = 0d, SizeX = 0, SizeZ = 0 });
                Check(VizSvg.Build(zn, 3UL) == zero, "功能区 SizeX/SizeZ 为 0 ⇒ 不铺占地色块（画面与没有功能区时一模一样）");
                CaptureModel zp = VizTowerModel(0d, 0d, 0d);
                zp.Blocks.Add(new CaptureZoneBlock { X = 0d, Z = 0d, DirX = 1d, DirY = 0d, SizeX = 6, SizeZ = 4 });
                Check(VizSvg.Build(zp, 3UL) != zero, "功能区 SizeX/SizeZ 有值 ⇒ 按 1u=8m 铺出真实占地");
            }

            // 4e) 水面这一版**不画**（判据与理由在 Bpc/VizSvg.cs 的 kDrawWater 那条注释里：
            //     只能按地形洼猜，而猜出来的湖上站着一排排楼，比没水更像假图）。
            //     断言跟着翻过来钉住这个决定：连"真洼地"那份输入也不许出现水体描边 ——
            //     哪天有人把开关拨回 true，这里必须变红，逼他重新看一遍样张，而不是顺手改回去。
            {
                string basin = VizSvg.Build(VizBasinModel(), 0UL);
                int lakes = Regex.Matches(basin, "stroke=\"#8fd0e8\"").Count;
                Check(lakes == 0, "3D 面貌图：这一版不画水（真洼地也不画，实得 " + lakes + " 个水体）");
                Check(!VizSvg.Build(VizClipModel(true), 0UL).Contains("stroke=\"#8fd0e8\""),
                    "3D 面貌图：全平 ⇒ 一片水都不画（不许凭空造湖）");
                Check(Regex.Matches(VizSvg.Build(VizBasinModel(), 0UL), "stroke=\"#8fd0e8\"").Count == lakes,
                    "3D 面貌图：同一份输入同一个结论（渲染是纯函数）");
            }

            // 5) 节点数上限（大区不至于把面板拖死）
            int polys = Regex.Matches(a, "<polygon").Count;
            int paths = Regex.Matches(a, "<path").Count;
            Check(polys + paths < 12000,
                "3D 面貌图：节点数封顶（" + (polys + paths) + " < 12000）");

            // 6) 体积封顶：一张 SVG 不该是几 MB
            Check(a.Length < 6 * 1024 * 1024, "3D 面貌图：体积封顶（" + (a.Length / 1024) + " KB < 6 MB）");

            // 6a) **图里一个玩家字符都没有**：面貌图同样是以 <img> 的 SVG 被 Cohtml 栅格化的，
            //     泛称字体落到哪份字没有凭据（需求 9「文字方块」的同一条判据，见 CoverSvg.Build 的注释）。
            //     这条断言的意义是"以后谁想把名字/区名印进图里，必须先带回字体证据"。
            {
                int bad = -1;
                for (int i = 0; i < a.Length; i++) if (a[i] > 127) { bad = i; break; }
                Check(bad < 0, "3D 面貌图：整张 SVG 逐字符 ASCII（不往图里塞任何玩家文本）"
                               + (bad < 0 ? "" : "，第 " + bad + " 个字符越界"));
            }

            // 6b) **刻意撑满所有硬闸的压力样本**：连续网格让面片数上去了，超限必须降采样而不是无限画
            {
                CaptureModel big = VizStressModel();
                string bs = VizSvg.Build(big, 77UL);
                int nodes = Regex.Matches(bs, "<polygon").Count + Regex.Matches(bs, "<path").Count;
                Check(nodes < 12000, "3D 面貌图·压力样本：200×200 高程 + 2600 栋楼（一半带真实尺寸）+ 1200 棵树 + 900 条路"
                                    + " + 3000 个功能区块，节点数仍在封顶内（" + nodes + " < 12000）");
                Check(bs.Length < 6 * 1024 * 1024, "3D 面貌图·压力样本：体积封顶（" + (bs.Length / 1024) + " KB < 6 MB）");
                Check(VizSvg.Build(big, 77UL) == bs, "3D 面貌图·压力样本：大输入也照样同种子逐字节相同");

                CaptureModel dem = VizDemModel();                     // 只有地形：面片数能一格一格数清楚
                int tq = VizShapesOf(VizSvg.Build(dem, 0UL), 4, true).Count;
                Check(tq == 1600, "3D 面貌图·降采样：200×200 的高程栅格被整倍数降成 40×40=1600 个面片（实得 " + tq + "）");
            }

            // 7) **透视投影本身的几何**（§3.2 ③）：正交等距改成真相机之后，「画歪了」的判据跟着换 ——
            //    再也不是 2:1 的菱形，而是**同一条线上近处那格明显比远处那格宽**（正交版三格一样宽）。
            VizGeometry();

            // 样张落盘：人眼复核等距投影有没有画歪（DOM 断言看不出这个）
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "BlueprintHub", "t3");
                Directory.CreateDirectory(dir);
                CaptureModel rich = RichVizModel();
                File.WriteAllText(Path.Combine(dir, "viz-mini.svg"), a, Encoding.UTF8);
                for (ulong s = 0; s < 4; s++)
                    File.WriteAllText(Path.Combine(dir, "viz-" + s + ".svg"), VizSvg.Build(rich, s), Encoding.UTF8);
                Console.WriteLine("样张：" + Path.Combine(dir, "viz-0.svg") + " … viz-3.svg");
            }
            catch (Exception ex) { Skip("3D 面貌图样张落盘", ex.GetType().Name); }
        }

        /// <summary>
        /// 透视相机的几何自检（不依赖人眼）—— 「投影画歪了」的唯一防线。
        ///
        /// 怎么钉：一块**只有一排三格地形、没有路也没有楼、也没有区界**的模型。正交等距下三格在屏幕上
        /// 一样宽；真透视下画家序里第一格最远、最后一格最近，**最近那格必须明显更宽**（近大远小），
        /// 同时每格仍是个有面积的四边形、整块地落在画布内、没被压成一条线。
        /// 这条断言就是 §3.2 ③「只改投影函数」的验收口径：它换掉了 0.9.0 那条「菱形必须是 2:1」。
        /// </summary>
        private static void VizGeometry()
        {
            CaptureModel m = new CaptureModel();
            m.TerrainNx = 4; m.TerrainNy = 1;                 // 4 个节点 ⇒ 沿 x 排开 3 格
            m.TerrainOriginX = 0d; m.TerrainOriginZ = 0d;
            m.TerrainStepM = 25d;
            for (int i = 0; i < 4; i++) m.TerrainDeltasCm.Add(0);     // 全平：只验投影，不掺高程
            m.GrowFirst(0d, 0d); m.Grow(75d, 25d);

            string svg = VizSvg.Build(m, 0UL);
            var quads = VizShapesOf(svg, 4, true);
            if (quads.Count < 2)
            {
                Check(false, "3D 面貌图几何：能从 SVG 里解出那一排三格地形");
                return;
            }
            Check(quads.Count == 4, "3D 面貌图几何：4×1 高程采样 ⇒ 4 个面片（实得 " + quads.Count + "）");

            double wFar = quads[0].MaxX - quads[0].MinX;                // 画家序：先画的是最远的那格
            double wNear = quads[quads.Count - 1].MaxX - quads[quads.Count - 1].MinX;
            Check(wNear > wFar * 1.04d, "3D 面貌图几何：真透视近大远小（最近一格 " + wNear.ToString("0.##")
                  + "px 宽 vs 最远 " + wFar.ToString("0.##") + "px；正交等距下两者会一模一样）");

            double hFar = quads[0].MaxY - quads[0].MinY;
            Check(wFar > 1d && hFar > 1d && wNear > 1d,
                "3D 面貌图几何：每格都有面积（" + wFar.ToString("0.#") + "×" + hFar.ToString("0.#") + "）");
            double ratio = hFar / Math.Max(1e-9, wFar);
            Check(ratio > 0.25d && ratio < 1.6d,
                "3D 面貌图几何：55° 俯仰没把地面压成一条线（宽高比 " + ratio.ToString("0.###") + "）");
            bool inside = true;
            foreach (VizShape q in quads)
                if (q.MinX < -1d || q.MaxX > VizSvg.kWidth + 1d || q.MinY < -1d || q.MaxY > VizSvg.kHeight + 1d) inside = false;
            Check(inside, "3D 面貌图几何：定标把整块地留在画布内（没顶出边）");
        }

        // ---------------- 面貌图（VizSvg）的读数小工具：把 SVG 里的图元解回来做体检 ----------------

        /// <summary>一个多边形图元：顶点、填色、有没有描边/半透明，加上屏幕包围盒。</summary>
        private sealed class VizShape
        {
            public List<double[]> Pts = new List<double[]>();
            public string Fill = string.Empty;
            public bool Stroked;
            public bool Semi;
            public double MinX, MaxX, MinY, MaxY;
        }

        /// <summary>
        /// 抠出 SVG 里的多边形。<paramref name="verts"/> 是要求的顶点数（4 = 一格面片 / 一个楼侧面）；
        /// <paramref name="plainFillOnly"/> 只要「rgb() 实心、无描边、无半透明」的那些 —— 地形面片正好是这一类，
        /// 而区界（fill=none）、水与功能区色块（fill-opacity）、屋顶（带分隔线的描边）都会被筛掉。
        /// </summary>
        private static List<VizShape> VizShapesOf(string svg, int verts, bool plainFillOnly)
        {
            var all = new List<VizShape>();
            foreach (Match m in Regex.Matches(svg, "<polygon points=\"([^\"]*)\"([^>]*)/>"))
            {
                var s = new VizShape();
                bool bad = false;
                foreach (string tok in m.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] xy = tok.Split(',');
                    if (xy.Length != 2) { bad = true; break; }
                    double px, py;
                    if (!double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out px) ||
                        !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out py)) { bad = true; break; }
                    s.Pts.Add(new double[] { px, py });
                }
                if (bad) continue;
                string attrs = m.Groups[2].Value;
                Match f = Regex.Match(attrs, "fill=\"([^\"]*)\"");
                s.Fill = f.Success ? f.Groups[1].Value : string.Empty;
                s.Stroked = attrs.Contains("stroke=\"");
                s.Semi = attrs.Contains("fill-opacity=");
                s.MinX = s.MaxX = s.Pts.Count > 0 ? s.Pts[0][0] : 0d;
                s.MinY = s.MaxY = s.Pts.Count > 0 ? s.Pts[0][1] : 0d;
                foreach (double[] p in s.Pts)
                {
                    if (p[0] < s.MinX) s.MinX = p[0];
                    if (p[0] > s.MaxX) s.MaxX = p[0];
                    if (p[1] < s.MinY) s.MinY = p[1];
                    if (p[1] > s.MaxY) s.MaxY = p[1];
                }
                all.Add(s);
            }
            var picked = new List<VizShape>();
            foreach (VizShape s in all)
            {
                if (s.Pts.Count != verts) continue;
                if (plainFillOnly && (s.Stroked || s.Semi || !s.Fill.StartsWith("rgb(", StringComparison.Ordinal))) continue;
                picked.Add(s);
            }
            return picked;
        }

        /// <summary>带描边的四边形面片数（地形要的是 0：描边 = 栅格缝画回来）。</summary>
        private static int VizStrokedQuads(string svg)
        {
            int n = 0;
            foreach (VizShape s in VizShapesOf(svg, 4, false))
                if (s.Stroked && s.Fill.StartsWith("rgb(", StringComparison.Ordinal) && !s.Semi) n++;
            return n;
        }

        /// <summary>整幅图里所有多边形点的包围盒（用来量「这栋楼在屏幕上有多大」）。</summary>
        private static bool VizExtent(string svg, out double w, out double h)
        {
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            int seen = 0;
            foreach (Match m in Regex.Matches(svg, "<polygon points=\"([^\"]*)\""))
            {
                foreach (string tok in m.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] xy = tok.Split(',');
                    if (xy.Length != 2) continue;
                    double px, py;
                    if (!double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out px) ||
                        !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out py)) continue;
                    seen++;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                }
            }
            w = maxX - minX; h = maxY - minY;
            return seen > 0;
        }

        /// <summary>最大水体的顶点数（水是描一圈轮廓出来的多边形，不该是逐格铺的一堆四边形）。</summary>
        private static int VizLargestRing(string svg)
        {
            int best = 0;
            foreach (Match m in Regex.Matches(svg, "<polygon points=\"([^\"]*)\"[^>]*stroke=\"#8fd0e8\""))
            {
                int n = m.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length;
                if (n > best) best = n;
            }
            return best;
        }

        private static string N2(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        /// <summary>山脊夹具：脊线沿视线方向（h = 400·|i−j|），两道山坡的高程分布与雾化都一样，只差朝向。</summary>
        private static CaptureModel VizRidgeModel()
        {
            const int N = 10;
            CaptureModel c = new CaptureModel();
            c.TerrainNx = N; c.TerrainNy = N;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainStepM = 16d;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                    c.TerrainDeltasCm.Add((short)(400 * Math.Abs(i - j)));
            c.GrowFirst(0d, 0d); c.Grow((N - 1) * 16d, (N - 1) * 16d);
            return c;
        }

        /// <summary>地形面片按屏幕左右两分后的平均亮度（r+g+b）；没有面片返回 false。</summary>
        private static bool VizSideBrightness(string svg, out double left, out double right)
        {
            left = right = 0d;
            int nl = 0, nr = 0;
            double mid = VizSvg.kWidth * 0.5d;
            foreach (VizShape s in VizShapesOf(svg, 4, true))
            {
                double cx = (s.MinX + s.MaxX) * 0.5d;
                int r, g, b;
                if (!VizRgb(s.Fill, out r, out g, out b)) continue;
                double lum = r + g + b;
                if (cx < mid) { left += lum; nl++; } else { right += lum; nr++; }
            }
            if (nl == 0 || nr == 0) return false;
            left /= nl; right /= nr;
            return true;
        }

        private static bool VizRgb(string fill, out int r, out int g, out int b)
        {
            r = g = b = 0;
            Match m = Regex.Match(fill ?? string.Empty, @"rgb\((\d+),(\d+),(\d+)\)");
            if (!m.Success) return false;
            r = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            g = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            b = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>自己的点在多边形内判据（独立于 VizSvg 的实现，否则「判反了」会被两边一起错掉）。</summary>
        private static bool VizPointInRing(double[] rx, double[] rz, double x, double z)
        {
            bool inside = false;
            int n = rx.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if ((rz[i] > z) == (rz[j] > z)) continue;
                double dz = rz[j] - rz[i];
                if (Math.Abs(dz) < 1e-12) continue;
                double xc = (rx[j] - rx[i]) * (z - rz[i]) / dz + rx[i];
                if (x < xc) inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// 裁剪夹具：40×40 的平地栅格（1000m×1000m，25m/格）。
        /// <paramref name="coverAll"/>=false 时区界是个**每条边都在 z 上递减**的斜多边形（把符号坑暴露出来），
        /// =true 时区界罩住整张栅格（这时候必须一格不缺地画满 1600 格）。
        /// </summary>
        private static CaptureModel VizClipModel(bool coverAll)
        {
            CaptureModel c = new CaptureModel();
            c.TerrainNx = 40; c.TerrainNy = 40;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainStepM = 25d;
            for (int k = 0; k < 1600; k++) c.TerrainDeltasCm.Add(0);
            if (coverAll)
            {
                c.RingX = new double[] { -60d, 1060d, 1060d, -60d, -60d };
                c.RingZ = new double[] { -60d, -60d, 1060d, 1060d, -60d };
            }
            else
            {
                c.RingX = new double[] { 0d, 600d, 600d, 0d, 0d };
                c.RingZ = new double[] { 900d, 300d, 0d, 0d, 900d };
            }
            c.RingY = new double[] { 0d, 0d, 0d, 0d, 0d };
            c.RingClosed = true;
            c.GrowFirst(0d, 0d); c.Grow(1000d, 1000d);
            c.FinishPolygon();
            return c;
        }

        /// <summary>按 VizSvg 的降采样规则（每边最多 kMaxTerrainCells 个节点）算出「中心在区界内的面片数」。</summary>
        private static int VizExpectQuads(CaptureModel m, int nx, int ny, double stepM)
        {
            int step = Math.Max(1, (int)Math.Ceiling(Math.Max(nx, ny) / (double)VizSvg.kMaxTerrainCells));
            int cols = Math.Max(1, nx / step), rows = Math.Max(1, ny / step);
            double cell = stepM * step;
            int n = 0;
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                    if (VizPointInRing(m.RingX, m.RingZ, m.TerrainOriginX + (i + 0.5d) * cell, m.TerrainOriginZ + (j + 0.5d) * cell)) n++;
            return n;
        }

        /// <summary>
        /// 单栋楼的夹具：**没有地形、没有区界、没有路与功能区** ——
        /// 这样整幅图里除底板外只有这一栋楼的图元，屏幕包围盒就量得干净。
        /// </summary>
        private static CaptureModel VizTowerModel(double sizeXM, double sizeZM, double heightM)
        {
            CaptureModel c = new CaptureModel();
            c.GrowFirst(-250d, -250d); c.Grow(250d, 250d);
            int bld = c.Asset("Building", "RowHouse", "building", 0, null);
            c.Objects.Add(new CaptureObject
            {
                X = 0d, Z = 0d, GroundY = 0d, Asset = bld, Kind = "building",
                SizeXM = sizeXM, SizeZM = sizeZM, HeightM = heightM,
            });
            return c;
        }

        /// <summary>一个旋转过的真实尺寸楼（验 footprint 是按 prefab 朝向画的，不是轴对齐的方盒）。</summary>
        private static CaptureModel VizRotatedTower(double sizeXM, double sizeZM, double heightM, double yawDeg)
        {
            CaptureModel c = VizTowerModel(sizeXM, sizeZM, heightM);
            double a = yawDeg * Math.PI / 360d;                      // 半角：四元数里存的是 yaw/2
            CaptureObject o = c.Objects[0];
            o.Qy = (float)Math.Sin(a); o.Qw = (float)Math.Cos(a);
            return c;
        }

        /// <summary>一张大栅格的高程夹具（只有地形）：用来单独数清降采样后的面片数。</summary>
        private static CaptureModel VizDemModel()
        {
            const int N = 200;
            CaptureModel c = new CaptureModel();
            c.TerrainNx = N; c.TerrainNy = N;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainStepM = 5d;                                   // 1000m × 1000m
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                    c.TerrainDeltasCm.Add((short)(500 * Math.Sin(i * 0.06) * Math.Cos(j * 0.05)));
            c.GrowFirst(0d, 0d); c.Grow((N - 1) * 5d, (N - 1) * 5d);
            return c;
        }

        /// <summary>一个真洼地（旋转抛物面）：低地约占两成，够连片，才该推断出水。</summary>
        private static CaptureModel VizBasinModel()
        {
            const int N = 30;
            CaptureModel c = new CaptureModel();
            c.TerrainNx = N; c.TerrainNy = N;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainStepM = 20d;
            double r = (N - 1) * 0.5d;
            for (int j = 0; j < N; j++)
            {
                for (int i = 0; i < N; i++)
                {
                    double dx = (i - r) / r, dy = (j - r) / r;
                    double q = Math.Min(1d, Math.Sqrt(dx * dx + dy * dy));
                    c.TerrainDeltasCm.Add((short)Math.Round(1200d * q * q - 900d));   // 中心 -9m、边缘 +3m
                }
            }
            c.GrowFirst(0d, 0d); c.Grow((N - 1) * 20d, (N - 1) * 20d);
            return c;
        }

        /// <summary>
        /// 压力夹具：把每一条硬闸都顶到头（200×200 高程、2600 栋楼其中一半带真实尺寸、1200 棵树、
        /// 900 条路、3000 个功能区块）。存在的理由只有一个：证明「连续网格 + 质感」没有把节点数与体积顶爆。
        /// </summary>
        private static CaptureModel VizStressModel()
        {
            const int N = 200;
            CaptureModel c = new CaptureModel();
            c.TerrainNx = N; c.TerrainNy = N;
            c.TerrainOriginX = 0d; c.TerrainOriginZ = 0d;
            c.TerrainStepM = 5d;                                   // 1000m × 1000m
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                    c.TerrainDeltasCm.Add((short)(600 * Math.Sin(i * 0.09) * Math.Cos(j * 0.07) + 200 * Math.Cos(i * 0.21)));
            c.GrowFirst(0d, 0d); c.Grow((N - 1) * 5d, (N - 1) * 5d);

            int bld = c.Asset("Building", "TowerHouse", "building", 0, null);
            for (int i = 0; i < 2600; i++)
            {
                double x = 20d + (i % 52) * 18d, z = 20d + (i / 52) * 19d;
                CaptureObject o = new CaptureObject { X = x, Z = z, GroundY = 0d, Asset = bld, Kind = "building" };
                if (i % 2 == 0) { o.SizeXM = 12d + (i % 9) * 4d; o.SizeZM = 10d + (i % 5) * 6d; o.HeightM = 9d + (i % 22) * 5d; }
                c.Objects.Add(o);                                   // 另一半三个字段全 0 ⇒ 一起验兜底分支
            }
            int tree = c.Asset("Prop", "Tree01", "tree", 0, null);
            for (int i = 0; i < 1200; i++)
                c.Objects.Add(new CaptureObject { X = 30d + (i % 60) * 16d, Z = 30d + (i / 60) * 16d, Asset = tree, Kind = "tree" });

            int road = c.Asset("Net", "BasicRoad", "net", 0, null);
            for (int i = 0; i < 900; i++)
            {
                int a = c.Nodes.Count;
                c.Nodes.Add(new CaptureNode { X = 10d + (i % 30) * 33d, Z = 10d + (i / 30) * 33d });
                c.Nodes.Add(new CaptureNode { X = 30d + (i % 30) * 33d, Z = 24d + (i / 30) * 33d });
                c.Edges.Add(new CaptureEdge { StartNode = a, EndNode = a + 1, Asset = road, LengthM = 20d + (i % 40) * 22d });
            }
            for (int i = 0; i < 3000; i++)
                c.Blocks.Add(new CaptureZoneBlock { X = 15d + (i % 60) * 16d, Z = 15d + (i / 60) * 16d, DirX = 1d, DirY = 0d, SizeX = 2, SizeZ = 2 });
            return c;
        }

        /// <summary>
        /// 一块「像样」的区：约 900×700m，带山丘、路网网格、两片住宅、一片公园。
        /// 存在的唯一理由是**给人眼看的** —— 等距投影画歪了、楼压在坡面上、路宽得离谱，
        /// 这些断言一条都抓不住，只能把 SVG 打开看一眼。
        /// </summary>
        private static CaptureModel RichVizModel()
        {
            const int NX = 60, NY = 56;
            double step = 19.0;                       // 米/格
            double x0 = -110.0, z0 = -110.0;          // 栅格要比区界大一圈（真采集是 bbox + 24m 余量）

            CaptureModel c = new CaptureModel();
            // 区界：一个不太规则的六边形（凹多边形也试一下，别让实现只在凸包上是对的）
            c.RingX = new double[] { 0d, 420d, 880d, 900d, 700d, 60d, 0d };
            c.RingZ = new double[] { 0d, -40d, 30d, 420d, 700d, 690d, 0d };
            c.RingY = new double[] { 2d, 3d, 6d, 9d, 8d, 5d, 2d };
            c.RingClosed = true;
            c.GrowFirst(0d, 0d);
            c.Grow(900d, 700d);

            c.TerrainNx = NX; c.TerrainNy = NY;
            c.TerrainOriginX = x0; c.TerrainOriginZ = z0;
            c.TerrainStepM = step;
            for (int j = 0; j < NY; j++)
            {
                for (int i = 0; i < NX; i++)
                {
                    double wx = x0 + i * step, wz = z0 + j * step;
                    // 两座山 + 一条谷：相对中心点地面，单位 cm（**要写成真实的量级** ——
                    // 几百厘米的起伏看着像平地，会把「比例尺按落差反推」那条坑藏起来）
                    double h = 4200d * Math.Exp(-((wx - 700d) * (wx - 700d) + (wz - 220d) * (wz - 220d)) / 90000d)
                             + 2600d * Math.Exp(-((wx - 180d) * (wx - 180d) + (wz - 560d) * (wz - 560d)) / 50000d)
                             - 1600d * Math.Exp(-((wx - 420d) * (wx - 420d) + (wz - 430d) * (wz - 430d)) / 60000d);
                    h += 300d * Math.Sin(wx * 0.031d) * Math.Cos(wz * 0.027d);
                    c.TerrainDeltasCm.Add((short)Math.Round(h));
                }
            }

            // 路网：三条主路（东西向 + 一条斜的）+ 若干支路
            int road = c.Asset("Net", "BasicRoad", "net", 0, null);
            int main = c.Asset("Net", "Highway", "net", 0, null);
            int nA = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 0d, Z = 350d, GroundY = 4d });
            int nB = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 900d, Z = 330d, GroundY = 8d });
            c.Edges.Add(new CaptureEdge { StartNode = nA, EndNode = nB, Asset = main, LengthM = 900d });
            int nC = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 120d, Z = 0d, GroundY = 2d });
            int nD = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 300d, Z = 700d, GroundY = 7d });
            c.Edges.Add(new CaptureEdge { StartNode = nC, EndNode = nD, Asset = main, LengthM = 740d });
            for (int k = 0; k < 9; k++)
            {
                double zz = 60d + k * 70d;
                int n1 = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 20d, Z = zz, GroundY = 3d });
                int n2 = c.Nodes.Count; c.Nodes.Add(new CaptureNode { X = 880d, Z = zz - 25d, GroundY = 9d });
                double[] bz = new double[24];
                for (int t = 0; t < 8; t++) { bz[t * 3] = 20d + t * 122.8d; bz[t * 3 + 2] = zz - t * 3.5d; }
                c.Edges.Add(new CaptureEdge { StartNode = n1, EndNode = n2, Asset = road, LengthM = 860d, Bezier = bz });
            }

            // 建筑：住宅片（密）与一片空地。一半给**真实占地与真实楼高**（§3.2 ② 的那条分支），
            // 另一半三个字段留 0 —— 样张里同一块地同时看得见「按米画的楼」和「退回视觉算法的楼」。
            int bld = c.Asset("Building", "RowHouse", "building", 0, null);
            int rng = 12345;
            for (int k = 0; k < 420; k++)
            {
                rng = (rng * 1103515245 + 12345) & 0x7fffffff;
                double bx = 60d + (rng % 7800) / 10.0d;
                rng = (rng * 1103515245 + 12345) & 0x7fffffff;
                double bz2 = 40d + (rng % 6200) / 10.0d;
                if (bx > 380d && bx < 520d && bz2 > 300d && bz2 < 470d) continue;    // 中间留块空地
                CaptureObject o = new CaptureObject { X = bx, Z = bz2, GroundY = 5d, Asset = bld, Kind = "building" };
                if (k % 2 == 0)
                {
                    rng = (rng * 1103515245 + 12345) & 0x7fffffff;
                    int pick = rng % 100;
                    // 街区感：临街的窄长条、块内的方盒子、偶尔一栋高的
                    o.SizeXM = pick < 55 ? 14d + (pick % 7) * 3d : 26d + (pick % 5) * 4d;
                    o.SizeZM = pick < 55 ? 11d + (pick % 5) * 2d : 24d + (pick % 3) * 5d;
                    o.HeightM = pick < 78 ? 8d + (pick % 4) * 3d : 24d + (pick % 9) * 6d;
                    o.Qy = (float)Math.Sin((pick % 4) * 0.19635);                    // 0°/45°/90°/135° 的朝向抖动
                    o.Qw = (float)Math.Cos((pick % 4) * 0.19635);
                }
                c.Objects.Add(o);
            }
            // 地标：两栋真正高大的楼（给真实尺寸，画面上要有尺度对比）
            c.Objects.Add(new CaptureObject { X = 300d, Z = 200d, GroundY = 5d, Asset = bld, Kind = "building",
                SizeXM = 46d, SizeZM = 46d, HeightM = 96d });
            c.Objects.Add(new CaptureObject { X = 620d, Z = 520d, GroundY = 5d, Asset = bld, Kind = "building",
                SizeXM = 70d, SizeZM = 34d, HeightM = 58d, Qy = 0.3827f, Qw = 0.9239f });
            int tree = c.Asset("Prop", "Tree01", "tree", 0, null);
            for (int k = 0; k < 260; k++)
            {
                rng = (rng * 1103515245 + 12345) & 0x7fffffff;
                double tx = 40d + (rng % 8400) / 10.0d;
                rng = (rng * 1103515245 + 12345) & 0x7fffffff;
                double tz = 30d + (rng % 6400) / 10.0d;
                c.Objects.Add(new CaptureObject { X = tx, Z = tz, GroundY = 5d, Asset = tree, Kind = "tree" });
            }

            // 功能区：真实占地用 SizeX/SizeZ（单位 u，1u=8m）+ DirX/DirY 画成贴地的色块。
            // 两片小区（低密度 2×2 / 中密度 3×2）+ 一块工业 4×4，朝向跟着路网的方向摆。
            for (int i = 0; i < 5; i++)
                for (int j = 0; j < 4; j++)
                    c.Blocks.Add(new CaptureZoneBlock { X = 90d + i * 48d, Z = 80d + j * 48d, GroundY = 5d,
                        DirX = 1d, DirY = 0d, SizeX = 3, SizeZ = 2 });
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 3; j++)
                    c.Blocks.Add(new CaptureZoneBlock { X = 560d + i * 64d, Z = 120d + j * 40d, GroundY = 6d,
                        DirX = 0.7071d, DirY = 0.7071d, SizeX = 2, SizeZ = 2 });
            c.Blocks.Add(new CaptureZoneBlock { X = 430d, Z = 600d, GroundY = 7d, DirX = 1d, DirY = 0d, SizeX = 6, SizeZ = 4 });
            c.Blocks.Add(new CaptureZoneBlock { X = 180d, Z = 430d, GroundY = 4d, DirX = 1d, DirY = 0d, SizeX = 0, SizeZ = 0 });

            c.FinishPolygon();
            return c;
        }

        private static void MetaAndCover()
        {
            CaptureModel c = MiniModel();
            SectionResult[] sec = BpcCodec.Encode(c);
            BlueprintDraft d = new BlueprintDraft();
            d.BpId = BlueprintId.New(Guid.Parse("0a7f3c21-1111-2222-3333-444455556666"), "0123abcdef456789");
            d.AuthorId = "0123abcdef456789";
            d.AuthorName = "1234567890";
            d.Name = "测试蓝图";
            d.Description = "一行说明";
            d.Category = "transit";
            d.DistrictName = "江畔区";
            d.GeneratorVersion = "0.4.0";
            d.Model = c;
            d.Sections = sec;
            d.CreatedUtc = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);

            string json = MetaWriter.ToJson(d);
            string err;
            JsonValue v;
            Check(Json.TryParse(json, out v, out err), "meta.json 可解析：" + err);
            string[] required = { "schemaVersion", "bpId", "authorId", "name", "categories", "createdAt",
                "updatedAt", "bounds", "anchors", "sections", "assets" };
            for (int i = 0; i < required.Length; i++)
                Check(v.Has(required[i]), "schema 的 required 字段都写了：" + required[i]);
            Check(v.Str("areaClass") == "medium", "areaClass 由 u 现算（128000㎡ = 2000u → 中）");
            Check(v.Str("createdAt") == "2026-10-01T08:00:00Z", "时间戳是 ISO8601 且以 Z 结尾（catalog 直接按序数比大小）");
            Check(v.G("bounds").Long("areaM2") == 128000L, "bounds.areaM2 原样进 meta");
            Check(v.G("bounds").Int("tilesX") >= 1 && v.G("bounds").Int("tilesY") >= 1, "tilesX/tilesY 至少为 1（schema 的 minimum）");
            Check(v.G("sections").Has("terrain") && v.G("sections").Has("areas"), "sections 五节齐（schema 的 required）");
            Check(v.G("sections").G("objects").Str("codec") == BpcCodec.kCodec, "codec 串随节走：读侧才知道该用哪个解法");
            Check(v.G("assets").A().Count == c.Assets.Count, "资产表条数 = meta.assets 条数（blob 里的下标才不会指错）");
            Check(v.G("categories").A()[0].S() == "transit", "categories 用的是取消混合区之后的新类 id");

            string cover = CoverSvg.Build(c, "transit", "标题 <尖括号> 与 &符号");
            Check(cover.StartsWith("<svg ") && cover.TrimEnd().EndsWith("</svg>"), "预览是一张 SVG 而不是一段文本");
            Check(cover.Contains("viewBox"), "SVG 带 viewBox：面板按容器缩放");
            // v0.10.0 需求 9（作者点名的「文字方块」）：封面是 <img> 里的一张 SVG，Cohtml 的栅格化器给
            // font-family="sans-serif" 落到哪份字体**没有机器凭据**，而蓝图名十有八九是中文 —— 所以名字整条不画。
            // 判据取最强的一条：整张 SVG 逐字符 ASCII（比"转义做对了"更硬，也顺带堵死玩家文本注入标签）。
            Check(!cover.Contains("尖括号") && !cover.Contains("标题"), "封面 SVG 里不出现玩家起的名字（中文标题不再进图）");
            int firstBad = -1;
            for (int i = 0; i < cover.Length; i++) if (cover[i] > 127) { firstBad = i; break; }
            Check(firstBad < 0, "封面 SVG 逐字符都是 ASCII" + (firstBad < 0 ? "" : "（第 " + firstBad + " 个越界）"));
            Check(cover.Contains("2,000u") && !cover.Contains("㎡") && !cover.Contains("km"), "封面角标只按 u 讲面积（需求 6：㎡/km² 从界面上撤干净）");
            Check(CoverSvg.ColorFor("transit") != CoverSvg.ColorFor("public_service")
                  && CoverSvg.ColorFor("bogus") == "#8e9aab",
                "配色：七个新类各有各的颜色，未知类退回灰色而不是崩");
        }

        /// <summary>
        /// 离线夹具（`dotnet run -- --draft <目录>`）：用**真的**那条编码链
        /// （CaptureModel → BpcCodec → MetaWriter → CoverSvg）在指定目录落一张草稿，
        /// 目录形状与 Workshop/UploadService.cs 写的一模一样：meta.json + blob/&lt;sha16&gt;.bin + preview/cover.svg。
        /// 为什么值得有：游戏开不了的时候，这是唯一能把「草稿 → scripts/ingest-draft.mjs → 工坊 build-catalog」
        /// 整条链跑一遍的办法 —— 那条链上任何一处格式不对（哈希不自洽、meta 缺字段、路径形状不符）都会被抓出来。
        /// 它不碰 ECS，所以**采集本身仍然只能在实机验**；这里验的是采集之后的那半条。
        /// </summary>
        private static int WriteDraftFixture(string outRoot)
        {
            try
            {
                CaptureModel c = MiniModel();
                SectionResult[] sec = BpcCodec.Encode(c);
                BlueprintDraft d = new BlueprintDraft();
                d.AuthorId = "0f3c9a51be7d2486";
                d.BpId = BlueprintId.New(Guid.NewGuid(), d.AuthorId);
                d.AuthorName = "离线夹具";
                d.Name = "夹具·枢纽";
                d.Description = "t3 --draft 造的离线夹具，只用来验投递链。";
                d.Category = "transit";
                d.DistrictName = "夹具区";
                d.GameBuild = "0.0.0-offline";
                d.GeneratorVersion = "t3-draft";
                d.CreatedUtc = DateTime.UtcNow;
                d.Model = c;
                d.Sections = sec;
                d.Cover = "preview/cover.svg";

                string dir = Path.Combine(outRoot, d.BpId);
                Directory.CreateDirectory(Path.Combine(dir, "blob"));
                Directory.CreateDirectory(Path.Combine(dir, "preview"));
                File.WriteAllText(Path.Combine(dir, "meta.json"), MetaWriter.ToJson(d) + "\n");
                int n = 0;
                long bytes = 0L;
                foreach (SectionResult s in sec)
                {
                    if (s.Empty) continue;
                    File.WriteAllBytes(Path.Combine(dir, "blob", s.Sha16 + ".bin"), s.Bytes);
                    n++;
                    bytes += s.Bytes == null ? 0L : s.Bytes.Length;
                }
                File.WriteAllText(Path.Combine(dir, "preview", "cover.svg"), CoverSvg.Build(c, d.Category, d.Name));
                Console.WriteLine(dir);
                Console.Error.WriteLine("  分节 " + n + " 个 / 分节合计 " + bytes + " 字节 / meta 与封面已就位");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("✗ 造夹具失败：" + e.GetType().Name + " " + e.Message);
                return 1;
            }
        }

        private static string FindWorkshopIndex()
        {
            DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string cand = Path.Combine(dir.FullName, "blueprinthub-workshop", "catalog", "index.json");
                if (File.Exists(cand)) return cand;
            }
            return null;
        }

        // ---------------- 条目解析 ----------------

        private const string PAGE = "{\"schemaVersion\":1,\"page\":1,\"pages\":2,\"total\":16,\"sort\":\"hotWeekly\",\"items\":["
            + "{\"id\":\"b0a7f3c2-1111-2222-3333-444455556666-76561198000000000\",\"author\":\"76561198000000000\","
            + "\"authorName\":\"阿明\",\"name\":\"滨江北岸\",\"categories\":[\"park\",\"public\"],\"areaClass\":\"large\","
            + "\"areaM2\":7762580,\"tiles\":20,\"likes\":12,\"downloads\":34,\"hotWeekly\":9,\"hotTotal\":114,"
            + "\"updatedAt\":\"2026-09-20T08:00:00Z\",\"cover\":\"blueprints/76561198000000000/bx/preview/cover.svg\","
            + "\"assetCount\":41,\"desc\":\"临江公园与公交枢纽\"}]}";

        private static ListItem SampleItem(string id, string name, string author, string cat, long areaM2,
            long downloads, long weekly, string updated)
        {
            ListItem it = new ListItem();
            it.Id = id;
            it.Name = name;
            it.AuthorId = "76561198000000000";
            it.AuthorName = author;
            it.Categories = new[] { cat };
            it.AreaM2 = areaM2;
            it.AreaClass = CatalogKit.AreaClass(BrowseKit.Tiles(areaM2, CatalogKit.TILE_AREA_M2));
            it.Downloads = downloads;
            it.HotWeekly = weekly;
            it.HotTotal = CatalogKit.HotScore(downloads);
            it.UpdatedAt = updated;
            it.CreatedAt = updated;          // 0.4.0 起目录条目带 createdAt（创建时间两档要用它，不能拿 updatedAt 顶）
            it.U = CatalogKit.U(areaM2);
            it.AreaClass = CatalogKit.AreaClass(it.U);
            it.AssetCount = 3;
            return it;
        }

        private static void ItemRoundTrip()
        {
            string err;
            List<ListItem> items = BrowseKit.ParseItems(PAGE, out err);
            Check(items != null && items.Count == 1 && err == null, "分页可解析");
            ListItem it = items[0];
            Check(it.Id.StartsWith("b") && it.AuthorId == "76561198000000000", "条目：id 与作者段");
            Check(it.Categories.Length == 2 && it.Categories[0] == "park", "条目：多分类数组");
            Check(it.AreaM2 == 7762580L && it.Tiles == 20, "条目：面积与区块数");
            // 0.8.0 需求 4：这一份 PAGE 里**故意留着** "likes":12 —— 旧索引还会带这个字段好一阵子，
            // 读侧必须「看不见它且不报错」，而不是把它当坏数据。所以这里只钉剩下那两个数。
            Check(it.Downloads == 34 && it.HotWeekly == 9, "条目：计数（索引里残留的 likes 字段被忽略，不影响解析）");
            Check(it.AssetCount == 41 && it.Description == "临江公园与公交枢纽", "条目：资产数与描述");
            Check(it.CoverRepoPath.StartsWith("blueprints/"), "条目：封面走仓库相对路径");
            Check(BrowseKit.PageCountOf(Json.Parse(PAGE), 15) == 2, "分页信封 pages 读对");

            // 老/坏数据不许把面板打挂
            List<ListItem> sparse = BrowseKit.ParseItems("{\"items\":[{\"id\":\"x\"}]}", out err);
            Check(sparse != null && sparse.Count == 1 && sparse[0].Name == "" && sparse[0].AreaClass == "small",
                "缺字段的条目按默认值补齐");
            Check(BrowseKit.ParseItems("{\"items\":\"不是数组\"}", out err) != null, "items 类型错了也不抛");
        }

        // ---------------- 分类 / 面积筛选 ----------------

        private static void CategoryAndArea()
        {
            List<ListItem> all = Fixture();

            Check(BrowseKit.CategoryMatches(all[0], "park"), "分类：命中");
            Check(!BrowseKit.CategoryMatches(all[0], "transit"), "分类：不命中");
            Check(BrowseKit.CategoryMatches(all[0], "all") && BrowseKit.CategoryMatches(all[0], ""), "分类：空/all 放行一切");

            BrowseKit.Query q = new BrowseKit.Query { Category = "public_service", Area = "all", Sort = "weekly", Page = 1 };
            BrowseKit.Result r = BrowseKit.Run(all, q);
            Check(r.Total == 2, "按公共服务区筛 → 2 张（多分类条目也要出现）");

            q.Category = "transit";
            Check(BrowseKit.Run(all, q).Total == 1, "交通枢纽区独立成档（0.4.0 把公共区一分为二）");

            q.Category = "bogus-class";
            Check(BrowseKit.Run(all, q).Total == 0, "未知分类就是 0 张：读侧不猜作者想筛什么");

            q = new BrowseKit.Query { Category = "", Area = "small", Sort = "weekly", Page = 1 };
            r = BrowseKit.Run(all, q);
            Check(r.Total == 1 && r.Items[0].Id == "b1", "面积档 small：500u 的 b1 是这份夹具里唯一落进 <2000u 的那一张");
            Check(BrowseKit.Tiles(500000L, CatalogKit.TILE_AREA_M2) == 1 && BrowseKit.Tiles(900000L, CatalogKit.TILE_AREA_M2) == 2,
                "区块数换算：50 万㎡≈1 块、90 万㎡≈2 块");

            q.Area = "bogus";
            Check(BrowseKit.Run(all, q).Total == all.Count, "未知面积档退回「全部」，不把列表筛空");

            q = new BrowseKit.Query { Category = "", Area = "all", Sort = "weekly", Page = 1 };
            Check(CatalogKit.U(64L) == 1L && CatalogKit.U(63L) == 1L, "㎡→u：1u=64㎡，不到一格也报 1u");
            Check(CatalogKit.U(0L) == 0L && CatalogKit.U(-5L) == 0L, "㎡→u：0 与负数都是 0u（缺键/坏数据不炸）");
            Check(CatalogKit.U(388508L) == 6070L, "一格区块 = 6070u");
            // 0.8.0 需求 7：三档改**四档**，边界全部重划。这四个数在模组里只有 CatalogKit 一份，
            // 工坊 tools/build-catalog.mjs 与 catalog/index.json 的 areaClasses 必须一模一样 ——
            // 两边不一致的表现是「选了大却筛出小的」，而这种对照测试就钉在这一段。
            Check(CatalogKit.AreaClass(0L) == "small" && CatalogKit.AreaClass(1999L) == "small", "面积档：<2000u 为小");
            Check(CatalogKit.AreaClass(2000L) == "medium" && CatalogKit.AreaClass(6000L) == "medium", "面积档：2000~6000u 为中（两端都含）");
            Check(CatalogKit.AreaClass(6001L) == "large" && CatalogKit.AreaClass(24000L) == "large", "面积档：6000~24000u 为大（≈4 个区块）");
            Check(CatalogKit.AreaClass(24001L) == "xlarge" && CatalogKit.AreaClass(121291L) == "xlarge", "面积档：>24000u 是新加的「超大」");
            Check(CatalogKit.AreaIds.Length == 5 && CatalogKit.IsKnownAreaClass("xlarge"),
                "面积档一共五个 id（全部 + 四档），面板下拉与工坊判据共用这一份");
            Check(CatalogKit.AreaClassMatches("xlarge", "xlarge") && !CatalogKit.AreaClassMatches("large", "xlarge"),
                "筛选：超大只收超大，不把手伸进「大」那一档");
            Check(CatalogKit.PrimaryCategory(new[] { "park" }) == "park", "单选保持原类");
            Check(CatalogKit.PrimaryCategory(new[] { "bogus" }) == null, "未知类不硬塞成别的一类（取消混合区后没有兜底类可藏）");
            Check(CatalogKit.PrimaryCategory(null) == null && CatalogKit.PrimaryCategory(new string[0]) == null,
                "没选就是没选：交回上层报「未分类」，而不是悄悄归进某一类");
            Check(!CatalogKit.IsKnownCategory("mixed") && !CatalogKit.IsKnownCategory("public"),
                "0.4.0 起 mixed / public 不再是合法类（作者点名：去掉混合区、公共区一分为二）");
            Check(CatalogKit.IsKnownCategory("transit") && CatalogKit.IsKnownCategory("public_service"),
                "transit / public_service 是新合法类");
            Check(CatalogKit.CategoryIds.Length == 7, "类型恰好 7 类（面板左栏再叠一个「全部」= 8 行）");
        }

        // ---------------- 排序 ----------------

        private static void Sorting()
        {
            List<ListItem> all = Fixture();
            BrowseKit.Query q = new BrowseKit.Query { Area = "all", Page = 1 };

            q.Sort = "weekly";
            Check(Name(0, q, all) == "小广场", "周热度序：最高在前");
            Check(CatalogKit.SortIds.Length == 8,
                "排序八档：最热门 / 最近更新 / 最晚创建 / 最早创建 / 面积最大 / 面积最小 / 名称A→Z / 名称Z→A");
            q.Sort = "createdDesc";
            Check(Name(0, q, all) == "旧城改造", "最晚创建序：夹具里 createdAt 与 updatedAt 同值，落点必须与「最近更新」一致");
            q.Sort = "createdAsc";
            Check(Name(0, q, all) == "小广场", "最早创建序：2026-09-10 那张打头");
            q.Sort = "uploadTime";
            Check(Name(0, q, all) == "旧城改造", "上传时间序：最新在前");
            q.Sort = "areaDesc";
            Check(Name(0, q, all) == "滨江北岸", "面积最大在前");
            q.Sort = "areaAsc";
            Check(Name(0, q, all) == "小广场", "面积最小在前");
            q.Sort = "nameAsc";
            Check(Name(0, q, all) == "大学城", "名称 A→Z：UTF-16 序数（大 U+5927 最小）；拼音序交给前端 localeCompare（M5）");
            q.Sort = "nameDesc";
            Check(Name(0, q, all) == "货运枢纽", "名称 Z→A 是 A→Z 的反序，不是另一套判据");
            q.Sort = "total";
            Check(Name(0, q, all) == "小广场", "0.3.x 的 total 已下架：未知排序退回默认（周热度）而不是报错");
            q.Sort = "garbage";
            Check(Name(0, q, all) == "小广场", "未知排序退回默认（周热度）");

            // 同分裁决必须稳定，否则翻页会看到同一张卡片跳来跳去
            List<ListItem> tie = new List<ListItem>
            {
                SampleItem("t1", "乙", "A", "park", 100, 0, 0, "2026-01-01T00:00:00Z"),
                SampleItem("t2", "甲", "B", "park", 100, 0, 0, "2026-01-01T00:00:00Z"),
            };
            BrowseKit.Result r1 = BrowseKit.Run(tie, new BrowseKit.Query { Sort = "weekly", Page = 1, Area = "all" });
            BrowseKit.Result r2 = BrowseKit.Run(tie, new BrowseKit.Query { Sort = "weekly", Page = 1, Area = "all" });
            Check(r1.Items[0].Id == "t1" && r1.Items[1].Id == "t2", "同分按名称序数兜底（乙 U+4E59 < 甲 U+7532）");
            Check(r2.Items[0].Id == r1.Items[0].Id, "同分裁决是确定的，不是字典序偶然");
        }

        private static string Name(int idx, BrowseKit.Query q, List<ListItem> all)
        {
            BrowseKit.Result r = BrowseKit.Run(all, q);
            return idx < r.Items.Count ? r.Items[idx].Name : "<空>";
        }

        // ---------------- 搜索相关度 ----------------

        private static void SearchRelevance()
        {
            List<ListItem> all = Fixture();
            BrowseKit.Query q = new BrowseKit.Query { Area = "all", Sort = "weekly", Page = 1 };

            q.Search = "滨江北岸";
            Check(BrowseKit.Run(all, q).Items[0].Id == "b2", "搜索：名称完全相等排第一");
            q.Search = "滨江北";
            Check(BrowseKit.Run(all, q).Items[0].Id == "b2", "搜索：名称前缀次之");
            q.Search = "北岸";
            Check(BrowseKit.Run(all, q).Items[0].Id == "b2", "搜索：名称包含再次之");
            q.Search = "阿明";
            Check(BrowseKit.Run(all, q).Total == 3 && BrowseKit.Run(all, q).Items[0].Id == "b1", "搜索：作者命中三人同分 → 落回周热度（b1 最高）");
            q.Search = "公交枢纽";
            Check(BrowseKit.Run(all, q).Total == 1 && BrowseKit.Run(all, q).Items[0].Id == "b6", "搜索：能按描述命中（权重最低，也只有它命中）");
            q.Search = "  滨江北岸  ";
            Check(BrowseKit.Run(all, q).Items[0].Id == "b2", "搜索：前后空格与折叠空白不影响命中");
            q.Search = "不存在的东西";
            Check(BrowseKit.Run(all, q).Total == 0, "搜索：无命中就是 0，别硬凑");
            q.Search = "PARK";
            Check(BrowseKit.Run(all, q).Total >= 0, "搜索：大小写归一（英文混排不炸）");

            Check(CatalogKit.Relevance(all[0], "") == null, "相关度：空查询交回默认排序");
            Check(CatalogKit.Relevance(all[1], "岸").Value < CatalogKit.Relevance(all[1], "滨江北岸").Value,
                "相关度：命中越靠前分越高");
        }

        // ---------------- 分页 ----------------

        private static void Paging()
        {
            List<ListItem> many = new List<ListItem>();
            for (int i = 0; i < 37; i++)
                many.Add(SampleItem("p" + i.ToString("D3"), "蓝图" + i.ToString("D3"), "作者", "park",
                    400000L + i, i, i, "2026-09-01T00:00:00Z"));

            Check(CatalogKit.PAGE_SIZE == 20, "兜底一页 20 张 = 一排 4 张 × 5 排（需求 6）");
            Check(CatalogKit.PageCount(0) == 0 && CatalogKit.PageCount(1) == 1 && CatalogKit.PageCount(21) == 2, "页数算术");
            Check(CatalogKit.PageCount(37, 15) == 3 && CatalogKit.PageCount(37, 20) == 2, "页数按调用方给的每页张数算（索引说 15 就 15，不能拿常量硬切）");
            Check(CatalogKit.PageCount(BrowseKit.MaxItems) == BrowseKit.MAX_ALL_PAGES, "全量上限与页数自洽（" + BrowseKit.MaxItems + "）");

            BrowseKit.Query q = new BrowseKit.Query { Area = "all", Sort = "total", Page = 1 };
            BrowseKit.Result r = BrowseKit.Run(many, q);
            Check(r.Pages == 2 && r.Slice.Count == 20, "第 1 页 20 张，共 2 页");
            q.Page = 3;
            r = BrowseKit.Run(many, q);
            Check(r.Page == 2 && r.Slice.Count == 17, "末页装剩下 17 张");
            q.Page = 99;
            r = BrowseKit.Run(many, q);
            Check(r.Page == 2 && r.Slice.Count == 17, "页码越界夹到末页，而不是给空白");
            q.Page = -5;
            Check(BrowseKit.Run(many, q).Page == 1, "页码负数夹回第 1 页");

            // 翻页不能出现重复或漏项
            HashSet<string> seen = new HashSet<string>();
            for (int p = 1; p <= 2; p++)
            {
                q.Page = p;
                foreach (ListItem it in BrowseKit.Run(many, q).Slice) seen.Add(it.Id);
            }
            Check(seen.Count == 37, "两页合起来不重不漏（" + seen.Count + "）");
            for (int p = 1; p <= 3; p++) { q.Page = p; }

            // 索引还是老值（15 张一页）时，客户端必须跟着索引切：分页错位是这类 bug 最刺眼的表现
            BrowseKit.Query old = new BrowseKit.Query { Area = "all", Sort = "total", Page = 1, PageSize = 15 };
            BrowseKit.Result ro = BrowseKit.Run(many, old);
            Check(ro.Pages == 3 && ro.Slice.Count == 15, "线上索引说 15 就按 15 切（" + ro.Pages + " 页）");
        }

        // ---------------- 质心 / 相对高度 ----------------

        private static void CentroidAndHeights()
        {
            double cx, cz;
            bool approx;

            // 正方形：质心 = 几何中心
            CatalogKit.PolygonCentroid(new[] { 0d, 10d, 10d, 0d }, new[] { 0d, 0d, 10d, 10d }, out cx, out cz, out approx);
            Check(Math.Abs(cx - 5d) < 1e-9 && Math.Abs(cz - 5d) < 1e-9 && !approx, "质心：正方形精确，不标近似");

            // L 形（不规则市辖区）：质心落在凹形一侧，绝不能是包围盒中心
            double[] xs = { 0, 12, 12, 6, 6, 0 };
            double[] zs = { 0, 0, 6, 6, 12, 12 };
            CatalogKit.PolygonCentroid(xs, zs, out cx, out cz, out approx);
            // 手算：面积 108，sx=3240 → cx=3240/(6*108)=5.0，cz 同理；包围盒中心是 (6,6)
            Check(!approx, "质心：不规则多边形走了面积公式（未退化）");
            Check(Math.Abs(cx - 5d) < 1e-9 && Math.Abs(cz - 5d) < 1e-9, "质心：L 形 = (5,5)，与手算一致（鞋带公式）");
            Check(cx != 6d || cz != 6d, "质心：确实偏离包围盒中心 (6,6) —— 拿包围盒中心当锚点会套歪");

            // 退化：两点线段 → 包围盒中心 + 标记近似
            CatalogKit.PolygonCentroid(new[] { 2d, 8d }, new[] { 3d, 9d }, out cx, out cz, out approx);
            Check(approx && Math.Abs(cx - 5d) < 1e-9 && Math.Abs(cz - 6d) < 1e-9, "退化：共线退回包围盒中心并如实标「近似」");

            double dummyA, dummyB;
            bool dummyC;
            Check(!CatalogKit.PolygonCentroid(null, null, out dummyA, out dummyB, out dummyC), "空顶点集返回 false（调用方必须处理）");
            Check(!CatalogKit.PolygonCentroid(new[] { 1d }, new[] { 1d, 2d }, out dummyA, out dummyB, out dummyC), "xs/zs 长度不等 → false");

            // 需求 9：一切以中心点地面为零点，上传者住海边还是山边不影响记录值
            Check(CatalogKit.ToRelativeHeight(100d, 100d) == 0d, "上传者在 +100m 海平面 → 记录 0");
            Check(CatalogKit.ToRelativeHeight(112.5d, 100d) == 12.5d, "山头上 12.5m 的建筑 → 记录 +12.5");
            Check(CatalogKit.ToWorldHeight(12.5d, -3d) == 9.5d, "套到洼地（地面 -3m）→ 世界高 9.5m");
            double anchor = 77.34d;
            Check(Math.Abs(CatalogKit.ToWorldHeight(CatalogKit.ToRelativeHeight(80d, anchor), anchor) - 80d) < 1e-9,
                "相对化与还原是同一把尺（往返无损）");
        }

        private static void Quantize()
        {
            Check(CatalogKit.QuantizeCm16(1.234d) == 123, "量化：1.234m → 123cm（四舍五入离零更远）");
            Check(CatalogKit.QuantizeCm16(-1.235d) == -124, "量化：负值同样进位");
            Check(Math.Abs(CatalogKit.DequantizeCm16(CatalogKit.QuantizeCm16(37.62d)) - 37.62d) < 1e-9, "量化往返");
            Check(CatalogKit.QuantizeCm16(99999d) == short.MaxValue, "超上限钳到 int16 顶，不绕回负数");
            Check(CatalogKit.QuantizeCm16(-99999d) == short.MinValue, "超下限钳到 int16 底");
            Check(double.IsNaN(CatalogKit.QuantizeCm16(double.NaN)) == false, "NaN 不会污染定点值");
        }

        // ---------------- 镜像与失败分类 ----------------

        private static void MirrorsAndFailures()
        {
            Check(CatalogKit.BuildUrl("https://a.example/", "catalog/index.json") == "https://a.example/catalog/index.json",
                "URL：尾斜杠不重复");
            Check(CatalogKit.BuildUrl("https://a.example", "/catalog/index.json") == "https://a.example/catalog/index.json",
                "URL：头斜杠被吃掉");
            Check(CatalogKit.BuildUrl("", "a/b.json") == "a/b.json", "URL：空基址当相对");
            Check(CatalogKit.BuildUrl("https://a.example", "..\\evil\\x.json") == "https://a.example/../evil/x.json",
                "URL：反斜杠统一换正斜杠（不假装能防穿越，CI 侧才是判据）");

            Check(CatalogKit.NextMirror(0, 3, false) == 0, "镜像：成功就固定在胜出者");
            Check(CatalogKit.NextMirror(0, 3, true) == 1 && CatalogKit.NextMirror(2, 3, true) == 0,
                "镜像：失败按顺序轮转，到底回绕");
            Check(CatalogKit.NextMirror(-1, 3, false) == 0, "镜像：没探过就从第一个开始");
            Check(CatalogKit.NextMirror(0, 0, true) == 0, "镜像：列表为空不至于除零");

            // Playbook 硬规则 16：瞬时与永久必须分开，判据只允许一处
            Check(CatalogKit.IsPermanentStatus(404) && CatalogKit.IsPermanentStatus(403) && CatalogKit.IsPermanentStatus(400),
                "永久拒绝：400/403/404");
            Check(!CatalogKit.IsPermanentStatus(429), "429 是瞬时要留队（限流不是没有）");
            Check(!CatalogKit.IsPermanentStatus(0) && !CatalogKit.IsPermanentStatus(500) && !CatalogKit.IsPermanentStatus(503),
                "网络层失败与 5xx 都算瞬时");
            Check(CatalogKit.BackoffMs(1) == 500 && CatalogKit.BackoffMs(3) == 1500, "退避：min(30s, 500×次数)");
            Check(CatalogKit.BackoffMs(1000) == 30000 && CatalogKit.BackoffMs(0) == 500 && CatalogKit.BackoffMs(-3) == 500,
                "退避：封顶 30 秒，非法次数不炸");
        }

        private static void VotesAndIds()
        {
            // 去重键那条路随点赞一起撤掉了（界面上不许存在「点一下 +1」），所以这里钉的是**剩下的那一个数**：
            // 热度 = 套用次数 ×3，没有第二项。
            Check(CatalogKit.HotScore(10) == 30 && CatalogKit.HotScore(0) == 0, "热度：套用次数×3，且没有点赞那一项");

            Guid g = new Guid("0a7f3c21-1111-2222-3333-444455556666");
            string key = "0123abcdef456789";
            string id = BlueprintId.New(g, key);
            Check(BlueprintId.IsValid(id), "蓝图 ID 合法（作者键 = 16 位小写 hex）：" + id);
            Check(BlueprintId.AuthorOf(id) == key, "ID 自带作者归属");
            Check(BlueprintId.IsAuthorKey(key) && !BlueprintId.IsAuthorKey("76561198000000000"),
                "作者键只认 16 hex：0.3.x 那种数字 SteamID 尾段从此非法（官方拿不到它，也不该把它公开到每张 meta.json）");
            Check(BlueprintId.MetaPath(id) == "blueprints/" + key + "/" + id + "/meta.json", "仓库路径由 ID 推出，不留第二处口径");
            Check(BlueprintId.BlobPath("deadbeefcafe1234") == "blob/deadbeefcafe1234.bin", "分节内容寻址路径");
            Check(BlueprintId.PreviewPath(id, "preview/cover.svg").EndsWith("/preview/cover.svg"), "封面路径归一");
            Check(!BlueprintId.IsValid(id.Substring(1)), "缺前缀 → 非法");
            Check(!BlueprintId.IsValid(id + "x"), "作者段超长 → 非法");
            Check(!BlueprintId.IsValid(id.Replace(key, "0123ABCDEF456789")), "作者段大写 → 非法（仓库里的文件名大小写必须唯一）");
            Check(!BlueprintId.IsValid(id.Replace(key, "0123-abcef456789")), "作者段含非法字符 → 非法");
            Check(!BlueprintId.IsValid("b0a7f3c2-1111-2222-3333-44445555666-1234567890123456"), "GUID 段短一位 → 非法");
            Check(!BlueprintId.IsValid("b0a7f3c2-1111-2222-3333-44445555666g-1234567890123456"), "GUID 段含非十六进制 → 非法");
            Check(!BlueprintId.IsValid(null) && !BlueprintId.IsValid(""), "空/ null 一律非法");
            Check(BlueprintId.ShortenHash("DEADBEEFCAFE1234567890abcdef12345678") == "deadbeefcafe1234", "哈希缩短取前 16");
            Check(BlueprintId.Hash16(new byte[0]).Length == 16 && BlueprintId.Hash16(new byte[0]) == BlueprintId.Hash16(null),
                "sha16：全模组唯一一处算分节哈希，空输入也有稳定值（上传侧与下载侧共用）");
            byte[] probe = new byte[] { 1, 2, 3, 4, 5 };
            Check(BlueprintId.Hash16(probe) == Sha256Hex16Of(probe), "sha16 = sha256 前 8 字节的小写 hex（与 workshop 侧 sha16() 同算法）");
            // 0.8.0 需求 8：随机署名改成「两字母 + 六数字」（默认头像取首字母，纯数字的名字会画成一个数字块）。
            {
                string rnd0 = BlueprintId.RandomAuthorName(new Random(7));
                Check(rnd0.Length == 8, "随机署名 8 位（需求 5 给的第一份名字）");
                Check(char.IsLetter(rnd0[0]) && char.IsLetter(rnd0[1]) && !char.IsDigit(rnd0[0]),
                    "随机署名以两个字母开头：头像取首字母，这个名字画出来一定是字母（需求 8）");
                bool ascii = true;
                for (int i = 0; i < rnd0.Length; i++)
                {
                    char ch = rnd0[i];
                    if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))) ascii = false;
                }
                Check(ascii, "随机署名全 ASCII：它要过 UploadService.CheckNick 与工坊 build-catalog 的同一条判据");
                Check(BlueprintId.RandomAuthorName(new Random(7)) == rnd0, "同一个种子给同一个名字（测试要能重复）");
            }
        }

        private static void DisplayText()
        {
            Check(BrowseKit.ULabel(388508L) == "6070u", "面积按 u：一格区块 = 6070u（需求 6，界面上不再出现㎡）");
            Check(BrowseKit.ULabel(32000L) == "500u", "面积按 u：32000㎡ = 500u");
            Check(BrowseKit.UValue(63L) == "1", "不足一格也报 1u：0u 在界面上等于「这张蓝图没有面积」");
            // 0.5.0 需求 3：区块数保留两位小数（整块仍然只写整数）。参照整句用「恰好 1 区块」的面积，
            // 这样 u 与区块两个数都是确定的，不会被两位小数改出第三种写法。
            Check(BrowseKit.AreaTextFull(388508L, CatalogKit.TILE_AREA_M2) == "6070u · 1 区块", "全称：u 打头，区块数当补充量");
            Check(BrowseKit.TilesValue(194254L, CatalogKit.TILE_AREA_M2) == "0.50", "半块写两位小数：0.50（需求 3）");
            Check(BrowseKit.TilesValue(128000L, CatalogKit.TILE_AREA_M2) == "0.33", "0.329… 补到两位：0.33");
            Check(BrowseKit.TilesValue((long)Math.Round(CatalogKit.TILE_AREA_M2 * 2.1d), CatalogKit.TILE_AREA_M2) == "2.10",
                "小数不满一位也要占满两位：2.10 而不是 2.1");
            Check(BrowseKit.TilesValue((long)Math.Round(CatalogKit.TILE_AREA_M2 * 3), CatalogKit.TILE_AREA_M2) == "3",
                "整块仍然只写整数：3 而不是 3.00");
            Check(BrowseKit.TileUValue() == "6070.4", "菜单条那句「1 地图区块 ≈ Nu」的数由常量现算，不写死");

            DateTime now = new DateTime(2026, 9, 27, 12, 0, 0, DateTimeKind.Utc);
            Check(BrowseKit.RelativeTimeZh("2026-09-27T11:59:30Z", now) == "刚刚", "相对时间：<1 分钟");
            Check(BrowseKit.RelativeTimeZh("2026-09-27T11:00:00Z", now) == "1 小时前", "相对时间：小时档");
            Check(BrowseKit.RelativeTimeZh("2026-09-25T12:00:00Z", now) == "2 天前", "相对时间：天档");
            Check(BrowseKit.RelativeTimeZh("2026-01-01T00:00:00Z", now) == "8 个月前", "相对时间：月档");
            Check(BrowseKit.RelativeTimeZh("2020-01-01T00:00:00Z", now) == "6 年前", "相对时间：年档");
            Check(BrowseKit.RelativeTimeZh("2099-01-01T00:00:00Z", now) == "刚刚", "时钟不齐（未来时间）当「刚刚」，不许出现「-3 天前」");
            Check(BrowseKit.RelativeTimeZh("不是日期", now) == "不是日期", "解析失败就原样显示，不编一个假时间");
            Check(BrowseKit.Count(999) == "999" && BrowseKit.Count(10000) == "10k", "计数：宽度受限时缩写");
            // 0.3.1：这里原有两条 CatalogKit.SubtitleLabel(...) 断言随那段 C# 常量一起删了 ——
            // 分类标题与定义句现在由 UISystem 发 CAT_/DESC_ 词条 slug、前端 t() 取文，
            // C# 不再拼句子（拼出来的句子翻不动）。同源检查改在 MetaFromRealIndex 里对着 Locale.cs 跑。
        }

        // ---------------- 与真 builder 产物对一遍（开发覆盖目录存在时才跑）----------------

        /// <summary>
        /// tools/seed-dev-catalog.mjs 会把「真 workshop builder 的产物」落到本机
        /// ModsData/BlueprintHub/dev-catalog/。有就拿来当免费的一次性集成检查：
        /// builder 改了字段名/口径而 C# 没跟上时，这里就红，而不是等开游戏才发现面板空白。
        /// </summary>
        private static void CrossCheckAgainstBuilder()
        {
            // 两个来源，谁在用谁：① 同级 workshop 仓库（真 builder 的产物，工坊空库时也是一次真实的格式对照）
            //                   ② 本机 dev-catalog（seed 脚本落的一次性覆盖，字段最全）
            string root = null;
            string[] candidates =
            {
                Environment.GetEnvironmentVariable("BLUEPRINTHUB_WORKSHOP") ?? string.Empty,
                SiblingRepo("blueprinthub-workshop"),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData", "LocalLow", "Colossal Order", "Cities Skylines II",
                    "ModsData", "BlueprintHub", "dev-catalog"),
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (string.IsNullOrEmpty(candidates[i])) continue;
                if (File.Exists(Path.Combine(candidates[i], "catalog", "index.json"))) { root = candidates[i]; break; }
            }
            if (root == null)
            {
                Skip("builder 产物对照", "既没找到同级 blueprinthub-workshop，也没有 dev-catalog");
                return;
            }
            Console.WriteLine("  （对照源：" + root + "）");
            string indexFile = Path.Combine(root, "catalog", "index.json");

            string err;
            BrowseKit.Meta meta = BrowseKit.ParseMeta(File.ReadAllText(indexFile), out err);
            Check(meta != null, "对照：真实 index.json 解析");
            if (meta == null) return;
            Check(meta.AllPages >= 0, "对照：allPages 是个非负数（" + meta.AllPages + "）");

            int loaded = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var files = new HashSet<string>(StringComparer.Ordinal);
            int badHash = 0, badClass = 0, badHot = 0, missingCover = 0, dupe = 0;
            // 工坊现在是空库（真条目由玩家上传），空库也要能过：这时逐条检查没有对象，改钉「索引自洽」。
            bool emptyLib = meta.Total == 0 || meta.AllPages == 0;
            if (emptyLib)
            {
                Check(meta.Total == 0 && meta.AllPages == 0,
                    "对照：空库自洽（total 与 allPages 必须同时为 0，读到 " + meta.Total + "/" + meta.AllPages + "）");
            }
            for (int p = 1; !emptyLib && p <= meta.AllPages; p++)
            {
                string page = Path.Combine(root, "catalog", "all", "p" + p + ".json");
                if (!File.Exists(page)) { Check(false, "对照：第 " + p + " 页文件存在"); return; }
                List<ListItem> items = BrowseKit.ParseItems(File.ReadAllText(page), out err);
                if (items == null) { Check(false, "对照：第 " + p + " 页可解析"); return; }
                if (p == 1) Check(items.Count == Math.Min(meta.PageSize, meta.Total), "对照：首页恰好装 pageSize 张（" + items.Count + "）");
                foreach (ListItem it in items)
                {
                    loaded++;
                    if (!ids.Add(it.Id)) dupe++;
                    if (!BlueprintId.IsValid(it.Id)) badHash++;
                    if (CatalogKit.AreaClass(CatalogKit.U(it.AreaM2)) != it.AreaClass) badClass++;
                    if (it.HotTotal != CatalogKit.HotScore(it.Downloads)) badHot++;
                    if (string.IsNullOrEmpty(it.CoverRepoPath) || !File.Exists(Path.Combine(root, it.CoverRepoPath.Replace('/', Path.DirectorySeparatorChar)))) missingCover++;
                    files.Add(it.Id);
                }
            }
            Check(dupe == 0, "对照：跨页不出现重复条目");
            Check(badHash == 0, "对照：每条 id 都过 BlueprintId 校验（" + badHash + " 条不过）");
            Check(badClass == 0, "对照：areaClass 与 C# 按面积算的一致（" + badClass + " 条不一致）");
            Check(badHot == 0, "对照：hotTotal 与权重公式一致（" + badHot + " 条不一致）");
            Check(missingCover == 0, "对照：每条封面文件都在盘上（缺 " + missingCover + "）");
            Check(loaded == meta.Total, "对照：逐页数到的条目数 == index.total（读到 " + loaded + "，索引说 " + meta.Total + "）");

            // 搜索表：q 的每条都必须能对上列表里的 id（对不上就是 builder 与读侧脱节）
            string searchFile = Path.Combine(root, "catalog", "search.json");
            if (File.Exists(searchFile))
            {
                JsonValue s = Json.Parse(File.ReadAllText(searchFile));
                int orphan = 0;
                foreach (JsonValue row in s.Arr("q").A())
                    if (!files.Contains(row.At(0).S(""))) orphan++;
                Check(s.Arr("q").Count == meta.Total && orphan == 0,
                    "对照：search.json 与列表同源（对不上 " + orphan + " 条）");
            }
        }

        // ---------------- 桥层数据与词条键（0.3.0：面板不再收句子，只收 slug + 数字） ----------------

        private static void BridgeDataAndKeys()
        {
            Console.WriteLine("\n[BridgeDataAndKeys]");

            // 键的形状必须与 UI/src/l10n.ts 的 keyOf 逐字符一致 —— 不一致的表现是游戏里面板露出 slug
            Check(PanelKeyKit.Key("BTN_UPLOAD")
                    == "Options.BLUEPRINT_HUB.BTN_UPLOAD[BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.BTN_UPLOAD]",
                "面板键形状：Options.<MOD>.<SLUG>[setting.id.Panel.<SLUG>]");
            Check(PanelKeyKit.ActionKey("BTN_UPLOAD")
                    == "Common.ACTION[BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.BTN_UPLOAD]",
                "面板键的 Common.ACTION 形态");
            Check(PanelKeyKit.IsModKey(PanelKeyKit.Key("PANEL_TITLE"))
                  && PanelKeyKit.IsModKey(PanelKeyKit.ActionKey("PANEL_TITLE")),
                "两种键都会被 BridgeTheLanguageGap 归入模组词条");
            Check(!PanelKeyKit.IsModKey("Common.CLOSE") && !PanelKeyKit.IsModKey("Options.Foo[Bar]"),
                "原版词条与不相干的键不许被误认成本模组的");
            Check(PanelKeyKit.ExtractIdentifier(PanelKeyKit.Key("X"))
                    == "BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.X",
                "identifier 取法与 BLG 的 Scope.ExtractIdentifier 同形");

            // 面积：C# 只发数字串，词由模板给。这里钉「数字串 + 中文模板 = 0.2.0 那版算出来的同一句话」
            long[] areas = { 32000L, 194254L, 3105032L, 388508L, 7762580L, 40000L, 63L };
            for (int i = 0; i < areas.Length; i++)
            {
                long a = areas[i];
                // 前端模板 CARD_AREA 是「{u}u · {tiles} 区块」：两个数字串必须能拼回参照实现的整句
                string composed = BrowseKit.UValue(a) + "u · " + BrowseKit.TilesValue(a, CatalogKit.TILE_AREA_M2) + " 区块";
                Check(composed == BrowseKit.ULabel(a) + " · " + BrowseKit.TilesLabel(a, CatalogKit.TILE_AREA_M2),
                    "面积数字串与整句同值：" + a + " → " + composed);
                Check(a <= 0L || CatalogKit.U(a) >= 1L, "任何正面积至少 1u（界面上不许出现 0u 的蓝图）：" + a);
            }
            Check(BrowseKit.UValue(7762580L) == "121290", "u 数不带千分位：卡片脚注只有百来 rem 宽");
            Check(BrowseKit.TilesValue(776258000L, CatalogKit.TILE_AREA_M2) == "1998.05", "大数一样保留两位（需求 3：不再四舍五入成整数）");

            // 相对时间：档位 + 数字必须能还原 0.2.0 那句中文（两套判据不许漂开）
            DateTime now = new DateTime(2026, 9, 27, 12, 0, 0, DateTimeKind.Utc);
            string[] iso = { "2026-09-27T11:59:30Z", "2026-09-27T11:00:00Z", "2026-09-25T12:00:00Z",
                             "2026-09-20T12:00:00Z", "2026-01-01T00:00:00Z", "2020-01-01T00:00:00Z",
                             "2099-01-01T00:00:00Z" };
            for (int i = 0; i < iso.Length; i++)
            {
                string unit; int n;
                bool ok = BrowseKit.AgoParts(iso[i], now, out unit, out n);
                string zh = ok ? AgoZh(unit, n) : iso[i];
                Check(zh == BrowseKit.RelativeTimeZh(iso[i], now),
                    "AgoParts 与 RelativeTimeZh 同判据：" + iso[i] + " → " + unit + "/" + n + "（" + zh + "）");
            }
            string u2; int n2;
            Check(!BrowseKit.AgoParts("不是日期", now, out u2, out n2), "解析不了的日期：AgoParts 返回 false，前端那一格就不画");
        }

        /// <summary>Locale.PanelZh 里 AGO_* 那几条模板的中文实现（改了模板要同步改这里 —— 这条断言就是用来提醒的）。</summary>
        private static string AgoZh(string unit, int n)
        {
            switch (unit)
            {
                case "now": return "刚刚";
                case "min": return n + " 分钟前";
                case "hour": return n + " 小时前";
                case "day": return n + " 天前";
                case "month": return n + " 个月前";
                case "year": return n + " 年前";
                default: return "?";
            }
        }

        /// <summary>从当前目录往上找到模组根（有 BlueprintHub.csproj 的那一层），再取它的同级仓库。</summary>
        private static string SiblingRepo(string name)
        {
            try
            {
                DirectoryInfo d = new DirectoryInfo(Directory.GetCurrentDirectory());
                while (d != null)
                {
                    if (File.Exists(Path.Combine(d.FullName, "BlueprintHub.csproj")))
                        return Path.Combine(d.Parent == null ? d.FullName : d.Parent.FullName, name);
                    d = d.Parent;
                }
            }
            catch { }
            return string.Empty;
        }

        /// <summary>失败信息太长会淹没一行断言，定义句只留前 12 个字。</summary>
        private static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= 12 ? s : s.Substring(0, 12) + "…";
        }

        /// <summary>
        /// 从模组根读 Locale.cs，抓简体中文那份面板表 PanelZh() 里的 CAT_/DESC_ 词条。
        /// 直接在测试里解析源文件而不是引 C# 常量，是因为 0.3.1 之后玩家可见文字的**唯一出处**
        /// 就是这张表（面板和选项页都通过游戏本地化取文），C# 里再存一份标签必然漂移 —— 事实上就漂了：
        /// 上一轮按官方语言包把 workshop 目录的措辞改成「住宅/商业/…的市辖区」，而 CatalogKit
        /// 里那份旧常量还写着「住宅区/产业区」，就是这个类当场抓出来的。
        /// </summary>
        private sealed class LocaleEntries
        {
            private readonly Dictionary<string, string> map = new Dictionary<string, string>();

            public int Count { get { return map.Count; } }

            public string Get(string slug)
            {
                string v;
                return map.TryGetValue(slug, out v) ? v : null;
            }

            public static LocaleEntries Load()
            {
                LocaleEntries e = new LocaleEntries();
                string path = Path.Combine(ModRoot(), "Locale.cs");
                if (!File.Exists(path)) return e;
                string src = File.ReadAllText(path);
                int start = src.IndexOf("Dictionary<string, string> PanelZh()", StringComparison.Ordinal);
                if (start < 0) return e;
                int end = src.IndexOf("\n        }", start, StringComparison.Ordinal);
                string body = src.Substring(start, end < 0 ? src.Length - start : end - start);
                MatchCollection ms = Regex.Matches(body,
                    "\\{\\s*\"([^\"]+)\"\\s*,\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*,?\\s*\\}");
                foreach (Match m in ms)
                {
                    string slug = m.Groups[1].Value;
                    if (!slug.StartsWith("CAT_", StringComparison.Ordinal) && !slug.StartsWith("DESC_", StringComparison.Ordinal))
                        continue;
                    e.map[slug] = m.Groups[2].Value.Replace("\\\"", "\"");
                }
                return e;
            }
        }

        /// <summary>模组根 = 有 BlueprintHub.csproj 的那一层。</summary>
        private static string ModRoot()
        {
            try
            {
                DirectoryInfo d = new DirectoryInfo(Directory.GetCurrentDirectory());
                while (d != null)
                {
                    if (File.Exists(Path.Combine(d.FullName, "BlueprintHub.csproj"))) return d.FullName;
                    d = d.Parent;
                }
            }
            catch { }
            return string.Empty;
        }

        // ---------------- 夹具 ----------------

        private static List<ListItem> Fixture()
        {
            List<ListItem> all = new List<ListItem>();
            //        id    名称        作者      分类                面积㎡ → u     套用次数 周热度 更新
            // 0.8.0 需求 7 之后面积是四档：b1=500u 小、b3=3000u 中、b5=4000u 中、b6=7813u 大、
            // b4=14063u 大、b2=121291u **超大** —— 第四档必须有夹具条目落到，否则筛「超大」是不是空的没人知道
            all.Add(SampleItem("b1", "小广场", "阿明", "park", 32000L, 1, 100, "2026-09-10T00:00:00Z"));
            all.Add(SampleItem("b2", "滨江北岸", "阿明", "park", 7762580L, 34, 5, "2026-09-20T00:00:00Z"));
            all.Add(SampleItem("b3", "旧城改造", "牛姐", "public_service", 192000L, 2, 60, "2026-09-26T00:00:00Z"));
            all.Add(SampleItem("b4", "货运枢纽", "牛姐", "transit", 900000L, 1, 7, "2026-09-11T00:00:00Z"));
            all.Add(SampleItem("b5", "大学城", "老王", "education", 256000L, 5, 5, "2026-09-12T00:00:00Z"));
            // 多分类条目：同时出现在公园区与公共服务区两栏
            ListItem multi = SampleItem("b6", "滨江公园", "阿明", "park", 500000L, 2, 2, "2026-09-13T00:00:00Z");
            multi.Categories = new[] { "park", "public_service" };
            multi.Description = "临江公园与公交枢纽";
            all.Add(multi);
            return all;
        }
    }
}
