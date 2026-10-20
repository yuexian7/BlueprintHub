using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;
using BlueprintHub.Systems.UI;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 蓝图详情页（0.5.0 需求 7）的取数与缓存。
    ///
    /// 为什么要点进来才拉：列表页的 catalog 分页里只有卡片要用的那十几个字段
    /// （FACT：tools/build-catalog.mjs 的 item 形状），资产表 / 分节字节 / 区名 / 游戏版本这些
    /// 只在详情里出现。一次请求一个 meta.json（每张蓝图一个，内容寻址的 blob 不动它），
    /// 比把整张表塞进目录省一个数量级的流量 —— 而「网络上不能慢」是硬约束。
    ///
    /// 线程口径与 CatalogService 一致（硬规则 16）：
    ///  · 网络在 ThreadPool，结果写进 volatile 字段后只 <see cref="BlueprintHubUISystem.BumpIfAny"/>，绝不碰绑定；
    ///  · 每次 Show 递增世代号，回来后对不上就丢弃（玩家快速连点两张蓝图不会串页）；
    ///  · Close / 卸载 / 退出统一 Cancel：后台请求不再写状态，也不会留着往临时目录写东西（需求 9）。
    /// </summary>
    public static class DetailService
    {
        /// <summary>meta.json 的字节上限：schema 把所有字符串都夹住了，一张蓝图的 meta 远小于这个数。</summary>
        private const long MAX_META_CHARS = 512L * 1024L;

        public static bool Open { get; private set; }
        public static bool Loading { get; private set; }
        public static string Error = string.Empty;
        public static string BpId = string.Empty;

        /// <summary>详情所在的那张卡片（名字/封面/计数都从列表项来，避免为同一个东西发两次请求）。</summary>
        public static ListItem Item;

        /// <summary>解析好的 meta：volatile 保证主线程读到的一定是构造完整的对象。</summary>
        private static volatile Doc s_Doc;
        public static Doc Current { get { return s_Doc; } }

        private static int s_Gen;
        private static CancellationTokenSource s_Cts;

        /// <summary>一张蓝图 meta.json 解析后的全部展示数据。字段全是值类型或已构造完的字符串，跨线程只读。</summary>
        public sealed class Doc
        {
            public string DistrictName = string.Empty;
            public string GameBuild = string.Empty;
            public string Generator = string.Empty;
            public string CreatedAt = string.Empty;
            public string UpdatedAt = string.Empty;
            public double WidthM;
            public double DepthM;
            public long AreaM2;
            public long TilesX;
            public long TilesY;
            public long Nodes;
            public long Segments;
            public long Buildings;
            public long Props;
            public long Trees;
            public long Zones;
            /// <summary>v0.13.0 需求 5/9：路网总长（米）。0.12.0 及更早的 meta 没这一项 → 0（界面显「—」）。</summary>
            public double RoadsM;
            public readonly long[] SectionBytes = new long[BpcCodec.kSectionNames.Length];
            public readonly string[] SectionSha16 = new string[BpcCodec.kSectionNames.Length];
            public readonly List<AssetRow> Assets = new List<AssetRow>();
            public long TotalBytes;
            public int Missing;

            // ---- 地形晕渲预览（0.5.5 需求 5）----
            // 游戏没有可编程的地形预览钩子（TerrainToolSystem 的预览是跟鼠标的笔刷圈），
            // 所以预览自己带：把蓝图地形节的 cm 高差网格解出来画晕渲。字段全为空 = 这张蓝图没动地形。
            public string TerrainB64 = string.Empty;      // 24×24 灰度格，base64
            public int TerrainCells;
            public int TerrainMinCm;
            public int TerrainMaxCm;
            public double TerrainStepM;
            public int TerrainNx;
            public int TerrainNy;
            public string TerrainNote = string.Empty;     // "" | "big" | "missing"
            public long TerrainKb;
        }

        public sealed class AssetRow
        {
            public string Name = string.Empty;
            public string Kind = string.Empty;
            public string ModId = string.Empty;
            public string ModName = string.Empty;
            public bool FromMod;
        }

        /// <summary>
        /// 打开某张蓝图的详情。同一张重复打开（返回列表再点进来）直接用缓存，不再发请求。
        /// </summary>
        public static void Show(string bpId, ListItem item)
        {
            if (string.IsNullOrEmpty(bpId)) return;
            bool same = Open && BpId == bpId && (Loading || s_Doc != null || Error.Length > 0);
            BpId = bpId;
            Item = item;
            Open = true;
            if (same) { BlueprintHubUISystem.BumpIfAny(); return; }

            Error = string.Empty;
            s_Doc = null;

            // 路径必须由校验过的 ID 拼出来：authorId 取的是 ID 尾段，脏数据里的 ../ 会直接变成越界 URL
            if (!BlueprintId.IsValid(bpId))
            {
                Loading = false;
                Error = "bad-id";
                BlueprintHubUISystem.BumpIfAny();
                return;
            }

            CancelInflight();
            int gen = Interlocked.Increment(ref s_Gen);
            CancellationTokenSource cts = new CancellationTokenSource();
            s_Cts = cts;
            Loading = true;
            BlueprintHubUISystem.BumpIfAny();
            Run(gen, cts.Token, bpId);
        }

        private static async void Run(int gen, CancellationToken token, string bpId)
        {
            try
            {
                string text = await WorkshopClient.GetTextAsync(BlueprintId.MetaPath(bpId), token)
                    .ConfigureAwait(false);
                if (gen != Volatile.Read(ref s_Gen)) return;         // 已经被新的打开/关闭顶掉了
                if (string.IsNullOrEmpty(text)) { Fail(gen, "no-response"); return; }
                if (text.Length > MAX_META_CHARS) { Fail(gen, "meta-too-big"); return; }

                JsonValue root;
                string err;
                if (!Json.TryParse(text, out root, out err) || !root.IsObject) { Fail(gen, "bad-json"); return; }

                Doc d = Parse(root);
                if (gen != Volatile.Read(ref s_Gen)) return;
                await LoadTerrainPreview(d, gen, token).ConfigureAwait(false);
                if (gen != Volatile.Read(ref s_Gen)) return;
                s_Doc = d;                 // 先填完整再发布引用
                Loading = false;
                Error = string.Empty;
                BlueprintHubUISystem.BumpIfAny();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("detail " + bpId + ": " + ex.GetType().Name);
                Fail(gen, ex.GetType().Name);
            }
        }

        /// <summary>
        /// 地形晕渲预览（0.5.5 需求 5）。只在地形节存在且不超过上限时下载；
        /// 任何一步失败都降级成「预览略过」的一句实话，绝不让整页详情跟着失败。
        /// 下载走 GetSectionAsync：哈希复核 + 本机 blob 缓存，第二次打开零网络请求。
        /// </summary>
        private static async System.Threading.Tasks.Task LoadTerrainPreview(Doc d, int gen, CancellationToken token)
        {
            int ti = Array.IndexOf(BpcCodec.kSectionNames, "terrain");
            if (ti < 0) return;
            long bytes = d.SectionBytes[ti];
            string sha = d.SectionSha16[ti];
            if (bytes <= 0L || string.IsNullOrEmpty(sha)) return;          // 这张蓝图没动地形
            if (bytes > Bpc.TerrainKit.MaxPreviewBytes)
            {
                d.TerrainNote = "big";
                d.TerrainKb = bytes / 1024L;
                return;
            }
            try
            {
                string path = await WorkshopClient.GetSectionAsync(sha, bytes, token).ConfigureAwait(false);
                if (gen != Volatile.Read(ref s_Gen)) return;
                if (string.IsNullOrEmpty(path)) { d.TerrainNote = "missing"; return; }
                byte[] blob;
                using (var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read))
                {
                    if (fs.Length > Bpc.TerrainKit.MaxPreviewBytes) { d.TerrainNote = "big"; d.TerrainKb = fs.Length / 1024L; return; }
                    blob = new byte[fs.Length];
                    int read = 0;
                    while (read < blob.Length)
                    {
                        int n = fs.Read(blob, read, blob.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                Bpc.TerrainKit.Grid g;
                if (!Bpc.TerrainKit.TryParseGrid(blob, out g)) { d.TerrainNote = "missing"; return; }
                int minCm, maxCm;
                string b64 = Bpc.TerrainKit.HillshadeBase64(g, Bpc.TerrainKit.PreviewCells, out minCm, out maxCm);
                if (string.IsNullOrEmpty(b64)) { d.TerrainNote = "missing"; return; }
                d.TerrainB64 = b64;
                d.TerrainCells = Bpc.TerrainKit.PreviewCells;
                d.TerrainMinCm = minCm;
                d.TerrainMaxCm = maxCm;
                d.TerrainStepM = g.StepCm / 100d;
                d.TerrainNx = g.Nx;
                d.TerrainNy = g.Ny;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("地形预览降级：" + ex.GetType().Name);
                d.TerrainNote = "missing";
            }
        }

        private static void Fail(int gen, string reason)
        {
            if (gen != Volatile.Read(ref s_Gen)) return;
            s_Doc = null;
            Loading = false;
            Error = reason ?? string.Empty;
            BlueprintHubMod.log.Warn("详情拉不到：" + reason + "（" + WorkshopClient.MirrorList() + "）");
            BlueprintHubUISystem.BumpIfAny();
        }

        /// <summary>
        /// meta.json → 展示数据。<b>0.8.0 起这条解析路径有两个读者</b>：详情页与下载（<see cref="LibraryService"/>），
        /// 所以下面不再私有的原因很简单 —— 两处各写一份解析迟早会分叉，而分叉的表现是「详情页说 5 节、下载只搬 3 节」。
        /// </summary>
        internal static Doc Parse(JsonValue root)
        {
            Doc d = new Doc();
            d.DistrictName = root.Str("districtName");
            d.GameBuild = root.Str("gameBuild");
            d.Generator = root.Str("generatorVersion");
            d.CreatedAt = root.Str("createdAt");
            d.UpdatedAt = root.Str("updatedAt");

            JsonValue b = root.Obj("bounds");
            d.WidthM = b.Num("widthM");
            d.DepthM = b.Num("depthM");
            d.AreaM2 = b.Long("areaM2");
            d.TilesX = b.Long("tilesX");
            d.TilesY = b.Long("tilesY");

            JsonValue c = root.Obj("counts");
            d.Nodes = c.Long("nodes");
            d.Segments = c.Long("segments");
            d.Buildings = c.Long("buildings");
            d.Props = c.Long("props");
            d.Trees = c.Long("trees");
            d.Zones = c.Long("zones");
            d.RoadsM = c.Num("roadsM");

            // sections 在 meta.json 里是**对象**（键 = 节名），面板要的是有序列表：顺序只认 BpcCodec 那一份常量
            JsonValue s = root.Obj("sections");
            long total = 0L;
            for (int i = 0; i < BpcCodec.kSectionNames.Length; i++)
            {
                JsonValue one = s.Obj(BpcCodec.kSectionNames[i]);
                d.SectionBytes[i] = one.Long("bytes");
                d.SectionSha16[i] = one.Str("sha16");
                total += d.SectionBytes[i];
            }
            d.TotalBytes = total;

            foreach (JsonValue a in root.Arr("assets").A())
            {
                AssetRow row = new AssetRow();
                row.Name = a.Str("name");
                if (row.Name.Length == 0) row.Name = a.Str("prefabName");
                row.Kind = a.Str("kind", "other");
                long modId = a.Long("modId");
                row.FromMod = modId > 0L || a.Str("modName").Length > 0;
                row.ModId = modId > 0L ? modId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                row.ModName = a.Str("modName");
                d.Assets.Add(row);
            }

            d.Missing = root.Arr("missing").A().Count;
            return d;
        }

        /// <summary>返回列表：关掉这一页并掐掉在飞的请求（关面板、退出游戏走的是 CancelAll）。</summary>
        public static void Close()
        {
            Open = false;
            Loading = false;
            CancelInflight();
            s_Doc = null;
            Item = null;
            BpId = string.Empty;
            Error = string.Empty;
        }

        /// <summary>模组卸载 / 退出游戏：在飞的请求作废，之后谁都不许再写状态。</summary>
        public static void CancelAll()
        {
            Interlocked.Increment(ref s_Gen);
            CancelInflight();
            Loading = false;
            Open = false;
            s_Doc = null;
            Item = null;
        }

        private static void CancelInflight()
        {
            CancellationTokenSource cts = s_Cts;
            if (cts == null) return;
            s_Cts = null;
            // 只 Cancel 不 Dispose：RequestOptions 那边拿着的是 token 的**值拷贝**，
            // 这边先 Dispose 再让那边的 linked CTS 去注册，会撞出 ObjectDisposedException ——
            // 那是被 catch 吞掉的假故障，排障时只会浪费时间。没注册回调也没碰过 WaitHandle 的 CTS 交给 GC。
            try { cts.Cancel(); } catch (Exception) { }
        }
    }
}
