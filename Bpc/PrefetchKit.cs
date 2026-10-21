using System;
using System.Collections.Generic;

namespace BlueprintHub.Bpc
{
    /// <summary>
    /// v0.13.0 需求 3：**meta 预取的去重与排队判据**（纯逻辑，一个游戏类型都不碰）。
    ///
    /// 为什么单独抽一份：预取本身是「后台拉一批 meta」这么件小事，但它有三处极易写成新卡顿源：
    ///  · **不去重** ⇒ 每翻一次页都把同样的 20 张重排一遍，队列越堆越长，玩家点进去要排在队尾；
    ///  · **队列不封顶** ⇒ 飞快翻十页就排了 200 个请求，真正想看的那张贴在最后；
    ///  · **只记「拉过」不记内容** ⇒ 点进去还得重拉一次，这一层纯属白花流量。
    /// 这三条都是**纯算术**，所以放这里让 `tests/t3` 逐条钉死，而不是埋在 `DetailService` 里靠实机看。
    ///
    /// 约定（调用方 `Workshop/DetailService` 照这个用）：
    ///  · <see cref="Plan"/>：给定「这一页的 id」+「已经成功的」+「队列里已有的」，算出**该入队的那几个**；
    ///  · <see cref="Stash"/> / <see cref="Take"/>：预取到手的内容存一份，点进去时**只兑现一次**。
    /// </summary>
    public static class PrefetchKit
    {
        /// <summary>队列上限。翻页快时后面的条目已经过时，丢掉比积压更对。</summary>
        public const int QueueMax = 40;

        /// <summary>「已成功预取」这张表的软上限：超了就整体清空（它只是去重表，丢了顶多重复拉一次）。</summary>
        public const int DoneMax = 400;

        /// <summary>「预取到的内容」这份缓存的软上限。</summary>
        public const int StashMax = 40;

        /// <summary>
        /// 算出这一页里**还需要入队**的 id（保持原顺序）。
        /// </summary>
        /// <param name="slice">当前这一页的 id（已按显示顺序）</param>
        /// <param name="done">已经成功预取过的 id</param>
        /// <param name="queued">队列里已经排着的 id</param>
        /// <param name="room">队列还能放几个（调用方传 QueueMax - 当前队列长度）</param>
        /// <param name="isValidId">id 形状校验（由调用方注入，免得这里依赖 BlueprintId 之外的东西）</param>
        public static List<string> Plan(IList<string> slice, ICollection<string> done, ICollection<string> queued,
            int room, Func<string, bool> isValidId)
        {
            List<string> plan = new List<string>();
            if (slice == null || slice.Count == 0 || room <= 0) return plan;
            for (int i = 0; i < slice.Count && plan.Count < room; i++)
            {
                string id = slice[i];
                if (string.IsNullOrEmpty(id)) continue;
                if (isValidId != null && !isValidId(id)) continue;
                if (done != null && done.Contains(id)) continue;      // 已经拉成功过：不重复拉
                if (queued != null && queued.Contains(id)) continue;  // 已经在队里：不重复排
                if (plan.Contains(id)) continue;                      // 同一页里出现两次（脏数据）：只排一次
                plan.Add(id);
            }
            return plan;
        }

        /// <summary>失败**不**记进 done —— 下次翻到这一页还要再试一次。</summary>
        public static bool ShouldMarkDone(bool success) { return success; }

        /// <summary>去重表要不要整体清空（超软上限时）。</summary>
        public static bool ShouldResetDone(int count) { return count > DoneMax; }

        /// <summary>内容缓存要不要整体清空（超软上限时）。</summary>
        public static bool ShouldResetStash(int count) { return count > StashMax; }

        /// <summary>
        /// 从「预取到的内容」里**取走**一份（取走即删：只兑现一次）。
        /// 返回 false = 没预取过这张，调用方走正常请求。
        /// </summary>
        public static bool Take<T>(Dictionary<string, T> stash, string bpId, out T value) where T : class
        {
            value = null;
            if (stash == null || string.IsNullOrEmpty(bpId)) return false;
            if (!stash.TryGetValue(bpId, out value)) return false;
            stash.Remove(bpId);
            return value != null;
        }
    }
}
