using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// v0.13.0 需求 4：「我评论的」那一栏的**本机账本**（<c>state/my-comments.json</c>）。
    ///
    /// 纯逻辑（去重 / 封顶 / 清洗）在 <see cref="CommentLedger"/>，那一份能离线测；
    /// 这一份只负责「读一次、写回、线程安全、给桥层一行快照」，与 <c>ApplyLedger</c> 同一个形状。
    ///
    /// 什么时候写：
    ///  · 发出一条评论/回复**成功之后**（<see cref="Note"/>，由 WorkshopWrite.ApplyResult 调）——
    ///    发失败不留痕，否则这一栏会长出「我根本没发出去过」的行；
    ///  · 删掉自己的评论且那张蓝图下再没有我的评论时（<see cref="Forget"/>），由对应回执调。
    ///
    /// 什么时候读：只在写盘后 / 模组装载时。桥层拿的是内存里那份引用，不扫盘（性能红线）。
    /// </summary>
    public static class MyComments
    {
        private static readonly object s_gate = new object();
        private static List<CommentLedger.Entry> s_rows = new List<CommentLedger.Entry>();
        private static int s_loaded;

        /// <summary>当前快照（只读用；调用方不许改这份列表）。</summary>
        public static List<CommentLedger.Entry> Rows
        {
            get { EnsureLoaded(); lock (s_gate) return s_rows; }
        }

        private static void EnsureLoaded()
        {
            if (Volatile.Read(ref s_loaded) != 0) return;
            lock (s_gate)
            {
                if (s_loaded != 0) return;
                s_rows = Load();
                Volatile.Write(ref s_loaded, 1);
            }
        }

        private static List<CommentLedger.Entry> Load()
        {
            List<CommentLedger.Entry> raw = new List<CommentLedger.Entry>();
            try
            {
                string text = LocalLibrary.ReadText(LocalLibrary.MyCommentsFile);
                if (string.IsNullOrEmpty(text)) return new List<CommentLedger.Entry>();
                JsonValue root;
                string err;
                if (!Json.TryParse(text, out root, out err) || !root.IsObject) return new List<CommentLedger.Entry>();
                foreach (JsonValue e in root.Arr("items").A())
                {
                    if (e == null || !e.IsObject) continue;
                    raw.Add(new CommentLedger.Entry
                    {
                        BpId = e.Str("bpId"),
                        Body = e.Str("body"),
                        At = e.Str("at"),
                    });
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments 读: " + ex.GetType().Name); }
            return CommentLedger.Sanitize(raw);
        }

        /// <summary>记一条：我在这张蓝图下说了话。写盘丢线程池（这里可能被后台线程调）。</summary>
        public static void Note(string bpId, string body)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return;
            EnsureLoaded();
            lock (s_gate)
            {
                CommentLedger.Upsert(s_rows, bpId, body, CommentLedger.FormatIso(DateTime.UtcNow));
            }
            SaveAsync();
        }

        /// <summary>摘掉一张（我把评论删了 / 我把这张下架了 / 服务端说那张没了）。</summary>
        public static void Forget(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            EnsureLoaded();
            bool changed;
            lock (s_gate) changed = CommentLedger.Remove(s_rows, bpId);
            if (changed) SaveAsync();
        }

        /// <summary>退出登录：整栏清空（评论是账号侧的东西，与署名同一条口径）。</summary>
        public static void Clear()
        {
            lock (s_gate) s_rows = new List<CommentLedger.Entry>();
            Volatile.Write(ref s_loaded, 1);
            try { LocalLibrary.DeleteQuiet(LocalLibrary.MyCommentsFile); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments 删: " + ex.GetType().Name); }
        }

        /// <summary>某一栏要的「那几张蓝图」的 id 清单（桥层按它去目录里挑卡片数据）。</summary>
        public static List<string> Ids()
        {
            List<string> ids = new List<string>();
            lock (s_gate)
                for (int i = 0; i < s_rows.Count; i++)
                    if (s_rows[i] != null && !string.IsNullOrEmpty(s_rows[i].BpId)) ids.Add(s_rows[i].BpId);
            return ids;
        }

        public static string BodyOf(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return string.Empty;
            lock (s_gate)
                for (int i = 0; i < s_rows.Count; i++)
                    if (s_rows[i] != null && s_rows[i].BpId == bpId) return s_rows[i].Body ?? string.Empty;
            return string.Empty;
        }

        public static string AtOf(string bpId)
        {
            if (string.IsNullOrEmpty(bpId)) return string.Empty;
            lock (s_gate)
                for (int i = 0; i < s_rows.Count; i++)
                    if (s_rows[i] != null && s_rows[i].BpId == bpId) return s_rows[i].At ?? string.Empty;
            return string.Empty;
        }

        private static void SaveAsync()
        {
            try { ThreadPool.QueueUserWorkItem(_ => SaveNow()); }
            catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments 排队: " + ex.GetType().Name); }
        }

        /// <summary>同步落盘（退出/卸载那条路要确定性，<see cref="SaveAsync"/> 是给评论回执用的）。</summary>
        public static void SaveNow()
        {
            try
            {
                List<CommentLedger.Entry> copy;
                lock (s_gate) copy = new List<CommentLedger.Entry>(s_rows);
                JsonWriter w = new JsonWriter();
                w.BeginObj();
                w.Num("schemaVersion", 1);
                w.BeginArr("items");
                for (int i = 0; i < copy.Count; i++)
                {
                    CommentLedger.Entry e = copy[i];
                    if (e == null || string.IsNullOrEmpty(e.BpId)) continue;
                    w.BeginObj();
                    w.Str("bpId", e.BpId);
                    w.Str("body", e.Body ?? string.Empty);
                    w.Str("at", e.At ?? string.Empty);
                    w.End();
                }
                w.End();
                w.End();
                LocalLibrary.EnsureDirs();
                LocalLibrary.WriteText(LocalLibrary.MyCommentsFile, w.Finish());
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("my-comments 写: " + ex.GetType().Name); }
        }
    }
}
