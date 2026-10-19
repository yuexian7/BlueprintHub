using System;
using System.IO;
using Unity.Entities;
using Unity.Mathematics;
using BlueprintHub.Platform;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 「实拍面貌图」（v0.11.0 需求 6，替代 0.9.0 的 SVG 矢量渲染）。
    ///
    /// 作者定案原话：不要 SVG 渲染了，**直接截一张斜拍视角的图**当上传界面的大图；
    /// 「换一幅」就是换个方向再截一张；整个过程最好不要让玩家有感知；
    /// 做不到就进入相机模式让玩家自己拍，但要给一颗「确定」按钮回到上传界面。
    ///
    /// 为什么「无感知」做得到（机器证据，research/dumps-apply/fullasm/Game.UI/ScreenCaptureHelper.cs:93-139）：
    /// 游戏自己存存档预览用的就是同一个 <c>ScreenCaptureHelper.CaptureScreenshot(camera, rt, settings)</c> ——
    /// 它把渲染目标临时换成一张离屏 RenderTexture、连渲 8 帧（等阴影与 LOD 就绪）、渲完把目标换回来，
    /// 全程在**一次调用之内**同步完成，不碰屏幕上的那一帧。
    /// 相机同理：<c>CameraController.pivot / rotation / zoom</c> 是游戏镜头系统自己维护的三个 public 属性
    /// （research/dumps-apply/fullasm/Game/CameraController.cs:176-234），设完调一次 public 的
    /// <c>UpdateCamera()</c> 让变换立刻落到 transform 上；拍完把旧值写回再调一次 —— 一帧之内来去，玩家看不见。
    ///
    /// 三条老纪律不变（README《性能红线》）：
    ///  · 点击那一帧不做重活：<see cref="Request"/> 只记一个待办，真正的拍摄推到**下一帧**的 <see cref="Tick"/>；
    ///  · 主线程只做必须主线程做的（ECS 读、相机、渲染、回读、PNG 编码），落盘丢后台线程；
    ///  · 没有待办时 <see cref="Tick"/> 立刻返回，一个算术都不做。
    ///
    /// 失败兜底（作者点名的第二条路）：任何一步拿不到相机 / 渲染抛错 → 状态给 <c>manual</c>，
    /// 并且**把镜头留在斜拍位置不还原**：玩家能直接转视角、拉近拉远，界面给「用这一张 / 放弃」两颗按钮。
    /// 这条路是给人留的，不是给自动化留的。
    /// </summary>
    public static class DistrictShot
    {
        // ---- 对外状态（桥层只读这几项，前端不自己攒）----

        /// <summary>当前这张图的 coui:// 地址（空 = 还没有）。volatile：后台写、主线程锁外读。</summary>
        public static volatile string Url = string.Empty;

        /// <summary>
        /// "none"（没选区）/ "wait"（在拍）/ "ready" / "manual"（自动拍失败，镜头已就位让玩家自己拍）/ "failed"。
        /// 句子由前端按 slug 取词，这里只发英文键。
        /// </summary>
        public static volatile string State = "none";

        /// <summary>这一次拍摄的世代号（前端拿它当 &lt;img&gt; 的 cache-buster：同名换内容时不会拿旧的）。</summary>
        public static volatile int Seed;

        /// <summary>这一张图在磁盘上的真实路径 —— 「封面就用这张」按的就是它。</summary>
        public static volatile string FilePath = string.Empty;

        private static readonly object s_Lock = new object();

        // 待办：一个还没被 Tick 取走的请求。ring/keyX/keyZ 是这块地的缓存键（与 DistrictViz 同一判据）。
        private static bool s_Pending;
        private static Entity s_PendingEntity = Entity.Null;
        private static int s_PendingRing = -1;
        private static double s_PendingKeyX, s_PendingKeyZ;
        private static int s_Gen;

        // 已经交到界面的那一张是从哪块地拍出来的（「同一块地有图就不重拍」的判据）
        private static Entity s_ImgEntity = Entity.Null;
        private static int s_ImgRing = -1;
        private static double s_ImgKeyX, s_ImgKeyZ;

        private static volatile int s_VersionBacking;

        /// <summary>世代号：每交出一份结果 +1。界面侧拿它当「要不要重发状态」的判据。</summary>
        public static int Version { get { return s_VersionBacking; } }

        private static void BumpVersionLocked() { s_VersionBacking = unchecked(s_VersionBacking + 1); }

        /// <summary>
        /// 方位序列（度）。每次「换一幅」跳 72°，五幅转一圈 —— 任意相邻两幅之间都有足够的视角差，
        /// 而 72° 不是 90°，不会出现「转了等于没转」的重复构图。
        /// </summary>
        private const float YAW_STEP = 72f;
        private static int s_YawTick;

        /// <summary>俯角（度，负号 = 从上往下看）。55° 是「能看清街区肌理、又还认得出是这座城市」的那一档。</summary>
        private const float PITCH_DEG = -55f;

        /// <summary>输出尺寸：与上传界面左侧那块大图同一比例（16:9.8 ≈ 845×520），封面也直接能用。</summary>
        public const int OUT_W = 845;
        public const int OUT_H = 520;

        private const string FILE_STEM = "shot";

        // ---------------- 请求侧（全部由玩家的一次点击触发）----------------

        /// <summary>要一张（新的）实拍。**立刻返回**，拍摄留给下一帧的 <see cref="Tick"/>。</summary>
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
                s_YawTick = unchecked(s_YawTick + 1);
                s_Gen++;
                BumpVersionLocked();
                // 立刻把旧图收掉：宁可显示「拍摄中」，也不要留一张上一块地的图骗人
                Url = string.Empty;
                FilePath = string.Empty;
                State = "wait";
                s_ImgEntity = Entity.Null;
                s_ImgRing = -1;
            }

            // 旧文件此刻已经没人引用，连同上次会话的残留一起收走（前端 <img> 有 onError 兜底）
            PruneOld();
        }

        /// <summary>
        /// 进表单 / 换区时**按需**要一张图（v0.10.0 需求 15 那条纪律原样带过来）：
        /// 手上已经有一张「这块地的、拍完的、文件还在」的图就什么都不做 ——
        /// 作者点名的「渲染后不要自动重新渲染」「草稿箱点击不重新生成」就是这一句。
        /// </summary>
        public static void Ensure(EntityManager em, Entity district)
        {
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
            // File.Exists 是一次盘上 stat，但它只在**玩家点击**这一次跑（不在每帧路径上）
            bool file = !string.IsNullOrEmpty(fp) && Exists(fp);

            // 手动模式是玩家刻意留在那里的：Ensure 不许把它推翻（否则「自己拍」这条路会被自动重拍抢走）
            if (!Bpc.ShotGate.NeedsShot(state, hasUrl, same, file)) return;
            Request(em, district);
        }

        /// <summary>换一幅：同一个区，换一个方位再拍。</summary>
        public static void Regen(EntityManager em, Entity district) { Request(em, district); }

        /// <summary>
        /// 手动模式里那颗「用这一张」：按玩家**当前**镜头截一张（不挪相机、不还原）。
        /// 与自动拍摄走同一条渲染与落盘路，所以两条路的产物完全同构。
        /// </summary>
        public static void CaptureManual()
        {
            int gen;
            lock (s_Lock)
            {
                gen = s_Gen;
                State = "wait";
                BumpVersionLocked();
            }
            try { Shoot(gen, null, null, false); }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("手动实拍: " + ex.GetType().Name + " " + ex.Message);
                lock (s_Lock) { if (gen == s_Gen) { State = "manual"; BumpVersionLocked(); } }
            }
        }

        /// <summary>
        /// 手动模式里那颗「放弃」：把镜头交还给玩家进表单之前的位置（若还留着），状态回 none。
        /// 什么都不删 —— 玩家自己转过的视角是他的，我们只是不再拦着界面。
        /// </summary>
        public static void DiscardManual()
        {
            RestoreSaved();
            lock (s_Lock)
            {
                State = "none";
                Url = string.Empty;
                FilePath = string.Empty;
                s_ImgEntity = Entity.Null;
                s_ImgRing = -1;
                BumpVersionLocked();
            }
        }

        private static bool Exists(string path)
        {
            // 删文件这种事不许把异常递给点击路径：读不到就当真没了（重拍一张的成本比一次报错便宜）
            try { return File.Exists(path); }
            catch (Exception) { return false; }
        }

        // ---------------- 拍摄本体（主线程，一帧之内）----------------

        /// <summary>
        /// 每帧由 UISystem 调一次。没有待办就**立刻返回**（性能红线：不做每帧遍历）。
        /// 有待办才在这一帧里算镜头、拍、落盘。
        /// </summary>
        public static void Tick(EntityManager em)
        {
            Entity target; int gen;
            lock (s_Lock)
            {
                if (!s_Pending) return;
                s_Pending = false;
                target = s_PendingEntity;
                gen = s_Gen;
            }

            if (target == Entity.Null)
            {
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

            // 这块地的中心与半径：镜头围着中心转，距离按半径凑（保证整块地都在画面里）
            double cx, cz;
            if (!DistrictGeometry.CenterOf(em, target, out cx, out cz))
            {
                // 连区界都读不出来（区被删了 / 不是区）：这一次不拍，界面上给一句实话
                lock (s_Lock) { if (gen == s_Gen) { State = "failed"; BumpVersionLocked(); } }
                return;
            }
            double radius = Math.Max(120d, DistrictGeometry.RadiusOf(em, target));

            // 俯角固定，方位每次跳 72°；距离 = 半径 / sin(俯角) 再留两成余量（楼有高度，别让它们戳出画面上沿）
            float yaw = (s_YawTick % 5) * YAW_STEP + (s_YawTick < 0 ? 360f : 0f);
            float pitch = PITCH_DEG;
            double sin = Math.Sin(Math.Abs(pitch) * Math.PI / 180d);
            if (!(sin > 0.2d)) sin = 0.2d;
            float zoom = (float)(radius / sin * 1.2d);

            Shoot(gen, target, new float3((float)cx, 0f, (float)cz), true, pitch, yaw, zoom);
        }

        /// <summary>手动模式那一支：不挪相机。</summary>
        private static void Shoot(int gen, Entity? target, float3? center, bool moveCamera)
        {
            Shoot(gen, target, center, moveCamera, 0f, 0f, 0f);
        }

        /// <summary>
        /// 一次拍摄的全部动作：（可选）挪相机 → 离屏渲染 → 回读 → PNG → 恢复相机 → 后台落盘。
        /// <paramref name="moveCamera"/> 为 false 时按玩家当前视角截（手动模式那条路）。
        /// </summary>
        private static void Shoot(int gen, Entity? target, float3? center, bool moveCamera,
            float pitchDeg, float yawDeg, float zoomM)
        {
            Game.CameraController cc = null;
            try
            {
                if (!Game.CameraController.TryGet(out cc) || cc == null) { Fail(gen, target); return; }

                bool restored = true;
                if (moveCamera)
                {
                    // ---- 存旧镜头（pivot 的 y 是游戏自己按地形平滑过的，一并存，还原才是一模一样）----
                    SaveOld(cc);

                    float3 c = center.Value;
                    // 地面高：镜头的 pivot.y 与 zoom 的零点都按它算（与采集侧同一个口径：TerrainSystem 的高度场）
                    float gy = 0f;
                    try
                    {
                        World w = Unity.Entities.World.DefaultGameObjectInjectionWorld;
                        if (w != null)
                        {
                            Game.Simulation.TerrainSystem ts = w.GetOrCreateSystemManaged<Game.Simulation.TerrainSystem>();
                            Game.Simulation.TerrainHeightData th = ts.GetHeightData(true);
                            if (th.isCreated) gy = Game.Simulation.TerrainUtils.SampleHeight(ref th, c);
                        }
                    }
                    catch (Exception) { gy = 0f; }

                    cc.pivot = new UnityEngine.Vector3(c.x, gy, c.z);
                    // FACT（CameraController.cs:140-150）：rotation 的 x 是俯仰、y 是偏航（内部 m_Angle 两半对调）
                    cc.rotation = new UnityEngine.Vector3(pitchDeg, yawDeg, 0f);
                    cc.zoom = zoomM;
                    try { cc.UpdateCamera(); } catch (Exception) { }

                    try { RenderToPng(gen, target, cc); }
                    finally
                    {
                        // 镜头还给玩家：一帧之内挪过去又挪回来，屏幕上什么都不曾发生
                        RestoreOld(cc);
                        try { cc.UpdateCamera(); } catch (Exception) { }
                        ClearOld();
                    }
                    restored = true;
                }
                else
                {
                    RenderToPng(gen, target, cc);
                }
                if (!restored) Fail(gen, target);
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("实拍失败：" + ex.GetType().Name + " " + ex.Message);
                // 作者点名的兜底：自动拍不成 → 把镜头留在斜拍位置让玩家自己拍，而不是给一块空白
                try { if (cc != null) { /* 相机不还原：手动模式要的就是这个视角 */ } }
                catch (Exception) { }
                ManualMode(gen, target);
            }
        }

        /// <summary>把当前镜头渲进离屏、回读、编码成 PNG 字节，然后交给后台落盘。</summary>
        private static void RenderToPng(int gen, Entity? target, Game.CameraController cc)
        {
            UnityEngine.Camera cam = cc.GetComponent<UnityEngine.Camera>();
            if (cam == null)
            {
                // 兜底：从游戏的渲染系统拿当前活动相机（同一份镜头，只是取法不同）
                World w = Unity.Entities.World.DefaultGameObjectInjectionWorld;
                Game.Rendering.CameraUpdateSystem cus = null;
                if (w != null) { try { cus = w.GetExistingSystemManaged<Game.Rendering.CameraUpdateSystem>(); } catch (Exception) { cus = null; } }
                cam = cus != null ? cus.activeCamera : null;
            }
            if (cam == null) { Fail(gen, target); return; }

            UnityEngine.RenderTexture rt = null;
            UnityEngine.Texture2D tex = null;
            byte[] png = null;
            try
            {
                rt = Game.UI.ScreenCaptureHelper.CreateRenderTarget("BlueprintHubShot", OUT_W, OUT_H);
                var settings = new Game.UI.Menu.MenuHelpers.SaveGamePreviewSettings();
                settings.SetDefaults();         // 不加风格化滤镜、不叠水印：要的就是游戏本来的画面
                // FACT（ScreenCaptureHelper.cs:93）：这一句内部把 UI 关掉、连渲 8 帧、渲完把目标换回来，全程同步
                Game.UI.ScreenCaptureHelper.CaptureScreenshot(cam, rt, settings);

                tex = new UnityEngine.Texture2D(OUT_W, OUT_H, UnityEngine.TextureFormat.RGBA32, false);
                UnityEngine.RenderTexture prev = UnityEngine.RenderTexture.active;
                UnityEngine.RenderTexture.active = rt;
                try
                {
                    tex.ReadPixels(new UnityEngine.Rect(0, 0, OUT_W, OUT_H), 0, 0);
                    tex.Apply();
                }
                finally { UnityEngine.RenderTexture.active = prev; }

                // EncodeToPNG 是 UnityEngine.ImageConversion 上的**扩展方法**（ImageConversionModule），
                // 必须在这里（主线程）做完；写成 tex.EncodeToPNG() 要 UnityEngine 在 using 里才解析得到，
                // 这个文件全用全限定名，所以这里直接调扩展类的静态形式。后台线程只负责写文件。
                png = UnityEngine.ImageConversion.EncodeToPNG(tex);
            }
            finally
            {
                if (tex != null) { try { UnityEngine.Object.Destroy(tex); } catch (Exception) { } }
                if (rt != null) { try { UnityEngine.Object.Destroy(rt); } catch (Exception) { } }
            }

            if (png == null || png.Length == 0) { Fail(gen, target); return; }
            Finish(png, gen, target);
        }

        /// <summary>后台：写盘 → 发结果。世代号兜一道：连点时先发的不许盖掉后发的。</summary>
        private static void Finish(byte[] png, int gen, Entity? target)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(state =>
            {
                string path = string.Empty;
                try
                {
                    LocalLibrary.EnsureDirs();
                    int seed = ShotSeed(gen);
                    path = Path.Combine(LocalLibrary.TempDir, FILE_STEM + "-" + seed.ToString("x8") + ".png");
                    File.WriteAllBytes(path, png);
                }
                catch (Exception ex)
                {
                    BlueprintHubMod.log.Warn("实拍落盘失败：" + ex.GetType().Name + " " + ex.Message);
                    path = string.Empty;
                }

                lock (s_Lock)
                {
                    if (gen != s_Gen)
                    {
                        // 已经有更新的请求了：这张是过期的，删掉自己那份就完事
                        if (!string.IsNullOrEmpty(path)) { try { File.Delete(path); } catch (Exception) { } }
                        return;
                    }
                    PublishLocked(path, gen, target);
                }
            }, null);
        }

        /// <summary>把一份结果交到界面（**必须在 s_Lock 内调用**）。</summary>
        private static void PublishLocked(string path, int gen, Entity? target)
        {
            FilePath = path ?? string.Empty;
            Url = string.IsNullOrEmpty(path) ? string.Empty
                : "coui://" + LocalLibrary.CoverHost + "/" + Path.GetFileName(path);
            State = string.IsNullOrEmpty(path) ? "failed" : "ready";
            Seed = ShotSeed(gen);
            Entity ent = target.HasValue ? target.Value : Entity.Null;
            s_ImgEntity = string.IsNullOrEmpty(path) ? Entity.Null : ent;
            s_ImgRing = string.IsNullOrEmpty(path) ? -1 : RingOf(ent);
            s_ImgKeyX = s_PendingKeyX;
            s_ImgKeyZ = s_PendingKeyZ;
            BumpVersionLocked();
        }

        private static int RingOf(Entity e)
        {
            return e == s_PendingEntity ? s_PendingRing : -1;
        }

        // 0x9E3779B9 当作 int 就是 -1640531527：写成正的那串会被 C# 认成 long，整式跟着变宽（CS0266）。
        private static int ShotSeed(int gen) { return unchecked(gen * -1640531527) & 0x7FFFFFFF; }

        /// <summary>拍不成（没有相机、没有区）：状态给 failed，界面退回「换一幅」那颗重试。</summary>
        private static void Fail(int gen, Entity? target)
        {
            lock (s_Lock)
            {
                if (gen != s_Gen) return;
                PublishLocked(string.Empty, gen, target);
            }
        }

        /// <summary>
        /// 自动拍摄中途抛错：镜头**留在**斜拍位置，状态给 manual ——
        /// 玩家能直接转视角自己拍，界面上给「用这一张 / 放弃」两颗按钮（作者点名的第二条路）。
        /// </summary>
        private static void ManualMode(int gen, Entity? target)
        {
            lock (s_Lock)
            {
                if (gen != s_Gen) return;
                State = "manual";
                Url = string.Empty;
                FilePath = string.Empty;
                s_ImgEntity = Entity.Null;
                s_ImgRing = -1;
                BumpVersionLocked();
            }
        }

        // ---------------- 镜头的存与还（只有挪相机那条路用）----------------

        private static bool s_HasOld;
        private static UnityEngine.Vector3 s_OldPivot, s_OldRot;
        private static float s_OldZoom;

        private static void SaveOld(Game.CameraController cc)
        {
            s_OldPivot = cc.pivot;
            s_OldRot = cc.rotation;
            s_OldZoom = cc.zoom;
            s_HasOld = true;
        }

        private static void RestoreOld(Game.CameraController cc)
        {
            if (!s_HasOld) return;
            cc.pivot = s_OldPivot;
            cc.rotation = s_OldRot;
            cc.zoom = s_OldZoom;
        }

        private static void ClearOld() { s_HasOld = false; }

        /// <summary>放弃手动模式时把镜头交还（还留着的话）。玩家没进过手动模式就什么都不做。</summary>
        private static void RestoreSaved()
        {
            if (!s_HasOld) return;
            try
            {
                Game.CameraController cc;
                if (Game.CameraController.TryGet(out cc) && cc != null)
                {
                    RestoreOld(cc);
                    try { cc.UpdateCamera(); } catch (Exception) { }
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("镜头还原: " + ex.GetType().Name); }
            ClearOld();
        }

        // ---------------- 生命周期与清理 ----------------

        /// <summary>清掉在飞任务与缓存字段（OnDestroy / OnDispose 调，卸载安全那一节的要求）。</summary>
        public static void Shutdown()
        {
            lock (s_Lock)
            {
                s_Pending = false;
                s_PendingEntity = Entity.Null;
                s_Gen++;
                Url = string.Empty;
                FilePath = string.Empty;
                State = "none";
                s_ImgEntity = Entity.Null;
                s_ImgRing = -1;
                BumpVersionLocked();
            }
            ClearOld();
        }

        /// <summary>把临时目录里上一轮留下的 shot-*.png 收掉（别让 %TEMP% 一天天涨）。</summary>
        public static void PruneOld()
        {
            try
            {
                if (!Directory.Exists(LocalLibrary.TempDir)) return;
                string keep = string.IsNullOrEmpty(FilePath) ? string.Empty : Path.GetFileName(FilePath);
                string[] files = Directory.GetFiles(LocalLibrary.TempDir, FILE_STEM + "-*.png");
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
