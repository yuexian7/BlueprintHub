using System;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Input;
using Game.Modding;
using Game.SceneFlow;
using BlueprintHub.Systems.UI;
using BlueprintHub.Systems.Apply;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;      // InputActionPhase 在这里（ProxyAction / ProxyBinding 在 Game.Input）

namespace BlueprintHub
{
    /// <summary>
    /// BlueprintHub 入口。
    /// 分工：本文件只做「生命周期 + 顺序正确的初始化」，功能都在 Systems/ 与 Bpc/（纯逻辑）。
    /// 零 Harmony（v0.1.0 若必须给市辖区面板加上传按钮，再按 Playbook 步骤 7 的方式引入，见 csproj 注释）。
    /// </summary>
    public class BlueprintHubMod : IMod
    {
        /// <summary>与 &lt;ModVersion&gt;、<c>UI/mod.json</c> 三处一致，由 <c>node tools/check-copy.mjs</c> 的 [6] 钉死（本项目没有 scripts/verify.mjs）。</summary>
        public const string kVersion = "0.13.16";

        public const string MOD_NAME = nameof(BlueprintHub);

        public static ILog log = LogManager.GetLogger(MOD_NAME).SetShowsErrorsInUI(false);

        public static BlueprintHubMod Instance { get; private set; }

        public static bool PanelVisible { get; set; }

        /// <summary>
        /// 注册过的词条源（每个语言 × 两份源）。留着是为了 OnDispose 能按官方口径**摘掉**：
        /// FACT：Colossal.Localization.LocalizationManager 有 `RemoveSource(string localeId, IDictionarySource source)`
        /// （ilspycmd 反编译 Colossal.Localization.dll:357），与 AddSource 成对。
        /// 0.5.0 需求 9：模组卸载之后不该在游戏的本地化管线里留一个来自已卸载模组的源。
        /// </summary>
        private Colossal.IDictionarySource[] m_LocaleSources;
        private Colossal.IDictionarySource[] m_PanelSources;

        /// <summary>有没有真的挂上「玩家在游戏里改语言」那条事件（挂上才需要在 OnDispose 里摘）。</summary>
        private bool m_LocaleHooked;

        private BlueprintHubSetting m_Setting;
        private ProxyAction m_TogglePanelAction;
        private bool m_QuitHooked;
        private bool m_OptionsRegistered;
        private bool m_HasUi;
        private bool m_HasApply;
        private static string s_BoundPath;

        /// <summary>套用投喂器在不在位。ApplyService 用它决定要不要接这次请求 ——
        /// 系统没注册上（载入时世界没就绪）时队列不会有帧去投，那一次点击就永远停在「正在套用」。</summary>
        public static bool HasApplyPump { get { BlueprintHubMod m = Instance; return m != null && m.m_HasApply; } }

        public void OnLoad(UpdateSystem updateSystem)
        {
            log.Info("=== BlueprintHub v" + kVersion + " (local build) ===");
            Instance = this;

            m_Setting = new BlueprintHubSetting(this);
            BlueprintHubSetting.Instance = m_Setting;

            // 词条必须先注册：没有它，自动生成的设置页只能显示英文属性名，面板更是只能拿到键名。
            // 两份源分开：① 选项页（键名要 setting 实例算）② 面板（键名走 BridgeTheLanguageGap 认得的形状）。
            try
            {
                string active = "en-US";
                try { active = GameManager.instance.localizationManager.activeLocaleId ?? "en-US"; }
                catch (Exception ex) { log.Warn("activeLocaleId: " + ex.GetType().Name); }
                LocaleTable.SetActiveLocale(active);

                string[] locales = LocaleTable.Locales;
                m_LocaleSources = new Colossal.IDictionarySource[locales.Length];
                m_PanelSources = new Colossal.IDictionarySource[locales.Length];
                for (int i = 0; i < locales.Length; i++)
                {
                    LocaleSource ls = new LocaleSource(m_Setting, locales[i]);
                    PanelLocaleSource ps = new PanelLocaleSource(locales[i]);
                    m_LocaleSources[i] = ls;
                    m_PanelSources[i] = ps;
                    GameManager.instance.localizationManager.AddSource(locales[i], ls);
                    GameManager.instance.localizationManager.AddSource(locales[i], ps);
                }
                // v0.13.0：**语言在游戏里改了之后，跟着改**。
                //
                // 0.13.0 之前这里只在 OnLoad 读一次 activeLocaleId —— 而游戏的「设置 → 界面 → 语言」
                // 是**运行时就能改**的（FACT：`LocalizationManager.onActiveDictionaryChanged` 是公开事件，
                // 游戏自己的 `LocaleMeshStateSystem` / PdxModsUI 都靠它，见 research 里那两处订阅）。
                // 不跟随的后果：玩家把语言从中文换成英文（或反过来）之后，面板顶栏的 `lang` 还是旧值，
                // 于是**数字缩写**（万/亿 vs k/m）仍按旧语言算 —— 而句子本身是游戏本地化管线现查的，
                // 两边不一致。这一格就是「两处读者、只有一处跟得上」的又一处。
                try
                {
                    GameManager.instance.localizationManager.onActiveDictionaryChanged += OnActiveLocaleChanged;
                    m_LocaleHooked = true;
                }
                catch (Exception ex) { log.Warn("订阅语言切换失败（面板数字缩写将停在启动时那一套）：" + ex.GetType().Name); }

                log.Info("词条已注册：" + locales.Length + " 个语言 × 2 份源，当前语言 " + active);
            }
            catch (Exception ex) { log.Warn("Locale register failed: " + ex.GetType().Name); }

            // 硬约束顺序：先读盘，再绑键（Playbook §3.2 —— 反序会让玩家改的键被特性默认值顶掉）
            try { AssetDatabase.global.LoadSettings(MOD_NAME, m_Setting, new BlueprintHubSetting(this)); }
            catch (Exception ex) { log.Warn("LoadSettings failed, using defaults: " + ex.GetType().Name); }
            BlueprintHubSetting.s_PanelOpacity = m_Setting.PanelOpacity;

            try
            {
                m_Setting.RegisterKeyBindings();
                m_TogglePanelAction = m_Setting.TogglePanelAction();
                if (m_TogglePanelAction != null)
                {
                    // 只在玩家真的设了键时才启用（否则框架给的默认路径只到设备级 → 碰一下键盘就开面板，Playbook §3.2）
                    string bound = FirstBindablePath(m_TogglePanelAction);
                    if (bound != null)
                    {
                        m_TogglePanelAction.shouldBeEnabled = true;
                        m_TogglePanelAction.onInteraction += OnTogglePanelInteraction;
                        s_BoundPath = bound;
                        BlueprintHubSetting.BoundKeyText = KeyDisplay(bound);
                    }
                    else
                    {
                        m_TogglePanelAction.shouldBeEnabled = false;
                        log.Info("面板快捷键未设置（默认空，符合需求 7）。");
                    }
                }
                else log.Warn("找不到 TogglePanel 动作：快捷键不可用。");
            }
            catch (Exception ex) { log.Warn("Keybinding register: " + ex.GetType().Name + " " + ex.Message); }

            // 需求 7 的三块设置（透明度 / 快捷键 / 关于）注册进选项页。
            // FACT：Game.Settings.Setting.RegisterInOptionsUI(...) 只在 DefaultGameObjectInjectionWorld
            //   为 null 时 return false，而它对模组是 void（internal 返回值拿不到）—— 失败不打招呼。
            //   判据只能自己拿：世界没就绪就留到 UISystem.OnCreate（那时世界必然在）再补一次。
            EnsureOptionsRegistered("OnLoad");

            // 面板本体 + 绑定桥。注册阶段：FACT 游戏自己的 *UISystem 全在 SystemUpdatePhase.UIUpdate
            // （Game/Common/SystemOrder.cs:898-991）。
            try
            {
                if (World.DefaultGameObjectInjectionWorld != null)
                {
                    updateSystem.UpdateAt<BlueprintHubUISystem>(SystemUpdatePhase.UIUpdate);
                    World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<BlueprintHubUISystem>();
                    m_HasUi = true;

                    // 套用（需求 11）的投喂器。为什么是 PreTool（逐条 FACT，见 Systems/Apply 的类注释）：
                    // 生成系统在 Modification1/2、应用系统在 ApplyTool，而 PreTool 这两者都早 ——
                    // 本帧建的定义本帧就被生成，下一帧开头拆掉，正好「只生成一次」，不需要猜它漂到哪一帧。
                    updateSystem.UpdateAt<BlueprintHubApplySystem>(SystemUpdatePhase.PreTool);
                    World.DefaultGameObjectInjectionWorld.GetOrCreateSystemManaged<BlueprintHubApplySystem>();
                    m_HasApply = true;
                }
                else log.Warn("世界未就绪：UI 系统未注册，面板不会出现。");
            }
            catch (Exception ex) { log.Error("UI 系统注册失败：" + ex.GetType().Name + " " + ex.Message); }

            HookQuit();

            // v0.12.0 需求 1/2/3：写入信道（Cloudflare Worker）的基址由本机一个小文件给。
            // 没有那个文件 = 作者还没部署 = 这一整层哑掉，一个字节都不发出去（界面上也不显示半成品）。
            try { Workshop.WorkshopWrite.LoadConfig(); }
            catch (Exception ex) { log.Warn("write-config: " + ex.GetType().Name); }

            log.Info("BlueprintHub v" + kVersion + " 载入完成：透明度=" +
                ((int)(BlueprintHubSetting.s_PanelOpacity * 100f)) + "%，面板快捷键=" + (s_BoundPath ?? "无"));
        }

        /// <summary>&lt;Keyboard&gt;/leftShift 这种路径换成能塞进按钮的短名。</summary>
        internal static string KeyDisplay(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            int slash = path.LastIndexOf('/');
            string key = slash >= 0 && slash + 1 < path.Length ? path.Substring(slash + 1) : path;
            key = key.Replace("<", "").Replace(">", "");
            switch (key.ToLowerInvariant())
            {
                case "": return string.Empty;
                case "space": return "空格";
                case "enter": case "return": return "Enter";
                case "escape": return "Esc";
                case "leftshift": return "LShift";
                case "rightshift": return "RShift";
                case "leftctrl": case "rightctrl": return key.StartsWith("left") ? "LCtrl" : "RCtrl";
                case "leftalt": case "rightalt": return key.StartsWith("left") ? "LAlt" : "RAlt";
                case "tab": return "Tab";
                case "backspace": return "Backspace";
                case "leftbutton": return "鼠标左键";
                case "rightbutton": return "鼠标右键";
                case "middlebutton": return "鼠标中键";
            }
            if (key.Length == 1) return key.ToUpperInvariant();
            return char.ToUpperInvariant(key[0]) + key.Substring(1);
        }

        /// <summary>验证只认 ProxyAction.bindings（真值），属性里的 path 只当参考（Playbook §3.2 的 ProxyBinding 教训）。</summary>
        private static string FirstBindablePath(ProxyAction action)
        {
            try
            {
                foreach (ProxyBinding b in action.bindings)
                {
                    string p = b.path;
                    if (InputKeyKit.IsBindablePath(p)) return p;
                }
            }
            catch (Exception ex) { log.Warn("read bindings: " + ex.GetType().Name); }
            return null;
        }

        private void OnTogglePanelInteraction(ProxyAction action, InputActionPhase phase)
        {
            // 按下沿才切，避免 Started/Performed/Canceled 连触三次
            if (phase != InputActionPhase.Started) return;
            TogglePanel();
        }

        /// <summary>选项页注册只做一次；世界未就绪时留到下一次（UISystem.OnCreate 会再调一遍）。</summary>
        internal void EnsureOptionsRegistered(string from)
        {
            if (m_OptionsRegistered) return;
            if (m_Setting == null) return;
            if (World.DefaultGameObjectInjectionWorld == null)
            {
                log.Warn("世界未就绪，选项页留到 " + from + " 之后再补注册。");
                return;
            }
            try
            {
                m_Setting.RegisterInOptionsUI();
                m_OptionsRegistered = true;
                log.Info("选项页已注册（" + from + "）。");
            }
            catch (Exception ex) { log.Warn("RegisterInOptionsUI: " + ex.GetType().Name + " " + ex.Message); }
        }

        public static void TogglePanel()
        {
            if (Instance != null && Instance.m_HasUi)
            {
                BlueprintHubUISystem.Toggle();
                return;
            }
            PanelVisible = !PanelVisible;      // UI 系统没起来（理论上不该发生）：至少让状态自洽
            log.Warn("UI 系统未注册，快捷键只翻转了内部开关。");
        }

        private void HookQuit()
        {
            if (m_QuitHooked) return;
            try
            {
                // 插件 MonoBehaviour 的 OnApplicationQuit 永不触发（Playbook §3.1）→ 挂与对象生命周期无关的静态入口
                Application.quitting += OnQuitting;
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                m_QuitHooked = true;
            }
            catch (Exception ex) { log.Warn("HookQuit failed: " + ex.GetType().Name); }
        }

        private void OnQuitting() { Flush("quitting"); }
        private void OnProcessExit(object sender, EventArgs e) { Flush("processExit"); }

        private void Flush(string reason)
        {
            try
            {
                // v0.12.0 需求 9：预览里的东西**必须**在退出这一刻消失（作者原话「关闭游戏时自动删除」）。
                // 这里只置一个旗子 + 让投喂器在拆除期不再往世界里写（BeginUndo 走的是已验证的那条撤销路）。
                try { Workshop.ApplyService.DiscardPreviewOnQuit(); }
                catch (Exception ex) { log.Warn("preview discard: " + ex.GetType().Name); }
                // 在飞的写入停掉：拆除期不做重活（硬规则 7），也不该在玩家已经退出的路上还往别人服务器发东西
                try { Workshop.WorkshopWrite.Shutdown(); }
                catch (Exception ex) { log.Warn("write shutdown: " + ex.GetType().Name); }
                // 设置落盘交给框架自己（退出时回写已有记录，Playbook §3.2）；这里只冲我们自管的状态
                Platform.LocalLibrary.Flush(reason);
                log.Info("Flush on " + reason + " done.");
            }
            catch (Exception ex) { log.Warn("Flush on " + reason + " failed: " + ex.GetType().Name); }
        }

        /// <summary>
        /// 玩家在游戏里切了语言：把本模组记的那份「当前语言」跟上，并让面板重出一遍 JSON。
        ///
        /// 为什么只需要这两步：面板里的**句子**是前端用 `cs2/l10n` 现查游戏本地化管线（我们不缓存），
        /// 所以切语言时句子自己就对了；会停在旧值的只有两处 —— 我们这份 <see cref="LocaleTable"/> 的
        /// 当前语言（它只影响 C# 侧取词与发出去的 `lang` 字段），以及桥层那条缓存（seq 没变就不重出）。
        /// 所以：更新语言 + 让缓存作废，一次到位。
        ///
        /// 事件回调可能不在主线程以外的地方，但这两步都只写自己的静态字段（Bump 只是把缓存标记置 -1），
        /// 不碰任何绑定 —— 与其余后台线程的写法同一条纪律。
        /// </summary>
        private void OnActiveLocaleChanged()
        {
            try
            {
                string active = GameManager.instance.localizationManager.activeLocaleId ?? "en-US";
                LocaleTable.SetActiveLocale(active);
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                log.Info("语言已切换：" + active + "（面板数字缩写与 C# 取词一起跟上）");
            }
            catch (Exception ex) { log.Warn("OnActiveLocaleChanged: " + ex.GetType().Name); }
        }

        public void OnDispose()
        {
            log.Info("BlueprintHub OnDispose");

            // 需求 9：模组被卸载（取消订阅 / 删文件夹后重开游戏）之前，先把「还在跑的」和「还挂在游戏上的」两样收干净。
            // 后台活儿一律 Cancel：不这么做的话会有请求在模组消失之后继续往 %TEMP%\BlueprintHub 落文件、
            // 继续往已经没人听的绑定上 bump，最坏情况是日志里出现我们自己的异常。
            try { Workshop.CatalogService cs = Workshop.CatalogService.Instance; if (cs != null) cs.CancelAll(); }
            catch (Exception ex) { log.Warn("catalog cancel: " + ex.GetType().Name); }
            try { Workshop.DetailService.CancelAll(); } catch (Exception ex) { log.Warn("detail cancel: " + ex.GetType().Name); }
            try { Workshop.ProfileService.CancelAll(); } catch (Exception ex) { log.Warn("profile cancel: " + ex.GetType().Name); }
            try { Systems.UI.DistrictUploadSection.JsHookOk = false; } catch (Exception) { }
            // 套用（需求 11）：卸载时最要紧的是**别再往世界里写东西**。投喂器停在当前这一步、
            // 把自己建的定义实体拆干净，后台那份计划作废（世代号 ++，它下一帧自己看见）。不这么做的话，
            // 模组 dll 没了而世界里还挂着带模组组件类型的定义实体 = 游戏每次存档都要抱怨一次。
            try { BlueprintHubApplySystem.Shutdown(); } catch (Exception ex) { log.Warn("apply shutdown: " + ex.GetType().Name); }
            try { Workshop.ApplyService.CancelAll(); } catch (Exception ex) { log.Warn("apply cancel: " + ex.GetType().Name); }

            // 词条源按官方成对接口摘掉（FACT：LocalizationManager.RemoveSource，见上面的字段注释）
            try
            {
                Colossal.Localization.LocalizationManager lm =
                    GameManager.instance != null ? GameManager.instance.localizationManager : null;
                if (lm != null && m_LocaleSources != null)
                {
                    string[] locales = LocaleTable.Locales;
                    for (int i = 0; i < locales.Length && i < m_LocaleSources.Length; i++)
                    {
                        if (m_LocaleSources[i] != null) lm.RemoveSource(locales[i], m_LocaleSources[i]);
                        if (m_PanelSources != null && m_PanelSources[i] != null) lm.RemoveSource(locales[i], m_PanelSources[i]);
                    }
                    m_LocaleSources = null;
                    m_PanelSources = null;
                }
            }
            catch (Exception ex) { log.Warn("RemoveSource: " + ex.GetType().Name); }

            // v0.13.0：语言切换那条事件单独摘，**不挂在上面那个 if 里** ——
            // 上面的分支要求 m_LocaleSources != null（词条注册成功过），而订阅可能成功、注册却失败；
            // 挂在里面就会漏摘，模组卸载之后游戏还在叫我们的回调（需求 9 的「不留尾巴」）。
            if (m_LocaleHooked)
            {
                try
                {
                    Colossal.Localization.LocalizationManager lm2 =
                        GameManager.instance != null ? GameManager.instance.localizationManager : null;
                    if (lm2 != null) lm2.onActiveDictionaryChanged -= OnActiveLocaleChanged;
                }
                catch (Exception ex) { log.Warn("取消订阅语言切换: " + ex.GetType().Name); }
                m_LocaleHooked = false;
            }

            try
            {
                if (m_TogglePanelAction != null) m_TogglePanelAction.onInteraction -= OnTogglePanelInteraction;
            }
            catch { }
            try
            {
                if (m_QuitHooked)
                {
                    Application.quitting -= OnQuitting;
                    AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                    m_QuitHooked = false;
                }
            }
            catch { }
            Flush("dispose");
            try { if (m_Setting != null && m_OptionsRegistered) m_Setting.UnregisterInOptionsUI(); }
            catch (Exception ex) { log.Warn("UnregisterInOptionsUI: " + ex.GetType().Name); }
            m_OptionsRegistered = false;
            m_HasUi = false;
            m_HasApply = false;
            BlueprintHubSetting.Instance = null;
            Instance = null;
        }
    }

    /// <summary>键位合法性判据（纯函数，T3 离线钉死）。</summary>
    internal static class InputKeyKit
    {
        /// <summary>
        /// 只有形如 &lt;Keyboard&gt;/a、&lt;Mouse&gt;/leftButton 这种**到按键级**的路径才算已设置。
        /// 框架给未绑键 action 的默认路径只到设备级（"&lt;Keyboard&gt;/"），按前缀匹配整块设备。
        /// </summary>
        public static bool IsBindablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            int close = path.IndexOf('>');
            if (close < 0) return false;
            string rest = path.Substring(close + 1);
            return rest.Length > 0 && rest != "/";
        }
    }
}
