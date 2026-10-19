using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.11.0 需求 3：「玩家评论」这一块的**纯逻辑**层。
    ///
    /// 为什么单独一个文件（《CS2 Mod Dev》§8 硬规则 5：要离线测某方法，它所在的类必须一个游戏类型都不碰）：
    /// 评论区里最容易做错、也最没人会去实机验证的正是**排序**与**清洗**这两件事，
    /// 而它们的宿主（WorkshopWrite / DetailService）全是网络与线程。剥成纯函数之后：
    ///  · 排序那条（作者点名「按点赞数降序，同数按最近回复时间」）进 t3 的真值表；
    ///  · 中文输入法把控制字符混进正文那条（硬规则 15）进 t3；
    ///  · 「同一个人对同一条评论的赞只能算一次」那条服务端判据，客户端这份镜像也进 t3。
    ///
    /// 这一层一个游戏类型都不碰，也不发任何请求。
    /// </summary>
    public static class PostKit
    {
        /// <summary>一条评论正文的硬上限（字符数）。与 Worker 那边同值，两边不一样就会出现「客户端收了、服务端丢了」。</summary>
        public const int MAX_BODY = 300;

        /// <summary>一次最多渲染多少条顶层评论（再多的话这一屏要滚到地老天荒，且 JSON 会白白胖起来）。</summary>
        public const int MAX_TOP = 200;

        /// <summary>一条评论下面最多挂多少条回复（服务端封顶同值；封顶是为了让一屏的 JSON 有上限）。</summary>
        public const int MAX_REPLIES = 50;

        // ---------------- 清洗 ----------------

        /// <summary>
        /// 洗一段玩家自由输入的正文（评论 / 回复都走这一条）。
        ///
        /// 四条都是**实测过的坑**，不是防御性洁癖：
        ///  · 控制字符：中文输入法会把 U+0000~U+001F 与 U+007F 混进字符串（硬规则 15），
        ///    带一个 U+0000 的正文写进 JSON 会让前端整块解析失败 —— 表现是「评论区整片空白」，
        ///    排障时最容易误判成网络问题；
        ///  · 换行只留 \n：\r 与 U+2028/U+2029 会让前端那一行的高度算歪（Cohtml 按 \n 折行）；
        ///  · 连续换行压成一个：玩家敲十下回车不该在别人的评论区里挖出十行空白；
        ///  · 长度：按**洗过之后**截，否则玩家贴一大段带格式的文本，洗掉控制字符之后其实没超，却被拒。
        /// </summary>
        /// <param name="max">上限；传 &lt;=0 用 <see cref="MAX_BODY"/>。</param>
        /// <returns>洗好的正文（可能为空串 = 什么都不该发）。</returns>
        public static string CleanComment(string raw, int max)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            if (max <= 0) max = MAX_BODY;

            StringBuilder sb = new StringBuilder(raw.Length < 1024 ? raw.Length : 1024);
            bool lastWasNewline = true;      // 开头就按「刚有过换行」处理：于是开头的换行天然被吃掉
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool newline = c == '\n' || c == '\u2028' || c == '\u2029';
                if (c == '\r' || c == '\uFEFF') continue;            // 回车丢掉（\n 留着就够）；BOM 丢掉
                if (newline)
                {
                    if (lastWasNewline) continue;                   // 连续的换行压成一个
                    sb.Append('\n');
                    lastWasNewline = true;
                    continue;
                }
                if (c < ' ' || c == '\u007F') continue;             // 其余控制字符直接丢
                sb.Append(c);
                lastWasNewline = false;
                if (sb.Length >= max) break;                        // 到顶就收：后面再洗也不会用
            }
            return TrimEdge(sb.ToString());
        }

        /// <summary>剃掉首尾的空白与换行（尾巴上那几个既不占字数也不给读者信息）。</summary>
        private static string TrimEdge(string s)
        {
            int start = 0, end = s.Length;
            while (start < end && IsEdgeSpace(s[start])) start++;
            while (end > start && IsEdgeSpace(s[end - 1])) end--;
            return start == 0 && end == s.Length ? s : s.Substring(start, end - start);
        }

        private static bool IsEdgeSpace(char c) { return c == ' ' || c == '\t' || c == '\n'; }

        // ---------------- 一条帖子（评论或回复）----------------

        /// <summary>
        /// 一条帖子。服务端存的就是这一串字段（Worker 的 KV 值），客户端这份是它的镜像。
        /// 用类而不是 struct：这里要在 List 里排序与挂子表，引用语义更省事也更好读。
        /// </summary>
        public sealed class Post
        {
            public string Id = string.Empty;         // 服务端给的 id（客户端跨帧引用只认它，不认数组下标：硬规则 11）
            public string ParentId = string.Empty;   // 空 = 顶层评论；非空 = 回复某条
            public string AuthorId = string.Empty;   // 与蓝图 authorId 同源那串（sha256 前 16）
            public string AuthorName = string.Empty; // 服务端存的名字快照（玩家改名之后老评论仍显示当时的名字）
            public string Body = string.Empty;       // 已过 CleanComment
            public string CreatedAt = string.Empty;  // ISO8601 UTC
            public int Likes;                        // **服务端算好的**点赞人数，客户端不自加
            public bool LikedByMe;                   // 服务端里这份答案里有没有我
            public bool Deleted;                     // 软删：删掉的只摘正文与作者，楼还在（回复的上下文不能塌）

            /// <summary>本条之下最近一次回复的时间（同点赞数时比这个）。由 <see cref="Arrange"/> 算，不来自服务端。</summary>
            public string LatestReplyAt = string.Empty;

            /// <summary>挂在本条下面的回复（时间升序）。顶层条目才有内容。</summary>
            public readonly List<Post> Replies = new List<Post>();
        }

        // ---------------- 排序（需求 3 点名那一条）----------------

        /// <summary>
        /// 把服务端给的扁平帖子列表组织成「顶层评论 + 各自的回复」，并按需求 3 那条排序：
        ///
        /// <code>点赞数降序 → 最近回复时间降序 → 本条创建时间降序</code>
        ///
        /// 三条的取舍（小红书 / 推特的通行做法，作者点名的就是这一套手感）：
        ///  · **点赞数第一**：有用的话先被看见；
        ///  · **最近回复时间第二**：同热度时把「还在聊」的那条顶上来，评论区才是活的 ——
        ///    只看创建时间的话，一张老蓝图下面昨天的新讨论会沉到最后；
        ///  · 创建时间做第三级：两条都没有回复且同赞时，给一个稳定的先后，
        ///    否则同输入两次排序可能不同（列表在玩家眼前跳位比排序差更糟）。
        /// 回复一律按**时间升序**挂在本条下面（对话要有先后读法），不受点赞影响。
        /// </summary>
        /// <param name="flat">服务端给的扁平列表（顶层 + 回复混在一起，靠 ParentId 分）。</param>
        /// <param name="nowUtc">兜底时间戳：条目缺 createdAt 时用（不让一条脏数据把整屏顺序带歪）。</param>
        /// <returns>排好序的顶层评论；回复挂在各自的 <see cref="Post.Replies"/> 里。</returns>
        public static List<Post> Arrange(IEnumerable<Post> flat, string nowUtc)
        {
            List<Post> top = new List<Post>();
            if (flat == null) return top;

            // 第一遍：按 id 建索引。回复指向一个不存在的 id 时**当顶层评论处理**而不是丢掉 ——
            // 服务端 tombstone（删掉的楼留骨架）与客户端缓存版本不一致是正常现象，丢帖比挂错位置严重。
            Dictionary<string, Post> byId = new Dictionary<string, Post>(StringComparer.Ordinal);
            List<Post> all = new List<Post>();
            foreach (Post p in flat)
            {
                if (p == null || string.IsNullOrEmpty(p.Id)) continue;
                if (p.Id.Length > 64) continue;               // 一个帖子 id 不该有 64 字符：脏数据，不进列表
                if (byId.ContainsKey(p.Id)) continue;         // 同 id 只留第一条（服务端不该出现，出现就是缓存串了）
                byId[p.Id] = p;
                all.Add(p);
            }

            // 第二遍：分顶层与回复
            foreach (Post p in all)
            {
                if (string.IsNullOrEmpty(p.ParentId)) { top.Add(p); continue; }
                Post parent;
                // 挂得上去的条件有三个：父条目存在、不是自己、而且**父条目本身是顶层评论**。
                // 第三条是「回复的回复」那条：Worker 那边把楼中楼压平成一轮（客户端不该收到二级），
                // 但缓存串了、旧版本数据、服务端改判都可能出现一条 parentId 指向另一条回复的帖子。
                // 那时候如果按原样挂上去，它就成了「回复的回复」—— 界面只渲染一层子表，
                // 这条帖子会**凭空消失**（比挂错位置严重得多：玩家发了句话，永远看不见）。
                // 所以当顶层处理：看得见、顺序也讲得通。
                if (byId.TryGetValue(p.ParentId, out parent) && parent != p
                    && string.IsNullOrEmpty(parent.ParentId)) parent.Replies.Add(p);
                else top.Add(p);                               // 孤儿回复 / 二级回复都当顶层（见上面两条理由）
            }

            // 回复按时间升序（同时刻按 id 稳定）；顺带把「最近回复时间」记到父条目上
            foreach (Post t in top)
            {
                if (t.Replies.Count == 0) continue;
                t.Replies.Sort((a, b) =>
                {
                    int c = string.CompareOrdinal(Ts(a), Ts(b));
                    return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
                });
                int last = t.Replies.Count - 1;
                t.LatestReplyAt = Ts(t.Replies[last]);
                if (t.Replies.Count > MAX_REPLIES)             // 封顶：多的那些不发界面（JSON 要有上限）
                    t.Replies.RemoveRange(0, t.Replies.Count - MAX_REPLIES);  // 留最新的（对话最新那段最有用）
            }

            // 顶层按需求那三条排
            top.Sort((a, b) =>
            {
                int c = b.Likes.CompareTo(a.Likes);                     // ① 点赞数降序
                if (c != 0) return c;
                c = string.CompareOrdinal(TsLatest(b), TsLatest(a));     // ② 最近回复时间降序
                if (c != 0) return c;
                c = string.CompareOrdinal(Ts(b), Ts(a));                 // ③ 本条创建时间降序
                if (c != 0) return c;
                return string.CompareOrdinal(a.Id, b.Id);                // ④ 稳定收尾，杜绝同输入不同输出
            });
            if (top.Count > MAX_TOP) top.RemoveRange(MAX_TOP, top.Count - MAX_TOP);
            return top;
        }

        /// <summary>时间戳读法：缺失/脏值一律当「最早」，绝不让一条脏数据把排序带歪。</summary>
        private static string Ts(Post p)
        {
            string s = p == null ? null : p.CreatedAt;
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }

        private static string TsLatest(Post p)
        {
            if (p == null) return string.Empty;
            if (!string.IsNullOrEmpty(p.LatestReplyAt)) return p.LatestReplyAt;
            return Ts(p);
        }

        // ---------------- 点赞的服务端镜像 ----------------

        /// <summary>
        /// 服务端存「每条蓝图的所有点赞 id」（需求 2 原话），界面要的是两份答案：
        /// 计数（去重之后的人数）与「我点过没有」。这一条把 id 名单算成这两份 ——
        /// 纯函数，好让 t3 钉住「同一个 id 出现两次只算一个人」（那是最容易写错的一格：
        /// 计数用名单长度而不是去重后的长度，连点就刷数字）。
        /// </summary>
        /// <param name="likerIds">服务端给的点赞人 id 名单（可能含重复，历史数据不保证）。</param>
        /// <param name="me">我的 user id（与 authorId 同源）。</param>
        /// <param name="likedByMe">我点过吗。</param>
        /// <returns>去重之后的点赞人数。</returns>
        public static int CountLikes(IEnumerable<string> likerIds, string me, out bool likedByMe)
        {
            likedByMe = false;
            if (likerIds == null) return 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in likerIds)
            {
                if (string.IsNullOrEmpty(id)) continue;
                if (!seen.Add(id)) continue;                   // 重复的 id 只算一个人
                if (string.Equals(id, me, StringComparison.Ordinal)) likedByMe = true;
            }
            return seen.Count;
        }

        // ---------------- 时间显示（评论区要有「3 分钟前」这种相对时间）----------------

        /// <summary>
        /// ISO8601 → 相对时间的**档位**（不是句子）：界面按 (数值, 单位) 去词典取那一格，
        /// 12 种语言的「X 分钟前」词形（单复数/格变化）都由词典管 —— 本层一个句子都不造。
        /// 未来时间/脏时间一律归 (0, "now")，绝不显示「-3 分钟前」。
        ///
        /// 单位令牌与 <see cref="BrowseKit.AgoParts"/> **逐字符同一套**（now / min / hour / day / month / year）：
        /// 那六个键在 12 个语种里都已经有了（AGO_MIN / AGO_HOUR …），自己另起一套名字（比如 minute）
        /// 就得再补 12×6 条一模一样的词条 —— 而词条这件事每加一套就必然出现「一边改了另一边没改」。
        /// </summary>
        public static bool RelativeTime(string isoUtc, DateTime nowUtc, out int n, out string unit)
        {
            n = 0; unit = "now";
            DateTime t;
            if (!BrowseKit.TryParseIso(isoUtc, out t)) return false;
            double sec = (nowUtc - t).TotalSeconds;
            if (sec < 0d) sec = 0d;                              // 客户端时钟比服务端快：按 0 算，不显示未来
            if (sec < 60d) { unit = "now"; return true; }
            if (sec < 3600d) { n = (int)(sec / 60d); unit = "min"; return true; }
            if (sec < 86400d) { n = (int)(sec / 3600d); unit = "hour"; return true; }
            if (sec < 2592000d) { n = (int)(sec / 86400d); unit = "day"; return true; }
            if (sec < 31536000d) { n = (int)(sec / 2592000d); unit = "month"; return true; }
            n = (int)(sec / 31536000d);
            if (n < 1) n = 1;
            unit = "year";
            return true;
        }
    }
}
