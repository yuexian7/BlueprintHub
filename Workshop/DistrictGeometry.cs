using System;
using System.Collections.Generic;
using System.Globalization;
using BlueprintHub.Bpc;
using Game.Areas;
using Unity.Collections;
using Unity.Entities;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 市辖区的几何小工具（0.8.0 从 <c>DistrictUploadSection</c> 里搬出来的，因为现在有两个读者）：
    ///  · 区面板那一行的面积数字与轮廓（每帧跟着面板刷新，必须带缓存）；
    ///  · 「重新选择区域」那个下拉：把当前存档里所有市辖区列出来（只在玩家点开时扫一次）。
    ///
    /// 为什么只有一处算鞋带公式：两处各写一份的话，「面板上 1234u、下拉里 1240u」这种对不上
    /// 是迟早的事，而玩家会当成 bug 报上来。
    ///
    /// 线程口径：全部**必须在主线程**调用 —— EntityQuery / DynamicBuffer 都不是线程安全的，
    /// 而这两个调用点（面板刷新、点按钮）本来就在主线程上。
    /// </summary>
    public static class DistrictGeometry
    {
        /// <summary>轮廓最多多少个点：只是给玩家看「这块地是什么形状」，不是拿去做几何计算。</summary>
        public const int MAX_RING_POINTS = 128;

        /// <summary>下拉里最多列多少个区：存档里几百个区的玩家极少，封顶只为别让一条 JSON 撑爆。</summary>
        public const int MAX_OPTIONS = 200;

        /// <summary>缓存键（实体 + 环长 + 首点坐标）：区界被动过时这三项必然有一项变。</summary>
        public struct Cache
        {
            public Entity Ent;
            public int Ring;
            public double KeyX;
            public double KeyZ;
            public long AreaU;
            public string RingPts;
            public bool Valid;

            public static Cache Empty { get { return new Cache { Ent = Entity.Null, Ring = -1, Valid = false }; } }
        }

        /// <summary>
        /// 量一个区的面积（u）与归一化轮廓（0..1000 的 "x,y;x,y"）。
        /// <paramref name="cache"/> 命中时一个算术都不跑（返回上一次的结果）；没命中就重算并把结果写回它。
        /// 失败（不是区 / 环少于 3 点 / 抛异常）返回 false 并把 cache 置空 —— 调用方按「这块量不出来」处理，
        /// 绝不抛出去：这一段跑在游戏的 PerformUpdate 里，而它不 catch。
        /// </summary>
        public static bool Measure(EntityManager em, Entity e, ref Cache cache, out long areaU, out string ring)
        {
            areaU = 0L;
            ring = string.Empty;
            try
            {
                if (em == null || e == Entity.Null || !em.HasBuffer<Game.Areas.Node>(e))
                {
                    cache = Cache.Empty;
                    return false;
                }
                DynamicBuffer<Game.Areas.Node> nodes = em.GetBuffer<Game.Areas.Node>(e, true);
                int n = nodes.Length;
                if (n < 3) { cache = Cache.Empty; return false; }

                Unity.Mathematics.float3 first = nodes[0].m_Position;
                if (cache.Valid && cache.Ent == e && cache.Ring == n && cache.KeyX == (double)first.x && cache.KeyZ == (double)first.z)
                {
                    areaU = cache.AreaU;
                    ring = cache.RingPts ?? string.Empty;
                    return true;
                }

                double a = 0d;
                double minX = double.MaxValue, maxX = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    Unity.Mathematics.float3 pi = nodes[i].m_Position;
                    Unity.Mathematics.float3 pj = nodes[j].m_Position;
                    a += (double)pi.x * (double)pj.z - (double)pj.x * (double)pi.z;
                    double x = (double)pi.x, z = (double)pi.z;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (z < minZ) minZ = z;
                    if (z > maxZ) maxZ = z;
                }
                areaU = CatalogKit.U((long)Math.Round(Math.Abs(a) * 0.5d));
                ring = BuildRingPts(nodes, n, minX, maxX, minZ, maxZ);

                cache.Ent = e;
                cache.Ring = n;
                cache.KeyX = (double)first.x;
                cache.KeyZ = (double)first.z;
                cache.AreaU = areaU;
                cache.RingPts = ring;
                cache.Valid = true;
                return true;
            }
            catch (Exception ex)
            {
                cache = Cache.Empty;
                WarnOnce("Measure", ex);
                return false;
            }
        }

        /// <summary>一个区的面积（u），不算轮廓：给「重新选择区域」那一列用。</summary>
        public static long AreaU(EntityManager em, Entity e)
        {
            Cache c = Cache.Empty;
            long u; string ring;
            return Measure(em, e, ref c, out u, out ring) ? u : 0L;
        }

        /// <summary>
        /// 这块地的**缓存键**（环长 + 首点坐标），与 <see cref="Cache"/> 的命中判据同一条，
        /// 但不算面积、不拼轮廓串 —— 给 3D 面貌图的采集缓存（v0.10.0 B3）用。
        ///
        /// 为什么这三个数够用：区界被动过（改边界 / 合并拆分）时点数或首点必变；
        /// 区被删掉重建时实体本身就不认了（<c>EntityManager.HasComponent&lt;District&gt;</c> 那一步先挡住）。
        /// 反过来，**在区界内新建路/楼不会变** —— 这正是 B3 想要的（同一块地连点「换一幅」不该重采），
        /// 代价是玩家改完城内建筑再回表单，两分钟内可能看到的是上一份面貌。
        /// 这条边界写在 <see cref="DistrictViz"/> 的注释里，界面侧的兜底是「换一幅」与重开表单都会走真采集。
        /// </summary>
        public static bool Signature(EntityManager em, Entity e, out int ring, out double keyX, out double keyZ)
        {
            ring = -1; keyX = 0d; keyZ = 0d;
            try
            {
                if (em == null || e == Entity.Null || !em.HasBuffer<Game.Areas.Node>(e)) return false;
                DynamicBuffer<Game.Areas.Node> nodes = em.GetBuffer<Game.Areas.Node>(e, true);
                int n = nodes.Length;
                if (n < 3) return false;
                Unity.Mathematics.float3 first = nodes[0].m_Position;
                ring = n; keyX = (double)first.x; keyZ = (double)first.z;
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("Signature", ex);
                return false;
            }
        }

        /// <summary>
        /// 区界包围盒的中心（世界米）= 蓝图套用的落点（需求 11）。
        /// 用包围盒中心而不是质心：玩家看的是「这块地的中间」，而共线/凹多边形的质心会跑到地界外面去
        /// （采集侧算 CenterX/CenterZ 时就把退化情况标成 <c>CenterApproximate</c>，同一个坑）。
        /// </summary>
        public static bool CenterOf(EntityManager em, Entity e, out double x, out double z)
        {
            x = 0d; z = 0d;
            try
            {
                if (em == null || e == Entity.Null || !em.HasBuffer<Game.Areas.Node>(e)) return false;
                DynamicBuffer<Game.Areas.Node> nodes = em.GetBuffer<Game.Areas.Node>(e, true);
                int n = nodes.Length;
                if (n < 3) return false;
                double minX = double.MaxValue, maxX = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    Unity.Mathematics.float3 p = nodes[i].m_Position;
                    if (p.x < minX) minX = p.x;
                    if (p.x > maxX) maxX = p.x;
                    if (p.z < minZ) minZ = p.z;
                    if (p.z > maxZ) maxZ = p.z;
                }
                x = (minX + maxX) * 0.5d;
                z = (minZ + maxZ) * 0.5d;
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("CenterOf", ex);
                return false;
            }
        }

        /// <summary>
        /// 区界包围盒中心到最远角点的距离（世界米）= 实拍面貌图凑镜头距离用的那个「这块地有多大」。
        /// 用包围盒而不是面积：镜头要装的是**形状的外接**，不是面积等效圆 —— 一条细长区按面积算会算得镜头太近。
        /// 读不出来（不是区 / 环少于 3 点）返回 0，调用方自己给下限。
        /// </summary>
        public static double RadiusOf(EntityManager em, Entity e)
        {
            try
            {
                if (em == null || e == Entity.Null || !em.HasBuffer<Game.Areas.Node>(e)) return 0d;
                DynamicBuffer<Game.Areas.Node> nodes = em.GetBuffer<Game.Areas.Node>(e, true);
                int n = nodes.Length;
                if (n < 3) return 0d;
                double minX = double.MaxValue, maxX = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    Unity.Mathematics.float3 p = nodes[i].m_Position;
                    if (p.x < minX) minX = p.x;
                    if (p.x > maxX) maxX = p.x;
                    if (p.z < minZ) minZ = p.z;
                    if (p.z > maxZ) maxZ = p.z;
                }
                double dx = (maxX - minX) * 0.5d, dz = (maxZ - minZ) * 0.5d;
                return Math.Sqrt(dx * dx + dz * dz);
            }
            catch (Exception ex)
            {
                WarnOnce("RadiusOf", ex);
                return 0d;
            }
        }

        private static bool s_Warned;
        private static void WarnOnce(string where, Exception ex)
        {
            if (s_Warned) return;
            s_Warned = true;
            BlueprintHubMod.log.Warn("DistrictGeometry." + where + ": " + ex.GetType().Name + " " + ex.Message);
        }

        /// <summary>
        /// 区界轮廓 → "x,y;x,y;…"（0..1000，保持长宽比、短轴居中）。
        /// </summary>
        public static string BuildRingPts(DynamicBuffer<Game.Areas.Node> ring, int n,
            double minX, double maxX, double minZ, double maxZ)
        {
            try
            {
                double dx = maxX - minX, dz = maxZ - minZ;
                if (!(dx > 0d) && !(dz > 0d)) return string.Empty;
                double span = Math.Max(dx, dz);
                double scale = 1000d / span;
                double offX = (1000d - dx * scale) * 0.5d;
                double offZ = (1000d - dz * scale) * 0.5d;
                int stride = n > MAX_RING_POINTS ? (n + MAX_RING_POINTS - 1) / MAX_RING_POINTS : 1;
                System.Text.StringBuilder sb = new System.Text.StringBuilder(n * 8);
                for (int i = 0; i < n; i += stride)
                {
                    Unity.Mathematics.float3 p = ring[i].m_Position;
                    int px = (int)Math.Round(offX + ((double)p.x - minX) * scale);
                    int py = (int)Math.Round(offZ + ((double)p.z - minZ) * scale);
                    if (px < 0) px = 0; else if (px > 1000) px = 1000;
                    if (py < 0) py = 0; else if (py > 1000) py = 1000;
                    if (sb.Length > 0) sb.Append(';');
                    sb.Append(px.ToString(CultureInfo.InvariantCulture)).Append(',')
                      .Append(py.ToString(CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        // ---------------- 「重新选择区域」那一列 ----------------

        public sealed class Option
        {
            public string Name = string.Empty;
            public long AreaU;
            public Entity Ent = Entity.Null;
        }

        /// <summary>
        /// 列出当前存档里所有市辖区。判据 = 挂了 <see cref="Game.Areas.District"/> 这个组件（服务区、
        /// 公园、特殊产业区在 CS2 里都是同一种 District 实体，玩家要的正是「这块地叫什么」这一列）；
        /// 带 <see cref="Game.Common.Deleted"/> 的不列（那是刚按下删除、还没从世界里消失的）。
        /// </summary>
        public static List<Option> Rescan(EntityManager em, Game.UI.NameSystem names, int max = MAX_OPTIONS)
        {
            List<Option> list = new List<Option>();
            try
            {
                if (em == null) return list;
                // 只建一次并留着：EntityManager.CreateEntityQuery 的句柄归它自己管，
                // 每次点按钮都新建一份 = 在游戏的 archetype 表上反复加条目（而且没有公开移除口）。
                // 世界的生命周期比模组长：换存档是把实体清一遍再造，查询句柄照样有效，所以这里只需防「一次都没建过」。
                EntityQuery query = s_Query;
                if (!s_QueryOk) query = s_Query = em.CreateEntityQuery(ComponentType.ReadOnly<Game.Areas.District>());
                s_QueryOk = true;
                NativeArray<Entity> ents = query.ToEntityArray(Allocator.Temp);
                try
                {
                    int count = ents.Length;
                    for (int i = 0; i < count && list.Count < max; i++)
                    {
                        Entity e = ents[i];
                        if (e == Entity.Null) continue;
                        try { if (em.HasComponent<Game.Common.Deleted>(e)) continue; }
                        catch (Exception) { }
                        Option o = new Option();
                        o.Ent = e;
                        try { o.Name = names != null ? (names.GetRenderedLabelName(e) ?? string.Empty) : string.Empty; }
                        catch (Exception) { o.Name = string.Empty; }
                        o.AreaU = AreaU(em, e);
                        list.Add(o);
                    }
                }
                finally { ents.Dispose(); }
            }
            catch (Exception ex)
            {
                s_Query = default(EntityQuery);
                s_QueryOk = false;      // 句柄坏了：下一次重新建，别把坏句柄留在静态里
                BlueprintHubMod.log.Warn("DistrictGeometry.Rescan: " + ex.GetType().Name);
            }
            // 名字为空的那些排最后：玩家看的是名字，不是顺序，但至少别把空白项顶到第一行
            list.Sort((a, b) => string.IsNullOrEmpty(a.Name) ? 1 : string.IsNullOrEmpty(b.Name) ? -1 : 0);
            return list;
        }

        private static EntityQuery s_Query;
        private static bool s_QueryOk;
    }
}
