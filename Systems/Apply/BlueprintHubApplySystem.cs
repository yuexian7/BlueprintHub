using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.City;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using BlueprintHub.Bpc;
using BlueprintHub.Workshop;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace BlueprintHub.Systems.Apply
{
    /// <summary>
    /// 打在**我们自己造的**「定义」实体上的记号。
    ///
    /// 为什么需要它：游戏的 <c>ToolBaseSystem.DestroyDefinitions()</c> 只拆**自己这个工具**建的定义，
    /// 而我们不是工具（见下面的类注释）。没有记号就没法在生成之后把它们收回来，
    /// 留在世界里 = 下一帧 <c>Generate*System</c> 又把它们生成一遍 = 同一栋楼放两次。
    /// </summary>
    public struct BlueprintHubDefinition : IComponentData
    {
        public int Gen;
    }

    /// <summary>
    /// 套用（需求 11）的**投喂器**：把 <see cref="ApplyService"/> 解出来的计划，逐帧喂进游戏自己的建造管线。
    ///
    /// 为什么不是「自己写实体」：CS2 里一条路 = node/edge/lane/segment/geometry/composition 十几张表，
    /// 一栋楼 = object/building/instance/lot/spawn 一整套，还要连上电网水路、进存档、算维护费。
    /// 手写这些必然做出「看得见但存档里没有」或者「存档里有但模拟不认」的东西（需求 11 的红线）。
    /// 游戏的工具流程本来就是这个样子的（逐条 FACT，全部来自 research/dumps-apply 的反编译）：
    ///  · 工具在 <c>ToolUpdate</c> 阶段建**定义实体**：<c>CreationDefinition</c> + 一个几何组件（<c>NetCourse</c> /
    ///    <c>ObjectDefinition</c> / <c>Zoning</c> / <c>DynamicBuffer&lt;Game.Areas.Node&gt;</c>）+ <c>Updated</c>；
    ///  · <c>Generate{Objects,Nodes,Zones,Areas}System</c> 在 <c>Modification1</c>、<c>GenerateEdgesSystem</c> 在
    ///    <c>Modification2</c>（SystemOrder.cs:95-111）把定义变成 <c>Temp</c> 预览实体（就是玩家拖路时看到的半透明样子）；
    ///  · <c>Apply{...}System</c> + <c>ToolApplySystem</c> 在 <c>ApplyTool</c>（SystemOrder.cs:712-721）把预览**就地**变成真实体
    ///    （<c>ApplyNetSystem.cs:691</c>：移除 <c>Temp</c>、加 <c>Applied+Created+Updated</c>，实体 id 不变）。
    /// 我们做的那件事就是：按时序把定义放进世界、然后在合适的帧调用一次 <c>UpdateSystem.Update(ApplyTool)</c> —— 
    /// 和玩家按下「确认建造」时跑的是**同一批系统**，所以车道、路口合并、电费、存档序列化全都自动成立。
    ///
    /// 为什么不注册成工具（<c>ToolBaseSystem</c>）：它的 <c>OnCreate</c> 按类名绑定输入动作
    /// （<c>GetActionState("Apply", name)</c>），模组塞一个新工具进 <c>ToolSystem.tools</c> 要么抢按键要么在
    /// <c>ResetActions</c> 里拿到 null ProxyAction；而且 <c>applyMode</c> 是 <c>protected set</c>，
    /// 不成为当前工具就没人替我们跑 ApplyTool —— 于是这里自己调用它（<c>ToolOutputSystem.cs:20-32</c> 本身就是这么调的）。
    ///
    /// 时序（这是本文件最容易出错的地方，逐帧说清楚）：
    ///  · 本系统注册在 <c>PreTool</c>：比 <c>ToolUpdate</c> 里的 <c>ToolOutputBarrier</c> 回放早，比
    ///    <c>Modification1/2</c> 的生成早 —— 于是**这一帧建的定义，这一帧就被生成**，不必猜它漂到哪一帧；
    ///  · 定义用 <c>EntityManager</c> 直接建（不用工具的 ECB）：ECB 要等 barrier 回放，而 barrier 每帧只在
    ///    <c>ToolUpdate</c> 开头回放一次，建完到生效之间隔了一整段，销毁就更卡不准「只生成一次」那个点；
    ///    整段包 try/catch：真被 ECS 安全系统拦下来也只是这一帧失败，不会写坏世界
    ///    （红线：宁可报「套用中断」，不许半个城区卡进存档）；
    ///  · 每一帧先销毁**上一帧那批**定义（此时它们已经被生成过一次，不会再被生成第二遍），再建这一帧的 ≤600 条；
    ///  · 队列见底后再多走一帧（销毁最后一批），然后收 <c>Temp</c>、记下市库余额、调 <c>Update(ApplyTool)</c>、
    ///    趁 <c>Cleanup</c> 阶段还没把 <c>Created</c> 摘掉之前（CleanUpSystem.cs:24-56）把新建实体抄进撤销表，
    ///    最后把钱补回去。
    ///
    /// 钱：<c>ToolApplySystem.cs:59-73</c> 把所有 <c>Temp.m_Cost</c> 累加后 <c>PlayerMoney.Subtract</c>，
    /// 而 <c>Temp</c> 是生成系统建的、我们在它跑完之后才调 ApplyTool，改不动它。这里的做法是**事后补回**：
    /// 套用前记下市库余额，套用后原样写回。为什么不干脆让它扣：一张满区蓝图按游戏自己的价能扣掉几百万，
    /// 玩家点一下「套用」就破产，那不是诚实而是事故。不扣钱这件事同时写在详情页的文案里。
    ///
    /// 地形与区域轮廓（areas 节）本版**不投**：地形只有 <c>TerrainSystem.ApplyBrush</c> 这条 GPU 路径，
    /// 它按帧时间缩放（<c>TerrainSystem.cs:3755</c>），一次调用做不出确定的高差；区界则会把玩家自己画的行政边界顶掉。
    /// 这两条如实报给界面（<c>ApplyService</c> 的 skippedSections），不假装成功。
    /// </summary>
    public sealed partial class BlueprintHubApplySystem : GameSystemBase
    {
        private const int ST_IDLE = 0;
        private const int ST_RESOLVE_NAMES = 1;
        private const int ST_RESOLVE_LANES = 2;
        private const int ST_FEED = 3;
        private const int ST_SETTLE = 4;
        private const int ST_UNDO_FEED = 5;
        private const int ST_UNDO_SETTLE = 6;

        /// <summary>每帧最多投多少条定义。满区蓝图几千条路段时这一条决定帧时间会不会掉。</summary>
        private const int PER_FRAME = 600;

        /// <summary>prefab 名扫描每帧扫多少个：全量扫一遍要几万次托管调用，摊成几帧做才不许它顶一下帧时间。</summary>
        private const int RESOLVE_PER_FRAME = 6000;

        private static BlueprintHubApplySystem s_Instance;
        private static bool s_Warned;

        private ToolSystem m_ToolSystem;
        private UpdateSystem m_UpdateSystem;
        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_MoneyQuery;

        private EntityQuery m_MarkQuery;
        private EntityQuery m_TempQuery;
        private EntityQuery m_CreatedQuery;
        private EntityQuery m_PrefabQuery;

        private int m_State = ST_IDLE;
        private int m_Gen;
        private int m_Consumed;
        private volatile int m_Wake;          // ApplyService 在后台线程解完计划时 ++
        private ApplyService.Plan m_Plan;

        // ---------------- prefab 认名 ----------------

        private readonly Dictionary<string, List<Entity>> m_ByName = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Entity, Entity> m_LaneToNet = new Dictionary<Entity, Entity>();
        private readonly Dictionary<int, Entity> m_AssetNet = new Dictionary<int, Entity>();
        private readonly Dictionary<int, Entity> m_AssetLane = new Dictionary<int, Entity>();
        private readonly Dictionary<int, Entity> m_AssetObject = new Dictionary<int, Entity>();
        private readonly Dictionary<int, Entity> m_AssetZone = new Dictionary<int, Entity>();
        private readonly HashSet<string> m_Needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<Entity> m_NeededLanes = new HashSet<Entity>();
        private Entity[] m_PrefabEntities;
        private int m_ResolveCursor;

        // ---------------- 投喂游标 ----------------

        private int m_CursorEdge;
        private int m_CursorObject;
        private int m_CursorZone;
        private int m_UndoCursor;
        private readonly List<int[]> m_ZoneJobs = new List<int[]>();     // [块下标, 资产下标]
        private readonly List<Entity> m_Created = new List<Entity>();     // 撤销用：这次真造出来的实体
        private readonly List<Entity> m_UndoList = new List<Entity>();
        /// <summary>上一帧建出去的那批定义：本帧开头拆掉（它们已经被生成过一次，留着就会造第二遍）。</summary>
        private readonly List<Entity> m_Batch = new List<Entity>();
        private bool m_Acted;
        private int m_Queued;
        private int m_Skipped;
        private int m_WarnCount;
        private int m_Seed;

        private PlayerMoney m_MoneyBefore;
        private Entity m_City = Entity.Null;
        private bool m_HasMoney;

        // ---------------- 生命周期 ----------------

        protected override void OnCreate()
        {
            base.OnCreate();
            s_Instance = this;
            try
            {
                m_ToolSystem = World.GetOrCreateSystemManaged<ToolSystem>();
                m_UpdateSystem = World.GetOrCreateSystemManaged<UpdateSystem>();
                m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            }
            catch (Exception ex) { BlueprintHubMod.log.Warn("套用管线依赖缺失：" + ex.GetType().Name); }

            m_MarkQuery = GetEntityQuery(ComponentType.ReadOnly<BlueprintHubDefinition>());
            m_TempQuery = GetEntityQuery(ComponentType.ReadOnly<Temp>());
            m_CreatedQuery = GetEntityQuery(ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Applied>());
            m_PrefabQuery = GetEntityQuery(ComponentType.ReadOnly<PrefabData>());
            // 市库余额挂在「市」这个实体上。找不到 CitySystem（它在别的程序集，模组侧拿不到公开类型）
            // 就直接按组件查：整个存档里带 PlayerMoney 的只有那一个实体，一条查询比反射稳得多。
            m_MoneyQuery = GetEntityQuery(ComponentType.ReadOnly<PlayerMoney>());
        }

        protected override void OnUpdate()
        {
            // 取消 / 换存档 / 卸载：世代号一变就立刻停手，别再往世界里写任何东西
            if (m_State != ST_IDLE && m_Gen != ApplyService.Generation) { Abort("中断"); return; }

            if (m_State == ST_IDLE)
            {
                int w = m_Wake;
                if (w == m_Consumed) return;
                m_Consumed = w;
                ApplyService.Plan p = ApplyService.CurrentPlan;
                if (p == null) return;              // 世代已被取消：只认这一代的计划
                StartPlan(p);
                return;
            }

            try { Step(); }
            catch (Exception ex)
            {
                // 整段包 try：这里的失败必须变成界面上一句「套用中断：异常名」，
                // 而不是把游戏自己的 UpdateSystem 拖成一条红字（红线：不许在玩家机器上留报错）。
                Abort("pump:" + ex.GetType().Name);
            }
        }

        protected override void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
            DisposePrefabEntities();
            base.OnDestroy();
        }

        /// <summary>ApplyService.BuildPlan 在后台线程末尾调这个：只把一个 int 加一，不碰 ECS。</summary>
        public static void Signal()
        {
            BlueprintHubApplySystem s = s_Instance;
            if (s != null) s.m_Wake++;
        }

        /// <summary>撤销（界面按「撤销这次套用」）：把上次造出来的实体交回游戏的拆除路径。</summary>
        public static void BeginUndo()
        {
            BlueprintHubApplySystem s = s_Instance;
            if (s == null) { ApplyService.Finish("failed", "no-system", 0, 0, 0); return; }
            if (s.m_State != ST_IDLE) return;                                  // 正在套用 / 正在撤销：不接第二个
            if (s.m_Created.Count == 0) { ApplyService.Finish("failed", "nothing-to-undo", 0, 0, 0); return; }
            s.StartUndo();
        }

        /// <summary>模组卸载：把在飞的定义收干净（卸载路径不许抛）。</summary>
        public static void Shutdown()
        {
            BlueprintHubApplySystem s = s_Instance;
            if (s == null) return;
            try { if (s.m_State != ST_IDLE) s.Abort("unloaded"); }
            catch (Exception) { }
        }

        // ---------------- 阶段 ----------------

        private void Step()
        {
            switch (m_State)
            {
                case ST_RESOLVE_NAMES: ResolveNames(); break;
                case ST_RESOLVE_LANES: ResolveLanes(); break;
                case ST_FEED: Feed(false); break;
                case ST_SETTLE: Settle(); break;
                case ST_UNDO_FEED: Feed(true); break;
                case ST_UNDO_SETTLE: Settle(); break;
                default: break;
            }
        }

        private void StartPlan(ApplyService.Plan plan)
        {
            m_Plan = plan;
            m_Gen = ApplyService.Generation;
            m_Queued = 0;
            m_Skipped = 0;
            m_WarnCount = 0;
            m_Seed = StableSeed(plan.BpId);
            m_Created.Clear();
            m_UndoList.Clear();
            m_AssetNet.Clear();
            m_AssetLane.Clear();
            m_AssetObject.Clear();
            m_AssetZone.Clear();
            m_ByName.Clear();
            m_LaneToNet.Clear();
            m_Needed.Clear();
            m_NeededLanes.Clear();
            m_CursorEdge = 0;
            m_CursorObject = 0;
            m_CursorZone = 0;
            m_ZoneJobs.Clear();
            m_Batch.Clear();
            DisposePrefabEntities();

            // 玩家正在用别的工具（ dragging 一条路、圈一块地）时不投：
            // ApplyTool 会把**世界里所有** Temp 一起落地，那正是游戏自己按「确认」时的行为，
            // 但那时扣的是玩家工具的钱、落的也是玩家的东西，我们不该替他做这个决定。
            if (!ToolIsIdle()) { Fail("tool-busy"); return; }

            for (int i = 0; i < plan.Assets.Count; i++)
            {
                CaptureAsset a = plan.Assets[i];
                if (a == null) continue;
                if (!string.IsNullOrEmpty(a.PrefabName)) m_Needed.Add(a.PrefabName);
                if (!string.IsNullOrEmpty(a.Name)) m_Needed.Add(a.Name);
            }
            if (m_Needed.Count == 0) { Fail("nothing-to-place"); return; }

            try
            {
                NativeArray<Entity> tmp = m_PrefabQuery.ToEntityArray(Allocator.Temp);
                try
                {
                    m_PrefabEntities = new Entity[tmp.Length];
                    for (int i = 0; i < tmp.Length; i++) m_PrefabEntities[i] = tmp[i];
                }
                finally { tmp.Dispose(); }
            }
            catch (Exception ex) { Fail("prefab-query:" + ex.GetType().Name); return; }
            if (m_PrefabEntities == null || m_PrefabEntities.Length == 0) { Fail("no-prefab-db"); return; }
            m_ResolveCursor = 0;
            m_State = ST_RESOLVE_NAMES;
            BlueprintHubMod.log.Info("套用：开始认 " + m_Needed.Count + " 个资产名（本机 prefab " + m_PrefabEntities.Length + " 个）");
        }

        private void ResolveNames()
        {
            int n = m_PrefabEntities.Length;
            int end = Math.Min(n, m_ResolveCursor + RESOLVE_PER_FRAME);
            for (int i = m_ResolveCursor; i < end; i++)
            {
                Entity e = m_PrefabEntities[i];
                if (e == Entity.Null) continue;
                string name;
                try { name = m_PrefabSystem.GetPrefabName(e); }
                catch (Exception) { continue; }
                if (string.IsNullOrEmpty(name) || !m_Needed.Contains(name)) continue;
                List<Entity> list;
                if (!m_ByName.TryGetValue(name, out list)) { list = new List<Entity>(2); m_ByName[name] = list; }
                list.Add(e);
            }
            m_ResolveCursor = end;
            if (m_ResolveCursor < n) return;

            ResolveAssets();
            m_ResolveCursor = 0;
            m_State = ST_RESOLVE_LANES;
            if (m_NeededLanes.Count == 0) PrepareAndGo();
        }

        /// <summary>
        /// 采集端记的是 <c>PrefabRef.m_Prefab</c> 的名字：路段那条通常是**车道 prefab**（挂 <c>NetLaneData</c>），
        /// 而 <c>CreationDefinition.m_Prefab</c> 要的是路网 prefab（<c>NetData</c>）。
        /// 所以这里先按标记组件分好类，认成车道的那些留给下一步反查它属于哪条路。
        /// </summary>
        private void ResolveAssets()
        {
            ApplyService.Plan p = m_Plan;
            for (int i = 0; i < p.Assets.Count; i++)
            {
                CaptureAsset a = p.Assets[i];
                if (a == null) continue;
                string kind = a.Kind ?? string.Empty;
                Entity hit = Pick(a.PrefabName, kind);
                if (hit == Entity.Null) hit = Pick(a.Name, kind);
                if (hit == Entity.Null) continue;
                if (kind == "net")
                {
                    if (IsNet(hit)) m_AssetNet[i] = hit;
                    else if (IsLane(hit)) { m_AssetLane[i] = hit; m_NeededLanes.Add(hit); }
                    else m_AssetNet[i] = hit;         // 名字对上了但标记不是 net/lane：照 net 投，落地时游戏自己判
                }
                else if (kind == "zone") m_AssetZone[i] = hit;
                else m_AssetObject[i] = hit;          // building / prop / tree / 未知：都走 object 定义
            }
        }

        private void ResolveLanes()
        {
            int n = m_PrefabEntities.Length;
            int end = Math.Min(n, m_ResolveCursor + RESOLVE_PER_FRAME / 4);
            for (int i = m_ResolveCursor; i < end; i++)
            {
                Entity e = m_PrefabEntities[i];
                if (e == Entity.Null) continue;
                try
                {
                    if (!IsNet(e)) continue;
                    DynamicBuffer<Game.Prefabs.SubLane> lanes;
                    if (!EntityManager.HasBuffer<Game.Prefabs.SubLane>(e)) continue;
                    lanes = EntityManager.GetBuffer<Game.Prefabs.SubLane>(e, true);
                    for (int k = 0; k < lanes.Length; k++)
                    {
                        Entity lane = lanes[k].m_Prefab;
                        if (lane != Entity.Null && m_NeededLanes.Contains(lane) && !m_LaneToNet.ContainsKey(lane))
                            m_LaneToNet[lane] = e;
                    }
                }
                catch (Exception) { /* 单个 prefab 读不动就跳过：最后按「认不出资产」如实报 */ }
            }
            m_ResolveCursor = end;
            if (m_ResolveCursor < n) return;
            PrepareAndGo();
        }

        private void PrepareAndGo()
        {
            DisposePrefabEntities();

            ApplyService.Plan p = m_Plan;
            // 功能区：一块 × 一种资产 = 一条 marquee 定义（同块同型不必一格一条，游戏自己会铺满）
            Dictionary<int, HashSet<int>> seen = new Dictionary<int, HashSet<int>>();
            for (int i = 0; i < p.Rows.Cells.Count; i++)
            {
                BpcDecode.ZoneCellRow c = p.Rows.Cells[i];
                if (c.Asset < 0 || c.Block < 0 || c.Block >= p.Rows.Blocks.Count) continue;
                Entity zp;
                if (!m_AssetZone.TryGetValue(c.Asset, out zp) || zp == Entity.Null) continue;
                HashSet<int> s;
                if (!seen.TryGetValue(c.Block, out s)) { s = new HashSet<int>(); seen[c.Block] = s; }
                if (s.Add(c.Asset)) m_ZoneJobs.Add(new int[] { c.Block, c.Asset });
            }
            seen.Clear();

            if (p.Rows.Edges.Count == 0 && p.Rows.Objects.Count == 0 && m_ZoneJobs.Count == 0)
            {
                Fail("assets-unresolved");
                return;
            }
            m_State = ST_FEED;
        }

        // ---------------- 投喂 ----------------

        /// <summary>
        /// 一帧：先销毁上一帧那批定义（它们已经被生成过了，留着就会造第二遍），再建这一帧的 ≤600 条。
        /// </summary>
        private void Feed(bool undo)
        {
            DestroyBatch();
            m_Acted = false;

            int budget = PER_FRAME;
            if (undo)
            {
                while (budget > 0 && m_UndoCursor < m_UndoList.Count)
                {
                    Entity target = m_UndoList[m_UndoCursor++];
                    if (AddDeleteDefinition(target)) budget--;
                }
                if (!m_Acted && m_UndoCursor >= m_UndoList.Count) m_State = ST_UNDO_SETTLE;
                Report();
                return;
            }

            ApplyService.Plan p = m_Plan;
            while (budget > 0 && m_CursorEdge < p.Rows.Edges.Count)
                if (AddEdgeDefinition(p.Rows.Edges[m_CursorEdge++])) budget--;
            while (budget > 0 && m_CursorObject < p.Rows.Objects.Count)
                if (AddObjectDefinition(p.Rows.Objects[m_CursorObject++])) budget--;
            while (budget > 0 && m_CursorZone < m_ZoneJobs.Count)
            {
                int[] j = m_ZoneJobs[m_CursorZone++];
                Entity zp;
                if (m_AssetZone.TryGetValue(j[1], out zp) && zp != Entity.Null)
                    if (AddZoneDefinition(p.Rows.Blocks[j[0]], zp)) budget--;
            }

            if (!m_Acted
                && m_CursorEdge >= p.Rows.Edges.Count
                && m_CursorObject >= p.Rows.Objects.Count
                && m_CursorZone >= m_ZoneJobs.Count)
            {
                m_State = ST_SETTLE;      // 再多走一帧：把最后一批定义拆干净，然后才调 ApplyTool
            }
            Report();
        }

        private void Settle()
        {
            DestroyBatch();     // 正常到这里它已经空了：再扯一次，确保没有定义还挂在世界里

            int warnings = 0;
            try
            {
                NativeArray<Entity> es = m_TempQuery.ToEntityArray(Allocator.Temp);
                try
                {
                    for (int i = 0; i < es.Length; i++)
                    {
                        try { if (EntityManager.HasComponent<Warning>(es[i])) warnings++; }
                        catch (Exception) { }
                    }
                }
                finally { es.Dispose(); }
            }
            catch (Exception) { /* 数不出来就照实少报，不影响套用本身 */ }
            m_WarnCount += warnings;

            ReadMoney();
            try { m_UpdateSystem.Update(SystemUpdatePhase.ApplyTool); }
            catch (Exception ex)
            {
                RestoreMoney();
                Fail("apply:" + ex.GetType().Name);
                return;
            }
            RestoreMoney();

            bool undo = m_State == ST_UNDO_SETTLE;
            int undone = m_UndoList.Count;
            int created = 0;
            if (!undo)
            {
                created = SnapshotCreated();
                if (created == 0 && m_Queued > 0) { m_State = ST_IDLE; m_Plan = null; Fail("rejected"); return; }
            }

            m_State = ST_IDLE;
            m_Plan = null;
            m_Batch.Clear();
            if (undo)
            {
                m_Created.Clear();
                m_UndoList.Clear();
                ApplyService.Finish("done", string.Empty, m_Queued, m_Skipped, 0);
                BlueprintHubMod.log.Info("套用已撤销：" + undone + " 项");
                return;
            }
            ApplyService.Finish("done", string.Empty, m_Queued, m_Skipped + m_WarnCount, created);
            BlueprintHubMod.log.Info("套用完成：投 " + m_Queued + " 条定义，游戏造出 " + created +
                " 个实体，跳过 " + (m_Skipped + m_WarnCount) + " 项");
        }

        /// <summary>趁 Cleanup 还没摘掉 Created（CleanUpSystem.cs:24-56）把新建实体抄进撤销表。</summary>
        private int SnapshotCreated()
        {
            try
            {
                NativeArray<Entity> es = m_CreatedQuery.ToEntityArray(Allocator.Temp);
                try { for (int i = 0; i < es.Length; i++) m_Created.Add(es[i]); }
                finally { es.Dispose(); }
            }
            catch (Exception ex) { WarnOnce("created-snapshot:" + ex.GetType().Name); }
            return m_Created.Count;
        }

        private void StartUndo()
        {
            m_Gen = ApplyService.Generation;
            m_UndoList.Clear();
            for (int i = 0; i < m_Created.Count; i++) m_UndoList.Add(m_Created[i]);
            m_UndoCursor = 0;
            m_Queued = 0;
            m_Skipped = 0;
            m_WarnCount = 0;
            m_Batch.Clear();
            m_Plan = null;
            m_State = ST_UNDO_FEED;
        }

        // ---------------- 定义实体 ----------------

        private bool AddEdgeDefinition(BpcDecode.NetEdgeRow e)
        {
            ApplyService.Plan p = m_Plan;
            Entity net = Entity.Null;
            if (e.Asset >= 0)
            {
                if (!m_AssetNet.TryGetValue(e.Asset, out net) || net == Entity.Null)
                {
                    Entity lane;
                    if (m_AssetLane.TryGetValue(e.Asset, out lane) && lane != Entity.Null)
                        m_LaneToNet.TryGetValue(lane, out net);
                }
            }
            if (net == Entity.Null) { m_Skipped++; return false; }
            if (e.Start < 0 || e.End < 0 || e.Start >= p.Rows.Nodes.Count || e.End >= p.Rows.Nodes.Count)
            {
                m_Skipped++;
                return false;
            }
            BpcDecode.NetNodeRow a = p.Rows.Nodes[e.Start];
            BpcDecode.NetNodeRow b = p.Rows.Nodes[e.End];

            float3 pa = At(a.X, a.Z, a.GroundY);
            float3 pb = At(b.X, b.Z, b.GroundY);
            if (math.all(pa == pb)) { m_Skipped++; return false; }    // 零长度段：游戏会算出退化曲线，宁可不放

            Bezier4x3 curve;
            if (e.Bezier != null && e.Bezier.Length >= 12)
            {
                // 形状用采到的 xz，y 一律按两端节点的地面高插值：老包存的是绝对高程，
                // 直接当相对高程用会把路顶到半空（见 ApplyService.DetectLegacyOffset）
                curve = new Bezier4x3
                {
                    a = new float3((float)(e.Bezier[0] + p.SrcOffsetX), pa.y, (float)(e.Bezier[2] + p.SrcOffsetZ)),
                    b = new float3((float)(e.Bezier[3] + p.SrcOffsetX), math.lerp(pa.y, pb.y, 1f / 3f), (float)(e.Bezier[5] + p.SrcOffsetZ)),
                    c = new float3((float)(e.Bezier[6] + p.SrcOffsetX), math.lerp(pa.y, pb.y, 2f / 3f), (float)(e.Bezier[8] + p.SrcOffsetZ)),
                    d = new float3((float)(e.Bezier[9] + p.SrcOffsetX), pb.y, (float)(e.Bezier[11] + p.SrcOffsetZ)),
                };
            }
            else curve = NetUtils.StraightCurve(pa, pb);

            NetCourse course = default(NetCourse);
            course.m_Curve = curve;
            course.m_StartPosition.m_Position = curve.a;
            course.m_StartPosition.m_Rotation = NetUtils.GetNodeRotation(MathUtils.StartTangent(curve));
            course.m_StartPosition.m_CourseDelta = 0f;
            course.m_StartPosition.m_Elevation = new float2(a.Elevation, a.Elevation);
            course.m_StartPosition.m_ParentMesh = -1;                 // 没有 owner 就是 -1（NetToolSystem.cs:3309）
            course.m_StartPosition.m_Flags = CoursePosFlags.IsFirst;
            course.m_EndPosition.m_Position = curve.d;
            course.m_EndPosition.m_Rotation = NetUtils.GetNodeRotation(MathUtils.EndTangent(curve));
            course.m_EndPosition.m_CourseDelta = 1f;
            course.m_EndPosition.m_Elevation = new float2(b.Elevation, b.Elevation);
            course.m_EndPosition.m_ParentMesh = -1;
            course.m_EndPosition.m_Flags = CoursePosFlags.IsLast;
            course.m_Length = e.LengthM > 0f ? e.LengthM : MathUtils.Length(curve);
            course.m_Elevation = new float2(a.Elevation, b.Elevation);
            course.m_FixedIndex = -1;

            CreationDefinition cd = default(CreationDefinition);
            cd.m_Prefab = net;
            cd.m_RandomSeed = NextSeed();
            cd.m_Flags = CreationFlags.SubElevation;
            return EmitNet(cd, course);
        }

        private bool AddObjectDefinition(BpcDecode.ObjectRow o)
        {
            Entity prefab = Entity.Null;
            if (o.Asset >= 0) m_AssetObject.TryGetValue(o.Asset, out prefab);
            if (prefab == Entity.Null) { m_Skipped++; return false; }

            ObjectDefinition def = default(ObjectDefinition);
            def.m_Position = At(o.X, o.Z, o.GroundY);
            def.m_LocalPosition = def.m_Position;                     // 无 owner：局部 = 世界（ObjectToolBaseSystem.cs:1205）
            quaternion q = Quat(o.Qx, o.Qy, o.Qz, o.Qw);
            def.m_Rotation = q;
            def.m_LocalRotation = q;
            def.m_Scale = 1f;
            def.m_Intensity = 1f;
            def.m_Elevation = o.Elevation;
            def.m_Age = 0.5f;
            def.m_IsDecoration = false;
            def.m_ParentMesh = -1;                                    // 贴地：建筑在 :1116 也是被强制成 -1 的
            def.m_GroupIndex = 0;
            def.m_Probability = 100;
            def.m_PrefabSubIndex = -1;

            // v0.13.16（游戏 1.7）：颜色变体。1.7 给 ObjectDefinition 末尾加了 `byte m_ColorVariationNumber`，
            // GenerateObjectsSystem.TryGetMeshColorVariation 只在它 != 0 时才给实体加 Game.Rendering.MeshColorVariation
            // 组件；写 0 = 不加组件（与旧蓝图、与「玩家没选过变体」是同一件事），所以这里不需要任何 if。
            // 显式赋值而不是依赖 default：这个字段是这一版唯一的 1.7 新增写入点，写出来才有人看得见它被管着。
            def.m_ColorVariationNumber = o.ColorVariation;

            CreationDefinition cd = default(CreationDefinition);
            cd.m_Prefab = prefab;
            cd.m_RandomSeed = NextSeed();
            return EmitObject(cd, def);
        }

        private bool AddZoneDefinition(BpcDecode.ZoneBlockRow b, Entity zonePrefab)
        {
            if (zonePrefab == Entity.Null) { m_Skipped++; return false; }
            float3 c = At(b.X, b.Z, b.GroundY);
            float2 dir = new float2(b.DirX, b.DirY);
            if (math.lengthsq(dir) < 1e-4f) dir = new float2(1f, 0f);
            else dir = math.normalize(dir);
            float2 right = MathUtils.Right(dir);
            float3 f = new float3(dir.x * b.SizeZ * 4f, 0f, dir.y * b.SizeZ * 4f);
            float3 r = new float3(right.x * b.SizeX * 4f, 0f, right.y * b.SizeX * 4f);

            Zoning z = default(Zoning);
            z.m_Position = new Quad3(c - f - r, c - f + r, c + f + r, c + f - r);   // 角点顺序照 ZoneToolSystem.cs:315-318
            z.m_Flags = ZoningFlags.Marquee | ZoningFlags.Zone;                     // 不加 Overwrite：玩家已经划上的格子不动

            CreationDefinition cd = default(CreationDefinition);
            cd.m_Prefab = zonePrefab;
            cd.m_RandomSeed = NextSeed();
            return EmitZone(cd, z);
        }

        /// <summary>
        /// 撤销 = 游戏的拆除路径：<c>CreationDefinition{m_Original = 目标, m_Flags = Delete}</c> + 同种几何组件
        /// （BulldozeToolSystem.cs:729-861 就是这个形状：edge 要 NetCourse、node 要退化 NetCourse、object 要 ObjectDefinition）。
        /// 认不出形状的（lot / 建筑实例之类）退回游戏自己在删除键上用的那一步：<c>AddComponent&lt;Deleted&gt;</c>
        /// （FACT：ActionsSection 的删除键就是给选中实体加 Deleted）。
        /// 功能区不参与撤销：marquee 会把玩家原本已划上的格子一起改掉，做不到只退回「这次改的那几个」。
        /// </summary>
        private bool AddDeleteDefinition(Entity target)
        {
            if (target == Entity.Null || !EntityManager.Exists(target)) { m_Skipped++; return false; }
            CreationDefinition cd = default(CreationDefinition);
            cd.m_Original = target;
            cd.m_Flags = CreationFlags.Delete;

            try
            {
                if (EntityManager.HasComponent<Game.Net.Edge>(target))
                {
                    Game.Net.Edge edge = EntityManager.GetComponentData<Game.Net.Edge>(target);
                    NetCourse course = default(NetCourse);
                    try
                    {
                        Game.Net.Curve cv = EntityManager.GetComponentData<Game.Net.Curve>(target);
                        course.m_Curve = cv.m_Bezier;
                        course.m_Length = cv.m_Length;
                    }
                    catch (Exception)
                    {
                        float3 s = NodePos(edge.m_Start), t = NodePos(edge.m_End);
                        course.m_Curve = NetUtils.StraightCurve(s, t);
                        course.m_Length = math.distance(s, t);
                    }
                    course.m_StartPosition.m_Entity = edge.m_Start;
                    course.m_StartPosition.m_Position = course.m_Curve.a;
                    course.m_StartPosition.m_Flags = CoursePosFlags.IsFirst;
                    course.m_StartPosition.m_ParentMesh = -1;
                    course.m_EndPosition.m_Entity = edge.m_End;
                    course.m_EndPosition.m_Position = course.m_Curve.d;
                    course.m_EndPosition.m_Flags = CoursePosFlags.IsLast;
                    course.m_EndPosition.m_ParentMesh = -1;
                    course.m_FixedIndex = -1;
                    return EmitNet(cd, course);
                }
                if (EntityManager.HasComponent<Game.Net.Node>(target))
                {
                    float3 pos = EntityManager.GetComponentData<Game.Net.Node>(target).m_Position;
                    NetCourse course = default(NetCourse);
                    course.m_Curve = new Bezier4x3(pos, pos, pos, pos);
                    course.m_StartPosition.m_Entity = target;
                    course.m_StartPosition.m_Position = pos;
                    course.m_StartPosition.m_Flags = CoursePosFlags.IsFirst | CoursePosFlags.IsLast;
                    course.m_StartPosition.m_ParentMesh = -1;
                    course.m_EndPosition.m_Entity = target;
                    course.m_EndPosition.m_Position = pos;
                    course.m_EndPosition.m_Flags = CoursePosFlags.IsFirst | CoursePosFlags.IsLast;
                    course.m_EndPosition.m_ParentMesh = -1;
                    course.m_FixedIndex = -1;
                    return EmitNet(cd, course);
                }
                if (EntityManager.HasComponent<Game.Objects.Object>(target))
                {
                    ObjectDefinition def = default(ObjectDefinition);
                    try
                    {
                        Game.Objects.Transform t = EntityManager.GetComponentData<Game.Objects.Transform>(target);
                        def.m_Position = t.m_Position;
                        def.m_LocalPosition = t.m_Position;
                        def.m_Rotation = t.m_Rotation;
                        def.m_LocalRotation = t.m_Rotation;
                    }
                    catch (Exception) { }
                    def.m_Scale = 1f;
                    def.m_Intensity = 1f;
                    def.m_Probability = 100;
                    def.m_ParentMesh = -1;
                    def.m_PrefabSubIndex = -1;
                    return EmitObject(cd, def);
                }
            }
            catch (Exception ex)
            {
                WarnOnce("undo:" + ex.GetType().Name);
                m_Skipped++;
                return false;
            }

            try
            {
                EntityManager.AddComponent<Game.Common.Deleted>(target);
                EntityManager.AddComponent<Updated>(target);
                m_Queued++;
                m_Acted = true;
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("undo-deleted:" + ex.GetType().Name);
                m_Skipped++;
                return false;
            }
        }

        private float3 NodePos(Entity node)
        {
            try
            {
                if (node != Entity.Null && EntityManager.HasComponent<Game.Net.Node>(node))
                    return EntityManager.GetComponentData<Game.Net.Node>(node).m_Position;
            }
            catch (Exception) { }
            return float3.zero;
        }

        /// <summary>
        /// 建一个定义实体（创建定义 + 记号 + 几何组件 + Updated）。失败只计数，绝不往外抛。
        ///
        /// 为什么是三个重载而不是一个 <c>Emit&lt;T&gt;</c>：泛型方法带着 <c>where T : IComponentData</c> 这种约束，
        /// 就等于在本程序集的元数据里挂一个「要靠 Unity.Entities 才能解析的泛型定义」。游戏的后处理在
        /// Burst 那一步会逐个解析这些实例（Burst.Bcl → EntryPointMethodFinder.CollectGenericTypeInstances），
        /// 而它检索 Unity.Entities.dll 时要连它身上的属性引用一起读 —— 那条链在游戏给的目录里断掉，
        /// 整个模组就打不出包。写成具体类型就没这个问题，读的人也不用多想一层泛型。
        /// </summary>
        private bool EmitNet(CreationDefinition cd, NetCourse course)
        {
            Entity e;
            if (!Begin(cd, out e)) return false;
            try { EntityManager.AddComponentData(e, course); }
            catch (Exception ex) { WarnOnce("emit-net:" + ex.GetType().Name); Discard(e); return false; }
            return Finish(e);
        }

        private bool EmitObject(CreationDefinition cd, ObjectDefinition def)
        {
            Entity e;
            if (!Begin(cd, out e)) return false;
            try { EntityManager.AddComponentData(e, def); }
            catch (Exception ex) { WarnOnce("emit-obj:" + ex.GetType().Name); Discard(e); return false; }
            return Finish(e);
        }

        private bool EmitZone(CreationDefinition cd, Zoning z)
        {
            Entity e;
            if (!Begin(cd, out e)) return false;
            try { EntityManager.AddComponentData(e, z); }
            catch (Exception ex) { WarnOnce("emit-zone:" + ex.GetType().Name); Discard(e); return false; }
            return Finish(e);
        }

        private bool Begin(CreationDefinition cd, out Entity e)
        {
            e = Entity.Null;
            try
            {
                e = EntityManager.CreateEntity();
                EntityManager.AddComponentData(e, cd);
                EntityManager.AddComponentData(e, new BlueprintHubDefinition { Gen = m_Gen });
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("emit:" + ex.GetType().Name);
                m_Skipped++;
                if (e != Entity.Null) Discard(e);
                return false;
            }
        }

        private bool Finish(Entity e)
        {
            try
            {
                EntityManager.AddComponent<Updated>(e);
                m_Batch.Add(e);
                m_Queued++;
                m_Acted = true;
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("emit-end:" + ex.GetType().Name);
                m_Skipped++;
                Discard(e);
                return false;
            }
        }

        private void Discard(Entity e)
        {
            try { if (e != Entity.Null && EntityManager.Exists(e)) EntityManager.DestroyEntity(e); }
            catch (Exception) { }
        }

        private void DestroyBatch()
        {
            for (int i = 0; i < m_Batch.Count; i++)
            {
                Entity e = m_Batch[i];
                if (e == Entity.Null) continue;
                try { if (EntityManager.Exists(e)) EntityManager.DestroyEntity(e); }
                catch (Exception ex) { WarnOnce("destroy:" + ex.GetType().Name); }
            }
            m_Batch.Clear();
        }

        // ---------------- 小工具 ----------------

        /// <summary>blob 里的相对坐标 → 目标地图的世界坐标（锚点 − 内容包围盒中心 + 记录坐标）。</summary>
        private float3 At(double x, double z, double yRelative)
        {
            ApplyService.Plan p = m_Plan;
            return new float3(
                (float)(p.AnchorX + x + p.SrcOffsetX - p.CenterOffsetXM),
                (float)(p.AnchorGroundY + yRelative),
                (float)(p.AnchorZ + z + p.SrcOffsetZ - p.CenterOffsetZM));
        }

        private static quaternion Quat(short x, short y, short z, short w)
        {
            float fx = x / 32767f, fy = y / 32767f, fz = z / 32767f, fw = w / 32767f;
            if (math.abs(fx) < 1e-6f && math.abs(fy) < 1e-6f && math.abs(fz) < 1e-6f && math.abs(fw) < 1e-6f)
                return quaternion.identity;
            return math.normalizesafe(new quaternion(fx, fy, fz, fw), quaternion.identity);
        }

        private int NextSeed()
        {
            m_Seed = unchecked(m_Seed * 1103515245 + 12345);
            return m_Seed;
        }

        /// <summary>bpId 当种子：同一张蓝图每次套用的朝向/树龄都一样，玩家反复试位置才可比。</summary>
        private static int StableSeed(string s)
        {
            int h = 23;
            if (!string.IsNullOrEmpty(s)) for (int i = 0; i < s.Length; i++) h = unchecked(h * 31 + s[i]);
            return h == 0 ? 12345 : h;
        }

        private Entity Pick(string name, string kind)
        {
            if (string.IsNullOrEmpty(name)) return Entity.Null;
            List<Entity> list;
            if (!m_ByName.TryGetValue(name, out list) || list.Count == 0) return Entity.Null;
            for (int i = 0; i < list.Count; i++)
            {
                Entity e = list[i];
                if (kind == "net") { if (IsNet(e) || IsLane(e)) return e; }
                else if (kind == "zone") { if (IsZone(e)) return e; }
                else if (kind == "building") { if (IsBuilding(e)) return e; }
                else { if (IsPlaceable(e) || IsBuilding(e)) return e; }
            }
            return list[0];      // 名字命中但标记组件对不上：照名字给的结果用，认不出来的后果由投喂那一步如实报
        }

        private bool IsNet(Entity e) { return Has(e, ComponentType.ReadOnly<NetData>()); }
        private bool IsLane(Entity e) { return Has(e, ComponentType.ReadOnly<NetLaneData>()); }
        private bool IsZone(Entity e) { return Has(e, ComponentType.ReadOnly<ZoneData>()); }
        private bool IsBuilding(Entity e) { return Has(e, ComponentType.ReadOnly<BuildingData>()); }
        private bool IsPlaceable(Entity e) { return Has(e, ComponentType.ReadOnly<PlaceableObjectData>()); }

        private bool Has(Entity e, ComponentType t)
        {
            try { return e != Entity.Null && EntityManager.HasComponent(e, t); }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// 「玩家没在用工具」的判据：<c>ToolSystem.activeTool</c> 是游戏的 <c>DefaultToolSystem</c>。
        /// 名字比类型稳（模组与 DLC 都可能加工具），所以只比类名，拿不到就按「在用工具」保守处理。
        /// </summary>
        private bool ToolIsIdle()
        {
            try
            {
                ToolBaseSystem t = m_ToolSystem != null ? m_ToolSystem.activeTool : null;
                if (t == null) return false;
                return string.Equals(t.GetType().Name, "DefaultToolSystem", StringComparison.Ordinal);
            }
            catch (Exception) { return false; }
        }

        private void ReadMoney()
        {
            m_HasMoney = false;
            try
            {
                NativeArray<Entity> es = m_MoneyQuery.ToEntityArray(Allocator.Temp);
                try
                {
                    if (es.Length > 0) m_City = es[0];
                }
                finally { es.Dispose(); }
                if (m_City != Entity.Null && EntityManager.HasComponent<PlayerMoney>(m_City))
                {
                    m_MoneyBefore = EntityManager.GetComponentData<PlayerMoney>(m_City);
                    m_HasMoney = true;
                }
            }
            catch (Exception ex) { WarnOnce("money-read:" + ex.GetType().Name); }
        }

        /// <summary>把 ToolApplySystem 扣掉的那笔补回去：套用不扣钱（这个决定写在本类注释与详情页文案里）。</summary>
        private void RestoreMoney()
        {
            if (!m_HasMoney) return;
            try
            {
                PlayerMoney now = EntityManager.GetComponentData<PlayerMoney>(m_City);
                int diff = m_MoneyBefore.money - now.money;
                if (diff == 0) return;
                now.Add(diff);
                EntityManager.SetComponentData(m_City, now);
            }
            catch (Exception ex) { WarnOnce("money-restore:" + ex.GetType().Name); }
        }

        private void Report()
        {
            if ((m_Queued & 511) != 0) return;      // 每 512 条报一次就够：界面那句「正在套用 N/M」不需要每帧换字符串
            ApplyService.Progress(m_Queued, m_Skipped + m_WarnCount);
        }

        private void DisposePrefabEntities()
        {
            m_PrefabEntities = null;
        }

        private void Fail(string detail)
        {
            m_State = ST_IDLE;
            m_Plan = null;
            DisposePrefabEntities();
            SweepDefinitions();
            ApplyService.Finish("failed", detail ?? string.Empty, m_Queued, m_Skipped + m_WarnCount, m_Created.Count);
        }

        private void Abort(string detail)
        {
            m_State = ST_IDLE;
            m_Plan = null;
            DisposePrefabEntities();
            int created = m_Created.Count;
            SweepDefinitions();
            ApplyService.Finish(created > 0 ? "done" : "failed", detail ?? string.Empty,
                m_Queued, m_Skipped + m_WarnCount, created);
        }

        /// <summary>把还挂在世界里的自家定义拆干净：它们没被生成过就是白留，留着一帧后又会多造一遍。</summary>
        private void SweepDefinitions()
        {
            m_Batch.Clear();
            try
            {
                if (m_MarkQuery.CalculateEntityCount() == 0) return;
                NativeArray<Entity> es = m_MarkQuery.ToEntityArray(Allocator.Temp);
                try
                {
                    for (int i = 0; i < es.Length; i++)
                    {
                        try { if (EntityManager.Exists(es[i])) EntityManager.DestroyEntity(es[i]); }
                        catch (Exception) { }
                    }
                }
                finally { es.Dispose(); }
            }
            catch (Exception) { }
        }

        /// <summary>异常只报第一次：投喂器每帧都跑，刷屏本身就是性能问题。</summary>
        private static void WarnOnce(string what)
        {
            if (s_Warned) return;
            s_Warned = true;
            try { BlueprintHubMod.log.Warn("套用投喂器：" + what); }
            catch (Exception) { }
        }
    }
}
