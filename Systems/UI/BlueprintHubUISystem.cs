using System;
using System.Collections.Generic;
using System.Globalization;
using Colossal.UI;
using Colossal.UI.Binding;
using Game;
using Game.UI;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;
using BlueprintHub.Workshop;
using Unity.Entities;
using UnityEngine;
using JsonWriter = BlueprintHub.Bpc.JsonWriter;   // Colossal.UI.Binding 里也有个 JsonWriter（FACT：CS0104）

namespace BlueprintHub.Systems.UI
{
    /// <summary>
    /// 面板与 C# 的唯一桥。两条口径定死了：
    ///  · **数据口径**：C# 是唯一真值源，整块状态压成一条 GetState（JSON 字符串），前端只有一条命令通道 Cmd。
    ///  · **文案口径**：本文件不再产出任何句子，只产出「词条 slug + 数字」。句子在游戏本地化词典里
    ///    （Locale.BuildPanelMap），前端用 cs2/l10n 渲染 —— 这样 BridgeTheLanguageGap 才翻得动面板。
    ///
    /// 线程口径（机器证据，不是猜的）：
    ///  · FACT：Game.UI.UISystemBase 有 AddUpdateBinding(IUpdateBinding)，OnUpdate 在主线程逐个调用 Update()；
    ///  · FACT：GetterValueBinding&lt;T&gt;.Update() 只在「视图 active」时调 getter，值与上次不同才推给 JS。
    ///  → getter 每帧都跑，必须便宜：seq 没变就返回**同一个字符串引用**，比较器用引用相等，零拷贝。
    ///  → 后台线程一律不碰绑定，只 bump CatalogService.Seq。
    /// </summary>
    public sealed partial class BlueprintHubUISystem : UISystemBase
    {
        public const string kGroup = "BlueprintHub";
        public const string kState = "GetState";
        public const string kCmd = "Cmd";

        public static BlueprintHubUISystem Instance { get; private set; }

        private GetterValueBinding<string> m_State;
        private int m_CacheSeq = -1;
        private bool m_CacheVisible;
        private int m_CacheOpacity = -1;
        private string m_CacheJson = string.Empty;
        private bool m_CachePicked;
        private long m_CacheAreaU = -1L;
        private string m_CacheDistrictName = string.Empty;
        private bool m_HasDistrictSection;
        private bool m_JsHookOk;
        /// <summary>0.8.0 需求 1：那颗按钮有没有真的并进「删除」那一排（前端包住游戏的 ActionsSection 组件之后回报）。</summary>
        private bool m_ActionRow;

        private string m_ToastSlug = string.Empty;
        private string m_ToastKind = "info";
        private float m_ToastUntil;
        private int m_ToastId;

        /// <summary>
        /// 面板当前在哪一屏（需求 4 的个人页、需求 7 的详情页）。**状态只存在 C# 这一份**，
        /// 前端只渲染并回报动作 —— 两边各存一份就会分叉（0.3.x 的透明度就是这么对不上的）。
        /// list | detail | profile | upload | library（0.8.0 需求 6：已下载的蓝图）
        /// </summary>
        private string m_View = "list";

        /// <summary>
        /// 左栏下面那颗「已下载的蓝图」（需求 6）：开着的时候，列表的数据源从工坊目录换成本机库，
        /// 筛选/排序/分页仍然走同一条 <see cref="BrowseKit.Run"/> —— 两条列表共用一套算式，
        /// 才不会出现「工坊页能筛、本机页筛不动」这种只有本地才复现的手感差别。
        /// </summary>
        private bool m_Lib;

        /// <summary>二次确认那一层（0.8.0 需求 9 的登出确认）。id 空 = 没有确认框开着。</summary>
        private string m_ConfirmId = string.Empty;
        private string m_ConfirmTitle = string.Empty;
        private string m_ConfirmBody = string.Empty;

        /// <summary>「重新选择区域」那一列（只在上传视图里发出去，别把列表页的 JSON 撑胖）。</summary>
        private readonly System.Collections.Generic.List<Workshop.DistrictGeometry.Option> m_Districts
            = new System.Collections.Generic.List<Workshop.DistrictGeometry.Option>();

        /// <summary>
        /// 本帧选中项是不是市辖区 = <see cref="UploadService.ReadyDistrict"/> 非空（那个字段由
        /// DistrictUploadSection.OnUpdate 每帧维护，是唯一的判据出处）。
        /// 0.8.0 需求 9：换存档 / 区被删掉时这个 Entity 会失效，所以每次读它之前都要 Exists 一遍 ——
        /// 拿死实体去采集，游戏那边抛的就是玩家解释不了的一条报错。
        /// </summary>
        private bool DistrictSelected()
        {
            Unity.Entities.Entity e = UploadService.ReadyDistrict;
            if (e == Unity.Entities.Entity.Null) return false;
            try { return EntityManager.Exists(e) && EntityManager.HasComponent<Game.Areas.District>(e); }
            catch (Exception) { return false; }
        }

        public bool Visible { get; private set; }

        // ---------------- 生命周期 ----------------

        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            LocalLibrary.EnsureDirs();

            // 临时目录：每次装载先清干净（封面缓存、头像、草稿预览全在里面，重开游戏就是新的）
            LocalLibrary.PurgeTemp("OnCreate");
            // 分节缓存是内容寻址的、可再生的：装载时按上限收敛一次，不让它无限长
            LocalLibrary.PruneBlobs(LocalLibrary.BLOB_KEEP_FILES, LocalLibrary.BLOB_KEEP_BYTES);

            // 市辖区面板那颗「上传蓝图」：官方 section 通道注册进底部那一排（删除键旁边），零 Harmony
            try
            {
                Game.UI.InGame.SelectedInfoUISystem sis =
                    World.GetOrCreateSystemManaged<Game.UI.InGame.SelectedInfoUISystem>();
                DistrictUploadSection sec = World.GetOrCreateSystemManaged<DistrictUploadSection>();
                sis.AddBottomSection(sec);
                m_HasDistrictSection = true;
                BlueprintHubMod.log.Info("市辖区面板条目已注册：" + DistrictUploadSection.kTypeName);
            }
            catch (Exception ex)
            {
                m_HasDistrictSection = false;
                BlueprintHubMod.log.Warn("AddBottomSection: " + ex.GetType().Name + " " + ex.Message);
            }

            try
            {
                // 封面是仓库里的 SVG，Cohtml 不吃 http 地址：下载到 TempDir 后挂虚拟主机给 <img src> 用
                // FACT：Colossal.UI.UISystem.AddHostLocation(string hostName, string path, bool shouldWatch = true, int priority = 0)
                UIManager.defaultUISystem.AddHostLocation(LocalLibrary.CoverHost, LocalLibrary.TempDir, false);
                BlueprintHubMod.log.Info("已挂载封面虚拟主机 coui://" + LocalLibrary.CoverHost + "/ -> " + LocalLibrary.TempDir);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("AddHostLocation: " + ex.GetType().Name + " " + ex.Message); }

            try
            {
                m_State = new GetterValueBinding<string>(kGroup, kState, GetState, null, ReferenceStringComparer.Instance);
                AddUpdateBinding(m_State);
            }
            catch (Exception ex) { BlueprintHubMod.log.Error("AddUpdateBinding(GetState): " + ex.GetType().Name + " " + ex.Message); }

            try
            {
                AddBinding(new TriggerBinding<string>(kGroup, kCmd, OnCmd));
            }
            catch (Exception ex) { BlueprintHubMod.log.Error("AddBinding(Cmd): " + ex.GetType().Name + " " + ex.Message); }

            // 世界到这里必然已就绪（本系统就是世界里的一个 System）：M0 漏掉的选项页注册在这里补上。
            try
            {
                BlueprintHubMod mod = BlueprintHubMod.Instance;
                if (mod != null) mod.EnsureOptionsRegistered("UISystem.OnCreate");
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("补注册选项页: " + ex.GetType().Name); }

            CatalogService svc = CatalogService.Ensure();
            try
            {
                // 身份在主线程解析一次并缓存：平台未就绪时它会退回设备 ID（本机去重够用，见 IdentityKit）
                svc.PlayerKey = IdentityKit.PlayerKey();
                // 个人页要拿它拼 profiles/<作者键>.json 的路径（0.6.0 的「工坊上的署名」）
                Workshop.ProfileService.PlayerKey = svc.PlayerKey;
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("PlayerKey: " + ex.GetType().Name); }

            BlueprintHubMod.log.Info("UI 绑定已注册：" + kGroup + "." + kState + " / " + kGroup + "." + kCmd);
        }

        protected override void OnDestroy()
        {
            // 需求 9（卸载不留尾巴）：先把所有在飞的后台活儿作废，再拆虚拟主机。
            // 顺序反过来的话，某个封面续集会往一个已经没人要的目录里写文件，还会顺带刷一条超时警告。
            try { CatalogService cs = CatalogService.Instance; if (cs != null) cs.CancelAll(); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("catalog cancel: " + ex.GetType().Name); }
            try { DetailService.CancelAll(); } catch (Exception ex) { BlueprintHubMod.log.Warn("detail cancel: " + ex.GetType().Name); }
            try { ProfileService.CancelAll(); } catch (Exception ex) { BlueprintHubMod.log.Warn("profile cancel: " + ex.GetType().Name); }
            // 0.9.0 需求 10：3D 面貌图的后台画图也得作废，否则卸载之后还有一条线程往 %TEMP% 里写文件
            try { Workshop.DistrictViz.Shutdown(); } catch (Exception) { }

            // 本机计数落盘 + 头像删除：头像那张 PNG 只有模组在的时候才有人看，卸载了它就是纯垃圾
            try { LocalLibrary.Flush("UISystem.OnDestroy"); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("flush: " + ex.GetType().Name); }
            try { Platform.AccountKit.DeleteAvatar(); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("avatar cleanup: " + ex.GetType().Name); }

            try
            {
                if (UIManager.defaultUISystem != null)
                    UIManager.defaultUISystem.RemoveHostLocation(LocalLibrary.CoverHost);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("RemoveHostLocation: " + ex.GetType().Name); }

            // 区面板那条条目**没有公开的移除口**（FACT：SelectedInfoUISystem 只有 AddBottomSection，
            // m_BottomSections 是 private）→ 唯一能做的安全动作是让它从此不再报 visible，
            // 免得模组拆了还在往 JS 送一个没人认得的 section 类型。
            try { DistrictUploadSection.JsHookOk = false; } catch (Exception) { }

            Visible = false;
            BlueprintHubMod.PanelVisible = false;
            m_View = "list";
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        // ---------------- 面板开关 ----------------

        public static void Toggle() { BlueprintHubUISystem s = Instance; if (s != null) s.SetVisible(!s.Visible); }
        public static void Hide() { BlueprintHubUISystem s = Instance; if (s != null) s.SetVisible(false); }

        public void SetVisible(bool on)
        {
            if (Visible == on) return;
            Visible = on;
            BlueprintHubMod.PanelVisible = on;
            if (on) CatalogService.Ensure().Refresh(false);
            else
            {
                // 0.9.0 需求 4：**关面板不再跳回首页**。以前这里把 m_View 写回 "list" 并关掉详情，
                // 于是「玩家为了看一眼城市而关掉面板」= 那一屏没了（配合前端改成 display:none 不卸载，
                // 现在再开就是上一次那一屏：上传表单填到一半也还在）。
                // 详情与个人页的请求都是幂等的读，留着比关掉更省事，所以这里只留缓存回收一条。

                // 关面板就把临时目录收回上限：这一页看过的封面 + 头像 + 当前草稿预览留着，其余清掉。
                // 需求 8：真正扫盘删文件整段挪到线程池 —— 原来这一步在**关面板那一下**的主线程上跑
                // GetFiles(AllDirectories) + 排序 + 逐个删除，缓存攒满 96 个文件时那就是肉眼可见的一次卡顿。
                // 保留名单在这里算（只是内存里的字符串），跨线程只传名单，不传绑定也不传状态。
                System.Collections.Generic.List<string> keepNames = PanelCacheKeepHint();
                try
                {
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            System.Collections.Generic.HashSet<string> keep =
                                new System.Collections.Generic.HashSet<string>(keepNames, StringComparer.OrdinalIgnoreCase);
                            LocalLibrary.PruneTemp(keep, LocalLibrary.TEMP_KEEP_FILES, LocalLibrary.TEMP_KEEP_BYTES);
                        }
                        catch (Exception ex) { BlueprintHubMod.log.Warn("PruneTemp(bg): " + ex.GetType().Name); }
                    });
                }
                catch (Exception ex) { BlueprintHubMod.log.Warn("PruneTemp queue: " + ex.GetType().Name); }
            }
            Bump();
            BlueprintHubMod.log.Info("面板 " + (on ? "打开" : "关闭"));
        }

        /// <summary>
        /// 本轮允许留在临时目录里的文件名（当前页的封面 + 头像），其它的都是可再生的。
        /// 不用迭代器写：C# 不允许在带 catch 的 try 里 yield（CS1626），而这里什么都可能抛。
        /// </summary>
        private System.Collections.Generic.List<string> PanelCacheKeepHint()
        {
            System.Collections.Generic.List<string> keep = new System.Collections.Generic.List<string>();
            try { keep.Add(Platform.AccountKit.AvatarFile); } catch (Exception) { }
            try
            {
                CatalogService svc = CatalogService.Instance;
                if (svc != null)
                {
                    IReadOnlyList<ListItem> items = svc.Items;
                    for (int i = 0; i < items.Count; i++)
                    {
                        string url = items[i] == null ? null : items[i].CoverUrl;
                        if (string.IsNullOrEmpty(url)) continue;
                        int slash = url.LastIndexOf('/');
                        if (slash >= 0 && slash + 1 < url.Length) keep.Add(url.Substring(slash + 1));
                    }
                }
            }
            catch (Exception) { /* 拿不到清单就只保头像，反正都是可再生的 */ }
            try
            {
                // 当前草稿的预览封面也保住：市辖区面板那颗按钮一直显示着它，删了不会自己长回来
                if (!string.IsNullOrEmpty(UploadService.CoverUrl))
                {
                    int slash = UploadService.CoverUrl.LastIndexOf('/');
                    if (slash >= 0 && slash + 1 < UploadService.CoverUrl.Length)
                        keep.Add(UploadService.CoverUrl.Substring(slash + 1));
                }
            }
            catch (Exception) { }
            return keep;
        }

        /// <summary>状态变了就叫一次：seq +1，主线程下一次 OnUpdate 会把新 JSON 推给前端。</summary>
        public void Bump()
        {
            BlueprintHubUISystem s = Instance;
            if (s == null) s = this;
            s.m_CacheSeq = -1;            // 强制重出 JSON（seq 由服务层提供，这里只保证不会被缓存挡住）
        }

        /// <summary>给非主线程/别的系统用：实例还没建起来时什么都不做（面板还没开，谈不上刷新）。</summary>
        public static void BumpIfAny()
        {
            BlueprintHubUISystem s = Instance;
            if (s != null) s.Bump();
        }

        /// <summary>浮层提示：只交 slug，句子由前端从词典取。</summary>
        private void Toast(string slug, string kind)
        {
            m_ToastSlug = slug ?? string.Empty;
            m_ToastKind = string.IsNullOrEmpty(kind) ? "info" : kind;
            m_ToastUntil = UnityEngine.Time.unscaledTime + 3.2f;
            m_ToastId++;
            Bump();
        }

        // ---------------- 前端 → C# ----------------

        private void OnCmd(string raw)
        {
            try
            {
                if (string.IsNullOrEmpty(raw)) return;
                int bar = raw.IndexOf('|');
                string kind = bar < 0 ? raw : raw.Substring(0, bar);
                string arg = bar < 0 ? string.Empty : raw.Substring(bar + 1);
                CatalogService svc = CatalogService.Ensure();

                switch (kind)
                {
                    case "open": SetVisible(true); break;
                    case "close": SetVisible(false); break;
                    case "toggle": SetVisible(!Visible); break;
                    case "cat": svc.SetCategory(arg); break;
                    case "search": svc.SetSearch(arg); break;
                    case "area": svc.SetArea(arg); break;
                    case "sort": svc.SetSort(arg); break;
                    case "page":
                        int p;
                        if (int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out p)) svc.SetPage(p);
                        break;
                    case "retry": svc.Refresh(true); break;

                    // 0.8.0 需求 4：点赞这条交互整个取消（客户端写不了公共数据面，只有自己看得见的数字是假数字）。
                    // 界面上不留任何「点一下 +1」的东西；套用次数由 ApplyService 在**真套用成功**那一次加。
                    // 需求 6/11：卡片与详情页那颗 = **下载**（搬进本机库），不是计数按钮
                    case "dl": DownloadBlueprint(svc, arg); break;

                    // ---- 0.5.0 需求 7：详情页（点卡片 = 拉这张蓝图的 meta.json，只在这一屏才发这个请求）----
                    case "detail": OpenDetail(svc, arg); break;
                    case "profile": OpenProfile(); break;
                    case "lib": ToggleLibrary(); break;
                    // v0.10.0 需求 13 / 审查 C2：详情页那颗「已下载的蓝图」不走 toggle。
                    // 原先它也发 cmd("lib")，而 ToggleLibrary 只换数据源、**不改 m_View** ——
                    // 玩家人在详情页，点下去之后数据切了、画面没切，看起来就是「这颗按钮点不进去」。
                    // 0.9.0 需求 5 承诺的「点它直接进本机下载页」因此从未真的达成过。
                    // 左栏那颗仍然保持 toggle 语义（人在列表页，换池子就是它该做的事）。
                    case "libgo": OpenLibrary(); break;
                    case "back": GoList(); break;
                    // 0.5.5 需求 4 / 0.8.0 需求 2·3：那颗按钮 = 进上传视图；带参数 = 编辑某一张已有蓝图
                    case "upform": OpenUpload(arg); break;
                    case "pick": PickDistrict(arg); break;
                    case "districts": RescanDistricts(); break;

                    // ---- 需求 5 → 0.9.0 需求 8 → **v0.10.0 需求 12**：截图收件走 Windows 资源管理器 ----
                    // 一条命令两个口：arg = "1" 挑封面（单选）、"0" 挑截图（多选，最多剩余额度）。
                    // 0.9.0 那套面板内截图列表（shots / shotpick）与游戏的 DirectoryBrowserPanel 兜底
                    //（shotcover / shotthumb）三条命令一起退场，Workshop/ShotPicker.cs 整个删掉 ——
                    // 作者点名的就是「不要游戏内部的文件选择器」，留两条路等于把那条他不要的留在包里。
                    case "shotfiles": PickShotFiles(arg); break;
                    case "shotdel": RemoveShot(arg); break;
                    case "shotmove": MoveShot(arg); break;

                    // ---- 0.9.0 需求 10：左边那张 3D 面貌图 ----
                    // 两条都不加新绑定：桥接口形状是冻结的（README 最后一行），只在 OnCmd 里加分支。
                    case "vizregen": Workshop.DistrictViz.Regen(EntityManager, EffectiveDistrict()); Bump(); break;
                    case "coverviz":
                        {
                            // 按下就是「封面 = 左边那张」，一个字节都不转（同一份文件）
                            string verr = UploadService.SetCoverFromViz(Workshop.DistrictViz.FilePath);
                            if (!string.IsNullOrEmpty(verr))
                                Toast(verr == "too-big" ? "SHOT_TOO_BIG" : "SHOT_FAIL", "warn");
                            Bump();
                        }
                        break;

                    // ---- 需求 11：套用（下载之后才有意义；落点 = 当前选中的那块地）----
                    case "apply": RequestApply(svc, arg); break;
                    case "applyundo": RequestApplyUndo(); break;

                    // ---- 0.4.0：右上角那颗是账号按钮；上传在市辖区面板（需求 2/3/4）----
                    // 前端把它那半条钩子挂上没有：两边都成了才算「市辖区面板里有按钮」
                    case "hookok":
                        // 0.5.5：回执进日志。0.5.0 实机「按钮没有」查了半天的教训就是这里没留证据：
                        // 前端现在报的是**活 map 里到底有没有我们的键**，不是「extend 没抛」。
                        if ((arg == "1") != m_JsHookOk)
                            BlueprintHubMod.log.Info("区面板钩子回执：" + (arg == "1" ? "挂上了" : "没挂上"));
                        m_JsHookOk = arg == "1";
                        // 明确听到 0 才把区面板那颗按钮也关掉：C# 写了 section 而 JS 里没有对应组件，
                        // 游戏的 selectedInfoSectionComponents[type] 取到 undefined 就是一条控制台报错（需求 9）。
                        DistrictUploadSection.JsHookOk = arg != "0";
                        Bump();
                        break;
                    // 0.8.0 需求 1：按钮挪进「删除」那一排是靠**包住游戏自己的 ActionsSection 组件**做到的。
                    // 包成功与否必须让 C# 知道：包上了，我们那条独立 section 就不画第二颗按钮（免得出现两颗）。
                    case "actok":
                        bool on = arg == "1";
                        if (on != m_ActionRow)
                            BlueprintHubMod.log.Info("删除那一排的按钮：" + (on ? "已并入" : "没并入，走自己那一行"));
                        m_ActionRow = on;
                        DistrictUploadSection.ActionRowTaken = on;
                        Bump();
                        break;
                    case "account": Platform.AccountKit.SignIn(); break;
                    case "submit": SubmitForm(arg); break;
                    // 0.6.0：个人页改昵称。落本机 + 记待发布档；上服务器走 ingest-draft 那条作者搬运路
                    case "nick": SaveNickname(arg); break;
                    // v0.10.0 撤掉 "nickcancel" 这一条：前端从来没发过它（全仓库搜 cmd("nickcancel") 零命中），
                    // 而它写的是 UploadService.Reset() —— 一旦哪天有人把它接上，玩家正在填的上传表单
                    // 会被「取消改昵称」这个动作整个清空（名字、简介、已选的图全没），正好是 0.9.0 需求 4
                    // 修过的那类「填到一半没了」。昵称的编辑态是纯前端状态，取消就该只在前端收。
                    // 0.8.0 需求 9：退出登录。带二次确认，且说清这是**整个游戏的**平台登出，不只本模组
                    case "logout": AskConfirm("logout", "LOGOUT_TITLE", "LOGOUT_BODY"); break;
                    case "confirm": ResolveConfirm(arg); break;
                    case "confirmno": CloseConfirm(); break;

                    default: BlueprintHubMod.log.Warn("未知命令 " + kind); break;
                }
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("OnCmd: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>
        /// 上传视图里那颗提交（arg 形如「draft|名称|类型|简介」或「publish|…」）。
        /// 名称与类型不含 '|'（名称里出现 '|' 直接去掉，类型是七个已知 id 之一），**简介允许含 '|'，所以它是最后一段**。
        /// 采集用的那个区不从前端传：Entity 不能安全地跨过 JS 边界，C# 侧在条目刷新时已经记下了
        /// （UploadService.ReadyDistrict），玩家也可以在表单里用「重新选择区域」换一块。
        /// </summary>
        private void SubmitForm(string arg)
        {
            string rest = arg ?? string.Empty;
            string mode = string.Empty;
            bool publish = false;
            int p0 = rest.IndexOf('|');
            if (p0 >= 0)
            {
                mode = rest.Substring(0, p0);
                publish = mode == "publish";
                rest = rest.Substring(p0 + 1);
            }
            else
            {
                BlueprintHubMod.log.Warn("submit 缺少模式段：" + rest);
                return;
            }

            string name = rest;
            string cat = string.Empty;
            string desc = string.Empty;
            int p1 = name.IndexOf('|');
            if (p1 >= 0)
            {
                string tail = name.Substring(p1 + 1);
                name = name.Substring(0, p1);
                int p2 = tail.IndexOf('|');
                if (p2 >= 0) { cat = tail.Substring(0, p2); desc = tail.Substring(p2 + 1); }
                else cat = tail;
            }
            name = name.Replace("|", string.Empty).Trim();

            // 「只改表单、先不生成」：类型那排胶囊、以及输入框失焦都走这一条。
            // 为什么要有它：表单值归 C# 存（需求 3：前端不留第二份状态），但玩家换类型不该顺手生成一张草稿。
            if (mode == "form")
            {
                // 需求 10：这一条同时是「玩家到底动过名字没有」唯一的判据处。
                // 判据必须是**值不一样**而不是「收到过 form」：区名回填之后输入框失焦照样会把同一个值发回来
                // （换类型、点空白处都走这条），一律置位就等于「刚跟过去一次名字，从此再也不跟了」。
                if (name != UploadService.FormName) UploadService.FormNameTouched = true;
                UploadService.FormName = name;
                if (!string.IsNullOrEmpty(cat)) UploadService.FormCategory = cat;
                UploadService.FormDesc = desc;
                Bump();
                return;
            }

            // 0.8.0 需求 9：登录只影响「能不能进工坊的投递队列」。
            // 浏览、下载、套用都不需要登录；保存至草稿箱同样不需要 —— 玩家先攒草稿是正常习惯，
            // 所以这里**不再**因为没登录就什么都不让做，只在按「上传工坊」时给一句实话。
            if (publish && !Platform.AccountKit.LoggedIn)
            {
                Toast("NEED_LOGIN_UPLOAD", "warn");
                return;
            }

            Entity target = UploadService.ReadyDistrict;
            if (target == Unity.Entities.Entity.Null && m_Districts.Count > 0)
            {
                // 玩家没在区面板点过按钮（从顶栏进来的），但表单里已经选好了一块：用选中的那块
                for (int i = 0; i < m_Districts.Count; i++)
                    if (m_Districts[i] != null && m_Districts[i].Ent == m_PickedDistrict) { target = m_PickedDistrict; break; }
            }

            string err = UploadService.Save(target, name, cat, desc, publish);
            if (err.Length == 0)
            {
                Toast(publish ? "SUBMIT_OK" : "SAVE_DRAFT_OK", "ok");
                ProfileService.Refresh(true);        // 刚生成的那张必须立刻出现在个人页的草稿箱里（需求 4）
                if (!publish) m_View = "profile";    // 存完草稿把人带到草稿箱：看得见摸得着的下一步
                else GoList();                        // 提交进投递队列之后回首页，别停在一张已经作废的表单上
                UploadService.Reset();
            }
            else if (err == "busy") { /* 正在采集：上一次点击还没跑完，不叠第二次 */ }
            else Toast(err != null && err.StartsWith("too-big", StringComparison.Ordinal)
                ? "DUPLOAD_TOO_BIG" : "DUPLOAD_FAIL", "warn");
            Bump();
        }

        /// <summary>
        /// 改昵称（0.6.0）。保存成功给一句实话说清两件事 —— 本机立刻生效、
        /// 上服务器是随下一次投递（客户端里没有能写公共仓库的凭据，这是定死的纪律）。
        /// </summary>
        private void SaveNickname(string arg)
        {
            string err = UploadService.SaveAuthorName(arg);
            if (err.Length == 0)
            {
                Toast("NICK_SAVED", "ok");
                Workshop.ProfileService.InvalidateServerName();
                Workshop.ProfileService.Refresh(true);
            }
            else if (err == "len") Toast("NICK_BAD_LEN", "warn");
            else if (err == "char") Toast("NICK_BAD_CHAR", "warn");     // 0.8.0 需求 8：首字符必须是英文字母
            else Toast("NICK_IO", "error");     // "error" 才对得上 .bph-toast-err（前端认的是这个字面量）
            Bump();
        }

        // ---------------- 0.8.0 需求 2/3：表单与区的关系 ----------------

        /// <summary>
        /// 打开上传视图。arg 空 = 新建一张蓝图；arg = 蓝图 ID（详情页那颗「编辑」）= 带着那一张的字段重新进表单。
        /// 0.7.0 及以前这里会在「没有选中市辖区」时一句 DUPLOAD_NONE 顶回去 —— 那是一条死路：
        /// 玩家不知道要先选中区，或者压根是从顶栏进来的。现在照样打开，表单里那块「重新选择区域」
        /// 就是给他一个不用回区面板也能挑地方的入口（需求 3：整条流程要按正常习惯走得通）。
        /// </summary>
        private void OpenUpload(string bpId)
        {
            // 需求 3「点上传蓝图就自动进上传视图」的最后一环：区面板那颗按钮长在**游戏自己的**面板里，
            // 玩家完全可能一次都没打开过模组面板。以前这里只改 m_View 不碰 Visible，
            // 于是从区面板点下去 = 状态换了而画面没开 = 玩家看到的「点了没反应」。
            SetVisible(true);
            RescanDistricts();
            // v0.10.0 需求 12：这里原来是 `ShotPicker.Refresh()`（面板内那份截图目录列表），
            // 收件改走资源管理器之后那份列表整个退场，进来什么都不用预热 ——
            // 少一次后台扫盘，也少一处「玩家没点选图却已经在读他的图片目录」的隐私面。
            // 0.9.0 需求 10 + v0.10.0 需求 15：**按需**出图。
            // 0.9.0 这里是无条件 `Request`：每按一次上传按钮、每回一次表单，都把这块地的四叉树重采一遍、
            // 把那张 SVG 重画一遍 —— 作者点名的「渲染后不要自动重新渲染」「草稿箱点击不重新生成」就是这个。
            // Ensure 只在「没有图 / 换了区 / 手上那张的文件已经不在了」时才真的发起（判据见 Bpc.VizGate）。
            // 需求 12「每次点击都是独立的新蓝图」不受影响：那是 bpId（OpenNew 每次新分配），与这张预览图无关。
            if (string.IsNullOrEmpty(bpId)) UploadService.OpenNew(NextCategory());
            else PrepareEdit(bpId);
            string dname = EffectiveDistrictName();
            if (dname.Length > 0) UploadService.ApplyDistrictName(dname);   // 需求 10：默认名跟着区名
            Workshop.DistrictViz.Ensure(EntityManager, EffectiveDistrict());
            m_View = "upload";
            Bump();
        }

        /// <summary>表单默认类型：跟着左栏当前选中的那一类走（玩家刚在找住宅区蓝图，表单就先给住宅区）。</summary>
        private string NextCategory()
        {
            CatalogService svc = CatalogService.Instance;
            string c = svc == null ? null : svc.Query.Category;
            return Bpc.CatalogKit.IsKnownCategory(c) ? c : Bpc.CatalogKit.CategoryIds[0];
        }

        /// <summary>
        /// 「编辑」进来：把那张蓝图的字段填回表单。
        /// 工坊上那一条（详情页那颗）从目录里读；**草稿箱里还没发布过的那一条**目录里没有，
        /// 于是读本机草稿目录的 meta.json（0.8.0 需求 5：草稿点开必须回到上传视图，不能变成一张空白新表）。
        /// 截图**暂存**不做回填：草稿/工坊上的图片文件与本机临时目录不同源，
        /// 与其显示一堆点不开的缩略图，不如让玩家重新选（界面上那一格是空的，一眼看得出来）。
        /// </summary>
        private void PrepareEdit(string bpId)
        {
            ListItem it = FindItem(bpId);
            if (it == null)
            {
                if (UploadService.OpenDraftForm(bpId)) return;
                UploadService.OpenNew(NextCategory());
                return;
            }
            string cat = it.Categories != null && it.Categories.Length > 0 ? it.Categories[0] : NextCategory();
            string created = DetailService.Current != null && DetailService.BpId == bpId
                ? DetailService.Current.CreatedAt : it.CreatedAt;
            UploadService.OpenForEdit(bpId, it.Name, cat, it.Description, created ?? string.Empty);
        }

        private ListItem FindItem(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return null;
            if (DetailService.Open && DetailService.BpId == bpId && DetailService.Item != null) return DetailService.Item;
            CatalogService svc = CatalogService.Instance;
            if (svc == null) return null;
            IReadOnlyList<ListItem> items = svc.Items;
            for (int i = 0; i < items.Count; i++)
                if (items[i] != null && items[i].Id == bpId) return items[i];
            return null;
        }

        /// <summary>「重新选择区域」：把当前存档里所有市辖区列一遍（需求 2：让玩家自己决定这块数据从哪来）。</summary>
        private void RescanDistricts()
        {
            try
            {
                Game.UI.NameSystem names = null;
                try { names = World.GetOrCreateSystemManaged<Game.UI.NameSystem>(); }
                catch (Exception) { names = null; }
                var list = Workshop.DistrictGeometry.Rescan(EntityManager, names);
                m_Districts.Clear();
                for (int i = 0; i < list.Count; i++) m_Districts.Add(list[i]);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("重新列区: " + ex.GetType().Name); }
            Bump();
        }

        /// <summary>玩家在下拉里选了第 i 块地：记下这块地，并把它的数据读进表单（面积/轮廓跟着换）。</summary>
        private void PickDistrict(string arg)
        {
            int i;
            if (!int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return;
            if (i < 0 || i >= m_Districts.Count || m_Districts[i] == null) return;
            m_PickedDistrict = m_Districts[i].Ent;
            UploadService.ReadyDistrict = m_PickedDistrict;
            // 需求 10：换一块地 = 默认名换成那块地的名字，但**只在玩家没自己起过名字的时候**
            // （判据是 UploadService.FormNameTouched 那一格，理由写在那里）。
            UploadService.ApplyDistrictName(m_Districts[i].Name ?? string.Empty);
            // 0.9.0 需求 10 + v0.10.0 需求 15：换一块地就换一幅面貌图。
            // 「换了区」正是 Ensure 该放行那一支（签名不一样 → 真的重采重画）；
            // 而对**同一块地**重复点一次，Ensure 什么都不做 —— 重采是主线程重活，白跑一次就卡一次（需求 8）。
            Workshop.DistrictViz.Ensure(EntityManager, m_PickedDistrict);
            BlueprintHubMod.log.Info("表单换块地：" + m_Districts[i].Name + "（" + m_Districts[i].AreaU + "u）");
            Bump();
        }

        private Unity.Entities.Entity m_PickedDistrict = Unity.Entities.Entity.Null;

        /// <summary>
        /// 这一屏表单上「这块地叫什么、多大」的**唯一出处**：玩家在下拉里挑的那一块优先，
        /// 否则就是他现在选中的那一个区（<c>DistrictUploadSection</c> 每帧维护的那份）。
        /// 需求 10 的默认名、界面上的区名与面积数字都读这里 —— 两处各算一次迟早对不上
        /// （0.8.0 那条「按钮上还是上一块的面积」就是这么来的）。
        /// </summary>
        private void EffectiveDistrictInfo(out string name, out long areaU)
        {
            name = DistrictUploadSection.ReadyName ?? string.Empty;
            areaU = DistrictUploadSection.ReadyAreaU;
            if (m_PickedDistrict == Unity.Entities.Entity.Null) return;
            for (int i = 0; i < m_Districts.Count; i++)
            {
                var o = m_Districts[i];
                if (o == null || o.Ent != m_PickedDistrict) continue;
                name = o.Name ?? string.Empty;
                areaU = o.AreaU;
                return;
            }
        }

        /// <summary>只要名字的那一处（需求 10 的默认名）。</summary>
        private string EffectiveDistrictName()
        {
            string n; long u;
            EffectiveDistrictInfo(out n, out u);
            return n ?? string.Empty;
        }

        /// <summary>
        /// 这一屏「当前算作采集对象」的那块地：玩家在下拉里挑的那块优先，
        /// 否则就是游戏里当前选中的那个区。表单提交与 3D 面貌图都用它，两处各算一次必然对不上。
        /// </summary>
        private Unity.Entities.Entity EffectiveDistrict()
        {
            Unity.Entities.Entity e = m_PickedDistrict != Unity.Entities.Entity.Null ? m_PickedDistrict : UploadService.ReadyDistrict;
            if (e == Unity.Entities.Entity.Null) return Unity.Entities.Entity.Null;
            try { return EntityManager.Exists(e) ? e : Unity.Entities.Entity.Null; }
            catch (Exception) { return Unity.Entities.Entity.Null; }
        }

        // ---------------- 需求 5 → v0.10.0 需求 12：截图收件走 Windows 资源管理器 ----------------

        /// <summary>
        /// 弹一次 Windows 资源管理器收图（需求 12，作者原话「从资源管理器选，一次多张、最多 7 张，
        /// 不是游戏内部文件选择器」）。
        ///
        /// 三条路的取舍（为什么不是 0.9.0 那两个）：
        ///  · <c>Game.UI.Editor.DirectoryBrowserPanel</c>（0.8.0）与面板内自列目录（0.9.0）都不是资源管理器，
        ///    作者实机看过之后点名要换掉；
        ///  · 原生对话框必须**在主线程**弹（WinForms 的消息循环），而 <c>OnCmd</c> 正是主线程跑的路径，
        ///    不需要跨线程调度，也不会把 COM/窗口站的状态带到别的线程上；
        ///  · 弹出来那一段时间游戏帧是停的（原生模态循环）。这是**玩家自己按下去的一次动作**，
        ///    不是每帧/定时成本，而且取消就在原地等 —— 与《性能红线》里「不许有轮询/每帧重活」不冲突。
        ///    会停的是渲染与模拟帧，不是存档写入（存档那条路本来就不在这条路上）。
        ///
        /// arg = "1" → 挑封面（**单选**：封面只有一张，多选了也只能用第一张，那就别给一个会让人误会的多选框）；
        ///       其它 → 挑截图（**多选**，上限按表单里还没占掉的额度算）。
        /// </summary>
        private void PickShotFiles(string arg)
        {
            bool cover = arg == "1";
            int max = cover ? 1 : System.Math.Max(0, UploadService.MAX_THUMBS - UploadService.Thumbs.Count);
            if (!cover && max == 0)
            {
                Toast("SHOT_FULL", "warn");       // 已经收满：一句话挡住，不弹一个注定什么都收不进的对话框
                return;
            }

            string[] files = Platform.NativeOpenDialog.PickImages(ShotStartDir(), max);
            if (files == null || files.Length == 0)
            {
                // null = 取消或对话框失败。两种情况给的反馈是同一句「没拿到图片」，
                // 因为对玩家来说要做的动作一样：再看一眼是不是选错了/没选。表单其余部分维持原样。
                if (files == null) Toast("SHOT_FAIL", "warn");
                Bump();
                return;
            }

            string firstErr = string.Empty;
            int added = 0;
            for (int i = 0; i < files.Length; i++)
            {
                string err = UploadService.AddShot(files[i], cover);
                if (err.Length == 0) { added++; if (cover) break; }   // 封面只要一张，收到就收工
                else if (firstErr.Length == 0) firstErr = err;
            }

            if (added > 0 && firstErr.Length == 0) Toast("SHOT_OK", "ok");
            else if (added > 0) Toast(ErrToShotSlug(firstErr), "warn");   // 收到一部分，同时照实说有一句没收到
            else Toast(firstErr.Length > 0 ? ErrToShotSlug(firstErr) : "SHOT_FAIL", "warn");
            BlueprintHubMod.log.Info("资源管理器收件：" + files.Length + " 个里收下 " + added + " 个（cover=" + (cover ? "1" : "0") + "）");
            Bump();
        }

        /// <summary>AddShot 的英文键 → 词条 slug。判据只在 <see cref="UploadService.AddShot"/> 那一处，这里只是翻译。</summary>
        private static string ErrToShotSlug(string err)
        {
            if (err == "too-big") return "SHOT_TOO_BIG";
            if (err == "full") return "SHOT_FULL";
            return "SHOT_FAIL";       // bad-file / io 都归这一句
        }

        /// <summary>起始目录：Photo Mode 落盘的那一处优先（玩家最常去），不存在就退回游戏的持久目录。</summary>
        private string ShotStartDir()
        {
            try
            {
                string screenshots = System.IO.Path.Combine(
                    UnityEngine.Application.persistentDataPath, "Screenshots");
                if (System.IO.Directory.Exists(screenshots)) return screenshots;
            }
            catch (Exception) { }
            try { return UnityEngine.Application.persistentDataPath; }
            catch (Exception) { return string.Empty; }
        }

        private void RemoveShot(string arg)
        {
            int i;
            if (!int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return;
            UploadService.RemoveShot(i);
            Bump();
        }

        private void MoveShot(string arg)
        {
            // 形状 "from:to"（不用 '|'，命令串的分隔符已经归 kind 用了）
            if (string.IsNullOrEmpty(arg)) return;
            int colon = arg.IndexOf(':');
            if (colon < 0) return;
            int from, to;
            if (!int.TryParse(arg.Substring(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out from)) return;
            if (!int.TryParse(arg.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out to)) return;
            UploadService.MoveThumb(from, to);
            Bump();
        }

        // ---------------- 0.8.0 需求 6/11：下载与套用 ----------------

        private void DownloadBlueprint(CatalogService svc, string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            ListItem it = FindItem(bpId);
            if (it == null) { Toast("DL_FAIL", "warn"); return; }
            if (LibraryService.Has(bpId)) { Toast("DL_DONE", "ok"); return; }   // 已经在库里：不重复搬，内容寻址也不会变
            LibraryService.Download(bpId, it);
        }

        private void RequestApply(CatalogService svc, string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            ApplyService.Request(bpId, m_PickedDistrict != Unity.Entities.Entity.Null ? m_PickedDistrict : UploadService.ReadyDistrict);
        }

        private void RequestApplyUndo() { ApplyService.UndoLast(); }

        /// <summary>
        /// 详情页那一块的套用状态（需求 11）。整块由 <see cref="ApplyService"/> 自己写：
        /// 相位、进度、跳过数、落点都在它那儿，这里只负责把它挂进这一屏的 JSON。
        /// 前端用 <c>apply.bpId === item.id</c> 判断这块进度是不是眼下这张蓝图的（不是就当空闲）。
        /// </summary>
        private void WriteApply(JsonWriter w, string bpId)
        {
            ApplyService.WriteBlock(w);
        }

        /// <summary>
        /// 套用的落点（需求 11）：这块地的中心（世界米）与那里地面多高。
        /// 采不到地形就退回 y=0 —— 建筑与路段都带「贴地」标记（<c>m_ParentMesh = -1</c>），
        /// 生成系统自己会去采样，我们给的这点高程只影响那些明确带抬升的东西（桥/高架），不该因此把整次套用拒掉。
        /// </summary>
        public bool GroundOf(Entity e, out double x, out double y, out double z)
        {
            x = y = z = 0d;
            try
            {
                if (e == Entity.Null || !EntityManager.Exists(e)) return false;
                double cx, cz;
                if (!Workshop.DistrictGeometry.CenterOf(EntityManager, e, out cx, out cz)) return false;
                x = cx; z = cz;
                try
                {
                    Game.Simulation.TerrainSystem ts = World.GetOrCreateSystemManaged<Game.Simulation.TerrainSystem>();
                    Game.Simulation.TerrainHeightData hd = ts.GetHeightData();
                    y = Game.Simulation.TerrainUtils.SampleHeight(ref hd, new Unity.Mathematics.float3((float)cx, 0f, (float)cz));
                }
                catch (Exception ex)
                {
                    y = 0d;
                    BlueprintHubMod.log.Warn("地面高: " + ex.GetType().Name);
                }
                return true;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("落点: " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// 左栏那颗（需求 6）：在「工坊」与「本机已下载」之间来回切。
        /// 人已经站在列表页上，所以只需要换数据源 —— 这是 toggle 语义唯一该留的地方。
        /// </summary>
        private void ToggleLibrary()
        {
            m_Lib = !m_Lib;
            PrepareLibrary(m_Lib);
            Bump();
        }

        /// <summary>
        /// 详情页那颗「已下载的蓝图」（v0.10.0 需求 13 / 审查 C2）：它得真的把人带进本机库**那一屏**。
        /// 0.9.0 让它复用了 cmd("lib")，而那条只改 <c>m_Lib</c> 不改 <c>m_View</c> ——
        /// 于是数据源换了、画面还停在详情页，玩家看到的症状就是「这颗点不进去」。
        /// 这里明确不 toggle：已经在库里时再点一次也不该被扔回工坊。
        /// </summary>
        private void OpenLibrary()
        {
            m_Lib = true;
            m_View = "list";
            DetailService.Close();            // 与 GoList 同一条收尾：掐掉在飞的 meta 请求，别让它回来时把列表页撑重画
            PrepareLibrary(true);
            Bump();
        }

        /// <summary>两条路共用的那半步：回到第 1 页 + 要进库就先扫一次盘（本机库那份是磁盘上的，可能被别人删过）。</summary>
        private void PrepareLibrary(bool on)
        {
            CatalogService svc = CatalogService.Ensure();
            svc.SetPage(1);
            if (on) LibraryService.RefreshFromDisk();
            BlueprintHubMod.log.Info("列表数据源：" + (on ? "本机已下载" : "工坊"));
        }

        // ---------------- 0.8.0 需求 9：二次确认（登出）----------------

        private void AskConfirm(string id, string titleSlug, string bodySlug)
        {
            m_ConfirmId = id;
            m_ConfirmTitle = titleSlug;
            m_ConfirmBody = bodySlug;
            Bump();
        }

        private void CloseConfirm()
        {
            m_ConfirmId = string.Empty;
            Bump();
        }

        /// <summary>
        /// 「确认」按下：目前是登出这一条。
        ///
        /// v0.10.0 需求 11：整条动作交回 <see cref="Platform.AccountKit.SignOut"/>，这里只管「人往哪走」与「说一句」。
        /// 为什么搬走（审查 C1 的后半）：判据需要知道「这次退出是玩家要求的」这一格上下文，
        /// 而那一格必须与读平台态的 <c>AccountKit.Tick</c> 待在同一个类里 —— 留在桥层就等于把判据劈成两半，
        /// 下一轮又会有人只改一边。
        /// FACT（research/api-PlatformManager.txt:785）：<c>PlatformManager.SignOut()</c> 转给
        /// <c>m_PrincipalPlatform.SignOut()</c> —— 这是**整个游戏的**平台登出，不是模组自己的会话，
        /// 界面上那句确认文案与这个事实一致（我们不假装只退了模组）。
        /// </summary>
        private void ResolveConfirm(string id)
        {
            if (id != m_ConfirmId) { CloseConfirm(); return; }
            CloseConfirm();
            if (id != "logout") return;
            bool called = false;
            try { called = Platform.AccountKit.SignOut(); }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("SignOut: " + ex.GetType().Name + " " + ex.Message);
                called = false;
            }
            GoList();      // 需求 9 + 11：退出登录之后回到首页（不留在一张已经没有权限的个人页上）
            if (called) Toast("LOGOUT_DONE", "ok");
            else Toast("LOGOUT_FAIL", "warn");
            Bump();
        }

        // ---------------- 三个视图（需求 4 / 7）----------------

        /// <summary>
        /// 点卡片：进详情页。列表项已经在内存里（名字/封面/计数），所以这里只补 meta.json 那一块，
        /// 而且 <see cref="DetailService"/> 对同一张蓝图只发一次请求 —— 返回列表再点进来不打网络。
        /// </summary>
        private void OpenDetail(CatalogService svc, string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            ListItem found = null;
            IReadOnlyList<ListItem> items = svc.Items;
            for (int i = 0; i < items.Count; i++)
            {
                ListItem it = items[i];
                if (it != null && it.Id == bpId) { found = it; break; }
            }
            if (found == null)
            {
                BlueprintHubMod.log.Warn("详情：目录里找不到 " + bpId);
                Toast("DETAIL_ERR", "warn");
                return;
            }
            m_View = "detail";
            DetailService.Show(bpId, found);
            Bump();
        }

        /// <summary>
        /// 个人页（需求 4：已经登录时点右上角那颗应该到**模组自己的**个人页，而不是平台的账号页）。
        /// 草稿箱要扫盘，所以整段交后台（DetailService/ProfileService 都不在主线程读盘）；
        /// 限流由 ProfileService 自己管：只有生成过新草稿才 force 一次。
        /// </summary>
        private void OpenProfile()
        {
            m_View = "profile";
            ProfileService.Refresh(false);
            Bump();
        }

        /// <summary>返回列表：关掉详情（顺带掐掉在飞的 meta 请求），个人页的快照留着，下次进来不重扫。</summary>
        private void GoList()
        {
            m_View = "list";
            DetailService.Close();
            Bump();
        }

        // ---------------- C# → 前端 ----------------

        /// <summary>
        /// 兜底：官方条目没挂上时（游戏大版本改了内部结构），C# 自己盯选中的是不是市辖区，
        /// 这样主面板那条「先选中区再点按钮」的退路也还能走通 —— 不能让玩家卡在死路上。
        /// 限流 0.5 秒一次：这一步每帧跑没意义，选中区是玩家动作，不是每帧变化的量。
        /// </summary>
        private float m_NextProbe;

        private void ProbeSelectionFallback()
        {
            if (m_HasDistrictSection) return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < m_NextProbe) return;
            m_NextProbe = now + 0.5f;
            try
            {
                Game.UI.InGame.SelectedInfoUISystem sis =
                    World.GetOrCreateSystemManaged<Game.UI.InGame.SelectedInfoUISystem>();
                Entity e = sis != null ? sis.selectedEntity : Entity.Null;
                UploadService.ReadyDistrict = e != Entity.Null && EntityManager.HasComponent<Game.Areas.District>(e) ? e : Entity.Null;
            }
            catch (Exception) { UploadService.ReadyDistrict = Entity.Null; }
        }

        private string GetState()
        {
            // 账号是外部事件（玩家可能在游戏菜单里刚登录完），限流读一次；变化会自己 Bump
            Platform.AccountKit.Tick();
            ProbeSelectionFallback();

            // 0.9.0 需求 10：3D 面貌图的采集/调度。没有待办时 DistrictViz.Tick **立刻返回**
            //（一个算术都不做），所以这里不是「每帧遍历」；有待办时它把采集推到这一帧跑。
            // 画图那整段在 DistrictViz 内部丢给后台线程，Cohtml 主线程一帧都不占。
            if (Visible && m_View == "upload")
            {
                try { Workshop.DistrictViz.Tick(EntityManager); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("viz tick: " + ex.GetType().Name); }
            }

            CatalogService svc = CatalogService.Instance;
            // v0.10.0 审查 C4：后台线程交回来的新数据要在这里（主线程）算成这一屏的结果，
            // 而且必须**在算 seq 之前** —— 反过来的话会有一帧「Status 已经 ready、卡片还是上一页」。
            // 没有欠账时它只是一次整数比较（这条 getter 每帧跑，性能红线）。
            if (svc != null)
            {
                try { svc.PumpRecompute(); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("catalog pump: " + ex.GetType().Name); }
            }
            int seq = (svc == null ? 0 : svc.Seq) * 4 + (Visible ? 2 : 0);
            int opacity = (int)Math.Round(BlueprintHubSetting.s_PanelOpacity * 100f);
            seq += opacity;
            // 3D 面貌图是在**后台线程**画完的，主线程这边只有一个世代号能看出「变了」——
            // 不把它算进缓存判据，界面就永远停在「生成中」。
            int vizVer = Workshop.DistrictViz.Version;
            seq = seq * 1021 + vizVer;

            // 区面板那一行的按钮/面积跟着**玩家的选中动作**变，而玩家选区不会经过我们的任何命令通道，
            // 所以这三个值必须自己参与缓存判据 —— 少了这一条，表现就是「换了一块地，按钮上还是上一块的面积」。
            bool picked = DistrictSelected();
            long areaU = DistrictUploadSection.ReadyAreaU;
            string dname = DistrictUploadSection.ReadyName ?? string.Empty;

            // 只有 toast 在倒计时这一种情况会「seq 没变但内容变了」：用 toastId 参与哈希
            if (m_ToastUntil > 0f && UnityEngine.Time.unscaledTime > m_ToastUntil)
            {
                m_ToastUntil = 0f;
                m_ToastSlug = string.Empty;
                m_CacheSeq = -1;
            }

            if (seq == m_CacheSeq && Visible == m_CacheVisible && opacity == m_CacheOpacity
                && picked == m_CachePicked && areaU == m_CacheAreaU && dname == m_CacheDistrictName
                && m_CacheJson.Length > 0)
                return m_CacheJson;

            m_CacheSeq = seq;
            m_CacheVisible = Visible;
            m_CacheOpacity = opacity;
            m_CachePicked = picked;
            m_CacheAreaU = areaU;
            m_CacheDistrictName = dname;
            try { m_CacheJson = Build(svc, opacity); }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("Build state: " + ex.GetType().Name + " " + ex.Message);
                m_CacheJson = "{\"seq\":" + seq + ",\"visible\":" + (Visible ? "true" : "false")
                    + ",\"status\":\"error\",\"statusSlug\":\"ERR_TITLE\",\"statusDetail\":\""
                    + Json.Quote(ex.GetType().Name).Trim('"') + "\"}";
            }
            return m_CacheJson;
        }

        private string Build(CatalogService svc, int opacityPercent)
        {
            JsonWriter w = new JsonWriter();
            w.BeginObj();
            w.Num("seq", m_CacheSeq);
            w.Bool("visible", Visible);
            w.Str("view", m_View);
            w.Num("opacity", opacityPercent / 100d);
            w.Str("lang", LocaleTable.ActiveLocale);
            w.Bool("dev", WorkshopClient.UsingDevCatalog);
            w.Str("modVersion", BlueprintHubMod.kVersion);
            w.Str("titleSlug", "PANEL_TITLE");
            w.Str("hotkey", BlueprintHubSetting.BoundKeyText);
            // 需求 6：同一套卡片、同一个左栏、同一套筛选，数据源可以是工坊也可以是本机库
            w.Bool("lib", m_Lib);

            bool toastLive = m_ToastUntil > 0f && UnityEngine.Time.unscaledTime <= m_ToastUntil;
            if (toastLive)
            {
                w.BeginObj("toast");
                w.Num("id", m_ToastId);
                w.Str("slug", m_ToastSlug);
                w.Str("kind", m_ToastKind);
                w.End();
            }

            // 需求 9：二次确认那一层（现在只有登出用）。句子仍然只在词典里：这里发的是 slug。
            if (m_ConfirmId.Length > 0)
            {
                w.BeginObj("confirm");
                w.Str("id", m_ConfirmId);
                w.Str("titleSlug", m_ConfirmTitle);
                w.Str("bodySlug", m_ConfirmBody);
                w.End();
            }

            if (svc == null)
            {
                w.Str("status", "loading");
                w.Str("statusSlug", "STATUS_LOADING");
                w.End();
                return w.Finish();
            }

            BrowseKit.Meta meta = svc.Meta;
            // 数据源：工坊目录 or 本机已下载（需求 6）。两条都过同一条 BrowseKit.Run，
            // 所以「这一页能不能筛/能不能翻页」不会出现只有一边能用的情况。
            List<ListItem> source = m_Lib ? LibraryItems() : svc.Items;
            BrowseKit.Result res = m_Lib ? BrowseKit.Run(source, EffectiveQuery(svc)) : (svc.Last ?? new BrowseKit.Result());
            string status = svc.Status ?? "loading";
            if (m_Lib) status = source.Count == 0 ? "library" : "ready";
            // 查询条件把「已就绪但这一屏没结果」和「库里真没东西」分开：前者要显示清空筛选的引导
            if (status == "ready" && res.Slice.Count == 0) status = "noresult";
            w.Str("status", status);
            w.Str("statusSlug", string.IsNullOrEmpty(svc.StatusSlug) ? SlugForStatus(status) : svc.StatusSlug);
            w.Str("statusDetail", svc.StatusDetail ?? string.Empty);
            w.Bool("truncated", !m_Lib && svc.Truncated);
            // 一页几张由**索引**说了算（需求 6 改成 20 之后，线上没重新生成 index 时仍然是 15）：
            // 封顶张数与分页条都得用同一个生效值，不然「共 N 张」和实际页码会互相打脸。
            int pageSize = EffectivePageSize(svc);
            w.Num("maxItems", BrowseKit.MAX_ALL_PAGES * pageSize);
            // 那句换算提示的两个数：1u 的边长（米）与 1 地图区块等于多少 u。数字由常量算，不写死。
            w.Str("cellM", CatalogKit.CELL_EDGE_M.ToString("0.#", CultureInfo.InvariantCulture));
            w.Str("tileU", BrowseKit.TileUValue());

            // ---- 账号（需求 4：顶栏那颗按钮 = 模组个人页的入口）----
            // 只读官方登录态：登录了就画署名首字母头像，没登录就显示「登录」；本模组不存任何凭据。
            // authorId = 本机作者键（IdentityKit 在 OnCreate 里算过一次并缓存，这里只是读字段）：
            // 个人页用它挑出「我发布的」，它不是 SteamID 也不是账号名，进公开仓库的是同一串（需求 1 的口径）。
            // 0.8.0 需求 8：这一层不再有 avatar —— 头像一律是「纯色底 + 署名首字母」，平台图片不取了。
            w.BeginObj("account");
            w.Bool("loggedIn", AccountKit.LoggedIn);
            w.Str("author", UploadService.AuthorName());
            w.Str("authorId", string.IsNullOrEmpty(svc.PlayerKey) ? string.Empty : svc.PlayerKey);
            w.End();

            // ---- 挂钩情况：市辖区面板那颗按钮没挂上时，主面板要留一条能走通的路（不死路）----
            w.BeginObj("hooks");
            w.Bool("districtSection", m_HasDistrictSection && m_JsHookOk);
            w.Bool("actionRow", m_ActionRow);        // 0.8.0 需求 1：按钮并进「删除」那一排成了没有
            w.End();

            // ---- 选中项（0.8.0 需求 1/2）：区面板那一行的按钮只在选中的是市辖区时出现 ----
            // 判据直接取 DistrictUploadSection.OnUpdate 每帧维护的那个字段（它才是「现在选中的是不是区」的真值），
            // 不在这里再算一遍 HasComponent —— 两处判据迟早会打架，而打架的表现是「按钮在区上不出现」。
            w.BeginObj("district");
            w.Bool("selected", DistrictSelected());
            w.Str("name", DistrictUploadSection.ReadyName ?? string.Empty);
            w.Num("areaU", DistrictUploadSection.ReadyAreaU);
            w.End();

            // ---- 左栏：类型（需求 8：最上面是「全部」，其下 7 类；需求 9：选中项的定义显示在列表下方）----
            // 词条 slug 由 id 推，句子留给词典 —— 本文件不出现任何玩家可见句子。
            w.BeginArr("categories");
            IReadOnlyList<ListItem> all = source;
            w.BeginObj();
            w.Str("id", "all");
            w.Str("slug", "CAT_all");
            w.Str("descSlug", "");                 // 作者要求：全部不需要定义说明
            w.Str("label", "all");
            w.Num("count", all.Count);
            w.Bool("selected", string.IsNullOrEmpty(svc.Query.Category) || svc.Query.Category == "all");
            w.End();
            for (int i = 0; i < CatalogKit.CategoryIds.Length; i++)
            {
                string id = CatalogKit.CategoryIds[i];
                int count = 0;
                for (int j = 0; j < all.Count; j++)
                    if (BrowseKit.CategoryMatches(all[j], id)) count++;
                w.BeginObj();
                w.Str("id", id);
                w.Str("slug", "CAT_" + id);
                w.Str("descSlug", "DESC_" + id);
                w.Str("label", id);                 // 未知 id 才用得上；已知 id 前端按 slug 取词
                w.Num("count", count);
                w.Bool("selected", svc.Query.Category == id);
                w.End();
            }
            w.End();
            // 当前选中类型（含「全部」）：左栏下方那句定义说明取它的 descSlug
            w.Str("catSlug", "CAT_" + (string.IsNullOrEmpty(svc.Query.Category) ? "all" : svc.Query.Category));
            w.Str("catDescSlug", string.IsNullOrEmpty(svc.Query.Category) || svc.Query.Category == "all"
                ? "" : "DESC_" + svc.Query.Category);

            // ---- 菜单条 ----
            BrowseKit.Query q = svc.Query;
            w.BeginObj("menu");
            w.Str("search", q.Search ?? string.Empty);
            w.Str("area", q.Area);
            w.Str("areaSlug", "AREA_" + q.Area);
            w.BeginArr("areas");
            // 0.8.0 需求 7：三档变四档（2000u / 6000u / 24000u，最后一档叫「超大」）
            for (int i = 0; i < CatalogKit.AreaIds.Length; i++) WriteOption(w, CatalogKit.AreaIds[i]);
            w.End();
            w.Str("sort", q.Sort);
            w.Str("sortSlug", "SORT_" + q.Sort);
            w.BeginArr("sorts");
            for (int i = 0; i < CatalogKit.SortIds.Length; i++)
                WriteOption(w, CatalogKit.SortIds[i]);
            w.End();
            w.Num("page", res.Page);
            w.Num("pages", res.Pages);
            w.Num("total", res.Total);
            w.Num("pageSize", pageSize);
            w.End();

            // ---- 卡片：一排 4 张 × 5 排 ----
            w.BeginArr("items");
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < res.Slice.Count; i++) WriteItem(w, res.Slice[i], svc, now);
            w.End();

            // ---- 详情 / 个人页 / 上传：只在真站着那一屏时才发（需求 8：列表页每帧的 JSON 不该被资产表撑胖）----
            if (m_View == "detail") WriteDetail(w, svc, now);
            else if (m_View == "profile") WriteProfile(w, svc, now);
            else if (m_View == "upload") WriteUpload(w);

            w.End();
            return w.Finish();
        }

        /// <summary>
        /// 本机库那一份卡片清单（需求 6）：下载时抄在 library.json 里的那些字段，
        /// 现场补上「封面已经取到就有 URL」，然后当普通列表用同一条筛选/排序/分页走。
        /// </summary>
        private List<ListItem> LibraryItems()
        {
            List<ListItem> list = new List<ListItem>();
            List<LibraryService.Row> rows = LibraryService.Rows;
            for (int i = 0; i < rows.Count; i++)
            {
                LibraryService.Row r = rows[i];
                if (r == null || r.Item == null) continue;
                list.Add(r.Item);
            }
            // 封面走目录那一套取图逻辑：库里的条目没有 CoverUrl 就排队去取（同一条路，不写第二份）
            CatalogService svc = CatalogService.Instance;
            if (svc != null) { try { svc.EnsureCovers(list); } catch (Exception) { } }
            return list;
        }

        /// <summary>本机库那一屏的查询：搜索词不适用（库里的东西都是玩家自己下的，量小），面积/类型/排序照用。</summary>
        private BrowseKit.Query EffectiveQuery(CatalogService svc)
        {
            BrowseKit.Query q = svc.Query;
            q.Search = string.Empty;
            q.PageSize = EffectivePageSize(svc);
            return q;
        }

        /// <summary>当前生效的一页张数：索引给了就用索引的，没给才退回编译期常量。</summary>
        private static int EffectivePageSize(CatalogService svc)
        {
            BrowseKit.Meta m = svc == null ? null : svc.Meta;
            return m != null && m.PageSize > 0 ? m.PageSize : CatalogKit.PAGE_SIZE;
        }

        /// <summary>
        /// 详情页那一段 JSON。两条纪律：
        ///  · 玩家自己填的东西（名称 / 作者 / 描述 / 区名）**原样发**，不翻译、不进词条（需求 5）；
        ///  · 数字与英文键（节名、相位名）发出来，句子全部由前端按 slug 取词 —— 本文件仍然不出现一句玩家可见文案。
        /// </summary>
        private void WriteDetail(JsonWriter w, CatalogService svc, DateTime now)
        {
            w.BeginObj("detail");
            w.Bool("open", DetailService.Open);
            w.Bool("loading", DetailService.Loading);
            w.Str("error", DetailService.Error ?? string.Empty);

            ListItem it = DetailService.Item;
            if (it != null) { w.Key("item"); WriteItem(w, it, svc, now); }

            // 需求 2/6/11：这一屏要知道三件事 —— 这张是不是我的（才给「编辑」）、
            // 本机库有没有它（决定按钮写「下载」还是「套用」）、以及套用的实时进度。
            string key = svc == null ? string.Empty : (svc.PlayerKey ?? string.Empty);
            w.Bool("mine", key.Length > 0 && it != null && it.AuthorId == key);
            w.Bool("downloaded", it != null && LibraryService.Has(it.Id));
            WriteApply(w, it == null ? string.Empty : it.Id);

            DetailService.Doc d = DetailService.Current;
            if (d != null)
            {
                w.Str("gameBuild", d.GameBuild);
                w.Str("generator", d.Generator);
                w.Str("createdAt", ShortDate(d.CreatedAt));
                w.Str("districtName", d.DistrictName ?? string.Empty);
                w.Num("widthM", Round1(d.WidthM));
                w.Num("depthM", Round1(d.DepthM));
                w.Num("areaM2", d.AreaM2);
                w.Num("missing", d.Missing);
                w.Num("totalBytes", d.TotalBytes);

                w.BeginObj("counts");
                w.Num("nodes", d.Nodes);
                w.Num("segments", d.Segments);
                w.Num("buildings", d.Buildings);
                w.Num("props", d.Props);
                w.Num("trees", d.Trees);
                w.Num("zones", d.Zones);
                w.End();

                // 节名是**数据键**不是句子：前端拿它拼 SECTION_&lt;name&gt; 词条，五个名字的清单只有一份（BpcCodec）
                w.BeginArr("sections");
                for (int i = 0; i < BpcCodec.kSectionNames.Length; i++)
                {
                    w.BeginObj();
                    w.Str("name", BpcCodec.kSectionNames[i]);
                    w.Num("bytes", d.SectionBytes[i]);
                    w.Str("sha16", d.SectionSha16[i] ?? string.Empty);
                    w.End();
                }
                w.End();

                w.BeginArr("assets");
                int cap = d.Assets.Count < MAX_DETAIL_ASSETS ? d.Assets.Count : MAX_DETAIL_ASSETS;
                for (int i = 0; i < cap; i++)
                {
                    DetailService.AssetRow a = d.Assets[i];
                    if (a == null) continue;
                    w.BeginObj();
                    w.Str("name", a.Name ?? string.Empty);
                    w.Str("kind", a.Kind ?? string.Empty);
                    w.Str("modId", a.ModId ?? string.Empty);
                    w.Str("modName", a.ModName ?? string.Empty);
                    w.Bool("fromMod", a.FromMod);
                    w.End();
                }
                w.End();
                w.Num("assetTotal", d.Assets.Count);

                // ---- 地形晕渲预览（0.5.5 需求 5）：游戏没有可编程的地形预览，预览自己带 ----
                w.BeginObj("terrain");
                w.Str("b64", d.TerrainB64 ?? string.Empty);
                w.Num("cells", d.TerrainCells);
                w.Num("minCm", d.TerrainMinCm);
                w.Num("maxCm", d.TerrainMaxCm);
                w.Num("stepM", Round1(d.TerrainStepM));
                w.Num("nx", d.TerrainNx);
                w.Num("ny", d.TerrainNy);
                w.Str("note", d.TerrainNote ?? string.Empty);
                w.Num("kb", d.TerrainKb);
                w.End();
            }
            w.End();
        }

        /// <summary>资产表发多少行：一张大区的蓝图能有几百个不同资产，全发会让这条 JSON 变成几百 KB。</summary>
        private const int MAX_DETAIL_ASSETS = 200;

        /// <summary>
        /// 上传视图那一段 JSON（0.8.0 需求 2/3/5 重做）。
        /// 三条口径：
        ///  · 表单字段（名称/类型/简介/bpId/是否编辑）来自 <see cref="UploadService"/>，那一份是**蓝图**的状态，
        ///    不再是「区」的状态 —— 采集完，这块地和这张蓝图就没关系了（需求 2）；
        ///  · 「重新选择区域」那一列只在表单这一屏发（需求 2），列表页每帧的 JSON 不该带着全存档的区名；
        ///  · 句一个不写：前端按 slug 取词，玩家自己填的东西原样发。
        /// </summary>
        private void WriteUpload(JsonWriter w)
        {
            w.BeginObj("uploadview");
            try
            {
                w.Bool("editing", UploadService.Editing);
                w.Str("bpId", UploadService.EditBpId ?? string.Empty);
                w.Str("name", UploadService.FormName ?? string.Empty);
                w.Str("cat", UploadService.FormCategory ?? string.Empty);
                w.Str("desc", UploadService.FormDesc ?? string.Empty);
                w.Str("created", UploadService.FormCreated ?? string.Empty);

                // 这块地叫什么、多大：唯一出处（需求 10 的默认名与这里必须同源，不然界面与表单会各说一个区）
                string dname; long du;
                EffectiveDistrictInfo(out dname, out du);
                w.Str("districtName", dname);
                w.Num("areaU", du);
                w.Str("tiles", du > 0L
                    ? BrowseKit.TilesValue((long)Math.Round(du * CatalogKit.U_AREA_M2), CatalogKit.TILE_AREA_M2)
                    : string.Empty);

                // 轮廓：只有正在表单这一屏才发（一串 0..1000 的坐标，最多 128 个点）
                w.Str("ring", DistrictUploadSection.ReadyRingPts ?? string.Empty);

                // 0.9.0 需求 10：左边那块「3D 面貌图」。
                // state：none=没选区 / wait=在采 / ready / failed（英文键，句子由前端按 slug 取）。
                // seed 发出去是为了让前端在 <img> 上挂 cache-buster —— 同名文件换内容时浏览器会拿旧的。
                w.BeginObj("viz");
                w.Str("url", Workshop.DistrictViz.Url ?? string.Empty);
                w.Str("state", Workshop.DistrictViz.State ?? "none");
                w.Num("seed", Workshop.DistrictViz.Seed);
                w.End();

                w.BeginArr("districts");
                for (int i = 0; i < m_Districts.Count; i++)
                {
                    var o = m_Districts[i];
                    if (o == null) continue;
                    w.BeginObj();
                    w.Num("i", i);
                    w.Str("name", o.Name ?? string.Empty);           // 区名是玩家自己起的：原样发（需求 5）
                    w.Num("areaU", o.AreaU);
                    w.Bool("picked", o.Ent == m_PickedDistrict || (m_PickedDistrict == Unity.Entities.Entity.Null && i == 0));
                    w.End();
                }
                w.End();

                // 收件进来的图：封面一张 + 截图若干（顺序就是玩家拖出来的顺序）
                w.Str("cover", UploadService.CoverShot.Url ?? string.Empty);
                w.BeginArr("shots");
                for (int i = 0; i < UploadService.Thumbs.Count; i++)
                {
                    UploadService.Shot s = UploadService.Thumbs[i];
                    if (s == null) continue;
                    w.BeginObj();
                    w.Str("url", s.Url ?? string.Empty);
                    w.Num("bytes", s.Bytes);
                    w.End();
                }
                w.End();
                w.Num("shotMax", UploadService.MAX_THUMBS);
                w.Num("coverMaxKb", UploadService.MAX_COVER_BYTES / 1024L);
                w.Num("shotMaxKb", UploadService.MAX_THUMB_BYTES / 1024L);
                w.Str("shotErr", UploadService.ShotError ?? string.Empty);

                // v0.10.0 需求 12：0.9.0 那份「面板内截图选择器」的四个字段（pickErr / pickScan /
                // pickTotal / picks）整块撤掉 —— 收件改成直接弹 Windows 资源管理器，
                // C# 侧不再扫玩家的图片目录，也就不必把一串文件名送过 JS 边界。
                // 少一条后台扫盘、少一处「没点选图却已经在读他的目录」，桥层 JSON 也瘦一圈。

                w.Str("loggedIn", Platform.AccountKit.LoggedIn ? "1" : "0");
                // 采集/落盘的结果只在这一屏以 toast 的形式出现，不再变成贴在按钮上的常驻文字（需求 2）
                w.Str("bytes", UploadService.TotalBytes.ToString(CultureInfo.InvariantCulture));
                w.Str("missing", UploadService.MissingCount.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("uploadview: " + ex.GetType().Name);
            }
            w.End();
        }

        /// <summary>个人页：草稿箱（本机目录）+ 我发布的（目录里作者键等于本机键的那些）。</summary>
        private void WriteProfile(JsonWriter w, CatalogService svc, DateTime now)
        {
            w.BeginObj("profile");
            w.Bool("open", m_View == "profile");
            // 需求 9：退出登录后这两栏都不能用（草稿在本机还在，但那一屏的入口收起来，别让人对着不能用的东西点）
            w.Bool("signedIn", Platform.AccountKit.LoggedIn);

            System.Collections.Generic.List<ProfileService.Row> rows = ProfileService.Rows;
            w.Num("draftsBytes", ProfileService.TotalBytes);
            w.Num("draftKeep", UploadService.KEEP_DRAFTS);   // 那句「最多留 N 张」要的是草稿箱上限，不是目录封顶
            // 0.6.0：昵称的三态 —— 本机这份、工坊上那份、以及还有没有待发布的改动
            w.Str("nick", UploadService.AuthorName());
            w.Str("serverName", Workshop.ProfileService.ServerName);
            w.Bool("serverKnown", Workshop.ProfileService.ServerKnown);
            w.Bool("nickPending", UploadService.NicknamePending());
            // 草稿箱：0.8.0 需求 5 把它做成与工坊列表同一种卡片，所以字段要凑齐卡片那一套
            w.BeginArr("drafts");
            for (int i = 0; i < rows.Count; i++)
            {
                ProfileService.Row r = rows[i];
                if (r == null) continue;
                w.BeginObj();
                w.Str("bpId", r.BpId ?? string.Empty);
                w.Str("name", r.Name ?? string.Empty);            // 玩家自己起的名字：原样发（需求 5）
                w.Str("category", r.Category ?? string.Empty);
                w.Str("path", r.Path ?? string.Empty);
                w.Num("bytes", r.Bytes);
                w.Str("createdAt", r.CreatedAt ?? string.Empty);
                w.Num("missing", r.Missing);
                w.Str("cover", r.CoverUrl ?? string.Empty);       // coui 地址；还没生成 = 空串，前端画占位图案
                w.Num("areaU", r.AreaU);
                w.Str("queued", r.Queued ? "1" : "0");           // 按过「上传工坊」的那份会在这一栏标出来
                w.End();
            }
            w.End();

            string key = svc.PlayerKey ?? string.Empty;
            w.BeginArr("mine");
            if (key.Length > 0)
            {
                IReadOnlyList<ListItem> all = svc.Items;
                int shown = 0;
                for (int i = 0; i < all.Count && shown < 40; i++)
                {
                    ListItem it = all[i];
                    if (it == null || it.AuthorId != key) continue;
                    WriteItem(w, it, svc, now);
                    shown++;
                }
            }
            w.End();
            w.End();
        }

        /// <summary>ISO8601 → 「2026-10-02」：日期属于数据，任何语言都这么写，不进词条也不需要翻译。</summary>
        private static string ShortDate(string iso)
        {
            DateTime t;
            if (!BrowseKit.TryParseIso(iso, out t)) return iso ?? string.Empty;
            return t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static double Round1(double v)
        {
            return Math.Round(v, 1, MidpointRounding.AwayFromZero);
        }

        /// <summary>选项：只发 id + 词条 slug，句子留给词典。</summary>
        private static void WriteOption(JsonWriter w, string id)
        {
            w.BeginObj();
            w.Str("id", id);
            w.Str("slug", OptionSlug(id));
            w.Str("label", id);            // 未知 id 时的兜底显示
            w.End();
        }

        private static string OptionSlug(string id)
        {
            switch (id)
            {
                // 0.8.0 需求 7：面积四档 + 全部，五个 id 共用 AREA_ 前缀（判据来自 CatalogKit.AreaIds 那一份）
                case "all": case "small": case "medium": case "large": case "xlarge": return "AREA_" + id;
                case "weekly": case "uploadTime": case "createdDesc": case "createdAsc":
                case "areaDesc": case "areaAsc": case "nameAsc": case "nameDesc": return "SORT_" + id;
                default: return string.Empty;
            }
        }

        private static string SlugForStatus(string status)
        {
            switch (status)
            {
                case "empty": return "EMPTY_TITLE";
                case "library": return "LIB_EMPTY";           // 需求 6：本机库是空的，说的话与工坊空库不一样
                case "error": return "ERR_TITLE";
                case "noresult": return "NORESULT_TITLE";
                case "loading": return "STATUS_LOADING";
                default: return string.Empty;
            }
        }

        private static void WriteItem(JsonWriter w, ListItem it, CatalogService svc, DateTime now)
        {
            // 0.8.0 需求 4：卡片上只剩一个数 = **套用次数**。
            // 工坊那份（stats/<作者>/<蓝图>.json，跨玩家）+ 这台机器自己套过的次数（ApplyLedger）。
            // 等中转写服务真的接上，本机那一份要停止相加（改这一行），否则同一次套用会被数两遍。
            long applies = it.Downloads + (svc == null ? 0 : svc.LocalApplies(it.Id));

            string unit; int n;
            bool hasAgo = BrowseKit.AgoParts(it.UpdatedAt, now, out unit, out n);

            w.BeginObj();
            w.Str("id", it.Id);
            w.Str("name", it.Name);
            w.Str("author", it.AuthorName ?? string.Empty);      // 空 = 前端显示 ANONYMOUS
            w.Str("authorId", it.AuthorId);
            w.Str("cover", it.CoverUrl ?? string.Empty);
            w.Num("applies", applies);
            w.Num("areaM2", it.AreaM2);
            // 面积一律按 u 讲（需求 6）；tiles 只在满 1 区块时作为「有多大块」的补充量
            w.Str("u", BrowseKit.UValue(it.AreaM2));
            w.Str("tiles", BrowseKit.TilesValue(it.AreaM2, CatalogKit.TILE_AREA_M2));
            w.Str("areaClass", it.AreaClass);
            w.Str("areaClassSlug", "AREA_" + (string.IsNullOrEmpty(it.AreaClass) ? "all" : it.AreaClass));
            w.Str("agoUnit", hasAgo ? unit : string.Empty);
            w.Num("agoN", n);
            w.Num("assets", it.AssetCount);
            w.Str("desc", it.Description ?? string.Empty);
            w.Str("cats", string.Join(",", it.Categories ?? new string[0]));   // 前端按 id 取色与取词
            w.End();
        }

        /// <summary>引用相等比较器：getter 每帧都跑，值没换时连字符串内容都不必比。</summary>
        private sealed class ReferenceStringComparer : EqualityComparer<string>
        {
            public static readonly ReferenceStringComparer Instance = new ReferenceStringComparer();
            public override bool Equals(string a, string b) { return ReferenceEquals(a, b); }
            public override int GetHashCode(string s) { return s == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s); }
        }
    }
}
