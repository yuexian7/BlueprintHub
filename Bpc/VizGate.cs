namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「3D 面貌图」这两条调度判据（v0.10.0 需求 15 + 审查 B3）。
    ///
    /// 为什么抽成纯函数：两条判断原先直接长在 <c>Workshop/DistrictViz.cs</c> 里，
    /// 而那个类持有 <c>Unity.Entities.Entity/EntityManager</c> —— 按《CS2 Mod Dev》§8，
    /// 它一分钱都测不到（离线壳里连类型都加载不了）。抽成对基元的判断之后，
    /// 「重开上传视图不许再画一遍」「换一幅不许重采」这两条就进了 t3 的真值表。
    ///
    /// 需求原话（作者 2026-10-12）：
    ///  · 「3D 渲染图渲染后**不要自动重新渲染**；草稿箱点击不重新生成」；
    ///  · 「区面板上传按钮每次点击都是独立的新蓝图」—— 那是**蓝图 ID** 的事（<c>UploadService.OpenNew</c>
    ///    每次分配新 bpId），跟这张预览图无关：同一块地连着开两次表单，图应当是同一张。
    /// </summary>
    public static class VizGate
    {
        /// <summary>
        /// 进表单 / 换区时**要不要发起一次生成**。
        /// 只有「上一幅就是这块地的、已经画完了、文件还在」这三条同时成立才跳过，缺一条就重画 ——
        /// 宁可多画一幅，也不能让玩家对着一块不属于这块地的旧图。
        /// </summary>
        /// <param name="state">当前那张图的状态（<c>"ready"</c> 才算画完）。</param>
        /// <param name="hasUrl">有没有可以挂给 &lt;img&gt; 的地址。</param>
        /// <param name="sameDistrict">手上这张图是不是**同一块地**画出来的。</param>
        /// <param name="fileExists">那份文件还在不在（开机 PurgeTemp、卸载、PruneOld 都可能把它收走）。</param>
        public static bool NeedsImage(string state, bool hasUrl, bool sameDistrict, bool fileExists)
        {
            if (state != "ready") return true;
            if (!hasUrl) return true;
            if (!sameDistrict) return true;
            return !fileExists;
        }

        /// <summary>
        /// 这一次生成**要不要重跑采集**（B3）。
        /// 「换一幅」只换一个种子 —— 这块地的数据一个字没变，重跑一遍 <c>DistrictCapture.Run</c>
        /// （落叶四叉树 + 地形采样）纯属白干，连点五下就是主线程连卡五下（需求 8 的红线）。
        /// 命中缓存的三个条件：同一块地（调用方按实体 + 环长 + 首点判，与 <c>DistrictGeometry.Cache</c> 同判据）、
        /// 缓存没过期、缓存里确实有东西。
        /// </summary>
        /// <param name="cacheHasModel">缓存里有没有那份采集结果。</param>
        /// <param name="sameDistrict">缓存那份是不是**这块地**的。</param>
        /// <param name="expired">缓存是不是已经过期（过期照实重采，不拿几分钟前的图骗人）。</param>
        public static bool NeedsRecapture(bool cacheHasModel, bool sameDistrict, bool expired)
        {
            if (!cacheHasModel) return true;
            if (!sameDistrict) return true;
            return expired;
        }
    }
}
