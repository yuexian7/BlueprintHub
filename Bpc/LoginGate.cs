using System;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 平台登录态的**判据**（v0.10.0 R11 / 第三轮审查 C1）。
    ///
    /// 为什么单独放一个纯函数文件：判据本身是四条布尔的组合，而它原先长在
    /// <c>Platform/AccountKit.cs</c> 里 —— 那个类引用 <c>Colossal.PSI.Common.PlatformManager</c>，
    /// 按《CS2 Mod Dev》§8「要离线测某方法，它所在的类必须一个游戏类型都不碰」，
    /// 那份判断在离线回归里一条都测不到。抽成纯函数之后真值表就能进 t3 钉死
    /// （0.10.0 的这条断言组就是 R11 的验收凭据）。
    ///
    /// 三条历史，缺一条都会退回到作者点名的症状：
    ///  · **0.5.0 需求 4**：实机反馈「我已经登录了，按钮还显示未登录」。
    ///    FACT：<c>isUserSignedIn =&gt; m_PrincipalUserBackend?.isUserSignedIn ?? false</c>，
    ///    而 PdxSdk 登录完成与 PrincipalUserBackend 交接之间有先后 —— 前者可能还没置好、后者 <c>userName</c> 已有值。
    ///    当年的修法是「<c>userName</c> 有值就认登录」。**只取有没有值，值本身不进面板、不进仓库、不进日志**（需求 1）。
    ///  · **0.8.0 需求 9**：登出走的是 <c>PlatformManager.SignOut()</c>，可它退出后 <c>userName</c> 往往**仍有值**
    ///    ⇒ 那条兜底把 <c>LoggedIn</c> 永远钉在 true，按钮、个人页全是登录态 —— 这就是 R11「退出登录没真的退出」的根因。
    ///  · 本轮定死的口径：**兜底只负责「还没见到平台说过一次真登录」那段启动窗口**；
    ///    一旦平台自己表过态（登出、或我们替玩家点过退出），就只信平台，不再拿 <c>userName</c> 的残留值翻案。
    ///
    /// 两个记忆位由 <c>AccountKit</c> 维护（每 2 秒读一次平台，不是每帧）：
    ///  · <c>everSignedIn</c> 只在读到 <c>platformSignedIn==true</c> 那一次置真；
    ///  · <c>signOutRequested</c> 由「模组里那颗退出」置真；**清零有两条**：平台自己重新报出登录（那份退出已成过去式），
    ///    或玩家从模组里重新点登录（登录流程还没走完时 <c>isUserSignedIn</c> 可能还是 false，得让 ④ 那段窗口重新生效）。
    /// 轮询本身不改这两位 —— 否则「兜底只用于启动窗口」这条承诺会被下一次轮询洗掉，R11 又回来。
    /// </summary>
    public static class LoginGate
    {
        /// <summary>
        /// 这一帧到底算不算「已登录」。
        /// 判据只允许有一处（《CS2 Mod Dev》硬规则 12），所以 AccountKit 那边只剩读平台 + 记两个布尔。
        /// </summary>
        /// <param name="platformSignedIn">平台的 <c>isUserSignedIn</c>；读不到平台时传 false。</param>
        /// <param name="hasUserName">平台的 <c>userName</c> 是否非空（只是**存在性**，值不外泄）。</param>
        /// <param name="everSignedIn">本次会话里平台有没有表过一次「真登录」。</param>
        /// <param name="signOutRequested">本次会话里玩家有没有从模组里点过「退出登录」（点登录会清零）。</param>
        public static bool Decide(bool platformSignedIn, bool hasUserName, bool everSignedIn, bool signOutRequested)
        {
            // ① 平台说登录，那就是登录 —— 这是唯一的一等判据。
            if (platformSignedIn) return true;

            // ② 玩家从模组里点了退出：残留的用户名是**上一次登录的尸体**，不许拿它翻案（R11 的核心）。
            //    「在别处退出」为什么不在这里判：那是平台自己会把 isUserSignedIn 报回 false 的路径，
            //    走 ③ 就够了；②补的是「平台状态位变了而我们从没抓到过 true」这一格。
            if (signOutRequested) return false;

            // ③ 平台在本次会话里已经表过态（曾经登录过），现在说没登录 —— 信平台，不信残留名。
            if (everSignedIn) return false;

            // ④ 还没见过平台说「登录」的启动窗口：兜底认 userName，0.5.0 那条症状不回来。
            return hasUserName;
        }

        /// <summary>
        /// 「未登录 → 已登录」这一次跳变要不要清掉 <c>signOutRequested</c>。
        /// 单独抽出来是为了把「登出之后又登录」这一格钉死：不翻这个位，退过一次的玩家就再也回不到登录态。
        /// 调用方只在**平台自己报 true**时清，绝不拿兜底当「玩家重新登录了」的证据
        /// （否则退出后残留的 userName 会把标记自己洗掉，R11 原地复活）。
        /// </summary>
        public static bool ClearSignOutIntent(bool platformSignedIn, bool signOutRequested)
        {
            return platformSignedIn && signOutRequested;
        }
    }
}
