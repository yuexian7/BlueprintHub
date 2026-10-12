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

        // ---------------- 面貌图调度：R15「不要自动重新渲染」+ B3「换一幅不必重采」 ----------------

        private static void Viz(Action<bool, string> Check)
        {
            Console.WriteLine();
            Console.WriteLine("[VizGate]");

            // NeedsImage：只有「ready + 有地址 + 同一块地 + 文件还在」四条同时成立才不重画
            Check(VizGate.NeedsImage("ready", true, true, true) == false, "同一块地的现成图：重开表单不重画（R15）");
            Check(VizGate.NeedsImage("loading", true, true, true) == true, "还没画完当然要发起");
            Check(VizGate.NeedsImage("error", true, true, true) == true, "上一幅失败：允许再来一次");
            Check(VizGate.NeedsImage("ready", false, true, true) == true, "没有可挂的地址：重画");
            Check(VizGate.NeedsImage("ready", true, false, true) == true, "换了一块地：必须重画，不能拿别处的图骗人");
            Check(VizGate.NeedsImage("ready", true, true, false) == true, "文件被 PurgeTemp/PruneOld 收走了：重画");
            Check(VizGate.NeedsImage("", true, true, true) == true, "状态为空串（开机初值）：发起第一幅");

            // NeedsRecapture：换种子只重画 SVG，数据没变就不该重跑采集
            Check(VizGate.NeedsRecapture(true, true, false) == false, "同区 + 缓存命中 + 没过期：不重采（B3，连点「换一幅」不卡）");
            Check(VizGate.NeedsRecapture(false, true, false) == true, "缓存是空的：采");
            Check(VizGate.NeedsRecapture(true, false, false) == true, "缓存是别的区的：采（区界被动过 / 换了区）");
            Check(VizGate.NeedsRecapture(true, true, true) == true, "缓存过期：照实重采，不拿几分钟前的图充新");
            Check(VizGate.NeedsRecapture(false, false, true) == true, "三条全不成立：采");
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
    }
}
