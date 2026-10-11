using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using BlueprintHub.Systems.UI;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 0.9.0 需求 8：面板**内部**的截图选择器。
    ///
    /// 作者实机报的是「点上传封面/截图，打开的是外部的文件夹」—— 0.8.0 走的是
    /// <c>Game.UI.Editor.DirectoryBrowserPanel</c>，那是编辑器 Photo Mode 的文件浏览器：
    /// 零售版（非编辑器）里它的注册与样式都不保证，玩家看到的就是一个和游戏 UI 两套皮的文件树。
    /// 这一版改成在**我们自己的面板里**列游戏截图目录：
    ///
    ///  · 目录只扫 <c>persistentDataPath/Screenshots</c>（F12 / Photo Mode 落盘的那一处），
    ///    不递归、不碰别的目录 —— 玩家机器上别处的照片与我们无关（隐私口径，0.8.0 起就没变）；
    ///  · 扫描在 ThreadPool 上跑（性能红线：目录 IO 绝不进主线程帧里），结果写进字段后只 bump；
    ///  · 条目上限 200：截图攒了几千张的玩家也存在，一屏画不下、每帧 JSON 也背不动，
    ///    超过就只给最新的 200 张并在界面上说一句「只显示最新 200 张」；
    ///  · 点一行 = 立刻走 UploadService.AddShot 那条已有的收件路（拷贝进临时目录、出缩略图、
    ///    超限给原因键）—— 选择器自己**不**复制文件、不攒第二份状态。
    ///
    /// 「从别处选」那条路保留：DirectoryBrowserPanel 在零售版能用就用，不能用也不堵死玩家
    /// （照片存在哪是玩家的事），两条路收进同一个 AddShot。
    /// </summary>
    public static class ShotPicker
    {
        public struct Entry
        {
            public string Name;      // 文件名（不含路径；界面上只画名字，路径不进 JSON）
            public string Path;      // 完整路径：只用来喂 AddShot，**不**发给前端
            public long Bytes;
            public long MtimeMs;     // Unix 毫秒：排序与「多久以前」都用它
        }

        private static readonly object s_Lock = new object();
        private static List<Entry> s_Items = new List<Entry>();
        private static string s_Dir = string.Empty;
        private static string s_Err = string.Empty;     // "" = 正常；"missing" = 目录不存在；"io" = 读失败
        private static bool s_Scanning;
        private static int s_Gen;                        // 代际号：只接受最新一次扫描的结果
        private static int s_Total;                      // 目录里合格文件的总数（可能 > 条目上限）

        /// <summary>条目上限：超过只留最新的这么多张。一屏画得下、JSON 背得动的量级。</summary>
        public const int MAX_ENTRIES = 200;

        public static List<Entry> Items { get { lock (s_Lock) return s_Items; } }
        public static string Dir { get { lock (s_Lock) return s_Dir; } }
        public static string Err { get { lock (s_Lock) return s_Err; } }
        public static int Total { get { lock (s_Lock) return s_Total; } }
        public static bool Scanning { get { lock (s_Lock) return s_Scanning; } }

        /// <summary>游戏截图目录：F12 与 Photo Mode 都落在 persistentDataPath/Screenshots。</summary>
        public static string ScreenshotsDir()
        {
            try { return Path.Combine(UnityEngine.Application.persistentDataPath, "Screenshots"); }
            catch (Exception) { return string.Empty; }
        }

        /// <summary>
        /// 打开选择器时调一次：目录没变且已有结果就直接复用（不重复扫）；
        /// 变了或还没有就起一次后台扫描。重复调用不会叠扫描（s_Scanning 挡着）。
        /// </summary>
        public static void Refresh()
        {
            string dir = ScreenshotsDir();
            lock (s_Lock)
            {
                if (s_Scanning) return;
                if (dir.Length > 0 && dir == s_Dir && s_Items.Count > 0 && s_Err.Length == 0) return;
                s_Scanning = true;
                s_Err = string.Empty;
                int gen = ++s_Gen;
                ThreadPool.QueueUserWorkItem(_ => Scan(dir, gen));
            }
        }

        private static void Scan(string dir, int gen)
        {
            List<Entry> found = new List<Entry>();
            string err = string.Empty;
            try
            {
                if (dir.Length == 0 || !Directory.Exists(dir)) err = "missing";
                else
                {
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f);
                        if (string.IsNullOrEmpty(ext)) continue;
                        ext = ext.ToLowerInvariant();
                        if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") continue;
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            if (fi.Length <= 0L) continue;
                            found.Add(new Entry
                            {
                                Name = fi.Name,
                                Path = f,
                                Bytes = fi.Length,
                                MtimeMs = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                            });
                        }
                        catch (Exception) { /* 单个文件读不到属性：跳过它，不影响整列 */ }
                    }
                }
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("截图目录扫描: " + ex.GetType().Name);
                err = "io";
            }

            // 最新的在前：玩家要的多半是刚拍的那几张。超过上限就截断（界面上说清楚截了）
            found.Sort((a, b) => b.MtimeMs.CompareTo(a.MtimeMs));
            int total = found.Count;
            if (found.Count > MAX_ENTRIES) found.RemoveRange(MAX_ENTRIES, found.Count - MAX_ENTRIES);

            lock (s_Lock)
            {
                if (gen != s_Gen) return;                 // 有更新的扫描在跑：这一次的结果丢掉
                s_Items = found;
                s_Dir = dir;
                s_Err = err;
                s_Total = total;
                s_Scanning = false;
            }
            BlueprintHubUISystem.BumpIfAny();
        }

        /// <summary>
        /// 点了一行：按序号取条目喂给已有的收件路。返回 AddShot 的原因键（空串 = 成功）。
        /// 序号越界 / 文件已被玩家删掉 = "bad-file"，界面照旧说人话。
        /// </summary>
        public static string Pick(int index, bool cover)
        {
            Entry e;
            lock (s_Lock)
            {
                if (index < 0 || index >= s_Items.Count) return "bad-file";
                e = s_Items[index];
            }
            string err = UploadService.AddShot(e.Path, cover);
            // 选走之后这一行还在不在列表里无所谓：列表是目录的快照，下次打开会重扫。
            return err;
        }

        /// <summary>给 JSON 用的「多久以前」天数（0 = 今天）；前端只拿数字，句子走词条。</summary>
        public static int DaysAgo(long mtimeMs)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long d = (now - mtimeMs) / 86400000L;
            return d < 0L ? 0 : (d > 999L ? 999 : (int)d);
        }

        /// <summary>字节数 → KB 字符串（界面那一列小字）。</summary>
        public static string Kb(long bytes)
        {
            return (bytes / 1024L).ToString(CultureInfo.InvariantCulture) + " KB";
        }
    }
}
