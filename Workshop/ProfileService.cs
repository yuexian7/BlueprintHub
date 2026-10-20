using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;
using BlueprintHub.Systems.UI;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 个人页（0.5.0 需求 4）的草稿箱清单。
    ///
    /// 只读本机 <c>ModsData/BlueprintHub/drafts/</c>：那是 UploadService 自己写的目录，
    /// 不发任何网络请求，也不碰账号身份 —— 页面上出现的是「署名 + 16 位作者键 + 这些目录」，
    /// 没有 Paradox 账号名 / 邮箱 / SteamID（需求 1 的那条硬约束）。
    ///
    /// 需求 8 的口径：以前这类「开一屏扫一次盘」的活儿在主面板关闭时是主线程干的（GetFiles(AllDirectories)），
    /// 这里整段放后台，主线程只读一份换好代的快照。限流 <see cref="MIN_INTERVAL_MS"/>：
    /// 草稿箱只会在生成新蓝图后变化，跟着 UI 刷新去扫盘属于纯浪费。
    /// </summary>
    public static class ProfileService
    {
        public const int MIN_INTERVAL_MS = 5000;
        public const int MAX_ROWS = 64;             // 草稿箱上限是 12 张（KEEP_DRAFTS），这里只是防御性封顶
        /// <summary>「工坊上的署名」多久核对一次：它只在作者跑过 ingest-draft 后才变，5 分钟足够。</summary>
        public const int SERVER_INTERVAL_S = 300;

        private static readonly object s_Gate = new object();
        private static List<Row> s_Rows = new List<Row>();
        private static long s_Bytes;
        private static int s_Gen;
        private static int _running;
        private static DateTime s_LastUtc = DateTime.MinValue;
        private static CancellationTokenSource s_Cts;

        // ---- 工坊上的署名（0.6.0）：profiles/<作者键>.json，只读 ----
        private static string s_ServerName = string.Empty;
        private static bool s_ServerKnown;
        private static DateTime s_ServerFetchUtc = DateTime.MinValue;

        /// <summary>本机作者键（UISystem 初始化时注入）：没有它就没法拼 profiles/ 的路径。</summary>
        public static string PlayerKey = string.Empty;

        /// <summary>工坊上那份署名；没发布过 / 没读到 = 空串。</summary>
        public static string ServerName { get { lock (s_Gate) return s_ServerName; } }

        /// <summary>是否真读到过署名档（区分「还没发布」与「读到了空名字」，界面那句实话靠它）。</summary>
        public static bool ServerKnown { get { lock (s_Gate) return s_ServerKnown; } }

        /// <summary>改完昵称调一次：下一次扫描立刻重新核对工坊，不等 5 分钟。</summary>
        public static void InvalidateServerName() { s_ServerFetchUtc = DateTime.MinValue; }

        /// <summary>一行草稿。字段在后台构造完，通过 volatile 的列表引用发布给主线程。</summary>
        public sealed class Row
        {
            public string BpId = string.Empty;
            public string Name = string.Empty;
            /// <summary>v0.13.0 需求 1：草稿的类型也是一组（上传页已经改成多选）。第一项仍是主类型。</summary>
            public string[] Categories = new string[0];
            public string Path = string.Empty;
            public long Bytes;
            public string CreatedAt = string.Empty;
            public int Missing;
            public long AreaU;
            public bool Queued;           // 草稿目录里有 pending-publish.json = 玩家按过「上传工坊」
            public string CoverUrl = string.Empty;    // coui:// 地址；没封面就空串，前端画占位图案
        }

        public static List<Row> Rows { get { lock (s_Gate) return s_Rows; } }
        public static long TotalBytes { get { lock (s_Gate) return s_Bytes; } }

        /// <summary>force=false 时按最小间隔限流；生成新草稿后调用方传 true（那份草稿必须立刻出现在页面上）。</summary>
        public static void Refresh(bool force)
        {
            DateTime nowUtc = DateTime.UtcNow;
            if (!force && (nowUtc - s_LastUtc).TotalMilliseconds < MIN_INTERVAL_MS) return;
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
            s_LastUtc = nowUtc;

            int gen = Interlocked.Increment(ref s_Gen);
            CancellationTokenSource cts = new CancellationTokenSource();
            s_Cts = cts;
            try { ThreadPool.QueueUserWorkItem(_ => Scan(gen, cts.Token)); }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _running, 0);
                BlueprintHubMod.log.Warn("profile queue: " + ex.GetType().Name);
            }
        }

        private static void Scan(int gen, CancellationToken token)
        {
            List<Row> rows = new List<Row>();
            long bytes = 0L;
            try
            {
                string root = LocalLibrary.DraftsDir;
                if (Directory.Exists(root))
                {
                    string[] dirs = Directory.GetDirectories(root);
                    Array.Sort(dirs, (a, b) => Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a)));
                    int limit = dirs.Length < MAX_ROWS ? dirs.Length : MAX_ROWS;
                    for (int i = 0; i < limit && !token.IsCancellationRequested; i++)
                    {
                        Row r = ReadOne(dirs[i]);
                        if (r == null) continue;
                        rows.Add(r);
                        bytes += r.Bytes;
                    }
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("profile scan: " + ex.GetType().Name); }

            // 需求 8：待发布署名档在不在也是「扫一次盘」，跟着这次后台扫描算，不留给主线程的 getter
            UploadService.RefreshNicknamePending();
            FetchServerName(token);

            if (gen == Volatile.Read(ref s_Gen) && !token.IsCancellationRequested)
            {
                lock (s_Gate) { s_Rows = rows; s_Bytes = bytes; }
                BlueprintHubUISystem.BumpIfAny();
            }
            Interlocked.Exchange(ref _running, 0);
        }

        /// <summary>
        /// 读工坊上的署名档 <c>profiles/&lt;作者键&gt;.json</c>（0.6.0）。
        /// 只读、限流、失败即「不知道」：这一档由作者跑 ingest-draft 时发布，客户端永远不写仓库。
        /// 404 与网络失败在这里同形（都当「还没发布」），个人页据此显示「待发布」而不是报错 ——
        /// 对玩家来说这两种情况要做的动作是同一个：投递下一张草稿。
        /// </summary>
        private static void FetchServerName(CancellationToken token)
        {
            string key = PlayerKey;
            if (string.IsNullOrEmpty(key) || !BlueprintId.IsAuthorKey(key)) return;
            // v0.13.0 需求 2：未登录时不去拉「工坊上的署名」—— 个人页在那种状态下不该出现任何账号信息，
            // 少一次网络请求，也少一处「退出之后还从服务器读回名字」的可能。
            if (!Platform.AccountKit.LoggedInNow) return;
            DateTime now = DateTime.UtcNow;
            if ((now - s_ServerFetchUtc).TotalSeconds < SERVER_INTERVAL_S) return;
            s_ServerFetchUtc = now;
            string name = string.Empty;
            bool known = false;
            try
            {
                // v0.10.0 审查 C12：全库**唯一**一处 sync-over-async，写在这里是有意留下的，别再当 bug 改：
                // 这段跑在个人页的后台线程（线程池），不是主线程 —— 阻塞的是「一次读档名的等待」，
                // 帧时间与模拟速度都不沾（需求 8 的红线在别处）。
                // 改成 async 链要动整条 ProfileService 的调用形状（Refresh 是同步入口、由桥层起线程调），
                // 换来的只有代码好看；而它已经有 5 分钟限流 + 12 秒超时 + CancellationToken 三道闸，
                // 卡住的量级 = 一次 HTTP 请求，最坏情况就是这一屏的「工坊上的署名」晚一点出现。
                // 超时收在 WorkshopClient 那一层（统一 TuneServicePoints），这里不再自定一个等待上限。
                string text = WorkshopClient.GetTextAsync("profiles/" + key + ".json", token)
                    .GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(text) && text.Length < 64 * 1024)
                {
                    JsonValue v;
                    string err;
                    if (Json.TryParse(text, out v, out err) && v.IsObject)
                    {
                        // 读的是公共数据面，照「不信任文件内容」的口径再过一遍判据（与工坊 builder 同四条）：
                        // 键名对不上、长度出格、带桥层分隔符、**不是英文起头的 ASCII 名**（0.8.0 需求 8 ——
                        // 头像取的是这个名字的首字母，脏名上屏等于把所有玩家的头像画坏），一律当「没有这份档」
                        string pk = v.Str("authorKey");
                        string nn = v.Str("name");
                        bool bad = pk != key || nn.Length < 4 || nn.Length > 48;
                        if (!bad) foreach (char ch in nn) if (ch < ' ' || ch == '|' || ch == '"' || ch == '\\') { bad = true; break; }
                        if (!bad) { char c0 = nn[0]; if (c0 < 'a' || c0 > 'z') if (c0 < 'A' || c0 > 'Z') bad = true; }
                        if (!bad) for (int i = 1; i < nn.Length && !bad; i++)
                        {
                            char ch = nn[i];
                            bool okc = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')
                                || ch == ' ' || ch == '.' || ch == '_' || ch == '-';
                            if (!okc) bad = true;
                        }
                        if (!bad) { name = nn; known = true; }
                        else BlueprintHubMod.log.Warn("server nickname file rejected (key/length/chars)");
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { BlueprintHubMod.log.Warn("server nickname: " + ex.GetType().Name); }
            if (token.IsCancellationRequested) return;
            lock (s_Gate) { s_ServerName = name; s_ServerKnown = known; }
        }

        private static Row ReadOne(string dir)
        {
            try
            {
                string text = LocalLibrary.ReadText(Path.Combine(dir, "meta.json"));
                if (string.IsNullOrEmpty(text)) return null;
                JsonValue v;
                string err;
                if (!Json.TryParse(text, out v, out err) || !v.IsObject) return null;

                Row r = new Row();
                r.BpId = v.Str("bpId");
                r.Name = v.Str("name");
                JsonValue cats = v.Arr("categories");
                System.Collections.Generic.List<string> catList = new System.Collections.Generic.List<string>();
                foreach (JsonValue one in cats.A()) { string c = one.S(string.Empty); if (c.Length > 0) catList.Add(c); }
                r.Categories = catList.ToArray();
                r.CreatedAt = ShortDate(v.Str("createdAt"));
                r.Missing = v.Arr("missing").A().Count;
                r.Path = dir;
                r.Bytes = DirBytes(dir);
                JsonValue bo = v.Obj("bounds");
                r.AreaU = CatalogKit.U((long)Math.Round(bo.Num("areaM2")));
                r.Queued = File.Exists(Path.Combine(dir, "pending-publish.json"));
                r.CoverUrl = StageCover(dir, r.BpId, v.Str("cover"));
                return r;
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("draft " + dir + ": " + ex.GetType().Name); return null; }
        }

        /// <summary>
        /// 草稿箱里那张封面：草稿目录不是 coui 主机，面板看不了，所以把**meta.json 里写的那一张**
        /// （<c>cover</c> = preview/cover.svg 或玩家照片 preview/shot-0.png）复制一份进
        /// 已经挂成主机的临时目录（<c>LocalLibrary.TempDir</c>）。
        /// 文件名按蓝图 ID + 原扩展名定死，内容一样就不重写 —— 每次扫盘最多复制 N 张小图，
        /// 而临时目录本来就在装载时清空、退出时删（需求 9）。
        /// 0.8.0 需求 5：以前只认 cover.svg，玩家自己选了封面照的草稿在草稿箱里画的是占位图案 ——
        /// 而 meta.json 的 cover 键本来就是「哪张是封面」的唯一真值源，所以照它取，不再猜扩展名。
        /// </summary>
        private static string StageCover(string dir, string bpId, string coverRel)
        {
            try
            {
                if (string.IsNullOrEmpty(coverRel) || coverRel.IndexOf("..") >= 0) return string.Empty;
                string rel = coverRel.Replace('/', System.IO.Path.DirectorySeparatorChar);
                string src = Path.Combine(dir, rel);
                if (!File.Exists(src)) return string.Empty;
                string ext = Path.GetExtension(src);
                if (string.IsNullOrEmpty(ext)) return string.Empty;
                string want = "bp-" + bpId + "-cover" + ext.ToLowerInvariant();
                string dst = Path.Combine(LocalLibrary.TempDir, want);
                FileInfo si = new FileInfo(src);
                bool fresh = File.Exists(dst) && new FileInfo(dst).Length == si.Length;
                if (!fresh)
                {
                    LocalLibrary.EnsureDirs();
                    if (!CopyInto(src, dst)) return string.Empty;
                }
                return "coui://" + LocalLibrary.CoverHost + "/" + want;
            }
            catch (Exception) { return string.Empty; }
        }

        /// <summary>封面可能是 png/jpg（二进制）也可能是 svg（文本），所以统一按字节流拷，不做文本读写。</summary>
        private static bool CopyInto(string src, string dst)
        {
            try
            {
                string dir = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(dst)) { try { File.Delete(dst); } catch (Exception) { } }
                File.Copy(src, dst, true);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>目录实际字节（含 blob 与预览）：玩家关心的是「这个文件夹有多大」，不是 meta 里算好的分节总和。</summary>
        private static long DirBytes(string dir)
        {
            long sum = 0L;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories))
                {
                    try { sum += new FileInfo(f).Length; } catch { }
                }
            }
            catch (Exception) { }
            return sum;
        }

        /// <summary>ISO8601 → 「2026-10-02」：日期是数据不是文案，任何语言都这样写，不进词条。</summary>
        private static string ShortDate(string iso)
        {
            DateTime t;
            if (!BrowseKit.TryParseIso(iso, out t)) return iso ?? string.Empty;
            return t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>模组卸载 / 退出：在飞的扫描作废（需求 9：卸载后不许再有本模组的线程往盘上写、往日志里刷）。</summary>
        public static void CancelAll()
        {
            Interlocked.Increment(ref s_Gen);
            CancellationTokenSource cts = s_Cts;
            s_Cts = null;
            if (cts != null) { try { cts.Cancel(); } catch (Exception) { } }
            Interlocked.Exchange(ref _running, 0);
            // 需求 9：快照整份清掉，工坊上那份署名也一样 —— 卸载后不该还有模组数据留在内存里被人读到
            lock (s_Gate) { s_Rows = new List<Row>(); s_Bytes = 0L; s_ServerName = string.Empty; s_ServerKnown = false; }
            s_ServerFetchUtc = DateTime.MinValue;
        }

        /// <summary>
        /// v0.12.0 需求 2：**退出登录**时把「只属于这个账号的」东西全部抹掉，回到未登录的干净状态。
        ///
        /// 作者原话：「退出登录还是留着登录的信息，没删除啊，退出登录后就没有个人数据了，
        /// 只能重新登录并向服务器获取用户名等数据。」
        ///
        /// 与 <see cref="CancelAll"/> 的区别（两个都要，不能合一）：
        ///  · CancelAll = 模组卸载，只是让**在飞的活**作废；
        ///  · 这一条 = 玩家主动退出登录，要 ① 作废在飞的活 ② 清掉内存里那份账号快照
        ///    ③ **把盘上那几份身份文件删掉**（署名 author.json / 待生效昵称 nickname-pending.json
        ///    / 点赞记录 votes.json）—— 只清内存的话下次进个人页又会从盘上把它们读回来，
        ///    玩家看到的就是「退了还留着」。
        ///
        /// 有意**不删**的：<c>state/library.json</c> 与 <c>content/</c>（已下载的蓝图）、<c>drafts/</c>（草稿箱）。
        /// 那是玩家自己的本机内容，不是账号数据 —— 作者 2026-10-20 定案「留着吧」。
        /// 身份清掉之后它们会以「未登录」的样子出现（个人页那份「我发布的」空掉，草稿与已下载照旧在首页左下角）。
        /// </summary>
        public static void SignOutWipe()
        {
            CancelAll();                       // ① 在飞的扫描作废 + 内存快照清空
            // ③ 盘上的身份文件。逐个删、逐个兜异常：删不掉一份不能拦住删下一份
            //    （被别的进程占用这种在 Windows 上很常见，玩家至少该看到其余的都清干净了）。
            try { Platform.LocalLibrary.DeleteQuiet(Platform.LocalLibrary.AuthorFile); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout author: " + ex.GetType().Name); }
            try { Platform.LocalLibrary.DeleteQuiet(Platform.LocalLibrary.NicknamePendingFile); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout nick: " + ex.GetType().Name); }
            try { Platform.LocalLibrary.DeleteQuiet(Platform.LocalLibrary.VotesFile); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout votes: " + ex.GetType().Name); }
            // v0.13.0 需求 4：我评论过的那些也一并清掉 —— 评论是账号侧的东西，与署名/点赞同一条口径
            try { MyComments.Clear(); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout comments: " + ex.GetType().Name); }
            // v0.13.0 需求 2：把「用户 ID 的落盘形态」也删掉 —— 就是本机兜底身份 state/device.json。
            // 作者原话「用户id的信息也删掉啊」。这一份的内容是一串随机 GUID，而 16 位作者键可能就是从它哈希出来的；
            // 留着它就等于用户 ID 还躺在盘上。删掉不影响已有草稿（草稿自己的 bpId 是常量），
            // 下次真要新建草稿时会当场重新生成一串。
            try { Platform.LocalLibrary.DeleteQuiet(Platform.LocalLibrary.DeviceFile); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout device: " + ex.GetType().Name); }
            // ② 署名那一格静态缓存（不清的话下一次读取会直接把旧名字还回来，连盘都不看）
            try { UploadService.InvalidateAuthorName(); } catch (Exception) { }
            // 本机作者键是**派生**的（userSpecificPath 的哈希），退出登录后必须重算 ——
            // 不重算的话「我发布的」还按旧 id 匹配，玩家会看到自己的卡片仍挂着「我的」标签。
            try { Platform.IdentityKit.InvalidatePlayerKey(); } catch (Exception) { }
            // v0.13.0 需求 2 的另一半：**未登录就没有可展示的用户ID**。
            // 作者原话「完全回到需要登录 paradox 账户界面之前的状态」。注意这里**不清** <c>PlayerKey</c> 本身 ——
            // 它同时还是本机草稿的 bpId 尾段（未登录时也得能存草稿），清掉会让「保存到草稿箱」直接失败。
            // 真正要做的是「别把它当账号身份用」：桥层只在已登录时发 authorId、只在已登录时匹配「我发布的」。
            try
            {
                CatalogService svc = CatalogService.Instance;
                PlayerKey = svc == null ? string.Empty : (svc.PlayerKey ?? string.Empty);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("signout key: " + ex.GetType().Name); }
        }
    }
}
