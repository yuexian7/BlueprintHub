using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>一张待上传蓝图的完整草稿：表单字段 + 采集结果 + 编好的分节。</summary>
    public sealed class BlueprintDraft
    {
        public string BpId = string.Empty;
        public string AuthorId = string.Empty;
        public string AuthorName = string.Empty;
        public string Name = string.Empty;
        public string Description = string.Empty;
        /// <summary>
        /// v0.13.0 需求 1：社区类型是**一组**（作者要「可多选」）。第一项是主类型（封面配色 / 目录的 primary 口径）。
        /// 空 = 兜底成住宅区，长度受 schema 的 categories.enum 约束（只认 CatalogKit.CategoryIds 里那 7 个）。
        /// </summary>
        public string[] Categories = new string[0];
        public string DistrictName = string.Empty;
        public string GameBuild = string.Empty;
        public string GeneratorVersion = string.Empty;
        public DateTime CreatedUtc = DateTime.UtcNow;
        public DateTime UpdatedUtc;
        public CaptureModel Model = new CaptureModel();
        public SectionResult[] Sections = new SectionResult[0];

        /// <summary>预览图在仓库里的相对路径（schema 要求以 preview/ 开头）。</summary>
        public string Cover = "preview/cover.svg";

        /// <summary>
        /// 截图（0.8.0 需求 5）：不含封面本身，顺序就是玩家在界面上拖出来的顺序，
        /// 每一项都得是 <c>preview/</c> 开头的仓库相对路径（schema：maxItems 7）。
        /// </summary>
        public readonly List<string> Screenshots = new List<string>();

        /// <summary>没采到的东西，逐条如实记（界面上是「有 N 项没采到」，日志里是明细）。绝不静默吞。</summary>
        public readonly List<string> Missing = new List<string>();

        public int TotalBlobBytes
        {
            get
            {
                long t = 0;
                if (Sections != null)
                    for (int i = 0; i < Sections.Length; i++)
                        if (Sections[i] != null) t += Sections[i].Length;
                return t > int.MaxValue ? int.MaxValue : (int)t;
            }
        }
    }

    /// <summary>
    /// meta.json 生成器。**字段与 workshop 仓库的 schema/meta.schema.json 一一对应**（tests/t3 拿真实 schema
    /// 的 required 列表来核对这里确实写了那些键），改一边必须改另一边，否则玩家提交的蓝图会在 CI 被打回。
    /// 这里只产字符串，不碰文件系统（写盘在 Workshop/UploadService.cs）。
    /// </summary>
    public static class MetaWriter
    {
        public const int SCHEMA_VERSION = 1;

        /// <summary>screenshots 的张数上限：与 schema/meta.schema.json 的 maxItems 同一条，改一边必须改另一边。</summary>
        public const int MAX_SCREENSHOTS = 7;

        public static string Iso(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        public static string ToJson(BlueprintDraft d)
        {
            if (d == null) throw new ArgumentNullException("d");
            CaptureModel c = d.Model ?? new CaptureModel();
            long u = CatalogKit.U((long)Math.Round(c.AreaM2));

            JsonWriter w = new JsonWriter();
            w.BeginObj();
            w.Num("schemaVersion", SCHEMA_VERSION);
            w.Str("bpId", d.BpId);
            w.Str("authorId", d.AuthorId);
            w.Str("authorName", Clamp(d.AuthorName, 48));
            w.Str("name", Clamp(d.Name, 48));
            w.Str("description", Clamp(d.Description, 2000));
            // v0.13.0 需求 1：多选。schema 是 `minItems:1, uniqueItems:true`，所以这里**去重 + 至少一个**，
            // 而且只写 CatalogKit.CategoryIds 里那 7 个（写个别的进去工坊 builder 会整张拒收）。
            w.BeginArr("categories");
            string[] cats = d.Categories;
            int written = 0;
            if (cats != null)
            {
                for (int i = 0; i < cats.Length; i++)
                {
                    string one = cats[i];
                    if (!CatalogKit.IsKnownCategory(one)) continue;
                    bool dup = false;
                    for (int k = 0; k < i; k++) if (cats[k] == one) { dup = true; break; }
                    if (dup) continue;
                    w.Str(one);
                    written++;
                }
            }
            if (written == 0) w.Str(CatalogKit.CategoryIds[0]);
            w.End();
            w.Str("areaClass", CatalogKit.AreaClass(u));
            w.Str("createdAt", Iso(d.CreatedUtc));
            w.Str("updatedAt", Iso(d.UpdatedUtc == default(DateTime) ? d.CreatedUtc : d.UpdatedUtc));
            w.Str("gameBuild", Clamp(d.GameBuild, 16));
            w.Str("generatorVersion", Clamp(d.GeneratorVersion, 16));
            w.Str("districtName", Clamp(d.DistrictName, 64));

            w.BeginObj("bounds");
            w.Num("widthM", Round2(c.WidthM));
            w.Num("depthM", Round2(c.DepthM));
            w.Num("areaM2", Math.Round(c.AreaM2));
            w.Num("tilesX", c.TilesX);
            w.Num("tilesY", c.TilesY);
            w.End();

            w.BeginObj("anchors");
            w.Num("centerOffsetXM", Round2(c.MinX + (c.MaxX - c.MinX) * 0.5d - c.CenterX));
            w.Num("centerOffsetZM", Round2(c.MinZ + (c.MaxZ - c.MinZ) * 0.5d - c.CenterZ));
            w.Bool("centroidIsApproximate", c.CenterApproximate);
            w.End();

            w.BeginObj("sections");
            for (int i = 0; i < BpcCodec.kSectionNames.Length; i++)
            {
                string name = BpcCodec.kSectionNames[i];
                SectionResult s = d.Sections != null && i < d.Sections.Length ? d.Sections[i] : null;
                w.BeginObj(name);
                w.Str("sha16", s == null ? string.Empty : s.Sha16);
                w.Num("bytes", s == null ? 0 : s.Length);
                w.Str("codec", s == null || s.Empty ? string.Empty : s.Codec);
                w.End();
            }
            w.End();

            w.BeginObj("counts");
            w.Num("nodes", c.Nodes.Count);
            w.Num("segments", c.Edges.Count);
            Num(c, w, "buildings", "props", "trees");
            w.Num("zones", c.Blocks.Count);
            // v0.13.0 需求 5/9：路网总长（米）。作者要求上传页与详情页都显示「道路总长」，
            // 而上传页手里有 CaptureModel、详情页只有 meta —— 所以这个数必须进 meta。
            // 落到 0.1m（一位小数）：读侧只是显示，不需要厘米级精度，而且把它写细会让同一张蓝图
            // 因为浮点尾差算出不同字符串，白占内容寻址的缓存。
            w.Num("roadsM", Math.Round(c.TotalRoadLengthM, 1));
            w.End();

            w.Str("cover", d.Cover);

            // 截图（0.8.0 需求 5）：**空列表就不发这个键**，上限按 schema 的 7 张夹住 ——
            // 夹而不是报错，是因为多出来的是玩家自己选的图，让整张蓝图被 CI 打回比少一张图糟得多。
            // schema 里 screenshots 是可选的，老蓝图（0.7.0 及之前）没有这一份，
            // 读侧与 CI 都不该因为多了一个空数组而改判据。
            if (d.Screenshots != null && d.Screenshots.Count > 0)
            {
                w.BeginArr("screenshots");
                int shotCap = d.Screenshots.Count < MAX_SCREENSHOTS ? d.Screenshots.Count : MAX_SCREENSHOTS;
                for (int i = 0; i < shotCap; i++) w.Str(Clamp(d.Screenshots[i], 128));
                w.End();
            }

            w.BeginArr("assets");
            for (int i = 0; i < c.Assets.Count; i++)
            {
                CaptureAsset a = c.Assets[i];
                w.BeginObj();
                w.Str("name", Clamp(a.Name, 128));
                w.Str("prefabName", Clamp(a.PrefabName, 128));
                w.Str("kind", string.IsNullOrEmpty(a.Kind) ? "other" : a.Kind);
                if (a.ModId > 0)
                {
                    w.Num("modId", a.ModId);
                    w.Str("modName", Clamp(a.ModName, 96));
                }
                w.Bool("required", a.ModId > 0);
                w.End();
            }
            w.End();

            if (d.Missing.Count > 0)
            {
                w.BeginArr("missing");
                for (int i = 0; i < d.Missing.Count; i++) w.Str(d.Missing[i]);
                w.End();
            }
            w.End();
            return w.Finish();
        }

        /// <summary>buildings / props / trees 三个计数按资产 kind 分：一次遍历，不复制列表。</summary>
        private static void Num(CaptureModel c, JsonWriter w, string a, string b, string t)
        {
            long na = 0, nb = 0, nt = 0;
            for (int i = 0; i < c.Objects.Count; i++)
            {
                string k = c.Objects[i].Kind;
                if (k == "building") na++;
                else if (k == "tree") nt++;
                else nb++;
            }
            w.Num(a, na);
            w.Num(b, nb);
            w.Num(t, nt);
        }

        private static double Round2(double v)
        {
            return Math.Round(v, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>schema 对每个字符串都有 maxLength，超了宁可截断也别让 CI 打回整张蓝图。</summary>
        private static string Clamp(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
