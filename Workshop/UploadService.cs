using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;
using BlueprintHub.Systems.UI;
using Unity.Entities;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 「市辖区 → 可提交的蓝图包」这条流水线的总控。写侧走 PR 模式（设计文档 6.2 已定）：
    /// 模组只产出一个**仓库形状**的草稿目录，玩家/作者自己把它放进 workshop 仓库再提交。
    /// 模组的二进制里**没有任何能写仓库的凭据**，也不发任何写请求 —— 这是硬约束，别加。
    ///
    ///   ModsData/BlueprintHub/drafts/&lt;bpId&gt;/meta.json
    ///   ModsData/BlueprintHub/drafts/&lt;bpId&gt;/preview/cover.svg
    ///   ModsData/BlueprintHub/drafts/&lt;bpId&gt;/blob/&lt;sha16&gt;.bin
    ///
    /// 口径：
    ///  · 一次只跑一个采集（<see cref="Phase.Busy"/> 期间再点不排队，直接忽略）；
    ///  · 全程主线程、全程 try/catch，任何异常只变成 Failed + 一个错误键（句子在前端词条里）；
    ///  · 落盘只写自己算出来的路径：bpId 过 <see cref="BlueprintId.IsValid"/>、blob 名是 sha16 hex，
    ///    玩家输入的名称/简介**永远不进路径**（需求：安全审查里这条是第一条）。
    /// </summary>
    public static class UploadService
    {
        public enum Phase { Idle, Busy, Done, Failed }

        public static Phase State = Phase.Idle;
        public static string DraftPath = string.Empty;
        public static string BpId = string.Empty;
        public static string Detail = string.Empty;      // 失败时是错误键（not-district / no-polygon / too-big:… / empty / capture:…）
        public static int MissingCount;
        public static long TotalBytes;
        public static string CoverUrl = string.Empty;    // coui:// 地址，面板与市辖区面板都能立刻显示预览
        public static string DraftName = string.Empty;

        // ---------------- 表单（0.8.0 需求 2/3/5：蓝图与市辖区脱钩，表单是可以反复打开的）----------------
        //
        // 0.7.0 及以前：相位是**全局**的，采集成功后 `State=Done` 一直留着，于是市辖区面板里
        // **每一个**区的条目都变成「蓝图已生成 + 路径」那句话 —— 玩家根本无法理解为什么换了个区还写着上一张蓝图。
        // 根因是把「这张蓝图生成过」当成了「这个区已上传」。现在这一层彻底拆掉：
        //  · 区面板那颗按钮**永远**是「上传蓝图」，它只是把人带进上传视图，不携带任何结果状态；
        //  · 表单对应的是**一张蓝图**（<see cref="EditBpId"/>），不是区。生成之后二者再无关系；
        //  · 要改一张已生成的蓝图，走详情页那颗「编辑」→ 带着原来的 bpId 重新进这个表单。
        // 结果反馈只留一次性的 toast（不留在界面上），见 BlueprintHubUISystem.SubmitForm。

        /// <summary>当前表单对应的蓝图 ID。新建 = 打开表单时就分配（ID 永不复用，空跑一次不留垃圾）；编辑 = 沿用那一张。</summary>
        public static string EditBpId = string.Empty;

        /// <summary>true = 这份表单是在改一张已有蓝图（保存时沿用它的 bpId 与 createdAt，只把 updatedAt 推到今天）。</summary>
        public static bool Editing;

        /// <summary>表单三个字段的本机回显值（前端是纯渲染器，不留第二份状态）。</summary>
        public static string FormName = string.Empty;
        public static string FormCategory = string.Empty;
        public static string FormDesc = string.Empty;

        /// <summary>编辑时带来的原创建时间（ISO8601）；新建是空串，保存时用 now。</summary>
        public static string FormCreated = string.Empty;

        /// <summary>截图收件的三条上限（需求 5：正常照片 2 MB 左右，所以限制不能按缩略图那种几百 KB 定）。</summary>
        public const long MAX_COVER_BYTES = 2L * 1024L * 1024L;
        public const long MAX_THUMB_BYTES = 6L * 1024L * 1024L;
        public const int MAX_THUMBS = 6;             // schema 的 screenshots 封顶 7 张，其中一张永远是模组自己画的那张

        /// <summary>一张已收进来的截图：暂存在临时目录（挂着 coui 主机的那份），保存时拷进草稿的 preview/。</summary>
        public sealed class Shot
        {
            public string File = string.Empty;      // 磁盘绝对路径
            public string Url = string.Empty;       // coui:// 地址
            public string Ext = ".png";             // 落进仓库时保留原扩展名
            public long Bytes;
        }

        /// <summary>玩家选的封面图（空 = 用模组画的那张 SVG）。与 <see cref="Thumbs"/> 不同源：封面只有一张。</summary>
        public static readonly Shot NoShot = new Shot();
        public static Shot CoverShot = NoShot;

        /// <summary>玩家选的截图，按界面上的顺序排（拖拽排序的结果就写在这份列表里）。</summary>
        public static readonly List<Shot> Thumbs = new List<Shot>();

        /// <summary>收件失败的原因键（前端按它取词条）：too-big / bad-file / full / io。</summary>
        public static string ShotError = string.Empty;

        /// <summary>
        /// 当前选中的那个市辖区，由 <see cref="Systems.UI.DistrictUploadSection"/> 在每次面板刷新时写。
        /// Entity 不跨 JS 边界传（它的 index/version 只有本帧的 archetype 能解释），所以采集目标只在 C# 侧流动。
        /// </summary>
        public static Entity ReadyDistrict = Entity.Null;

        /// <summary>给前端的相位名（小写英文，前端按它取词条，不在这儿造句）。</summary>
        public static string PhaseName
        {
            get
            {
                switch (State)
                {
                    case Phase.Busy: return "busy";
                    case Phase.Done: return "done";
                    case Phase.Failed: return "failed";
                    default: return "idle";
                }
            }
        }

        /// <summary>草稿箱里最多留几张（超了删最旧的 —— 作者要求「临时文件记得做自动清理」）。</summary>
        public const int KEEP_DRAFTS = 12;

        /// <summary>单张蓝图的 blob 总量上限：公开的 CDN 与免费档仓库都吃不下更大的东西。</summary>
        public const long MAX_PACKAGE_BYTES = 24L * 1024L * 1024L;

        /// <summary>
        /// 放弃当前表单：把相位与收件都收回去。
        /// 0.8.0 起这条**不删草稿目录**：已经保存过的草稿是玩家的财产（在草稿箱里，由 <see cref="PruneDrafts"/> 管数量），
        /// 只有暂存的截图副本跟着临时目录一起被收（那里本来就在开机时清空）。
        /// </summary>
        public static void Reset()
        {
            if (State == Phase.Busy) return;
            State = Phase.Idle;
            Detail = string.Empty;
            ShotError = string.Empty;
            CoverShot = NoShot;
            Thumbs.Clear();
            Editing = false;
            EditBpId = string.Empty;
            FormName = FormCategory = FormDesc = FormCreated = string.Empty;
            Bump();
        }

        /// <summary>
        /// 打开一张**新**表单（需求 2：点「上传蓝图」= 进上传视图）。
        /// bpId 在这里就分配：ID 永不复用也不依赖采集结果，先给后面「先选截图、后生成」留出落点。
        /// </summary>
        public static void OpenNew(string category)
        {
            if (State == Phase.Busy) return;
            Reset();
            string author = IdentityKit.PlayerKey();
            EditBpId = BlueprintId.New(Guid.NewGuid(), author ?? string.Empty);
            if (!BlueprintId.IsValid(EditBpId)) EditBpId = string.Empty;
            FormCategory = CatalogKit.IsKnownCategory(category) ? category : CatalogKit.CategoryIds[0];
            Bump();
        }

        /// <summary>
        /// 打开一张**已有**蓝图的表单（详情页那颗「编辑」）。
        /// bpId 与 createdAt 沿用原来那份，所以重新生成的是同一张蓝图的更新版，不是多出一张新的（需求 2）。
        /// </summary>
        public static void OpenForEdit(string bpId, string name, string category, string description, string createdAt)
        {
            if (State == Phase.Busy) return;
            Reset();
            if (!BlueprintId.IsValid(bpId)) { OpenNew(category); return; }
            Editing = true;
            EditBpId = bpId;
            FormName = name ?? string.Empty;
            FormCategory = CatalogKit.IsKnownCategory(category) ? category : CatalogKit.CategoryIds[0];
            FormDesc = description ?? string.Empty;
            FormCreated = createdAt ?? string.Empty;
            Bump();
        }

        /// <summary>
        /// 0.8.0 需求 5：个人页**草稿箱**那张卡片点开的「编辑」。
        /// 草稿还没上过工坊，目录里自然找不到它 —— 字段就在本机那份 meta.json 里
        /// （<c>ModsData/BlueprintHub/drafts/&lt;bpId&gt;/meta.json</c>，由 <see cref="Save"/> 自己写的），
        /// 所以这里直接读回来填表单。bpId 先过 <see cref="BlueprintId.IsValid"/> 再过 SafeSegment：
        /// 玩家点到的那串是本模组生成的十六进制键，但界面上任何字符串都不许当成路径片段用（安全审查第一条）。
        /// 一次点一次读盘，不在每帧路径上；读不到就返回 false，让调用方退回「新建一张」。
        /// </summary>
        public static bool OpenDraftForm(string bpId)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return false;
            try
            {
                string dir = Path.Combine(LocalLibrary.DraftsDir, LocalLibrary.SafeSegment(bpId));
                string text = LocalLibrary.ReadText(Path.Combine(dir, "meta.json"));
                if (string.IsNullOrEmpty(text)) return false;
                JsonValue v;
                string err;
                if (!Json.TryParse(text, out v, out err) || !v.IsObject) return false;
                JsonValue cats = v.Arr("categories");
                string cat = cats.A().Count > 0 ? cats.At(0).S(string.Empty) : string.Empty;
                OpenForEdit(bpId, v.Str("name"), cat, v.Str("description"), v.Str("createdAt"));
                return true;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("草稿回填: " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// 收一张图片进表单（需求 5：点「选择封面图 / 选择截图」→ 游戏的文件浏览器 → 拿到绝对路径）。
        /// 判据一条条来，任何一条不合格都**不动已有那份**并回一个原因键，界面据此说人话：
        ///  · 扩展名必须是 png/jpg/jpeg（Cohtml 与公共 CDN 都吃得下这三种，别的格式不认）；
        ///  · 封面 ≤ 2 MB、单张截图 ≤ 6 MB（作者点名：正常照片就是 2 MB 左右，限制别按缩略图定）；
        ///  · 只读玩家选中的那**一个**文件，不递归目录、不读同名邻居（隐私口径）；
        ///  · 副本进临时目录（已挂成 coui 主机，界面能立刻看见这张图），保存时才拷进草稿的 preview/。
        /// </summary>
        /// <returns>空串 = 成功；否则是原因键</returns>
        public static string AddShot(string sourcePath, bool cover)
        {
            ShotError = string.Empty;
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) return "bad-file";
                string ext = Path.GetExtension(sourcePath);
                if (string.IsNullOrEmpty(ext)) return "bad-file";
                ext = ext.ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg") return "bad-file";

                FileInfo fi = new FileInfo(sourcePath);
                long limit = cover ? MAX_COVER_BYTES : MAX_THUMB_BYTES;
                if (fi.Length <= 0L) return "bad-file";
                if (fi.Length > limit) { ShotError = "too-big"; return "too-big"; }
                if (!cover && Thumbs.Count >= MAX_THUMBS) { ShotError = "full"; return "full"; }

                LocalLibrary.EnsureDirs();
                string id = string.IsNullOrEmpty(EditBpId) ? "form" : LocalLibrary.SafeSegment(EditBpId);
                string name = "shot-" + id + (cover ? "-cover" : "-t" + Thumbs.Count.ToString(CultureInfo.InvariantCulture)) + ext;
                string dst = Path.Combine(LocalLibrary.TempDir, name);
                if (File.Exists(dst)) { try { File.Delete(dst); } catch (Exception) { } }
                File.Copy(sourcePath, dst, true);

                Shot s = new Shot
                {
                    File = dst,
                    Ext = ext,
                    Bytes = fi.Length,
                    Url = "coui://" + LocalLibrary.CoverHost + "/" + name,
                };
                if (cover)
                {
                    TryDeleteOld(CoverShot);
                    CoverShot = s;
                }
                else
                {
                    Thumbs.Add(s);
                }
                Bump();
                return string.Empty;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("AddShot: " + ex.GetType().Name);
                ShotError = "io";
                return "io";
            }
        }

        /// <summary>
        /// 把「3D 面貌图」那张 SVG 收成封面（0.9.0 需求 10）。
        ///
        /// 为什么不走 <see cref="AddShot"/>：那条路是给**玩家挑的照片**用的，白名单只有 png/jpg/jpeg。
        /// 而这张图是模组自己画的矢量图 —— 走 <c>AddShot</c> 就得先把 SVG 转成位图，
        /// 那是另一套编码管线（还要多引一个 ImageConversion 模块），而工坊这一侧本来就吃 SVG：
        /// schema 的 cover 只要求 <c>^preview/</c>，<c>scripts/ingest-draft.mjs</c> 明确放行 .svg，
        /// 模组自己的默认封面 <c>preview/cover.svg</c> 早就是这么发的。
        ///
        /// 所以这里直接把它当封面挂上，**一个字节都不转** —— 界面上看到的与左边那张是同一份文件。
        /// </summary>
        /// <returns>空串 = 成功；否则是原因键（与 AddShot 同一套，界面按它说人话）</returns>
        public static string SetCoverFromViz(string svgPath)
        {
            ShotError = string.Empty;
            try
            {
                if (string.IsNullOrEmpty(svgPath) || !File.Exists(svgPath)) return "bad-file";
                FileInfo fi = new FileInfo(svgPath);
                if (fi.Length <= 0L) return "bad-file";
                // 上限仍按封面那张算：一张 845×520 的矢量图正常只有几百 KB，
                // 真超了说明渲染有 bug，宁可退回去也不把一份巨大的文件写进草稿
                if (fi.Length > MAX_COVER_BYTES) { ShotError = "too-big"; return "too-big"; }

                LocalLibrary.EnsureDirs();
                string id = string.IsNullOrEmpty(EditBpId) ? "form" : LocalLibrary.SafeSegment(EditBpId);
                string name = "shot-" + id + "-cover.svg";
                string dst = Path.Combine(LocalLibrary.TempDir, name);
                if (File.Exists(dst)) { try { File.Delete(dst); } catch (Exception) { } }
                File.Copy(svgPath, dst, true);

                TryDeleteOld(CoverShot);
                CoverShot = new Shot
                {
                    File = dst,
                    Ext = ".svg",
                    Bytes = fi.Length,
                    Url = "coui://" + LocalLibrary.CoverHost + "/" + name,
                };
                Bump();
                return string.Empty;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("SetCoverFromViz: " + ex.GetType().Name);
                ShotError = "io";
                return "io";
            }
        }

        /// <summary>移除一张截图或封面（副本立刻删：这是玩家刚选的本机文件，不留第二份）。</summary>
        public static void RemoveShot(int index)     // -1 = 封面
        {
            try
            {
                if (index < 0) { TryDeleteOld(CoverShot); CoverShot = NoShot; }
                else if (index < Thumbs.Count)
                {
                    TryDeleteOld(Thumbs[index]);
                    Thumbs.RemoveAt(index);
                    RenumberThumbs();
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("RemoveShot: " + ex.GetType().Name); }
            Bump();
        }

        /// <summary>拖拽排序的结果（需求 5：缩略图可以拖动改变前后）。越界就什么都不做，不猜玩家想要哪个顺序。</summary>
        public static void MoveThumb(int from, int to)
        {
            try
            {
                if (from < 0 || to < 0 || from >= Thumbs.Count || to >= Thumbs.Count || from == to) return;
                Shot s = Thumbs[from];
                Thumbs.RemoveAt(from);
                Thumbs.Insert(to, s);
                RenumberThumbs();
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("MoveThumb: " + ex.GetType().Name); }
            Bump();
        }

        /// <summary>删过/挪过之后把副本文件名重排成 t0..tN：仓库里的顺序按这个文件名走，界面上拖完必须一致。</summary>
        private static void RenumberThumbs()
        {
            try
            {
                string id = string.IsNullOrEmpty(EditBpId) ? "form" : LocalLibrary.SafeSegment(EditBpId);
                for (int i = 0; i < Thumbs.Count; i++)
                {
                    Shot s = Thumbs[i];
                    string want = "shot-" + id + "-t" + i.ToString(CultureInfo.InvariantCulture) + s.Ext;
                    if (Path.GetFileName(s.File) == want) continue;
                    string dst = Path.Combine(LocalLibrary.TempDir, want);
                    if (File.Exists(dst)) { TryDeleteOld(s); s.File = dst; s.Url = "coui://" + LocalLibrary.CoverHost + "/" + want; continue; }
                    File.Move(s.File, dst);
                    s.File = dst;
                    s.Url = "coui://" + LocalLibrary.CoverHost + "/" + want;
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("RenumberThumbs: " + ex.GetType().Name); }
        }

        private static void TryDeleteOld(Shot s)
        {
            try { if (s != null && s != NoShot && !string.IsNullOrEmpty(s.File) && File.Exists(s.File)) File.Delete(s.File); }
            catch (Exception) { /* 被 Cohtml 正显示着删不掉：那是临时目录里的东西，下次开机清扫会处理 */ }
        }

        /// <summary>表单里那些图在草稿 preview/ 里叫什么（模组建的封面固定 cover.svg，玩家给的按顺序 shot-i.ext）。</summary>
        public static string RepoPreviewOf(int index)     // 0 = 封面
        {
            if (index == 0) return CoverShot.File.Length > 0
                ? "preview/shot-0" + CoverShot.Ext : "preview/cover.svg";
            int i = index - 1;
            if (i < Thumbs.Count) return "preview/shot-" + index.ToString(CultureInfo.InvariantCulture) + Thumbs[i].Ext;
            return "preview/thumb.svg";
        }

        /// <summary>
        /// 面板上那颗「上传蓝图」提交上来的表单（0.8.0 起拆成两条：保存至草稿箱 / 上传工坊）。
        /// 采集是同步跑的（一次点击几百毫秒，理由见 DistrictCapture 的线程口径注释）：
        /// 所以回来就能定相位，调用方给的反馈是真实结果，而不是「我开始了」。
        /// <paramref name="publish"/> 只决定这份草稿**有没有排进投递队列**（见 MarkPending）；
        /// 客户端没有任何能写公共仓库的凭据，这是定死的纪律，所以这里不存在「直接发到工坊」这条代码路径。
        /// </summary>
        /// <returns>空串 = 成功；否则是失败键（前端按它取词条）</returns>
        public static string Save(Entity district, string name, string category, string description, bool publish)
        {
            if (State == Phase.Busy) return "busy";
            State = Phase.Busy;
            Detail = string.Empty;
            MissingCount = 0;
            TotalBytes = 0;
            Bump();

            string err;
            try { err = Run(district, name, category, description, publish); }
            catch (Exception ex)
            {
                State = Phase.Failed;
                Detail = "capture:" + ex.GetType().Name;
                BlueprintHubMod.log.Error("上传流程异常：" + ex.GetType().Name + " " + ex.Message);
                err = Detail;
            }
            Bump();
            if (err == null) err = Detail;
            // 0.8.0 需求 2：成功之后**不把 Done 留在界面上**。
            // 上一版就是在这里留了 Done，导致换任何一个区看按钮，那边都写着上一张蓝图的路径。
            if (string.IsNullOrEmpty(err)) State = Phase.Idle;
            return err ?? string.Empty;
        }

        /// <summary>
        /// 现场采集 → 编码 → 落盘（+ 收件进来的图一起放进草稿）。返回空串 = 成功。
        /// </summary>
        private static string Run(Entity district, string name, string category, string description, bool publish)
        {
            name = (name ?? string.Empty).Trim();
            description = (description ?? string.Empty).Trim();
            if (name.Length == 0) name = Editing && FormName.Length > 0 ? FormName : "Blueprint";
            if (name.Length > 48) name = name.Substring(0, 48);           // schema maxLength=48，超了截断而不是让 CI 打回
            if (description.Length > 2000) description = description.Substring(0, 2000);
            if (!CatalogKit.IsKnownCategory(category)) category = CatalogKit.CategoryIds[0];

            string author = IdentityKit.PlayerKey();
            if (string.IsNullOrEmpty(author) || !BlueprintId.IsAuthorKey(author))
            {
                State = Phase.Failed;
                Detail = "no-author-key";
                return Detail;
            }

            // 需求 2：蓝图属于**表单**，不属于区。区只是这一次采集的原料；采集完二者再无关系。
            if (district == Entity.Null)
            {
                State = Phase.Failed;
                Detail = "not-district";
                return Detail;
            }

            DistrictCapture.Result cap = DistrictCapture.Run(district);
            MissingCount = cap.Missing.Count;
            if (!cap.Ok)
            {
                State = Phase.Failed;
                Detail = cap.Error ?? "capture:unknown";
                return Detail;
            }

            CaptureModel m = cap.Model;
            SectionResult[] sections;
            try { sections = BpcCodec.Encode(m); }
            catch (Exception ex)
            {
                State = Phase.Failed;
                Detail = "encode:" + ex.GetType().Name;
                BlueprintHubMod.log.Error("编码失败：" + ex.GetType().Name + " " + ex.Message);
                return Detail;
            }

            long bytes = 0;
            for (int i = 0; i < sections.Length; i++) bytes += sections[i].Length;
            if (bytes > MAX_PACKAGE_BYTES)
            {
                State = Phase.Failed;
                Detail = "too-big:bytes:" + bytes.ToString(CultureInfo.InvariantCulture) + ":" + MAX_PACKAGE_BYTES;
                return Detail;
            }

            DateTime now = DateTime.UtcNow;

            // bpId：新建的在打开表单时就分配了（见 OpenNew）；万一没走到那一步（老入口/异常），这里补一个。
            string bpId = EditBpId;
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId))
            {
                bpId = BlueprintId.New(Guid.NewGuid(), author);
                if (!BlueprintId.IsValid(bpId)) { State = Phase.Failed; Detail = "bad-bpid"; return Detail; }
                EditBpId = bpId;
            }

            // createdAt：编辑时沿用那一张原来的创建时间，只把 updatedAt 推到今天 ——
            // 「最早创建/最晚创建」两个排序（0.4.0 需求 7）就是靠这条才不会被一次改名打乱。
            DateTime created = now;
            if (Editing)
            {
                DateTime t;
                if (!string.IsNullOrEmpty(FormCreated) && BrowseKit.TryParseIso(FormCreated, out t)) created = t;
            }

            // 模组自己画的那两张：封面（没给照片时用它）+ 一张纯形状/路网的示意缩略图（需求 5 的第一张缩略图）。
            string cover;
            try { cover = CoverSvg.Build(m, category, name); }
            catch (Exception ex) { cover = string.Empty; MissingCount++; BlueprintHubMod.log.Warn("预览生成失败：" + ex.GetType().Name); }
            string thumb;
            try { thumb = CoverSvg.BuildPlan(m, category); }
            catch (Exception ex) { thumb = string.Empty; BlueprintHubMod.log.Warn("缩略图生成失败：" + ex.GetType().Name); }

            // 预览文件清单：先封面（玩家给的照片优先，否则模组的 SVG），再按界面上的顺序排截图，
            // 模组图腾永远占一格 —— schema 的 screenshots 封顶 7 张，所以这里也按 7 张收。
            List<string> previewPaths = new List<string>();
            List<KeyValuePair<string, string>> previewWrites = new List<KeyValuePair<string, string>>();  // key = 仓库相对路径, value = 内容或源文件
            string coverPath;
            if (CoverShot.File.Length > 0)
            {
                coverPath = "preview/shot-0" + CoverShot.Ext;
                previewWrites.Add(new KeyValuePair<string, string>(coverPath, "file:" + CoverShot.File));
            }
            else
            {
                coverPath = "preview/cover.svg";
                previewWrites.Add(new KeyValuePair<string, string>(coverPath, "text:" + cover));
            }
            previewPaths.Add(coverPath);

            int slot = 1;
            for (int i = 0; i < Thumbs.Count && slot < 7; i++)
            {
                Shot s = Thumbs[i];
                if (s.File.Length == 0) continue;
                string p = "preview/shot-" + slot.ToString(CultureInfo.InvariantCulture) + s.Ext;
                previewWrites.Add(new KeyValuePair<string, string>(p, "file:" + s.File));
                previewPaths.Add(p);
                slot++;
            }
            if (thumb.Length > 0 && slot < 7 && !EditingHasPlan(previewPaths))
            {
                // 模组画的那张示意：没被玩家的照片挤掉时，固定排在截图列表的第一格（shot-1）
                string p = "preview/shot-" + slot.ToString(CultureInfo.InvariantCulture) + ".svg";
                previewWrites.Add(new KeyValuePair<string, string>(p, "text:" + thumb));
                previewPaths.Add(p);
                slot++;
            }

            BlueprintDraft d = new BlueprintDraft();
            d.BpId = bpId;
            d.AuthorId = author;
            d.AuthorName = AuthorName();
            d.Name = name;
            d.Description = description;
            d.Category = category;
            d.DistrictName = cap.DistrictName;
            d.GameBuild = Shorten(UnityEngine.Application.version, 16);
            d.GeneratorVersion = Shorten(BlueprintHubMod.kVersion, 16);
            d.CreatedUtc = created;
            d.UpdatedUtc = now;
            d.Model = m;
            d.Sections = sections;
            d.Cover = coverPath;
            for (int i = 1; i < previewPaths.Count; i++) d.Screenshots.Add(previewPaths[i]);
            for (int i = 0; i < cap.Missing.Count; i++) d.Missing.Add(Shorten(cap.Missing[i], 96));

            string meta;
            try { meta = MetaWriter.ToJson(d); }
            catch (Exception ex)
            {
                State = Phase.Failed;
                Detail = "meta:" + ex.GetType().Name;
                BlueprintHubMod.log.Error("meta 生成失败：" + ex.GetType().Name + " " + ex.Message);
                return Detail;
            }

            LocalLibrary.EnsureDirs();
            string dir = Path.Combine(LocalLibrary.DraftsDir, bpId);
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "blob"));
                Directory.CreateDirectory(Path.Combine(dir, "preview"));

                if (!LocalLibrary.WriteText(Path.Combine(dir, "meta.json"), meta + "\n"))
                {
                    State = Phase.Failed; Detail = "write:meta"; return Detail;
                }

                for (int i = 0; i < sections.Length; i++)
                {
                    SectionResult s = sections[i];
                    if (s.Empty) continue;
                    if (!IsHex(s.Sha16)) { MissingCount++; continue; }        // 名字不合法就整节丢掉，绝不拼出越界路径
                    if (!LocalLibrary.WriteBytes(Path.Combine(dir, "blob", s.Sha16 + ".bin"), s.Bytes))
                    {
                        State = Phase.Failed; Detail = "write:blob"; DeleteDraft(dir); return Detail;
                    }
                }

                // 预览：模组的 SVG 直接写文本；玩家选的图片从临时目录**拷一份进草稿**
                // （草稿此后自包含，投递脚本只认仓库形状，不需要玩家的本机文件还留着）
                bool coverStaged = false;
                for (int i = 0; i < previewWrites.Count; i++)
                {
                    string rel = previewWrites[i].Key;
                    string val = previewWrites[i].Value;
                    string dst = Path.Combine(dir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    bool ok;
                    if (val.StartsWith("text:", StringComparison.Ordinal))
                        ok = LocalLibrary.WriteText(dst, val.Substring(5));
                    else
                        ok = CopyIn(val.Substring(5), dst);
                    if (!ok) { MissingCount++; BlueprintHubMod.log.Warn("预览没放进去：" + rel); continue; }
                    if (rel == coverPath && rel.EndsWith(".svg", StringComparison.Ordinal)) coverStaged = true;
                }
                if (coverStaged || coverPath.EndsWith(".svg", StringComparison.Ordinal))
                    StageCover(bpId, cover);      // 面板与区卡片立刻能看到这张图
            }
            catch (Exception ex)
            {
                State = Phase.Failed;
                Detail = "write:" + ex.GetType().Name;
                DeleteDraft(dir);
                BlueprintHubMod.log.Error("草稿落盘失败：" + ex.GetType().Name + " " + ex.Message);
                return Detail;
            }

            // 「上传工坊」与「保存至草稿箱」的唯一区别就在这里：多一份待投递标记。
            // 客户端没有任何能写公共仓库的凭据（定死的纪律），所以「上传」= 排进投递队列，
            // 由作者那条搬运路（scripts/ingest-draft.mjs）收走；界面上那句话必须与这个事实一致。
            if (publish) MarkPending(dir, bpId);
            else TryClearPending(dir);

            BpId = bpId;
            DraftPath = dir;
            DraftName = name;
            TotalBytes = bytes;
            State = Phase.Done;
            PruneDrafts();
            BlueprintHubMod.log.Info("蓝图已生成 " + bpId + "（" + bytes + " 字节，缺采 " + MissingCount + " 项，" +
                (publish ? "已排投递" : "仅草稿") + "）→ " + dir);
            return string.Empty;
        }

        /// <summary>编辑时若列表里已经有模组画的那张示意，就不重复塞第二张。</summary>
        private static bool EditingHasPlan(List<string> paths)
        {
            if (!Editing) return false;
            for (int i = 0; i < paths.Count; i++) if (paths[i].EndsWith(".svg", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>把收件副本搬进草稿（同盘走 Move 会带走玩家的文件，所以一律 Copy）。</summary>
        private static bool CopyIn(string src, string dst)
        {
            try
            {
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Copy(src, dst, true);
                return true;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("copy " + src + ": " + ex.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// 待投递标记（需求 5 的「上传工坊」）：草稿目录里多一个 `pending-publish.json`。
        /// 作者的 <c>scripts/ingest-draft.mjs</c> 认这个文件：有 = 玩家按过「上传工坊」，无 = 只是本地草稿。
        /// 里面只写蓝图 ID 与时间 —— 不写任何账号信息，也不含任何凭据。
        /// </summary>
        public static void MarkPending(string dir, string bpId)
        {
            try
            {
                LocalLibrary.WriteText(Path.Combine(dir, "pending-publish.json"),
                    "{\"schemaVersion\":1,\"bpId\":\"" + (bpId ?? string.Empty) + "\"" +
                    ",\"queuedAt\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "\"}\n");
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("pending mark: " + ex.GetType().Name); }
        }

        private static void TryClearPending(string dir)
        {
            try
            {
                string f = Path.Combine(dir, "pending-publish.json");
                if (File.Exists(f)) File.Delete(f);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("pending clear: " + ex.GetType().Name); }
        }

        /// <summary>把封面同时放进已挂成 coui 主机的临时目录，面板立刻能看到这张图（文件名固定 → 清理目标也固定）。</summary>
        private static void StageCover(string bpId, string cover)
        {
            try
            {
                LocalLibrary.EnsureDirs();
                string file = Path.Combine(LocalLibrary.TempDir, "draft-" + SafeName(bpId) + ".svg");
                if (LocalLibrary.WriteText(file, cover))
                    CoverUrl = "coui://" + LocalLibrary.CoverHost + "/" + Path.GetFileName(file);
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("封面预览: " + ex.GetType().Name); }
        }

        /// <summary>草稿箱只留最近 KEEP_DRAFTS 张，其余整目录删掉（临时文件不留垃圾）。</summary>
        public static void PruneDrafts()
        {
            try
            {
                LocalLibrary.EnsureDirs();
                string root = LocalLibrary.DraftsDir;
                string[] dirs = Directory.GetDirectories(root);
                if (dirs.Length <= KEEP_DRAFTS) return;
                Array.Sort(dirs, (a, b) => Directory.GetLastWriteTimeUtc(a).CompareTo(Directory.GetLastWriteTimeUtc(b)));
                int drop = dirs.Length - KEEP_DRAFTS;
                for (int i = 0; i < drop; i++) DeleteDraft(dirs[i]);
                if (drop > 0) BlueprintHubMod.log.Info("草稿箱清理：" + drop + " 张最旧的已删除");
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("PruneDrafts: " + ex.GetType().Name); }
        }

        private static void DeleteDraft(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                if (!string.IsNullOrEmpty(CoverUrl) && !string.IsNullOrEmpty(DraftPath) && dir == DraftPath)
                {
                    string f = Path.Combine(LocalLibrary.TempDir, Path.GetFileName(new Uri(CoverUrl).LocalPath));
                    if (File.Exists(f)) File.Delete(f);
                    CoverUrl = string.Empty;
                }
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("删除草稿 " + dir + ": " + ex.GetType().Name); }
        }

        private static string Shorten(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max);
        }

        /// <summary>只留 [A-Za-z0-9-]：任何要进文件名的字符串都先过这一关（防路径穿越）。</summary>
        private static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "x";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length && sb.Length < 64; i++)
            {
                char c = s[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-') sb.Append(c);
            }
            return sb.Length == 0 ? "x" : sb.ToString();
        }

        private static bool IsHex(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 16) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        /// <summary>
        /// 作者显示名 = 本机 state/author.json 里那一个，第一次生成蓝图时随机分配（需求 5 的「首次进入分配一串数字」）。
        /// 有意**不**去读 Paradox 显示名：官方只有 async 的 Profile.Get()（research/api-PlatformManager.txt 里没有同步取名的入口），
        /// 而把账号显示名写进公开仓库里每张 meta.json 与「玩家账号不对外展示」相冲。该做的是给玩家一个可改的本机署名，不是抓账号。
        ///
        /// 0.5.0 需求 8：结果缓存一份。这条以前是**每次 Build() 都 EnsureDirs + ReadAllText + JSON 解析**，
        /// 而 Build() 由 getter 在「seq 变了」时跑 —— 每下载一张封面、每拖一格透明度滑条都会 Bump，
        /// 一次拖滑条就是几十上百回主线程磁盘 IO。署名一辈子只变一次，没有理由跟着 UI 刷新走。
        /// </summary>
        public static string AuthorName()
        {
            string cached = s_AuthorName;
            if (!string.IsNullOrEmpty(cached)) return cached;
            try
            {
                LocalLibrary.EnsureDirs();
                string file = Path.Combine(LocalLibrary.StateDir, "author.json");
                string text = LocalLibrary.ReadText(file);
                if (!string.IsNullOrEmpty(text))
                {
                    JsonValue v;
                    string err;
                    if (Json.TryParse(text, out v, out err))
                    {
                        string n = v.Str("name");
                        if (n.Length >= 4 && n.Length <= 48) { s_AuthorName = n; return n; }
                    }
                }
                string fresh = BlueprintId.RandomAuthorName(null);
                LocalLibrary.WriteText(file, "{\"schemaVersion\":1,\"name\":\"" + fresh + "\"}\n");
                s_AuthorName = fresh;
                return fresh;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("author name: " + ex.GetType().Name);
                return BlueprintId.RandomAuthorName(null);   // 失败不缓存：下次再来，别把异常值钉死
            }
        }

        private static string s_AuthorName;

        /// <summary>玩家改了署名（或将来做署名编辑）时调一次，让下一次 AuthorName() 重新读盘。</summary>
        public static void InvalidateAuthorName() { s_AuthorName = null; }

        /// <summary>
        /// 改昵称（0.6.0）。返回空串 = 成功；否则是一个失败键（前端拼 NICK_* 词条）。
        ///
        /// 落两处：
        ///  · `state/author.json` —— 本机生效，之后每张蓝图的 meta.json `authorName` 就是它
        ///    （schema 上限 48，本模组自己再卡 4~48 下限，太短的署名在列表里没法认）；
        ///  · `state/nickname-pending.json` —— **待发布档**。工坊仓库只有 owner 可写、客户端里
        ///    不许藏能写公共仓库的 token（作者 0.3.x 定死的纪律），所以「上服务器」走的还是那条
        ///    作者搬运路：`scripts/ingest-draft.mjs` 投递草稿时顺带把它发布成
        ///    `profiles/&lt;作者键&gt;.json`，别的客户端读得到（跨用户读：能）。
        ///    个人页会把这个文件读回来，告诉玩家「工坊上的署名」是哪一个、和本机一致不一致。
        /// </summary>
        public static string SaveAuthorName(string raw)
        {
            string name = SanitizeNick(raw);
            string bad = CheckNick(name);
            // 「字数够了但被洗光」不是「太短」：玩家打的是中文署名（需求 8 之前允许过），SanitizeNick 之后
            // 剩下空串，这时候回一句「署名要 4~48 个字符」是答非所问 —— 真实原因是**署名只能用英文**，
            // 因为头像是首字母画的（非拉丁文字取不出首字母）。判据与界面上那句 NICK_BAD_CHAR 同一口径。
            if (bad == "len" && !string.IsNullOrEmpty(raw) && raw.Trim().Length >= 4 && name.Length < raw.Trim().Length)
                bad = "char";
            if (bad.Length > 0) return bad;
            try
            {
                LocalLibrary.EnsureDirs();
                string quoted = JsonQuote(name);
                string file = Path.Combine(LocalLibrary.StateDir, "author.json");
                LocalLibrary.WriteText(file, "{\"schemaVersion\":1,\"name\":" + quoted + "}\n");
                string pend = Path.Combine(LocalLibrary.StateDir, "nickname-pending.json");
                LocalLibrary.WriteText(pend,
                    "{\"schemaVersion\":1,\"name\":" + quoted +
                    ",\"authorKey\":\"" + (IdentityKit.PlayerKey() ?? string.Empty) + "\"" +
                    ",\"savedAt\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "\"}\n");
                s_AuthorName = name;
                s_NickPending = 1;      // 刚写完待发布档：不等后台扫描，界面那行立刻改口
                return string.Empty;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("save nickname: " + ex.GetType().Name);
                return "io";
            }
        }

        /// <summary>
        /// 昵称清洗（0.8.0 需求 8：**只收英文**，因为默认头像就是「纯色底 + 名字首字母大写」，
        /// 非拉丁文字取不出那个字母，头像会变成一个空白块或一个奇怪的符号）。
        /// 允许：字母、数字、空格、点、下划线、连字符；首字符必须是字母；4~48 位（长度在 <see cref="SaveAuthorName"/> 判）。
        /// 与 dev-preview / scripts/ingest-draft.mjs / 工坊 build-catalog.mjs 的清洗规则**同源**，四处一起改。
        /// </summary>
        public static string SanitizeNick(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                bool letter = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z');
                bool digit = ch >= '0' && ch <= '9';
                bool ok = letter || digit || ch == ' ' || ch == '.' || ch == '_' || ch == '-';
                if (!ok) continue;
                sb.Append(ch);
                if (sb.Length >= 48) break;
            }
            return sb.ToString().Trim();
        }

        /// <summary>清洗之后还要过的两条：长度 4~48、首字符是字母。返回空串 = 合格。</summary>
        public static string CheckNick(string name)
        {
            if (name.Length < 4 || name.Length > 48) return "len";
            char c0 = name[0];
            bool letter = (c0 >= 'a' && c0 <= 'z') || (c0 >= 'A' && c0 <= 'Z');
            return letter ? string.Empty : "char";
        }

        /// <summary>最小 JSON 字符串转义：只可能出现 " 与 \ 与控制字符，前两者已在清洗里去掉。</summary>
        private static string JsonQuote(string s)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char ch in s)
            {
                if (ch == '"') sb.Append("\\\"");
                else if (ch == '\\') sb.Append("\\\\");
                else sb.Append(ch);
            }
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// 待发布档还在不在（= 本机署名与工坊上那份还可能不一致）。
        ///
        /// 需求 8：这条**不查盘**，只读缓存。写它的人有三个 —— <see cref="SaveAuthorName"/> 写完直接置 1、
        /// <see cref="RefreshNicknamePending"/>（后台扫盘时调）置实际结果、工坊侧 ingest 消费掉文件后
        /// 由下一次后台扫描带回 0。 getter 是每次状态刷新都跑的，主线程 File.Exists 就是红线。
        /// </summary>
        public static bool NicknamePending() { return s_NickPending == 1; }
        private static int s_NickPending = -1;      // -1 = 还没查过（第一次进个人页之前）

        /// <summary>后台扫一次盘刷新待发布标记（ProfileService.Scan 里调，不在主线程）。</summary>
        public static void RefreshNicknamePending()
        {
            try { s_NickPending = File.Exists(Path.Combine(LocalLibrary.StateDir, "nickname-pending.json")) ? 1 : 0; }
            catch (Exception) { }   // 查不动就把上一次的结果留着，别把未知当没有
        }

        private static void Bump()
        {
            BlueprintHubUISystem.BumpIfAny();
        }
    }
}
