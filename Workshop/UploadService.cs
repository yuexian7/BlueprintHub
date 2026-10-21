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

        /// <summary>
        /// v0.13.0 需求 5/9：**编辑一张已有蓝图时**，「蓝图信息」那一栏要显示的是**这张蓝图本身**的数字，
        /// 不是当前选中那块地重新采一遍的结果（两者可能根本不是同一块地）。
        /// 所以打开「编辑」时把 meta.json 里那份 counts/assets 读一次存这里；新建表单时为 null（那时用实时采集）。
        /// 读一次盘（一次点一次），不在每帧路径上 —— 与 <see cref="OpenDraftForm"/> 同一条口径。
        /// </summary>
        public static BlueprintInfo.Summary EditInfo;

        /// <summary>当前表单对应的蓝图 ID。新建 = 打开表单时就分配（ID 永不复用，空跑一次不留垃圾）；编辑 = 沿用那一张。</summary>
        public static string EditBpId = string.Empty;

        /// <summary>true = 这份表单是在改一张已有蓝图（保存时沿用它的 bpId 与 createdAt，只把 updatedAt 推到今天）。</summary>
        public static bool Editing;

        /// <summary>表单三个字段的本机回显值（前端是纯渲染器，不留第二份状态）。</summary>
        public static string FormName = string.Empty;
        /// <summary>
        /// v0.13.0 需求 1：社区类型改成**多选**（作者：「上传时社区类型标题后面加个（可多选）。社区类型可以多选」）。
        /// 顺序 = 玩家点选的先后顺序 —— 它同时决定封面用的主色（取第一个），所以顺序是有意义的数据，别排序。
        /// 至少一个：为空时按下单类兜底（schema 的 categories 是 minItems 1）。
        /// </summary>
        public static readonly List<string> FormCategories = new List<string>();
        public static string FormDesc = string.Empty;

        /// <summary>主类型 = 第一个选中的（封面配色、目录的「主类」都用它；没有就退住宅区）。</summary>
        public static string PrimaryCategory
        {
            get
            {
                for (int i = 0; i < FormCategories.Count; i++)
                    if (CatalogKit.IsKnownCategory(FormCategories[i])) return FormCategories[i];
                return CatalogKit.CategoryIds[0];
            }
        }

        /// <summary>
        /// 把一组类型归一成可进 meta 的那一份：去重、只留已知 id、保持玩家点选的先后顺序、至少一个。
        /// 采集/编码侧（<c>Run</c>）与界面（<c>CategoryList</c>）都走这一处 —— 两份判据迟早会分叉。
        /// </summary>
        public static string[] NormalizeCategories(IEnumerable<string> cats)
        {
            List<string> list = new List<string>();
            if (cats != null)
                foreach (string c in cats)
                {
                    if (!CatalogKit.IsKnownCategory(c) || list.Contains(c)) continue;
                    list.Add(c);
                }
            if (list.Count == 0) list.Add(CatalogKit.CategoryIds[0]);
            return list.ToArray();
        }

        /// <summary>表单里那一组类型的快照（去重、只留已知 id、至少一个）。</summary>
        public static string[] CategoryList()
        {
            List<string> list = new List<string>(FormCategories.Count);
            for (int i = 0; i < FormCategories.Count; i++)
            {
                string c = FormCategories[i];
                if (!CatalogKit.IsKnownCategory(c) || list.Contains(c)) continue;
                list.Add(c);
            }
            if (list.Count == 0) list.Add(CatalogKit.CategoryIds[0]);
            return list.ToArray();
        }

        /// <summary>把一组类型写进表单（去重 + 只收已知 id + 保底一个）。</summary>
        public static void SetCategories(IEnumerable<string> cats)
        {
            FormCategories.Clear();
            if (cats != null)
                foreach (string c in cats)
                {
                    if (!CatalogKit.IsKnownCategory(c) || FormCategories.Contains(c)) continue;
                    FormCategories.Add(c);
                }
            if (FormCategories.Count == 0) FormCategories.Add(CatalogKit.CategoryIds[0]);
        }

        /// <summary>
        /// v0.11.0 需求 8：「刚刚在这块屏上传成功」这一格状态。
        ///
        /// 为什么要在 C# 存而不是前端看那条 SUBMIT_OK toast 自己记：
        ///  · toast 三秒二就自己没了（Toast 那边的 m_ToastUntil），那颗按钮跟着消失 ——
        ///    而作者的原话是「上传成功之后按钮往右挪，给后面的上传留位置」，那是个**停留态**不是个一闪而过的动画；
        ///    玩家愣两秒再看，按钮就变回「上传工坊」了，再按一次就是把同一张传两遍。
        ///  · 前端自己记还撞上第二条：传成功之后这一屏换的是**一张全新表单**（新 bpId），
        ///    以前那条「bpId 变了就算换了表单」的重置判据会在同一帧把它抹掉，那颗按钮一辈子出不来。
        ///  · 这条纪律在 0.3.x 就立过（状态两边各存一份就会分叉），所以这里是 C# 一份、前端只渲染。
        ///
        /// 置真的地方只有一处（SubmitForm 的 publish 成功那支，且在 OpenNew 之后）；
        /// 归假的地方 = 任何一次「重新起一张表单」（Reset），所以玩家按「再传一张」、
        /// 从区面板重新进来、或去编辑别的蓝图，都会把它清掉。
        /// </summary>
        public static bool JustPublished = false;

        /// <summary>
        /// v0.13.0 需求 10：这一次发布**真的进了写入服务**（Worker 的 KV）。桥层据此强制重拉一次目录 ——
        /// 否则玩家传完回首页看不到自己刚传的那张（`Refresh(false)` 有 20 秒限流，会直接返回）。
        /// 与 <see cref="JustPublished"/> 分开两格：那一格管「界面上那颗『再传一张』按钮」，
        /// 这一格管「首页要不要重新拉目录」，判据不同（一个与部署无关，一个只在真传上去时才为真）。
        /// </summary>
        public static bool JustUploaded = false;

        /// <summary>
        /// 「蓝图名称默认跟着区域名称」（v0.10.0 需求 10）。
        ///
        /// 为什么要这一格：需求原话是「默认 = 区域名称，换区时跟着变；玩家改过就不再跟」。
        /// 「跟着变」与「不再跟」是同一条状态位的两面，而这块状态**只能有一份、必须在 C#**
        /// （前端各存一份就会分叉，0.3.x 的透明度是前车之鉴）。
        ///  · <b>false</b> = 这张表单的名字还没被人碰过 → <see cref="ApplyDistrictName"/> 会把区名填进去；
        ///  · <b>true</b>  = 玩家自己动过手 → 之后换区也不再覆盖。
        /// 判「动过手」的地方只有一处：<c>SubmitForm</c> 的 "form" 分支里，前端交回来的名字与 C# 存的**不一样**
        /// （不一样才置位）。为什么不能「收到 form 就置位」：区名回填之后前端会照常把同一个值发回来
        /// （失焦、换类型都走那条），一律置位就等于「刚跟过去一次名，之后就再也不跟了」。
        ///
        /// 编辑已有蓝图（<see cref="OpenForEdit"/>）一律置 true：那张蓝图本来就有名字，
        /// 「跟着区名」只对**新建**的表单有意义，不然点一下「编辑」就把作者起的名字冲成区名。
        /// </summary>
        public static bool FormNameTouched;

        /// <summary>
        /// 需求 10 的「跟着区名」这一步：没被玩家碰过、且这张表单是新建的，就把区名当作默认名。
        /// 区名为空（存档里量不出这块地）时什么都不做 —— 留空比填一个假名字好，
        /// 而且 <c>Save()</c> 那边本来就有兜底（空名退 "Blueprint"）。
        /// </summary>
        /// <param name="districtName">区名：玩家自己起的，**原样用**（需求 5：玩家数据不翻译、不加工）。</param>
        public static void ApplyDistrictName(string districtName)
        {
            if (FormNameTouched) return;
            if (Editing) return;
            string d = districtName == null ? string.Empty : districtName.Trim();
            if (d.Length == 0) return;
            if (d == FormName) return;
            FormName = Shorten(d, 64);      // 界面上 maxlength=64，与 meta 的 name 上限同口径
            Bump();
        }

        /// <summary>编辑时带来的原创建时间（ISO8601）；新建是空串，保存时用 now。</summary>
        public static string FormCreated = string.Empty;

        /// <summary>截图收件的三条上限（需求 5：正常照片 2 MB 左右，所以限制不能按缩略图那种几百 KB 定）。</summary>
        public const long MAX_COVER_BYTES = 2L * 1024L * 1024L;
        public const long MAX_THUMB_BYTES = 6L * 1024L * 1024L;
        public const int MAX_THUMBS = 7;             // v0.10.0 需求 12：作者要「一次最多选 7 张」—— schema 的 screenshots 封顶正好是 7（封面走 meta.cover 那一个字段，不占这一列）

        /// <summary>
        /// 仓库里 screenshots 那一列的槽位数：**与数据面契约同值**（blueprinthub-workshop/schema/meta.schema.json
        /// 的 screenshots.maxItems）。为什么单独列一个常量而不是直接复用 <see cref="MAX_THUMBS"/>：
        /// 上限是契约说的，收几张是界面说的，两者今天相等、将来界面想收更少时**不该顺手把契约改了**。
        /// </summary>
        public const int REPO_SHOT_SLOTS = 7;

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
            // v0.10.0 审查 C6：原先这里直接把 CoverShot 换成 NoShot，**没删那份副本** ——
            // 于是玩家换一张封面、旧封面那张 png 一直躺在临时目录里等下一次 PurgeTemp。
            // 删一张截图/挪一张截图都走 TryDeleteOld，放弃整张表单凭什么不删。
            // （NoShot 那份 File 是空串，TryDeleteOld 自己会跳过，不用在这里判分支。）
            TryDeleteOld(CoverShot);
            CoverShot = NoShot;
            for (int i = 0; i < Thumbs.Count; i++) TryDeleteOld(Thumbs[i]);
            Thumbs.Clear();
            Editing = false;
            EditBpId = string.Empty;
            FormName = FormDesc = FormCreated = string.Empty;
            FormCategories.Clear();
            EditInfo = null;
            JustPublished = false;        // 需求 8：这张表单不再是「刚传完的那一张」了
            FormNameTouched = false;      // 需求 10：新的一张表单重新开始跟区名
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
            SetCategories(new[] { category });
            Bump();
        }

        /// <summary>
        /// 打开一张**已有**蓝图的表单（详情页那颗「编辑」）。
        /// bpId 与 createdAt 沿用原来那份，所以重新生成的是同一张蓝图的更新版，不是多出一张新的（需求 2）。
        /// </summary>
        public static void OpenForEdit(string bpId, string name, string[] categories, string description, string createdAt)
        {
            if (State == Phase.Busy) return;
            Reset();
            if (!BlueprintId.IsValid(bpId)) { OpenNew(categories == null || categories.Length == 0 ? null : categories[0]); return; }
            Editing = true;
            EditBpId = bpId;
            FormName = name ?? string.Empty;
            // 需求 10：编辑一张**已有**蓝图时一律算「名字被人起过了」。
            // 不置这一格的话，玩家点「编辑」进去再换个区，作者给这张蓝图起的名字会被区名顶掉 ——
            // 而「默认名跟着区名」这条只对新建的表单有意义。
            FormNameTouched = true;
            SetCategories(categories);
            FormDesc = description ?? string.Empty;
            FormCreated = createdAt ?? string.Empty;
            EditInfo = ReadInfoFromMeta(bpId);
            Bump();
        }

        /// <summary>
        /// 从 <c>drafts/&lt;bpId&gt;/meta.json</c> 或 <c>content/&lt;bpId&gt;/meta.json</c> 读「蓝图信息」那份数字。
        /// 两处都可能（草稿还没下载 / 已下载的工坊蓝图），先草稿后内容；都没有就返回 null（界面显示「—」）。
        /// 只读一次、只读一个文件，且 bpId 先过 <see cref="BlueprintId.IsValid"/> —— 界面来的字符串不当路径用。
        /// </summary>
        private static BlueprintInfo.Summary ReadInfoFromMeta(string bpId)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return null;
            string[] dirs = { LocalLibrary.DraftOf(bpId), LocalLibrary.ContentOf(bpId) };
            for (int i = 0; i < dirs.Length; i++)
            {
                try
                {
                    string text = LocalLibrary.ReadText(Path.Combine(dirs[i], "meta.json"));
                    if (string.IsNullOrEmpty(text)) continue;
                    JsonValue v;
                    string err;
                    if (!Json.TryParse(text, out v, out err) || !v.IsObject) continue;
                    JsonValue c = v.Obj("counts");
                    long pkg = 0L;
                    JsonValue secs = v.Obj("sections");
                    for (int k = 0; k < BpcCodec.kSectionNames.Length; k++)
                        pkg += secs.Obj(BpcCodec.kSectionNames[k]).Long("bytes");
                    BlueprintInfo.Summary s = BlueprintInfo.FromMeta(
                        c.Num("roadsM"),     // 0.12.0 及更早的 meta 没有这一项 → 0（界面显示「—」那类 0 值由行判据处理）
                        c.Long("buildings"), c.Long("props"), c.Long("trees"),
                        c.Long("zones"), c.Long("segments"), c.Long("nodes"), pkg);
                    foreach (JsonValue a in v.Arr("assets").A())
                    {
                        if (s.Assets.Count >= BlueprintInfo.MAX_ASSETS) { s.AssetsTruncated = true; break; }
                        BlueprintInfo.Asset row = new BlueprintInfo.Asset();
                        row.Name = a.Str("name");
                        if (row.Name.Length == 0) row.Name = a.Str("prefabName");
                        row.Kind = a.Str("kind", "other");
                        long modId = a.Long("modId");
                        row.ModName = a.Str("modName");
                        row.ModId = modId > 0L ? modId.ToString(CultureInfo.InvariantCulture) : string.Empty;
                        row.FromMod = modId > 0L || row.ModName.Length > 0;
                        if (row.Name.Length == 0) continue;
                        s.Assets.Add(row);
                    }
                    return s;
                }
                catch (Exception ex) { BlueprintHubMod.log.Warn("蓝图信息读 " + bpId + ": " + ex.GetType().Name); }
            }
            return null;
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
                List<string> list = new List<string>();
                foreach (JsonValue one in cats.A()) { string c = one.S(string.Empty); if (c.Length > 0) list.Add(c); }
                OpenForEdit(bpId, v.Str("name"), list.ToArray(), v.Str("description"), v.Str("createdAt"));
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
        /// 把「面貌图」那张收成封面（0.9.0 需求 10 的「和3D面貌图一样」，作者 v0.12.0 改叫「直接用3D矢量图」）。
        ///
        /// v0.12.0 需求 6：来源文件现在是 **.svg**（矢量渲染），不再是 .png（实拍截图）。
        /// 所以这里必须**按来源文件的真实扩展名**落副本：
        ///  · 以前写死 ".png"，接上 SVG 之后会把一份 XML 文本命名成 .png ——
        ///    Cohtml 拿到 coui://…cover.png 会当 PNG 解，解不开就是一块碎图（而且提交时 CRC 也对不上）；
        ///  · 封面白名单因此要放行 svg（见 MAX_COVER_BYTES 上方那条注释与 ShotPickKit）。
        ///
        /// 与 <see cref="AddShot"/> 同一条语义，但**不走 AddShot**：那条按 Thumbs.Count 排名字，
        /// 封面这张要的是固定的 -cover 名（草稿目录与仓库 preview/ 都认这个名字）。
        /// </summary>
        /// <returns>空串 = 成功；否则是原因键（与 AddShot 同一套，界面按它说人话）</returns>
        public static string SetCoverFromShot(string pngPath)
        {
            ShotError = string.Empty;
            try
            {
                if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath)) return "bad-file";
                FileInfo fi = new FileInfo(pngPath);
                if (fi.Length <= 0L) return "bad-file";
                // 上限仍按封面那张算：SVG 正常 400~900 KB（几十万个多边形），
                // 真超了宁可退回去，也不把一份巨大的文件写进草稿
                if (fi.Length > MAX_COVER_BYTES) { ShotError = "too-big"; return "too-big"; }

                // 扩展名按来源文件取（v0.12.0：来源是 .svg）。写死 .png 会让 Cohtml 拿 PNG 解码器
                // 去解一段 XML 文本 —— 结果是封面碎图，而提交时的 CRC 还会对不上。
                string ext = (Path.GetExtension(pngPath) ?? string.Empty).ToLowerInvariant();
                if (ext != ".svg" && ext != ".png" && ext != ".jpg" && ext != ".jpeg") ext = ".png";

                LocalLibrary.EnsureDirs();
                string id = string.IsNullOrEmpty(EditBpId) ? "form" : LocalLibrary.SafeSegment(EditBpId);
                string name = "shot-" + id + "-cover" + ext;
                string dst = Path.Combine(LocalLibrary.TempDir, name);
                if (File.Exists(dst)) { try { File.Delete(dst); } catch (Exception) { } }
                File.Copy(pngPath, dst, true);

                TryDeleteOld(CoverShot);
                CoverShot = new Shot
                {
                    File = dst,
                    Ext = ext,
                    Bytes = fi.Length,
                    Url = "coui://" + LocalLibrary.CoverHost + "/" + name,
                };
                Bump();
                return string.Empty;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("SetCoverFromShot: " + ex.GetType().Name);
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

        /// <summary>
        /// 删过/挪过之后把副本文件名重排成 t0..tN：仓库里的顺序按这个文件名走，界面上拖完必须一致。
        ///
        /// <b>v0.13.0 需求 5 的根因就在这段里</b>。作者原话：「截图多张上传时左右调整顺序的小按钮没生效。」
        /// 上一版逐张「直接改成目标名」，撞上两步顺序问题：
        ///  · 交换 [A(叫 t0), B(叫 t1)] 时，第一步要把 B 改名成 t0 —— 而 t0 正被 A 占着，
        ///    那里写的是「先删掉占位那份再挪」，删掉的正好是 **A 的内容**；
        ///  · 接着第二张 A 从它原来的名字挪到 t1，于是 A 的图早就没了，两张指向互换过的内容。
        /// 玩家看到的正是「点箭头，顺序没变 / 图变错了」。
        ///
        /// 正确做法是**两阶段改名**（经典的 rename cycle 解法）：
        ///  ① 先把每一张挪到一个**本批次唯一**的临时名（绝对不会撞上任何现有文件）；
        ///  ② 再从临时名挪到最终名 t0..tN。
        /// 两阶段之间没有任何一步会覆盖别人的文件，于是交换、逆序、任意重排都对。
        /// 任何一步失败（文件被 Cohtml 占着）就停下并保持名字与列表一致 —— 顺序错一帧，比丢一张图便宜。
        /// </summary>
        private static void RenumberThumbs()
        {
            if (Thumbs.Count == 0) return;
            string id = string.IsNullOrEmpty(EditBpId) ? "form" : LocalLibrary.SafeSegment(EditBpId);
            string stamp = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);

            // ① 全部挪到唯一临时名。撞名的可能性来自同一毫秒的两次操作，所以再带一个计数器。
            for (int i = 0; i < Thumbs.Count; i++)
            {
                Shot s = Thumbs[i];
                if (s == null || string.IsNullOrEmpty(s.File)) continue;
                try
                {
                    string tmp = "shot-" + id + "-tmp" + stamp + "-" + i.ToString(CultureInfo.InvariantCulture) + s.Ext;
                    string dst = Path.Combine(LocalLibrary.TempDir, tmp);
                    if (File.Exists(dst)) { try { File.Delete(dst); } catch (Exception) { continue; } }
                    File.Move(s.File, dst);
                    s.File = dst;
                }
                catch (Exception ex)
                {
                    // 挪不动（正被显示）就**整批放弃**：半途重排会让列表顺序与文件名彻底对不上，
                    // 那比「这次没挪动」糟得多。已经挪到临时名的那些在下面 ② 里仍会被安排到最终名。
                    BlueprintHubMod.log.Warn("RenumberThumbs(tmp)[" + i + "]: " + ex.GetType().Name);
                }
            }

            // ② 临时名 → 最终名。目标位可能还躺着上一轮的旧文件（原先没挪走的），先删干净再挪。
            for (int i = 0; i < Thumbs.Count; i++)
            {
                Shot s = Thumbs[i];
                if (s == null || string.IsNullOrEmpty(s.File)) continue;
                try
                {
                    string want = "shot-" + id + "-t" + i.ToString(CultureInfo.InvariantCulture) + s.Ext;
                    string dst = Path.Combine(LocalLibrary.TempDir, want);
                    if (string.Equals(Path.GetFileName(s.File), want, StringComparison.OrdinalIgnoreCase))
                    {
                        s.Url = "coui://" + LocalLibrary.CoverHost + "/" + want;
                        continue;
                    }
                    if (File.Exists(dst)) File.Delete(dst);      // 只有本函数会产出这个名字，删它不会碰到别人的图
                    File.Move(s.File, dst);
                    s.File = dst;
                    s.Url = "coui://" + LocalLibrary.CoverHost + "/" + want;
                }
                catch (Exception ex)
                {
                    BlueprintHubMod.log.Warn("RenumberThumbs(final)[" + i + "]: " + ex.GetType().Name);
                }
            }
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
        public static string Save(Entity district, string name, string[] categories, string description, bool publish)
        {
            if (State == Phase.Busy) return "busy";
            State = Phase.Busy;
            Detail = string.Empty;
            MissingCount = 0;
            TotalBytes = 0;
            Bump();

            string err;
            try { err = Run(district, name, categories, description, publish); }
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
        private static string Run(Entity district, string name, string[] categories, string description, bool publish)
        {
            name = (name ?? string.Empty).Trim();
            description = (description ?? string.Empty).Trim();
            // v0.13.0 需求 5：**名称必填**（界面上的灰字占位是「必填」）。上一版空名字会兜底成 "Blueprint"，
            // 于是玩家不填也能传上去一张全叫 Blueprint 的蓝图。现在空名字直接拒绝，并给一个专门的原因键 ——
            // 界面据此把光标送回名称框，而不是把玩家扔回一句「上传失败」。
            if (name.Length == 0) { State = Phase.Failed; Detail = "no-name"; return Detail; }
            if (name.Length > 48) name = name.Substring(0, 48);           // schema maxLength=48，超了截断而不是让 CI 打回
            if (description.Length > 2000) description = description.Substring(0, 2000);

            // v0.13.0 需求 1：类型是**一组**。去重、只留已知 id、至少一个；第一个当主类型（封面配色与目录主类）。
            string[] cats = NormalizeCategories(categories);
            string category = cats[0];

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
            // v0.10.0 需求 12：界面上可以收 7 张了，这一列的封顶跟着从「6 张截图 + 图腾」变成「7 个槽位」，
            // 谁先占槽按界面上的顺序来（玩家的照片优先于模组画的示意），超出的那些**照实丢掉**而不是塞进仓库，
            // 因为 schema 的 maxItems 是数据面契约，客户端多塞一张 = 工坊 builder 直接拒收整张蓝图。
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
            for (int i = 0; i < Thumbs.Count && slot <= REPO_SHOT_SLOTS; i++)
            {
                Shot s = Thumbs[i];
                if (s.File.Length == 0) continue;
                string p = "preview/shot-" + slot.ToString(CultureInfo.InvariantCulture) + s.Ext;
                previewWrites.Add(new KeyValuePair<string, string>(p, "file:" + s.File));
                previewPaths.Add(p);
                slot++;
            }
            if (thumb.Length > 0 && slot <= REPO_SHOT_SLOTS && !EditingHasPlan(previewPaths))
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
            d.Categories = cats;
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
            bool lastPublishUploaded = false;
            if (publish)
            {
                // v0.13.0 需求 10：发布有**两条路**，按有没有部署 Worker 分流：
                //  · 部署了（writeOn）：直接把包传到 Worker 的 KV —— 这就是作者要的「服务器那边打通、能测上传」。
                //    传成功就不必再排投递队列（那份标记是给「作者本机 ingest」用的旁路）；
                //  · 没部署：照旧落 pending-publish.json，等作者本机的 ingest-draft 搬进公共仓库。
                // v0.13.0 需求 10 的**读回那一半**：传成功之后首页要能立刻看到它。
                // 判据（JustUploaded）留给桥层用 —— 那一刻目录里还没有这张，必须主动重拉一次
                // （`CatalogService.Refresh(false)` 有 20 秒限流，刚打开过面板的话它会**直接返回**，
                //  于是玩家传完回首页看到的还是旧列表，以为没传上去）。
                bool uploaded = false;
                if (Workshop.WorkshopWrite.Enabled)
                {
                    string upErr = Workshop.WorkshopWrite.PublishPackage(dir, bpId);
                    uploaded = upErr.Length == 0;
                    lastPublishUploaded = uploaded;
                    if (uploaded) TryClearPending(dir);
                    else
                    {
                        // 传失败**不静默**：留悬标记（下次投递还能救），并把原因记进 Detail 供界面说话
                        Detail = "upload:" + upErr;
                        BlueprintHubMod.log.Warn("蓝图包上传失败（已回退到投递队列）：" + upErr);
                    }
                }
                if (!uploaded) MarkPending(dir, bpId);
            }
            else TryClearPending(dir);

            BpId = bpId;
            DraftPath = dir;
            DraftName = name;
            TotalBytes = bytes;
            State = Phase.Done;
            // 只对「真的传到写入服务」的那一次置真：没部署/传失败时首页本来就不会多出这一张，
            // 那时去强制重拉一次目录只是白花 20 页的流量。
            JustUploaded = publish && lastPublishUploaded && Workshop.WorkshopWrite.Enabled;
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

                // v0.10.0 审查 C7：比较器里不许再调 Directory.GetLastWriteTimeUtc。
                // Array.Sort 的比较次数是 O(n log n)，每一次比较打**两趟**盘上元数据 ——
                // 草稿箱封顶 12 张、量小，但它跑在「保存草稿」那条路上（玩家按一次保存就是一次），
                // 而这条规矩写在《性能红线》里：能一次取完的盘上信息不留到比较器里。
                // 现在一次遍历把时间取成并列数组，排序只比内存里的数（两个数组同步交换）。
                long[] ticks = new long[dirs.Length];
                for (int i = 0; i < dirs.Length; i++)
                {
                    try { ticks[i] = Directory.GetLastWriteTimeUtc(dirs[i]).Ticks; }
                    catch (Exception) { ticks[i] = 0L; }    // 取不到就当最旧的，宁可多删一个也不留着涨
                }
                for (int i = 1; i < dirs.Length; i++)
                {
                    string d = dirs[i];
                    long tk = ticks[i];
                    int j = i - 1;
                    while (j >= 0 && ticks[j] > tk) { dirs[j + 1] = dirs[j]; ticks[j + 1] = ticks[j]; j--; }
                    dirs[j + 1] = d;
                    ticks[j + 1] = tk;
                }

                int drop = dirs.Length - KEEP_DRAFTS;
                for (int i = 0; i < drop; i++) DeleteDraft(dirs[i]);
                if (drop > 0) BlueprintHubMod.log.Info("草稿箱清理：" + drop + " 张最旧的已删除");
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("PruneDrafts: " + ex.GetType().Name); }
        }

        /// <summary>
        /// 删掉本机那一份草稿（v0.11.0 需求 1：草稿箱卡片右下角那颗垃圾桶）。
        /// bpId 先过 <see cref="BlueprintId.IsValid"/> 再过 <see cref="LocalLibrary.SafeSegment"/>：
        /// 界面上任何字符串都不许当成路径片段（安全审查第一条）。
        /// 正在表单里编辑的恰好是这一张时，一并把表单收掉 —— 否则玩家对着一张已经被删掉的草稿继续按「保存」。
        /// </summary>
        /// <returns>空串 = 删掉了；否则失败键（bad-id / not-found / io）</returns>
        public static string RemoveDraft(string bpId)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) return "bad-id";
            try
            {
                string dir = Path.Combine(LocalLibrary.DraftsDir, LocalLibrary.SafeSegment(bpId));
                if (!Directory.Exists(dir)) return "not-found";

                // 这张草稿的投递标记先读出来：删了草稿就等于撤回上传，pending-publish.json 跟着目录一起没了，
                // 不需要单独处理 —— 但**如果它已经进了 dev-catalog 那份本地投递队列**，那边留着一条会 404 的记录，
                // 所以这里只删目录，队列那侧由读取方（作者搬运的 ingest-draft）按「找不到目录」自然跳过。
                DeleteDraft(dir);
                if (EditBpId == bpId) Reset();
                BlueprintHubMod.log.Info("草稿已删除：" + bpId);
                return string.Empty;
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("RemoveDraft: " + ex.GetType().Name);
                return "io";
            }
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
        ///
        /// <b>v0.13.0 需求 2：未登录时不生成、不落盘，返回空串。</b>
        /// 作者原话「退出登录后用户id还是存在？用户id的信息也删掉啊，完全回到需要登录 paradox 账户界面之前的状态。」
        /// 上一版退出时删掉了 author.json，可下一次 Build() 立刻走到这里、发现文件不在就**又造一个名字写回去** ——
        /// 玩家看到的就是「退了又冒出个人数据」。署名是账号侧的东西，没有登录态就没有它。
        /// </summary>
        public static string AuthorName()
        {
            // 未登录 = 没有署名（也不许顺手造一个写盘）。这条在读取之前判，缓存也不填。
            if (!Platform.AccountKit.LoggedInNow) return string.Empty;
            string cached = s_AuthorName;
            if (!string.IsNullOrEmpty(cached)) return cached;
            try
            {
                LocalLibrary.EnsureDirs();
                string file = LocalLibrary.AuthorFile;      // v0.12.0：路径的唯一出处（退出登录删的也是这一份）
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
