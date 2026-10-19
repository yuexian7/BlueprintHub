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

            // ① 平台说登录 = 唯一一等判据：后面三位怎么组合都是 true（第 8~15 格，platform 是最高那一位）
            for (int i = 8; i < 16; i++) want[i] = true;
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
            Check(LoginGate.Decide(false, true, true, false) == false, "曾登录 + 平台现在说没有 = 未登录（不信残留名）");
            // 0.5.0 需求 4 那一格：刚进游戏、平台还没把 isUserSignedIn 置好，但 userName 已有值
            Check(LoginGate.Decide(false, true, false, false) == true, "启动窗口只见到 userName = 已登录（0.5.0 需求 4）");
            // 退出之后又登录：平台重新报 true 时必须能回到登录态（①），且那一格要把退出位清掉，否则下次轮询又掉回未登录
            Check(LoginGate.Decide(true, true, false, true) == true, "退出位还挂着但平台重新报登录 = 已登录");
            Check(LoginGate.ClearSignOutIntent(true, true) == true, "平台报登录 + 有退出意图 = 该清退出位");
            Check(LoginGate.ClearSignOutIntent(false, true) == false, "只有残留名不许自己清退出位（否则 R11 复活）");
            Check(LoginGate.ClearSignOutIntent(true, false) == false, "没有退出意图就不存在清不清");
        }

        // ---------------- 实拍面貌图调度：v0.11.0 需求 6 ----------------

        private static void Viz(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[ShotGate]");

            // NeedsShot：只有「ready + 有地址 + 同一块地 + 文件还在」四条同时成立才不重拍
            Check(ShotGate.NeedsShot("ready", true, true, true) == false, "同一块地的现成图：重开表单不重拍（R15 口径延续）");
            Check(ShotGate.NeedsShot("wait", true, true, true) == true, "还没拍完当然要发起");
            Check(ShotGate.NeedsShot("failed", true, true, true) == true, "上一幅失败：允许再来一次");
            Check(ShotGate.NeedsShot("ready", false, true, true) == true, "没有可挂的地址：重拍");
            Check(ShotGate.NeedsShot("ready", true, false, true) == true, "换了一块地：必须重拍，不能拿别处的图骗人");
            Check(ShotGate.NeedsShot("ready", true, true, false) == true, "文件被 PurgeTemp/PruneOld 收走了：重拍");
            Check(ShotGate.NeedsShot("", true, true, true) == true, "状态为空串（开机初值）：发起第一幅");
            // 与旧 VizGate 唯一的语义增量：手动模式是玩家刻意停留的地方，自动路径永远不许覆盖它
            Check(ShotGate.NeedsShot("manual", false, false, false) == false, "玩家正在自己拍：Ensure 不许抢走镜头");
            Check(ShotGate.NeedsShot("manual", true, true, true) == false, "手动态就算一切齐全也不重拍（那条路归玩家）");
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
