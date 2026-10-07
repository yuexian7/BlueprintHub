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
        private bool m_HasDistrictSection;
        private bool m_JsHookOk;

        private string m_ToastSlug = string.Empty;
        private string m_ToastKind = "info";
        private float m_ToastUntil;
        private int m_ToastId;

        /// <summary>
        /// 面板当前在哪一屏（需求 4 的个人页、需求 7 的详情页）。**状态只存在 C# 这一份**，
        /// 前端只渲染并回报动作 —— 两边各存一份就会分叉（0.3.x 的透明度就是这么对不上的）。
        /// </summary>
        private string m_View = "list";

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
                // 关面板 = 回到列表页：详情那一屏的请求作废（它在飞的续集之后不会再写状态）
                m_View = "list";
                DetailService.Close();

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
                    case "like": Vote(svc, arg, "likes"); break;
                    case "dl": Vote(svc, arg, "downloads"); break;

                    // ---- 0.5.0 需求 7：详情页（点卡片 = 拉这张蓝图的 meta.json，只在这一屏才发这个请求）----
                    case "detail": OpenDetail(svc, arg); break;
                    case "profile": OpenProfile(); break;
                    case "back": GoList(); break;
                    // 0.5.5 需求 4：市辖区面板里只留一颗按钮 + 一行状态，表单搬进我们自己的面板视图，
                    // 才有地方放「图 2/3 + 信息 1/3」的版面（游戏的侧栏窄得放不下）。
                    case "upform": OpenUpload(); break;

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
                    case "account": Platform.AccountKit.SignIn(); break;
                    case "upload": SubmitUpload(arg); break;
                    // 0.6.0：个人页改昵称。落本机 + 记待发布档；上服务器走 ingest-draft 那条作者搬运路
                    case "nick": SaveNickname(arg); break;
                    case "uploadreset": UploadService.Reset(); break;

                    default: BlueprintHubMod.log.Warn("未知命令 " + kind); break;
                }
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("OnCmd: " + ex.GetType().Name + " " + ex.Message);
            }
        }

        /// <summary>
        /// 市辖区面板那颗按钮提交上来的表单：arg 形如「名称|类型|简介」。
        /// 名称与类型不含 '|'（名称里出现 '|' 直接去掉，类型是七个已知 id 之一），**简介允许含 '|'，所以它是最后一段**。
        /// 采集用的那个区不从前端传：Entity 不能安全地跨过 JS 边界，C# 侧在条目刷新时已经记下了（UploadService.ReadyDistrict）。
        /// </summary>
        private void SubmitUpload(string arg)
        {
            string name = arg ?? string.Empty;
            string cat = string.Empty;
            string desc = string.Empty;

            int p1 = name.IndexOf('|');
            if (p1 >= 0)
            {
                string rest = name.Substring(p1 + 1);
                name = name.Substring(0, p1);
                int p2 = rest.IndexOf('|');
                if (p2 >= 0) { cat = rest.Substring(0, p2); desc = rest.Substring(p2 + 1); }
                else cat = rest;
            }
            name = name.Replace("|", string.Empty).Trim();

            if (!Platform.AccountKit.LoggedIn)
            {
                Toast("ACCOUNT_LOGIN_TIP", "warn");
                return;
            }

            // 采集是同步跑的（一次点击几百毫秒，理由见 DistrictCapture 的线程口径注释）：
            // 所以回来就能定相位，Toast 报的是真实结果，而不是「我开始了」。
            UploadService.Start(UploadService.ReadyDistrict, name, cat, desc);
            if (UploadService.State == UploadService.Phase.Done)
            {
                Toast("DUPLOAD_OK", "ok");
                ProfileService.Refresh(true);        // 刚生成的那张必须出现在个人页的草稿箱里（需求 4）
            }
            else if (UploadService.State == UploadService.Phase.Failed)
                Toast(UploadService.Detail != null && UploadService.Detail.StartsWith("too-big", StringComparison.Ordinal)
                    ? "DUPLOAD_TOO_BIG" : "DUPLOAD_FAIL", "warn");
            else Toast("DUPLOAD_NONE", "warn");
        }

        /// <summary>
        /// 0.6.0：个人页改昵称。保存成功给一句实话说清两件事 —— 本机立刻生效、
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
            else if (err == "len") Toast("NICK_BAD", "warn");
            else Toast("NICK_IO", "error");     // "error" 才对得上 .bph-toast-err（前端认的是这个字面量）
            Bump();
        }

        private void Vote(CatalogService svc, string bpId, string kind)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            if (svc.TryVote(bpId, kind))
            {
                Toast(kind == "likes" ? "VOTE_LIKE_DONE" : "VOTE_USE_DONE", "ok");
                Bump();
            }
            else Toast("VOTE_DUP", "warn");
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

        /// <summary>
        /// 上传视图（0.5.5 需求 4）：市辖区面板那颗按钮只负责把人带到这里。
        /// 没有选中市辖区时不给开：表单填了也采集不了，直接一句实话顶回去。
        /// </summary>
        private void OpenUpload()
        {
            if (UploadService.ReadyDistrict == Unity.Entities.Entity.Null)
            {
                Toast("DUPLOAD_NONE", "warn");
                return;
            }
            m_View = "upload";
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

            CatalogService svc = CatalogService.Instance;
            int seq = (svc == null ? 0 : svc.Seq) * 4 + (Visible ? 2 : 0);
            int opacity = (int)Math.Round(BlueprintHubSetting.s_PanelOpacity * 100f);
            seq += opacity;

            // 只有 toast 在倒计时这一种情况会「seq 没变但内容变了」：用 toastId 参与哈希
            if (m_ToastUntil > 0f && UnityEngine.Time.unscaledTime > m_ToastUntil)
            {
                m_ToastUntil = 0f;
                m_ToastSlug = string.Empty;
                m_CacheSeq = -1;
            }

            if (seq == m_CacheSeq && Visible == m_CacheVisible && opacity == m_CacheOpacity && m_CacheJson.Length > 0)
                return m_CacheJson;

            m_CacheSeq = seq;
            m_CacheVisible = Visible;
            m_CacheOpacity = opacity;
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

            bool toastLive = m_ToastUntil > 0f && UnityEngine.Time.unscaledTime <= m_ToastUntil;
            if (toastLive)
            {
                w.BeginObj("toast");
                w.Num("id", m_ToastId);
                w.Str("slug", m_ToastSlug);
                w.Str("kind", m_ToastKind);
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
            BrowseKit.Result res = svc.Last ?? new BrowseKit.Result();
            string status = svc.Status ?? "loading";
            // 查询条件把「已就绪但这一屏没结果」和「库里真没东西」分开：前者要显示清空筛选的引导
            if (status == "ready" && res.Slice.Count == 0) status = "noresult";
            w.Str("status", status);
            w.Str("statusSlug", string.IsNullOrEmpty(svc.StatusSlug) ? SlugForStatus(status) : svc.StatusSlug);
            w.Str("statusDetail", svc.StatusDetail ?? string.Empty);
            w.Bool("truncated", svc.Truncated);
            // 一页几张由**索引**说了算（需求 6 改成 20 之后，线上没重新生成 index 时仍然是 15）：
            // 封顶张数与分页条都得用同一个生效值，不然「共 N 张」和实际页码会互相打脸。
            int pageSize = EffectivePageSize(svc);
            w.Num("maxItems", BrowseKit.MAX_ALL_PAGES * pageSize);
            // 那句换算提示的两个数：1u 的边长（米）与 1 地图区块等于多少 u。数字由常量算，不写死。
            w.Str("cellM", CatalogKit.CELL_EDGE_M.ToString("0.#", CultureInfo.InvariantCulture));
            w.Str("tileU", BrowseKit.TileUValue());

            // ---- 账号（需求 4：顶栏那颗按钮 = 模组个人页的入口）----
            // 只读官方登录态：登录了就显示头像，没登录就显示「登录」；本模组不存任何凭据。
            // authorId = 本机作者键（IdentityKit 在 OnCreate 里算过一次并缓存，这里只是读字段）：
            // 个人页用它挑出「我发布的」，它不是 SteamID 也不是账号名，进公开仓库的是同一串（需求 1 的口径）。
            w.BeginObj("account");
            w.Bool("loggedIn", AccountKit.LoggedIn);
            w.Str("avatar", AccountKit.AvatarUrl ?? string.Empty);
            w.Str("author", UploadService.AuthorName());
            w.Str("authorId", string.IsNullOrEmpty(svc.PlayerKey) ? string.Empty : svc.PlayerKey);
            w.End();

            // ---- 挂钩情况：市辖区面板那颗按钮没挂上时，主面板要留一条能走通的路（不死路）----
            w.BeginObj("hooks");
            w.Bool("districtSection", m_HasDistrictSection && m_JsHookOk);
            w.End();

            // ---- 上传流水线的当前状态（详情页/草稿箱都读这一块）----
            w.BeginObj("upload");
            w.Str("phase", UploadService.PhaseName);
            w.Str("detail", UploadService.Detail ?? string.Empty);
            w.Str("path", UploadService.DraftPath ?? string.Empty);
            w.Str("bpId", UploadService.BpId ?? string.Empty);
            w.Str("name", UploadService.DraftName ?? string.Empty);
            w.Str("cover", UploadService.CoverUrl ?? string.Empty);
            w.Num("missing", UploadService.MissingCount);
            w.Num("bytes", UploadService.TotalBytes);
            w.End();

            // ---- 左栏：类型（需求 8：最上面是「全部」，其下 7 类；需求 9：选中项的定义显示在列表下方）----
            // 词条 slug 由 id 推，句子留给词典 —— 本文件不出现任何玩家可见句子。
            w.BeginArr("categories");
            IReadOnlyList<ListItem> all = svc.Items;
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
            w.BeginObj("menu");
            w.Str("search", svc.Query.Search ?? string.Empty);
            w.Str("area", svc.Query.Area);
            w.Str("areaSlug", "AREA_" + svc.Query.Area);
            w.BeginArr("areas");
            WriteOption(w, "all");
            WriteOption(w, "small");
            WriteOption(w, "medium");
            WriteOption(w, "large");
            w.End();
            w.Str("sort", svc.Query.Sort);
            w.Str("sortSlug", "SORT_" + svc.Query.Sort);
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
        /// 上传视图那一段 JSON（0.5.5 需求 4）。区名 / 面积 / 轮廓都来自 DistrictUploadSection 的缓存，
        /// 这里只做搬运；相位与草稿路径来自 UploadService，登录态来自 AccountKit。
        /// 句子一个不写：前端按 slug 取词。
        /// </summary>
        private void WriteUpload(JsonWriter w)
        {
            w.BeginObj("uploadview");
            string name = string.Empty, ring = string.Empty, phase = string.Empty, detail = string.Empty;
            string path = string.Empty, bpId = string.Empty, missing = "0", bytes = "0", loggedIn = "0";
            long areaU = 0L;
            try
            {
                name = DistrictUploadSection.ReadyName ?? string.Empty;
                ring = DistrictUploadSection.ReadyRingPts ?? string.Empty;
                areaU = DistrictUploadSection.ReadyAreaU;
                phase = UploadService.PhaseName ?? string.Empty;
                detail = UploadService.Detail ?? string.Empty;
                path = UploadService.DraftPath ?? string.Empty;
                bpId = UploadService.BpId ?? string.Empty;
                missing = UploadService.MissingCount.ToString(CultureInfo.InvariantCulture);
                bytes = UploadService.TotalBytes.ToString(CultureInfo.InvariantCulture);
                loggedIn = Platform.AccountKit.LoggedIn ? "1" : "0";
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("uploadview: " + ex.GetType().Name);
            }
            w.Str("districtName", name);
            w.Str("ring", ring);
            w.Num("areaU", areaU);
            w.Str("tiles", areaU > 0L
                ? BrowseKit.TilesValue((long)Math.Round(areaU * CatalogKit.U_AREA_M2), CatalogKit.TILE_AREA_M2)
                : string.Empty);
            w.Str("phase", phase);
            w.Str("detail", detail);
            w.Str("draftPath", path);
            w.Str("bpId", bpId);
            w.Str("missing", missing);
            w.Str("bytes", bytes);
            w.Str("loggedIn", loggedIn);
            w.End();
        }

        /// <summary>个人页：草稿箱（本机目录）+ 我发布的（目录里作者键等于本机键的那些）。</summary>
        private void WriteProfile(JsonWriter w, CatalogService svc, DateTime now)
        {
            w.BeginObj("profile");
            w.Bool("open", m_View == "profile");

            System.Collections.Generic.List<ProfileService.Row> rows = ProfileService.Rows;
            w.Num("draftsBytes", ProfileService.TotalBytes);
            w.Num("draftKeep", UploadService.KEEP_DRAFTS);   // 那句「最多留 N 张」要的是草稿箱上限，不是目录封顶
            // 0.6.0：昵称的三态 —— 本机这份、工坊上那份、以及还有没有待发布的改动
            w.Str("nick", UploadService.AuthorName());
            w.Str("serverName", Workshop.ProfileService.ServerName);
            w.Bool("serverKnown", Workshop.ProfileService.ServerKnown);
            w.Bool("nickPending", UploadService.NicknamePending());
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
                case "all": case "small": case "medium": case "large": return "AREA_" + id;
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
                case "error": return "ERR_TITLE";
                case "noresult": return "NORESULT_TITLE";
                case "loading": return "STATUS_LOADING";
                default: return string.Empty;
            }
        }

        private static void WriteItem(JsonWriter w, ListItem it, CatalogService svc, DateTime now)
        {
            bool liked = svc.VoteBook.Has(it.Id, "likes", svc.PlayerKey);
            bool used = svc.VoteBook.Has(it.Id, "downloads", svc.PlayerKey);
            long likes = it.Likes + (liked ? 1 : 0);
            long downloads = it.Downloads + (used ? 1 : 0);

            string unit; int n;
            bool hasAgo = BrowseKit.AgoParts(it.UpdatedAt, now, out unit, out n);

            w.BeginObj();
            w.Str("id", it.Id);
            w.Str("name", it.Name);
            w.Str("author", it.AuthorName ?? string.Empty);      // 空 = 前端显示 ANONYMOUS
            w.Str("authorId", it.AuthorId);
            w.Str("cover", it.CoverUrl ?? string.Empty);
            w.Num("likes", likes);
            w.Num("downloads", downloads);
            w.Bool("liked", liked);
            w.Bool("used", used);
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
