using System;
using System.IO;
using Unity.Entities;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 「3D 面貌图」的生成管线（0.9.0 需求 10）。
    ///
    /// 玩家要的是：上传界面左边那块大图 = **所选市辖区的等距 3D 面貌**，全本地渲染；
    /// 每次从区面板点上传、或在上传界面重新选区，都要重新生成一幅；而且「和3D面貌图一样」
    /// 那颗按钮按下去，封面用的就是**这一张**。
    ///
    /// 三条纪律（README《性能红线》那一节）：
    ///  · **不在点击那一帧做重活**。<see cref="Request"/> 只记一个请求，真正的采集推到**下一帧**
    ///    的 <see cref="Tick"/>（由 UISystem 每帧调）。点上传按钮那一帧只改状态，界面立刻就开。
    ///  · **主线程只碰 ECS**。<c>DistrictCapture.Run</c> 要读四棵四叉树、必须主线程；
    ///    采完拿到的是纯托管的 <see cref="Bpc.CaptureModel"/>，于是**画图整段丢到后台线程** ——
    ///    那是纯字符串运算，Cohtml 主线程一帧都不占。
    ///  · **不每帧跑**。<see cref="Tick"/> 没有待办时立刻返回，一个算术都不做。
    ///
    /// 种子：每次 <see cref="Request"/> 换一个新种子（需求原话「每次都是新的」），
    /// 种子决定相机方位 / 楼高 / 光照，而地形与路网一个字都不改 ——
    /// 变的只是怎么看这块地，不是这块地本身。
    /// </summary>
    public static class DistrictViz
    {
        // ---- 对外状态（桥层只读这几项，前端不自己攒）----

        /// <summary>当前这张图的 coui:// 地址（空 = 还没有）。</summary>
        public static string Url = string.Empty;
        /// <summary>"none"（没选区）/ "wait"（在采）/ "ready" / "failed"。句子由前端按 slug 取词。</summary>
        public static string State = "none";
        /// <summary>这一次的种子（诊断用；界面上不显示）。</summary>
        public static int Seed;

        /// <summary>这一张图在磁盘上的真实路径 —— 「和3D面貌图一样」按的就是它。</summary>
        public static string FilePath = string.Empty;

        private static readonly object s_Lock = new object();

        // 待办：一个还没被 Tick 取走的请求
        private static bool s_Pending;
        private static Entity s_PendingEntity = Entity.Null;
        private static ulong s_PendingSeed;
        private static int s_Gen;

        /// <summary>
        /// 世代号。每交出一份结果 +1。界面侧拿它当「要不要重发状态」的判据，
        /// 画图跑在后台线程 —— 不靠它的话，界面永远看不到画完那一刻。
        /// </summary>
        public static int Version;

        // 最近一次的种子序列：换一个就换一幅
        private static int s_SeedTick;

        private const string FILE_STEM = "viz";

        /// <summary>
        /// 要一张（新的）面貌图。**立刻返回**，重活留给下一帧的 <see cref="Tick"/>。
        /// 同一个区连点两次也算两次 —— 需求要的是「每次都生成一幅新的」。
        /// </summary>
        public static void Request(Entity district)
        {
            lock (s_Lock)
            {
                s_Pending = true;
                s_PendingEntity = district;
                s_SeedTick = unchecked(s_SeedTick * 1103515245 + 12345);
                s_PendingSeed = NextSeed();
                s_Gen++;
                Version++;
            }
            // 立刻把旧图收掉：宁可显示「生成中」，也不要留一张上一块地的图骗人
            Url = string.Empty;
            FilePath = string.Empty;
            State = "wait";
            // v0.10.0 B5：旧图文件此刻已经没人引用，连同上次会话的残留一起收走
            // （Request 由玩家点击触发，频率极低；此刻没有别的线程在写新文件，
            //   在飞线程自己的过期产物由它自己删）。前端 <img> 配了 onError，
            //   万一有一张还在加载就被删，界面退回「重新生成」而不是碎图。
            PruneOld();
        }

        /// <summary>换一幅（界面上那颗「换一幅」）：同一个区，换个种子重画。</summary>
        public static void Regen(Entity district)
        {
            Request(district);
        }

        private static ulong NextSeed()
        {
            unchecked
            {
                uint t = (uint)Environment.TickCount;
                ulong s = ((ulong)t << 20) ^ (ulong)(uint)s_SeedTick ^ ((ulong)s_Gen * 0x9E3779B97F4A7C15UL);
                return s == 0UL ? 1UL : s;
            }
        }

        private static void SetBlank()
        {
            Url = string.Empty;
            FilePath = string.Empty;
            State = "wait";
        }

        /// <summary>
        /// 每帧由 UISystem 调一次。没有待办就**立刻返回**（性能红线：不做每帧遍历）。
        /// 有待办才在这里同步跑一次采集，然后开一条后台线程画图。
        /// </summary>
        public static void Tick(EntityManager em)
        {
            Entity target;
            ulong seed;
            int gen;
            lock (s_Lock)
            {
                if (!s_Pending) return;
                s_Pending = false;
                target = s_PendingEntity;
                seed = s_PendingSeed;
                gen = s_Gen;
            }

            if (target == Entity.Null)
            {
                State = "none";
                Url = string.Empty;
                FilePath = string.Empty;
                Version++;
                return;
            }

            Bpc.CaptureModel model = null;
            try
            {
                // 主线程重活：与「保存至草稿箱」走的是**同一条** DistrictCapture.Run，
                // 不另写一份采集逻辑（两处各采一次 = 迟早对不上）。它返回的是纯托管对象。
                var res = DistrictCapture.Run(target);
                if (res != null && res.Ok) model = res.Model;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("3D 面貌图采集失败：" + ex.GetType().Name);
            }

            // 采不到（空区 / 没地形 / 超上限）：仍然给一幅画，不给一块空白
            if (model == null) model = new Bpc.CaptureModel();

            StartDraw(model, seed, gen);
        }

        /// <summary>
        /// 把渲染丢到后台线程。画图是纯字符串运算，不碰 ECS，线程安全。
        /// 世代号在这里兜一道：玩家连点两次时，先发的那张**不许**盖掉后发的那张。
        /// </summary>
        private static void StartDraw(Bpc.CaptureModel model, ulong seed, int gen)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string svg = null;
                try { svg = Bpc.VizSvg.Build(model, seed); }
                catch (Exception ex) { BlueprintHubMod.log.Warn("3D 面貌图渲染失败：" + ex.GetType().Name); }

                string path = string.Empty;
                if (!string.IsNullOrEmpty(svg))
                {
                    try
                    {
                        LocalLibrary.EnsureDirs();
                        // 名字带种子：同一张图可以复用，且**不同种子一定不同文件**（<img> 会重取）
                        path = Path.Combine(LocalLibrary.TempDir, FILE_STEM + "-" + seed.ToString("x16") + ".svg");
                        File.WriteAllText(path, svg);
                    }
                    catch (Exception ex) { BlueprintHubMod.log.Warn("3D 面貌图落盘失败：" + ex.GetType().Name); path = string.Empty; }
                }

                lock (s_Lock)
                {
                    if (gen != s_Gen)
                    {
                        // 已经有更新的请求了：这张是过期的，删掉自己那份就完事
                        if (!string.IsNullOrEmpty(path)) { try { File.Delete(path); } catch (Exception) { } }
                        return;
                    }
                    FilePath = path;
                    Url = string.IsNullOrEmpty(path) ? string.Empty : "coui://" + LocalLibrary.CoverHost + "/" + Path.GetFileName(path);
                    State = string.IsNullOrEmpty(path) ? "failed" : "ready";
                    Seed = unchecked((int)(seed & 0x7FFFFFFFUL));
                    Version++;
                }
            }, null);
        }

        /// <summary>清掉缓存的图与在飞任务（OnDestroy / OnDispose 调，卸载安全那一节的要求）。</summary>
        public static void Shutdown()
        {
            lock (s_Lock)
            {
                s_Pending = false;
                s_PendingEntity = Entity.Null;
                s_Gen++;
                Version++;
            }
            Url = string.Empty;
            FilePath = string.Empty;
            State = "none";
        }

        /// <summary>把临时目录里上一轮留下的 viz-*.svg 删掉（别让 %TEMP% 一天天涨）。
        /// 调用点：<see cref="Request"/>（新请求发出时旧图与残留一并收走）与 UISystem 开机 PurgeTemp。</summary>
        public static void PruneOld()
        {
            try
            {
                if (!Directory.Exists(LocalLibrary.TempDir)) return;
                string keep = string.IsNullOrEmpty(FilePath) ? string.Empty : Path.GetFileName(FilePath);
                string[] files = Directory.GetFiles(LocalLibrary.TempDir, FILE_STEM + "-*.svg");
                for (int i = 0; i < files.Length; i++)
                {
                    if (string.Equals(Path.GetFileName(files[i]), keep, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(files[i]); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }
    }
}