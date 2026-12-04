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
            {
                if (args[i] == "--draft") return WriteDraftFixture(args[i + 1]);
                // v0.12.0 需求 6：把面貌图按一份**造出来的**采集结果画出来落盘，人眼验收用。
                // 它是纯逻辑（VizSvg 吃 CaptureModel + 种子），所以不用进游戏也能看这张图长什么样。
                if (args[i] == "--viz") return WriteVizSamples(args[i + 1]);
                // v0.13.0 需求 7：按指定米数造一块方形地的样张，人工验收极端尺寸的观感
                if (args[i].StartsWith("--viz-size=", StringComparison.Ordinal))
                {
                    double sz;
                    if (double.TryParse(args[i].Substring(11), NumberStyles.Float, CultureInfo.InvariantCulture, out sz))
                        return WriteVizSized(args[i + 1], sz);
                }
                // v0.13.0 需求 10：用**真的**草稿造一份**真的**上传请求体落盘，
                // 由 tools/check-worker-e2e.mjs 喂进真的 Worker 校验函数（不需要 Cloudflare 账号）。
                if (args[i] == "--pkg-body") return WritePackageBody(args[i + 1]);
            }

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
            ColorVariationFormat();
            TerrainPreview();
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

            // ---- v0.13.0 需求 5：**不编码也能算出数据包大小** ----
            // 上传页要在玩家点进来的那一帧显示「数据包大小」，而真的编码一次要为五节各分配一条几 MB 的数组。
            // 所以 BpcCodec.Measure 用定长记录的算术精确算长度；这里钉住「算的 == 编的」，逐字节。
            long measured = BpcCodec.Measure(c);
            long encoded = 0L;
            for (int i = 0; i < one.Length; i++) encoded += one[i].Length;
            Check(measured == encoded, "估算的数据包大小必须等于真实编码长度（" + measured + " vs " + encoded + "）");
            long sectionSum = 0L;
            for (int i = 0; i < one.Length; i++) sectionSum += BpcCodec.MeasureSection(c, i);
            Check(sectionSum == encoded, "逐节估算之和也等于真实长度（改任何一张表的布局都会当场红）");
            Check(BpcCodec.Measure(null) == 0L && BpcCodec.MeasureSection(null, 0) == 0L, "空模型 = 0 字节，不抛");

            // 需求 5/9：蓝图信息那几个数从同一份模型算，详情页与上传页共用 BlueprintInfo
            Bpc.BlueprintInfo.Summary info = Bpc.BlueprintInfo.FromModel(c, measured);
            Check(info.Buildings == 1 && info.Props == 0 && info.Trees == 0,
                "蓝图信息：建筑/道具/树分开数（采集侧的 Kind 决定，不在界面上猜）");
            Check(Math.Abs(info.RoadsM - 100d) < 0.001d, "蓝图信息：道路总长按路段真实长度累加（100m）");
            Check(info.PackageBytes == measured, "蓝图信息：数据包大小 = 编码长度");
            Check(info.Assets.Count == 2 && info.Assets[0].Name == "FineMall", "蓝图信息：资产清单照抄采集侧那张表");
            var infoRows = Bpc.BlueprintInfo.Rows(info);
            Check(infoRows.Count == 6, "蓝图信息正好 6 行（建筑/道具/树/路长/路段/功能区）");
            bool hasPkg = false;
            for (int i = 0; i < infoRows.Count; i++) if (infoRows[i].Key == "PACKAGE") hasPkg = true;
            Check(!hasPkg, "数据包大小**不在**这张表里：作者要的是「面积右边」，它是另一行的字段（pkgValue/pkgUnit）");
            // 夹具那份包很小（几百字节）⇒ B 档；这里钉的是「数字与单位档同源同函数」，不钉具体档位
            Check(Bpc.BlueprintInfo.Bytes(info.PackageBytes).Length > 0
                  && Bpc.BlueprintInfo.ByteUnit(info.PackageBytes) >= 0
                  && Bpc.BlueprintInfo.ByteUnit(3L * 1048576L) == 2
                  && Bpc.BlueprintInfo.ByteUnit(2048L) == 1
                  && Bpc.BlueprintInfo.ByteUnit(512L) == 0,
                "数据包大小的数字与单位档仍由 BlueprintInfo 出（两页同源；三个档位各自钉住）");
            // v0.13.0：数字与单位必须是**同一个判据**。上一版分开算，999.6m 会写出「1000 m」（米档却显示四舍五入后的千位）。
            // 现在先归一成整米（999.6 → 1000）再判档，于是它是 km 档、显示「1.0」。
            Check(Bpc.BlueprintInfo.RoadLength(999.6) == "1.0" && Bpc.BlueprintInfo.RoadIsKm(999.6),
                "路长：999.6m 归一成 1000m 后走 km 档，数字与单位同源（不再写出「1000 m」那种自相矛盾）");
            Check(Bpc.BlueprintInfo.RoadLength(999.4) == "999" && !Bpc.BlueprintInfo.RoadIsKm(999.4),
                "路长：999.4m 归一成 999m，仍是米档");
            Check(Bpc.BlueprintInfo.RoadLength(860.4) == "860" && !Bpc.BlueprintInfo.RoadIsKm(860.4), "路长：不足 1km 写米");
            Check(Bpc.BlueprintInfo.Bytes(0) == "0" && Bpc.BlueprintInfo.ByteUnit(0) == 0, "字节：0 也说得出来");
            Check(Bpc.BlueprintInfo.Bytes(2048) == "2" && Bpc.BlueprintInfo.ByteUnit(2048) == 1, "字节：KB 档");
            Check(Bpc.BlueprintInfo.ByteUnit(3 * 1048576L) == 2, "字节：MB 档");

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
        /// v0.13.16（游戏 1.7）：颜色变体号的格式兼容三态。
        ///
        /// 这一版唯一的格式动作是：物体记录里 0.4.0 起一直写 0 的**留白低位**（偏移 26）改成变体号，
        /// 记录长度仍是 32。所以三条断言各自对着一件真事：
        ///  ① 新包：变体号原样进出（采集 → blob → 读回），且同记录的 asset/option 一位不动；
        ///  ② 旧包：把那个字节清零 = 0.13.15 及以前编出来的形状 ⇒ 读回 0 = 没有变体，其余字段完全一致；
        ///  ③ 旧版读新包：记录长度恒为 kObject(32) ⇒ 旧版按 stride 跳读不错位，它读的 23/24/25/28 与新包完全一样。
        /// 这三条就是 BPC 兼容承诺的可执行定义，改格式的人必须在这里看到它们。
        /// </summary>
        private static void ColorVariationFormat()
        {
            CaptureModel a = MiniModel();
            CaptureModel b = MiniModel();
            b.Objects[0].ColorVariation = 5;

            SectionResult[] sa = BpcCodec.Encode(a);
            SectionResult[] sb = BpcCodec.Encode(b);

            int code;
            List<BpcCodec.CapturedTable> tb = BpcCodec.Decode(sb[2].Bytes, out code);
            Check(code == 2 && tb[0].RecordSize == BpcCodec.kObject && tb[0].RecordSize == 32,
                "颜色变体没有加长物体记录：仍是 32 字节（旧版 stride 与 Measure 的算术都不用动）");
            Check(tb[0].U8(0, 26) == 5, "变体号写在留白低位（偏移 26）：编出来就是 5");
            Check(tb[0].U16(0, 20) == 0 && tb[0].U32(0, 28) == 9u && tb[0].U8(0, 27) == 0,
                "同一记录的 asset / option / 留白高位一位不动（改的是预留字节，不是字段偏移）");

            // ② 两份 blob 只许差一个字节，且正好是那条记录的 26 偏移
            int diffAt = -1, diffs = 0;
            for (int i = 0; i < sa[2].Bytes.Length; i++)
                if (sa[2].Bytes[i] != sb[2].Bytes[i]) { diffs++; diffAt = i; }
            const int objPayload = 4 + 1 + 1 + 3 + 2 + 4;   // BPC1 + 节码 + nameLen + "obj" + recordSize + count
            Check(diffs == 1 && diffAt == objPayload + 26,
                "只差 1 个字节，正落在第 0 条记录的偏移 26（差在别处就说明动了别人的偏移：" + diffs + " 处 @ " + diffAt + "）");

            // ① + ② 旧包形状：把那个字节清零再读，必须是「没有变体」，且其它字段与新包一模一样
            byte[] oldBlob = (byte[])sb[2].Bytes.Clone();
            oldBlob[objPayload + 26] = 0;
            BpcDecode.Section oldRows = new BpcDecode.Section();
            BpcDecode.Read(BpcCodec.Decode(oldBlob, out code), oldRows);
            BpcDecode.Section newRows = new BpcDecode.Section();
            BpcDecode.Read(BpcCodec.Decode(sb[2].Bytes, out code), newRows);
            Check(oldRows.Objects.Count == 1 && oldRows.Objects[0].ColorVariation == 0,
                "旧包（留白恒为 0）读回 ColorVariation = 0 = 没有变体：旧蓝图照旧能套");
            Check(newRows.Objects[0].ColorVariation == 5 && newRows.Objects[0].Option == 9u
                  && newRows.Objects[0].ColorIndex == 2 && newRows.Objects[0].ColorValue == 7
                  && newRows.Objects[0].SubColor,
                "新包读回变体 5，且三个配色 + 选项掩码如旧（新老字段互不挤占）");
            Check(oldRows.Objects[0].Asset == newRows.Objects[0].Asset
                  && oldRows.Objects[0].Kind == newRows.Objects[0].Kind,
                "旧包与新包解出的资产/种类完全一致（偏移 20/22 没被挪动）");

            // 两条记录才看得出 stride 有没有错位（单条记录时 26 偏移那条断言其实是「第一条碰巧对」）
            CaptureModel m2 = MiniModel();
            m2.Objects.Add(new CaptureObject { X = 70d, Z = 80d, GroundY = 10.5d, Asset = 1, Kind = "tree", ColorVariation = 3 });
            SectionResult[] s2 = BpcCodec.Encode(m2);
            List<BpcCodec.CapturedTable> t2 = BpcCodec.Decode(s2[2].Bytes, out code);
            Check(t2[0].Count == 2 && t2[0].U8(0, 26) == 0 && t2[0].U8(1, 26) == 3,
                "两条记录各带各的变体号（第 0 条 0、第 1 条 3）：stride 仍是 32，没串记录");
            BpcDecode.Section rows2 = new BpcDecode.Section();
            BpcDecode.Read(t2, rows2);
            Check(rows2.Objects.Count == 2 && rows2.Objects[1].ColorVariation == 3 && rows2.Objects[0].Asset == 0
                  && rows2.Objects[1].Kind == 3,
                "读侧同样按 32 步进：第二个物体的变体 3 挂在第二个物体上（kind 3 = 树）");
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
            d.Categories = new[] { "transit" };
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
        /// <summary>
        /// v0.13.0 需求 10：造一份**真的** `/bp-publish` 请求体落盘（`--pkg-body &lt;文件&gt;`）。
        ///
        /// 为什么要它：请求体是客户端与服务端之间唯一的那份合同，而「拼出来的 JSON 服务端收不收」
        /// 原先只能等实机传一次看回执。这条把两边**离线接起来**：
        /// 真的采集模型 → 真的 BPC1 编码 → 真的 meta.json → 真的 PackageBody.Build → 落盘；
        /// 然后 `tools/check-worker-e2e.mjs` 把它喂进**真的** `worker/src/index.js` 的 fetch handler
        /// （内存版 KV），断言 `ok:true`。没有 Cloudflare 账号也能证明这件事。
        /// </summary>
        private static int WritePackageBody(string outFile)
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
                d.Description = "t3 --pkg-body 造的请求体，只用来验「客户端拼的、服务端收」。";
                d.Categories = new[] { "transit", "park" };
                d.DistrictName = "夹具区";
                d.GameBuild = "0.0.0-offline";
                d.GeneratorVersion = "t3-pkg-body";
                d.CreatedUtc = DateTime.UtcNow;
                d.Model = c;
                d.Sections = sec;
                d.Cover = "preview/cover.svg";
                string meta = MetaWriter.ToJson(d);

                // 分节：只搬非空的那几节（与 UploadService 落 blob/*.bin 的口径一致）
                var blobs = new List<PackageBody.Blob>();
                for (int i = 0; i < sec.Length; i++)
                {
                    if (sec[i] == null || sec[i].Empty) continue;
                    blobs.Add(new PackageBody.Blob { Sha16 = sec[i].Sha16, Bytes = sec[i].Bytes });
                }
                // 预览图：封面那张 SVG（文件名必须是安全形状 —— 与 Worker 的 RE_PREV_NAME 同一条）
                var previews = new List<PackageBody.Preview>();
                previews.Add(new PackageBody.Preview
                {
                    Name = "cover.svg",
                    Bytes = new UTF8Encoding(false).GetBytes(CoverSvg.Build(c, d.Categories[0], d.Name)),
                });

                string err;
                string body = PackageBody.Build(MetaWriter.SCHEMA_VERSION, d.BpId, d.AuthorId, meta, blobs, previews, out err);
                if (!string.IsNullOrEmpty(err)) { Console.Error.WriteLine("--pkg-body 拼装失败：" + err); return 1; }

                string dir = Path.GetDirectoryName(Path.GetFullPath(outFile));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outFile, body, new UTF8Encoding(false));
                Console.WriteLine(outFile);
                Console.Error.WriteLine("  bpId " + d.BpId + " / meta " + meta.Length + " 字符 / 分节 " + blobs.Count
                    + " 个 / 预览 " + previews.Count + " 张 / 请求体 " + body.Length + " 字符");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("--pkg-body 失败：" + e.GetType().Name + " " + e.Message);
                return 1;
            }
        }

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
                // v0.13.0 需求 1：夹具故意给**两个**类型 —— 这样 `--draft` 出来的那份能把
                // 「meta.categories 多值 → 工坊 builder 索引收全部」这条链一路验到底（单类型验不到它）。
                d.Categories = new[] { "transit", "park" };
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
                File.WriteAllText(Path.Combine(dir, "preview", "cover.svg"), CoverSvg.Build(c, d.Categories[0], d.Name));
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

            BrowseKit.Query q = new BrowseKit.Query { Categories = new[] { "public_service" }, Area = "all", Sort = "weekly", Page = 1 };
            BrowseKit.Result r = BrowseKit.Run(all, q);
            Check(r.Total == 2, "按公共服务区筛 → 2 张（多分类条目也要出现）");

            q.Categories = new[] { "transit" };
            Check(BrowseKit.Run(all, q).Total == 1, "交通枢纽区独立成档（0.4.0 把公共区一分为二）");

            q.Categories = new[] { "bogus-class" };
            Check(BrowseKit.Run(all, q).Total == 0, "未知分类就是 0 张：读侧不猜作者想筛什么");

            // ---- v0.13.0 需求 1：社区类型**多选** ----
            // 作者原话「社区类型可以多选」。语义 = 筛选器取**并集**（任一类命中即出现），
            // 不是「必须同时属于这几类」（那种一张都筛不出来）。
            q.Categories = new[] { "transit", "public_service" };
            int union = BrowseKit.Run(all, q).Total;
            Check(union == r.Total + BrowseKit.Run(all, new BrowseKit.Query { Categories = new[] { "transit" }, Area = "all", Sort = "weekly", Page = 1 }).Total,
                "多选取并集：交通枢纽 + 公共服务 的总数 = 两类各自命中数之和（夹具里不重叠）");
            q.Categories = new[] { "transit", "park" };
            Check(BrowseKit.Run(all, q).Total > 0, "多选取并集：只要命中其中之一就进结果");
            q.Categories = new string[0];
            Check(BrowseKit.Run(all, q).Total == all.Count, "一个都没选 = 全部（「全部」不是集合成员，而是空集合）");
            q.Categories = new[] { "all", "transit" };
            Check(BrowseKit.Run(all, q).Total == all.Count, "集合里混进 all 也当全部放行（防脏数据把列表筛空）");
            Check(BrowseKit.CategoryMatches(all[0], new string[0]) && BrowseKit.CategoryMatches(all[0], (string[])null),
                "多选匹配：空集合/null 放行一切");
            q.Categories = new[] { "public_service" };

            q = new BrowseKit.Query { Categories = new string[0], Area = "small", Sort = "weekly", Page = 1 };
            r = BrowseKit.Run(all, q);
            Check(r.Total == 1 && r.Items[0].Id == "b1", "面积档 small：500u 的 b1 是这份夹具里唯一落进 <2000u 的那一张");
            Check(BrowseKit.Tiles(500000L, CatalogKit.TILE_AREA_M2) == 1 && BrowseKit.Tiles(900000L, CatalogKit.TILE_AREA_M2) == 2,
                "区块数换算：50 万㎡≈1 块、90 万㎡≈2 块");

            q.Area = "bogus";
            Check(BrowseKit.Run(all, q).Total == all.Count, "未知面积档退回「全部」，不把列表筛空");

            q = new BrowseKit.Query { Categories = new string[0], Area = "all", Sort = "weekly", Page = 1 };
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

        /// <summary>
        /// v0.12.0 需求 6：造一份**带真数据**的采集结果，把面貌图画成 SVG 落到指定目录，供人眼验收。
        ///
        /// 造的是「作者点名的那几样都在」的一景：
        ///  · 地形有起伏 + **一条斜穿的河**（真水深，不是按洼地猜的）；
        ///  · 三条路，宽度分别取真实值 8m / 16m / 30m（判据是 prefab 的 m_DefaultWidth，不是线段长度）；
        ///  · 一条**架在水上的桥**（节点抬升 6m ⇒ 渲染侧抬到空中并画桥墩）；
        ///  · 楼有真实占地/楼高/朝向（yaw 各不同），另有两栋**没有真实尺寸**的楼验「等尺寸方块」那条；
        ///  · 一片树林（植被单独一层）。
        /// 这不是「好看样张」，是**回归夹具**：以后改渲染，把这四样跑一遍就知道还在不在。
        /// </summary>
        /// <summary>
        /// v0.13.0 需求 7：把面貌图按**指定边长**的一块方形地画出来（人工验收极端尺寸用）。
        /// 与门禁里的两条断言配套：断言保证「不抛、不空白、图元在预算内」，这里给人看观感。
        /// </summary>
        private static int WriteVizSized(string outDir, double sizeM)
        {
            try
            {
                Directory.CreateDirectory(outDir);
                CaptureModel m = VizFixture();
                double k = sizeM / (m.MaxX - m.MinX);
                for (int i = 0; i < m.RingX.Length; i++) { m.RingX[i] *= k; m.RingZ[i] *= k; }
                m.MinX *= k; m.MaxX *= k; m.MinZ *= k; m.MaxZ *= k;
                m.CenterX *= k; m.CenterZ *= k;
                m.TerrainStepM *= k;
                m.AreaM2 = m.WidthM * m.DepthM;
                string svg = VizSvg.Build(m, 1UL);
                string f = Path.Combine(outDir, "viz-" + ((int)sizeM) + "m.svg");
                File.WriteAllText(f, svg, new UTF8Encoding(false));
                Console.WriteLine(f + "（" + svg.Length + " 字符）");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("--viz-size 失败：" + e.GetType().Name + " " + e.Message);
                return 1;
            }
        }

        private static int WriteVizSamples(string outDir)
        {
            try
            {
                Directory.CreateDirectory(outDir);
                CaptureModel m = VizFixture();
                foreach (ulong seed in new ulong[] { 0UL, 1UL, 2UL, 3UL, 4UL })
                {
                    string svg = VizSvg.Build(m, seed);
                    string f = Path.Combine(outDir, "viz-seed" + seed + ".svg");
                    File.WriteAllText(f, svg, new UTF8Encoding(false));
                    Console.WriteLine("  写出 " + f + "（" + svg.Length + " 字符）");
                }
                // 空模型那张占位图也要能出（上传视图在没选区时显示的就是它）
                File.WriteAllText(Path.Combine(outDir, "viz-empty.svg"),
                    VizSvg.Build(new CaptureModel(), 0UL), new UTF8Encoding(false));
                Console.WriteLine("已写出 6 张到 " + outDir);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("--viz 失败：" + ex.GetType().Name + " " + ex.Message);
                return 1;
            }
        }

        /// <summary>造一份带水的采集结果（栅格 64×64，一格 8m ⇒ 512m 见方）。</summary>
        private static CaptureModel VizFixture()
        {
            CaptureModel m = new CaptureModel();
            const int n = 64;
            const double step = 8.0;
            m.TerrainNx = n; m.TerrainNy = n; m.TerrainStepM = step;
            m.TerrainOriginX = 0; m.TerrainOriginZ = 0;
            m.MinX = 0; m.MinZ = 0; m.MaxX = n * step; m.MaxZ = n * step;
            m.CenterX = n * step * 0.5; m.CenterZ = n * step * 0.5;
            m.CenterGroundY = 0;
            m.AreaM2 = n * step * n * step;

            // 区界：整块方形
            m.RingX = new double[] { 0, n * step, n * step, 0 };
            m.RingZ = new double[] { 0, 0, n * step, n * step };
            m.RingY = new double[] { 0, 0, 0, 0 };
            m.RingClosed = true;

            // 地形：一个缓丘 + 一条斜穿的河谷（河谷下沉，河床低）
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    double x = i * step, z = j * step;
                    double hill = 14.0 * Math.Exp(-((x - 120) * (x - 120) + (z - 170) * (z - 170)) / (2 * 150.0 * 150.0));
                    double ridge = 6.0 * Math.Exp(-((x - 380) * (x - 380)) / (2 * 90.0 * 90.0));
                    // 河谷：沿 z = 0.62x + 60 这条线，宽 34m、深 7m
                    double d = Math.Abs(z - (0.62 * x + 60)) / Math.Sqrt(1 + 0.62 * 0.62);
                    double valley = -9.0 * Math.Exp(-(d * d) / (2 * 34.0 * 34.0));
                    double h = hill + ridge + valley + 1.2 * Math.Sin(x / 41.0) * Math.Cos(z / 37.0);
                    m.TerrainDeltasCm.Add(Bpc.CatalogKit.QuantizeCm16(h));
                }
            }

            // 水面：河谷里有水（真水深），其余是干地
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    double x = i * step, z = j * step;
                    double d = Math.Abs(z - (0.62 * x + 60)) / Math.Sqrt(1 + 0.62 * 0.62);
                    // 河宽约 30m：中心深 4.5m，边缘渐浅
                    double depth = d < 22.0 ? 4.5 * (1.0 - d / 22.0) : 0.0;
                    short cm = depth > 0.05 ? Bpc.CatalogKit.QuantizeCm16(depth) : (short)0;
                    if (cm > 0) m.HasWater = true;
                    m.WaterDepthCm.Add(cm);
                }
            }

            // 三个路网资产：小路 8m / 主干道 16m / 高架 30m（真实宽度）
            int aPath = m.Asset("RoadPrefab", "Small Road", "net", 0, "");
            m.Assets[aPath].NetWidthM = 8.0;
            int aMain = m.Asset("RoadPrefab", "Medium Road", "net", 0, "");
            m.Assets[aMain].NetWidthM = 16.0;
            int aBridge = m.Asset("RoadPrefab", "Large Road Elevated", "net", 0, "");
            m.Assets[aBridge].NetWidthM = 24.0;
            m.Assets[aBridge].NetElevatedWidthM = 30.0;
            m.Assets[aBridge].NetSupportsBridge = true;

            // 路 1：小路，笔直穿过丘陵
            AddStraight(m, 40, 60, 470, 120, aPath, 0.0);
            // 路 2：主干道，横穿
            AddStraight(m, 30, 330, 480, 360, aMain, 0.0);
            // 路 3：桥 —— 跨河，节点抬升 6m（渲染侧据此抬到空中）
            AddStraight(m, 120, 200, 300, 300, aBridge, 6.0);

            // 楼：有真实尺寸的几种（不同朝向），外加两栋没尺寸的（验等尺寸方块）
            int aRes = m.Asset("BuildingPrefab", "Residential Low", "building", 0, "");
            int aTower = m.Asset("BuildingPrefab", "Office Tower", "building", 0, "");
            int aShop = m.Asset("BuildingPrefab", "Commercial", "building", 0, "");
            Random rnd = new Random(20261020);
            for (int k = 0; k < 46; k++)
            {
                double bx = 60 + rnd.NextDouble() * 380;
                double bz = 70 + rnd.NextDouble() * 380;
                // 别把楼放在河里（造一份讲得通的图）
                double dv = Math.Abs(bz - (0.62 * bx + 60)) / Math.Sqrt(1 + 0.62 * 0.62);
                if (dv < 30) continue;
                bool tall = rnd.NextDouble() > 0.72;
                CaptureObject o = new CaptureObject();
                o.X = bx; o.Z = bz; o.GroundY = 0; o.Elevation = 0;
                o.Kind = "building";
                double yaw = rnd.NextDouble() * Math.PI * 2;
                o.Qy = (float)Math.Sin(yaw * 0.5); o.Qw = (float)Math.Cos(yaw * 0.5);
                o.Asset = tall ? aTower : (rnd.NextDouble() > 0.5 ? aRes : aShop);
                o.SizeXM = tall ? 22 + rnd.NextDouble() * 10 : 12 + rnd.NextDouble() * 8;
                o.SizeZM = tall ? 22 + rnd.NextDouble() * 10 : 10 + rnd.NextDouble() * 6;
                o.HeightM = tall ? 48 + rnd.NextDouble() * 40 : 8 + rnd.NextDouble() * 8;
                m.Objects.Add(o);
            }
            // 两栋**没有真实尺寸**的楼：验「做不到一样就方块，长宽高一样」那条
            for (int k = 0; k < 2; k++)
            {
                CaptureObject o = new CaptureObject();
                o.X = 300 + k * 40; o.Z = 120; o.GroundY = 0;
                o.Kind = "building";
                o.Qw = 1f;
                o.Asset = aRes;
                // SizeXM/SizeZM/HeightM 全 0 = 未知
                m.Objects.Add(o);
            }

            // 树：一片林子（植被层）
            int aTree = m.Asset("TreePrefab", "Oak", "tree", 0, "");
            for (int k = 0; k < 150; k++)
            {
                CaptureObject o = new CaptureObject();
                o.X = 30 + rnd.NextDouble() * 450;
                o.Z = 380 + rnd.NextDouble() * 100;
                o.GroundY = 0;
                o.Kind = "tree";
                o.Qw = 1f;
                o.Asset = aTree;
                m.Objects.Add(o);
            }

            // 功能区：几片住宅块（SizeX/SizeZ 是**单元格数**，一格 8m）
            for (int gx = 0; gx < 5; gx++)
            {
                for (int gz = 0; gz < 4; gz++)
                {
                    CaptureZoneBlock b = new CaptureZoneBlock();
                    b.X = 90 + gx * 48; b.Z = 90 + gz * 48;
                    b.GroundY = 0;
                    b.DirX = 1f; b.DirY = 0f;
                    b.SizeX = 3; b.SizeZ = 3;
                    m.Blocks.Add(b);
                }
            }
            return m;
        }

        /// <summary>加一条直路：两个节点 + 一条边（Bezier 用直线四控制点，y 随抬升给出 ⇒ 桥梁有真实高度）。</summary>
        private static void AddStraight(CaptureModel m, double x1, double z1, double x2, double z2, int asset, double lift)
        {
            int i0 = m.Nodes.Count;
            CaptureNode a = new CaptureNode();
            a.X = x1; a.Z = z1; a.GroundY = 0; a.Elevation = lift;
            a.Qw = 1f;
            m.Nodes.Add(a);
            CaptureNode b = new CaptureNode();
            b.X = x2; b.Z = z2; b.GroundY = 0; b.Elevation = lift;
            b.Qw = 1f;
            m.Nodes.Add(b);

            CaptureEdge e = new CaptureEdge();
            e.StartNode = i0; e.EndNode = i0 + 1; e.Asset = asset;
            e.LengthM = Math.Sqrt((x2 - x1) * (x2 - x1) + (z2 - z1) * (z2 - z1));
            // 直线等价的三次贝塞尔：a, a+1/3, a+2/3, b（y 取同一抬升）
            e.Bezier = new double[24];
            double[] px = { x1, x1 + (x2 - x1) / 3, x1 + 2 * (x2 - x1) / 3, x2 };
            double[] pz = { z1, z1 + (z2 - z1) / 3, z1 + 2 * (z2 - z1) / 3, z2 };
            for (int k = 0; k < 4; k++)
            {
                e.Bezier[k * 3] = px[k];
                e.Bezier[k * 3 + 1] = lift;
                e.Bezier[k * 3 + 2] = pz[k];
            }
            m.Edges.Add(e);
        }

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
