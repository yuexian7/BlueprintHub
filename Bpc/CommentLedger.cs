using System;
using System.Collections.Generic;
using System.Globalization;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.13.0 需求 4：「我评论的」那一栏的账本逻辑（纯函数，一个游戏类型都不碰 —— 硬规则 14）。
    ///
    /// 作者原话：「个人页的草稿箱板块就去掉吧，左边是『我发布的』，右边是『我评论的』
    /// （可以点击评论前往评论的蓝图界面）。」
    ///
    /// <b>为什么是「本机账本」而不是问服务器要</b>：评论的**真值**在 Worker 的 KV 里，
    /// 但它按 bpId 分键存（<c>post/&lt;bpId&gt;</c>），没有「按用户列出我评论过的蓝图」这条读接口；
    /// 而客户端手里没有任何能写仓库/能查询的凭据（硬约束，见 README）。所以这一栏记的是
    /// 「**这台机器**上我发过评论的那些蓝图」—— 与点赞账本、套用账本是同一种东西：
    /// 本机事实，不外发，也不假装是服务器那份。
    ///
    /// 与详情页评论区的关系：进详情页时仍然向 Worker 拉那一张的真值（`WorkshopWrite.FetchRead`），
    /// 所以「我评论过这张」这条导航只是入口，**数字与正文永远以服务器回的那份为准**。
    /// 账本里存的正文只是给这一栏做一句摘要（服务器那边删了/改了不影响这里跳转）。
    ///
    /// 三条纪律：
    ///  · **按 bpId 去重**，同一张蓝图评论多次只留一行（记住最后一次的句子与时间）；
    ///  · **上限封顶**（<see cref="MAX_ROWS"/>），超了丢最旧的 —— 这一栏不是档案柜；
    ///  · **时间用 ISO8601 存**，展示时的「3 天前」由 <see cref="BrowseKit.AgoParts"/> 算（与卡片同一条口径）。
    /// </summary>
    public static class CommentLedger
    {
        /// <summary>最多记多少张。个人页那一栏一屏放得下十来行，50 条足够翻很久。</summary>
        public const int MAX_ROWS = 50;

        /// <summary>摘要最多留多少字符（多留一点：中文一句话往往 20~30 字）。</summary>
        public const int MAX_BODY_CHARS = 120;

        /// <summary>一行：哪张蓝图、最后一句说了什么、什么时候说的。</summary>
        public sealed class Entry
        {
            public string BpId = string.Empty;
            public string Body = string.Empty;
            public string At = string.Empty;        // ISO8601 UTC（与 meta/createdAt 同形状）

            public Entry Clone()
            {
                return new Entry { BpId = BpId, Body = Body, At = At };
            }
        }

        /// <summary>把正文压成一行摘要：折叠空白、砍掉控制字符、超长截断加省略号（用 ASCII 的 ...，字形门禁那一条）。</summary>
        public static string Summarize(string body)
        {
            if (string.IsNullOrEmpty(body)) return string.Empty;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(body.Length);
            bool space = false;
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (c < 0x20 || c == 0x7f) c = ' ';               // 控制字符（中文输入法会混进来）
                if (c == ' ' || c == '\t')
                {
                    if (!space && sb.Length > 0) sb.Append(' ');
                    space = true;
                    continue;
                }
                space = false;
                sb.Append(c);
                if (sb.Length >= MAX_BODY_CHARS) { sb.Append("..."); break; }
            }
            return sb.ToString().Trim();
        }

        /// <summary>
        /// 记一条「我在这张蓝图下说过话」。同 bpId 覆盖旧行并**提到最前面**（最近说过的排前面）。
        /// 返回被改动的列表本身（就地改，调用方负责落盘）—— 这个函数不碰磁盘、不碰时间，
        /// <paramref name="isoNow"/> 由调用方给，于是「同一输入同一输出」，t3 能按格子钉。
        /// </summary>
        public static void Upsert(List<Entry> rows, string bpId, string body, string isoNow)
        {
            if (rows == null || string.IsNullOrEmpty(bpId)) return;
            for (int i = rows.Count - 1; i >= 0; i--)
                if (rows[i] != null && rows[i].BpId == bpId) rows.RemoveAt(i);

            if (rows.Count >= MAX_ROWS) rows.RemoveRange(MAX_ROWS - 1, rows.Count - (MAX_ROWS - 1));
            rows.Insert(0, new Entry { BpId = bpId, Body = Summarize(body), At = isoNow ?? string.Empty });
        }

        /// <summary>那条蓝图从账本里摘掉（我把评论删了、或我把这张蓝图下架了）。</summary>
        public static bool Remove(List<Entry> rows, string bpId)
        {
            if (rows == null || string.IsNullOrEmpty(bpId)) return false;
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                if (rows[i] == null || rows[i].BpId != bpId) continue;
                rows.RemoveAt(i);
                return true;
            }
            return false;
        }

        /// <summary>
        /// 读盘过滤：脏行一律丢掉（bpId 形状不对、没有时间、重复）。
        /// 读侧必须**抗脏**（硬规则 8 的同一条口径）：这文件是玩家盘上的，坏一行不该让整栏消失。
        /// </summary>
        public static List<Entry> Sanitize(IEnumerable<Entry> raw)
        {
            List<Entry> rows = new List<Entry>();
            if (raw == null) return rows;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Entry e in raw)
            {
                if (e == null || string.IsNullOrEmpty(e.BpId)) continue;
                if (!BlueprintId.IsValid(e.BpId)) continue;
                if (!seen.Add(e.BpId)) continue;
                if (rows.Count >= MAX_ROWS) break;
                rows.Add(new Entry
                {
                    BpId = e.BpId,
                    Body = Summarize(e.Body),
                    At = e.At ?? string.Empty,
                });
            }
            return rows;
        }

        /// <summary>落盘用的条目序列（只写三个字段，别把整份结构照搬进 JSON —— 那会把将来新增的字段漏掉）。</summary>
        public static string FormatIso(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }
    }
}
