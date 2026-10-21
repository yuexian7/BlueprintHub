using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.13.0 需求 10：**蓝图包上传请求体的唯一拼装处**（纯逻辑，一个游戏类型都不碰）。
    ///
    /// 为什么要抽出来：请求体是客户端与服务端之间唯一的那份「合同」。
    /// 它原先长在 `Workshop/WorkshopWrite.PublishPackage` 里（那个类引用 Http/线程/游戏类型），
    /// 于是「拼出来的 JSON 服务端到底收不收」这件事**离线一条都测不到** —— 只能等实机传一次看回执。
    ///
    /// 现在拆成两步：
    ///  · 这里只负责「字节进、JSON 出」（<see cref="Build"/>），连文件系统都不碰；
    ///  · 宿主（`PublishPackage`）负责读盘、发请求。
    /// 于是 `tests/t3 -- --pkg-body &lt;文件&gt;` 能用**真的编码链**造一份包体落盘，
    /// 再由 `tools/check-worker-e2e.mjs` 把它喂进**真的** Worker 校验函数 —— 这是唯一能在没有
    /// Cloudflare 账号的情况下证明「客户端拼的东西服务端收」的办法。
    ///
    /// 三个体积帽在这里再判一次（宿主也判）：多一层便宜的防线，
    /// 而且这里判的是**编码后**的真实字节数（base64 之后），与 Worker 的口径一致。
    /// </summary>
    public static class PackageBody
    {
        /// <summary>整包上限（原始字节）。与 Worker 的 `MAX_BP_TOTAL_BYTES` 同值 —— 由 check-worker-contract 钉住。</summary>
        public const long MAX_TOTAL_BYTES = 16L * 1024L * 1024L;

        /// <summary>单张预览图上限（原始字节）。与 Worker 的 `MAX_BP_PREV_BYTES` 同值。</summary>
        public const long MAX_PREVIEW_BYTES = 3L * 1024L * 1024L;

        /// <summary>meta.json 上限：schema 把所有字符串都夹住了，一份 meta 远小于这个数。</summary>
        public const int MAX_META_CHARS = 64 * 1024;

        /// <summary>一个分节：名字（16 位十六进制）与它的字节。</summary>
        public sealed class Blob
        {
            public string Sha16 = string.Empty;
            public byte[] Bytes;
        }

        /// <summary>一张预览图：文件名（不含目录）与它的字节。</summary>
        public sealed class Preview
        {
            public string Name = string.Empty;
            public byte[] Bytes;
        }

        /// <summary>
        /// 拼请求体。返回空串 = 成功（<paramref name="error"/> 为空）；否则 <paramref name="error"/> 是原因键。
        /// 与 Worker 的 `handleBpPublish` 逐字段对齐（字段名改一边就必须改另一边，`check-worker-contract` 钉着）。
        /// </summary>
        public static string Build(int proto, string bpId, string userId, string meta,
            IList<Blob> blobs, IList<Preview> previews, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) { error = "bad-id"; return string.Empty; }
            if (string.IsNullOrEmpty(userId) || !BlueprintId.IsAuthorKey(userId)) { error = "no-user"; return string.Empty; }
            // 鉴据的形状先自己校一遍：尾段必须就是这个用户（Worker 那边同样会拒，这里省一次白传）
            if (BlueprintId.AuthorOf(bpId) != userId) { error = "not-author"; return string.Empty; }
            if (string.IsNullOrEmpty(meta)) { error = "no-meta"; return string.Empty; }
            if (meta.Length > MAX_META_CHARS) { error = "meta-too-big"; return string.Empty; }

            long total = 0L;
            StringBuilder sb = new StringBuilder(meta.Length * 2 + 4096);
            sb.Append("{\"v\":").Append(proto.ToString(CultureInfo.InvariantCulture))
              .Append(",\"bpId\":").Append(Json.Quote(bpId))
              .Append(",\"userId\":").Append(Json.Quote(userId))
              .Append(",\"meta\":").Append(Json.Quote(meta));

            sb.Append(",\"blobs\":[");
            bool first = true;
            if (blobs != null)
            {
                for (int i = 0; i < blobs.Count; i++)
                {
                    Blob b = blobs[i];
                    if (b == null || b.Bytes == null || b.Bytes.Length == 0) continue;
                    if (!WorkerPathKit.IsHex16(b.Sha16)) { error = "bad-blob"; return string.Empty; }
                    total += b.Bytes.LongLength;
                    if (total > MAX_TOTAL_BYTES) { error = "too-big"; return string.Empty; }
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"sha16\":").Append(Json.Quote(b.Sha16))
                      .Append(",\"b64\":").Append(Json.Quote(Convert.ToBase64String(b.Bytes))).Append('}');
                }
            }
            sb.Append(']');

            sb.Append(",\"previews\":[");
            first = true;
            if (previews != null)
            {
                for (int i = 0; i < previews.Count; i++)
                {
                    Preview p = previews[i];
                    if (p == null || p.Bytes == null || p.Bytes.Length == 0) continue;
                    if (!IsSafePreviewName(p.Name)) continue;               // 不安全的文件名整张跳过，不拖垮整包
                    if (p.Bytes.LongLength > MAX_PREVIEW_BYTES) continue;    // 单张超帽就这张不发
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"name\":").Append(Json.Quote(p.Name))
                      .Append(",\"b64\":").Append(Json.Quote(Convert.ToBase64String(p.Bytes))).Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>
        /// 预览图文件名：只允许一层、只允许小写字母数字与 `.` `_` `-`（与 Worker 的 `RE_PREV_NAME` 同一条）。
        /// 带 `/` 或 `..` 的一律不发 —— 路径穿越在客户端也挡一道，不只靠服务端。
        /// </summary>
        public static bool IsSafePreviewName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
            char c0 = name[0];
            if (!((c0 >= 'a' && c0 <= 'z') || (c0 >= '0' && c0 <= '9'))) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }
    }
}
