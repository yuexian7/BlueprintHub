using System;
using System.IO;
using System.Text;
using System.Threading;
using BlueprintHub.Bpc;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// v0.12.0 需求 6：面貌图的**产出与托管**（替掉 v0.11.0 那条「截游戏画面」的路）。
    ///
    /// 作者定案：「我觉得截图效果还不如 3D 矢量图。你上个 3D 图的 SVG 渲染代码再优化优化」。
    /// 所以整条 DistrictShot（挪相机 → RenderTexture 回读 → EncodeToPNG → 手动拍摄态）退场，
    /// 改为：拿采集结果 → VizSvg 画一张 SVG → 落到临时目录 → 交给 coui 宿主当图片用。
    ///
    /// <b>为什么这条路比截图稳</b>（这是它真正的价值，不只是好看）：
    ///  · **不碰相机**：截图那条要接管玩家相机、改它的 transform、再还原。任何一个环节出错，
    ///    玩家看到的是「视角被抢走了」；而且在没有渲染线程可用的时候（读档中、暂停渲染）拍不出来，
    ///    于是还得有一条「手动拍摄」的兜底态要玩家自己按。
    ///  · **不碰渲染线程**：SVG 是纯数据，主线程算完就完，没有 RenderTexture / ReadPixels / 等帧。
    ///  · **可离线验**：VizSvg 是纯函数，t3 能直接把图产出来看（--viz），不必进游戏。
    ///  · **没有「拍不成」这个态**：算不出来就只有「还没算」和「算好了」两种。界面因此少一整套
    ///    manual 交互（两颗按钮 + 相机留给玩家），需求 6 里那堆脾气也一并消失。
    ///
    /// 纪律：
    ///  · **不写 ModsData 以外的地方**：SVG 落 <see cref="Platform.LocalLibrary.TempDir"/>（与封面缓存同一个
    ///    可清理目录，卸载时 PurgeTemp 一起收）。
    ///  · **主线程只做「取数据 + 算图」**，写文件丢线程池（一张图几十万字符，写盘不该卡帧）。
    ///    但**算图必须在主线程**：CaptureModel 是采集那一帧的快照，跨线程读它要保证没人再改；
    ///    实际上采集完就没人动了，不过主线程算最省心，而且一次只算一张。
    ///  · 失败只置 failed + 记日志，界面照旧显示占位（绝不因为画不出图就让上传流程走不下去）。
    /// </summary>
    public static class VizRender
    {
        /// <summary>文件名前缀。与旧 DistrictShot 的 "shot-" 分开，便于老缓存被识别为过期。</summary>
        private const string FILE_STEM = "viz";

        /// <summary>当前这张图的 coui:// 地址（空 = 还没有）。volatile：后台写、主线程锁外读。</summary>
        public static volatile string Url = string.Empty;

        /// <summary>none（还没画）/ ready（画好了）/ failed（画不出来，界面显示占位）</summary>
        public static volatile string State = "none";

        /// <summary>第几版（每次重画 +1）。前端拿它当 cache-buster。</summary>
        public static volatile int Seed;

        /// <summary>这张图是为**哪一块地**画的（-1 = 没有）。换区就重画，同区重进不重画。</summary>
        public static volatile int ForRing = -1;

        private static readonly object s_Lock = new object();
        private static int s_Gen;                 // 每次请求 +1，用来丢弃过期的回写
        private static int s_Busy;                // 1 = 正在画
        private static string s_FilePath = string.Empty;

        /// <summary>当前那张 SVG 的本地路径（空 = 没有）。「用这张当封面」要读它。</summary>
        public static string FilePath { get { lock (s_Lock) return s_FilePath; } }

        /// <summary>算完/清空之后 +1，桥层用它判「要不要把这一格重发」。 */
        public static int Version { get { return s_Gen; } }

        /// <summary>卸载/退出：把状态清干净（在飞的写盘由 gen 丢弃）。</summary>
        public static void Shutdown()
        {
            lock (s_Lock) { s_Gen++; s_Busy = 0; }
            Url = string.Empty;
            State = "none";
            ForRing = -1;
        }

        /// <summary>
        /// 「要一张这张地的图」—— 幂等：同一块地已经画好就直接返回（不重画）。
        /// 换了一块地、或上一次失败了，才真的重画。
        /// </summary>
        /// <param name="ring">这块地的身份（用它的环点数当指纹；-1 = 没有地）</param>
        /// <param name="build">真的去取数据并画出 SVG 的回调（由调用方提供，避免本类依赖采集系统）</param>
        public static void Ensure(int ring, Func<string> build)
        {
            if (ring < 0) { Clear("none"); return; }

            lock (s_Lock)
            {
                // 已经为这块地画好了 → 什么都不做（需求：同一块地反复进出不重画）
                if (ForRing == ring && State == "ready" && !string.IsNullOrEmpty(Url)) return;
                if (Interlocked.CompareExchange(ref s_Busy, 1, 0) != 0) return;   // 正在画：不叠第二个
                s_Gen++;
            }

            int gen = s_Gen;
            string svg = null;
            try
            {
                svg = build != null ? build() : null;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("面貌图生成失败：" + ex.GetType().Name + " " + ex.Message);
            }

            if (string.IsNullOrEmpty(svg))
            {
                lock (s_Lock) { s_Busy = 0; }
                Clear("failed");
                return;
            }

            // 文件名带 gen（每版不同）⇒ 前端 <img> 的 URL 每次都变，不需要额外的 cache-buster 参数
            string path = Path.Combine(Platform.LocalLibrary.TempDir,
                FILE_STEM + "-" + (uint)gen + "-" + (uint)ring + ".svg");

            // 写盘丢线程池：一张图几十万字符，主线程写会掉帧（但**算图留在主线程**，理由见类注释）
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(svg);
                ThreadPool.QueueUserWorkItem(_ => WriteAndPublish(bytes, path, gen, ring));
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("面貌图排队失败：" + ex.GetType().Name);
                lock (s_Lock) { s_Busy = 0; }
                Clear("failed");
            }
        }

        private static void WriteAndPublish(byte[] bytes, string path, int gen, int ring)
        {
            try
            {
                Directory.CreateDirectory(Platform.LocalLibrary.TempDir);
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("面貌图写盘失败：" + ex.GetType().Name);
                lock (s_Lock) { if (gen == s_Gen) { s_Busy = 0; } }
                if (gen == s_Gen) Clear("failed");
                return;
            }

            lock (s_Lock)
            {
                s_Busy = 0;
                if (gen != s_Gen) return;      // 期间又换了地：这一张作废
                s_FilePath = path;
                Url = "coui://" + Platform.LocalLibrary.CoverHost + "/" + Path.GetFileName(path);
                State = "ready";
                Seed = gen;
                ForRing = ring;
            }
            PruneOld(path);
            BlueprintHubMod.log.Info("面貌图已生成：" + Path.GetFileName(path) + "（" + bytes.Length + " 字节）");
        }

        /// <summary>清掉本类以前落的图（只留当前这张）。临时目录里别攒一堆几十万字符的 SVG。</summary>
        private static void PruneOld(string keep)
        {
            try
            {
                if (!Directory.Exists(Platform.LocalLibrary.TempDir)) return;
                string[] files = Directory.GetFiles(Platform.LocalLibrary.TempDir, FILE_STEM + "-*.svg");
                for (int i = 0; i < files.Length; i++)
                {
                    if (string.Equals(files[i], keep, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(files[i]); } catch (Exception) { }
                }
                // v0.11.0 那条截图路留下的 png 也一并收掉（升级之后它们永远用不上了）
                string[] shots = Directory.GetFiles(Platform.LocalLibrary.TempDir, "shot-*.png");
                for (int i = 0; i < shots.Length; i++)
                {
                    try { File.Delete(shots[i]); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        private static void Clear(string state)
        {
            lock (s_Lock) { s_FilePath = string.Empty; }
            Url = string.Empty;
            State = state;
            ForRing = -1;
        }

        /// <summary>强制作废（换区/换种子时由调用方发）。下一次 Ensure 会重画。</summary>
        public static void Invalidate()
        {
            lock (s_Lock) { s_Gen++; s_Busy = 0; }
            Url = string.Empty;
            State = "none";
            ForRing = -1;
        }
    }
}
