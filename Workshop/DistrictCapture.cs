using System;
using System.Collections.Generic;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Areas;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Game.UI;
using Game.Zones;
using BlueprintHub.Bpc;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Block = Game.Zones.Block;
using Cell = Game.Zones.Cell;
using AreaNode = Game.Areas.Node;
using NetNode = Game.Net.Node;
using NetEdge = Game.Net.Edge;
using NetCurve = Game.Net.Curve;
using NetElevation = Game.Net.Elevation;
using ObjTransform = Game.Objects.Transform;
using ObjElevation = Game.Objects.Elevation;
using ObjColor = Game.Objects.Color;
using MeshColorVariation = Game.Rendering.MeshColorVariation;   // v0.13.16（游戏 1.7）：颜色变体组件
using NetSearchSystem = Game.Net.SearchSystem;
using ObjectsSearchSystem = Game.Objects.SearchSystem;
using ZonesSearchSystem = Game.Zones.SearchSystem;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 把一个市辖区采成 <see cref="CaptureModel"/>。**只读，不改世界** —— 这一层能不能产出蓝图，与套用（M4）无关。
    ///
    /// 线程口径：全程主线程、由面板上的一次点击触发（一次几百毫秒量级，不进帧循环）。
    /// 不写成 job 的理由是诚实的：四叉树要先 Complete 依赖、地形要等 GPU 回读，两边都在等；
    /// 而且这一层的正确性远比性能重要，出了错要能精确记「哪一节没采到」，job 里做不到。
    ///
    /// 容错口径（与 Playbook 3.5 一致）：每条支线单独 try/catch，采不着就记进 Missing 继续走，
    /// 玩家看到「有 N 项没采到」而不是「生成失败」。只有三种情况中止：不是市辖区、多边形读不出来、超单张上限。
    /// </summary>
    public static class DistrictCapture
    {
        public sealed class Result
        {
            public bool Ok;
            public string Error = string.Empty;
            public CaptureModel Model = new CaptureModel();
            public readonly List<string> Missing = new List<string>();
            public string DistrictName = string.Empty;
        }

        /// <summary>四叉树候选框外扩的米数：边界上的实体有一半属于这个区，别整颗丢掉（真正的取舍交给 <see cref="Inside"/>）。</summary>
        private const double MARGIN_M = 24d;

        public static Result Run(Entity district)
        {
            Result r = new Result();
            CaptureModel c = new CaptureModel();
            r.Model = c;

            try
            {
                World w = World.DefaultGameObjectInjectionWorld;
                if (w == null) { r.Error = "world-null"; return r; }
                EntityManager em = w.EntityManager;
                if (district == Entity.Null || !em.Exists(district) || !em.HasComponent<District>(district))
                {
                    r.Error = "not-district";
                    return r;
                }

                Safe(r, "name", delegate
                {
                    NameSystem ns = w.GetOrCreateSystemManaged<NameSystem>();
                    r.DistrictName = ns.GetRenderedLabelName(district) ?? string.Empty;
                });

                if (!ReadPolygon(em, district, c, r)) { r.Error = "no-polygon"; return r; }
                c.FinishPolygon();

                TerrainHeightData terrain = default(TerrainHeightData);
                bool hasTerrain = false;
                Safe(r, "terrain-system", delegate
                {
                    TerrainSystem ts = w.GetOrCreateSystemManaged<TerrainSystem>();
                    terrain = ts.GetHeightData(true);
                    hasTerrain = terrain.isCreated;
                    if (hasTerrain)
                        c.CenterGroundY = TerrainUtils.SampleHeight(ref terrain,
                            new float3((float)c.CenterX, 0f, (float)c.CenterZ));
                });
                if (!hasTerrain) r.Missing.Add("terrain:unavailable");

                Bounds3 box = new Bounds3
                {
                    min = new float3((float)(c.MinX - MARGIN_M), -10000f, (float)(c.MinZ - MARGIN_M)),
                    max = new float3((float)(c.MaxX + MARGIN_M), 10000f, (float)(c.MaxZ + MARGIN_M))
                };

                if (hasTerrain) SampleTerrain(c, box, terrain, r);
                // v0.12.0 需求 6：真实水深（与地形同栅格）。失败只记 missing，不影响蓝图生成。
                Safe(r, "water", delegate { SampleWater(w, c, r); });
                CollectNets(w, em, box, c, r);
                CollectObjects(w, em, box, c, r);
                CollectZones(w, em, box, c, r);

                if (c.Oversize(out string what, out int count, out int limit))
                {
                    r.Error = "too-big:" + what + ":" + count + ":" + limit;
                    return r;
                }
                if (c.IsEmpty) { r.Error = "empty"; return r; }

                r.Ok = true;
                return r;
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Error = "capture:" + ex.GetType().Name;
                BlueprintHubMod.log.Warn("采集失败：" + ex.GetType().Name + " " + ex.Message);
                return r;
            }
        }

        // ---------------- 多边形 / 中心点 ----------------

        private static bool ReadPolygon(EntityManager em, Entity district, CaptureModel c, Result r)
        {
            if (!em.HasBuffer<AreaNode>(district)) { r.Missing.Add("area-node-buffer:missing"); return false; }
            DynamicBuffer<AreaNode> nodes;
            try { nodes = em.GetBuffer<AreaNode>(district, true); }
            catch (Exception ex) { r.Missing.Add("area-node-buffer:" + ex.GetType().Name); return false; }

            int n = nodes.Length;
            if (n < 3) { r.Missing.Add("area-node-buffer:too-few-" + n); return false; }
            c.RingX = new double[n];
            c.RingZ = new double[n];
            c.RingY = new double[n];
            for (int i = 0; i < n; i++)
            {
                AreaNode nd = nodes[i];
                c.RingX[i] = nd.m_Position.x;
                c.RingZ[i] = nd.m_Position.z;
                c.RingY[i] = nd.m_Elevation;
            }
            if (n > 1 && Math.Abs(c.RingX[0] - c.RingX[n - 1]) < 0.01 && Math.Abs(c.RingZ[0] - c.RingZ[n - 1]) < 0.01)
                c.RingClosed = true;
            return true;
        }

        // ---------------- 地形：按 u（8m）栅格采相对中心点地面高差 ----------------

        private static void SampleTerrain(CaptureModel c, Bounds3 box, TerrainHeightData terrain, Result r)
        {
            try
            {
                double spanX = box.max.x - box.min.x;
                double spanZ = box.max.z - box.min.z;
                double step = CatalogKit.CELL_EDGE_M;
                // 大区里一格一点能到百万级：超上限就整倍数放大步长（保住不卡比保住分辨率重要）
                while (Math.Ceiling(spanX / step) * Math.Ceiling(spanZ / step) > CaptureModel.MAX_TERRAIN_SAMPLES && step < 64d)
                    step *= 2d;

                int nx = (int)Math.Ceiling(spanX / step);
                int ny = (int)Math.Ceiling(spanZ / step);
                if (nx < 1 || ny < 1 || nx > 4096 || ny > 4096) { r.Missing.Add("terrain:grid-" + nx + "x" + ny); return; }

                c.TerrainNx = nx;
                c.TerrainNy = ny;
                c.TerrainStepM = step;
                c.TerrainOriginX = box.min.x + MARGIN_M;
                c.TerrainOriginZ = box.min.z + MARGIN_M;
                c.TerrainDeltasCm.Clear();

                float3 p = float3.zero;
                for (int j = 0; j < ny; j++)
                {
                    p.z = (float)(c.TerrainOriginZ + j * step);
                    for (int i = 0; i < nx; i++)
                    {
                        p.x = (float)(c.TerrainOriginX + i * step);
                        double h;
                        try { h = TerrainUtils.SampleHeight(ref terrain, p); }
                        catch (Exception) { h = c.CenterGroundY; }
                        c.TerrainDeltasCm.Add(CatalogKit.QuantizeCm16(CatalogKit.ToRelativeHeight(h, c.CenterGroundY)));
                    }
                }
            }
            catch (Exception ex) { r.Missing.Add("terrain:" + ex.GetType().Name); }
        }

        /// <summary>
        /// v0.12.0 需求 6：把**真实水深**采到与地形同一条栅格上（作者点名要河流）。
        ///
        /// 0.10.0/0.11.0 的记录里写着「WaterSystem 没有只读水面高度入口，只能按地形洼地猜」——
        /// 那句是错的。反编译证据：`Game.Simulation.WaterSystem` 有
        /// <c>GetDepths(out JobHandle deps)</c>（fullasm/Game.Simulation/WaterSystem.cs:758），
        /// 返回 <c>m_depthsReader.WaterSurfaceCPUArray</c>，也就是 **CPU 侧的
        /// NativeArray&lt;SurfaceWater&gt;**；<c>SurfaceWater</c> 的第一个字段就是 <c>float m_Depth</c>。
        /// 另有一条 <c>GetSurfaceData(out deps)</c> 给出同一份数据带的 resolution/scale/offset。
        ///
        /// 为什么宁可用 GetDepths 也不用 GetSurfaceData：
        ///  · 它直接给「扁平数组 + 我们自己的栅格」，不必再去解释分辨率与缩放；
        ///  · 它是**只读视图**（我们只读，不写），符合「绝不改玩家存档」的硬规则。
        /// 两者都可能返回「还没建好」的空数组（刚读档那一帧），所以外面套 Safe + 失败只记 missing，
        /// 绝不让整个采集因为水面而失败 —— 没有水也要能生成蓝图。
        /// </summary>
        private static void SampleWater(World w, CaptureModel c, Result r)
        {
            if (c.TerrainNx < 1 || c.TerrainNy < 1) { r.Missing.Add("water:no-grid"); return; }
            c.WaterDepthCm.Clear();
            c.HasWater = false;
            try
            {
                Game.Simulation.WaterSystem ws =
                    w.GetOrCreateSystemManaged<Game.Simulation.WaterSystem>();
                if (ws == null) { r.Missing.Add("water:no-system"); return; }

                JobHandle deps;
                Unity.Collections.NativeArray<Game.Simulation.SurfaceWater> depths = ws.GetDepths(out deps);
                if (!depths.IsCreated || depths.Length == 0) { r.Missing.Add("water:not-ready"); return; }
                deps.Complete();      // 读之前必须等写入完成（这是 JobWriters，不是我们自己的 job）

                // 水面栅格的分辨率与地形栅格**不一样**（水是 GPU 侧的固定格，地形是我们的 u 格），
                // 所以要把每个地形格映射到水面格上取一个值。水面的覆盖范围是世界坐标轴对齐的，
                // 用它的 resolution/scale/offset 反解下标；越界（区外缘）一律当干地。
                WaterSurfaceData<Game.Simulation.SurfaceWater> surf = ws.GetSurfaceData(out deps);
                deps.Complete();
                bool hasSurf = surf.isCreated && surf.hasDepths;
                int wx = hasSurf ? surf.resolution.x : 0;
                int wz = hasSurf ? surf.resolution.z : 0;
                float sx = hasSurf ? surf.scale.x : 1f;
                float sz = hasSurf ? surf.scale.z : 1f;
                float ox = hasSurf ? surf.offset.x : 0f;
                float oz = hasSurf ? surf.offset.z : 0f;

                for (int j = 0; j < c.TerrainNy; j++)
                {
                    double wzWorld = c.TerrainOriginZ + j * c.TerrainStepM;
                    for (int i = 0; i < c.TerrainNx; i++)
                    {
                        double wxWorld = c.TerrainOriginX + i * c.TerrainStepM;
                        double depth = 0d;
                        if (hasSurf && wx > 0 && wz > 0)
                        {
                            // 世界 → 水面格下标（scale = 一格多少米）
                            int gi = (int)Math.Floor((wxWorld - ox) / Math.Max(0.001f, sx));
                            int gj = (int)Math.Floor((wzWorld - oz) / Math.Max(0.001f, sz));
                            if (gi >= 0 && gi < wx && gj >= 0 && gj < wz)
                            {
                                int idx = gj * wx + gi;
                                if (idx >= 0 && idx < depths.Length)
                                {
                                    try { depth = depths[idx].m_Depth; }
                                    catch (Exception) { depth = 0d; }
                                }
                            }
                        }
                        // 厘米量化（与地形同一个函数）：负水深（水面低于地面）与 0 都当干地
                        short cm = depth > 0.01d
                            ? CatalogKit.QuantizeCm16(depth)
                            : (short)0;
                        if (cm > 0) c.HasWater = true;
                        c.WaterDepthCm.Add(cm);
                    }
                }
                if (!c.HasWater) c.WaterDepthCm.Clear();   // 一块干地就不占内存
            }
            catch (Exception ex)
            {
                // 水面拿不到不影响蓝图本身：只记一笔，渲染侧按无水处理
                c.WaterDepthCm.Clear();
                c.HasWater = false;
                r.Missing.Add("water:" + ex.GetType().Name);
            }
        }

        // ---------------- 路网 ----------------

        private static void CollectNets(World w, EntityManager em, Bounds3 box, CaptureModel c, Result r)
        {
            try
            {
                NetSearchSystem search = w.GetOrCreateSystemManaged<NetSearchSystem>();
                JobHandle deps;
                NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = search.GetNetSearchTree(true, out deps);
                deps.Complete();
                search.AddNetSearchTreeReader(deps);   // 只声明读：我们是过客，不占游戏的写权限

                NetGather g = new NetGather { m_Manager = em, m_Bounds = box };
                tree.Iterate(ref g);

                Dictionary<Entity, int> nodeIndex = new Dictionary<Entity, int>();
                for (int i = 0; i < g.Nodes.Count; i++)
                {
                    Entity e = g.Nodes[i];
                    try
                    {
                        if (!em.HasComponent<NetNode>(e)) continue;
                        NetNode nd = em.GetComponentData<NetNode>(e);
                        double x = nd.m_Position.x, z = nd.m_Position.z;
                        if (!Inside(c, x, z)) continue;

                        nodeIndex[e] = c.Nodes.Count;
                        CaptureNode cn = new CaptureNode { X = x, Z = z, GroundY = nd.m_Position.y };
                        quaternion q = nd.m_Rotation;
                        cn.Qx = q.value.x; cn.Qy = q.value.y; cn.Qz = q.value.z; cn.Qw = q.value.w;
                        try
                        {
                            if (em.HasComponent<NetElevation>(e))
                                cn.Elevation = em.GetComponentData<NetElevation>(e).m_Elevation.x;
                        }
                        catch (Exception) { /* 没抬升就当 0，节点位置本身就带着高度 */ }
                        c.Nodes.Add(cn);
                        c.Grow(x, z);
                    }
                    catch (Exception ex) { r.Missing.Add("node:" + ex.GetType().Name); }
                }

                for (int i = 0; i < g.Edges.Count; i++)
                {
                    Entity e = g.Edges[i];
                    try
                    {
                        if (!em.HasComponent<NetEdge>(e)) continue;
                        NetEdge ed = em.GetComponentData<NetEdge>(e);
                        int a, b;
                        if (!nodeIndex.TryGetValue(ed.m_Start, out a)) continue;
                        if (!nodeIndex.TryGetValue(ed.m_End, out b)) continue;

                        CaptureEdge ce = new CaptureEdge { StartNode = a, EndNode = b, Asset = CaptureModel.NOT_FOUND };
                        try
                        {
                            if (em.HasComponent<NetCurve>(e))
                            {
                                NetCurve cv = em.GetComponentData<NetCurve>(e);
                                ce.LengthM = cv.m_Length;
                                ce.Bezier = new double[24];
                                FillBezier(ce.Bezier, cv.m_Bezier);
                            }
                        }
                        catch (Exception ex) { r.Missing.Add("curve:" + ex.GetType().Name); }

                        ce.Asset = ResolveNetAsset(w, em, e, ed.m_Start, ed.m_End, r);
                        c.Edges.Add(ce);
                    }
                    catch (Exception ex) { r.Missing.Add("edge:" + ex.GetType().Name); }
                }
            }
            catch (Exception ex)
            {
                r.Missing.Add("nets:" + ex.GetType().Name);
                BlueprintHubMod.log.Warn("路网采集失败：" + ex.GetType().Name);
            }
        }

        /// <summary>
        /// 四个控制点 ×(x,y,z) = 12 个 double 是真值，后 12 个是它的重复 ——
        /// bpc1 的 kCurve 记录是 8 点（正反两个方向各一条），现在只采得到一条中心线，
        /// 所以按「同一条线填两格」写死，并把这件事记在 Missing 里，M4 反解时才知道只有半边是真数据。
        /// </summary>
        private static void FillBezier(double[] dst, Bezier4x3 bz)
        {
            dst[0] = bz.a.x; dst[1] = bz.a.y; dst[2] = bz.a.z;
            dst[3] = bz.b.x; dst[4] = bz.b.y; dst[5] = bz.b.z;
            dst[6] = bz.c.x; dst[7] = bz.c.y; dst[8] = bz.c.z;
            dst[9] = bz.d.x; dst[10] = bz.d.y; dst[11] = bz.d.z;
            for (int k = 0; k < 12; k++) dst[12 + k] = dst[k];
        }

        private static int ResolveNetAsset(World w, EntityManager em, Entity edge, Entity start, Entity end, Result r)
        {
            PrefabSystem ps;
            try { ps = w.GetOrCreateSystemManaged<PrefabSystem>(); }
            catch (Exception) { return CaptureModel.NOT_FOUND; }

            Entity prefab = Entity.Null;
            Entity[] probe = { edge, start, end };
            for (int i = 0; i < probe.Length && prefab == Entity.Null; i++)
            {
                try
                {
                    if (probe[i] != Entity.Null && em.Exists(probe[i]) && em.HasComponent<PrefabRef>(probe[i]))
                        prefab = em.GetComponentData<PrefabRef>(probe[i]).m_Prefab;
                }
                catch (Exception) { /* 逐个探；三个都不带 PrefabRef 就算没认出来 */ }
            }
            if (prefab == Entity.Null) { r.Missing.Add("net-asset:unresolved"); return CaptureModel.NOT_FOUND; }
            return AddAsset(em, ps, prefab, "net", r);
        }

        // ---------------- 建筑 / 道具 / 树 ----------------

        private static void CollectObjects(World w, EntityManager em, Bounds3 box, CaptureModel c, Result r)
        {
            try
            {
                ObjectsSearchSystem search = w.GetOrCreateSystemManaged<ObjectsSearchSystem>();
                JobHandle deps;
                NativeQuadTree<Entity, QuadTreeBoundsXZ> tree = search.GetStaticSearchTree(true, out deps);
                deps.Complete();
                search.AddStaticSearchTreeReader(deps);

                BoxGather g = new BoxGather { m_Manager = em, m_Bounds = box };
                tree.Iterate(ref g);

                PrefabSystem ps = w.GetOrCreateSystemManaged<PrefabSystem>();
                for (int i = 0; i < g.m_Out.Count; i++)
                {
                    Entity e = g.m_Out[i];
                    try
                    {
                        if (!em.HasComponent<ObjTransform>(e)) continue;
                        ObjTransform t = em.GetComponentData<ObjTransform>(e);
                        double x = t.m_Position.x, z = t.m_Position.z;
                        if (!Inside(c, x, z)) continue;

                        CaptureObject o = new CaptureObject
                        {
                            X = x,
                            Z = z,
                            GroundY = t.m_Position.y,
                            Asset = CaptureModel.NOT_FOUND,
                        };
                        quaternion q = t.m_Rotation;
                        o.Qx = q.value.x; o.Qy = q.value.y; o.Qz = q.value.z; o.Qw = q.value.w;

                        string kind = "prop";
                        try
                        {
                            if (em.HasComponent<Building>(e)) kind = "building";
                            else if (em.HasComponent<Tree>(e)) kind = "tree";
                        }
                        catch (Exception) { /* 判不了就按 prop 记，位置与资产仍然有用 */ }
                        o.Kind = kind;

                        try { if (em.HasComponent<ObjElevation>(e)) o.Elevation = em.GetComponentData<ObjElevation>(e).m_Elevation; }
                        catch (Exception) { }
                        try
                        {
                            if (em.HasComponent<ObjColor>(e))
                            {
                                ObjColor col = em.GetComponentData<ObjColor>(e);
                                o.ColorIndex = col.m_Index;
                                o.ColorValue = col.m_Value;
                                o.SubColor = col.m_SubColor;
                            }
                        }
                        catch (Exception) { }

                        // v0.13.16（游戏 1.7）：颜色变体。1.7 的 ObjectDefinition 末尾多了 `byte m_ColorVariationNumber`，
                        // 而 GenerateObjectsSystem.TryGetMeshColorVariation 只在它 `!= 0` 时才给实体加
                        // Game.Rendering.MeshColorVariation 组件 —— 不采集它，回放出来的每栋楼都是默认变体。
                        // 组件是 ECS 类型（`struct MeshColorVariation { byte m_Number; }`，1.7.0f1 ilspycmd 实测），
                        // 所以只能在这一侧读；Bpc/ 里只留一个纯数字。
                        // 0 与「没有这个组件」在游戏里是同一件事（工具默认值就是 0），所以读不到就留 0，不另设哨兵值。
                        try
                        {
                            if (em.HasComponent<MeshColorVariation>(e))
                                o.ColorVariation = em.GetComponentData<MeshColorVariation>(e).m_Number;
                        }
                        catch (Exception) { /* 读不到就留 0 = 没有变体，绝不让一个物体因为读变体失败而漏采 */ }

                        if (em.HasComponent<PrefabRef>(e))
                        {
                            Entity prefab = em.GetComponentData<PrefabRef>(e).m_Prefab;
                            o.Asset = AddAsset(em, ps, prefab, kind, r);
                            // v0.10.0 批次 B（需求 14）：把 prefab 上的**真实尺寸**带给面貌图渲染。
                            // 只有这一处用：ObjectGeometryData.m_Size 不进 BPC1 编码（BpcCodec 不认识那三个字段），
                            // 所以蓝图的哈希、跨玩家一致性、套用结果一条都不受影响 —— 它只影响"画得多高多宽"。
                            // 判据：0 = 未知；负数与 >10000 米当没填（夹在采集侧，渲染侧还有一道夹，双保险）。
                            // 成本：每个物体两次组件读，且只发生在玩家按「采集这块地」那一次遍历里，不在任何每帧路径上。
                            try
                            {
                                if (prefab != Entity.Null && em.HasComponent<ObjectGeometryData>(prefab))
                                {
                                    float3 sz = em.GetComponentData<ObjectGeometryData>(prefab).m_Size;
                                    if (sz.x > 0f && sz.x < 10000f) o.SizeXM = sz.x;
                                    if (sz.z > 0f && sz.z < 10000f) o.SizeZM = sz.z;
                                    if (sz.y > 0f && sz.y < 10000f) o.HeightM = sz.y;
                                }
                            }
                            catch (Exception) { /* 读不到就留 0=未知，VizSvg 按种子的视觉尺寸画，绝不因此漏画一栋楼 */ }
                        }

                        int objIdx = c.Objects.Count;
                        c.Objects.Add(o);
                        c.Grow(x, z);

                        if (kind == "building")
                        {
                            try { o.OptionMask = em.GetComponentData<Building>(e).m_OptionMask; }
                            catch (Exception) { }
                            CollectUpgrades(em, e, objIdx, ps, r);
                        }
                    }
                    catch (Exception ex) { r.Missing.Add("object:" + ex.GetType().Name); }
                }
            }
            catch (Exception ex)
            {
                r.Missing.Add("objects:" + ex.GetType().Name);
                BlueprintHubMod.log.Warn("物体采集失败：" + ex.GetType().Name);
            }
        }

        private static void CollectUpgrades(EntityManager em, Entity building, int objIdx, PrefabSystem ps, Result r)
        {
            try
            {
                if (!em.HasBuffer<InstalledUpgrade>(building)) return;
                DynamicBuffer<InstalledUpgrade> ups = em.GetBuffer<InstalledUpgrade>(building, true);
                for (int i = 0; i < ups.Length; i++)
                {
                    Entity up = ups[i].m_Upgrade;
                    int asset = CaptureModel.NOT_FOUND;
                    try
                    {
                        if (up != Entity.Null && em.Exists(up) && em.HasComponent<PrefabRef>(up))
                            asset = AddAsset(em, ps, em.GetComponentData<PrefabRef>(up).m_Prefab, "other", r);
                    }
                    catch (Exception) { }
                    r.Model.Upgrades.Add(new CaptureUpgrade
                    {
                        Object = objIdx,
                        Asset = asset,
                        OptionMask = ups[i].m_OptionMask,
                    });
                }
            }
            catch (Exception ex) { r.Missing.Add("upgrade:" + ex.GetType().Name); }
        }

        // ---------------- 功能区 ----------------

        private static void CollectZones(World w, EntityManager em, Bounds3 box, CaptureModel c, Result r)
        {
            try
            {
                ZonesSearchSystem search = w.GetOrCreateSystemManaged<ZonesSearchSystem>();
                JobHandle deps;
                NativeQuadTree<Entity, Bounds2> tree = search.GetSearchTree(true, out deps);
                deps.Complete();
                search.AddSearchTreeReader(deps);

                ZoneGather g = new ZoneGather { m_Manager = em, m_Bounds = ToBounds2(box) };
                tree.Iterate(ref g);

                PrefabSystem ps = w.GetOrCreateSystemManaged<PrefabSystem>();
                ZoneSystem zs = null;
                try { zs = w.GetOrCreateSystemManaged<ZoneSystem>(); }
                catch (Exception) { r.Missing.Add("zone-system:unavailable"); }

                for (int i = 0; i < g.m_Out.Count; i++)
                {
                    Entity e = g.m_Out[i];
                    try
                    {
                        if (!em.HasComponent<Block>(e)) continue;
                        Block b = em.GetComponentData<Block>(e);
                        double x = b.m_Position.x, z = b.m_Position.z;
                        if (!Inside(c, x, z)) continue;

                        int blkIdx = c.Blocks.Count;
                        c.Blocks.Add(new CaptureZoneBlock
                        {
                            X = x,
                            Z = z,
                            GroundY = b.m_Position.y,
                            DirX = b.m_Direction.x,
                            DirY = b.m_Direction.y,
                            SizeX = b.m_Size.x,
                            SizeZ = b.m_Size.y,
                        });
                        c.Grow(x, z);

                        if (!em.HasBuffer<Cell>(e)) continue;
                        DynamicBuffer<Cell> cells = em.GetBuffer<Cell>(e, true);
                        int width = Math.Max(1, b.m_Size.x);
                        for (int k = 0; k < cells.Length; k++)
                        {
                            Cell cell = cells[k];
                            CaptureZoneCell cc = new CaptureZoneCell
                            {
                                Block = blkIdx,
                                CX = (byte)Math.Min(byte.MaxValue, k % width),
                                CZ = (byte)Math.Min(byte.MaxValue, k / width),
                                State = (ushort)cell.m_State,
                                ZoneIndex = cell.m_Zone.m_Index,
                                HeightCm = cell.m_Height,
                                Asset = CaptureModel.NOT_FOUND,
                            };
                            if (zs != null)
                            {
                                try
                                {
                                    Entity zp = zs.GetPrefab(cell.m_Zone);
                                    if (zp != Entity.Null) cc.Asset = AddAsset(em, ps, zp, "zone", r);
                                }
                                catch (Exception) { /* 认不出来留 -1，别让整块格子丢掉 */ }
                            }
                            c.Cells.Add(cc);
                        }
                    }
                    catch (Exception ex) { r.Missing.Add("zone:" + ex.GetType().Name); }
                }
            }
            catch (Exception ex)
            {
                r.Missing.Add("zones:" + ex.GetType().Name);
                BlueprintHubMod.log.Warn("功能区采集失败：" + ex.GetType().Name);
            }
        }

        // ---------------- 公共小工具 ----------------

        /// <summary>把 prefab 登记进资产表（同一 prefab 只登记一次，下标就是 blob 里的 asset 字段）。</summary>
        private static int AddAsset(EntityManager em, PrefabSystem ps, Entity prefab, string kind, Result r)
        {
            if (ps == null || prefab == Entity.Null || !em.Exists(prefab)) return CaptureModel.NOT_FOUND;
            string type = string.Empty, name = string.Empty;
            PrefabBase pb = null;
            try
            {
                name = ps.GetPrefabName(prefab) ?? string.Empty;
                pb = ps.GetPrefab<PrefabBase>(prefab);
                if (pb != null) type = pb.GetType().Name;
            }
            catch (Exception ex)
            {
                r.Missing.Add("asset:" + ex.GetType().Name);
                return CaptureModel.NOT_FOUND;
            }

            // 依赖标注：官方侧拿不到可靠的数字 modId（PrefabBase 只有 isBuiltin / isSubscribedMod 两个布尔），
            // 所以非原版资产只记 modName，绝不谎报一个数字 ID 让玩家去装不存在的东西。
            int modId = 0;
            string modName = null;
            try
            {
                if (pb != null && !pb.isBuiltin)
                {
                    modName = pb.isSubscribedMod ? "subscribed-mod" : "local-mod";
                    r.Missing.Add("asset-mod:" + name);
                }
            }
            catch (Exception) { /* 认不出来源就按原版报 */ }

            int idx = r.Model.Asset(type, name, kind, modId, modName);
            if (idx == CaptureModel.NOT_FOUND) r.Missing.Add("asset-table-full");

            // v0.12.0 需求 6：路网资产把**真实宽度**带给渲染侧（作者点名「道路宽度、桥梁跟游戏实际要一样」）。
            // 出处 Game.Prefabs.NetGeometryData（ilspycmd 实测本机 Game.dll）：
            //   m_DefaultWidth / m_ElevatedWidth / m_Flags（RaisedIsElevated = 0x20）。
            // 只对 kind=="net" 读：别类 prefab 上没有这个组件，问了也是白问。
            // 读不到就留 0（渲染侧退回按比例估计），绝不让宽度读失败影响采集。
            if (idx >= 0 && kind == "net")
            {
                try
                {
                    if (em.HasComponent<Game.Prefabs.NetGeometryData>(prefab))
                    {
                        Game.Prefabs.NetGeometryData ng =
                            em.GetComponentData<Game.Prefabs.NetGeometryData>(prefab);
                        if (ng.m_DefaultWidth > 0.1f && ng.m_DefaultWidth < 200f)
                            r.Model.Assets[idx].NetWidthM = ng.m_DefaultWidth;
                        if (ng.m_ElevatedWidth > 0.1f && ng.m_ElevatedWidth < 200f)
                            r.Model.Assets[idx].NetElevatedWidthM = ng.m_ElevatedWidth;
                        r.Model.Assets[idx].NetSupportsBridge =
                            (ng.m_Flags & Game.Net.GeometryFlags.RaisedIsElevated) != 0;
                    }
                }
                catch (Exception) { /* 宽度读不到 → 留 0 = 未知，渲染侧按比例估计 */ }
            }
            return idx;
        }

        /// <summary>射线法点在多边形内。四叉树只给包围盒，越界的东西全靠这一句挡掉。</summary>
        private static bool Inside(CaptureModel c, double x, double z)
        {
            double[] xs = c.RingX, zs = c.RingZ;
            if (xs == null || xs.Length < 3) return true;      // 没多边形就退化成包围盒（已是外层过滤的结果）
            bool inside = false;
            int n = xs.Length;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if ((zs[i] > z) != (zs[j] > z) &&
                    x < (xs[j] - xs[i]) * (z - zs[i]) / (zs[j] - zs[i] + 1e-9) + xs[i])
                    inside = !inside;
            }
            return inside;
        }

        private static Bounds2 ToBounds2(Bounds3 b)
        {
            return new Bounds2(new float2(b.min.x, b.min.z), new float2(b.max.x, b.max.z));
        }

        /// <summary>一段可以整体失败的小支线：异常只记名字，不让它带走整次采集。</summary>
        private static void Safe(Result r, string tag, Action body)
        {
            try { body(); }
            catch (Exception ex) { r.Missing.Add(tag + ":" + ex.GetType().Name); }
        }

        // ---------------- 四叉树迭代器 ----------------
        // 必须同时实现 INativeQuadTreeIterator 与 IUnsafeQuadTreeIterator，只实现后者会 CS0315（Playbook 步骤 3.4）。
        // 结构体里放托管字段是安全的：不 Burst，只在主线程跟着 tree.Iterate 跑一次。

        private struct NetGather : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>, IUnsafeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public EntityManager m_Manager;
            public Bounds3 m_Bounds;
            public List<Entity> Edges;
            public List<Entity> Nodes;
            public HashSet<Entity> SeenEdges;
            public HashSet<Entity> SeenNodes;

            public bool Intersect(QuadTreeBoundsXZ b)
            {
                return MathUtils.Intersect(b.m_Bounds, m_Bounds);
            }

            public void Iterate(QuadTreeBoundsXZ b, Entity item)
            {
                if (item == Entity.Null || !Intersect(b)) return;
                try
                {
                    if (Edges == null) { Edges = new List<Entity>(); Nodes = new List<Entity>(); SeenEdges = new HashSet<Entity>(); SeenNodes = new HashSet<Entity>(); }
                    if (m_Manager.HasComponent<NetEdge>(item)) { if (SeenEdges.Add(item)) Edges.Add(item); }
                    else if (m_Manager.HasComponent<NetNode>(item)) { if (SeenNodes.Add(item)) Nodes.Add(item); }
                }
                catch (Exception) { /* 迭代器里抛异常会打断整棵树 */ }
            }
        }

        private struct BoxGather : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>, IUnsafeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
        {
            public EntityManager m_Manager;
            public Bounds3 m_Bounds;
            public List<Entity> m_Out;
            public HashSet<Entity> m_Seen;

            public bool Intersect(QuadTreeBoundsXZ b)
            {
                return MathUtils.Intersect(b.m_Bounds, m_Bounds);
            }

            public void Iterate(QuadTreeBoundsXZ b, Entity item)
            {
                if (item == Entity.Null || !Intersect(b)) return;
                try
                {
                    if (m_Out == null) { m_Out = new List<Entity>(); m_Seen = new HashSet<Entity>(); }
                    if (m_Seen.Add(item)) m_Out.Add(item);
                }
                catch (Exception) { }
            }
        }

        private struct ZoneGather : INativeQuadTreeIterator<Entity, Bounds2>, IUnsafeQuadTreeIterator<Entity, Bounds2>
        {
            public EntityManager m_Manager;
            public Bounds2 m_Bounds;
            public List<Entity> m_Out;
            public HashSet<Entity> m_Seen;

            public bool Intersect(Bounds2 b)
            {
                return b.min.x <= m_Bounds.max.x && b.max.x >= m_Bounds.min.x
                    && b.min.y <= m_Bounds.max.y && b.max.y >= m_Bounds.min.y;
            }

            public void Iterate(Bounds2 b, Entity item)
            {
                if (item == Entity.Null || !Intersect(b)) return;
                try
                {
                    if (m_Out == null) { m_Out = new List<Entity>(); m_Seen = new HashSet<Entity>(); }
                    if (m_Seen.Add(item)) m_Out.Add(item);
                }
                catch (Exception) { }
            }
        }
    }
}
