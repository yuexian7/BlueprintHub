using System;
using System.Collections.Generic;
using BlueprintHub.Bpc;

namespace BlueprintHub.Tests
{
    /// <summary>
    /// v0.10.0 三条「判据层」的离线断言：登录态（R11/C1）、面貌图调度（R15/B3）、资源管理器选图收口（R12）。
    ///
    /// 为什么单独一个文件：这三条判据本轮刚从带着游戏类型的类里剥进 <c>Bpc/</c> 的纯函数
    /// （《CS2 Mod Dev》§8「要离线测某方法，它所在的类必须一个游戏类型都不碰」）。
    /// Program.cs 那边正在被批次 B 的渲染改动占着，判据先落在自己这份文件里，
    /// Main 只需要一句 <c>GateChecks.Run(Check);</c>。
    ///
    /// 判据的真值表就是需求本身：这三组一旦有人「顺手改一下判断」，这里必须变红，
    /// 而不是等到实机才发现「退出登录没真的退出」「重开表单多卡一下」。
    /// </summary>
    public static class GateChecks
    {
        public static void Run(Action<bool, string> Check)
        {
            Login(Check);
            Viz(Check);
            Shots(Check);
            Posts(Check);
            Comments(Check);
            WorkerPaths(Check);
            Clip(Check);
            Prefetch(Check);
        }

        // ---------------- v0.13.0 需求 4：「我评论的」那一栏的账本 ----------------

        /// <summary>
        /// <see cref="CommentLedger"/> 是纯函数（去重 / 排序 / 封顶 / 清洗），这一组把它逐条钉住。
        /// 为什么值得单列一组：那一栏是本机账本，坏了的表现是「我评论过的蓝图里冒出一张别人的」或
        /// 「同一张出现两行」—— 两种都不会报错，只会让玩家以为界面在瞎编。
        /// </summary>
        private static void Comments(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[CommentLedger]");

            string A = "b11111111-1111-1111-1111-111111111111-0123456789abcdef";
            string B = "b22222222-2222-2222-2222-222222222222-0123456789abcdef";
            string now = "2026-10-21T00:00:00Z";

            var rows = new System.Collections.Generic.List<CommentLedger.Entry>();
            CommentLedger.Upsert(rows, A, "第一句", now);
            Check(rows.Count == 1 && rows[0].BpId == A, "记一条：列表里就一条");
            CommentLedger.Upsert(rows, B, "另一张", now);
            Check(rows.Count == 2 && rows[0].BpId == B, "再记一条：最新的排最前（那一栏是「最近评论」的次序）");
            CommentLedger.Upsert(rows, A, "改了说法", now);
            Check(rows.Count == 2 && rows[0].BpId == A && rows[0].Body == "改了说法",
                "同一张再说一次：**覆盖**旧行并提到最前，不是多一行");
            Check(CommentLedger.Remove(rows, A) && rows.Count == 1 && rows[0].BpId == B, "删掉我的评论就摘掉那一行");
            Check(!CommentLedger.Remove(rows, A), "再删一次 = 没有这行，返回 false（幂等）");

            // 封顶：超过 MAX_ROWS 丢最旧
            var many = new System.Collections.Generic.List<CommentLedger.Entry>();
            for (int i = 0; i < CommentLedger.MAX_ROWS + 12; i++)
                CommentLedger.Upsert(many, "b" + i.ToString("x8") + "-1111-1111-1111-111111111111-0123456789abcdef", "x" + i, now);
            Check(many.Count == CommentLedger.MAX_ROWS, "封顶：最多留 MAX_ROWS 条");
            Check(many[0].Body == "x" + (CommentLedger.MAX_ROWS + 11), "封顶之后最新的仍在最前");

            // 清洗：控制字符（中文输入法会混进来）、连续空白、超长截断
            Check(CommentLedger.Summarize("ab") == "a b", "控制字符换成空格（不是删掉，避免两个词粘一起）");
            Check(CommentLedger.Summarize("a   b		c") == "a b c", "连续空白折叠成一个");
            Check(CommentLedger.Summarize("  两边带空格  ") == "两边带空格", "首尾空格去掉");
            string longBody = new string('字', CommentLedger.MAX_BODY_CHARS + 40);
            string cut = CommentLedger.Summarize(longBody);
            Check(cut.Length <= CommentLedger.MAX_BODY_CHARS + 3 && cut.EndsWith("...", StringComparison.Ordinal),
                "超长截断到 MAX_BODY_CHARS 并加 ASCII 省略号（界面里不塞中文字符号）");
            Check(CommentLedger.Summarize("") == "" && CommentLedger.Summarize(null) == "", "空正文/空值不抛");

            // 读盘过滤：坏 bpId、重复、脏数据一行都不能让整栏消失
            var dirty = new System.Collections.Generic.List<CommentLedger.Entry>
            {
                new CommentLedger.Entry { BpId = "not-a-bpid", Body = "x", At = now },
                new CommentLedger.Entry { BpId = A, Body = "ok", At = now },
                new CommentLedger.Entry { BpId = A, Body = "dup", At = now },
                null,
            };
            var clean = CommentLedger.Sanitize(dirty);
            Check(clean.Count == 1 && clean[0].BpId == A && clean[0].Body == "ok", "读盘：坏 id / 重复 / null 全部丢掉，好的一行留下");
            Check(CommentLedger.Sanitize(null).Count == 0, "读盘：null 进 = 空列表出（不抛）");
        }

        // ---------------- v0.13.0 需求 10：仓库路径 → Worker 地址 ----------------

        /// <summary>
        /// <see cref="WorkerPathKit.Url"/> 是读侧兜底的唯一判据。这条映射写错**不会报错**，
        /// 只是静默读不到（「包传上去了、点进去一片空」），所以逐形状钉死。
        /// </summary>
        private static void WorkerPaths(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[WorkerPathKit]");

            const string Base = "https://bp.example.workers.dev";
            string bp = "b11111111-1111-1111-1111-111111111111-0123456789abcdef";

            Check(WorkerPathKit.Url("blob/0123456789abcdef.bin", Base) == Base + "/bp-blob?sha=0123456789abcdef",
                "分节：blob/<sha16>.bin → /bp-blob?sha=");
            Check(WorkerPathKit.Url("blueprints/0123456789abcdef/" + bp + "/meta.json", Base) == Base + "/bp-meta?bpId=" + bp,
                "详情：blueprints/<作者>/<bpId>/meta.json → /bp-meta?bpId=");
            string winPath = "blueprints" + (char)92 + "0123456789abcdef" + (char)92 + bp + (char)92 + "meta.json";
            Check(WorkerPathKit.Url(winPath, Base) == Base + "/bp-meta?bpId=" + bp,
                "反斜杠路径同样认（Windows 那边拼出来的形状）");
            Check(WorkerPathKit.Url("/blob/0123456789abcdef.bin", Base) == Base + "/bp-blob?sha=0123456789abcdef",
                "前导斜杠不影响");

            Check(WorkerPathKit.Url("blob/../etc/passwd.bin", Base) == null, "越界：blob/../… 不转发");
            Check(WorkerPathKit.Url("blob/0123456789abcde.bin", Base) == null, "分节名 15 位 = 不认（形状不符）");
            Check(WorkerPathKit.Url("blob/0123456789ABCDEF.bin", Base) == null, "分节名大写 = 不认（与 Hash16 同口径）");
            Check(WorkerPathKit.Url("blueprints/0123456789abcdef/" + bp + "/cover.svg", Base) == null,
                "预览图不转发（Worker 那边按 bpId 存，与仓库路径对不上，不猜）");
            Check(WorkerPathKit.Url("blueprints/ffffffffffffffff/" + bp + "/meta.json", Base) == null,
                "作者段与 bpId 尾段不一致 → 不转发（路径本身是拼错的）");
            Check(WorkerPathKit.Url("catalog/all/p1.json", Base) == null, "目录页不走 Worker（读侧仍是 CDN）");
            Check(WorkerPathKit.Url("blob/0123456789abcdef.bin", "") == null, "没配 Worker 基址 = 不转发（没部署时零多余请求）");
            Check(WorkerPathKit.Url("", Base) == null && WorkerPathKit.Url(null, Base) == null, "空路径不抛、不转发");
            Check(WorkerPathKit.Url("blob/0123456789abcdef.bin", Base + "/") == Base + "/bp-blob?sha=0123456789abcdef",
                "基址带尾斜杠也不会拼出双斜杠");
        }

        // ---------------- 登录态：R11「退出登录没真的退出」 ----------------

        private static void Login(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[LoginGate]");

            // 四个输入的 16 格全钉一遍。期望值是**手写的**，不是现场用同一条公式算的
            // —— 用公式算就等于把被测代码抄进断言里，那样永远绿。
            // 顺序：platform, hasUserName, everSignedIn, signOutRequested。
            bool[,] inp = new bool[16, 4];
            bool[] want = new bool[16];
            for (int i = 0; i < 16; i++)
            {
                inp[i, 0] = (i & 8) != 0;     // platformSignedIn
                inp[i, 1] = (i & 4) != 0;     // hasUserName
                inp[i, 2] = (i & 2) != 0;     // everSignedIn
                inp[i, 3] = (i & 1) != 0;     // signOutRequested
            }

            // ① 平台说登录 = 一等判据，但**签出意图优先**（v0.13.0 需求 2 改了顺序）：
            //    第 8~15 格里，凡是带「点过退出」（最低位 =1）的那几格现在必须是 false。
            //    —— 这就是作者那条「点了退出、提示已退出，用户ID 还在」的根因：
            //    SignOut() 是异步的，紧接着的轮询仍读到 true，旧顺序里 ① 先命中就把退出顶掉了。
            for (int i = 8; i < 16; i++) want[i] = true;
            for (int i = 8; i < 16; i++) if ((i & 1) != 0) want[i] = false;   // bit0 = signOutRequested
            // ④ 启动窗口（platform=0、有名、没曾登录、没点退出 = 第 4 格）：认 userName 有没有值
            //    —— 0.5.0 需求 4 那条「我已经登录了，按钮还显示未登录」就靠这一格不再回来
            want[4] = true;
            // 其余 platform=0 的七格全是 false，各自对应一条判据：
            //  第 0 格 连名字都没有 ⇒ 未登录（默认态）
            //  第 1 格 没名字但点过退出 ⇒ 未登录
            //  第 2/3 格 平台表过态（曾登录）而现在说没登录 ⇒ 信平台，不信残留名（第 3 格再加退出意图）
            //  第 5 格 有名 + 点过退出 = R11 的核心：残留的 userName 不许翻案
            //  第 6 格 有名 + 曾登录 + 平台现在说没有 = R11 的根因：0.8.0 之前正是这一格被兜底成 true
            //  第 7 格 上面几条同时成立，仍然是未登录
            want[0] = false; want[1] = false; want[2] = false; want[3] = false;
            want[5] = false; want[6] = false; want[7] = false;

            for (int i = 0; i < 16; i++)
            {
                bool got = LoginGate.Decide(inp[i, 0], inp[i, 1], inp[i, 2], inp[i, 3]);
                Check(got == want[i], "真值表第 " + i + " 格（平台=" + b(inp[i, 0]) + " 有名=" + b(inp[i, 1])
                    + " 曾登录=" + b(inp[i, 2]) + " 已点退出=" + b(inp[i, 3]) + "）应为 " + b(want[i]) + "，实得 " + b(got));
            }

            // R11 那一格的单独重申：退出之后 userName 仍有值，必须是未登录
            Check(LoginGate.Decide(false, true, false, true) == false, "点过退出 + userName 残留 = 未登录（R11）");
            // v0.13.0 需求 2 的核心那格：**平台还报登录**，但玩家点过退出 ⇒ 仍然是未登录
            Check(LoginGate.Decide(true, true, false, true) == false,
                "平台仍报登录 + 玩家点过退出 = 未登录（需求 2：异步 SignOut 期间不许把退出顶掉）");
            Check(LoginGate.Decide(true, true, true, true) == false,
                "平台报登录 + 曾登录 + 点过退出 = 未登录");
            Check(LoginGate.Decide(false, true, true, false) == false, "曾登录 + 平台现在说没有 = 未登录（不信残留名）");
            // 0.5.0 需求 4 那一格：刚进游戏、平台还没把 isUserSignedIn 置好，但 userName 已有值
            Check(LoginGate.Decide(false, true, false, false) == true, "启动窗口只见到 userName = 已登录（0.5.0 需求 4）");
            // 玩家重新点登录（SignIn 把内存位清掉）之后，平台报 true 必须能回到登录态
            Check(LoginGate.Decide(true, true, false, false) == true, "点过退出后重新登录（意图已清）= 已登录");
            Check(LoginGate.ClearPersistedSignOut(true, false) == true, "平台报登录 + 没有签出意图 = 该清盘上标记");
            Check(LoginGate.ClearPersistedSignOut(true, true) == false,
                "平台报登录但玩家还挂着签出意图 = **不许**清（否则异步 SignOut 一读就把标记洗掉，重启又复活）");
            Check(LoginGate.ClearPersistedSignOut(false, false) == false, "平台没报登录就不清标记");

            // ---- v0.13.0 需求 2 的第二格：盘上的签出标记（跨重启）----
            // 作者原话「退出登录后用户id怎么还是存在？…完全回到需要登录 paradox 账户界面之前的状态」。
            // 根因：签出意图只活在本进程内存里，重启之后 ④ 那条启动窗口兜底又被 userName 残值点亮。
            // 这一格是**跨进程**的，所以必须比 ④ 硬：盘上有签出标记时，启动窗口一律不作数。
            Check(LoginGate.Decide(false, true, false, false, true) == false,
                "盘上签出 + 启动窗口只见 userName = 未登录（需求 2：重启后不许把登录态捡回来）");
            Check(LoginGate.Decide(false, true, false, true, true) == false,
                "盘上签出 + 内存签出 = 未登录");
            Check(LoginGate.Decide(false, false, false, false, true) == false,
                "盘上签出 + 没名字 = 未登录");
            Check(LoginGate.Decide(true, true, false, true, true) == false,
                "盘上签出 + 内存签出 + 平台仍报登录 = 未登录（平台一读不许翻案；要回登录态得玩家自己点登录）");
            // 玩家重新点登录之后：内存位清掉、盘上标记也清掉，平台报 true 才回到已登录
            Check(LoginGate.Decide(true, true, false, false, false) == true, "签出标记已清 + 平台报登录 = 已登录");
            // 没有签出标记时，五参调用必须与四参调用逐格同值（新加的格子不许改动旧判据）
            for (int i = 0; i < 16; i++)
            {
                bool four = LoginGate.Decide(inp[i, 0], inp[i, 1], inp[i, 2], inp[i, 3]);
                bool five = LoginGate.Decide(inp[i, 0], inp[i, 1], inp[i, 2], inp[i, 3], false);
                Check(four == five, "五参 + 无签出标记 与 四参同值（第 " + i + " 格）");
            }
        }

        // ---------------- 面貌图：v0.12.0 需求 6 改成**矢量渲染** ----------------
        //
        // v0.11.0 那一组钉的是 ShotGate（「要不要重拍」的四条判据 + 手动模式不许抢镜头）。
        // 那一整套随截图路线一起退场了：矢量图没有相机接管、没有「拍不成」、也没有手动态，
        // 「同一块地不重画」这条判据搬进了 Workshop/VizRender.Ensure（ForRing + State 两格）。
        // 这里改成钉**渲染器本身**（VizSvg 是纯函数，能产图就能断言）。

        /// <summary>
        /// 面貌图渲染器的离线断言。钉的是作者那几句话：
        ///  · 真数据要真的进图（水、路宽、楼高/朝向）；
        ///  · 没数据不许画假（空模型出占位图、没有水就不画水）；
        ///  · 图里不许有方块字（SVG 里的字体回退链在零售版没有凭据）；
        ///  · 同一份输入 + 同一个种子必须逐字节一致（不然「同一块地不重画」这条缓存会失效）。
        /// </summary>
        private static void Viz(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[VizSvg]");

            // ---- 1. 空模型：出占位图，不许抛、不许有文字 ----
            string empty = VizSvg.Build(new CaptureModel(), 0UL);
            Check(empty.StartsWith("<svg"), "空模型也要出一张 SVG（上传屏没选区时显示的就是它）");
            Check(empty.Contains("#0d151f"), "空图的底色是面板那套深色（不是白底闪一下）");
            Check(IsAscii(empty), "图里一个非 ASCII 字符都不许有（SVG 文字没有字体凭据 ⇒ 实机全是方块）");

            // ---- v0.13.0 需求 7：三件「看得出是 3D」的事，逐条钉住 ----
            //
            // 作者原话是「完全看不清楚有什么」。放大看过之后，根因不是分辨率，而是**对比度**：
            // 两面墙只差 3~4 个色阶（像折纸）、屋顶比墙还暗（糊成一个中灰块）、路是一块纯色板。
            // 这三条都能用纯函数查出来，所以不靠人眼看截图。
            {
                CaptureModel mm = VizFixtureModel();
                string out1 = VizSvg.Build(mm, 1UL);
                // ① 屋顶必须**亮于**墙面基色（俯角 48° 下玩家主要看见屋顶）
                Check(Brightness(VizSvg.BUILDING_ROOF) > Brightness(VizSvg.BUILDING_WALL) + 20,
                    "屋顶比墙亮至少 20 个亮度级（俯视时屋顶是主体，暗了就糊成一团）");
                // ② 墙面要有明显明暗跨度：向阳/背光的系数差 ≥ 0.3
                Check(Math.Abs(VizSvg.kWallShadeMax - VizSvg.kWallShadeMin) >= 0.3,
                    "墙面的向阳/背光系数跨度 ≥ 0.3（上一版只有 0.30×lam，实拍差 3~4 个色阶 = 折纸感）");
                // ③ 水面：浅/深两端必须拉得开（否则整片水一块蓝板）
                Check(Brightness(VizSvg.WATER_SHALLOW) > Brightness(VizSvg.WATER_DEEP) + 60,
                    "水的浅滩与深水亮度差 ≥ 60（上一版两者太近，整片水一个色）");
                // ④ 宽路有中线、窄巷没有 —— 判据在代码里是 widthM >= 9
                Check(out1.Contains("#e8dfae") || out1.Contains("#d8d2b4"),
                    "够宽的路画了中线（放大能认出「这是路」而不是一块深色板）");
            }
            // ---- v0.13.0 需求 7：两种**极端尺寸**下的取景 ----
            //
            // 相机拟合一直只在小夹具（256m 见方）上验过。真实的区可以小到几十米、大到几公里，
            // 而"同一套 Fit"在两端都可能出问题：太小的区会被放大到糊（拍出来全是地形格子），
            // 太大的区会被缩到看不见（楼只剩一两个像素）。这两条是纯几何，能离线量。
            {
                foreach (var size in new[] { 40.0, 4000.0 })
                {
                    CaptureModel mm = VizFixtureModel();
                    // 把整块地按比例缩放（地形栅格、包围盒、区界一起），模拟极小/极大的区
                    double k = size / 256.0;
                    for (int i = 0; i < mm.RingX.Length; i++) { mm.RingX[i] *= k; mm.RingZ[i] *= k; }
                    mm.MinX *= k; mm.MaxX *= k; mm.MinZ *= k; mm.MaxZ *= k;
                    mm.CenterX *= k; mm.CenterZ *= k;
                    mm.TerrainStepM *= k;
                    mm.AreaM2 = mm.WidthM * mm.DepthM;
                    string extSvg = VizSvg.Build(mm, 3UL);
                    Check(extSvg.StartsWith("<svg") && extSvg.Contains("<polygon"),
                        "极端尺寸 " + (int)size + "m：仍然出得了一张有图元的图（不抛、不空白）");
                    Check(IsAscii(extSvg), "极端尺寸 " + (int)size + "m：图里仍然没有非 ASCII 字符");
                    // 节点预算：再大的区也不许把图撑到几万个图元（Cohtml 会卡）
                    int polys = CountOccurrences(extSvg, "<polygon");
                    Check(polys > 0 && polys < 20000,
                        "极端尺寸 " + (int)size + "m：图元数 " + polys + " 在预算内（< 20000）");
                }
            }

            // 亮度辅助：把 #rrggbb 折成 0..255 的感知亮度
            // （0.299/0.587/0.114 那套；只用来比大小，不需要 gamma 精度）

            // ---- 2. 有真数据的一景：水域/路宽/楼高都要真的进图 ----
            CaptureModel m = VizFixtureModel();
            string svg = VizSvg.Build(m, 1UL);
            Check(svg.StartsWith("<svg"), "有内容的模型出图");
            Check(svg.Contains("<polygon"), "图里得有图元（不是一张空画布）");
            Check(IsAscii(svg), "有内容的图同样一个非 ASCII 字符都没有");

            // 水：这份夹具的河在中部，水里应有**偏蓝**的填充；没有水的那份模型不该出现同一种蓝。
            // 判据不能直接比 WATER_DEEP/WATER_SHALLOW 两个常量：真实水深是插值出来的中间色
            // （3m 深 → shallow 与 deep 之间 25% 那个点），比常量会把「画对了」判成失败。
            // 所以判「有没有一块明显偏蓝的填充」——红通道显著低于蓝通道。
            Check(HasBluishFill(svg), "真水深要真的画出水（需求 6：河流）");
            CaptureModel dry = VizFixtureModel();
            dry.HasWater = false;
            dry.WaterDepthCm.Clear();
            string drySvg = VizSvg.Build(dry, 1UL);
            Check(!HasBluishFill(drySvg), "没有水数据的模型绝不许画水（不拿猜的当真的）");

            // 路宽：同一张图里，宽 30m 的高架与 8m 的小路宽度必须不同
            // （判据 = 图的字符数会变：宽度变了路面多边形就变。这条不精确，但能挡住「宽度被写死」那种退化）
            CaptureModel narrow = VizFixtureModel();
            for (int i = 0; i < narrow.Assets.Count; i++)
                narrow.Assets[i].NetWidthM = 4.0;
            Check(VizSvg.Build(narrow, 1UL) != svg, "路面宽度改了，画出来的图必须跟着变（宽度不是写死的常数）");

            // 楼高：把楼全拔高，图必须变（楼高真的参与渲染）
            CaptureModel tall = VizFixtureModel();
            for (int i = 0; i < tall.Objects.Count; i++)
                if (tall.Objects[i].Kind == "building") tall.Objects[i].HeightM *= 2.5;
            Check(VizSvg.Build(tall, 1UL) != svg, "楼高改了图必须跟着变（不是只画 footprint）");

            // 朝向：只转一栋楼的四元数，图必须变（需求 6：建筑方向要真）
            CaptureModel turned = VizFixtureModel();
            for (int i = 0; i < turned.Objects.Count; i++)
            {
                if (turned.Objects[i].Kind != "building") continue;
                double yaw = 0.7;
                turned.Objects[i].Qy = (float)Math.Sin(yaw * 0.5);
                turned.Objects[i].Qw = (float)Math.Cos(yaw * 0.5);
                break;
            }
            Check(VizSvg.Build(turned, 1UL) != svg, "楼转了个角度图必须跟着变（朝向真的用上了）");

            // ---- 3. 确定性：同一份输入 + 同一个种子逐字节一致 ----
            // 这条是「同一块地不重画」那张缓存的基石：不稳定的话每次重进面板图都在变。
            Check(VizSvg.Build(m, 1UL) == svg, "同一份数据 + 同一个种子 ⇒ 逐字节相同的图");
            Check(VizSvg.Build(m, 2UL) != svg, "换种子 ⇒ 图要变（换视角/换窗灯，需求 6 的「换一张」）");

            // ---- 4. 建筑没有真实尺寸时：要画成等尺寸方块，不许漏画 ----
            // 作者原话「做不到一样就方块，长度高度一样就行」。
            CaptureModel noSize = VizFixtureModel();
            for (int i = 0; i < noSize.Objects.Count; i++)
            {
                if (noSize.Objects[i].Kind != "building") continue;
                noSize.Objects[i].SizeXM = 0; noSize.Objects[i].SizeZM = 0; noSize.Objects[i].HeightM = 0;
            }
            string noSizeSvg = VizSvg.Build(noSize, 1UL);
            Check(noSizeSvg.Contains("<polygon"), "没有真实尺寸的楼照样要画（不许漏画成空白）");
            Check(noSizeSvg != svg, "有尺寸与没尺寸画出来不是同一张（说明尺寸真的在用）");
        }

        private const string WATER_DEEP = "#123c5c";
        private const string WATER_SHALLOW = "#2f7fa8";

        /// <summary>
        /// 图里有没有一块**明显偏蓝**的填充（红通道比蓝通道低 40 以上）。
        /// 地形是绿/橄榄（红≈绿≥蓝）、楼是灰（三通道接近）、路是深灰 —— 只有水会红远低于蓝。
        /// 这样判既不依赖具体色值（真实水深是插值出来的中间色），也不会被灰/绿误判。
        /// </summary>
        private static bool HasBluishFill(string svg)
        {
            foreach (System.Text.RegularExpressions.Match mm in
                System.Text.RegularExpressions.Regex.Matches(svg, "fill=\"#([0-9a-f]{6})\""))
            {
                string hex = mm.Groups[1].Value;
                int r = Convert.ToInt32(hex.Substring(0, 2), 16);
                int b = Convert.ToInt32(hex.Substring(4, 2), 16);
                if (b - r >= 40 && b >= 60) return true;
            }
            return false;
        }

        private static bool IsAscii(string s)
        {
            for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
            return true;
        }

        /// <summary>t3 用的面貌图夹具：一块有起伏、有河、有不同宽度道路、有楼有树的 32×32 格地块。</summary>
        private static CaptureModel VizFixtureModel()
        {
            CaptureModel m = new CaptureModel();
            const int n = 32;
            const double step = 8.0;
            m.TerrainNx = n; m.TerrainNy = n; m.TerrainStepM = step;
            m.TerrainOriginX = 0; m.TerrainOriginZ = 0;
            m.MinX = 0; m.MinZ = 0; m.MaxX = n * step; m.MaxZ = n * step;
            m.CenterX = n * step * 0.5; m.CenterZ = n * step * 0.5;
            m.RingX = new double[] { 0, n * step, n * step, 0 };
            m.RingZ = new double[] { 0, 0, n * step, n * step };
            m.RingY = new double[] { 0, 0, 0, 0 };
            m.RingClosed = true;

            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    double x = i * step, z = j * step;
                    double h = 8.0 * Math.Exp(-((x - 100) * (x - 100) + (z - 120) * (z - 120)) / (2 * 70.0 * 70.0));
                    m.TerrainDeltasCm.Add(CatalogKit.QuantizeCm16(h));
                    // 一条竖直的河（x 在 130~170 之间）
                    double depth = (x > 130 && x < 170) ? 3.0 : 0.0;
                    if (depth > 0) m.HasWater = true;
                    m.WaterDepthCm.Add(depth > 0 ? CatalogKit.QuantizeCm16(depth) : (short)0);
                }
            }

            int aPath = m.Asset("RoadPrefab", "Small Road", "net", 0, "");
            m.Assets[aPath].NetWidthM = 8.0;
            int aBig = m.Asset("RoadPrefab", "Large Road", "net", 0, "");
            m.Assets[aBig].NetWidthM = 30.0;
            int aBridge = m.Asset("RoadPrefab", "Large Road Elevated", "net", 0, "");
            m.Assets[aBridge].NetElevatedWidthM = 30.0;
            m.Assets[aBridge].NetSupportsBridge = true;

            // 三条横路：小路 / 大路 / 抬升 6m 的桥
            AddFixtureRoad(m, 10, 60, 240, 60, aPath, 0.0);
            AddFixtureRoad(m, 10, 140, 240, 140, aBig, 0.0);
            AddFixtureRoad(m, 10, 200, 240, 200, aBridge, 6.0);

            int aBld = m.Asset("BuildingPrefab", "Residential", "building", 0, "");
            int aTree = m.Asset("TreePrefab", "Oak", "tree", 0, "");
            for (int k = 0; k < 10; k++)
            {
                CaptureObject o = new CaptureObject();
                o.X = 30 + k * 20; o.Z = 90; o.Kind = "building";
                o.Qw = 1f;
                o.Asset = aBld;
                o.SizeXM = 14; o.SizeZM = 10; o.HeightM = 12;
                m.Objects.Add(o);
            }
            for (int k = 0; k < 20; k++)
            {
                CaptureObject o = new CaptureObject();
                o.X = 20 + k * 11; o.Z = 30; o.Kind = "tree";
                o.Qw = 1f;
                o.Asset = aTree;
                m.Objects.Add(o);
            }
            return m;
        }

        private static void AddFixtureRoad(CaptureModel m, double x1, double z1, double x2, double z2, int asset, double lift)
        {
            int i0 = m.Nodes.Count;
            CaptureNode a = new CaptureNode();
            a.X = x1; a.Z = z1; a.GroundY = 0; a.Elevation = lift; a.Qw = 1f;
            m.Nodes.Add(a);
            CaptureNode b = new CaptureNode();
            b.X = x2; b.Z = z2; b.GroundY = 0; b.Elevation = lift; b.Qw = 1f;
            m.Nodes.Add(b);
            CaptureEdge e = new CaptureEdge();
            e.StartNode = i0; e.EndNode = i0 + 1; e.Asset = asset;
            e.LengthM = Math.Sqrt((x2 - x1) * (x2 - x1) + (z2 - z1) * (z2 - z1));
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

        // ---------------- v0.13.0 需求 3：meta 预取的三条判据 ----------------

        /// <summary>
        /// <see cref="PrefetchKit"/> 的离线断言。三条判据各自对应一种「会把预取变成新卡顿源」的写法：
        /// 不去重（同一页反复排）、不封顶（飞快翻页排两百个）、只记「拉过」不记内容（点进去还得重拉）。
        /// </summary>
        private static void Prefetch(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[PrefetchKit]");

            string A = "b11111111-1111-1111-1111-111111111111-0123456789abcdef";
            string B = "b22222222-2222-2222-2222-222222222222-0123456789abcdef";
            string C = "b33333333-3333-3333-3333-333333333333-0123456789abcdef";
            Func<string, bool> valid = BlueprintId.IsValid;

            var done = new HashSet<string>();
            var queued = new HashSet<string>();

            // ① 全都要排
            var p = PrefetchKit.Plan(new[] { A, B, C }, done, queued, 40, valid);
            Check(p.Count == 3 && p[0] == A && p[1] == B && p[2] == C, "① 第一次：三张全排（且保持显示顺序）");

            // ② 已经成功的、已经在队里的都不重排
            done.Add(A);
            queued.Add(B);
            p = PrefetchKit.Plan(new[] { A, B, C }, done, queued, 40, valid);
            Check(p.Count == 1 && p[0] == C, "② 已成功(A)与已在队(B)都跳过，只排 C —— 不重复拉、不重复排");

            // ③ 封顶：room 用尽就一个都不排
            Check(PrefetchKit.Plan(new[] { A, B, C }, new HashSet<string>(), new HashSet<string>(), 0, valid).Count == 0,
                "③ room=0 时一个都不排（队列满了就别再往里塞）");
            p = PrefetchKit.Plan(new[] { A, B, C }, new HashSet<string>(), new HashSet<string>(), 2, valid);
            Check(p.Count == 2 && p[0] == A && p[1] == B, "③ room=2 时只排前两个（封顶生效，顺序不乱）");

            // ④ 脏数据：坏 id、空 id、同一页重复
            p = PrefetchKit.Plan(new[] { A, "not-a-bpid", "", A, null, B }, new HashSet<string>(), new HashSet<string>(), 40, valid);
            Check(p.Count == 2 && p[0] == A && p[1] == B, "④ 坏 id / 空 id / 重复项全部跳过，好的一张不漏");
            Check(PrefetchKit.Plan(null, done, queued, 40, valid).Count == 0, "④ null 输入 = 空计划（不抛）");

            // ⑤ 失败**不**记成功 —— 下次翻回来还要再试
            Check(PrefetchKit.ShouldMarkDone(false) == false && PrefetchKit.ShouldMarkDone(true),
                "⑤ 只有真拉到了才记「已预取」；失败下次还会再试");

            // ⑥ 软上限：超了整体清空（去重表丢了顶多重复拉一次，无限长才是问题）
            Check(PrefetchKit.ShouldResetDone(PrefetchKit.DoneMax) == false
                  && PrefetchKit.ShouldResetDone(PrefetchKit.DoneMax + 1), "⑥ 去重表超软上限才清");
            Check(PrefetchKit.ShouldResetStash(PrefetchKit.StashMax) == false
                  && PrefetchKit.ShouldResetStash(PrefetchKit.StashMax + 1), "⑥ 内容缓存超软上限才清");

            // ⑦ 兑现**只一次**：取走即删。这一条是「预取到底有没有用」的唯一凭据 ——
            //    如果取走不删，第二张点进去还会命中一份旧内容（而它可能已经被重新上传过）。
            var stash = new Dictionary<string, string>();
            stash[A] = "docA";
            string got;
            Check(PrefetchKit.Take(stash, A, out got) && got == "docA", "⑦ 预取过的：能兑现（内容是那份 meta）");
            Check(stash.Count == 0, "⑦ 兑现之后缓存里就没它了（只兑现一次）");
            Check(!PrefetchKit.Take(stash, A, out got) && got == null, "⑦ 再取一次拿不到（不会再命中旧内容）");
            Check(!PrefetchKit.Take(stash, null, out got) && !PrefetchKit.Take(null, A, out got),
                "⑦ null 缓存 / null id 都不抛，返回 false");
        }

        // ---------------- v0.13.0 需求 7：地形按区多边形裁剪（那条锯齿的修法） ----------------

        /// <summary>
        /// <see cref="VizSvg.ClipToRing"/> 的逐形状断言。
        ///
        /// 为什么单列一组：作者那句「区域边界的锯齿感太严重了」的修法就是它 —— 上一版只画「格心在区内」
        /// 的整格，边界必然是一串 8m 台阶；裁剪之后边界才是区界本身。而裁剪写错的两种表现都很安静：
        /// 「整块地不见了」（裁没了）或「区外也画出来了」（方向判反）。两种都只能靠断言抓。
        /// </summary>
        private static void Clip(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[ClipToRing]");

            double[] outX = new double[12], outZ = new double[12];
            // 区界：100×100 的正方形
            double[] rx = { 0, 100, 100, 0 };
            double[] rz = { 0, 0, 100, 100 };

            // ① 完全在里：原样返回四边形，面积不变
            double[] qx = { 20, 40, 40, 20 }, qz = { 20, 20, 40, 40 };
            int n = VizSvg.ClipToRing(qx, qz, 4, rx, rz, outX, outZ);
            Check(n == 4 && Math.Abs(Area(outX, outZ, n) - 400d) < 1e-6, "完全在区内：四边形原样保留（面积 400）");

            // ② 完全在外：0 个顶点
            double[] ox = { 200, 240, 240, 200 }, oz = { 200, 200, 240, 240 };
            Check(VizSvg.ClipToRing(ox, oz, 4, rx, rz, outX, outZ) == 0, "完全在区外：一个顶点都不留");

            // ③ 跨边界：一半在里一半在外 → 面积正好一半
            double[] sx2 = { 80, 120, 120, 80 }, sz2 = { 20, 20, 40, 40 };
            n = VizSvg.ClipToRing(sx2, sz2, 4, rx, rz, outX, outZ);
            Check(n >= 3 && Math.Abs(Area(outX, outZ, n) - 400d) < 1e-6,
                "跨边界：裁出来正好是被包住的那一半（面积 400，不是全有也不是全无）");

            // ④ 环反向（顺时针）必须给同样的结果 —— 环向由鞋带公式判，调用方不用管
            double[] rrx = { 0, 0, 100, 100 }, rrz = { 0, 100, 100, 0 };
            n = VizSvg.ClipToRing(sx2, sz2, 4, rrx, rrz, outX, outZ);
            Check(n >= 3 && Math.Abs(Area(outX, outZ, n) - 400d) < 1e-6, "环是顺时针也给同一块（方向无关）");

            // ⑤ 退化输入：环点数不足 / 输出缓冲太小 —— 一律返回 0，绝不越界写
            Check(VizSvg.ClipToRing(qx, qz, 4, new double[] { 0, 1 }, new double[] { 0, 1 }, outX, outZ) == 0,
                "环只有两点 = 不裁（返回 0，不抛）");
            double[] tinyX = new double[4], tinyZ = new double[4];
            Check(VizSvg.ClipToRing(qx, qz, 4, rx, rz, tinyX, tinyZ) == 0, "输出缓冲太小 = 放弃这一格（宁缺不越界）");
            Check(VizSvg.ClipToRing(null, null, 4, rx, rz, outX, outZ) == 0, "null 输入 = 0，不抛");

            // ⑥ 凹多边形（L 形区）——**这一条是「只裁局部边」那个修法的验收**。
            // L：底边整条 100×40，再往上是左侧 40×60 的竖条。旧版拿整条环跑 SH 时，
            // 「底边的延长线」会把竖条上段（z>40）当成区外整块切掉 —— 地形上就是莫名其妙的空洞。
            double[] lx = { 0, 100, 100, 40, 40, 0 };
            double[] lz = { 0, 0, 40, 40, 100, 100 };
            double[] notchX = { 10, 25, 25, 10 }, notchZ = { 60, 60, 75, 75 };   // 竖条上段、离所有边都远
            n = VizSvg.ClipToRing(notchX, notchZ, 4, lx, lz, outX, outZ);
            Check(n == 4 && Math.Abs(Area(outX, outZ, n) - 225d) < 1e-6,
                "凹多边形：竖条上段那块**必须原样保留**（面积 225）—— 旧版会被远处的边误裁");
            double[] outNotchX = { 60, 80, 80, 60 }, outNotchZ = { 60, 60, 80, 80 };   // 凹口里（真在区外）
            Check(VizSvg.ClipToRing(outNotchX, outNotchZ, 4, lx, lz, outX, outZ) == 0,
                "凹多边形：凹口里那块（真在区外）一个顶点都不留");
            double[] bottomX = { 50, 70, 70, 50 }, bottomZ = { 10, 10, 30, 30 };      // 底边条里（真在区内）
            n = VizSvg.ClipToRing(bottomX, bottomZ, 4, lx, lz, outX, outZ);
            Check(n == 4 && Math.Abs(Area(outX, outZ, n) - 400d) < 1e-6, "凹多边形：底边条里那块原样保留");
        }

        /// <summary>数子串出现次数（只用于图元预算这类断言）。</summary>
        private static int CountOccurrences(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle)) return 0;
            int n = 0, i = 0;
            while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
            return n;
        }

        /// <summary>把 #rrggbb 折成 0..255 的感知亮度（测试里只用来比大小）。</summary>
        private static double Brightness(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex[0] != '#' || hex.Length < 7) return 0d;
            int r = Convert.ToInt32(hex.Substring(1, 2), 16);
            int g = Convert.ToInt32(hex.Substring(3, 2), 16);
            int b = Convert.ToInt32(hex.Substring(5, 2), 16);
            return 0.299 * r + 0.587 * g + 0.114 * b;
        }

        /// <summary>鞋带公式（绝对值）。测试里只用来比面积，不参与生产逻辑。</summary>
        private static double Area(double[] xs, double[] zs, int n)
        {
            double a = 0d;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                a += xs[i] * zs[j] - xs[j] * zs[i];
            }
            return Math.Abs(a) * 0.5d;
        }

        // ---------------- 选图收口：R12（白名单 / 去重 / 封顶） ----------------

        private static void Shots(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[ShotPickKit]");

            Check(ShotPickKit.IsImage("D:\\a\\b.png") == true, "png 收");
            Check(ShotPickKit.IsImage("D:\\a\\b.jpg") == true, "jpg 收");
            Check(ShotPickKit.IsImage("D:\\a\\b.JPEG") == true, "大写扩展名一样收");
            Check(ShotPickKit.IsImage("D:\\a\\b.txt") == false, "txt 丢（对话框能选进来，仓库会整张拒收）");
            Check(ShotPickKit.IsImage("D:\\a\\b.exe") == false, "exe 丢");
            Check(ShotPickKit.IsImage("D:\\a\\b.svg") == false, "svg 丢：模组自己画的示意走另一条路，不从这儿进");
            Check(ShotPickKit.IsImage("D:\\a\\noext") == false, "没扩展名丢");
            Check(ShotPickKit.IsImage("D:\\a\\") == false, "目录串丢");
            Check(ShotPickKit.IsImage("") == false, "空串丢");
            Check(ShotPickKit.IsImage(null) == false, "null 丢且不抛");

            string[] nine = {
                "D:\\p\\1.png", "D:\\p\\2.png", "D:\\p\\3.png", "D:\\p\\4.png", "D:\\p\\5.png",
                "D:\\p\\6.png", "D:\\p\\7.png", "D:\\p\\8.png", "D:\\p\\9.png",
            };
            string[] got = ShotPickKit.Accept(nine, 7);
            Check(got.Length == 7, "一次选 9 张只收 7 张（schema 的 screenshots 封顶）");
            Check(got[0] == "D:\\p\\1.png" && got[6] == "D:\\p\\7.png", "收下的就是玩家选的前 7 张，顺序不动");
            Check(ShotPickKit.Dropped(nine, 7) == 2, "界面上那句「2 张没用上」要报得出来");

            string[] dup = { "D:\\p\\a.PNG", "d:\\p\\a.png", "D:\\p\\b.png" };
            got = ShotPickKit.Accept(dup, 7);
            Check(got.Length == 2, "同一张图选到两次只占一个槽（Windows 路径大小写不敏感）");

            string[] mixed = { "D:\\p\\1.png", "D:\\p\\notes.txt", "D:\\p\\2.jpg", "D:\\p\\boot.exe", "D:\\p\\3.jpeg" };
            got = ShotPickKit.Accept(mixed, 7);
            Check(got.Length == 3, "混进来的一串里只收三种图片扩展名");
            Check(got[0] == "D:\\p\\1.png" && got[1] == "D:\\p\\2.jpg" && got[2] == "D:\\p\\3.jpeg", "混选之后的顺序仍是玩家选的顺序");
            Check(ShotPickKit.Dropped(mixed, 7) == 2, "被白名单丢掉的也算「没用上」，一句话不说清就是假话");

            Check(ShotPickKit.Accept(null, 7).Length == 0, "null 不抛，回空数组");
            Check(ShotPickKit.Accept(new string[0], 7).Length == 0, "空选择回空数组");
            Check(ShotPickKit.Accept(nine, 0).Length == 0, "剩余额度 0 时一张都不收（封面占满时就是这个态）");
            Check(ShotPickKit.Accept(nine, -1).Length == 0, "负数当 0 处理，不抛");
            Check(ShotPickKit.Dropped(null, 7) == 0, "null 的丢弃数是 0 而不是抛");
            Check(ShotPickKit.Dropped(mixed, 0) == 5, "额度 0：非空条目全算没用上");
            Check(ShotPickKit.kExtensions.Length == 3 && ShotPickKit.DEFAULT_MAX == 7, "白名单三种 / 默认封顶 7（与 UploadService 同值）");
        }

        private static string b(bool v) { return v ? "1" : "0"; }

        // ---------------- v0.11.0 需求 3：评论区三条判据 ----------------

        /// <summary>造一条帖子。Arrange 吃的就是这玩意儿，所以造它的那点样板只写一处。</summary>
        private static PostKit.Post P(string id, string parent, int likes, string created)
        {
            PostKit.Post p = new PostKit.Post();
            p.Id = id; p.ParentId = parent ?? string.Empty; p.Likes = likes; p.CreatedAt = created ?? string.Empty;
            p.AuthorId = "author-" + id; p.AuthorName = "玩家" + id; p.Body = "正文-" + id;
            return p;
        }

        private static void Posts(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[PostKit]");

            // ---- ① 排序：点赞数降序 → 最近回复时间降序 → 创建时间降序 ----
            // 这一组全部手写期望序列。用「现场再算一遍」的断言等于把被测代码抄进测试，那样永远绿。
            DateTime now = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
            string Now = Iso(now);

            // a：3 赞 · b：5 赞 · c：3 赞但刚刚有人回 · d：3 赞且无人回（早）· e：3 赞且无人回（晚）
            PostKit.Post a = P("a", null, 3, Iso(now.AddMinutes(-90)));
            PostKit.Post b = P("b", null, 5, Iso(now.AddMinutes(-2000)));
            PostKit.Post c = P("c", null, 3, Iso(now.AddMinutes(-500)));
            PostKit.Post rc = P("rc", "c", 0, Iso(now.AddMinutes(-2)));         // 把 c 顶上去的那条回复
            PostKit.Post d = P("d", null, 3, Iso(now.AddMinutes(-700)));
            PostKit.Post e = P("e", null, 3, Iso(now.AddMinutes(-10)));
            List<PostKit.Post> top = PostKit.Arrange(new[] { a, b, c, d, e, rc }, Now);

            Check(top.Count == 5, "六条帖子里只出来五个顶层（rc 挂到 c 下面，不是自己也当一条）");
            Check(IdAt(top, 0) == "b", "第一级判据 = 点赞数：5 赞的那条在最前");
            Check(IdAt(top, 1) == "c", "同为 3 赞时，刚有人回复的那条顶上来（第二级 = 最近回复时间）");
            Check(IdAt(top, 2) == "e", "3 赞且都没回复时，新的在前的（第三级 = 创建时间降序）");
            Check(IdAt(top, 3) == "a" && IdAt(top, 4) == "d", "剩下的按创建时间降序收尾");
            Check(c.LatestReplyAt == rc.CreatedAt, "最近回复时间取的是**回复**的时间，不是本条的时间");

            // 回复自己按时间升序（对话要有先后读法），且不受点赞影响：
            PostKit.Post parent = P("p", null, 1, Iso(now.AddMinutes(-100)));
            PostKit.Post rNew = P("rNew", "p", 99, Iso(now.AddMinutes(-3)));
            PostKit.Post rOld = P("rOld", "p", 1, Iso(now.AddMinutes(-60)));
            top = PostKit.Arrange(new[] { parent, rNew, rOld }, Now);
            Check(top.Count == 1, "两条回复都不占顶层名额");
            Check(parent.Replies.Count == 2, "回复数对得上");
            Check(parent.Replies[0].Id == "rOld" && parent.Replies[1].Id == "rNew", "回复按时间**升序**（99 赞也不插队）");

            // 脏数据：parentId 指向不存在的帖子 → 当顶层，不丢（服务端 tombstone 与缓存版本不一致是常态）
            top = PostKit.Arrange(new[] { P("x", "nope", 0, Iso(now)) }, Now);
            Check(top.Count == 1 && top[0].Id == "x", "找不到父亲的回复当顶层显示，绝不凭空吞掉玩家的发言");
            // 二级回复（回复的回复）：Worker 压平成一轮，但缓存串了/旧数据可能出现。界面只渲染一层，
            // 真挂上去它就会消失 —— 所以当顶层。
            PostKit.Post pTop = P("pTop", null, 0, Iso(now.AddMinutes(-10)));
            PostKit.Post sub = P("sub", "pTop", 0, Iso(now.AddMinutes(-5)));
            PostKit.Post deep = P("deep", "sub", 0, Iso(now.AddMinutes(-1)));
            top = PostKit.Arrange(new[] { pTop, sub, deep }, Now);
            Check(top.Count == 2, "「回复的回复」当顶层（挂进二层子表就会从界面上消失）");
            Check(pTop.Replies.Count == 1 && pTop.Replies[0].Id == "sub", "一层回复照常挂");
            // 自引用（parentId == 自己的 id）：不能挂到自己下面，也不能丢
            top = PostKit.Arrange(new[] { P("s", "s", 0, Iso(now)) }, Now);
            Check(top.Count == 1, "自己当自己父亲的脏数据当顶层，不丢也不死循环");
            // 重复 id / 空 id / 超长 id 都进不了列表
            top = PostKit.Arrange(new[] { P("dup", null, 0, Iso(now)), P("dup", null, 7, Iso(now)),
                P("", null, 0, Iso(now)), P(new string('L', 65), null, 0, Iso(now)) }, Now);
            Check(top.Count == 1 && top[0].Likes == 0, "同 id 只留第一条、空 id 与超长 id 都不收");
            // 回复封顶：留最新的 50 条，不是最老的 50 条
            List<PostKit.Post> many = new List<PostKit.Post>();
            PostKit.Post host = P("host", null, 0, Iso(now.AddHours(-24)));
            many.Add(host);
            for (int i = 0; i < 60; i++) many.Add(P("m" + i.ToString("D2"), "host", 0, Iso(now.AddMinutes(i))));
            top = PostKit.Arrange(many, Now);
            Check(host.Replies.Count == PostKit.MAX_REPLIES, "一帖最多挂 50 条回复（JSON 要有上限）");
            Check(host.Replies[host.Replies.Count - 1].Id == "m59", "封顶时留的是**最新**那段对话");

            // ---- ② 正文清洗：控制字符 / 换行 / 截断，全是实测会撞上的东西 ----
            Check(PostKit.CleanComment("你好\r\n世界", 0) == "你好\n世界", "\\r 丢掉、\\n 留着（Cohtml 按 \\n 折行）");
            Check(PostKit.CleanComment("前\u0000中\u0001后\u007F尾", 0) == "前中后尾",
                "输入法混进来的控制字符直接丢：留一个 U+0000 进 JSON，前端整块解析失败 = 评论区整片空白");
            Check(PostKit.CleanComment("A\u2028B\u2029C", 0) == "A\nB\nC", "U+2028/U+2029 也当换行处理");
            Check(PostKit.CleanComment("行一\n\n\n\n行二", 0) == "行一\n行二", "连续四个换行压成一个（不许挖出空白坑）");
            Check(PostKit.CleanComment("  \n  开头有空白 \n\n", 0) == "开头有空白", "首尾的空白与换行都剃掉");
            Check(PostKit.CleanComment("   ", 0) == "", "整条都是空白 = 空串 = 不该发出去");
            Check(PostKit.CleanComment(null, 0) == "" && PostKit.CleanComment("", 0) == "", "null 与空串都不抛，回空串");
            string long600 = new string('字', 600);
            Check(PostKit.CleanComment(long600, 0).Length == PostKit.MAX_BODY, "默认上限 300 字（与 Worker 同值）");
            Check(PostKit.CleanComment(long600, 50).Length == 50, "可以按更小的上限截（回复与评论共用这条）");
            // 按**洗过之后**截：前面有 200 个控制字符时，不该把它们算进长度把正文砍掉
            string padded = new string('\u0001', 200) + new string('字', 290);
            Check(PostKit.CleanComment(padded, 300).Length == 290, "控制字符不占字数：按洗过之后的长度截，玩家贴的正文不该被它们吃掉");

            // ---- ③ 点赞名单：计数去重 + 「我点过没有」 ----
            bool likedByMe;
            Check(PostKit.CountLikes(new[] { "u1", "u2", "u3" }, "u2", out likedByMe) == 3 && likedByMe,
                "三个人的名单里我在 = 3 个赞且点亮");
            Check(PostKit.CountLikes(new[] { "u1", "u1", "u1" }, "u9", out likedByMe) == 1 && !likedByMe,
                "同一个人出现三次只算一个人（最容易写错的一格：拿名单长度当人数，连点就刷数字）");
            Check(PostKit.CountLikes(new[] { "u1", "", null, "u2" }, "u1", out likedByMe) == 2 && likedByMe,
                "名单里的空项跳过，不占人数");
            Check(PostKit.CountLikes(null, "u1", out likedByMe) == 0 && !likedByMe, "null 名单不抛，回 0");
            Check(PostKit.CountLikes(new[] { "U1" }, "u1", out likedByMe) == 1 && !likedByMe,
                "id 按**序号**比较（大小写不同就是两个人，Ordinal 而不是 Ignorable）");

            // ---- ④ 相对时间的单位令牌必须与 BrowseKit 那一套逐字符相同 ----
            // 否则 AGO_* 那六条 12 语种的词条就不够用，界面会露出没配过的键。
            // 每档取一个「一定落在这一档中间」的偏移秒数（边界值由下面几条单独钉）。
            int n; string unit;
            string[] units = { "now", "min", "hour", "day", "month", "year" };
            int[] secs = { 3, 5 * 60 + 20, 3 * 3600 + 400, 2 * 86400 + 3000, 65 * 86400, 740 * 86400 };
            int[] wantN = { 0, 5, 3, 2, 2, 2 };
            for (int i = 0; i < units.Length; i++)
            {
                string when = Iso(now.AddSeconds(-secs[i]));
                string bkUnit; int bkN;
                bool okBk = BrowseKit.AgoParts(when, now, out bkUnit, out bkN);
                int pn; string pu;
                bool okPk = PostKit.RelativeTime(when, now, out pn, out pu);
                Check(okPk && okBk && pu == bkUnit && pu == units[i],
                    "档位令牌两边一致：" + units[i] + "（PostKit=" + pu + " / BrowseKit=" + bkUnit + "）");
                Check(pn == wantN[i] && bkN == wantN[i],
                    units[i] + " 那一档的数值两边一样（" + wantN[i] + "，实得 " + pn + " / " + bkN + "）");
            }
            Check(PostKit.RelativeTime(Iso(now.AddSeconds(-30)), now, out n, out unit) && n == 0 && unit == "now",
                "客户端时钟比服务端快（未来 30 秒）也不许显示「-30 秒前」，一律归 now");
            Check(PostKit.RelativeTime("不是时间", now, out n, out unit) == false, "脏时间返回 false = 界面那格空着");
            Check(PostKit.RelativeTime(Iso(now.AddMinutes(-7)), now, out n, out unit) && n == 7 && unit == "min", "7 分钟前 = (7, min)");
            Check(PostKit.RelativeTime(Iso(now.AddDays(-400)), now, out n, out unit) && n >= 1 && unit == "year", "400 天前按年讲且不小于 1");
            // 上限三条常量与 Worker 那份对齐（不一样就会「客户端收了、服务端丢了」）
            Check(PostKit.MAX_BODY == 300 && PostKit.MAX_TOP == 200 && PostKit.MAX_REPLIES == 50,
                "三条上限与 worker/README.md 同值：300 / 200 / 50");
        }

        /// <summary>ISO8601（Worker 那份就是这种串）：固定格式，不受本机 culture 影响。</summary>
        private static string Iso(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string IdAt(List<PostKit.Post> list, int i)
        {
            return i >= 0 && i < list.Count ? list[i].Id : "«越界»";
        }
    }
}
