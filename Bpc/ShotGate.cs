namespace BlueprintHub.Bpc
{
    /// <summary>
    /// 「实拍面貌图」的调度判据（v0.11.0，替代 0.9.0 的 VizGate.NeedsImage）。
    ///
    /// 为什么抽成纯函数：与 VizGate 同一条理由（《CS2 Mod Dev》§8）—— 宿主类
    /// <c>Workshop/DistrictShot.cs</c> 全是游戏类型（Entity / CameraController / RenderTexture），
    /// 判据留在里面就一分钱都测不到。剥出来之后「重开表单不许再拍一遍」「手动模式不许被自动重拍抢走」
    /// 这两条就进了 t3 的真值表。
    ///
    /// 与 VizGate 的两点不同，都来自 v0.11.0 需求 6 的作者定案：
    ///  · 多了一个 <c>"manual"</c> 态：自动拍摄失败后镜头留在斜拍位置让玩家自己拍。
    ///    这个态是**玩家刻意停留的地方**，Ensure 不许把它推翻（否则「自己拍」这条路会被抢走）。
    ///  · 没有 NeedsRecapture 那一条：实拍不跑采集（DistrictCapture 那条重活整个不需要了），
    ///    每幅的成本 = 一次离屏渲染 + 一次回读，「换一幅」本来就该真的换一幅。
    /// </summary>
    public static class ShotGate
    {
        /// <summary>
        /// 进表单 / 换区时**要不要发起一次拍摄**。
        /// 只有「上一幅就是这块地的、已经拍完了、文件还在」三条同时成立才跳过，缺一条就重拍 ——
        /// 宁可多拍一幅，也不能让玩家对着一块不属于这块地的旧图。
        /// <c>manual</c> 例外：那是玩家自己选的入口，自动路径永远不覆盖它。
        /// </summary>
        /// <param name="state">当前这张图的状态（"ready" 才算拍完；"manual" = 玩家自拍模式）。</param>
        /// <param name="hasUrl">有没有可以挂给 &lt;img&gt; 的地址。</param>
        /// <param name="sameDistrict">手上这张图是不是**同一块地**拍出来的。</param>
        /// <param name="fileExists">那份文件还在不在（开机 PurgeTemp、PruneOld 都可能把它收走）。</param>
        public static bool NeedsShot(string state, bool hasUrl, bool sameDistrict, bool fileExists)
        {
            if (state == "manual") return false;
            if (state != "ready") return true;
            if (!hasUrl) return true;
            if (!sameDistrict) return true;
            return !fileExists;
        }
    }
}
