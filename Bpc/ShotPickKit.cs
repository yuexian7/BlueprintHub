using System;
using System.Collections.Generic;
using System.IO;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「从 Windows 资源管理器选进来的那一批文件」的收口判据（v0.10.0 需求 12）。
    ///
    /// 为什么单独一个纯函数：真正的「选文件」只有实机能验（原生对话框、零售版里画不画得出来都是机器测不到的），
    /// 但**拿到一串路径之后**该收哪些、该丢哪些，是纯字符串运算 ——
    /// 按《CS2 Mod Dev》§8 把它从 <c>Platform/NativeOpenDialog.cs</c> 里剥出来，这一层就能进 t3 钉死。
    ///
    /// 三条纪律，都是「界面看起来没问题、数据面才炸」那一类：
    ///  · **扩展名白名单再判一遍**。对话框的过滤器只是给玩家看的建议：在资源管理器里手敲 <c>*.*</c>
    ///    就能选进 .txt / .exe。而这些字节会被原样拷进草稿的 <c>preview/</c> 并写进 <c>meta.json</c> 的
    ///    <c>screenshots</c> —— 工坊那侧 <c>scripts/ingest-draft.mjs</c> 与 builder 会直接拒收整张蓝图。
    ///    与 <c>UploadService.AddShot</c> 同一条白名单，两处必须一致（png / jpg / jpeg）。
    ///  · **张数封顶**。玩家一次能选几十张，而 <c>screenshots.maxItems</c> 是 7：
    ///    超出的照实丢掉并在界面上说一句，不是「先收下再说」。
    ///  · **去重**。同一张图被选到两次（跨目录、或 8.3 短名与长名各一份）会占掉两个槽位，
    ///    而仓库里 <c>preview/shot-N</c> 是按顺序编号的 —— 重复的那份只会让玩家以为「我明明选了 7 张怎么只有 5 张」。
    /// </summary>
    public static class ShotPickKit
    {
        /// <summary>与 <c>UploadService.AddShot</c> 完全一致的三种扩展名（小写、带点）。</summary>
        public static readonly string[] kExtensions = { ".png", ".jpg", ".jpeg" };

        /// <summary>一次最多收进几张：与 <c>UploadService.MAX_THUMBS</c> 同值，由调用方传进来（这里不认识 UploadService，才能保持纯函数）。</summary>
        public const int DEFAULT_MAX = 7;

        /// <summary>这一个文件能不能当截图收（只看扩展名；大小与可读性由 <c>AddShot</c> 那一步判）。</summary>
        public static bool IsImage(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext;
            try { ext = Path.GetExtension(path); }
            catch (Exception) { return false; }        // 玩家能拼出 GetExtension 都会抛的怪串（例如含无效字符）
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            for (int i = 0; i < kExtensions.Length; i++) if (kExtensions[i] == ext) return true;
            return false;
        }

        /// <summary>
        /// 收口：白名单 → 去重 → 截到 <paramref name="max"/> 张，顺序保持玩家选的顺序（界面上的顺序就是它）。
        /// 返回的数组长度可能小于输入 —— 调用方拿两个数一比就知道要不要说「有 N 张没用上」。
        /// </summary>
        public static string[] Accept(string[] picked, int max)
        {
            if (picked == null || picked.Length == 0 || max <= 0) return new string[0];
            List<string> outPaths = new List<string>(picked.Length < 32 ? picked.Length : 32);
            // OrdinalIgnoreCase：Windows 路径大小写不敏感，"D:\A.PNG" 与 "d:\a.png" 是同一张图
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < picked.Length; i++)
            {
                string p = picked[i];
                if (string.IsNullOrEmpty(p)) continue;
                if (!IsImage(p)) continue;
                if (!seen.Add(p)) continue;
                outPaths.Add(p);
                if (outPaths.Count >= max) break;      // 封顶：多出来的不收回，界面上照实说
            }
            return outPaths.ToArray();
        }

        /// <summary>
        /// 被丢掉几张（= 玩家选了但没收下的）：界面上那句「一次最多 N 张，多出的 M 张没收到」要这个数。
        /// 单独一个函数是因为它必须与 <see cref="Accept"/> 用同一套判据，两处算法不一致就会有一句假话。
        /// </summary>
        public static int Dropped(string[] picked, int max)
        {
            if (picked == null) return 0;
            int kept = Accept(picked, max).Length;
            int total = 0;
            for (int i = 0; i < picked.Length; i++) if (!string.IsNullOrEmpty(picked[i])) total++;
            return total > kept ? total - kept : 0;
        }
    }
}
