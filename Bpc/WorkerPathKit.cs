using System;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.13.0 需求 10：**仓库相对路径 → Worker 读取地址**的映射（纯逻辑，一个游戏类型都不碰）。
    ///
    /// 为什么单独抽出来：这条映射是「哪份数据在哪儿」的唯一判据 —— 读侧先走三条只读 CDN 镜像，
    /// 三条都拿不到才问 Worker。映射写错的表现很隐蔽：**不会报错**，只会静默地什么都读不到
    /// （于是玩家看到「蓝图包上传成功、但点进去一片空」）。而这种「静默」只有离线逐条钉才靠得住。
    ///
    /// 只认两种形状，别的一律返回 null（= 不转发）：
    ///  · <c>blob/&lt;sha16&gt;.bin</c>                     → <c>{base}/bp-blob?sha=&lt;sha16&gt;</c>
    ///  · <c>blueprints/&lt;author&gt;/&lt;bpId&gt;/meta.json</c> → <c>{base}/bp-meta?bpId=&lt;bpId&gt;</c>
    ///
    /// 预览图**不转发**：Worker 那边按 <c>bpprev/&lt;bpId&gt;/&lt;name&gt;</c> 存，而这里的入参是仓库相对路径，
    /// 两者对不上就不猜 —— 没封面时前端画占位图案，比给一张 404 的碎图好。
    /// 这也解释了为什么「我上传的」那些卡片在首页没有封面：那是刻意的，不是漏了。
    /// </summary>
    public static class WorkerPathKit
    {
        /// <summary>
        /// 仓库相对路径 → Worker 地址。认不出来（或基址为空）返回 null。
        /// <paramref name="baseUrl"/> 是 write-config.json 里那一格（形如 <c>https://…workers.dev</c>，不带尾斜杠）。
        /// </summary>
        public static string Url(string rel, string baseUrl)
        {
            if (string.IsNullOrEmpty(rel) || string.IsNullOrEmpty(baseUrl)) return null;
            string path = rel.Replace('\\', '/').TrimStart('/');
            string root = baseUrl.TrimEnd('/');

            if (path.StartsWith("blob/", StringComparison.Ordinal) && path.EndsWith(".bin", StringComparison.Ordinal))
            {
                string sha = path.Substring("blob/".Length, path.Length - "blob/".Length - ".bin".Length);
                if (!IsHex16(sha)) return null;
                return root + "/bp-blob?sha=" + sha;
            }

            if (path.StartsWith("blueprints/", StringComparison.Ordinal) && path.EndsWith("/meta.json", StringComparison.Ordinal))
            {
                string[] parts = path.Split('/');
                // blueprints/<author>/<bpId>/meta.json —— 正好四段（多一段少一段都不是我们认识的形状）
                if (parts.Length != 4) return null;
                if (!BlueprintId.IsValid(parts[2])) return null;
                // 作者段必须与 bpId 尾段一致（schema 与 CI 都钉着这条；不一致说明路径是拼错的，别转发）
                if (!string.Equals(parts[1], BlueprintId.AuthorOf(parts[2]), StringComparison.Ordinal)) return null;
                return root + "/bp-meta?bpId=" + parts[2];
            }

            return null;
        }

        /// <summary>16 位小写十六进制（分节名的形状，与 Bpc/BlueprintId.Hash16 同口径）。</summary>
        public static bool IsHex16(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 16) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }
    }
}
