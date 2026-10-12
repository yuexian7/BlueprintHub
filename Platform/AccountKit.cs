using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Colossal.PSI.Common;
using Colossal.PSI.PdxSdk;

namespace BlueprintHub.Platform
{
    /// <summary>
    /// 官方登录态的只读门面（0.4.0 需求 4：面板右上角那颗按钮 = 个人资料）。
    ///
    /// 三条纪律，都是之前定死的：
    ///  · **不碰凭据**：登录一律交给游戏自己的登录流程（`PlatformManager.SignIn(SignInOptions.WithUI, …)`），
    ///    本模组不采集、不传输、不保存任何账号密码或 token（v0.1.0 需求 1 的那处偏离，理由：收密码等于自建钓鱼面）。
    ///  · **不用账号头像**（0.8.0 需求 8）：按钮上画的是**玩家自己署名的首字母**，
    ///    所以这里连 `GetAvatar` 都不再调 —— 少一条网络路径，也让界面上出现的每个像素都来自玩家自己写的东西。
    ///    老版本存下来的那张 PNG 由 <see cref="DeleteAvatar"/> 在登出与卸载时清掉，不留隐私尾巴。
    ///  · **任何异常都只进日志**：账号面不可用最多让按钮退回显示「登录」，不许把面板带崩。
    ///
    /// FACT（取证见 research/api-PlatformManager.txt）：
    ///  · `PlatformManager.instance.isUserSignedIn`（:190）、`userName`（:192）、
    ///    `SignIn(SignInOptions, Action&lt;Task&gt;)`（:1181）、**`SignOut()`（:785，0.8.0 需求 9 的登出走这条）**
    ///  · `SignInOptions { None, Silent, AllowGuests, WithUI }`（ilspycmd Colossal.PSI.Common.dll）
    /// </summary>
    public static class AccountKit
    {
        /// <summary>
        /// 0.7.0 及以前把平台头像拉下来写进临时目录给按钮用；0.8.0 需求 8 换成「纯色底 + 署名首字母」之后
        /// 这条路整个撤掉了。留下的只是**文件名与删除动作**：老版本装过的机器上那张 PNG 得在卸载时被清掉，
        /// 不然模组没了、模组抓下来的账号图片还留在玩家临时目录里（那是隐私上的尾巴，也是需求 9 明令不许有的）。
        /// </summary>
        public const string AvatarFile = "account-avatar.png";

        public static bool LoggedIn { get; private set; }

        static float s_NextCheck = -1f;

        // 判据的两格记忆（真值表在 Bpc/LoginGate，离线钉着）：
        //  · s_EverSignedIn —— 平台在本次会话里有没有亲口报过一次「已登录」。
        //  · s_SignOutRequested —— 玩家有没有从模组里点过退出（点登录会清零）。
        // 只有这两格加上 userName 的**存在性**参与判断；账号名本身照旧不进面板、不进仓库、不进日志（需求 1）。
        static bool s_EverSignedIn;
        static bool s_SignOutRequested;

        /// <summary>
        /// 由桥层 getter 每帧带一次，内部限流到 2 秒一次：登录状态是外部事件，读它要花钱（跨程序集属性），
        /// 而 getter 是**每帧**跑的，不能每帧去读。
        /// </summary>
        public static void Tick()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (s_NextCheck > 0f && now < s_NextCheck) return;
            s_NextCheck = now + 2f;

            bool platform = false;
            bool named = false;
            try
            {
                if (PlatformManager.instance != null)
                {
                    platform = PlatformManager.instance.isUserSignedIn;
                    // FACT：isUserSignedIn => m_PrincipalUserBackend?.isUserSignedIn ?? false（api-PlatformManager.txt:190），
                    // 而同一个 backend 还暴露 `userName`（:192）—— PdxSdk 登录完成与 backend 交接之间有先后，
                    // 所以启动窗口里可能「名字有了、状态位还没置」。**只取有没有值，值不外泄。**
                    // 0.10.0 R11：这条兜底从「无条件 or」改成交给 LoginGate 判窗口 ——
                    // 无条件 or 的代价就是作者点名的症状：SignOut() 之后 userName 往往仍有值，
                    // LoggedIn 被永久钉在 true，按钮与个人页全是登录态，玩家以为「退出登录没退出」。
                    try { named = !string.IsNullOrEmpty(PlatformManager.instance.userName); }
                    catch (Exception) { /* 读不到就当没有名字，维持平台那份判断 */ }
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("isUserSignedIn: " + ex.GetType().Name); }

            // 平台亲口报登录：那一次退出就成了过去式（玩家可能在 Paradox 那边重新登过）。
            if (platform)
            {
                s_EverSignedIn = true;
                s_SignOutRequested = false;
            }

            bool on = Bpc.LoginGate.Decide(platform, named, s_EverSignedIn, s_SignOutRequested);

            if (on != LoggedIn)
            {
                LoggedIn = on;
                // 判据出处进日志：实机被问「到底退出了没有」时，这一行就是证据，不用猜。
                BlueprintHubMod.log.Info("账号状态：" + (on ? "已登录" : "未登录")
                    + "（平台=" + (platform ? "1" : "0")
                    + " 有名=" + (named ? "1" : "0")
                    + " 曾登录=" + (s_EverSignedIn ? "1" : "0")
                    + " 已点退出=" + (s_SignOutRequested ? "1" : "0") + "）");
                if (!on) DeleteAvatar();           // 登出：把上一版可能留下的那张 PNG 删掉
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
            }
        }

        /// <summary>
        /// 退出登录（0.10.0 R11 把它从桥层挪到这一层）：平台登出 + 记下落子。
        ///
        /// FACT（research/api-PlatformManager.txt:785）：<c>PlatformManager.SignOut()</c> 是 public async Task，
        /// 它转给 <c>m_PrincipalPlatform.SignOut()</c> —— 也就是说这是**整个游戏的**平台登出，不是模组自己的会话，
        /// 界面上那句确认文案必须与这个事实一致（我们不能假装只退了模组）。
        /// 记 <c>s_SignOutRequested</c> 的理由见 <see cref="Bpc.LoginGate"/>：平台退出后 userName 常常仍有残留，
        /// 那条兜底会把登录态钉回去，而「玩家刚刚明确要求退出」是只有我们知道的上下文。
        /// </summary>
        /// <returns>true = 调用成功（登出的最终状态仍由 <see cref="Tick"/> 读平台确认）。</returns>
        public static bool SignOut()
        {
            try
            {
                if (PlatformManager.instance == null) return false;
                s_SignOutRequested = true;
                var t = PlatformManager.instance.SignOut();
                s_NextCheck = -1f;                                  // 外部事件：下一帧就重读，别等满 2 秒
                if (t != null) t.ContinueWith(x =>
                {
                    if (x.IsFaulted) BlueprintHubMod.log.Warn("SignOut 任务异常");
                    s_NextCheck = -1f;
                    Systems.UI.BlueprintHubUISystem.BumpIfAny();
                });
                Bump();
                return true;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("SignOut: " + ex.GetType().Name + " " + ex.Message);
                return false;
            }
        }

        static void Bump()
        {
            try { Systems.UI.BlueprintHubUISystem.BumpIfAny(); } catch (Exception) { }
        }

        /// <summary>
        /// 点「登录」：把玩家交给游戏自己的登录流程，我们只负责调用与观察结果。
        ///
        /// 0.5.0 需求 4 改掉的一件事：已登录时**不再**去打平台的资料页。
        /// 原来这里会调 `psi.ShowModsUIProfilePage()`（FACT：Colossal.PSI.PdxSdk 里它就是打开游戏的 Mods→Profile 那一屏），
        /// 玩家看到的却是「Paradox 的账号页」，而模组自己的个人页在需求 4 里已经画好了 ——
        /// 那颗按钮现在的分工是：未登录 → 走这条登录流程；已登录 → 前端发 cmd("profile") 进模组页，根本不进这个方法。
        /// 留一个 return 是为了兜住「前端时序没跟上、已登录还点了 account」这种情况：什么都不做，比跳错地方好。
        /// </summary>
        public static void SignIn()
        {
            try
            {
                if (PlatformManager.instance == null) return;
                if (LoggedIn) return;
                // R11 的另一半：玩家重新点登录 = 上一次「退出」的上下文作废。
                // 不清这一格会怎样：登录流程走到一半时 isUserSignedIn 还是 false，而 LoginGate 第 ② 条会因此
                // 一直判「未登录」，玩家看到的就是「点了登录没反应」。
                s_SignOutRequested = false;
                var t = PlatformManager.instance.SignIn(SignInOptions.WithUI, null);
                // 需求 9：点登录之后要**自动**把登录数据读回来。
                // 限流本来是 2 秒一跳（getter 每帧跑，不能每帧去读跨程序集属性），
                // 这里把窗口清零 + 挂一个完成回调，两条路都会自己把状态带回来，不需要玩家再点第二次。
                s_NextCheck = -1f;
                if (t != null) Observe(t);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("SignIn: " + ex.GetType().Name + " " + ex.Message); }
        }

        static void Observe(Task<SignInFlags> task)
        {
            task.ContinueWith(t =>
            {
                if (t.IsFaulted) BlueprintHubMod.log.Warn("SignIn 任务异常");
                // 平台侧登录完成的这一刻是登录态最可能变化的时刻：把限流清零，让下一次 Tick 立刻读
                s_NextCheck = -1f;
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
            });
        }

        // ---------------- 老版本那张头像的清理 ----------------
        //
        // 0.8.0 需求 8 把头像换成「纯色底 + 署名首字母」，这一层不再向平台要任何图片：
        //  · 少一条 GetAvatar 的网络/回调路径（性能与卸载安全两条红线都轻一点）；
        //  · 界面上出现的是玩家自己起的名字的首字母，不是他的账号头像 —— 与「玩家账号不对外展示」这条更一致。
        // 但**删除动作必须留着**：0.5.5~0.7.0 装过的机器上，%TEMP%\BlueprintHub 里可能还躺着一张
        // account-avatar.png。模组卸载后那是一张没人认领的账号图片，属于必须扫掉的尾巴（需求 9）。

        /// <summary>模组卸载 / 游戏退出 / 登出时调一次：删掉老版本可能留下的那张账号头像。</summary>
        public static void DeleteAvatar()
        {
            try
            {
                string file = Path.Combine(LocalLibrary.TempDir, AvatarFile);
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("delete avatar: " + ex.GetType().Name); }
        }
    }
}
