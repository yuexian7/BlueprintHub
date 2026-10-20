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
    ///
    /// <b>v0.13.0 需求 2 补的第五格：<c>persistedSignOut</c>（盘上的签出标记）</b>。
    /// 作者原话：「退出登录后用户id怎么还是存在？用户id的信息也删掉啊，完全回到需要登录 paradox 账户界面之前的状态。」
    /// 上一版只把两格记忆放在**内存**里，于是 ④ 那条启动窗口在**重启游戏之后**又满血复活：
    /// 平台退出后 <c>userName</c> 常留残值，而新进程里 <c>everSignedIn=false</c>、<c>signOutRequested=false</c>
    /// ⇒ 判成已登录 ⇒ 用户 ID 又出现在个人页。这一格把「玩家签出过」写到盘上
    /// （<c>state/login-state.json</c>），只有**平台亲口报 true** 才清得掉。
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
        /// <param name="persistedSignOut">盘上 <c>state/login-state.json</c> 里那份签出标记（跨重启；平台报 true 时清）。</param>
        public static bool Decide(bool platformSignedIn, bool hasUserName, bool everSignedIn, bool signOutRequested)
        {
            return Decide(platformSignedIn, hasUserName, everSignedIn, signOutRequested, false);
        }

        public static bool Decide(bool platformSignedIn, bool hasUserName, bool everSignedIn, bool signOutRequested,
            bool persistedSignOut)
        {
            // ⓪ v0.13.0 需求 2：**玩家自己点了退出，就在他重新点登录之前一律算未登录** —— 这一条排在平台话之前。
            //
            // 为什么它必须排在 ① 前面（这是作者那条投诉真正的根因，上一版判反了）：
            //  · `PlatformManager.SignOut()` 是 **async**（FACT：api-PlatformManager.txt:785），返回时平台**还没**退完，
            //    紧接着那几次轮询读到的 `isUserSignedIn` 仍是 true；
            //  · 旧顺序里 ①「平台说登录 = 登录」先命中 ⇒ `LoggedIn` 立刻被顶回 true，
            //    而且 `ClearSignOutIntent(true, true)` 顺手把「玩家点过退出」这格**自己洗掉**；
            //  · 于是玩家看到的是：点了退出、确认框、toast「已退出」——**用户ID 还在**，个人页还是他自己。
            //
            // 改成「签出意图优先」之后语义才是玩家理解的那一个：**退出是一次明确指令，不是一次读数的推断**。
            // 要回到登录态只有一条路：玩家再点一次「登录」（`SignIn()` 把内存位清零；
            // 平台真正登回来之后 `Tick` 再把盘上那份标记删掉，见 AccountKit.Tick）。
            if (signOutRequested) return false;

            // ⓪b 盘上标记同理，而且它跨进程活着（重启之后 ④ 的启动窗口不许把登录态捡回来）。
            if (persistedSignOut) return false;

            // ① 平台说登录，那就是登录 —— 在没有签出意图时，这是唯一的一等判据。
            if (platformSignedIn) return true;

            // ③ 平台在本次会话里已经表过态（曾经登录过），现在说没登录 —— 信平台，不信残留名。
            if (everSignedIn) return false;

            // ④ 还没见过平台说「登录」的启动窗口：兜底认 userName，0.5.0 那条症状不回来。
            return hasUserName;
        }

        /// <summary>
        /// 「读到平台报 true」这一次要不要把**盘上那份签出标记**清掉。
        ///
        /// 判据必须是「平台报 true **且** 玩家已经没有签出意图」。只用平台读数会怎样：
        /// <c>SignOut()</c> 是异步的，退出之后紧接着的几次轮询仍读到 true ⇒ 标记当场被删 ⇒ 重启之后
        /// 启动窗口又把登录态捡回来（作者那条投诉原样复活）。
        /// 所以「静默登回来」不算数：玩家必须自己点过「登录」（<c>SignIn()</c> 清掉内存位），盘上标记才跟着清。
        /// </summary>
        public static bool ClearPersistedSignOut(bool platformSignedIn, bool signOutRequested)
        {
            return platformSignedIn && !signOutRequested;
        }

        /// <summary>
        /// 旧名字（v0.10.0 的语义）：平台报登录 + 玩家点过退出 ⇒ 清掉「点过退出」这一格。
        /// <b>v0.13.0 需求 2 起这个语义是错的</b>：签出意图只能由玩家的登录动作清（否则异步的 SignOut 一读就被洗掉），
        /// 所以本函数保留只为兼容旧断言，实际返回「不该清」。新代码请用 <see cref="ClearPersistedSignOut"/>。
        /// </summary>
        public static bool ClearSignOutIntent(bool platformSignedIn, bool signOutRequested)
        {
            return false;
        }
    }
}
