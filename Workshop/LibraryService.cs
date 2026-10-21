using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 「已下载的蓝图」本机库（0.8.0 需求 6 + 需求 11）。
    ///
    /// 为什么要有这一层：下载与套用是两件事。玩家点了下载，东西就落到
    /// <c>ModsData/BlueprintHub/content/&lt;bpId&gt;/</c>（meta.json + 五个分节 + 封面），
    /// 之后**不再需要网络**也能再套一次 —— 工坊三镜像任何一条挂了，已下载的东西都还能用。
    /// 首页左栏那颗「已下载的蓝图」读的就是这一份，条目形状与目录卡片一致，
    /// 所以断网时那一页照样能筛、能排、能点进详情。
    ///
    /// 三条纪律：
    ///  · **只写自己算出来的路径**：bpId 过 <see cref="BlueprintId.IsValid"/>，分节文件名是 sha16 hex，
    ///    仓库相对路径里的 ".." 一律被 <see cref="LocalLibrary.SafeSegment"/> 吃掉（脏数据越界是本模组安全审查的第一条）；
    ///  · **一切扫盘/拷贝都在后台线程**（需求 8 的红线：主线程不碰 File IO），主线程只换列表引用；
    ///  · **可再生**：content/ 与 library.json 都是「工坊那一份的本机副本」，删了能重新下，
    ///    所以卸载模组时跟着模组数据一起清（见 BlueprintHubMod 的卸载口径），不留在玩家盘上发霉。
    /// </summary>
    public static class LibraryService
    {
        /// <summary>一次下载最多搬几个分节：五个是格式上限（terrain/nets/objects/zones/areas），多出来的当脏数据跳过。</summary>
        private const int MAX_SECTIONS = 8;

        /// <summary>本机库的条目上限：再多就不是「最近下载」而是一个库存管理系统了。</summary>
        public const int MAX_ROWS = 60;

        /// <summary>一张蓝图的 meta.json 字节上限：schema 把所有字符串都夹住了，一张蓝图的 meta 远小于这个数。</summary>
        private const long MAX_META_CHARS = 512L * 1024L;

        /// <summary>一行已下载蓝图。<see cref="Item"/> 是下载那一刻从 catalog 抄下来的卡片数据。</summary>
        public sealed class Row
        {
            public string BpId = string.Empty;
            public ListItem Item;               // 卡片显示要的那份快照（名字/作者/面积/分类/封面仓库路径）
            public string DownloadedAt = string.Empty;   // ISO8601 UTC
            public long Bytes;                  // content/&lt;bpId&gt;/ 的实际字节
            public int Sections;                // 到手几个分节（0 = 这张蓝图没内容，只有 meta）
            /// <summary>
            /// 这张蓝图在仓库里有封面文件。<b>封面不跟着下载</b>：它是显示用的轻资源，
            /// 由 <see cref="CatalogService.EnsureCovers"/> 按仓库路径现取并进那份可清理的临时缓存，
            /// 所以本机库存的是「套用得成的东西」（meta + 分节），不是一比一的镜像副本。
            /// </summary>
            public bool HasCover;
        }

        private static readonly object s_gate = new object();
        private static List<Row> s_rows = new List<Row>();

        /// <summary>
        /// v0.13.0 需求 9：本机库内容的**版本号**（任何一次增删都 +1）。
        ///
        /// 为什么必须有它：几处界面完全依赖「本机库这一份变没变」——
        /// 详情页那颗按钮在「下载」与「套用」之间切换（`LibraryService.Has`）、
        /// 本机库那一屏的卡片。而桥层那条 getter 是**带缓存**的（seq 没变就返回同一个字符串），
        /// 缓存判据里原先只有目录 seq、可见性、透明度…… **没有本机库这一份**。
        /// 于是「在详情页删掉已下载的那张」之后，界面仍写着「套用」，点下去必然失败。
        /// 加这一格是让「本机库变了」能被 getter 看见 —— 与 CatalogService.Seq 同一个用途。
        /// </summary>
        private static int s_rev;
        public static int Revision { get { return Volatile.Read(ref s_rev); } }
        private static void Touch() { Interlocked.Increment(ref s_rev); }
        private static int s_gen;
        private static CancellationTokenSource s_cts;

        /// <summary>
        /// v0.12.0 需求 1：**本轮会话里删掉的那些 bpId**。
        ///
        /// 只把 Remove 改成同步落盘还不够：删除之前可能已经有一条 <see cref="Load"/> 排在线程池上
        /// （PrepareLibrary 每次进「已下载」都排一条），它读的是**旧文件**，跑完就会把刚删的那一行
        /// 从内存里复活 —— 而且是永久复活，因为文件那时已经是新的了。
        /// 所以删除时记一笔墓碑，<see cref="Load"/> 落地前统一过滤掉。
        ///
        /// 为什么墓碑只在内存里、不写盘：它描述的是「这一次运行里被删掉的」，重启之后文件就是真值
        /// （文件里已经没有那一行了），没有必要多一份会过期的持久态。
        /// 为什么只增不清：一台机器的「已下载」里被删掉的条目数最多是它下载过的数量，一个字符串集合而已。
        /// </summary>
        private static readonly HashSet<string> s_removed = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>按下载时间从新到旧。</summary>
        public static List<Row> Rows { get { lock (s_gate) return s_rows; } }

        public static Row Find(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return null;
            List<Row> rows = Rows;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] != null && rows[i].BpId == bpId) return rows[i];
            return null;
        }

        public static bool Has(string bpId) { return Find(bpId) != null; }

        /// <summary>
        /// 切到「已下载的蓝图」那一页时调一次：重新读一遍本机账本。
        /// 读盘放后台（需求 8 的红线：主线程不扫盘），列表先到先画、回来再换 ——
        /// 所以这一页永远不会因为盘慢而卡住那一下点击。
        /// </summary>
        public static void RefreshFromDisk()
        {
            try { ThreadPool.QueueUserWorkItem(_ => { Load(); Systems.UI.BlueprintHubUISystem.BumpIfAny(); }); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("library refresh: " + ex.GetType().Name); }
        }

        // ---------------- 读盘 / 写盘 ----------------

        /// <summary>模组装载时读一次（之后一律用内存列表；写盘走后台）。</summary>
        public static void Load()
        {
            List<Row> rows = new List<Row>();
            try
            {
                string text = LocalLibrary.ReadText(LocalLibrary.LibraryFile);
                if (!string.IsNullOrEmpty(text) && text.Length < 4L * 1024L * 1024L)
                {
                    JsonValue root;
                    string err;
                    if (Json.TryParse(text, out root, out err) && root.IsObject)
                    {
                        foreach (JsonValue e in root.Arr("items").A())
                        {
                            Row r = ParseRow(e);
                            if (r != null) rows.Add(r);
                        }
                    }
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("library load: " + ex.GetType().Name); }
            // v0.12.0 需求 1：把本轮已经删掉的条目滤掉 —— 这条 Load 可能是**删除之前**就排上队的那一条，
            // 它读到的文件还是旧的。不滤的话内存里那一行会复活，而且文件已是新的、再也不会被自然清掉。
            int wiped = 0;
            lock (s_gate)
            {
                if (s_removed.Count > 0)
                {
                    int before = rows.Count;
                    rows.RemoveAll(r => r == null || s_removed.Contains(r.BpId));
                    wiped = before - rows.Count;
                }
            }
            Sort(rows);
            lock (s_gate) s_rows = rows;
            Touch();     // 列表换了：让依赖「本机库有没有这张」的界面（详情页那颗按钮）跟着重算
            if (wiped > 0) BlueprintHubMod.log.Info("读盘时滤掉本轮已删除的 " + wiped + " 张（旧快照回放）");
            if (rows.Count > 0) BlueprintHubMod.log.Info("已下载的蓝图：" + rows.Count + " 张");
        }

        private static Row ParseRow(JsonValue e)
        {
            if (e == null || !e.IsObject) return null;
            string id = e.Str("bpId");
            if (!BlueprintId.IsValid(id)) return null;               // 脏 ID 不进内存，更不进路径
            Row r = new Row();
            r.BpId = id;
            r.DownloadedAt = e.Str("downloadedAt");
            r.Bytes = e.Long("bytes");
            r.Sections = e.Int("sections");
            ListItem it = new ListItem();
            it.Id = id;
            it.Name = e.Str("name");
            it.AuthorId = BlueprintId.AuthorOf(id);
            it.AuthorName = e.Str("authorName");
            it.Categories = e.StrArray("categories");
            it.AreaClass = e.Str("areaClass", "small");
            it.AreaM2 = e.Long("areaM2");
            it.U = e.Long("u");
            it.Tiles = e.Long("tiles");
            it.Downloads = e.Long("downloads");
            it.HotTotal = e.Long("downloads");
            it.HotWeekly = e.Long("downloads");
            it.UpdatedAt = e.Str("updatedAt");
            it.CreatedAt = e.Str("createdAt");
            it.Description = e.Str("desc");
            it.AssetCount = e.Int("assetCount");
            it.CoverRepoPath = e.Str("cover");
            r.HasCover = it.CoverRepoPath.Length > 0;
            r.Item = it;
            return r;
        }

        private static void Sort(List<Row> rows)
        {
            rows.Sort((a, b) => string.CompareOrdinal(
                (b == null ? "" : b.DownloadedAt) ?? "", (a == null ? "" : a.DownloadedAt) ?? ""));
        }

        public static void Save()
        {
            try
            {
                LocalLibrary.EnsureDirs();
                List<Row> snapshot;
                lock (s_gate) snapshot = new List<Row>(s_rows);
                JsonWriter w = new JsonWriter();
                w.BeginObj();
                w.Num("schemaVersion", 1);
                w.BeginArr("items");
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Row r = snapshot[i];
                    if (r == null || r.Item == null) continue;
                    ListItem it = r.Item;
                    w.BeginObj();
                    w.Str("bpId", r.BpId);
                    w.Str("downloadedAt", r.DownloadedAt);
                    w.Num("bytes", r.Bytes);
                    w.Num("sections", r.Sections);
                    w.Str("name", it.Name);
                    w.Str("authorName", it.AuthorName);
                    w.BeginArr("categories");
                    string[] cats = it.Categories ?? new string[0];
                    for (int c = 0; c < cats.Length; c++) w.Str(cats[c] ?? "");
                    w.End();
                    w.Str("areaClass", it.AreaClass);
                    w.Num("areaM2", it.AreaM2);
                    w.Num("u", it.U);
                    w.Num("tiles", it.Tiles);
                    w.Num("downloads", it.Downloads);
                    w.Str("updatedAt", it.UpdatedAt);
                    w.Str("createdAt", it.CreatedAt);
                    w.Str("desc", it.Description);
                    w.Num("assetCount", it.AssetCount);
                    w.Str("cover", it.CoverRepoPath);
                    w.End();
                }
                w.End();
                w.End();
                LocalLibrary.WriteText(LocalLibrary.LibraryFile, w.Finish());
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("library save: " + ex.GetType().Name); }
        }

        public static void SaveAsync()
        {
            try { ThreadPool.QueueUserWorkItem(_ => Save()); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("library queue: " + ex.GetType().Name); }
        }

        // ---------------- 下载 ----------------

        /// <summary>
        /// 把一张蓝图整份搬到本机库。已经在库里且分节齐的直接跳过（内容寻址 ⇒ 同一张蓝图不会变）。
        /// 结果通过 <see cref="BlueprintHubUISystem.BumpIfAny"/> 推给面板；<see cref="Last"/> 是这一次的结果。
        /// </summary>
        public static DownloadState Last = new DownloadState();

        /// <summary>
        /// v0.13.0：**取走一次下载结果**（取走即清）。返回空串 = 没有新结果。
        ///
        /// 为什么要有这一条：`Last` 写完就一直在那儿，界面若直接读它，重进详情页会把上一次的结果
        /// 再播一遍。取走的语义是「这条消息已经有人看过了」，与 `AnimatedSettings` 那类回执同一条口径。
        /// 谁调：桥层 getter（每帧一次，但没新结果时只是一次锁 + 一个字段比较）。
        /// </summary>
        public static string TakeResult(out string detail)
        {
            detail = string.Empty;
            lock (s_gate)
            {
                if (!s_resultPending) return string.Empty;
                s_resultPending = false;
                detail = Last == null ? string.Empty : (Last.Detail ?? string.Empty);
                return Last == null ? string.Empty : (Last.Phase ?? string.Empty);
            }
        }

        /// <summary>有待播的结果（<see cref="Set"/> 在 done/failed 时置真，取走后归假）。</summary>
        private static bool s_resultPending;

        public sealed class DownloadState
        {
            public string BpId = string.Empty;
            public bool Busy;
            public string Phase = "idle";       // idle | busy | done | failed
            public string Detail = string.Empty;  // 失败键：bad-id / no-meta / no-item / write / partial:N
            public long Bytes;
            public int Sections;
        }

        /// <summary>
        /// 发起下载。<paramref name="item"/> 用当前目录里那一条卡片（名字/封面/计数）——
        /// 本方法只认「已经在本机内存里的蓝图」：套用的前提是先能看见它，没有卡片就没有下载入口，
        /// 这条约束把「凭空造一个下载」的攻击面也一起关掉了（bpId 仍要过 IsValid）。
        /// </summary>
        public static void Download(string bpId, ListItem item)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId))
            {
                Set("idle", bpId, "bad-id");
                return;
            }
            if (item == null)
            {
                Set("failed", bpId, "no-item");
                return;
            }
            if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0) return;   // 一次只下一个
            Set("busy", bpId, string.Empty);

            CancellationTokenSource cts = new CancellationTokenSource();
            s_cts = cts;
            int gen = Interlocked.Increment(ref s_gen);
            try { ThreadPool.QueueUserWorkItem(_ => Run(gen, cts.Token, bpId, item)); }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref s_busy, 0);
                Set("failed", bpId, "queue:" + ex.GetType().Name);
            }
        }

        private static int s_busy;

        private static async void Run(int gen, CancellationToken token, string bpId, ListItem item)
        {
            string dir = LocalLibrary.ContentOf(bpId);
            long bytes = 0L;
            int sections = 0;
            string failKey = null;
            try
            {
                string metaText = await WorkshopClient.GetTextAsync(BlueprintId.MetaPath(bpId), token)
                    .ConfigureAwait(false);
                if (gen != Volatile.Read(ref s_gen)) return;
                if (string.IsNullOrEmpty(metaText) || metaText.Length > MAX_META_CHARS)
                {
                    failKey = "no-meta";
                }
                else
                {
                    JsonValue root;
                    string err;
                    if (!Json.TryParse(metaText, out root, out err) || !root.IsObject) failKey = "bad-meta";
                    else
                    {
                        LocalLibrary.EnsureDirs();
                        Directory.CreateDirectory(dir);
                        Directory.CreateDirectory(Path.Combine(dir, "blob"));
                        if (!LocalLibrary.WriteText(Path.Combine(dir, "meta.json"), metaText)) failKey = "write";

                        if (failKey == null)
                        {
                            JsonValue secs = root.Obj("sections");
                            for (int i = 0; i < BpcCodec.kSectionNames.Length && i < MAX_SECTIONS; i++)
                            {
                                if (token.IsCancellationRequested || gen != Volatile.Read(ref s_gen)) return;
                                JsonValue one = secs.Obj(BpcCodec.kSectionNames[i]);
                                long b = one.Long("bytes");
                                string sha = one.Str("sha16");
                                if (b <= 0L || string.IsNullOrEmpty(sha)) continue;      // 空节：没有这个文件是正常的
                                string src = await WorkshopClient.GetSectionAsync(sha, b, token).ConfigureAwait(false);
                                if (gen != Volatile.Read(ref s_gen)) return;
                                if (string.IsNullOrEmpty(src) || !File.Exists(src)) { failKey = "blob:" + BpcCodec.kSectionNames[i]; break; }
                                string dst = Path.Combine(dir, "blob", LocalLibrary.SafeSegment(sha) + ".bin");
                                try
                                {
                                    if (!File.Exists(dst) || new FileInfo(dst).Length != b)
                                    {
                                        if (File.Exists(dst)) File.Delete(dst);
                                        File.Copy(src, dst);
                                    }
                                    bytes += b;
                                    sections++;
                                }
                                catch (Exception ex)
                                {
                                    BlueprintHubMod.log.Warn("copy blob: " + ex.GetType().Name);
                                    failKey = "write";
                                    break;
                                }
                            }
                        }

                        // 封面**不**在本机库存一份：它是显示用的轻资源，由目录侧那条既有的
                        // 「按仓库路径取进临时缓存」的路负责（CatalogService.EnsureCovers），
                        // 所以已下载的蓝图在没有网络时可能只有占位图案 —— 能套用的东西（meta + 分节）才是这份库的职责。
                    }
                }
            }
            catch (OperationCanceledException) { Interlocked.Exchange(ref s_busy, 0); return; }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("download " + bpId + ": " + ex.GetType().Name);
                failKey = "capture:" + ex.GetType().Name;
            }

            if (gen != Volatile.Read(ref s_gen)) { Interlocked.Exchange(ref s_busy, 0); return; }

            if (failKey != null)
            {
                TryClean(dir);
                Set("failed", bpId, failKey);
            }
            else
            {
                ListItem snap = CloneItem(item);
                Row row = new Row
                {
                    BpId = bpId,
                    Item = snap,
                    DownloadedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    Bytes = bytes,
                    Sections = sections,
                    HasCover = !string.IsNullOrEmpty(snap.CoverRepoPath),
                };
                lock (s_gate)
                {
                    // v0.12.0 需求 1：重新下载同一张 = 玩家反悔了，墓碑必须撤销 ——
                    // 不撤的话这张蓝图会被 Load 永久滤掉，玩家下了却永远看不到它。
                    s_removed.Remove(bpId);
                    s_rows.RemoveAll(r => r == null || r.BpId == bpId);
                    s_rows.Insert(0, row);
                    while (s_rows.Count > MAX_ROWS)
                    {
                        Row drop = s_rows[s_rows.Count - 1];
                        s_rows.RemoveAt(s_rows.Count - 1);
                        TryClean(LocalLibrary.ContentOf(drop.BpId));
                    }
                }
                SaveAsync();
                Set("done", bpId, string.Empty);
                BlueprintHubMod.log.Info("蓝图已下载 " + bpId + "（" + sections + " 节，" + bytes + " 字节）→ " + dir);
            }
            Interlocked.Exchange(ref s_busy, 0);
        }

        private static void Set(string phase, string bpId, string detail)
        {
            DownloadState s = new DownloadState
            {
                BpId = bpId ?? string.Empty,
                Phase = phase,
                Detail = detail ?? string.Empty,
                Busy = phase == "busy",
            };
            lock (s_gate)
            {
                Last = s;
                // 只有终态值得播一次；busy 是过程，别每推进一步就弹一句
                if (phase == "done" || phase == "failed") s_resultPending = true;
            }
            Systems.UI.BlueprintHubUISystem.BumpIfAny();
        }

        public static DownloadState Snapshot
        {
            get { lock (s_gate) return Last; }
        }

        private static void TryClean(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("clean " + dir + ": " + ex.GetType().Name); }
        }

        /// <summary>
        /// 从本机删掉一张已下载的蓝图（v0.11.0 需求 1：已下载卡片右下角那颗垃圾桶）。
        /// 这只删**本机副本**与账本里那一行，工坊上那张蓝图不受影响 —— 界面上那句话要说清（词条 LIB_DEL_BODY）。
        /// bpId 先过 IsValid 再进 SafeSegment（安全审查第一条：界面来的字符串不当路径用）。
        /// </summary>
        /// <returns>空串 = 删掉了；否则 bad-id / not-found</returns>
        public static string Remove(string bpId)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return "bad-id";
            Row row = Find(bpId);
            if (row == null) return "not-found";
            lock (s_gate)
            {
                s_removed.Add(bpId);                 // 墓碑先记：之后任何一条 Load 都不许把它带回来
                s_rows.RemoveAll(r => r == null || r.BpId == bpId);
            }
            Touch();
            TryClean(LocalLibrary.ContentOf(bpId));
            // v0.12.0 需求 1 的根因：这里原来是 SaveAsync()（丢给线程池）+ 调用方紧接着
            // PrepareLibrary(true) → RefreshFromDisk() → 又一个线程池任务 Load()。
            // **两条任务之间没有任何先后关系**，Load() 先跑到就直接把刚删掉的那一行从
            // 还没被覆盖的 library.json 里读回来 —— 玩家看到的就是「删了还在」。
            // 正解：删除这条路径**同步**落盘。账本只有几百字节，删一次是一次点击，写一趟磁盘
            // 完全无感；而异步省下的那点时间换来的是「删不掉」这种最伤人的 bug。
            // 之后任何一次 Load()（不管是本类还是别处触发的）读到的都已经是不含这一行的那份文件。
            Save();
            BlueprintHubMod.log.Info("已下载副本已删除：" + bpId);
            return string.Empty;
        }

        private static ListItem CloneItem(ListItem it)
        {
            ListItem c = new ListItem();
            c.Id = it.Id;
            c.Name = it.Name;
            c.AuthorId = it.AuthorId;
            c.AuthorName = it.AuthorName;
            c.Categories = it.Categories == null ? new string[0] : (string[])it.Categories.Clone();
            c.AreaClass = it.AreaClass;
            c.AreaM2 = it.AreaM2;
            c.U = it.U;
            c.Tiles = it.Tiles;
            c.Downloads = it.Downloads;
            c.HotTotal = it.HotTotal;
            c.HotWeekly = it.HotWeekly;
            c.UpdatedAt = it.UpdatedAt;
            c.CreatedAt = it.CreatedAt;
            c.Description = it.Description;
            c.AssetCount = it.AssetCount;
            c.CoverRepoPath = it.CoverRepoPath;
            c.CoverUrl = it.CoverUrl;
            return c;
        }

        // ---------------- 本机副本的封面 ----------------

        /// <summary>content/&lt;bpId&gt;/preview/ 里那张封面的文件名（保留原扩展名，最多一段）。</summary>
        public static string CoverNameOf(string repoPath)
        {
            string r = (repoPath ?? string.Empty).Replace('\\', '/');
            int slash = r.LastIndexOf('/');
            string name = slash >= 0 ? r.Substring(slash + 1) : r;
            name = LocalLibrary.SafeSegment(name);
            if (name.Length == 0 || !name.Contains(".")) return "cover.svg";
            return name;
        }

        public static string CoverFileOf(string bpId)
        {
            // 本地副本里叫什么不重要：写的时候用 CoverNameOf，读的时候按同一个规则找；
            // 老条目（0.8.0 之前）没这层，所以两种形状都试一下。
            try
            {
                string dir = Path.Combine(LocalLibrary.ContentOf(bpId), "preview");
                if (Directory.Exists(dir))
                {
                    string[] files = Directory.GetFiles(dir, "*.*");
                    if (files.Length > 0) return files[0];
                }
            }
            catch (Exception) { }
            return Path.Combine(LocalLibrary.ContentOf(bpId), "preview", "cover.svg");
        }

        /// <summary>coui 地址：Cohtml 不吃本地绝对路径，也不吃 http，只吃挂了 host 的虚拟路径。</summary>
        public static string CoverUrlOf(string localFile)
        {
            if (string.IsNullOrEmpty(localFile)) return string.Empty;
            try { return "coui://" + LocalLibrary.CoverHost + "/" + Path.GetFileName(localFile); }
            catch (Exception) { return string.Empty; }
        }

        // ---------------- 卸载 / 退出 ----------------

        /// <summary>模组卸载或退出游戏：在飞的下载作废，之后没人再往列表和盘上写。</summary>
        public static void CancelAll()
        {
            Interlocked.Increment(ref s_gen);
            CancellationTokenSource cts = s_cts;
            s_cts = null;
            if (cts != null) { try { cts.Cancel(); } catch (Exception) { } }
            Interlocked.Exchange(ref s_busy, 0);
            lock (s_gate) Last = new DownloadState();
        }
    }
}
