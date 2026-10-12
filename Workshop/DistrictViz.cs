using System;
using System.IO;
using Unity.Entities;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 「3D 面貌图」的生成管线（0.9.0 需求 10；v0.10.0 需求 15 + 审查 B3/B4/C3 重做调度与并发）。
    ///
    /// 玩家要的是：上传界面左边那块大图 = **所选市辖区的等距 3D 面貌**，全本地渲染；
    /// 「和3D面貌图一样」那颗按钮按下去，封面用的就是**这一张**（同一个文件、同一个 URL）。
    ///
    /// 四条纪律（README《性能红线》那一节）：
    ///  · **不在点击那一帧做重活**。<see cref="Request"/> 只记一个请求，真正的采集推到**下一帧**
    ///    的 <see cref="Tick"/>（由 UISystem 每帧调）。点上传按钮那一帧只改状态，界面立刻就开。
    ///  · **主线程只碰 ECS**。<c>DistrictCapture.Run</c> 要读四棵四叉树、必须主线程；
    ///    采完拿到的是纯托管的 <see cref="Bpc.CaptureModel"/>，于是**画图整段丢到后台线程** ——
    ///    那是纯字符串运算，Cohtml 主线程一帧都不占（审查 B3 之后这块地只采一次，换种子复用同一份）。
    ///  · **不每帧跑**。<see cref="Tick"/> 没有待办时立刻返回，一个算术都不做。
    ///  · **不白重画**（v0.10.0 R15，作者原话「渲染后不要自动重新渲染」）。
    ///    进表单走 <see cref="Ensure"/>：手上已经有一张**这块地的**、画完的、文件还在的图，就沿用它，
    ///    不再发起第二次采集/渲染；只有「没有图 / 换了区 / 玩家点换一幅」才重画（判据在 <see cref="Bpc.VizGate"/>，t3 钉着）。
    ///
    /// 种子：每次 <see cref="Request"/> 换一个新种子（需求原话「每次都是新的」），
    /// 种子决定相机方位 / 楼高 / 光照，而地形与路网一个字都不改 ——
    /// 变的只是怎么看这块地，不是这块地本身。
    ///
    /// 线程口径（v0.10.0 审查 C3/B4 之后写死）：
    ///  · 对外那四个字段（<see cref="Url"/> / <see cref="State"/> / <see cref="FilePath"/> / <see cref="Seed"/>）
    ///    与 <see cref="Version"/> 都是 **volatile**：写方是后台画图线程（在 <see cref="s_Lock"/> 内），
    ///    读方是主线程的 <c>GetState</c>（在锁外）。原先 <c>Version</c> 是一个普通 int，主线程可能读到
    ///    过期值 —— 表现就是界面停在「生成中」多几帧，与 0.5.0 修过的 <c>CatalogService._seq</c> 同病。
    ///  · 凡是对外的写都在锁内，**拆除路径也不例外**（B4：原先 <see cref="Shutdown"/> 的三行写在锁外）。
    /// </summary>
    public static class DistrictViz
    {
        // ---- 对外状态（桥层只读这几项，前端不自己攒）----

        /// <summary>当前这张图的 coui:// 地址（空 = 还没有）。volatile：后台写、主线程锁外读。</summary>
        public static volatile string Url = string.Empty;
        /// <summary>"none"（没选区）/ "wait"（在采）/ "ready" / "failed"。句子由前端按 slug 取词。</summary>
        public static volatile string State = "none";
        /// <summary>这一次的种子（诊断与 &lt;img&gt; 的 cache-buster 用）。</summary>
        public static volatile int Seed;

        /// <summary>这一张图在磁盘上的真实路径 —— 「和3D面貌图一样」按的就是它。</summary>
        public static volatile string FilePath = string.Empty;

        private static readonly object s_Lock = new object();

        // 待办：一个还没被 Tick 取走的请求
        private static bool s_Pending;
        private static Entity s_PendingEntity = Entity.Null;
        private static ulong s_PendingSeed;
        private static int s_Gen;

        // 待办请求所对应的那块地的**缓存键**（实体 + 环长 + 首点，与 DistrictGeometry.Cache 同判据）
        private static int s_PendingRing = -1;
        private static double s_PendingKeyX, s_PendingKeyZ;
        // 已经交到界面的那一张是从哪块地画出来的（R15 的「同一块地」判据）
        private static Entity s_ImgEntity = Entity.Null;
        private static int s_ImgRing = -1;
        private static double s_ImgKeyX, s_ImgKeyZ;

        private static volatile int s_VersionBacking;

        /// <summary>
        /// 世代号。每交出一份结果 +1。界面侧拿它当「要不要重发状态」的判据，
        /// 画图跑在后台线程 —— 不靠它的话，界面永远看不到画完那一刻。
        /// 写一律在 <see cref="s_Lock"/> 内（<c>Version++</c> 不是原子操作），读走 volatile 字段（C3）。
        /// </summary>
        public static int Version { get { return s_VersionBacking; } }

        private static void BumpVersionLocked() { s_VersionBacking = unchecked(s_VersionBacking + 1); }

        // 最近一次的种子序列：换一个就换一幅
        private static int s_SeedTick;

        // ---- 采集缓存（v0.10.0 B3）----
        //
        // 「换一幅」只换种子，这块地的数据一个字没变，可原先每次都重跑一遍 DistrictCapture.Run
        // （落叶四叉树 + 地形采样，主线程），连点五下就是主线程连卡五下（需求 8 的红线）。
        // 只留**一份**缓存（换区就整个丢掉），所以内存上界 = 一次采集的量，不会攒。
        //
        // 过期时间是这条缓存唯一的失真窗口：玩家在区内新盖了楼，两分钟内回表单看到的是上一份面貌。
        // 说清楚三件事：① 封面/预览图而已，**真正上传的那张蓝图走的是 Save() 里的全新采集**，不受这里影响；
        // ② 「换一幅」与「重开表单」都走得到重采（过期或换区）；③ 玩家手动改过区界 → 环长/首点必变 → 立刻重采。
        private static Bpc.CaptureModel s_CacheModel;
        private static Entity s_CacheEntity = Entity.Null;
        private static int s_CacheRing = -1;
        private static double s_CacheKeyX, s_CacheKeyZ;
        private static DateTime s_CacheUtc = DateTime.MinValue;
        private const double CACHE_SECONDS = 120d;

        private const string FILE_STEM = "viz";

        /// <summary>
        /// 要一张（新的）面貌图。**立刻返回**，重活留给下一帧的 <see cref="Tick"/>。
        /// 同一个区连点两次也算两次 —— 需求要的是「每次都生成一幅新的」（换种子，不换采集）。
        /// </summary>
        public static void Request(EntityManager em, Entity district)
        {
            int ring = -1; double kx = 0d, kz = 0d;
            if (em != null && district != Entity.Null)
            {
                try { DistrictGeometry.Signature(em, district, out ring, out kx, out kz); }
                catch (Exception) { ring = -1; }
            }

            lock (s_Lock)
            {
                s_Pending = true;
                s_PendingEntity = district;
                s_PendingRing = ring;
                s_PendingKeyX = kx;
                s_PendingKeyZ = kz;
                s_SeedTick = unchecked(s_SeedTick * 1103515245 + 12345);
                s_PendingSeed = NextSeed();
                s_Gen++;
                BumpVersionLocked();
                // 立刻把旧图收掉：宁可显示「生成中」，也不要留一张上一块地的图骗人（B4：写在锁内）
                Url = string.Empty;
                FilePath = string.Empty;
                State = "wait";
                s_ImgEntity = Entity.Null;      // 上一张图作废：R15 不许把它当成「这块地已经有了」
                s_ImgRing = -1;
            }

            // v0.10.0 B5：旧图文件此刻已经没人引用，连同上次会话的残留一起收走
            // （Request 由玩家点击触发，频率极低；此刻没有别的线程在写新文件，
            //   在飞线程自己的过期产物由它自己删）。前端 <img> 配了 onError，
            //   万一有一张还在加载就被删，界面退回「重新生成」而不是碎图。
            PruneOld();
        }

        /// <summary>
        /// 进表单 / 换区时**按需**要一张图（v0.10.0 R15）。
        /// 已经有一张「这块地的、画完的、文件还在」的图就什么都不做 —— 作者点名的那条
        /// 「渲染后不要自动重新渲染」「草稿箱点击不重新生成」就是这一句。
        /// </summary>
        public static void Ensure(EntityManager em, Entity district)
        {
            // 先把「手上这张图」那几项**整体**取成局部变量再判：
            // Entity 是 8 字节的结构，跨线程逐字段读理论上能读到撕裂的两半（一半新图一半旧图）。
            // 这把锁平时没人抢（只有画完那一刻与拆除路径会拿），一次点击拿一次，成本可以忽略。
            string state; string url; string fp;
            Entity imgEnt; int imgRing; double imgKeyX, imgKeyZ;
            lock (s_Lock)
            {
                state = State; url = Url; fp = FilePath;
                imgEnt = s_ImgEntity; imgRing = s_ImgRing; imgKeyX = s_ImgKeyX; imgKeyZ = s_ImgKeyZ;
            }

            int ring = -1; double kx = 0d, kz = 0d;
            bool same = false;
            if (em != null && district != Entity.Null && imgEnt != Entity.Null && imgEnt == district)
            {
                try
                {
                    if (DistrictGeometry.Signature(em, district, out ring, out kx, out kz))
                        same = ring == imgRing && kx == imgKeyX && kz == imgKeyZ;
                }
                catch (Exception) { same = false; }
            }

            bool hasUrl = !string.IsNullOrEmpty(url);
            // File.Exists 是一次盘上 stat，但它只在**玩家点击**这一次跑（不在每帧路径上），
            // 而省掉它的代价是「<img> 挂着一张已经不存在的文件」—— 那只能靠前端 onError 兜。
            bool file = !string.IsNullOrEmpty(fp) && Exists(fp);

            if (!Bpc.VizGate.NeedsImage(state, hasUrl, same, file)) return;
            Request(em, district);
        }

        /// <summary>换一幅（界面上那颗「换一幅」）：同一个区，换个种子重画。采集结果走缓存（B3）。</summary>
        public static void Regen(EntityManager em, Entity district)
        {
            Request(em, district);
        }

        /// <summary>删文件这种事不许把异常递给点击路径：读不到就当真没了（重画一幅的成本比一次报错便宜）。</summary>
        private static bool Exists(string path)
        {
            try { return File.Exists(path); }
            catch (Exception) { return false; }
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

        /// <summary>
        /// 每帧由 UISystem 调一次。没有待办就**立刻返回**（性能红线：不做每帧遍历）。
        /// 有待办才在这里决定「要不要重采」，然后开一条后台线程画图。
        /// </summary>
        public static void Tick(EntityManager em)
        {
            Entity target;
            ulong seed;
            int gen;
            int ring; double keyX, keyZ;
            lock (s_Lock)
            {
                if (!s_Pending) return;
                s_Pending = false;
                target = s_PendingEntity;
                seed = s_PendingSeed;
                gen = s_Gen;
                ring = s_PendingRing;
                keyX = s_PendingKeyX;
                keyZ = s_PendingKeyZ;
            }

            if (target == Entity.Null)
            {
                // B4：拆除/清空这一支也必须整体在锁内 —— 半把锁的写法让「读到 State=none 而 Url 还有值」成为可能
                lock (s_Lock)
                {
                    State = "none";
                    Url = string.Empty;
                    FilePath = string.Empty;
                    s_ImgEntity = Entity.Null;
                    s_ImgRing = -1;
                    BumpVersionLocked();
                }
                return;
            }

            // ---- 采集：同区界、没过期就用缓存那份（B3）----
            bool sameAsCache = s_CacheModel != null
                && s_CacheEntity == target && s_CacheRing == ring && s_CacheKeyX == keyX && s_CacheKeyZ == keyZ;
            bool expired = (DateTime.UtcNow - s_CacheUtc).TotalSeconds > CACHE_SECONDS;

            if (Bpc.VizGate.NeedsRecapture(s_CacheModel != null, sameAsCache, expired))
            {
                Bpc.CaptureModel fresh = null;
                try
                {
                    // 主线程重活：与「保存至草稿箱」走的是**同一条** DistrictCapture.Run，
                    // 不另写一份采集逻辑（两处各采一次 = 迟早对不上）。它返回的是纯托管对象。
                    var res = DistrictCapture.Run(target);
                    if (res != null && res.Ok) fresh = res.Model;
                }
                catch (Exception ex)
                {
                    BlueprintHubMod.log.Warn("3D 面貌图采集失败：" + ex.GetType().Name);
                }

                if (fresh != null)
                {
                    // 只留一份：换一块地直接整份丢掉，让上一块的地形/路网数据立刻可回收
                    s_CacheModel = fresh;
                    s_CacheEntity = target;
                    s_CacheRing = ring;
                    s_CacheKeyX = keyX;
                    s_CacheKeyZ = keyZ;
                    s_CacheUtc = DateTime.UtcNow;
                }
                else
                {
                    // 采不到（空区 / 没地形 / 超上限）：缓存作废，下面仍然给一幅画，不给一块空白
                    s_CacheModel = null;
                    s_CacheEntity = Entity.Null;
                    s_CacheRing = -1;
                }
            }

            Bpc.CaptureModel model = s_CacheModel;
            if (model == null) model = new Bpc.CaptureModel();

            StartDraw(model, seed, gen, target, ring, keyX, keyZ);
        }

        /// <summary>
        /// 把渲染丢到后台线程。画图是纯字符串运算，不碰 ECS，线程安全。
        /// 世代号在这里兜一道：玩家连点两次时，先发的那张**不许**盖掉后发的那张。
        /// </summary>
        private static void StartDraw(Bpc.CaptureModel model, ulong seed, int gen, Entity target, int ring, double keyX, double keyZ)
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
                    // 这张图归属哪块地记在这儿（R15 的「同一块地」判据只认交到界面那一张）
                    s_ImgEntity = string.IsNullOrEmpty(path) ? Entity.Null : target;
                    s_ImgRing = string.IsNullOrEmpty(path) ? -1 : ring;
                    s_ImgKeyX = keyX;
                    s_ImgKeyZ = keyZ;
                    BumpVersionLocked();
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
                // B4：这三行原先写在**锁外**，与后台画图线程的写形成竞争（读到 State=none 而 Url 还挂着旧图）。
                // 现在整体走与 Request/Tick 同一条路：对外字段的写全在 s_Gen 那一把锁里。
                Url = string.Empty;
                FilePath = string.Empty;
                State = "none";
                s_ImgEntity = Entity.Null;
                s_ImgRing = -1;
                BumpVersionLocked();
            }
            // 采集缓存跟着丢掉：卸载安全优先于「下次开面板快一点」，而且重开游戏本来就要重采
            s_CacheModel = null;
            s_CacheEntity = Entity.Null;
            s_CacheRing = -1;
            s_CacheUtc = DateTime.MinValue;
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
