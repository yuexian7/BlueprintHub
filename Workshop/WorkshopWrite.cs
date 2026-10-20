using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// v0.11.0 需求 1/2/3 的**写入侧**：点赞 / 取消赞 / 删除我发布的 / 玩家评论（含回复与点评论的赞）。
    ///
    /// 为什么要有这一层（而不是客户端直接往 GitHub 写）：
    ///  · 往客户端塞任何仓库写 token = 把整个工坊的写权限发给每一个装了模组的玩家。
    ///    反编译 mod 是公开动作，那是《CS2 Mod Safety》第 4 条一票否决的东西；
    ///  · 作者的定案（需求 2 原话）：服务器**不锁作者** —— 每条记录都带着自己的 user id，
    ///    命令里带的 id 与记录上的 id 对上就放行，对不上就拒。这条判据必须在服务端执行，
    ///    客户端只负责把玩家自己那份 user id 交出去，所以这里没有任何「以为自己是作者」的特权逻辑；
    ///  · 落地方式 = 作者自己账号部署的一个 Cloudflare Worker（源码 <c>blueprinthub-workshop/worker/</c>），
    ///    读侧（公共仓库 + 三镜像 CDN）**一个字都不改**。
    ///
    /// 没部署之前这一层整体是哑的：<see cref="Enabled"/> 由配置文件里那格基址决定，默认关，
    /// 一个字节都不发出去，界面上也不显示任何「未开通」的噪音 —— 部署前不给玩家看半成品。
    ///
    /// 线程口径与 CatalogService 同一条：网络在自起的后台线程，主线程只发起与取结果；
    /// 结果回写一律 <see cref="Systems.UI.BlueprintHubUISystem.BumpIfAny"/>。
    /// 失败分两类（《CS2 Mod Dev》硬规则 12）：429/5xx/超时留队退避，401/403/404 是永久拒绝，一次都不许多试。
    /// </summary>
    public static class WorkshopWrite
    {
        /// <summary>协议版本：Worker 那边按它拒收不认识的客户端。</summary>
        public const int kProto = 1;

        /// <summary>队列上限：玩家狂点的情况下宁可丢最早的，也不让一条命令在队列里排到天荒地老。</summary>
        private const int MAX_QUEUE = 32;

        /// <summary>失败重试的退避表（秒）。只试这三次，之后认输，界面回到服务端那份数字。</summary>
        private static readonly int[] BACKOFF_S = { 5, 20, 60 };

        /// <summary>
        /// Worker 基址（形如 <c>https://blueprinthub-write.&lt;账号子域&gt;.workers.dev</c>）。
        /// **不在源码里写死**：由 <see cref="LoadConfig"/> 从
        /// <c>ModsData/BlueprintHub/write-config.json</c> 的 <c>{ "worker": "https://…" }</c> 读进来，
        /// 没有那个文件 / 那一格为空 = 整层关闭。
        /// 为什么不放 csproj 常量：部署一次改一次源码就得重发一版模组，而玩家机器上那版已经装好了；
        /// 为什么不进游戏选项页：那串是服务端点，不是玩家可调的东西，摆进选项只会让人以为改了它就能连上别人的服务器。
        /// </summary>
        public static string BaseUrl = string.Empty;

        public static bool Enabled { get { return !string.IsNullOrEmpty(BaseUrl); } }

        /// <summary>配置文件路径（作者部署之后自己写那一格；本机 dev 与线上共用同一条读法）。</summary>
        public static string ConfigFile { get { return Path.Combine(LocalLibrary.Root, "write-config.json"); } }

        // ---------------- 七种命令 ----------------

        public const string KIND_LIKE = "like";
        public const string KIND_UNLIKE = "unlike";
        public const string KIND_DELETE = "delete";
        public const string KIND_COMMENT = "comment";
        public const string KIND_COMMENT_LIKE = "comment-like";
        public const string KIND_COMMENT_UNLIKE = "comment-unlike";
        public const string KIND_COMMENT_DEL = "comment-delete";
        public const string KIND_REPLY = "reply";

        private sealed class Item
        {
            public string Kind = string.Empty;
            public string BpId = string.Empty;
            public string Arg = string.Empty;   // 评论正文 / 目标 id；正文已过 PostKit.CleanComment
            public string Target = string.Empty; // 回复用：父评论 id（写进 JSON 的 replyTo）
            public int Tries;
            public double NotBefore;
        }

        private static readonly object s_gate = new object();
        private static readonly List<Item> s_queue = new List<Item>();
        private static int s_worker;
        private static volatile bool s_stop;

        // 最近一次回执：slug + 语气（句子在词典里，本层不造句）
        private static string s_NoticeSlug = string.Empty;
        private static string s_NoticeKind = "info";
        private static int s_seq;

        // 服务端确认过的真值缓存（需求 2 的口径：数字只信服务端，客户端一律不自加）
        private static readonly Dictionary<string, LikeRow> s_state = new Dictionary<string, LikeRow>();

        private sealed class LikeRow { public int Likes = -1; public bool LikedByMe; }

        /// <summary>
        /// 状态版本号：任何一次可见变化（回执、计数、队列进出）都 +1。
        /// 界面那条 getter 每帧跑，靠它判断要不要重出 JSON —— 少了这一格，
        /// 玩家点完赞数字不动、评论发出去不出现（与 0.9.0 那张面貌图的「世代号不进判据」同一个病）。
        /// </summary>
        public static int Seq { get { lock (s_gate) return s_seq; } }

        /// <summary>有没有在飞的东西（队列非空或有线程在跑）。</summary>
        public static bool Busy { get { lock (s_gate) return s_worker != 0 || s_queue.Count > 0; } }

        /// <summary>
        /// 装载时读一次配置（一个小文件，一次读盘，不在每帧路径上）。
        /// 读不到 / JSON 坏 / 那一格空 → 一律当「没部署」，安静地什么都不做。
        /// </summary>
        public static void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigFile)) { BaseUrl = string.Empty; return; }
                string text = LocalLibrary.ReadText(ConfigFile);
                if (string.IsNullOrEmpty(text)) { BaseUrl = string.Empty; return; }
                JsonValue v; string err;
                if (!Json.TryParse(text, out v, out err) || !v.IsObject) { BaseUrl = string.Empty; return; }
                string url = v.Str("worker");
                if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.Ordinal))
                {
                    BaseUrl = string.Empty;
                    if (!string.IsNullOrEmpty(url))
                        BlueprintHubMod.log.Warn("write-config 的 worker 不是 https，忽略：只允许加密信道");
                    return;
                }
                BaseUrl = url.TrimEnd('/');
                BlueprintHubMod.log.Info("写入信道已启用：" + WorkshopClient.HostOf(BaseUrl));
            }
            catch (Exception ex)
            {
                BaseUrl = string.Empty;
                BlueprintHubMod.log.Warn("write-config: " + ex.GetType().Name);
            }
        }

        // ---------------- 对外五条动作 ----------------

        /// <summary>
        /// 点赞 / 取消赞（需求 2）。<b>客户端不预先改数字</b>：只有服务端回了才把那份计数换成服务端给的那份，
        /// 于是不会出现「本机 +1，刷新又跳回去」。
        /// </summary>
        public static void ToggleLike(string bpId, bool likedByMe)
        {
            if (likedByMe) Enqueue(KIND_UNLIKE, bpId, string.Empty, string.Empty);
            else Enqueue(KIND_LIKE, bpId, string.Empty, string.Empty);
        }

        /// <summary>删自己发布的那一条（需求 1 的服务器那一半）。二次确认在桥层已经做完了，这里不再设第二道。</summary>
        public static void Delete(string bpId) { Enqueue(KIND_DELETE, bpId, string.Empty, string.Empty); }

        /// <summary>发一条评论（需求 3）。正文在入队前就洗过（控制字符 + 长度），坏内容不占队列。</summary>
        public static bool Comment(string bpId, string text)
        {
            string clean = PostKit.CleanComment(text, PostKit.MAX_BODY);
            if (clean.Length == 0) return false;
            Enqueue(KIND_COMMENT, bpId, clean, string.Empty);
            return true;
        }

        /// <summary>回复某条评论（需求 3）。parentId 是服务端给的那个 id，不是数组下标（硬规则 11）。</summary>
        public static bool Reply(string bpId, string parentId, string text)
        {
            string clean = PostKit.CleanComment(text, PostKit.MAX_BODY);
            if (clean.Length == 0 || string.IsNullOrEmpty(parentId)) return false;
            Enqueue(KIND_REPLY, bpId, clean, parentId);
            return true;
        }

        /// <summary>
        /// 给评论/回复点赞或撤赞（需求 3）。服务端按 postId 记所有点赞 id，与蓝图点赞同一套判据。
        /// 传进来的是**当前状态**：已经点过 → 发 unlike，没点过 → 发 like（与 <see cref="ToggleLike"/> 同一条口径）。
        /// 一条命令覆盖两种意图，是为了让界面上那颗心形永远只有一个出口 —— 两处各判一次迟早对不上。
        /// </summary>
        public static void SetCommentLike(string bpId, string postId, bool likedByMe)
        {
            if (string.IsNullOrEmpty(postId)) return;
            Enqueue(likedByMe ? KIND_COMMENT_UNLIKE : KIND_COMMENT_LIKE, bpId, postId, string.Empty);
        }

        /// <summary>删自己的评论 / 回复（需求 3）。服务端判 authorId。</summary>
        public static void DeleteComment(string bpId, string commentId)
        {
            if (string.IsNullOrEmpty(commentId)) return;
            Enqueue(KIND_COMMENT_DEL, bpId, commentId, string.Empty);
        }

        /// <summary>模组卸载 / 退出游戏：在飞的作废，不再往别人的服务器发东西（硬规则 7：拆除期不做重活）。</summary>
        public static void Shutdown()
        {
            s_stop = true;
            lock (s_gate) { s_queue.Clear(); }
        }

        // ---------------- 真值读取 ----------------

        /// <summary>服务端确认过的点赞数；没读过 = -1（调用方退回目录里那个数）。</summary>
        public static int LikesOf(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return -1;
            lock (s_gate)
            {
                LikeRow r;
                return s_state.TryGetValue(bpId, out r) ? r.Likes : -1;
            }
        }

        /// <summary>我点没点过这张（服务端那一份，不是 localStorage 的假状态）。</summary>
        public static bool LikedByMe(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return false;
            lock (s_gate)
            {
                LikeRow r;
                return s_state.TryGetValue(bpId, out r) && r.LikedByMe;
            }
        }

        /// <summary>详情页/目录回来之后灌一次真值（判据仍在服务端，这里只是缓存那份答案）。</summary>
        public static void Seed(string bpId, int likes, bool likedByMe)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            lock (s_gate)
            {
                LikeRow r;
                if (!s_state.TryGetValue(bpId, out r)) { r = new LikeRow(); s_state[bpId] = r; }
                r.Likes = likes;
                r.LikedByMe = likedByMe;
            }
        }

        /// <summary>
        /// 取走一次回执（读清：同一句不重复弹）。空串 = 没有新回执。
        /// 进门先看 <see cref="HasNotice"/> 那一格 volatile：这条被每帧的 GetState 问，
        /// 没回执时连锁都不碰（性能红线：热路径零成本）。
        /// </summary>
        public static string TakeNotice(out string kind)
        {
            kind = "info";
            if (!s_hasNotice) return string.Empty;
            lock (s_gate)
            {
                s_hasNotice = false;
                string s = s_NoticeSlug;
                kind = s_NoticeKind;
                s_NoticeSlug = string.Empty;
                return s;
            }
        }

        private static volatile bool s_hasNotice;

        // ---------------- 读：服务端那份答案（点赞数 + 我点过没 + 评论区）----------------

        /// <summary>一张蓝图的读侧快照（服务端给的，客户端不自己攒）。</summary>
        public sealed class ReadState
        {
            public bool Ok;
            public int Likes = -1;
            public bool LikedByMe;
            public readonly List<PostKit.Post> Posts = new List<PostKit.Post>();
            public string Slug = string.Empty;
        }

        private static readonly Dictionary<string, ReadState> s_read = new Dictionary<string, ReadState>();

        /// <summary>
        /// 进详情页时拉一次服务端那份真值（需求 2/3：数字与评论区都只信服务端）。
        /// 这条是**读**，所以失败不重试第二次以上：读侧本来就是幂等的，下一次进详情页会再读。
        /// 没部署（!Enabled）时什么都不做 —— 界面拿 <see cref="LikesOf"/> 的 -1 就退回目录里那个数。
        /// </summary>
        public static void FetchRead(string bpId)
        {
            if (!Enabled) return;
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return;
            lock (s_gate)
            {
                if (s_reading.Contains(bpId)) return;         // 一张图同时只发一条读
                s_reading.Add(bpId);
            }
            int gen = Interlocked.Increment(ref s_readGen);
            try
            {
                Thread t = new Thread(() => ReadLoop(bpId, gen));
                t.IsBackground = true;
                t.Name = "BlueprintHub.Read";
                t.Start();
            }
            catch (Exception ex)
            {
                lock (s_gate) s_reading.Remove(bpId);
                BlueprintHubMod.log.Warn("read thread: " + ex.GetType().Name);
            }
        }

        private static readonly HashSet<string> s_reading = new HashSet<string>(StringComparer.Ordinal);
        private static int s_readGen;

        private static void ReadLoop(string bpId, int gen)
        {
            try
            {
                string user = PlayerId();
                string url = BaseUrl + "/read?bpId=" + Uri.EscapeDataString(bpId);
                if (!string.IsNullOrEmpty(user)) url += "&userId=" + Uri.EscapeDataString(user);
                string body;
                int status = Get(url, out body);
                if (status != 200 || string.IsNullOrEmpty(body))
                {
                    BlueprintHubMod.log.Warn("read 失败 " + status + " " + bpId);
                    return;
                }
                JsonValue v; string err;
                if (!Json.TryParse(body, out v, out err) || !v.IsObject) return;

                ReadState st = new ReadState();
                st.Ok = v.Bool("ok", false);
                st.Likes = v.Int("likes", -1);
                st.LikedByMe = v.Bool("liked", false);
                st.Slug = v.Str("slug", string.Empty);
                foreach (JsonValue p in v.Arr("posts").A())
                {
                    if (p == null || !p.IsObject) continue;
                    PostKit.Post one = new PostKit.Post();
                    one.Id = p.Str("id");
                    one.ParentId = p.Str("parentId");
                    one.AuthorId = p.Str("authorId");
                    one.AuthorName = p.Str("authorName");
                    one.Body = p.Str("body");
                    one.CreatedAt = p.Str("createdAt");
                    one.Likes = p.Int("likes", 0);
                    one.LikedByMe = p.Bool("likedByMe", false);
                    one.Deleted = p.Bool("deleted", false);
                    if (one.Id.Length == 0 || one.Id.Length > 64) continue;   // 脏 id 不进列表（与 PostKit.Arrange 同一条判据）
                    st.Posts.Add(one);
                }

                lock (s_gate)
                {
                    s_reading.Remove(bpId);
                    // 世代号：连点两张详情页时先回来的那份不许覆盖后回来的
                    if (gen != s_readGen) return;
                    s_read[bpId] = st;
                    LikeRow r;
                    if (!s_state.TryGetValue(bpId, out r)) { r = new LikeRow(); s_state[bpId] = r; }
                    r.Likes = st.Likes;
                    r.LikedByMe = st.LikedByMe;
                    s_seq = s_seq + 1;
                }
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
            }
            catch (Exception ex)
            {
                lock (s_gate) s_reading.Remove(bpId);
                BlueprintHubMod.log.Warn("read: " + ex.GetType().Name);
            }
        }

        private static int Get(string url, out string respBody)
        {
            respBody = string.Empty;
            try
            {
                using (HttpResponseMessage r = s_http.GetAsync(url).ConfigureAwait(false).GetAwaiter().GetResult())
                {
                    int code = (int)r.StatusCode;
                    if (r.IsSuccessStatusCode)
                    {
                        try { respBody = r.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult(); }
                        catch (Exception) { respBody = string.Empty; }
                    }
                    return code;
                }
            }
            catch (Exception) { return 0; }
        }

        /// <summary>读侧缓存（没读过 = null；界面据此显示「加载中」那一格而不是空白）。</summary>
        public static ReadState ReadOf(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return null;
            lock (s_gate)
            {
                ReadState s;
                return s_read.TryGetValue(bpId, out s) ? s : null;
            }
        }

        /// <summary>
        /// 把服务端那份扁平帖子列表组织成界面要的层级并按需求 3 那条排序（纯函数在 Bpc/PostKit.cs，t3 钉着）。
        /// 没有缓存时回 null。
        /// </summary>
        public static List<PostKit.Post> ThreadOf(string bpId)
        {
            ReadState st = ReadOf(bpId);
            if (st == null) return null;
            return PostKit.Arrange(st.Posts, DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        }

        // ---------------- 队列与后台那条路 ----------------

        private static void Enqueue(string kind, string bpId, string arg, string target)
        {
            if (!Enabled) return;
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return;   // 界面来的字符串不当路径/键用

            lock (s_gate)
            {
                if (s_stop) return;
                // 去重键：同一个人对同一张图的「赞 / 取消赞」互为反向，排队中的旧那一条作废，
                // 别出现连点五下之后往别人服务器发五条。评论**不合并** —— 玩家连发两条一样的话是他的权利。
                if (kind == KIND_LIKE || kind == KIND_UNLIKE)
                {
                    for (int i = s_queue.Count - 1; i >= 0; i--)
                        if (s_queue[i].BpId == bpId && (s_queue[i].Kind == KIND_LIKE || s_queue[i].Kind == KIND_UNLIKE))
                            s_queue.RemoveAt(i);
                }
                else if (kind == KIND_COMMENT_LIKE || kind == KIND_COMMENT_UNLIKE)
                {
                    // 同一条评论上的赞/撤赞也互斥（与上面蓝图那一条同一个道理）
                    for (int i = s_queue.Count - 1; i >= 0; i--)
                    {
                        Item q = s_queue[i];
                        if (q.BpId == bpId && q.Arg == arg &&
                            (q.Kind == KIND_COMMENT_LIKE || q.Kind == KIND_COMMENT_UNLIKE))
                            s_queue.RemoveAt(i);
                    }
                }
                while (s_queue.Count >= MAX_QUEUE) s_queue.RemoveAt(0);
                s_queue.Add(new Item { Kind = kind, BpId = bpId, Arg = arg ?? string.Empty, Target = target ?? string.Empty });
                if (s_worker == 0)
                {
                    s_worker = 1;
                    try
                    {
                        Thread t = new Thread(WorkerLoop);
                        t.IsBackground = true;                    // 退出时不拦进程（硬规则 7）
                        t.Name = "BlueprintHub.Write";
                        t.Start();
                    }
                    catch (Exception ex)
                    {
                        s_worker = 0;
                        BlueprintHubMod.log.Warn("write worker: " + ex.GetType().Name);
                    }
                }
            }
        }

        private static void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    if (s_stop) break;
                    Item take = null;
                    double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
                    lock (s_gate)
                    {
                        for (int i = 0; i < s_queue.Count; i++)
                        {
                            if (s_queue[i].NotBefore <= now) { take = s_queue[i]; s_queue.RemoveAt(i); break; }
                        }
                        if (take == null && s_queue.Count == 0) { s_worker = 0; return; }
                    }
                    if (take == null)
                    {
                        // 队列里全是「还没到重试时间」的：睡到最早那一条的点上，不空转（性能红线：不许有轮询）
                        double soon = double.MaxValue;
                        lock (s_gate) foreach (Item q in s_queue) if (q.NotBefore < soon) soon = q.NotBefore;
                        double wait = soon - UnityEngine.Time.realtimeSinceStartupAsDouble;
                        SleepClamped(wait);
                        continue;
                    }
                    Send(take);
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("write loop: " + ex.GetType().Name); }
            Interlocked.Exchange(ref s_worker, 0);
        }

        private static void SleepClamped(double seconds)
        {
            int ms = seconds <= 0 ? 100 : (int)Math.Min(8000d, seconds * 1000d);
            try { Thread.Sleep(ms); } catch (Exception) { }   // 退出时 Thread.Abort 从这里过（硬规则：线程堵在阻塞调用里）
        }

        private static void Send(Item it)
        {
            string user = PlayerId();
            if (string.IsNullOrEmpty(user))
            {
                Notice("WRITE_NO_ID", "warn");
                Bump();
                return;
            }
            try
            {
                string body = BuildBody(it, user);
                string resp;
                int status = Post(body, out resp);

                if (status == 200 && !string.IsNullOrEmpty(resp))
                {
                    ApplyResult(it, resp);
                    Bump();
                    return;
                }
                if (CatalogKit.IsPermanentStatus(status))
                {
                    // 401/403/404/400：换镜像没意义，一次都不许多试（硬规则 12）
                    BlueprintHubMod.log.Warn("写入被拒 " + status + " " + it.Kind + " " + it.BpId);
                    Notice(status == 404 ? "WRITE_GONE" : "WRITE_REJECTED", "warn");
                    Bump();
                    return;
                }
                it.Tries++;
                if (it.Tries > BACKOFF_S.Length)
                {
                    Notice("WRITE_FAIL", "warn");
                    BlueprintHubMod.log.Warn("写入放弃（" + it.Kind + " 试过 " + it.Tries + " 次）");
                    Bump();
                    return;
                }
                it.NotBefore = UnityEngine.Time.realtimeSinceStartupAsDouble + BACKOFF_S[it.Tries - 1];
                lock (s_gate) if (s_queue.Count < MAX_QUEUE) s_queue.Add(it);
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("write: " + ex.GetType().Name + " " + ex.Message);
                Notice("WRITE_FAIL", "warn");
                Bump();
            }
        }

        /// <summary>
        /// 命令体。形状与 Worker 那边 <c>worker/index.js</c> 的解包一一对上：
        /// <c>{v, kind, bpId, userId, token, arg, replyTo}</c>。
        /// <c>arg</c> 只有 comment/reply 两种 kind 当正文，评论/回复那几种当目标 id。
        /// </summary>
        private static string BuildBody(Item it, string user)
        {
            JsonWriter w = new JsonWriter();
            w.BeginObj();
            w.Num("v", kProto);
            w.Str("kind", it.Kind);
            w.Str("bpId", it.BpId);
            w.Str("userId", user);
            // 一次性令牌：Worker 用它做「同一玩家 60 秒内重复提交合并成一条」（防连点刷计数）。
            // 这不是安全机制（客户端 anything 都不可信），只是让「连点五下」在服务端算一条。
            w.Str("token", Guid.NewGuid().ToString("N"));
            if (!string.IsNullOrEmpty(it.Arg)) w.Str("arg", it.Arg);
            if (!string.IsNullOrEmpty(it.Target)) w.Str("replyTo", it.Target);
            w.End();
            return w.Finish();
        }

        /// <summary>
        /// 本机玩家 id：与 authorId **同一个来源**（<see cref="IdentityKit.PlayerKey"/> =
        /// 本机存档目录的 sha256 前 16 位）。需求 2 那句「每条记录都带着自己的 user id，
        /// 命令里带的 id 与记录一致才让改」对的就是这一串 —— 不是 SteamID，也不是账号名。
        /// </summary>
        private static string PlayerId()
        {
            try { return IdentityKit.PlayerKey(); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("write identity: " + ex.GetType().Name); return string.Empty; }
        }

        private static readonly HttpClient s_http = NewClient();

        private static HttpClient NewClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(10);      // 收紧：退出时最坏等 10 秒（硬规则：外部 I/O 显式收紧超时）
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BlueprintHub/" + BlueprintHubMod.kVersion);
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return c;
        }

        /// <summary>
        /// 一次 POST。返回 HTTP 状态码；0 = 超时/连不上（与 429 同类：留队退避，不是确定性结论）。
        /// 同步等结果是有意的：这条本来就在自己的后台线程上，绕 async 反而多一层状态机与线程池排队。
        /// </summary>
        private static int Post(string json, out string respBody)
        {
            respBody = string.Empty;
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (HttpResponseMessage r = s_http.PostAsync(BaseUrl + "/write", content)
                    .ConfigureAwait(false).GetAwaiter().GetResult())
                {
                    int code = (int)r.StatusCode;
                    if (r.IsSuccessStatusCode)
                    {
                        try { respBody = r.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult(); }
                        catch (Exception) { respBody = string.Empty; }
                    }
                    return code;
                }
            }
            catch (Exception) { return 0; }            // TaskCanceledException（超时）与连不上都归这一格
        }

        /// <summary>
        /// 成功回执：<c>{ok, slug, likes, liked}</c>。计数与「我点没点过」一律取服务端那份 ——
        /// 需求 2 的原话「服务器存每条蓝图的所有点赞 id」，客户端**不自己 +1**：
        /// 本地加一次、服务端再加一次，表现就是「刷新之后数字跳回去」。
        /// </summary>
        private static void ApplyResult(Item it, string resp)
        {
            JsonValue v;
            string err;
            if (!Json.TryParse(resp, out v, out err) || !v.IsObject)
            {
                BlueprintHubMod.log.Warn("write 回执不是 JSON：" + it.Kind);
                Notice("WRITE_FAIL", "warn");
                return;
            }
            bool ok = v.Bool("ok", false);
            string slug = v.Str("slug", string.Empty);
            int likes = v.Int("likes", -1);
            bool liked = v.Bool("liked", false);

            if ((likes >= 0 || it.Kind == KIND_LIKE || it.Kind == KIND_UNLIKE) && !string.IsNullOrEmpty(it.BpId))
            {
                lock (s_gate)
                {
                    LikeRow r;
                    if (!s_state.TryGetValue(it.BpId, out r)) { r = new LikeRow(); s_state[it.BpId] = r; }
                    if (likes >= 0) r.Likes = likes;
                    if (it.Kind == KIND_LIKE) r.LikedByMe = true;
                    else if (it.Kind == KIND_UNLIKE) r.LikedByMe = false;
                }
            }

            // 删除成功：这张图从本地所有缓存里摘掉，别留一张点不开的卡（服务端那份由 Worker 打 tombstone）
            if (ok && it.Kind == KIND_DELETE) PurgeLocal(it.BpId);

            // v0.13.0 需求 4：「我评论的」那一栏的账本只在**服务端收下之后**才记 ——
            // 发失败不留痕，否则那一栏会长出「我根本没发出去过」的行（与点赞「只信服务器那份」同一条口径）。
            if (ok && (it.Kind == KIND_COMMENT || it.Kind == KIND_REPLY))
            {
                try { MyComments.Note(it.BpId, it.Arg); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments note: " + ex.GetType().Name); }
            }
            // 我把最后一条评论删了：那一行没有「我说过什么」可讲了，从账本里摘掉。
            // 服务端没告诉这里「还剩几条我的」，所以退一步按「删了一条就摘一行」——
            // 再进详情页时评论区仍会显示真值，这一栏只是导航，宁可少一行也不留一句假的摘要。
            if (ok && it.Kind == KIND_COMMENT_DEL)
            {
                try { MyComments.Forget(it.BpId); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments forget: " + ex.GetType().Name); }
            }

            Notice(slug.Length > 0 ? slug : (ok ? "WRITE_OK" : "WRITE_REJECTED"), ok ? "ok" : "warn");
        }

        private static void PurgeLocal(string bpId)
        {
            try
            {
                lock (s_gate) s_state.Remove(bpId);
                CatalogService cs = CatalogService.Instance;
                if (cs != null) cs.DropItem(bpId);
                DetailService.Close();
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("purge " + bpId + ": " + ex.GetType().Name); }
        }

        // ---------------- v0.13.0 需求 10：蓝图包（上传 / 回读）----------------

        /// <summary>单张预览图的上限（与 Worker 侧 MAX_BP_PREV_BYTES 同值）。</summary>
        public const long MAX_PREVIEW_BYTES = 3L * 1024L * 1024L;

        /// <summary>
        /// 整包上限（原始字节）。与 Worker 侧 MAX_BP_TOTAL_BYTES 同值 ——
        /// 两边不一致的表现是「本地以为行、服务端 413」，玩家等了一场空。
        /// </summary>
        public const long MAX_PACKAGE_BYTES = 16L * 1024L * 1024L;

        /// <summary>
        /// 把一份草稿目录（meta.json + blob/*.bin + preview/*）**直接上传到 Worker 的 KV**。
        ///
        /// 为什么这条路允许存在（而客户端仍然没有仓库写凭据）：它写的是作者自己部署的那台写服务，
        /// 鉴据与点赞评论同一条 ——「命令里的 userId 必须等于 bpId 尾段」。仓库那条路一个字都没变，
        /// 玩家仍然不可能往公共仓库推东西。
        ///
        /// 体积帽在三处同时把着：这里（打包前看字节数）、Worker（解码后按原始字节判）、KV 自身（25 MB/值）。
        /// 这里先判一次是为了**不白传**：一份 24 MB 的包传上去再被 413 打回，玩家的等待纯属浪费。
        /// </summary>
        /// <param name="draftDir">草稿目录（UploadService 刚写好的那一份）</param>
        /// <param name="bpId">蓝图 ID（同时是鉴据的载体：尾段 = userId）</param>
        /// <returns>空串 = 成功；否则是英文原因键（界面按词条说话）</returns>
        public static string PublishPackage(string draftDir, string bpId)
        {
            if (!Enabled) return "no-worker";
            if (string.IsNullOrEmpty(draftDir) || string.IsNullOrEmpty(bpId)) return "bad-args";
            if (!BlueprintId.IsValid(bpId)) return "bad-id";
            string userId = IdentityKit.PlayerKey();
            if (string.IsNullOrEmpty(userId) || !BlueprintId.IsAuthorKey(userId)) return "no-user";

            try
            {
                string meta = LocalLibrary.ReadText(Path.Combine(draftDir, "meta.json"));
                if (string.IsNullOrEmpty(meta)) return "no-meta";
                if (meta.Length > 64 * 1024) return "meta-too-big";

                StringBuilder sb = new StringBuilder(meta.Length * 2 + 4096);
                sb.Append("{\"v\":").Append(kProto)
                  .Append(",\"bpId\":").Append(Json.Quote(bpId))
                  .Append(",\"userId\":").Append(Json.Quote(userId))
                  .Append(",\"meta\":").Append(Json.Quote(meta));

                sb.Append(",\"blobs\":[");
                bool firstBlob = true;
                long total = 0L;
                try
                {
                    string blobDir = Path.Combine(draftDir, "blob");
                    if (Directory.Exists(blobDir))
                    {
                        foreach (string file in Directory.GetFiles(blobDir, "*.bin"))
                        {
                            string sha = Path.GetFileNameWithoutExtension(file);
                            if (!IsHex16(sha)) continue;
                            byte[] bytes = File.ReadAllBytes(file);
                            total += bytes.LongLength;
                            if (total > MAX_PACKAGE_BYTES) return "too-big";
                            if (!firstBlob) sb.Append(',');
                            firstBlob = false;
                            sb.Append("{\"sha16\":").Append(Json.Quote(sha))
                              .Append(",\"b64\":").Append(Json.Quote(Convert.ToBase64String(bytes))).Append('}');
                        }
                    }
                }
                catch (Exception ex) { BlueprintHubMod.log.Warn("publish blobs: " + ex.GetType().Name); return "io"; }
                sb.Append(']');

                sb.Append(",\"previews\":[");
                bool firstPrev = true;
                try
                {
                    string prevDir = Path.Combine(draftDir, "preview");
                    if (Directory.Exists(prevDir))
                    {
                        foreach (string file in Directory.GetFiles(prevDir))
                        {
                            string name = Path.GetFileName(file);
                            if (name.Length == 0 || name.IndexOf("..", StringComparison.Ordinal) >= 0) continue;
                            byte[] bytes = File.ReadAllBytes(file);
                            if (bytes.LongLength > MAX_PREVIEW_BYTES) continue;
                            if (!firstPrev) sb.Append(',');
                            firstPrev = false;
                            sb.Append("{\"name\":").Append(Json.Quote(name))
                              .Append(",\"b64\":").Append(Json.Quote(Convert.ToBase64String(bytes))).Append('}');
                        }
                    }
                }
                catch (Exception ex) { BlueprintHubMod.log.Warn("publish previews: " + ex.GetType().Name); return "io"; }
                sb.Append("]}");

                string body = sb.ToString();
                string resp;
                using (var cts = new CancellationTokenSource())
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(90));
                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/bp-publish"))
                    {
                        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                        using (HttpResponseMessage r = s_http.SendAsync(req, cts.Token)
                            .ConfigureAwait(false).GetAwaiter().GetResult())
                        {
                            resp = r.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                            if (!r.IsSuccessStatusCode)
                            {
                                JsonValue bad;
                                string err;
                                string slug = (Json.TryParse(resp, out bad, out err) && bad.IsObject) ? bad.Str("slug") : string.Empty;
                                BlueprintHubMod.log.Warn("上传蓝图包失败：" + (int)r.StatusCode + " " + slug);
                                return slug.Length > 0 ? slug : "http-" + (int)r.StatusCode;
                            }
                        }
                    }
                }

                JsonValue v;
                string perr;
                if (!Json.TryParse(resp, out v, out perr) || !v.IsObject) return "bad-response";
                if (!v.Bool("ok", false)) return v.Str("slug", "rejected");
                BlueprintHubMod.log.Info("蓝图包已上传到 Worker：" + bpId + "（" + total + " 字节 / "
                    + v.Int("blobs", 0) + " 节）");
                return string.Empty;
            }
            catch (OperationCanceledException) { return "timeout"; }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("PublishPackage: " + ex.GetType().Name + " " + ex.Message);
                return "io";
            }
        }

        /// <summary>
        /// 把 Worker 的回包解开成字节（只认两种：<c>{"meta":"…"}</c> 与 <c>{"b64":"…"}</c>）。
        /// 由读侧那条兜底（<see cref="Platform.WorkshopClient"/> 的 WorkerFallbackAsync）调。
        /// </summary>
        public static byte[] DecodeWorkerPayload(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                JsonValue v;
                string err;
                if (!Json.TryParse(json, out v, out err) || !v.IsObject) return null;
                string meta = v.Str("meta");
                if (!string.IsNullOrEmpty(meta)) return Encoding.UTF8.GetBytes(meta);
                string b64 = v.Str("b64");
                if (!string.IsNullOrEmpty(b64)) return Convert.FromBase64String(b64);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("worker payload: " + ex.GetType().Name); }
            return null;
        }

        /// <summary>
        /// 拉「我上传到 Worker 的那些蓝图」的清单（v0.13.0 需求 10 的读侧）。
        ///
        /// 返回的是 <see cref="ListItem"/>，字段名与工坊目录那一条**逐字相同** —— 于是首页、筛选、
        /// 排序、点进详情、下载、套用全部零改动地复用同一条链。区别只在于 <c>CoverRepoPath</c> 是空的
        /// （Worker 那边预览图按 bpId 存，仓库路径对不上），于是卡片画占位图案而不是碎图。
        ///
        /// 失败一律返回空列表、不抛：这条是**加菜**，仓库那一份才是主菜；断了也不能让首页空掉。
        /// </summary>
        public static List<ListItem> ListMine()
        {
            List<ListItem> items = new List<ListItem>();
            if (!Enabled) return items;
            string userId = IdentityKit.PlayerKey();
            if (string.IsNullOrEmpty(userId) || !BlueprintId.IsAuthorKey(userId)) return items;
            try
            {
                using (var cts = new CancellationTokenSource())
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(12));
                    using (HttpResponseMessage r = s_http.GetAsync(BaseUrl + "/bp-list?author=" + userId, cts.Token)
                        .ConfigureAwait(false).GetAwaiter().GetResult())
                    {
                        if (!r.IsSuccessStatusCode) return items;
                        string text = r.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                        JsonValue v;
                        string err;
                        if (!Json.TryParse(text, out v, out err) || !v.IsObject) return items;
                        foreach (JsonValue one in v.Arr("items").A())
                        {
                            if (one == null || !one.IsObject) continue;
                            ListItem it = new ListItem();
                            it.Id = one.Str("id");
                            if (!BlueprintId.IsValid(it.Id)) continue;
                            it.Name = one.Str("name");
                            it.AuthorId = one.Str("author");
                            it.AuthorName = one.Str("authorName");
                            JsonValue cats = one.Arr("categories");
                            List<string> list = new List<string>();
                            foreach (JsonValue c in cats.A()) { string s2 = c.S(string.Empty); if (s2.Length > 0) list.Add(s2); }
                            it.Categories = list.ToArray();
                            it.AreaClass = one.Str("areaClass", "small");
                            it.AreaM2 = one.Long("areaM2");
                            long u = one.Long("u");
                            it.U = u > 0L ? u : CatalogKit.U(it.AreaM2);
                            it.Tiles = BrowseKit.Tiles(it.AreaM2, CatalogKit.TILE_AREA_M2);
                            it.Downloads = one.Long("downloads");
                            it.CreatedAt = one.Str("createdAt");
                            it.UpdatedAt = one.Str("updatedAt");
                            it.Description = one.Str("desc");
                            it.CoverRepoPath = string.Empty;   // 见方法注释：Worker 那边预览图不是仓库路径
                            items.Add(it);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("worker list: " + ex.GetType().Name);
            }
            return items;
        }

        private static bool IsHex16(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 16) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        private static void Notice(string slug, string kind)
        {
            lock (s_gate)
            {
                s_NoticeSlug = slug ?? string.Empty;
                s_NoticeKind = kind ?? "info";
                s_seq = s_seq + 1;
            }
            s_hasNotice = true;      // 屏障写放最后：先发布内容，再发布「有内容」这个旗子
        }

        private static void Bump() { Systems.UI.BlueprintHubUISystem.BumpIfAny(); }
    }
}
