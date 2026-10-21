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
        /// 「返回」该回哪一屏（v0.11.0 需求 5）。作者点名的症状：个人页 → 草稿 → 上传 → 返回，
        /// 结果回了首页 —— 因为 0.10.0 之前 GoList 永远写死 "list"，压根没有「从哪来的」这一格。
        /// 进 detail/profile/upload 之前把人站着的那一屏记在这里；回 list 时清成默认。
        /// 记的是**视图名**，不是命令流水：面板关再开、toast 过期都不影响它，而它只在按返回那一刻被读。
        /// </summary>
        private string m_ReturnView = "list";

        /// <summary>返回目标那一屏当时用的数据源（工坊 / 本机库）。从库里点进详情，返回就该回到库里那一屏。</summary>
        private bool m_ReturnLib;

        /// <summary>
        /// 当前这一屏上传表单是**从哪儿进来的**（v0.11.0 需求 7）："" / "panel"（区面板那颗）/
        /// "draft"（草稿箱卡片）/ "edit"（详情页那颗编辑）/ "new"（面板里的兜底入口）。
        /// 需求原话：「现在所有入口都显示同一个上传视图」—— 根因就是这一格没存，
        /// 于是区面板那颗沿用了上一次草稿表单留下的 m_PickedDistrict 与表单内容。
        /// </summary>
        private string m_UploadRoute = string.Empty;

        /// <summary>
        /// v0.11.0 需求 9：正在预览（测试套用）的那一张。空串 = 没有在预览。
        /// 预览期间模组面板是**关着的**（作者原话「关闭模组 UI，在游戏里生成所有元素」），
        /// 所以「退出预览」的入口只能是游戏输入本身：右键或 ESC —— 在 GetState 那一条每帧路上读
        /// 原始输入设备（两条都是一次布尔读，零成本、零 Harmony）。
        /// </summary>
        private string m_PreviewBpId = string.Empty;

        /// <summary>预览期间为了落盘才临时存的那张草稿（bpId），退出时删掉：玩家没点过「保存到草稿箱」，不该凭空多一张草稿。</summary>
        private string m_PreviewTempDraft = string.Empty;

        /// <summary>右键按压的起始时间（用来分清「转视角的拖拽」与「要退出的单击」，见 <see cref="PumpPreviewExit"/>）。</summary>
        private float m_RightDownAt = -1f;

        /// <summary>预览退出之后要把面板落回哪一屏（进预览之前人站在上传视图，出来就该还在那张表单上）。</summary>
        private string m_PreviewReturnView = "upload";

        /// <summary>
        /// 左栏下面那颗「已下载的蓝图」（需求 6）：开着的时候，列表的数据源从工坊目录换成本机库，
        /// 筛选/排序/分页仍然走同一条 <see cref="BrowseKit.Run"/> —— 两条列表共用一套算式，
        /// 才不会出现「工坊页能筛、本机页筛不动」这种只有本地才复现的手感差别。
        /// </summary>
        private bool m_Lib;

        /// <summary>
        /// v0.12.0 需求 2（作者追加）：左栏下面那颗「草稿箱」。
        ///
        /// 为什么要从个人页搬出来：作者定案「退出登录不删已下载与草稿」，于是这两样就不能再挂在
        /// **个人页**里面 —— 个人页是账号页，未登录时整块是空的，草稿箱跟着消失的话玩家就再也
        /// 进不去自己的草稿了（登录之后才看得到自己的本机草稿，说不通）。
        /// 所以草稿箱与「已下载的蓝图」并排放在首页左下角，两者都是**本机内容**，与账号无关。
        ///
        /// 为什么单独一格布尔而不是把 m_Lib 改成三态：那三处判据（数据源 / 状态词 / truncated）
        /// 现在都是布尔，改三态要动一条链上的每一格；两格布尔互斥（进一个就清另一个）更省事，也更好读。
        /// </summary>
        private bool m_Drafts;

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

        /// <summary>上一次同步时的登录态（只在**翻转**时重算作者键，不是每帧都算一遍哈希）。</summary>
        private int m_KeySignedIn = -1;      // -1 = 还没同步过（第一次必算）

        /// <summary>
        /// v0.12.0 需求 2：登录态翻转时重新解析本机作者键，并把它同步给目录与个人页两处。
        ///
        /// 为什么必须跟着登录态走：作者键 = <c>userSpecificPath</c> 的哈希（见 IdentityKit 的三层兜底）。
        /// 玩家退出登录之后，平台那条路径就变了 ⇒ 旧键不再代表他。只在 OnCreate 算一次的话，
        /// 面板会一直拿登录时那个键去匹配「我发布的」，于是退出后自己的卡片还挂着「我的」标签。
        ///
        /// 为什么要记住上一次的登录态：作者键是 sha 一次跨程序集读的结果，GetState 是每帧跑的，
        /// 每帧算一遍纯属浪费（IdentityKit 自己也缓存，但缓存一旦失效就会重新读平台）。
        /// 判据只在翻转那一帧成立，与 AccountKit.Tick 的限流同一个思路。
        /// </summary>
        private void SyncPlayerKey()
        {
            int now = Platform.AccountKit.LoggedIn ? 1 : 0;
            if (now == m_KeySignedIn) return;
            m_KeySignedIn = now;
            try
            {
                Platform.IdentityKit.InvalidatePlayerKey();     // 先作废缓存，读到的一定是**当前**这条路径算出来的
                CatalogService svc = CatalogService.Ensure();
                svc.PlayerKey = Platform.IdentityKit.PlayerKey();
                Workshop.ProfileService.PlayerKey = svc.PlayerKey;
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("SyncPlayerKey: " + ex.GetType().Name); }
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
            try { Workshop.VizRender.Shutdown(); } catch (Exception) { }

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

                    // ---- v0.11.0 需求 1：每张卡片右下角那颗垃圾桶 ----
                    // arg 形状 "<where>:<bpId>"，where = draft（草稿箱）/ mine（我发布的）/ lib（已下载）。
                    // 三个池子的**删除语义不一样**，所以必须带着是从哪儿按的：
                    //  · draft / lib 只删本机那一份（工坊上那张不动，界面上那句话也这么说）；
                    //  · mine 走服务器：由 Worker 判「命令带的 user id 与那条记录带的 id 对不对得上」，
                    //    对不上就拒（需求 2 的写入模型），客户端这边不设第二套判据。
                    // 三条都先进二次确认那一层（confirm 的 id 编码了 where），点「确认」才真动手。
                    case "del": AskDelete(arg); break;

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
                    // v0.12.0 需求 2（作者追加）：左栏那颗「草稿箱」。与 libgo 同一个形状 ——
                    // 不 toggle，点一下就进那一屏；已经在草稿箱时再点也不该把人扔回工坊。
                    case "draftsgo": OpenDrafts(); break;
                    // v0.13.0 需求 4：两个本机池子（草稿箱 / 已下载）里**只有一颗**返回键，它回工坊首页。
                    // 这与 libgo（进库）方向相反，所以必须单独一条命令 —— 复用 lib/libgo 会把玩家在
                    // 草稿箱里按「返回」送到「已下载」去（数据源被换掉、画面没换，正是 0.10.0 那个老症状）。
                    case "backshop": GoList(); break;
                    case "back": GoBack(); break;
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

                    // ---- v0.12.0 需求 6：面貌图重新变成**3D 矢量渲染**（作者定案：「截图效果还不如 3D 矢量图」）----
                    // 旧的实拍三件（vizregen / shotmanual / shotdrop）连同相机接管一起退场：
                    //   · 换一幅 → 换一颗种子重画（地形/水/路都不变，只换视角与窗灯）；
                    //   · 手动拍摄/放弃那两个态不存在了 —— 矢量图不会「拍不成」。
                    case "vizregen":
                        Workshop.VizRender.Invalidate();
                        RequestViz();
                        Bump();
                        break;
                    case "coverviz":
                        {
                            // 按下就是「封面 = 这张矢量图」：把 SVG 拷进封面位（同一份文件，不转码）
                            string verr = UploadService.SetCoverFromShot(Workshop.VizRender.FilePath);
                            if (!string.IsNullOrEmpty(verr))
                                Toast(verr == "too-big" ? "SHOT_TOO_BIG" : "SHOT_FAIL", "warn");
                            Bump();
                        }
                        break;

                    // ---- 需求 11：套用（下载之后才有意义；落点 = 当前选中的那块地）----
                    case "apply": RequestApply(svc, arg); break;
                    case "applyundo": RequestApplyUndo(); break;

                    // ---- v0.11.0 需求 2：点赞 / 取消赞（判据在服务器，这一层只交玩家自己那份 user id）----
                    // arg = bpId。服务端存「每条蓝图的所有点赞 id」：id 不在 → 回「点赞成功」并加入；
                    // 已在 → 回「已经点赞过了」。界面上的数字永远取服务端那份，客户端一律不自加。
                    case "like": WorkshopWrite.ToggleLike(arg, WorkshopWrite.LikedByMe(arg)); break;
                    case "unlike": WorkshopWrite.ToggleLike(arg, true); break;

                    // ---- v0.11.0 需求 3：玩家评论（正文/回复/删除）。arg 形状见 PostCmd ----
                    case "post": PostCmd(arg); break;

                    // ---- v0.11.0 需求 9：预览 / 测试套用（不用离开模组界面就能知道套用是什么效果）----
                    case "preview": RequestPreview(svc, arg); break;
                    case "previewexit": ExitPreview(); break;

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
                // v0.13.0 需求 1：类型是**逗号分隔的一组**（前端把选中的 chip 用 ',' 拼起来发过来）。
                // 空串 = 前端还没选（或这一条不是类型变动）：保留服务端那份，别把玩家已有的选择清掉。
                if (!string.IsNullOrEmpty(cat)) UploadService.SetCategories(SplitCategories(cat));
                UploadService.FormDesc = desc;
                // 需求 8：玩家在这一屏动了手（打字 / 失焦 / 换类型），那一排就该回到正常四颗
                // —— 「刚传完」说的是上一张，不是他正在填的这一张。
                // 这里敢一律清掉是因为这条只在**玩家交互**时来（sync 挂在失焦与类型那两颗上，
                // 挂载与状态回传不发），不会自己把自己抹了。
                UploadService.JustPublished = false;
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

            // v0.13.0 需求 1：类型那一格是逗号分隔的一组；空串 = 用表单里现有那组（不拿空串把类型清成默认）。
            string[] cats = SplitCategories(cat);
            if (cats.Length == 0) cats = UploadService.CategoryList();
            // v0.13.0 需求 5：名称必填（界面上的灰字占位就是「必填」）。空名字在这里挡住并把人送回名称框，
            // 而不是等到采集完、编码完、写到一半才报一句「上传失败」。
            if (string.IsNullOrWhiteSpace(name)) { Toast("DUPLOAD_NEED_NAME", "warn"); Bump(); return; }
            string err = UploadService.Save(target, name, cats, desc, publish);
            if (err.Length == 0)
            {
                Toast(publish ? "SUBMIT_OK" : "SAVE_DRAFT_OK", "ok");
                ProfileService.Refresh(true);        // 刚生成的那张必须立刻出现在个人页的草稿箱里（需求 4）
                // v0.13.0 需求 10：**真的传到写入服务**了 ⇒ 强制重拉一次目录。
                // `Refresh(false)` 的 20 秒限流在这里是致命的：玩家刚开过面板、传完回首页，
                // 限流直接返回旧列表 —— 看到的是「传上去了但首页没有」，比报错更让人怀疑自己。
                if (UploadService.JustUploaded)
                {
                    try
                    {
                        CatalogService cs2 = CatalogService.Ensure();
                        // **只重拉还不够**：新传的那张 hotWeekly = 0（还没人套用过），在默认的
                        // 「最热门」排序里会被挤到最后一页 —— 玩家传完回首页照样看不到它。
                        // 所以顺手把排序切成「最近更新」：那张的 updatedAt 就是刚才这一刻，必然排第一。
                        // 这是**如实**的（没有伪造任何热度数字），而且正是玩家此刻想看的东西。
                        // 代价：会覆盖玩家自己选的排序。可接受 —— 他刚做的就是「上传」，下一步就是把那张找出来。
                        cs2.SetSort("uploadTime");
                        cs2.Refresh(true);
                        BlueprintHubMod.log.Info("上传完成：目录已重拉，排序切到「最近更新」以便看到刚传的那张");
                    }
                    catch (Exception ex) { BlueprintHubMod.log.Warn("上传后重拉目录: " + ex.GetType().Name); }
                    UploadService.JustUploaded = false;   // 只消费一次
                }
                if (!publish)
                {
                    // v0.13.0 需求 4：草稿箱从个人页搬到首页左下角了 —— 存完草稿就把人**带到草稿箱那一屏**，
                    // 否则玩家存完还停在一张已经交出去的表单上，找不到自己刚存的东西。
                    UploadService.Reset();           // 这张表单到此为止（表单留着反而会把下一张带脏）
                    OpenDrafts();
                }
                else
                {
                    // v0.11.0 需求 8：这里原来是 `GoList()`（「别停在一张已经作废的表单上」）+ Reset。
                    // 作者要的是**接着传下一张**：传成功之后那颗按钮右移改叫「再传一张」，
                    // 而人被一句「已排进队列」扔回首页的话，那颗按钮根本没机会出现 ——
                    // 想再传一张得从区面板或列表重新点进来，一趟多三下。
                    //
                    // 正解是把这一屏变成**一张真正的新表单**，而不是留着那张已经交出去的：
                    // 直接走 OpenNew（它内部第一句就是 Reset —— 旧 bpId 作废、字段与截图清空、
                    // 副本文件删掉，正好是「换一张」要的起点），再把 OpenUpload 的 route=new 那一段
                    // 缺的三件事补齐（见 663~674 行，那里是玩家从区面板进来的同一条路）：
                    //  ① 落点回到「当前游戏里选中的那块地」，不锁在刚传完的那一块上；
                    //  ② 默认名跟着那块地的区名（需求 10），否则第二张表单顶着空输入框，
                    //     跟第一次进来时不一样 —— 那才是真「作废的表单」；
                    //  ③ 需求 6 的实拍：Ensure 自己判（同一块地沿用现成那张，换了区才重拍）。
                    UploadService.OpenNew(NextCategory());
                    // 需求 8：这一格必须在 OpenNew **之后**置真 —— OpenNew 第一句就是 Reset，
                    // 而 Reset 把它归假（那才是对的位置：任何一次重新起表单都不算「刚传完」）。
                    UploadService.JustPublished = true;
                    m_PickedDistrict = Unity.Entities.Entity.Null;
                    string dname = EffectiveDistrictName();
                    if (dname.Length > 0) UploadService.ApplyDistrictName(dname);
                    m_UploadRoute = "new";    // 之后玩家再走区面板那颗 = 同一张反复进出，保留他的输入
                    m_View = "upload";
                    RequestViz();
                }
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
        /// 打开上传视图。arg 决定**从哪儿进来**（v0.11.0 需求 7），这也是本轮唯一改动的语义：
        ///
        ///  · <c>arg</c> 空 = 区面板那颗「上传蓝图」/ 面板里的兜底入口 → **全新的表单**。
        ///    需求原话「现在所有入口都显示同一个上传视图」：根因是这一格没区分入口，
        ///    区面板那颗沿用了上一次草稿表单留下的 m_PickedDistrict 与表单内容（甚至一个旧 bpId）。
        ///    现在一律 OpenNew：新 bpId、新表单、默认名跟着当前选中的区。
        ///    唯一的例外是**上一次也是从区面板进来的**（<c>m_UploadRoute == "panel"</c>）：那种情况下
        ///    玩家就是在同一张表单上反复进出，保留他的输入才是他要的（否则他刚填的名字会被清掉）。
        ///  · <c>arg = "draft:&lt;bpId&gt;"</c> = 草稿箱卡片 → 读本机 meta 回填。
        ///  · <c>arg = "edit:&lt;bpId&gt;"</c>  = 详情页那颗「编辑」→ 从目录/草稿读字段。
        ///  · <c>arg = "&lt;bpId&gt;"</c>（老形状，保留兼容）= 等同 edit。
        ///
        /// 「草稿箱点击不重新生成」「重开表单不重拍」那条纪律不变：面貌图仍走 Ensure（判据 Bpc.ShotGate）。
        /// </summary>
        private void OpenUpload(string arg)
        {
            // 需求 3「点上传蓝图就自动进上传视图」的最后一环：区面板那颗按钮长在**游戏自己的**面板里，
            // 玩家完全可能一次都没打开过模组面板。以前这里只改 m_View 不碰 Visible，
            // 于是从区面板点下去 = 状态换了而画面没开 = 玩家看到的「点了没反应」。
            SetVisible(true);

            // 需求 7 的路由判据：先把「这次是哪种入口」解出来，再决定表单怎么建。
            string route = "new";
            string bpId = string.Empty;
            string raw = arg ?? string.Empty;
            if (raw.StartsWith("draft:", StringComparison.Ordinal)) { route = "draft"; bpId = raw.Substring(6); }
            else if (raw.StartsWith("edit:", StringComparison.Ordinal)) { route = "edit"; bpId = raw.Substring(5); }
            else if (raw.Length > 0) { route = "edit"; bpId = raw; }

            // 区面板 / 兜底入口这一支：判断是不是「同一张表单上的反复进出」
            bool samePanelForm = route == "new" && m_UploadRoute == "new"
                && m_View == "upload" && !string.IsNullOrEmpty(UploadService.EditBpId);

            // 返回目标（需求 5）：进上传之前人在哪一屏就回哪一屏。
            // 从区面板进来时面板可能是刚被打开的（m_View 还是 list），那就回 list —— 这是对的。
            PushReturn();

            RescanDistricts();
            // v0.10.0 需求 12：这里原来是 `ShotPicker.Refresh()`（面板内那份截图目录列表），
            // 收件改走资源管理器之后那份列表整个退场，进来什么都不用预热 ——
            // 少一次后台扫盘，也少一处「玩家没点选图却已经在读他的图片目录」的隐私面。
            if (route == "new")
            {
                if (!samePanelForm)
                {
                    // 新表单：bpId 重新分配，上一次草稿/编辑留下的字段与截图一并清掉（Reset 会删副本文件）
                    UploadService.OpenNew(NextCategory());
                    m_PickedDistrict = Unity.Entities.Entity.Null;   // 落点重新跟着「当前选中的区」
                }
            }
            else PrepareEdit(bpId);

            string dname = EffectiveDistrictName();
            if (dname.Length > 0) UploadService.ApplyDistrictName(dname);   // 需求 10：默认名跟着区名
            RequestViz();
            m_UploadRoute = route;
            m_View = "upload";
            Bump();
        }

        /// <summary>
        /// 顶栏那颗「返回」（v0.11.0 需求 5）：回到**来源视图**，不是永远回首页。
        /// 作者点名的症状：个人页 → 草稿 → 上传 → 返回，结果回了首页。
        /// 上传视图这一屏特殊：表单还在（没 Reset），返回就是回到进来之前那一屏，
        /// 再按一次才继续往回退一层（detail → list 那一条天然由 m_ReturnView 记着）。
        /// </summary>
        private void GoBack()
        {
            if (string.IsNullOrEmpty(m_ReturnView) || m_ReturnView == m_View)
            {
                GoList();
                return;
            }
            string to = m_ReturnView;
            bool lib = m_ReturnLib;
            // 退一层之后，返回目标回到默认：连续按两次返回 = 回到首页，符合「一路退回起点」的直觉
            m_ReturnView = "list";
            m_ReturnLib = false;

            if (to == "detail")
            {
                if (DetailService.BpId.Length > 0 || DetailService.Current != null) { m_View = "detail"; Bump(); return; }
                m_View = "list"; m_Lib = lib; DetailService.Close(); Bump(); return;
            }
            if (to == "profile") { m_View = "profile"; ProfileService.Refresh(false); Bump(); return; }
            if (to == "upload") { m_View = "upload"; RequestViz(); Bump(); return; }
            m_Lib = lib;
            GoList();
        }

        /// <summary>
        /// 记下「返回该回哪一屏」（v0.11.0 需求 5）。只在**真正换屏**时压一次，
        /// 免得详情页 → 编辑 → 返回 一路把返回目标冲成自己。
        /// </summary>
        private void PushReturn()
        {
            if (m_View == "detail" || m_View == "profile" || m_View == "upload")
            {
                // 已经在子视图里了：保留更早那个返回目标（详情 → 编辑 → 返回 应该回详情）
                return;
            }
            m_ReturnView = m_View;
            m_ReturnLib = m_Lib;
        }

        // ---------------- v0.12.0 需求 6：3D 矢量面貌图 ----------------

        /// <summary>上一次绘制的图是为哪一块地（用区的环点数当指纹）、以及那一份采集结果。</summary>
        private int m_VizRing = -1;
        private CaptureModel m_VizModel;

        /// <summary>
        /// v0.13.0 需求 5：上传页「蓝图信息」那一栏的数字（与左边那张 3D 图同一份采集结果）。
        /// **算一次就缓存**：`Build()` 会在每次 seq 变化时重跑，而 Measure 要遍历全部路段数曲线 —— 
        /// 放在那里就是每拖一下透明度滑条重算一遍（性能红线）。采集完成时算一次，采集换了才重算。
        /// </summary>
        private BlueprintInfo.Summary m_VizInfo;
        private float m_VizNextTry;          // 限流：采集是重活（遍历 ECS），失败之后别每帧重试

        /// <summary>
        /// 「要一张当前这块地的矢量面貌图」。
        ///
        /// 为什么需要采集：截图那条路不需要 CaptureModel（它拍屏幕），而矢量渲染**必须**有真数据
        /// （地形栅格、水深、路宽、楼占地与朝向）。所以这里走一次 <see cref="DistrictCapture.Run"/>，
        /// 与「上传」那一趟用的是同一个采集器 —— 图与蓝图因此永远描述同一块地。
        ///
        /// 三条纪律：
        ///  · **幂等**：同一块地已经画好就直接返回（反复进出上传屏不重采、不重画）。
        ///  · **限流**：采集失败（读档中、区退化）时至少隔 2 秒再试，绝不每帧跑一遍 ECS 遍历。
        ///  · **绝不影响上传**：图只是好看，采不到就显示占位；上传那条路自己会再采一次。
        ///
        /// 开销：一次采集 + 一次 SVG 生成，都只在「进上传屏且这块地还没画过」时发生，
        /// 不在任何每帧路径上（GetState 里那句 RequestViz 会命中第一行的快速返回）。
        /// </summary>
        private void RequestViz()
        {
            Entity target = EffectiveDistrict();
            if (target == Entity.Null)
            {
                Workshop.VizRender.Ensure(-1, null);
                m_VizRing = -1;
                m_VizModel = null;
                m_VizInfo = null;
                return;
            }

            int ring = RingFingerprint(target);
            if (ring < 0) return;

            // 快速返回：这块地已经画好了（GetState 每帧都会走到这里）
            if (m_VizRing == ring && m_VizModel != null && Workshop.VizRender.ForRing == ring
                && Workshop.VizRender.State == "ready") return;
            if (UnityEngine.Time.realtimeSinceStartup < m_VizNextTry) return;

            if (m_VizRing != ring || m_VizModel == null)
            {
                DistrictCapture.Result cap;
                try { cap = DistrictCapture.Run(target); }
                catch (Exception ex)
                {
                    BlueprintHubMod.log.Warn("面貌图采集异常：" + ex.GetType().Name);
                    m_VizNextTry = UnityEngine.Time.realtimeSinceStartup + 2f;
                    return;
                }
                if (!cap.Ok || cap.Model == null || cap.Model.IsEmpty)
                {
                    // 采不到（刚读档 / 区没有内容）：2 秒后再说，界面先显示占位
                    m_VizNextTry = UnityEngine.Time.realtimeSinceStartup + 2f;
                    BlueprintHubMod.log.Info("面貌图暂缓：" + (cap.Error ?? "empty"));
                    return;
                }
                m_VizRing = ring;
                m_VizModel = cap.Model;
                m_VizInfo = null;          // 换了块地：旧的那份数字作废
            }
            // 蓝图信息与图用同一份采集结果；算一次就够（Measure 要过一次路段表）
            if (m_VizInfo == null && m_VizModel != null)
            {
                try { m_VizInfo = BlueprintInfo.FromModel(m_VizModel, BpcCodec.Measure(m_VizModel)); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("蓝图信息: " + ex.GetType().Name); }
            }

            CaptureModel model = m_VizModel;
            int seed = (int)(Workshop.VizRender.Seed);
            // 种子参与渲染（视角/窗灯）：同一块地重画时换个视角，但地形与路网一个字都不改
            Workshop.VizRender.Ensure(ring, delegate
            {
                return VizSvg.Build(model, (ulong)(uint)seed);
            });
        }

        /// <summary>
        /// 这块地的指纹：用多边形顶点数 + 首点坐标的粗量化。
        /// 只用来判「还是不是同一块地」，不参与任何持久化 —— 换区一定变，同一块地反复进出一定不变。
        /// </summary>
        private int RingFingerprint(Entity district)
        {
            try
            {
                World w = World.DefaultGameObjectInjectionWorld;
                if (w == null) return -1;
                EntityManager em = w.EntityManager;
                if (!em.Exists(district) || !em.HasBuffer<Game.Areas.Node>(district)) return -1;
                var nodes = em.GetBuffer<Game.Areas.Node>(district, true);
                if (nodes.Length < 3) return -1;
                Unity.Mathematics.float3 a = nodes[0].m_Position;
                int h = nodes.Length * 397;
                h ^= (int)(a.x * 0.25f) * 31;
                h ^= (int)(a.z * 0.25f) * 17;
                if (m_PickedDistrictRingHint != 0) h ^= m_PickedDistrictRingHint;
                return h & 0x7fffffff;
            }
            catch (Exception) { return -1; }
        }

        /// <summary>玩家手动换区时置一个扰动位，保证「换成另一块大小一样、位置巧合的地」也能被认出来。</summary>
        private int m_PickedDistrictRingHint;

        /// <summary>
        /// v0.13.0 需求 1：桥层收到的「逗号分隔类型」→ 字符串数组。空串/空项一律丢掉（前端取消全部选择时就是这个形状）。
        /// </summary>
        private static string[] SplitCategories(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return new string[0];
            string[] parts = raw.Split(',');
            System.Collections.Generic.List<string> list = new System.Collections.Generic.List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string c = parts[i].Trim();
                if (c.Length == 0) continue;
                list.Add(c);
            }
            return list.ToArray();
        }

        /// <summary>
        /// 表单默认类型：跟着左栏当前选中的那一类走（玩家刚在找住宅区蓝图，表单就先给住宅区）。
        /// </summary>
        private string NextCategory()
        {
            CatalogService svc = CatalogService.Instance;
            // v0.13.0 需求 1：左栏是多选，默认类型取**第一个选中的**（一个都没选就落到住宅区）。
            string c = svc == null ? null : (svc.SelectedCategories.Length > 0 ? svc.SelectedCategories[0] : null);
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
            UploadService.OpenForEdit(bpId, it.Name, it.Categories ?? new string[0], it.Description, created ?? string.Empty);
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
            // v0.13.0：这一格原本声明了却没有任何赋值点（CS0649 警告挂了两个版本）。
            // 它的用途写在 RingFingerprint 里：玩家换区时扰动指纹，保证「换成另一块大小一样、位置巧合的地」
            // 也能被认出来。这里按实体 index 给一个稳定的小扰动，正好补上那条缺口。
            m_PickedDistrictRingHint = (m_PickedDistrict.Index & 0xffff) + 1;
            // 需求 10：换一块地 = 默认名换成那块地的名字，但**只在玩家没自己起过名字的时候**
            // （判据是 UploadService.FormNameTouched 那一格，理由写在那里）。
            UploadService.ApplyDistrictName(m_Districts[i].Name ?? string.Empty);
            // v0.11.0 需求 6：换一块地就换一张实拍（「换了区」正是 Ensure 该放行那一支：签名不一样 → 真的重拍）；
            // 而对**同一块地**重复点一次，Ensure 什么都不做 —— 重拍要动相机与渲染，白跑一次就是一次可感知卡顿（需求 8）。
            RequestViz();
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
        /// v0.11.0 需求 8 改的是**线程**而不是流程：实机日志（Player.log 三条「调用线程不是 STA」）
        /// 证明 CS2 主线程是 MTA，0.10.0 那句「OnCmd 在主线程所以能弹」把前提搞反了 —— 那颗按钮
        /// 在任何玩家机器上都弹不出来。现在对话框开在自建的 STA 线程上（<see cref="Platform.NativeOpenDialog.BeginPick"/>），
        /// 结果由每帧的 <see cref="PumpShotPick"/> 取一次再走 AddShot（AddShot 留主线程：它会 Bump 前端绑定）。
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
            if (Platform.NativeOpenDialog.Busy) return;   // 已经开着：不叠第二个对话框

            // 起始目录（需求 8 的后半句）：上一次玩家真正用过的目录优先，第一次才落到「玩家自己的截图文件夹」
            string start = Platform.NativeOpenDialog.LastDir;
            if (string.IsNullOrEmpty(start)) start = Platform.NativeOpenDialog.PlayerScreenshotsDir();
            m_PickCover = cover;
            Platform.NativeOpenDialog.BeginPick(start, max);
            Bump();
        }

        /// <summary>这一次对话框是为封面开的还是为截图开的（结果回来时要用，AddShot 的第二个参数）。</summary>
        private bool m_PickCover;

        /// <summary>
        /// 每帧在 GetState 里取一次对话框结果（限流本来就有：这条 getter 只在 seq 变了才重算，
        /// 而 TakeResult 本身只是一次锁 + 两个字段读，没结果时零成本）。
        /// 拿到非 null 才走 AddShot 那一段；null = 还在弹或没有对话框。
        /// </summary>
        private void PumpShotPick()
        {
            string[] files = Platform.NativeOpenDialog.TakeResult();
            if (files == null) return;
            bool cover = m_PickCover;

            if (files.Length == 0)
            {
                // 取消与失败在这一版要分开说：0.10.0 把两者混成一句 SHOT_FAIL，玩家取消一次就被说成出错。
                // 取消 = 什么都不说（表单原样留着）；只有对话框真失败才给一句。
                // 判据：失败路径 Deliver 的是 null，取消回的是空数组 —— 走到这里 files 一定非 null，
                // 也就是「弹出来了但没选」，所以这一支**不再** Toast。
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
            if (m_Lib) m_Drafts = false;      // 两个本机池子互斥（v0.12.0：草稿箱也是其中之一）
            PrepareLibrary(m_Lib);
            Bump();
        }

        /// <summary>
        /// v0.12.0 需求 2（作者追加）：把人带进「草稿箱」那一屏（首页左下角那颗按钮发 <c>cmd("draftsgo")</c>）。
        ///
        /// 与 <see cref="OpenLibrary"/> 逐条同构，只差数据源那一格：两个本机池子互斥
        /// （进草稿箱要清 m_Lib，反之亦然），否则两格同时为真时数据源判据会两处都成立。
        /// 草稿目录是磁盘上的，进来先扫一次（玩家可能在资源管理器里直接删过）。
        /// </summary>
        private void OpenDrafts()
        {
            m_Drafts = true;
            m_Lib = false;
            m_View = "list";
            DetailService.Close();
            CatalogService svc = CatalogService.Ensure();
            svc.SetPage(1);
            ProfileService.Refresh(true);
            BlueprintHubMod.log.Info("列表数据源：本机草稿箱");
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
            m_Drafts = false;                 // 互斥：两个本机池子同时为真数据源会打架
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
        /// 「确认」按下：登出 + v0.11.0 需求 1 的三条删除。
        ///
        /// v0.10.0 需求 11：登出整条动作交回 <see cref="Platform.AccountKit.SignOut"/>，这里只管「人往哪走」与「说一句」。
        /// 为什么搬走（审查 C1 的后半）：判据需要知道「这次退出是玩家要求的」这一格上下文，
        /// 而那一格必须与读平台态的 <c>AccountKit.Tick</c> 待在同一个类里 —— 留在桥层就等于把判据劈成两半，
        /// 下一轮又会有人只改一边。
        /// FACT（research/api-PlatformManager.txt:785）：<c>PlatformManager.SignOut()</c> 转给
        /// <c>m_PrincipalPlatform.SignOut()</c> —— 这是**整个游戏的**平台登出，不是模组自己的会话，
        /// 界面上那句确认文案与这个事实一致（我们不假装只退了模组）。
        ///
        /// v0.11.0 需求 10 的另一半（「退出登录之后什么都没变」）：SignOut 只改了平台状态，
        /// 而**头像文件还躺在临时目录里**、个人页那一屏的快照也还是登录时那份 ——
        /// 于是玩家看到的是「点了退出，头像还在那儿」。现在退出这一步同时：
        ///  · 删本机头像（<see cref="Platform.AccountKit.DeleteAvatar"/>，开机那条路本来就在删它，退出这条路却漏了）；
        ///  · 让个人页缓存作废（ProfileService.InvalidateServerName 那条同类动作，昵称与「我发布的」都来自服务端）；
        ///  · 把人送回首页（不留在一张已经没有权限的个人页上）。
        /// 这三件事少一件，界面上就还剩一件「没退干净」的证据。
        /// </summary>
        private void ResolveConfirm(string id)
        {
            if (id != m_ConfirmId) { CloseConfirm(); return; }
            CloseConfirm();
            if (string.IsNullOrEmpty(id)) return;

            // v0.11.0 需求 1：删除那三条走同一扇门，id 形状 "del:<where>:<bpId>"
            if (id.StartsWith("del:", StringComparison.Ordinal)) { ResolveDelete(id.Substring(4)); Bump(); return; }

            if (id != "logout") return;
            bool called = false;
            try { called = Platform.AccountKit.SignOut(); }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("SignOut: " + ex.GetType().Name + " " + ex.Message);
                called = false;
            }
            if (called)
            {
                // 这三步只在平台**真的**答应退出之后做：没退成却把头像删了，玩家看到的是「退出失败还掉了登录照」
                try { Platform.AccountKit.DeleteAvatar(); } catch (Exception) { }
                try { Workshop.ProfileService.InvalidateServerName(); } catch (Exception) { }
                // v0.12.0 需求 2：把「只属于这个账号的」东西彻底抹掉 —— 内存快照 + 盘上三份身份文件
                // （署名 / 待发布昵称 / 本机点赞记录）+ 作者键重算。作者原话：「退出登录后就没有个人数据了，
                // 只能重新登录并向服务器获取用户名等数据。」
                // 只清内存是不够的：下一帧读一次盘又把旧署名读回来了，玩家看到的就是「退了还留着」。
                // 已下载蓝图与草稿箱**不动**（作者 2026-10-20 定案：那是玩家自己的本机内容，不是账号数据）。
                try { Workshop.ProfileService.SignOutWipe(); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("SignOutWipe: " + ex.GetType().Name); }
                Toast("LOGOUT_DONE", "ok");
            }
            else Toast("LOGOUT_FAIL", "warn");
            GoList();      // 需求 9 + 11：退出登录之后回到首页
            Bump();
        }

        /// <summary>
        /// 评论区那四条动作共用一条命令（桥的形状是冻结的：一条 Cmd，只在 OnCmd 里加分支）。
        /// arg 形状 <c>"&lt;op&gt;:&lt;bpId&gt;:&lt;targetId&gt;:&lt;正文&gt;"</c>，缺位的段留空：
        ///  · <c>add</c>    = 发一条顶层评论（正文在第四段）；
        ///  · <c>reply</c>  = 回复某条评论（第三段是父 id）；
        ///  · <c>like</c>   = 给评论点赞/撤赞（第三段是那条的 id，第四段是 0/1 = 当前我点过没有）；
        ///  · <c>del</c>    = 删自己的评论/回复（第三段是 id）。
        /// 正文里的冒号不参与切分（只切前三段），玩家打「12:30 收工」不会被切成两截。
        /// </summary>
        private void PostCmd(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return;
            string[] parts = arg.Split(new[] { ':' }, 4);
            if (parts.Length < 2) return;
            string op = parts[0];
            string bpId = parts[1];
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return;
            string target = parts.Length > 2 ? parts[2] : string.Empty;

            if (op == "add")
            {
                string body = parts.Length > 3 ? parts[3] : string.Empty;
                if (!WorkshopWrite.Comment(bpId, body)) { Toast("POST_EMPTY", "warn"); return; }
                Toast("POST_SENT", "ok");
                return;
            }
            if (op == "reply")
            {
                string body = parts.Length > 3 ? parts[3] : string.Empty;
                if (!WorkshopWrite.Reply(bpId, target, body)) { Toast("POST_EMPTY", "warn"); return; }
                Toast("POST_SENT", "ok");
                return;
            }
            if (op == "like")
            {
                bool likedByMe = parts.Length > 3 && parts[3] == "1";
                WorkshopWrite.SetCommentLike(bpId, target, likedByMe);
                return;
            }
            if (op == "del") { WorkshopWrite.DeleteComment(bpId, target); Toast("POST_DELETED", "ok"); return; }
        }

        // ---------------- v0.11.0 需求 1：卡片右下角那颗垃圾桶 ----------------

        /// <summary>
        /// 按下垃圾桶 = 先问一句。arg 形状 "<where>:<bpId>"（where = draft / mine / lib）。
        /// 确认文案按 where 换：删草稿、撤回自己发布的、删本机副本，是三件不一样的事，
        /// 用同一句「确定删除吗」就是把选择做成陷阱。
        /// </summary>
        private void AskDelete(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return;
            int colon = arg.IndexOf(':');
            if (colon <= 0 || colon == arg.Length - 1) return;
            string where = arg.Substring(0, colon);
            string bpId = arg.Substring(colon + 1);
            if (!BlueprintId.IsValid(bpId)) return;     // 界面来的字符串不当路径用（安全审查第一条）

            string body;
            if (where == "draft") body = "DEL_DRAFT_BODY";
            else if (where == "mine") body = "DEL_MINE_BODY";
            else if (where == "lib") body = "DEL_LIB_BODY";
            else return;

            AskConfirm("del:" + where + ":" + bpId, "DEL_TITLE", body);
        }

        /// <summary>确认之后真动手：三个池子三条语义（见 OnCmd 那段注释）。判据只在服务端有一处（需求 2）。</summary>
        private void ResolveDelete(string rest)
        {
            int colon = rest.IndexOf(':');
            if (colon <= 0) return;
            string where = rest.Substring(0, colon);
            string bpId = rest.Substring(colon + 1);
            if (!BlueprintId.IsValid(bpId)) return;

            if (where == "draft")
            {
                string err = UploadService.RemoveDraft(bpId);
                Toast(err.Length == 0 ? "DEL_DONE" : "DEL_FAIL", err.Length == 0 ? "ok" : "warn");
                // v0.12.0：草稿箱现在有两个入口（个人页那两栏 + 首页左下角那一屏），
                // 删完两边都得重扫 —— 只刷个人页的话，玩家从首页草稿箱进来还会看到那张已经删掉的卡。
                ProfileService.Refresh(true);
                return;
            }
            if (where == "lib")
            {
                string err = LibraryService.Remove(bpId);
                Toast(err.Length == 0 ? "DEL_DONE" : "DEL_FAIL", err.Length == 0 ? "ok" : "warn");
                // v0.13.0 需求 9：详情页那颗「删除」走的就是这一条（与本机库同一份数据）。
                // 删完如果人正站在那张蓝图的详情页上，这一屏的 `downloaded` 必须跟着变 ——
                // 否则按钮还写着「套用」，点下去必然失败（本机已经没有那份包了）。
                // 之前这里只刷了 `m_Lib` 那一屏，详情页那一格靠下一帧 getter 自然重算；
                // 而 getter 的缓存判据里**没有** library 的版本号 ⇒ 界面会一直停在旧状态。
                if (m_View == "detail" && DetailService.BpId == bpId) Bump();
                if (m_Lib) PrepareLibrary(true);
                return;
            }
            if (where == "mine")
            {
                // 服务器那条：Worker 判 id 对不对得上，对得上才删（需求 2 的写入模型）。
                // 这里不预先「本地先删掉好看一点」—— 服务端还没答应就把卡片摘了，
                // 万一它回「你不是作者」，玩家看到的是一张凭空消失又复活的卡。
                //
                // 写信道没开（作者还没部署 Worker）时**一句 DEL_SENT 都不能说**：
                // WorkshopWrite.Enqueue 在那种状态下直接 return，什么都发不出去，
                // 而 DEL_SENT 那句话的意思是「服务器处理完就看不到了」—— 说了就是撒谎。
                // 界面那边这颗按钮本来也跟着 writeOn 藏起来了（需求 2 的边界），
                // 这一条是兜底：状态翻转、面板数据过期那类情况下仍然不许给假回执。
                if (!Workshop.WorkshopWrite.Enabled) { Toast("WRITE_FAIL", "warn"); return; }
                Workshop.WorkshopWrite.Delete(bpId);
                Toast("DEL_SENT", "ok");
                return;
            }
        }

        // ---------------- v0.11.0 需求 9：预览 / 测试一下 ----------------

        /// <summary>
        /// 「预览 / 测试一下」：把这一张表单先落到草稿目录（复用 Save 那条采集+编码+落盘的路），
        /// 再从**草稿目录**起一次套用，同时把模组面板关掉 —— 作者点名的原话是
        /// 「下载模组数据，关闭模组 UI，在游戏里生成所有元素」。
        ///
        /// 为什么要先落盘：套用那条解码路径吃的就是「meta.json + blob/」这个形状，
        /// 现成有一份（Save）比再造一条内存版解码路径便宜，而且草稿的形状与仓库/下载三份本来就是同构的
        /// （见 LocalLibrary.DraftOf 的注释）。代价是这一次会**真的**在草稿目录留一份，
        /// 所以这里记进 <see cref="m_PreviewTempDraft"/>，退出预览时删掉 ——
        /// 玩家没点过「保存到草稿箱」，就不该凭空多出一张草稿（那条路会让他以为自己的草稿箱里有东西）。
        ///
        /// 退出方式是**游戏输入**，不是我们面板上的按钮：面板都关了，按钮就不存在了。
        /// 右键（按住不超过半秒，免得和转视角的拖拽搞混）或 ESC 都能退（见 <see cref="PumpPreviewExit"/>）。
        /// 退出 = 撤销这批实体 + 重开模组 UI + 那张临时草稿删掉。
        /// 真到玩家直接退游戏怎么办：<see cref="BlueprintHubMod"/> 的退出钩子会调
        /// <see cref="ApplyService.DiscardPreviewOnQuit"/>，需求里那句「关闭游戏时自动删除」由那儿兜住。
        /// </summary>
        /// <summary>
        /// v0.13.0 需求 8：**鼠标所指的地面点**（世界米）。玩家点「预览」时元素就落在你正指着的地方，
        /// 而不是区中心 —— 这是「按预览状态跟随鼠标」在**不重投喂定义**的前提下能安全做到的那一半。
        ///
        /// 怎么算：相机射线与「过 <paramref name="planeY"/> 的水平面」求交。用的是游戏自己的
        /// <see cref="Game.Tools.ToolRaycastSystem.CameraRayPlaneIntersect"/>（public static，官方工具也在用它），
        /// 所以鼠标位置的口径与游戏本身完全一致，不需要我们自己读 InputSystem 的屏幕坐标。
        ///
        /// 为什么用水平面而不是真地形射线：作者原话「这些预览元素不需要对齐任何东西，这样能大大减少计算」。
        /// 平面求交是几次乘加；地形射线要走 SpatialSearch 的 job 链 —— 在「点一下按钮」这一下没必要付那个代价。
        /// 拿不到相机/鼠标（刚读档、没有窗口焦点）就返回 false，调用方退回区中心。
        /// </summary>
        public bool TryMouseGround(double planeY, out double x, out double z)
        {
            x = z = 0d;
            try
            {
                World w = World.DefaultGameObjectInjectionWorld;
                if (w == null) return false;
                var cam = w.GetOrCreateSystemManaged<Game.Rendering.CameraUpdateSystem>();
                Game.Rendering.Viewer viewer;
                if (cam == null || !cam.TryGetViewer(out viewer) || viewer == null) return false;
                UnityEngine.Camera c = viewer.camera;
                if (c == null) return false;
                Unity.Mathematics.float3 p = Game.Tools.ToolRaycastSystem.CameraRayPlaneIntersect(
                    c, new Unity.Mathematics.float3(0f, (float)planeY, 0f));
                if (float.IsNaN(p.x) || float.IsNaN(p.z) || float.IsInfinity(p.x) || float.IsInfinity(p.z)) return false;
                x = p.x; z = p.z;
                return true;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Info("鼠标地面点不可用：" + ex.GetType().Name);
                return false;
            }
        }

        private void RequestPreview(CatalogService svc, string arg)
        {
            // arg = 编辑对象（"draft:<id>" / "<id>"）时空串都行：预览吃的永远是**当前表单**
            if (UploadService.State == UploadService.Phase.Busy) { Toast("PREVIEW_BUSY", "warn"); return; }
            if (!DistrictSelected() && m_PickedDistrict == Unity.Entities.Entity.Null
                && UploadService.ReadyDistrict == Unity.Entities.Entity.Null)
            {
                // 没有落点：预览与套用同一条规矩 —— 宁可不生成，也不猜个坐标把一片城区糊在玩家脸上
                Toast("DUPLOAD_NONE", "warn");
                return;
            }

            Entity target = EffectiveDistrict();
            if (target == Unity.Entities.Entity.Null) { Toast("DUPLOAD_NONE", "warn"); return; }

            string name = UploadService.FormName, desc = UploadService.FormDesc;
            string[] cats = UploadService.CategoryList();
            // v0.13.0 需求 5：名称必填（与 SubmitForm 同一条判据，预览也不许用一张没有名字的表单去落盘）
            if (string.IsNullOrWhiteSpace(name)) { Toast("DUPLOAD_NEED_NAME", "warn"); Bump(); return; }
            string err = UploadService.Save(target, name, cats, desc, false);   // publish=false：只落盘，不进投递队列
            if (err.Length != 0)
            {
                Toast(err.StartsWith("too-big", StringComparison.Ordinal) ? "DUPLOAD_TOO_BIG" : "DUPLOAD_FAIL", "warn");
                Bump();
                return;
            }
            string bpId = UploadService.EditBpId;
            if (!BlueprintId.IsValid(bpId)) { Toast("DUPLOAD_FAIL", "warn"); Bump(); return; }
            m_PreviewTempDraft = bpId;      // 这一次为预览落的那份，退出时删

            m_PreviewReturnView = m_View;
            m_PreviewBpId = bpId;
            // v0.13.0 需求 8：**落点跟着鼠标**。作者原话「预览点击后不是让你直接把所有元素在原位置直接放上去，
            // 是让你按蓝图中的所有元素的位置按预览状态跟随鼠标移动的位置进行移动」。
            // 拿到鼠标所指的地面点就用它（只换平面位置，高度仍取这块地的地面高）；
            // 拿不到（没窗口焦点、刚读档）就退回区中心 —— 宁可按老地方落，也不许把东西放到天上。
            double gx, gy, gz;
            bool haveGround = GroundOf(target, out gx, out gy, out gz);
            double mx = 0d, mz = 0d;
            bool onMouse = haveGround && TryMouseGround(gy, out mx, out mz);
            bool started = onMouse
                ? ApplyService.RequestPreviewAt(bpId, target, mx, gy, mz)
                : ApplyService.RequestPreview(bpId, target);
            BlueprintHubMod.log.Info("预览落点：" + (onMouse ? "鼠标所指（" + mx.ToString("0", CultureInfo.InvariantCulture)
                + ", " + mz.ToString("0", CultureInfo.InvariantCulture) + "）" : "区中心（鼠标点不可用）"));
            if (!started)
            {
                m_PreviewBpId = string.Empty;
                CleanupPreviewDraft();
                Bump();
                return;
            }
            SetVisible(false);              // 关闭模组 UI：让玩家在真实游戏画面里看效果
            BlueprintHubMod.log.Info("预览开始：" + bpId);
            Bump();
        }

        /// <summary>退出预览（命令那条路给前端的「退出预览」按钮用；右键/ESC 走 <see cref="PumpPreviewExit"/>）。</summary>
        private void ExitPreview()
        {
            if (string.IsNullOrEmpty(m_PreviewBpId)) return;
            m_PreviewBpId = string.Empty;
            ApplyService.ExitPreview();
            CleanupPreviewDraft();
            // 回到预览之前那一屏（上传表单）：表单还在（Reset 没跑），玩家改完就能接着存/传
            m_View = string.IsNullOrEmpty(m_PreviewReturnView) ? "upload" : m_PreviewReturnView;
            m_PreviewReturnView = "upload";
            SetVisible(true);
            Toast("PREVIEW_EXIT", "ok");
            Bump();
        }

        /// <summary>为预览落的那份草稿：玩家没点过「保存到草稿箱」，退预览就删掉。</summary>
        private void CleanupPreviewDraft()
        {
            string id = m_PreviewTempDraft;
            m_PreviewTempDraft = string.Empty;
            if (string.IsNullOrEmpty(id)) return;
            try
            {
                // 表单正在编辑这一张时**不删**：那是玩家刚点「保存到草稿箱」留下的，不是预览的临时件
                if (UploadService.EditBpId == id) return;
                UploadService.RemoveDraft(id);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("预览草稿回收: " + ex.GetType().Name); }
        }

        /// <summary>
        /// 预览期间的退出判据：**右键单击**或 **ESC**。
        ///
        /// 为什么读原始设备而不是游戏的 action：游戏那个「Cancel」动作（ToolBaseSystem 用的
        /// toolActionCollection.GetActionState("Cancel", …)）挂在**工具**上，我们没有工具，
        /// 而 <c>UIInputActionCollection</c> 与 <c>InputManager.toolActionCollection</c> 都是 internal —— 碰不到。
        /// 用 Unity.InputSystem 的 <c>Keyboard.current.escapeKey.wasPressedThisFrame</c> 与
        /// <c>Mouse.current.rightButton</c> 是零 hook、零反射的公开 API（本模组已经引了 Unity.InputSystem，
        /// 见 BlueprintHubMod.cs 的 using），且这条 getter 每帧本来就要跑，成本 = 两次布尔读。
        ///
        /// 右键那一条要**分清拖拽**：右键按住拖动是玩家转视角的动作（游戏的相机控制就这么设计的），
        /// 所以只在「按下到松开不超过 500ms」时算一次退出意图。
        /// ESC 没有这个问题，按一下就是按一下。
        /// </summary>
        private void PumpPreviewExit()
        {
            if (string.IsNullOrEmpty(m_PreviewBpId)) return;

            bool esc = false, rmbExit = false;
            try
            {
                UnityEngine.InputSystem.Keyboard k = UnityEngine.InputSystem.Keyboard.current;
                if (k != null && k.escapeKey.isPressed) esc = true;
            }
            catch (Exception) { /* 设备还没枚举上：这一帧什么都不判，绝不抛 */ }
            try
            {
                UnityEngine.InputSystem.Mouse m = UnityEngine.InputSystem.Mouse.current;
                if (m != null)
                {
                    bool down = m.rightButton.isPressed;
                    if (down && m_RightDownAt < 0f) m_RightDownAt = UnityEngine.Time.unscaledTime;
                    else if (!down && m_RightDownAt >= 0f)
                    {
                        if (UnityEngine.Time.unscaledTime - m_RightDownAt <= 0.5f) rmbExit = true;
                        m_RightDownAt = -1f;
                    }
                }
            }
            catch (Exception) { }

            if (esc || rmbExit) { m_RightDownAt = -1f; ExitPreview(); }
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
            PushReturn();          // 必须先记来源再改 m_View：PushReturn 读的就是「人现在站在哪一屏」
            m_View = "detail";
            DetailService.Show(bpId, found);
            // v0.11.0 需求 2/3：这一屏的点赞数、「我点过没有」与评论区都只认真值（Worker 那份）。
            // 一次进详情拉一次；没部署 Worker 时这条立刻返回，界面上那块整段不出现。
            WorkshopWrite.FetchRead(bpId);
            Bump();
        }

        /// <summary>
        /// 个人页（需求 4：已经登录时点右上角那颗应该到**模组自己的**个人页，而不是平台的账号页）。
        /// 草稿箱要扫盘，所以整段交后台（DetailService/ProfileService 都不在主线程读盘）；
        /// 限流由 ProfileService 自己管：只有生成过新草稿才 force 一次。
        /// </summary>
        private void OpenProfile()
        {
            PushReturn();
            m_View = "profile";
            ProfileService.Refresh(false);
            Bump();
        }

        /// <summary>返回列表：关掉详情（顺带掐掉在飞的 meta 请求），个人页的快照留着，下次进来不重扫。</summary>
        private void GoList()
        {
            m_View = "list";
            // v0.12.0：回首页 = 回**工坊**这一屏。两个本机池子（已下载 / 草稿箱）都是左栏那颗
            // 按钮进去的临时视图，从别处（登录、返回、发布完）回首页时必须退出来，
            // 否则玩家会落在一张叫「工坊」的空列表上（数据源还是本机池，而入口按钮已经不在选中态）。
            m_Lib = false;
            m_Drafts = false;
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

        /// <summary>
        /// 下载失败键 → 界面那句话。判据只在 `LibraryService` 那一处（它发的键就是这几个），
        /// 这里只做翻译 —— 不合并成一句「下载失败」，因为「包不全」和「连不上」玩家能做的事不一样。
        /// 键写成**字面量**：文案门禁是静态扫的，拼出来的键它看不见（那样 DL_PARTIAL 会被判成没人引用）。
        /// </summary>
        private static string DlDetailSlug(string detail)
        {
            if (!string.IsNullOrEmpty(detail) && detail.StartsWith("partial", StringComparison.Ordinal)) return "DL_PARTIAL";
            return "DL_FAIL";
        }

        private string GetState()
        {
            // 账号是外部事件（玩家可能在游戏菜单里刚登录完），限流读一次；变化会自己 Bump
            Platform.AccountKit.Tick();
            // v0.12.0 需求 2：登录态每次翻转都要**重新解析本机作者键**。
            // 键是 userSpecificPath 的哈希（IdentityKit），退出登录之后那条路径就变了；
            // 只在 OnCreate 算一次的话它会一直拿着登录时那个值 —— 「我发布的」照旧按旧 id 匹配，
            // 玩家看到自己的卡片仍挂着「我的」标签，正是作者说的「退了还留着登录信息」。
            SyncPlayerKey();

            // v0.11.0 需求 9：预览期间面板是关着的（作者点名「关闭模组 UI」），
            // 退出预览只能靠游戏输入本身 —— 右键单击或 ESC。这条判据是两次布尔读（见 PumpPreviewExit 的注释），
            // 而且只有预览开着时才走到。这条 getter 在面板关着时**照样每帧跑**（AccountKit.Tick 就是证据），
            // 所以这一段不需要另找一个每帧钩子。
            if (!string.IsNullOrEmpty(m_PreviewBpId))
            {
                try { PumpPreviewExit(); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("preview exit: " + ex.GetType().Name); }
            }

            // v0.12.0 需求 6：面貌图是**矢量渲染**（VizSvg），不再有「待办的拍摄」要推进 ——
            // 图在一帧内算完、写盘丢线程池，没有相机接管，也没有「拍不成」的中间态。
            // 所以这里只要「进了上传屏且还没有图」时补一次请求（幂等：同区已画好就立刻返回）。
            if (Visible && m_View == "upload")
            {
                RequestViz();
                // 资源管理器对话框开在 STA 线程上（需求 8），结果在这里取一次再走 AddShot。
                // 没结果时 TakeResult 只是一次锁 + 一个 bool 读，零成本。
                try { PumpShotPick(); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("shot pick: " + ex.GetType().Name); }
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
            // v0.13.0：**下载的结果要说话**。
            //
            // 这一条此前是断的：`LibraryService` 认真地记了 Phase/Detail（idle/busy/done/failed），
            // 而**没有任何一处读它** —— 玩家点「下载」之后，网络失败或包不全时按钮毫无反应，
            // 界面停在「下载」上，看起来像点了没生效。状态有人写、没人读，与「缓存判据漏一格」同一类。
            //
            // 判据用「有没有新结果」（TakeResult 取走即清）：一次下载只播一次，重进详情页不会重复弹。
            string dlDetail;
            string dlPhase = Workshop.LibraryService.TakeResult(out dlDetail);
            if (!string.IsNullOrEmpty(dlPhase))
            {
                if (dlPhase == "done") Toast("DL_DONE", "ok");
                else if (dlPhase == "failed") Toast(DlDetailSlug(dlDetail), "warn");
            }

            // v0.11.0 需求 2/3：写入侧（点赞、评论、删除回执）是**后台线程**发出去的，
            // 主线程这边只有 WorkshopWrite 那两个计数器能看出「变了」。不把它算进缓存判据，
            // 玩家点完赞数字不动、评论发出去不出现 —— 与当初面貌图/实拍那一代号同一个病。
            string noticeKind;
            string notice = WorkshopWrite.TakeNotice(out noticeKind);
            if (!string.IsNullOrEmpty(notice))
            {
                // 回执只在**面板开着**的时候转成一句 toast：预览期间玩家人在游戏里，
                // 后台一条写入回来的话不该隔着一层看不见的面板往他脸上弹。
                if (Visible) Toast(notice, noticeKind);
            }
            seq = seq * 31 + WorkshopWrite.Seq;
            // 3D 面貌图是在**后台线程**画完的，主线程这边只有一个世代号能看出「变了」——
            // 不把它算进缓存判据，界面就永远停在「生成中」。
            // 实拍那一代号：不把它算进缓存判据，界面就永远停在「拍摄中」。
            int vizVer = Workshop.VizRender.Version;
            seq = seq * 1021 + vizVer;
            // v0.13.0 需求 9：本机库内容的版本也要进缓存判据。
            // 少了它，从详情页删掉已下载的那张之后，那颗按钮仍写着「套用」（而本机已经没有那份包）；
            // 这正是「缓存判据漏一格 = 界面停在旧状态」这一类问题的标准形状（与 0.9.0 的面貌图同病）。
            seq = seq * 1013 + Workshop.LibraryService.Revision;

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
            // v0.11.0 需求 2/3：写入信道开没开（作者部署了 Worker 才有 true）。
            // 前端据此决定点赞/评论那两块显示真数据还是整段不出现 —— 半成品不给玩家看。
            w.Bool("writeOn", WorkshopWrite.Enabled);
            w.Str("modVersion", BlueprintHubMod.kVersion);
            // v0.13.0 需求 8：预览期间面板是关着的，但**底部那条提示**要一直挂着（作者原话「预览时在游戏界面下方显示…」）。
            // 所以这一格发到顶层，前端另起一个根去画那条横幅（不依赖面板可见）。
            w.Bool("previewing", !string.IsNullOrEmpty(m_PreviewBpId));
            w.Str("titleSlug", "PANEL_TITLE");
            w.Str("hotkey", BlueprintHubSetting.BoundKeyText);
            // 需求 6：同一套卡片、同一个左栏、同一套筛选，数据源可以是工坊也可以是本机库
            w.Bool("lib", m_Lib);
            // v0.12.0 需求 2（作者追加）：第三个池子 = 本机草稿箱（首页左下角那颗）。
            // 与 lib 同一套卡片/筛选/分页，前端只多画一颗入口按钮与一屏空态文案。
            w.Bool("drafts", m_Drafts);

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
            // 数据源：工坊目录 / 本机已下载（需求 6）/ 本机草稿箱（v0.12.0 需求 2 追加）。
            // 三条都过同一条 BrowseKit.Run，所以「这一页能不能筛/能不能翻页」不会出现只有一边能用的情况。
            bool local = m_Lib || m_Drafts;
            List<ListItem> source = m_Drafts ? DraftItems() : (m_Lib ? LibraryItems() : svc.Items);
            BrowseKit.Result res = local ? BrowseKit.Run(source, EffectiveQuery(svc)) : (svc.Last ?? new BrowseKit.Result());
            string status = svc.Status ?? "loading";
            if (m_Drafts) status = source.Count == 0 ? "drafts" : "ready";
            else if (m_Lib) status = source.Count == 0 ? "library" : "ready";
            // 查询条件把「已就绪但这一屏没结果」和「库里真没东西」分开：前者要显示清空筛选的引导
            if (status == "ready" && res.Slice.Count == 0) status = "noresult";
            w.Str("status", status);
            w.Str("statusSlug", string.IsNullOrEmpty(svc.StatusSlug) ? SlugForStatus(status) : svc.StatusSlug);
            w.Str("statusDetail", svc.StatusDetail ?? string.Empty);
            w.Bool("truncated", !local && svc.Truncated);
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
            //
            // v0.13.0 需求 2：**未登录时 author 与 authorId 一律发空串**。作者原话「用户id的信息也删掉，
            // 完全回到需要登录 paradox 账户界面之前的状态」—— 上一版这里无条件发 PlayerKey，
            // 于是退出登录之后个人页那行「用户ID：xxxx」照样有值（它读的就是这一格）。
            // 键本身仍留在 C# 里（草稿的 bpId 尾段要用它），但**不上界面**：界面上的账号信息只有登录之后才存在。
            bool signedInNow = AccountKit.LoggedInNow;
            w.BeginObj("account");
            w.Bool("loggedIn", signedInNow);
            w.Str("author", signedInNow ? UploadService.AuthorName() : string.Empty);
            w.Str("authorId", signedInNow && !string.IsNullOrEmpty(svc.PlayerKey) ? svc.PlayerKey : string.Empty);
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
            // 「全部」= 集合为空（v0.13.0 需求 1：它是**单选**语义，永远不属于那个多选集合）
            w.Bool("selected", svc.IsCategorySelected("all"));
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
                w.Bool("selected", svc.IsCategorySelected(id));
                w.End();
            }
            w.End();
            // 当前选中类型（含「全部」）：左栏下方那句定义说明取它的 descSlug。
            // 多选时**只在恰好选中一类**时显示定义 —— 两类同时选中时那一段该写哪一句都不对（写两句又挤），
            // 宁可不显示：作者要的是筛选手感，不是百科。
            string[] picked = svc.SelectedCategories;
            string catSlugId = picked.Length == 1 ? picked[0] : "all";
            w.Str("catSlug", "CAT_" + catSlugId);
            w.Str("catDescSlug", picked.Length == 1 ? "DESC_" + picked[0] : "");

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

            // v0.13.0 需求 3：**顺手把这一页每张的 meta 预取一遍**（后台串行）。
            // 作者问的是「为什么每次点进首页的一张都要卡一会」——0.13.0 已经把「等网络」那半挡住了
            // （页面立刻铺满），但点下去那一下仍要发一次请求，那一下是能感觉到的。预取把它抹掉。
            // 放在**这里**而不是 getter 每帧：判据只有「这一页的 bpId 集合变了」才算换了一页
            // （Build 只在 seq 变化时跑，而 seq 里已经含翻页/筛选/排序）。
            // 只在工坊那一屏做：本机草稿/已下载的 meta 在盘上，翻页是异步扫的，预取它们没有收益。
            // `Visible` 也是判据之一：面板关着时预取纯属白花流量（玩家看不见，下次开面板还会重新算一次 key）。
            if (Visible && !local && m_View == "list" && !IsPrefetchCovered(res.Slice))
            {
                m_PrefetchKey = PrefetchKey(res.Slice);
                try { DetailService.PrefetchPage(res.Slice); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("prefetch page: " + ex.GetType().Name); }
            }

            // ---- 详情 / 个人页 / 上传：只在真站着那一屏时才发（需求 8：列表页每帧的 JSON 不该被资产表撑胖）----
            if (m_View == "detail") WriteDetail(w, svc, now);
            else if (m_View == "profile") WriteProfile(w, svc, now);
            else if (m_View == "upload") WriteUpload(w);

            w.End();
            return w.Finish();
        }

        /// <summary>
        /// v0.12.0 需求 2（作者追加）：草稿箱那一屏的卡片清单，形状与 <see cref="LibraryItems"/> 一致。
        ///
        /// 为什么从 <see cref="ProfileService.Rows"/> 取：那就是个人页草稿箱用的同一份快照
        /// （扫 drafts 目录得来的），字段也够卡片那一套（名字/类型/字节/时间/封面/面积）。
        /// 两处共用同一份数据，玩家在个人页与首页看到的草稿才会是同一批 —— 各自再扫一遍盘迟早分叉。
        /// </summary>
        private List<ListItem> DraftItems()
        {
            List<ListItem> list = new List<ListItem>();
            System.Collections.Generic.List<ProfileService.Row> rows = ProfileService.Rows;
            for (int i = 0; i < rows.Count; i++)
            {
                ProfileService.Row r = rows[i];
                if (r == null) continue;
                ListItem it = new ListItem();
                it.Id = r.BpId ?? string.Empty;
                it.Name = r.Name ?? string.Empty;
                it.Categories = r.Categories ?? new string[0];
                it.Queued = r.Queued;
                it.AreaM2 = 0L;
                it.U = r.AreaU;
                it.Tiles = 0L;
                it.CreatedAt = r.CreatedAt ?? string.Empty;
                it.UpdatedAt = r.CreatedAt ?? string.Empty;
                // v0.13.0 需求 2 的**反面**：未登录时 `AuthorName()` 按设计返回空串（那是账号数据），
                // 而草稿卡原来无条件用它 ⇒ 退出登录之后**自己的草稿全都显示成「匿名玩家」**，
                // 看起来像别人的东西。草稿的作者永远是本机玩家，所以这里发 `own = true`，
                // 卡片据此**不画作者那一格**（见 browse.tsx 的 Card）。
                // 作者名还是照发（登录着就有名字，可以显示）；未登录时为空串，前端也不会画。
                it.AuthorName = UploadService.AuthorName();
                it.Own = true;
                it.CoverUrl = r.CoverUrl ?? string.Empty;
                // 草稿的真实面积在 r.AreaU 里（u 单位），分类就由它算 —— 与工坊卡片同一套判据
                // （CatalogKit.AreaClass，t3 钉着它与 build-catalog.mjs 的 areaClassOf 逐字一致）。
                it.AreaClass = CatalogKit.AreaClass(r.AreaU);
                list.Add(it);
            }
            CatalogService svc = CatalogService.Instance;
            if (svc != null) { try { svc.EnsureCovers(list); } catch (Exception) { } }
            return list;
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
        /// <summary>
        /// 上一次预取的那一页的指纹（bpId 拼起来）。只用来判「这一页是不是换过了」——
        /// 没有它的话，每次 seq 变化（下载一张封面、拖一下透明度滑条）都会重新排一遍队。
        /// </summary>
        private string m_PrefetchKey = string.Empty;

        private static string PrefetchKey(List<ListItem> slice)
        {
            if (slice == null || slice.Count == 0) return string.Empty;
            var sb = new System.Text.StringBuilder(slice.Count * 40);
            for (int i = 0; i < slice.Count; i++)
            {
                if (slice[i] == null) continue;
                sb.Append(slice[i].Id).Append('|');
            }
            return sb.ToString();
        }

        private bool IsPrefetchCovered(List<ListItem> slice)
        {
            string key = PrefetchKey(slice);
            return key.Length == 0 || key == m_PrefetchKey;
        }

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
            // v0.13.0 需求 2：未登录就不存在「我的」—— 退出登录之后那张卡不该再亮出「编辑」（它要写盘、要账号）。
            string key = Platform.AccountKit.LoggedInNow && svc != null ? (svc.PlayerKey ?? string.Empty) : string.Empty;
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
                w.Num("roadsM", Round1(d.RoadsM));      // v0.13.0 需求 5/9：与上传页同一行（0 = 旧蓝图没这个字段）
                w.End();

                // v0.13.0 需求 9：**与上传页完全一致的那一栏**。
                // 作者原话：「蓝图界面展示的信息和上传界面的对一下，保持一致。」
                // 两页共用 Bpc.BlueprintInfo.Rows —— 行序、单位、四舍五入只有一处定义，谁都不会各说一个数。
                // v0.13.0 需求 5/9：数据包大小与上传页同一个位置（面积右边），所以单独发两个字段
                w.Str("pkgValue", BlueprintInfo.Bytes(d.TotalBytes));
                w.Str("pkgUnit", BlueprintInfo.ByteUnit(d.TotalBytes) == 2 ? "mb"
                    : BlueprintInfo.ByteUnit(d.TotalBytes) == 1 ? "kb" : "b");
                BlueprintInfo.Summary info = BlueprintInfo.FromMeta(d.RoadsM, d.Buildings, d.Props, d.Trees,
                    d.Zones, d.Segments, d.Nodes, d.TotalBytes);
                w.BeginArr("infoRows");
                {
                    var rows = BlueprintInfo.Rows(info);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        w.BeginObj();
                        w.Str("k", rows[i].Key);
                        w.Str("v", rows[i].Value);
                        w.Str("u", rows[i].Key == "ROADS" ? (BlueprintInfo.RoadIsKm(info.RoadsM) ? "km" : "m")
                            : rows[i].Key == "PACKAGE" ? (BlueprintInfo.ByteUnit(info.PackageBytes) == 2 ? "mb"
                                : BlueprintInfo.ByteUnit(info.PackageBytes) == 1 ? "kb" : "b")
                            : string.Empty);
                        w.End();
                    }
                }
                w.End();

                // v0.11.0 需求 4：「分节」那一整块从界面上撤了（作者点名「不重要就去掉」），
                // 所以这里也不再发那五个节名与字节数 —— 留着 JSON 只会让详情页那一屏白白变胖。
                // 体积这件事玩家看得见（下面的 totalBytes 那一行有），怎么切的分节他看不见也不需要看见。

                // ---- v0.11.0 需求 2/3：点赞（服务端那份真值）+ 玩家评论（服务端给的扁平列表，排序在客户端纯函数里）----
                // 这一块的数字一律取自服务端：客户端不自加、不缓存「本机点过」的假状态。
                // 没部署 Worker 时 likes 回目录里那个数、posts 为空、writeOn=false，前端整块不出现。
                string readId = it == null ? string.Empty : it.Id;
                WorkshopWrite.ReadState rs = WorkshopWrite.ReadOf(readId);
                w.Bool("liked", rs != null ? rs.LikedByMe : false);
                w.Num("likeLoading", rs == null ? 1 : 0);
                List<PostKit.Post> thread = WorkshopWrite.ThreadOf(readId);
                w.BeginArr("posts");
                if (thread != null)
                {
                    for (int i = 0; i < thread.Count; i++) WritePost(w, thread[i], key, now);
                }
                w.End();
                // 评论总数（含回复）：那一栏的标题要说「共 N 条」，而 N 必须是服务端那份
                int postTotal = 0;
                if (thread != null)
                {
                    for (int i = 0; i < thread.Count; i++) postTotal += 1 + (thread[i].Replies == null ? 0 : thread[i].Replies.Count);
                }
                w.Num("postTotal", postTotal);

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
             // v0.11.0 需求 8：「刚在这块屏传成功」——界面据此在最右边多摆一颗「再传一张」。
             // 这一格必须在 C#（理由写在 UploadService.JustPublished 的注释里：toast 三秒二就没了，
             // 而玩家可能盯两秒才看见那颗按钮，而且传成功之后这一屏换的是新 bpId 的一张空表单）。
             w.Bool("justPublished", UploadService.JustPublished);
                w.Str("bpId", UploadService.EditBpId ?? string.Empty);
                w.Str("name", UploadService.FormName ?? string.Empty);
                // v0.13.0 需求 1：类型是一组。桥层用逗号拼（前端按 ',' 切）—— 单个字符串的旧形状保留在同一个键里，
                // 老前端读到 "park" 与新前端读到 "park,transit" 都能工作，不需要再加一个新的键。
                w.Str("cat", string.Join(",", UploadService.CategoryList()));
                w.Str("desc", UploadService.FormDesc ?? string.Empty);
                w.Str("created", UploadService.FormCreated ?? string.Empty);

                // 这块地的名字与面积：唯一出处（需求 10 的默认名与这里必须同源，不然界面与表单会各说一个区）。
                // v0.13.0 需求 5：标签从「采集这块地」改成「区域名称」，那句「先选中一个市辖区再上传」整条撤掉 ——
                // 从区面板或草稿箱点进来时区名早就记下了，没记下就是一句「—」，不再对玩家讲一遍操作步骤。
                string dname; long du;
                EffectiveDistrictInfo(out dname, out du);
                w.Str("districtName", dname);
                w.Num("areaU", du);
                w.Str("tiles", du > 0L
                    ? BrowseKit.TilesValue((long)Math.Round(du * CatalogKit.U_AREA_M2), CatalogKit.TILE_AREA_M2)
                    : string.Empty);

                // ---- v0.13.0 需求 5：上传页那块「蓝图信息」----
                // 作者原话：「下面的属性板块，标题改为『蓝图信息』，不要显示封面截图的文件大小什么的，
                // 你要显示蓝图的建筑数量、道具数量、道路总长、树木数量等等，下面再列出所有资产清单。」
                // 数从**这一块地的采集结果**算（与左边那张 3D 图同一份模型）：
                //  · 有模型 → 精确值；
                //  · 还没有（刚进表单、采集还没跑完）→ 全部 0 且 packageKnown=false，界面显示「—」而不是编个数；
                // 需求 9 要求详情页与这里一致，两页共用 Bpc.BlueprintInfo.Rows 那一份行序。
                // 编辑一张已有蓝图时用**那张蓝图自己的数字**（EditInfo，打开表单时从 meta.json 读的）；
                // 新建表单才用左边那块地刚采出来的（m_VizInfo）。两者不混用 —— 否则「编辑 A 却显示 B 的楼数」。
                BlueprintInfo.Summary info = UploadService.Editing && UploadService.EditInfo != null
                    ? UploadService.EditInfo
                    : m_VizInfo;
                w.Bool("infoReady", info != null);
                w.BeginArr("infoRows");
                if (info != null)
                {
                    var rows = BlueprintInfo.Rows(info);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        w.BeginObj();
                        w.Str("k", rows[i].Key);
                        w.Str("v", rows[i].Value);
                        w.Str("u", rows[i].Key == "ROADS" ? (BlueprintInfo.RoadIsKm(info.RoadsM) ? "km" : "m")
                            : rows[i].Key == "PACKAGE" ? (BlueprintInfo.ByteUnit(info.PackageBytes) == 2 ? "mb"
                                : BlueprintInfo.ByteUnit(info.PackageBytes) == 1 ? "kb" : "b")
                            : string.Empty);
                        w.End();
                    }
                }
                w.End();
                // v0.13.0 需求 5：数据包大小跟着「面积」走（作者：「面积右边再加个蓝图的数据包大小」）。
                // 与 infoRows 分开两个字段，是因为它显示在**另一行**（面积旁边），而不是「蓝图信息」那张表里。
                w.Str("pkgValue", info == null ? string.Empty : BlueprintInfo.Bytes(info.PackageBytes));
                w.Str("pkgUnit", info == null ? string.Empty
                    : BlueprintInfo.ByteUnit(info.PackageBytes) == 2 ? "mb"
                    : BlueprintInfo.ByteUnit(info.PackageBytes) == 1 ? "kb" : "b");
                w.BeginArr("infoAssets");
                int shownAssets = 0;
                if (info != null)
                {
                    for (int i = 0; i < info.Assets.Count; i++)
                    {
                        BlueprintInfo.Asset a = info.Assets[i];
                        if (a == null || string.IsNullOrEmpty(a.Name)) continue;
                        w.BeginObj();
                        w.Str("name", a.Name);
                        w.Str("kind", a.Kind ?? string.Empty);
                        w.Str("mod", a.ModName ?? string.Empty);
                        w.Bool("fromMod", a.FromMod);
                        w.End();
                        shownAssets++;
                    }
                }
                // v0.13.0 修复：**这个 End() 必须在这里** —— 它是上面 BeginArr("infoAssets") 的闭合。
                // 少这一句的后果是整条状态 JSON 差一层没闭合（日志里 `JsonException: JSON 未闭合，剩 1 层`），
                // Build() 于是抛异常、被兜底成「无法连接工坊 / JsonException」，
                // 连右上角登录与区面板那颗上传按钮一起消失（它们都由同一条状态驱动）。
                // 这是 t3 与 verify-ui 都抓不到的那一类：两边都不跑桥层这条 getter。
                w.End();
                w.Num("infoAssetTotal", info == null ? 0 : info.Assets.Count);
                w.Bool("infoAssetsMore", info != null && info.AssetsTruncated);

                // 轮廓：只有正在表单这一屏才发（一串 0..1000 的坐标，最多 128 个点）
                w.Str("ring", DistrictUploadSection.ReadyRingPts ?? string.Empty);

                // v0.11.0 需求 6：左边那块大图 = **实拍**（游戏画面斜拍截图，不再 SVG 渲染）。
                // state：none=没选区 / wait=在拍 / ready / manual=自动拍失败、镜头已就位让玩家自己拍 / failed（英文键）。
                // seed 发出去是为前端 <img> 的 cache-buster；manual 那一态前端要亮出「用这一张 / 放弃」两颗按钮。
                w.BeginObj("viz");
                w.Str("url", Workshop.VizRender.Url ?? string.Empty);
                w.Str("state", Workshop.VizRender.State ?? "none");
                w.Num("seed", Workshop.VizRender.Seed);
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

        /// <summary>
        /// 个人页：**左「我发布的」/ 右「我评论的」**（v0.13.0 需求 4）。
        ///
        /// 作者原话：「个人页的草稿箱板块就去掉吧，左边是『我发布的』，右边是『我评论的』
        /// （可以点击评论前往评论的蓝图界面）。所有草稿都只保存在本地，也只能从首页的草稿箱入口点进去。」
        /// 于是这一段**不再发 drafts**：草稿箱只剩首页左下角那一个入口，两处各发一份迟早会分叉。
        ///
        /// 「我评论的」一行 = 那张蓝图卡片需要的最少字段 + 我说过的那句话 + 什么时候说的。
        /// 蓝图本身可能已经不在目录里（下架/镜像没更新），那种行照样发出去（bpid/body/at 三个字段就够点），
        /// 前端据此画一行「看得到标题、点得进详情」的条目 —— 不发就等于把玩家自己说过的话也藏了。
        /// </summary>
        private void WriteProfile(JsonWriter w, CatalogService svc, DateTime now)
        {
            w.BeginObj("profile");
            w.Bool("open", m_View == "profile");
            // 需求 9：退出登录后这两栏都不能用（草稿在本机还在，但那一屏的入口收起来，别让人对着不能用的东西点）
            w.Bool("signedIn", Platform.AccountKit.LoggedInNow);

            // 0.6.0：昵称的三态 —— 本机这份、工坊上那份、以及还有没有待发布的改动
            w.Str("nick", UploadService.AuthorName());
            w.Str("serverName", Workshop.ProfileService.ServerName);
            w.Bool("serverKnown", Workshop.ProfileService.ServerKnown);
            w.Bool("nickPending", UploadService.NicknamePending());

            string key = svc.PlayerKey ?? string.Empty;
            // v0.13.0 需求 2：未登录时「我发布的」必须为空。作者要求「完全回到需要登录之前的状态」——
            // 上一版这里只要 PlayerKey 非空就照配，而退出登录之后那个键仍会从设备 ID 重算出来，
            // 于是玩家的卡片照样挂着「我的」。现在这一栏的存在前提就是登录态。
            if (!Platform.AccountKit.LoggedInNow) key = string.Empty;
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

            // ---- 右栏：我评论的（v0.13.0 需求 4）----
            // 逐行：能配到目录里那张卡就带上卡片数据（标题/封面/面积/分类），配不到就只有 bpId + 摘要。
            // 未登录不发（评论是账号侧的东西，与「我发布的」同一条口径）。
            w.BeginArr("comments");
            if (Platform.AccountKit.LoggedInNow)
            {
                System.Collections.Generic.List<string> ids = Workshop.MyComments.Ids();
                IReadOnlyList<ListItem> all = svc.Items;
                for (int i = 0; i < ids.Count; i++)
                {
                    string bpId = ids[i];
                    if (string.IsNullOrEmpty(bpId)) continue;
                    ListItem found = null;
                    for (int k = 0; k < all.Count; k++)
                    {
                        ListItem cand = all[k];
                        if (cand != null && cand.Id == bpId) { found = cand; break; }
                    }
                    w.BeginObj();
                    w.Str("bpId", bpId);
                    w.Str("body", Workshop.MyComments.BodyOf(bpId));
                    string iso = Workshop.MyComments.AtOf(bpId);
                    string unit; int n;
                    if (BrowseKit.AgoParts(iso, now, out unit, out n)) { w.Str("agoUnit", unit); w.Num("agoN", n); }
                    else { w.Str("agoUnit", string.Empty); w.Num("agoN", 0); }
                    if (found != null) { w.Key("item"); WriteItem(w, found, svc, now); }
                    else w.Str("name", string.Empty);   // 目录里没有这张（下架了）：前端画一行「已不在工坊」的条目
                    w.End();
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
            // v0.11.0 需求 2 把这条改了：写入信道（Worker）**通了**之后，套用次数与点赞数都只取服务端那份，
            // 本机账本不再相加 —— 同一次套用被数两遍的口子就是这里，判据只留一处。
            // 没通（作者还没部署 Worker）时维持 0.8.0 的算法，界面上的数字仍然有东西可显示。
            long applies = WorkshopWrite.Enabled
                ? it.Downloads
                : it.Downloads + (svc == null ? 0 : svc.LocalApplies(it.Id));

            string unit; int n;
            bool hasAgo = BrowseKit.AgoParts(it.UpdatedAt, now, out unit, out n);

            // v0.11.0 需求 2：点赞数优先取服务端确认过的那份（缓存没有就退回目录里那个数）。
            int serverLikes = WorkshopWrite.LikesOf(it.Id);
            long likes = serverLikes >= 0 ? serverLikes : it.Likes;

            w.BeginObj();
            w.Str("id", it.Id);
            w.Str("name", it.Name);
            w.Str("author", it.AuthorName ?? string.Empty);      // 空 = 前端显示 ANONYMOUS
            w.Str("authorId", it.AuthorId);
            w.Str("cover", it.CoverUrl ?? string.Empty);
            w.Num("applies", applies);
            w.Num("likes", likes);
            w.Bool("liked", WorkshopWrite.LikedByMe(it.Id));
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
            // v0.13.0 需求 4：草稿箱那一屏的「已排进投递队列」小标（只有本机草稿会是 true）
            if (it.Queued) w.Bool("queued", true);
            // v0.13.0：本机自己的内容（草稿）—— 卡片据此不画作者那一格
            if (it.Own) w.Bool("own", true);
            w.End();
        }

        /// <summary>
        /// 一条帖子（评论或回复）写进 JSON（v0.11.0 需求 3）。
        /// 正文与作者名是**玩家自己写的**：原样发，不翻译、不进词条（与详情页那一条纪律同源）。
        /// 时间发的是「数值 + 单位档」，句子（「3 分钟前」在各种语言里的词形）由词典出 ——
        /// 本文件仍然不出现一句玩家可见文案。
        /// </summary>
        private static void WritePost(JsonWriter w, PostKit.Post p, string myKey, DateTime now)
        {
            if (p == null) return;
            w.BeginObj();
            w.Str("id", p.Id);
            w.Str("parentId", p.ParentId ?? string.Empty);
            w.Str("author", p.AuthorName ?? string.Empty);
            w.Str("authorId", p.AuthorId ?? string.Empty);
            w.Bool("mine", p.AuthorId == myKey && myKey.Length > 0);   // 只有自己写的才给那颗删除
            w.Str("body", p.Body ?? string.Empty);
            w.Bool("deleted", p.Deleted);
            w.Num("likes", p.Likes);
            w.Bool("likedByMe", p.LikedByMe);
            int rn; string ru;
            bool ago = PostKit.RelativeTime(p.CreatedAt, now, out rn, out ru);
            w.Str("agoUnit", ago ? ru : string.Empty);
            w.Num("agoN", rn);
            w.BeginArr("replies");
            for (int i = 0; i < p.Replies.Count; i++) WritePost(w, p.Replies[i], myKey, now);
            w.End();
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
