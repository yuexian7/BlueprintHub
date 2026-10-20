using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 浏览态的持有者：index.json → catalog/all 分页 → 本地筛选/排序/分页 → 给 UI 系统一份可推送的快照。
    /// 线程模型（Playbook §3.5 与硬规则 16）：
    ///  · 网络全在 ThreadPool；结果写进字段后只 bump <see cref="Seq"/>（volatile），
    ///    **绝不从后台线程碰绑定**（GetterValueBinding 由 UISystemBase.OnUpdate 在主线程拉，见 FACT）。
    ///  · 同一个刷新请求只允许在飞一次（Interlocked），换分类/翻页重复点不会堆请求。
    /// </summary>
    public sealed class CatalogService
    {
        public static CatalogService Instance { get; private set; }

        /// <summary>任何一次可见状态变化都 +1：UI 的 getter 靠它判断要不要重出 JSON。</summary>
        /// <remarks>
        /// 0.5.0 需求 8：改 volatile 字段。这个值由后台线程写、主线程每帧读（0.4.0 的注释已经写了「volatile」
        /// 但代码其实是普通自动属性 —— 注释与实现不符比缺优化更糟）。不加屏障的现实代价不是读到老 seq
        /// 而是「UI 以为没变化、封面下载完了却不重画」这类只在玩家机器上复现的哑 bug。
        /// </remarks>
        private volatile int _seq;
        public int Seq { get { return _seq; } }

        // ---- 跨线程状态字段（v0.10.0 审查 C4）----
        //
        // 这一组字段是「后台线程写、主线程每帧读」的，0.4.0~0.9.0 一直是普通自动属性 ——
        // 与 <see cref="_seq"/> 当初同一个病：注释写着有屏障、代码里其实没有。
        // 现实后果只有「显示层旧值一帧」，不改也炸不了，但它是**无同步的跨线程共享**，
        // 排查问题时会多出一种没法复现的噪声，所以按 _seq 的口径统一处理。
        //
        // 三件的写法定死在这里（写序 = slug/detail → status；读序 = status → slug/detail）：
        // volatile 写是 release、volatile 读是 acquire，于是**先读到新 Status 的人一定读得到配套的 slug 与 detail**。
        // 单看每一条都是旧的、成组看不会自相矛盾（例如「status=error 而 statusSlug 还是上一屏那句」）。
        // 改这段的人只要破坏这个读写顺序，成组一致性就没了 —— 别把 Status 的写挪到最前面。

        private volatile string _status;
        private volatile string _statusSlug;
        private volatile string _statusDetail;
        private volatile bool _busy;
        private volatile BrowseKit.Meta _meta;
        private volatile BrowseKit.Result _last;
        private volatile bool _truncated;

        public string Status { get { return _status; } }        // loading | ready | empty | error
        /// <summary>面板词条 slug（句子由游戏本地化词典出，见 Locale.BuildPanelMap）。</summary>
        public string StatusSlug { get { return _statusSlug; } }
        /// <summary>排障用的一行技术信息：不带语气词，只写「哪个镜像、什么码、什么异常」，任何语言都读得懂。</summary>
        public string StatusDetail { get { return _statusDetail; } }
        public bool Busy { get { return _busy; } }

        public BrowseKit.Meta Meta { get { return _meta; } }
        public List<ListItem> Items { get { lock (s_gate) return _allItems; } }
        /// <summary>当前查询条件（struct：直接改字段，别走属性 —— C# 不允许改属性返回值的成员）。</summary>
        public BrowseKit.Query Query;
        /// <summary>这一屏的筛选/排序/分页结果：**只在主线程算**（见 <see cref="PumpRecompute"/>），所以这里没有竞争。</summary>
        public BrowseKit.Result Last { get { return _last; } }
        public bool Truncated { get { return _truncated; } }        // 条目超过 MaxItems：如实告诉玩家看到的是前 N 张

        public ApplyLedger Applies { get; private set; }

        private static readonly object s_gate = new object();
        private List<ListItem> _allItems = new List<ListItem>();
        private int _inFlight;
        private int _recomputePending;                  // v0.10.0 审查 C4：后台交了数据，重算欠在主线程
        private int _reloadToken;                         // 取消上一批请求（换分类时旧页不许覆盖新页）
        private bool _loadedOnce;                         // 至少成功走完一次 index+分页（含「库里真没东西」）
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();   // 卸载/退出时掐掉在飞请求
        private readonly HashSet<string> _coverFailed = new HashSet<string>(StringComparer.Ordinal);
        private DateTime _lastAttemptUtc = DateTime.MinValue;

        private const string STATUS_LOADING = "loading";
        private const string STATUS_READY = "ready";
        private const string STATUS_EMPTY = "empty";
        private const string STATUS_ERROR = "error";

        private CatalogService()
        {
            Query = new BrowseKit.Query
            {
                Categories = new string[0],
                Search = "",
                Area = "all",
                Sort = CatalogKit.DefaultSort,
                Page = 1
            };
            _last = new BrowseKit.Result();
            Applies = ApplyLedger.Load();
        }

        public static CatalogService Ensure()
        {
            CatalogService s = Instance;
            if (s == null) s = Instance = new CatalogService();
            return s;
        }

        private void Bump() { _seq = _seq + 1; }

        // ---------------- 刷新 ----------------

        /// <summary>拉 index.json + catalog/all 全量。force=false 时，已有数据且未到最小间隔就直接返回。</summary>
        public void Refresh(bool force)
        {
            // 0.5.0 需求 8：原来的条件里写着 Items.Count >= 0 —— 列表长度不可能为负，那一条恒真，
            // 等于「只要拉过一次，每次开面板都重新下 20 页目录 + 一整屏封面」。现在按「是否已经成功加载过」判：
            // 库里真的一张蓝图都没有（status=empty）也算加载过，不然空库反而变成每开一次面板就全量重跑一遍。
            if (!force && _loadedOnce &&
                (DateTime.UtcNow - _lastAttemptUtc).TotalSeconds < 20d) return;
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0) return;      // 已在飞
            int token = Interlocked.Increment(ref _reloadToken);

            if (_meta == null)
            {
                // 写序：slug / detail 先写，Status 最后写（理由见字段区那段 C4 的注释）
                _statusSlug = "STATUS_LOADING";
                _statusDetail = "catalog/index.json";
                _status = STATUS_LOADING;
            }
            _busy = true;
            Bump();
            Run(token);
        }

        private async void Run(int token)
        {
            try
            {
                await LoadAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("CatalogService.Run: " + ex.GetType().Name + " " + ex.Message);
                if (token == Volatile.Read(ref _reloadToken)) Fail("ERR_TITLE", ex.GetType().Name);
            }
            finally
            {
                if (token == Volatile.Read(ref _reloadToken)) { _busy = false; Bump(); }
                Volatile.Write(ref _inFlight, 0);
            }
        }

        private async Task LoadAsync(int token)
        {
            _lastAttemptUtc = DateTime.UtcNow;
            CancellationToken shut = _cts.Token;      // 卸载 / 退出游戏会 Cancel 它（需求 9：模组不在了之后不许还在写盘、还在报超时）
            // 首帧并发探三条镜像，谁快用谁（探路结果直接当 index 用掉，不多跑一次请求）
            string indexJson = await WorkshopClient.GetIndexTextAsync("catalog/index.json", shut)
                .ConfigureAwait(false);
            if (token != Volatile.Read(ref _reloadToken) || shut.IsCancellationRequested) return;
            if (string.IsNullOrEmpty(indexJson))
            {
                Fail("ERR_TITLE", WorkshopClient.MirrorList() + " → no response");
                return;
            }
            string err;
            BrowseKit.Meta meta = BrowseKit.ParseMeta(indexJson, out err);
            if (meta == null)
            {
                Fail("ERR_TITLE", "index.json: " + err);
                return;
            }
            _meta = meta;
            if (meta.Mirrors.Count > 0) WorkshopClient.ApplyMirrors(meta.Mirrors);

            // 逐页拉全量（第 1 页到手就先让面板出东西，剩下的页在后台补）
            List<ListItem> acc = new List<ListItem>();
            int pages = Math.Max(1, meta.AllPages);
            for (int p = 1; p <= pages && p <= BrowseKit.MAX_ALL_PAGES; p++)
            {
                if (token != Volatile.Read(ref _reloadToken)) return;
                string text = await WorkshopClient
                    .GetTextAsync("catalog/all/p" + p.ToString(CultureInfo.InvariantCulture) + ".json",
                        shut).ConfigureAwait(false);
                if (token != Volatile.Read(ref _reloadToken) || shut.IsCancellationRequested) return;
                if (string.IsNullOrEmpty(text))
                {
                    if (p == 1)
                    {
                        // 一页都没有：两种可能 —— 库里真没蓝图（CI 会删空目录），或镜像/网络坏了。
                        // 用 index.json 的 total 判定（categories 里有 pages 汇总），不猜。
                        if (TotalPagesInIndex(meta) == 0) Set(STATUS_EMPTY, "EMPTY_TITLE", acc);
                        else Fail("ERR_TITLE", "index says pages>0 but catalog/all/p1.json is empty");
                        return;
                    }
                    break;                                              // 后面的页缺就当截断
                }
                JsonValue root = BrowseKit.ParsePageRoot(text);
                if (root == null) { Fail("ERR_TITLE", "catalog/all/p" + p + ".json: bad json"); return; }
                foreach (JsonValue it in root.Arr("items").A()) acc.Add(BrowseKit.ParseItem(it));
                pages = Math.Max(pages, BrowseKit.PageCountOf(root, meta.PageSize));
                if (p == 1) Set(STATUS_READY, "", acc);                  // 首屏先渲染
            }
            if (token != Volatile.Read(ref _reloadToken)) return;
            _truncated = pages > BrowseKit.MAX_ALL_PAGES;

            // v0.13.0 需求 10：把「我上传到 Worker 的那些」并进同一份目录。
            // 为什么要并进来而不是另开一屏：作者要的是「能测上传和下载」—— 传完在首页看得见、
            // 点进去能下载、下载完能套用，这条链只能走**同一套卡片与详情页**。
            // 去重按 bpId：同一张既在仓库又在 Worker（作者搬运过）时，以仓库那一份为准（它带封面与统计）。
            if (Workshop.WorkshopWrite.Enabled)
            {
                try
                {
                    List<ListItem> mine = Workshop.WorkshopWrite.ListMine();
                    for (int i = 0; i < mine.Count; i++)
                    {
                        ListItem one = mine[i];
                        if (one == null || string.IsNullOrEmpty(one.Id)) continue;
                        bool dup = false;
                        for (int k = 0; k < acc.Count; k++)
                            if (acc[k] != null && acc[k].Id == one.Id) { dup = true; break; }
                        if (!dup) acc.Insert(0, one);        // 自己刚传的排最前
                    }
                }
                catch (Exception ex) { BlueprintHubMod.log.Warn("worker list merge: " + ex.GetType().Name); }
            }

            Set(acc.Count == 0 ? STATUS_EMPTY : STATUS_READY, "EMPTY_TITLE", acc);
        }

        private static int TotalPagesInIndex(BrowseKit.Meta meta)
        {
            int sum = 0;
            for (int i = 0; i < meta.Categories.Count; i++) sum += meta.Categories[i].Pages;
            return sum;
        }

        private void Set(string status, string slug, List<ListItem> items)
        {
            lock (s_gate) _allItems = items;
            // 写序见字段区：slug / detail 先写，Status 最后写（成组一致，读侧先看 Status 就一定看得到配套的两句）
            _statusSlug = status == STATUS_EMPTY ? "EMPTY_TITLE" : (slug ?? string.Empty);
            if (status != STATUS_EMPTY) _statusDetail = string.Empty;
            _status = status;
            if (status == STATUS_READY || status == STATUS_EMPTY) _loadedOnce = true;   // 只有真失败才允许下次开面板立刻重试
            // v0.10.0 审查 C4：这条 Set 是**后台线程**在跑的（LoadAsync 里 ConfigureAwait(false)）。
            // 原先它直接调 Recompute()，而 Recompute 读的是主线程写的 Query（struct，逐字段撕裂读有可能）
            // 并且会发封面请求 —— 跨线程调算法不是不能做，是没必要冒险。
            // 现在后台只交数据 + 记一个「欠一次重算」，算这件事交回主线程的 PumpRecompute。
            System.Threading.Interlocked.Exchange(ref _recomputePending, 1);
            Bump();
        }

        /// <summary>
        /// 主线程泵一次：后台交来新数据（<see cref="Set"/>）之后把这一屏的筛选/排序/分页结果算出来。
        /// 由 <c>BlueprintHubUISystem.GetState()</c> 在**算 seq 之前**调用 —— 顺序很重要：
        /// 反过来就会有一帧「Status 已经是 ready、卡片还是上一页」。
        /// 没有欠账时它只做一次整数比较就返回（这条 getter 每帧跑，性能红线）。
        /// </summary>
        public void PumpRecompute()
        {
            if (System.Threading.Interlocked.Exchange(ref _recomputePending, 0) == 0) return;
            Recompute();
        }

        private void Fail(string slug, string detail)
        {
            _statusSlug = slug ?? "ERR_TITLE";
            _statusDetail = detail ?? string.Empty;
            _status = STATUS_ERROR;
            Bump();
        }

        // ---------------- 查询条件（全部由前端 trigger 驱动）----------------

        /// <summary>
        /// v0.13.0 需求 1：左栏类型改成**多选**（点已选中的那颗 = 取消它）。
        /// <paramref name="id"/> = "all" 或空串时**清空整个选择**（「全部」永远是单选语义：它不属于集合）。
        /// 这个函数只改集合本身，别处一律读 <see cref="IsCategorySelected"/> / <see cref="SelectedCategories"/> ——
        /// 判据只允许一处（硬规则 12），否则「界面选中态」与「筛选结果」迟早各说各话。
        /// </summary>
        public void SetCategory(string id)
        {
            if (string.IsNullOrEmpty(id) || id == "all") { Query.Categories = new string[0]; }
            else if (!CatalogKit.IsKnownCategory(id)) return;
            else
            {
                var list = new System.Collections.Generic.List<string>(Query.Categories ?? new string[0]);
                int at = list.IndexOf(id);
                if (at >= 0) list.RemoveAt(at);          // 再点一次 = 取消（作者要的多选就是这个手感）
                else list.Add(id);
                Query.Categories = list.ToArray();
            }
            Query.Page = 1;
            Bump();
            Recompute();
        }

        /// <summary>这一类型现在选中没有（左栏画选中态用）。「全部」= 集合为空。</summary>
        public bool IsCategorySelected(string id)
        {
            if (string.IsNullOrEmpty(id) || id == "all") return Query.Categories == null || Query.Categories.Length == 0;
            string[] cats = Query.Categories;
            if (cats == null) return false;
            for (int i = 0; i < cats.Length; i++) if (cats[i] == id) return true;
            return false;
        }

        public string[] SelectedCategories { get { return Query.Categories ?? new string[0]; } }

        public void SetSearch(string text)
        {
            text = text ?? string.Empty;
            if (Query.Search == text) return;
            Query.Search = text;
            Query.Page = 1;
            Bump();
            Recompute();
        }

        public void SetArea(string id)
        {
            if (string.IsNullOrEmpty(id)) id = "all";
            Query.Area = id;
            Query.Page = 1;
            Bump();
            Recompute();
        }

        public void SetSort(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            bool known = false;
            for (int i = 0; i < CatalogKit.SortIds.Length; i++) if (CatalogKit.SortIds[i] == id) known = true;
            if (!known) return;
            Query.Sort = id;
            Query.Page = 1;
            Bump();
            Recompute();
        }

        public void SetPage(int page)
        {
            if (page < 1) page = 1;
            if (Query.Page == page) return;
            Query.Page = page;
            Bump();
            Recompute();
        }

        private void Recompute()
        {
            // 一页几张由**索引**说了算（见 BrowseKit.Query.PageSize 的注释）：这里每次重算都带上当前 meta 的值
            BrowseKit.Query q = Query;
            q.PageSize = Meta != null && Meta.PageSize > 0 ? Meta.PageSize : CatalogKit.PAGE_SIZE;
            BrowseKit.Result r = BrowseKit.Run(Items, q);
            _last = r;
            EnsureCovers(r.Slice);
            Bump();
        }

        // ---------------- 套用计数（0.8.0 需求 4：点赞整条撤掉，只剩这一个数）----------------
        //
        // 界面上那个数是 **套用次数**：谁真的把这张蓝图落到自己城市里，才算一次。
        // 它由两份相加（<see cref="BlueprintHubUISystem.WriteItem"/>）：
        //  · 工坊 `stats/<作者键>/<蓝图>.json` 里那份（跨玩家、可再被别人的套用增加）——
        //    写它需要一条能写公共仓库的通道，而客户端**没有**也不该有（作者 0.3.x 定死的纪律），
        //    所以现下这份只随作者的搬运更新；
        //  · 本机这份账本（<see cref="ApplyLedger"/>）：这台机器套过几次就记几次，不给玩家任何「点一下 +1」的按钮。
        // 等中转写服务真的接上，本机这份就该停止相加（同一处改一行），不会两边各说各话。

        /// <summary>套用成功之后记一次（跟着事务成功走，不是跟着按钮点击走）。</summary>
        public void RecordApply(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            Applies.Add(bpId);
            Applies.SaveAsync();
            Bump();
        }

        /// <summary>
        /// 从内存目录里摘掉一张蓝图（v0.11.0 需求 1：服务端确认「我发布的」那一条删掉了）。
        /// 只动内存与缓存，不重发请求 —— 服务端那边删的是仓库文件，下一次刷新目录自然就没有了；
        /// 这里删是为了**别留一张点不开的卡**（玩家刚按了删除，卡片还在原地就是假话）。
        /// </summary>
        public void DropItem(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            bool changed;
            lock (s_gate) changed = _allItems.RemoveAll(it => it != null && it.Id == bpId) > 0;
            if (!changed) return;
            Recompute();
        }

        /// <summary>这台机器套过这张蓝图几次（界面把这份与工坊那份相加显示）。</summary>
        public int LocalApplies(string bpId)
        {
            return Applies == null ? 0 : Applies.Of(bpId);
        }

        /// <summary>退出 / 卸载：两份本机账本都落盘（套用账本 + 已下载清单）。</summary>
        public static void FlushLedgers()
        {
            CatalogService s = Instance;
            if (s != null && s.Applies != null) s.Applies.SaveIfDirty();
            LibraryService.Save();
        }

        public string PlayerKey { get; set; }       // 由 Mod 注入（本机稳定身份的哈希；拿不到时用持久化随机 id）

        // ---------------- 封面 ----------------

        /// <summary>
        /// 封面是仓库里的 SVG，Cohtml 不能直接吃 http 地址 —— 下载到临时目录再走 coui:// 虚拟主机
        /// （Road Builder 的 thumbnails 就是这个办法）。文件名带内容哈希：同一张蓝图更新封面后 URL 变，
        /// 不会吃到视图的图片缓存。
        /// </summary>
        /// <summary>
        /// 把一组卡片需要的封面排队取回来（已在内存里有 CoverUrl 的跳过）。
        /// 0.8.0 需求 6：<b>公开</b>这一条是因为「已下载的蓝图」那一页也要封面，
        /// 而它读的是本机 library.json 里那份快照，不在 <see cref="Items"/> 里 —— 两条列表共用一个取图的路，
        /// 才有「换语言、换页、换一屏都不会出现某页图片永远不加载」的保证。
        /// </summary>
        public void EnsureCovers(List<ListItem> slice)
        {
            if (slice == null || slice.Count == 0) return;
            for (int i = 0; i < slice.Count; i++)
            {
                ListItem it = slice[i];
                if (it == null || string.IsNullOrEmpty(it.CoverRepoPath)) continue;
                if (!string.IsNullOrEmpty(it.CoverUrl)) continue;
                // 黑名单会被多个封面的续集同时碰（后台线程池），HashSet 不是线程安全的：统一进锁。
                // 一次面板刷新最多几十次查找，锁的开销相对一次网络请求可以忽略。
                bool blocked;
                lock (_coverFailed)
                {
                    if (_coverFailed.Count > 200) _coverFailed.Clear();   // 只当短期黑名单，别无限长
                    blocked = _coverFailed.Contains(it.CoverRepoPath);
                }
                if (blocked) continue;
                EnsureCoverAsync(it, it.CoverRepoPath);
            }
        }

        private async void EnsureCoverAsync(ListItem it, string repoPath)
        {
            try
            {
                byte[] raw = await WorkshopClient.GetBytesAsync(repoPath, _cts.Token)
                    .ConfigureAwait(false);
                if (_cts.IsCancellationRequested) return;         // 模组已经卸载：这张封面没人要了，别再往临时目录写
                if (raw == null || raw.Length == 0 || raw.Length > 512 * 1024)
                {
                    if (raw != null && raw.Length > 512 * 1024) BlueprintHubMod.log.Warn("封面过大，跳过 " + repoPath);
                    else lock (_coverFailed) _coverFailed.Add(repoPath);
                    return;
                }
                string hash = WorkshopClient.ShortHashOf(raw);
                string ext = ExtensionOf(repoPath);
                string file = SafeName(it.Id) + "-" + hash + ext;
                string target = Path.Combine(LocalLibrary.TempDir, file);
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(LocalLibrary.TempDir);
                    File.WriteAllBytes(target, raw);
                }
                it.CoverUrl = "coui://" + LocalLibrary.CoverHost + "/" + file;
                Bump();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (_coverFailed) _coverFailed.Add(repoPath);
                BlueprintHubMod.log.Warn("cover " + repoPath + ": " + ex.GetType().Name);
            }
        }

        /// <summary>
        /// 模组卸载 / 退出游戏（需求 9）：作废世代号 + 掐掉在飞的请求。
        /// 之后所有续集都因为 token 取消而直接返回，不会有人在我们已经消失之后继续写 _allItems、
        /// 往临时目录落文件或往日志里刷「超时 镜像#2」。
        /// </summary>
        public void CancelAll()
        {
            Interlocked.Increment(ref _reloadToken);
            try { _cts.Cancel(); } catch (Exception) { }
            Interlocked.Exchange(ref _inFlight, 0);
            _busy = false;
        }

        private static string ExtensionOf(string path)
        {
            string e = Path.GetExtension(path ?? "");
            if (string.IsNullOrEmpty(e)) return ".svg";
            e = e.ToLowerInvariant();
            return e == ".svg" || e == ".png" || e == ".jpg" || e == ".jpeg" ? e : ".svg";
        }

        private static string SafeName(string s)
        {
            StringBuilder sb = new StringBuilder(s == null ? 4 : s.Length);
            for (int i = 0; i < (s == null ? 0 : s.Length); i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            }
            return sb.Length == 0 ? "cover" : sb.ToString();
        }

        // ---------------- 给 UI 系统的读取口 ----------------

        public int PageCount { get { BrowseKit.Result r = Last; return r == null ? 0 : r.Pages; } }
        public int Page { get { BrowseKit.Result r = Last; return r == null ? 1 : r.Page; } }
        public int Total { get { BrowseKit.Result r = Last; return r == null ? 0 : r.Total; } }
    }

    /// <summary>
    /// 本机套用账本：state/applies.json（蓝图 ID → 这台机器套过几次）。
    ///
    /// 0.8.0 需求 4 把它从「投票账本」换掉的两条理由：
    ///  · 点赞这条交互整个取消了 —— 客户端没有能写公共仓库的通道，别人看不见你点的赞，
    ///    一个只有自己看得见的按钮就是假按钮（他还点名：不要任何「点一下 +1」的前端交互）；
    ///  · 套用是**真事件**：只有落进存档那一次才记，所以这里存的是次数而不是「点过没有」的布尔。
    ///
    /// 这份账本只在**本机**，不进存档、不外发（不采集任何账号信息，也没有玩家身份）。
    /// </summary>
    public sealed class ApplyLedger
    {
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.Ordinal);
        private bool _dirty;

        public static ApplyLedger Load()
        {
            ApplyLedger v = new ApplyLedger();
            try
            {
                string text = LocalLibrary.ReadText(LocalLibrary.AppliesFile);
                if (string.IsNullOrEmpty(text)) return v;
                JsonValue root;
                string err;
                if (!Json.TryParse(text, out root, out err)) return v;
                foreach (JsonValue e in root.Arr("a").A())
                {
                    if (e == null || !e.IsArray || e.Count < 2) continue;
                    string id = e.At(0).S(string.Empty);
                    int n = e.At(1).I(0);
                    if (id.Length == 0 || n <= 0 || n > 100000) continue;
                    v._counts[CatalogKit.LedgerKey(id)] = n;
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("applies load: " + ex.GetType().Name); }
            return v;
        }

        public int Of(string bpId)
        {
            int n;
            lock (_counts) return _counts.TryGetValue(CatalogKit.LedgerKey(bpId), out n) ? n : 0;
        }

        public void Add(string bpId)
        {
            string k = CatalogKit.LedgerKey(bpId);
            lock (_counts)
            {
                int n;
                _counts.TryGetValue(k, out n);
                _counts[k] = n + 1;
                _dirty = true;
            }
        }

        public int Count { get { lock (_counts) return _counts.Count; } }

        public void SaveIfDirty()
        {
            if (!_dirty) return;
            _dirty = false;
            try
            {
                LocalLibrary.EnsureDirs();
                JsonWriter w = new JsonWriter();
                w.BeginObj();
                w.Num("schemaVersion", 1);
                w.BeginArr("a");
                lock (_counts)
                {
                    foreach (KeyValuePair<string, int> kv in _counts)
                    {
                        w.BeginArr();
                        w.Str(kv.Key);
                        w.Num(kv.Value);
                        w.End();
                    }
                }
                w.End();
                w.End();
                LocalLibrary.WriteText(LocalLibrary.AppliesFile, w.Finish());
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("applies save: " + ex.GetType().Name); }
        }

        public void SaveAsync()
        {
            try { ThreadPool.QueueUserWorkItem(_ => SaveIfDirty()); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("applies queue: " + ex.GetType().Name); }
        }
    }
}
