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

        private static readonly object s_Gate = new object();
        private static List<Row> s_Rows = new List<Row>();
        private static long s_Bytes;
        private static int s_Gen;
        private static int _running;
        private static DateTime s_LastUtc = DateTime.MinValue;
        private static CancellationTokenSource s_Cts;

        /// <summary>一行草稿。字段在后台构造完，通过 volatile 的列表引用发布给主线程。</summary>
        public sealed class Row
        {
            public string BpId = string.Empty;
            public string Name = string.Empty;
            public string Category = string.Empty;
            public string Path = string.Empty;
            public long Bytes;
            public string CreatedAt = string.Empty;
            public int Missing;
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

            if (gen == Volatile.Read(ref s_Gen) && !token.IsCancellationRequested)
            {
                lock (s_Gate) { s_Rows = rows; s_Bytes = bytes; }
                BlueprintHubUISystem.BumpIfAny();
            }
            Interlocked.Exchange(ref _running, 0);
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
                r.Category = cats.A().Count > 0 ? cats.At(0).S(string.Empty) : string.Empty;
                r.CreatedAt = ShortDate(v.Str("createdAt"));
                r.Missing = v.Arr("missing").A().Count;
                r.Path = dir;
                r.Bytes = DirBytes(dir);
                return r;
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("draft " + dir + ": " + ex.GetType().Name); return null; }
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
            lock (s_Gate) { s_Rows = new List<Row>(); s_Bytes = 0L; }
        }
    }
}
