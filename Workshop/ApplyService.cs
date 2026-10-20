using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using BlueprintHub.Bpc;
using BlueprintHub.Platform;
using Unity.Entities;

namespace BlueprintHub.Workshop
{
    /// <summary>
    /// 套用（M4，0.8.0 需求 11）的**计划与状态**层。
    ///
    /// 分工是有意的：
    ///  · 这一层读盘、解包、把蓝图换算成「要在这个位置放什么」的一张计划表，全在后台线程；
    ///    它不往世界里写任何东西（唯一碰 ECS 的地方是记一个锚点 Entity）。
    ///  · 真往游戏里造东西的是 <c>Systems/Apply/BlueprintHubApplySystem.cs</c>：它跑在游戏的工具阶段里，
    ///    按计划表逐帧投喂**游戏自己的**生成/应用管线（定义实体 → <c>Generate*System</c> → <c>Apply*System</c>），
    ///    于是路口合并、车道、附属物、花费、存档序列化全部由游戏负责 —— 我们不手写这些，手写的一定制成的东西进不了存档。
    ///
    /// 为什么这样切（红线：不许拖慢模拟、不许把玩家存档写坏）：
    ///  · 解包与坐标重锚是纯计算 + 磁盘读，放后台 = 主线程一点卡顿都没有；
    ///  · 写世界必须逐帧分批（一张满区蓝图几千条路段），一次全量结构性写入会让帧时间直接掉下来；
    ///  · 每一步都留得下证据：计划里有几条、投喂了几条、游戏报了几条错，界面上说的就是这三个数。
    ///
    /// 落点（需求 11 的「套用到底落在哪」）：以**玩家当前选中的那块地**的中心为锚，把蓝图整体平移过去
    /// （蓝图自己的中心点 + meta 里的 centerOffset 决定偏移）。没有选中任何地时不给套 ——
    /// 比起猜个坐标把一片城区糊在玩家脸上，一句「先选中一块地」是更负责任的界面。
    /// </summary>
    public static class ApplyService
    {
        /// <summary>逐帧投喂的预算：每帧最多造多少个定义。满区蓝图几千条路段时这一条决定帧时间会不会掉。</summary>
        public const int PER_FRAME = 600;

        /// <summary>一张蓝图的定义总量上限（采集侧已经有硬闸，这里只兜「解出来的东西比上传时还多」这种脏数据）。</summary>
        public const int MAX_STEPS = 200000;

        public sealed class State
        {
            public string Phase = "idle";       // idle | busy | done | failed
            public string BpId = string.Empty;
            public string Detail = string.Empty;  // 失败键：not-downloaded / no-anchor / bad-id / decode:* / missing-assets:N / empty
            public int PlanTotal;                 // 计划里一共多少件事
            public int Queued;                    // 已经投喂给游戏管线的
            public int Skipped;                   // 认不出资产 / 超出上限而没做的（必须如实报，不静默吞）
            public bool CanUndo;
            public int UndoCount;                 // 上一次套用造出来多少个实体（撤销就是删这些）
            // v0.11.0 需求 9：这一轮是预览（false = 真套用）。界面据此换成「退出预览」那一套，
            // 也据此决定读的是草稿目录还是下载目录。
            public bool Previewing;
        }

        private static readonly object s_gate = new object();
        private static State s_state = new State();
        private static Plan s_plan;
        private static int s_gen;
        private static int s_running;

        /// <summary>UI 每帧读的那份快照（不可变对象，换引用发布）。</summary>
        public static State Snapshot { get { lock (s_gate) return s_state; } }

        /// <summary>给面板那一屏写 JSON 用（前端只渲染，不自己攒状态）。</summary>
        public static void WriteBlock(Bpc.JsonWriter w)
        {
            State s = Snapshot;
            Plan p = CurrentPlan;
            w.BeginObj("apply");
            w.Str("phase", s.Phase);
            w.Str("bpId", s.BpId ?? string.Empty);
            w.Str("detail", s.Detail ?? string.Empty);
            w.Num("planTotal", s.PlanTotal);
            w.Num("queued", s.Queued);
            w.Num("skipped", s.Skipped);
            w.Bool("canUndo", s.CanUndo);
            w.Num("undoCount", s.UndoCount);
            // v0.11.0 需求 9：预览态单独发一格，前端据此换成「退出预览」那一套（含 ESC 提示）
            w.Bool("previewing", s.Previewing);
            // 落点：这一块地叫什么、蓝图会被平移到哪儿，玩家点套用之前就该看见
            w.Str("anchor", Systems.UI.DistrictUploadSection.ReadyName ?? string.Empty);
            if (p != null)
            {
                w.Num("objects", p.Objects);
                w.Num("edges", p.Edges);
                w.Num("zones", p.Zones);
                w.Num("terrain", p.TerrainCells);
                w.Num("unresolved", p.Unresolved);
                w.Num("steps", p.Steps);
                // 有什么就说什么：地形与区域轮廓这两版本不投，界面上要能解释「为什么山没跟着搬过来」
                string skipped = string.Empty;
                if (p.TerrainCells > 0) skipped = skipped.Length == 0 ? "terrain" : skipped + ",terrain";
                if (p.Rows.Ring.Count >= 3) skipped = skipped.Length == 0 ? "areas" : skipped + ",areas";
                w.Str("skippedSections", skipped);
            }
            w.End();
        }

        public static Plan CurrentPlan { get { lock (s_gate) return s_plan; } }

        // ---------------- v0.11.0 需求 9：预览 / 测试 ----------------

        /// <summary>
        /// 预览态。与真套用的全部差别只有三件：
        ///  · 数据来自**草稿目录**（<c>drafts/&lt;bpId&gt;</c>）而不是下载目录（<c>content/&lt;bpId&gt;</c>）——
        ///    于是玩家上传之前就能看见效果，不用先存草稿箱；
        ///  · 车流与道路的应用模式按「不起效的路」走：预览只在玩家现在选中的那块地上生成，不进存档；
        ///  · 退出方式不同：真套用完就完了，预览必须能在游戏退出/重开时**自己删掉**生成的东西。
        /// </summary>
        private static volatile int s_preview;

        public static bool Previewing { get { return s_preview != 0; } }

        /// <summary>预览中的 bpId（界面上那颗「退出预览」要与它对上才敢撤销；空串 = 不是预览）。</summary>
        public static string PreviewBpId { get { lock (s_gate) return s_state.Previewing ? s_state.BpId : string.Empty; } }

        /// <summary>
        /// 从草稿目录发起一次预览。落点同样是当前选中的那块地（与真套用同一套锚点口径）。
        /// 参数 <paramref name="bpId"/> 必须先过 <see cref="BlueprintId.IsValid"/> —— 调出处（表单那颗按钮）传的是
        /// 界面选中的那一行，不是玩家敲的字符串。
        /// </summary>
        public static bool RequestPreview(string bpId, Entity anchor)
        {
            double ax0, az0, ay0;
            if (!TryGround(anchor, out ax0, out ay0, out az0))
            {
                Set("failed", bpId, "no-anchor");
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                return false;
            }
            return RequestPreviewAt(bpId, anchor, ax0, ay0, az0);
        }

        /// <summary>
        /// v0.13.0 需求 8：以**显式给定的落点**起一次预览。
        ///
        /// 为什么要有这一条：作者要的是「元素跟着鼠标落」而不是「落在区中心」。
        /// 落点由桥层用 <c>BlueprintHubUISystem.TryMouseGround</c> 算出来（相机射线 × 水平面），
        /// 这里只负责用这个点当锚。高度仍取**那块地的地面高**（<paramref name="ay"/>）——
        /// 玩家只是换了个平面位置，不该让整片蓝图悬空或陷进山里。
        ///
        /// 与真套用的差别仍然只有那三件（草稿目录而不是下载目录 / 不进存档 / 退出即删），
        /// 其余全走同一套定义投喂管线 —— 预览与套用的观感因此永远一致。
        /// </summary>
        public static bool RequestPreviewAt(string bpId, Entity anchor, double ax, double ay, double az)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId)) { Set("failed", bpId, "bad-id"); return false; }
            if (anchor == Entity.Null) { Set("failed", bpId, "no-anchor"); Systems.UI.BlueprintHubUISystem.BumpIfAny(); return false; }
            if (!BlueprintHubMod.HasApplyPump) { Set("failed", bpId, "no-pump"); Systems.UI.BlueprintHubUISystem.BumpIfAny(); return false; }
            if (Interlocked.CompareExchange(ref s_running, 1, 0) != 0) return false;

            s_preview = 1;
            Set("busy", bpId, string.Empty);
            int gen = Interlocked.Increment(ref s_gen);
            string dir = LocalLibrary.DraftOf(bpId);
            try { ThreadPool.QueueUserWorkItem(_ => BuildPlan(gen, dir, bpId, ax, az, ay)); }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref s_running, 0);
                Set("failed", bpId, "queue:" + ex.GetType().Name);
                return false;
            }
            return true;
        }

        /// <summary>
        /// 退出预览：把预览造出来的那一批实体删掉，并**永远不改存档** ——
        /// 作者点名的口径是「关闭游戏时自动删除」。所以这里删完就清状态，不退费（预览没收过钱）。
        /// </summary>
        public static void ExitPreview()
        {
            int was = Interlocked.Exchange(ref s_preview, 0);
            State s = Snapshot;
            if (was == 0) return;
            BlueprintHubMod.log.Info("退出预览：" + s.BpId + "（" + s.UndoCount + " 项）");
            UndoLast();
        }

        /// <summary>退出游戏时被 <see cref="BlueprintHubMod"/> 调：预览里的东西必须当场消失（需求 9）。</summary>
        public static void DiscardPreviewOnQuit()
        {
            if (s_preview == 0) return;
            Interlocked.Exchange(ref s_preview, 0);
            BlueprintHubMod.log.Info("退出游戏：预览内容自动清除");
            Systems.Apply.BlueprintHubApplySystem.BeginUndo();
        }

        // ---------------- 计划 ----------------

        /// <summary>
        /// 一张蓝图的套用计划：分节解出来的原始条目 + 重锚算好的目标位置。
        /// 全部是纯数据（不持有任何 Entity），所以后台线程构造完换成主线程投喂是安全的。
        ///
        /// 坐标口径：blob 里的 x/z 都是**相对蓝图中心**的米（写侧减过 CenterX/CenterZ），
        /// y 是相对蓝图中心地面高的厘米。投喂器每次用之前加上锚点，再减掉内容包围盒的偏移
        /// （meta.anchors.centerOffsetXM/Z），于是蓝图的内容中心正好落在玩家选中的那块地上。
        /// </summary>
        public sealed class Plan
        {
            public string BpId = string.Empty;
            public double AnchorX;              // 目标中心（世界米）
            public double AnchorZ;
            public double AnchorGroundY;        // 目标处地面高：一切 y 的零点，与采集侧同一个口径
            public double CenterOffsetXM;       // meta.anchors：内容包围盒中心相对中心的偏移，重锚要照抄
            public double CenterOffsetZM;

            /// <summary>
            /// 旧包（0.7.0 及以前）的 nets/objects/zones 存的是**世界绝对坐标**，新包存的是相对区中心。
            /// 这两个字段就是把旧包平移回「相对中心」的校正值（0 = 已经是相对坐标），
            /// 由 areas 节的 bbox 与解出来的坐标包围盒相减得到 —— 见 BpcCodec 头注释。
            /// </summary>
            public double SrcOffsetX;
            public double SrcOffsetZ;

            /// <summary>五节解出来的行都在这里（表名不冲突，一张容器装完）。</summary>
            public readonly BpcDecode.Section Rows = new BpcDecode.Section();

            public readonly List<CaptureAsset> Assets = new List<CaptureAsset>();
            public TerrainKit.Grid Terrain;

            /// <summary>认不出来的资产条目数（缺模组的资产）：界面上「缺 N 个」说的就是这个。</summary>
            public int Unresolved;

            public int Objects { get { return Rows.Objects.Count; } }
            public int Edges { get { return Rows.Edges.Count; } }
            public int Zones { get { return Rows.Cells.Count; } }
            public int TerrainCells { get { return Terrain == null ? 0 : Terrain.Nx * Terrain.Ny; } }

            /// <summary>投喂器要处理的定义总条数（不含区域轮廓与地形 —— 那两节本版不投）。</summary>
            public int Steps
            {
                get { return Rows.Objects.Count + Rows.Edges.Count + ZoneDefinitions(); }
            }

            /// <summary>
            /// 功能区块一条 marquee 定义就够；块里混了多种功能区时才按块×资产拆开。
            /// 这个数在计划阶段先算一遍，界面才能在被点之前就说「大概要放多少东西」。
            /// </summary>
            public int ZoneDefinitions()
            {
                if (Rows.Blocks.Count == 0) return 0;
                // 按块统计不同的资产下标（asset 已归一到 0..N，直接放进 HashSet 就够）
                Dictionary<int, HashSet<int>> perBlock = new Dictionary<int, HashSet<int>>();
                int kinds = 0;
                for (int i = 0; i < Rows.Cells.Count; i++)
                {
                    BpcDecode.ZoneCellRow c = Rows.Cells[i];
                    if (c.Asset == CaptureModel.NOT_FOUND) continue;
                    HashSet<int> s;
                    if (!perBlock.TryGetValue(c.Block, out s)) { s = new HashSet<int>(); perBlock[c.Block] = s; }
                    if (s.Add(c.Asset)) kinds++;
                }
                return kinds;
            }
        }

        /// <summary>
        /// 发起一次套用。立刻回一句「开始了」没有意义：这里先在后台把包解出来，
        /// 解完才置 busy 并交给投喂器 —— 解包失败（没下载、包坏了、缺资产）根本不该往玩家世界里写任何东西。
        /// </summary>
        public static void Request(string bpId, Entity anchor)
        {
            if (string.IsNullOrEmpty(bpId) || !BlueprintId.IsValid(bpId))
            {
                Set("failed", bpId, "bad-id");
                return;
            }
            if (anchor == Entity.Null)
            {
                Set("failed", bpId, "no-anchor");
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                return;
            }
            LibraryService.Row local = LibraryService.Find(bpId);
            if (local == null)
            {
                Set("failed", bpId, "not-downloaded");       // 需求 6/11：先下载，再套用。这一层不代下载，免得玩家在没网时点了没反应
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                return;
            }
            // 投喂器没注册上（载入时世界没就绪、或那个系统创建失败）就别排队：
            // 后面的计划会解好、状态会置 busy，而**没有任何一帧去投**，界面就永远停在「正在套用」。
            // 这一条把那种死局变成一句立刻能说清的失败。
            if (!BlueprintHubMod.HasApplyPump)
            {
                BlueprintHubMod.log.Warn("套用被拒：投喂系统没注册上");
                Set("failed", bpId, "no-pump");
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                return;
            }
            if (Interlocked.CompareExchange(ref s_running, 1, 0) != 0) return;   // 一次只套一张

            Set("busy", bpId, string.Empty);
            int gen = Interlocked.Increment(ref s_gen);
            double ax, az, ay;
            // 锚点的地面高必须在主线程读（ECS），读一次就够：后面全在后台算
            if (!TryGround(anchor, out ax, out ay, out az))
            {
                Interlocked.Exchange(ref s_running, 0);
                Set("failed", bpId, "no-anchor");
                Systems.UI.BlueprintHubUISystem.BumpIfAny();
                return;
            }
            string dir = LocalLibrary.ContentOf(bpId);
            try { ThreadPool.QueueUserWorkItem(_ => BuildPlan(gen, dir, bpId, ax, az, ay)); }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref s_running, 0);
                Set("failed", bpId, "queue:" + ex.GetType().Name);
            }
        }

        /// <summary>锚点世界坐标 + 地面高。选中项被删了 / 换存档了都会走到失败，绝不拿死实体去算。</summary>
        private static bool TryGround(Entity anchor, out double x, out double y, out double z)
        {
            x = y = z = 0d;
            try
            {
                var ui = Systems.UI.BlueprintHubUISystem.Instance;
                if (ui == null || anchor == Entity.Null) return false;
                return ui.GroundOf(anchor, out x, out y, out z);
            }
            catch (Exception ex)
            {
                BlueprintHubMod.log.Warn("锚点: " + ex.GetType().Name);
                return false;
            }
        }

        private static void BuildPlan(int gen, string dir, string bpId, double ax, double az, double ay)
        {
            Plan plan = new Plan();
            plan.BpId = bpId;
            plan.AnchorX = ax;
            plan.AnchorZ = az;
            plan.AnchorGroundY = ay;
            string fail = null;
            try
            {
                string metaText = LocalLibrary.ReadText(Path.Combine(dir, "meta.json"));
                if (string.IsNullOrEmpty(metaText)) { fail = "not-downloaded"; }
                else
                {
                    JsonValue root; string err;
                    if (!Json.TryParse(metaText, out root, out err) || !root.IsObject) fail = "decode:meta";
                    else
                    {
                        JsonValue an = root.Obj("anchors");
                        plan.CenterOffsetXM = an.Num("centerOffsetXM");
                        plan.CenterOffsetZM = an.Num("centerOffsetZM");
                        fail = DecodeSections(dir, root, plan);
                    }
                }
            }
            catch (Exception ex)
            {
                fail = "decode:" + ex.GetType().Name;
                BlueprintHubMod.log.Warn("套用解包: " + ex.GetType().Name + " " + ex.Message);
            }

            if (gen != Volatile.Read(ref s_gen)) { Interlocked.Exchange(ref s_running, 0); return; }

            if (fail != null)
            {
                Interlocked.Exchange(ref s_running, 0);
                lock (s_gate) s_plan = null;
                Set("failed", bpId, fail);
                return;
            }
            int total = plan.Steps;
            if (total == 0)
            {
                Interlocked.Exchange(ref s_running, 0);
                lock (s_gate) s_plan = null;
                Set("failed", bpId, "empty");
                return;
            }
            if (total > MAX_STEPS)
            {
                Interlocked.Exchange(ref s_running, 0);
                Set("failed", bpId, "too-big:steps:" + total.ToString(CultureInfo.InvariantCulture) + ":" + MAX_STEPS);
                return;
            }
            lock (s_gate) s_plan = plan;
            State s = new State
            {
                Phase = "busy",
                BpId = bpId,
                PlanTotal = total,
                Detail = string.Empty,
            };
            lock (s_gate) s_state = s;
            Systems.Apply.BlueprintHubApplySystem.Signal();     // 主线程的投喂器下一帧接手（后台线程不碰 ECS）
            BlueprintHubMod.log.Info("套用计划 " + bpId + "：物件 " + plan.Objects + "，路段 " + plan.Edges
                + "，功能区 " + plan.Zones + " 格（投 " + plan.ZoneDefinitions() + " 块）"
                + "，资产下标无效 " + plan.Unresolved + "，共 " + total + " 条定义");
            Systems.UI.BlueprintHubUISystem.BumpIfAny();
            // 之后由 Systems/Apply 那边的投喂器接手（每帧 PER_FRAME 条）；跑完它会把相位改成 done
        }

        /// <summary>把 content/&lt;bpId&gt;/blob/ 里的分节解进计划。返回 null = 成功。</summary>
        private static string DecodeSections(string dir, JsonValue root, Plan plan)
        {
            JsonValue secs = root.Obj("sections");
            for (int i = 0; i < BpcCodec.kSectionNames.Length; i++)
            {
                string name = BpcCodec.kSectionNames[i];
                JsonValue one = secs.Obj(name);
                long bytes = one.Long("bytes");
                string sha = one.Str("sha16");
                if (bytes <= 0L || string.IsNullOrEmpty(sha)) continue;
                string file = Path.Combine(dir, "blob", LocalLibrary.SafeSegment(sha) + ".bin");
                if (!File.Exists(file)) continue;         // 缺一节不算失败：有什么套什么，最后如实报「少放了 N 项」
                byte[] raw;
                try { raw = File.ReadAllBytes(file); }
                catch (Exception ex) { return "decode:" + ex.GetType().Name; }
                if (raw.LongLength != bytes) return "decode:size";      // 内容寻址的文件长度不对 = 本机缓存坏了
                try
                {
                    int code;
                    List<BpcCodec.CapturedTable> tables = BpcCodec.Decode(raw, out code);
                    if (code >= 0 && code < BpcCodec.kSectionNames.Length && BpcCodec.kSectionNames[code] != name)
                        return "decode:section";          // 头部自称的节名和 meta 对不上：宁可整张不套
                    if (name == "terrain") { if (!TerrainKit.TryParseGrid(raw, out plan.Terrain)) plan.Terrain = null; }
                    else BpcDecode.Read(tables, plan.Rows);
                }
                catch (Exception ex) { return "decode:" + name + ":" + ex.GetType().Name; }
            }
            // 资产表：套用的第一步就是把 prefabName 认成 prefab 实体，认不出来的那些整条跳过并计数
            try
            {
                JsonValue arr = root.Arr("assets");
                foreach (JsonValue a in arr.A())
                {
                    CaptureAsset ca = new CaptureAsset();
                    ca.Name = a.Str("name");
                    ca.PrefabName = a.Str("prefabName");
                    ca.Kind = a.Str("kind", "other");
                    ca.ModId = (int)a.Long("modId");
                    ca.ModName = a.Str("modName");
                    plan.Assets.Add(ca);
                }
            }
            catch (Exception ex) { return "decode:assets:" + ex.GetType().Name; }

            // 采集时就认不出资产的记录：这里先按「下标越界 / 0xFFFF」统计一遍，模组名对不上是投喂器那一步再算
            int unresolved = 0;
            for (int i = 0; i < plan.Rows.Objects.Count; i++) if (Resolve(plan, plan.Rows.Objects[i].Asset) == null) unresolved++;
            for (int i = 0; i < plan.Rows.Edges.Count; i++) if (Resolve(plan, plan.Rows.Edges[i].Asset) == null) unresolved++;
            for (int i = 0; i < plan.Rows.Cells.Count; i++) if (Resolve(plan, plan.Rows.Cells[i].Asset) == null) unresolved++;
            plan.Unresolved = unresolved;

            plan.SrcOffsetX = 0d;
            plan.SrcOffsetZ = 0d;
            DetectLegacyOffset(plan);
            return null;
        }

        /// <summary>
        /// 旧包（0.7.0 及更早）的 nets/objects/zones 存的是**世界绝对坐标**，而 areas 节的 bbox 一直是相对区中心的。
        /// 两者一减就是当年的区中心，于是旧包也能落到玩家选中的那块地上：
        /// 差值接近 0 = 新包（本来就相对），差值很大 = 旧包，把它当平移量用。
        /// 只有一个「很大」的常数差才能这么判：同一份内容在两个坐标系里的包围盒形状是一样的。
        /// </summary>
        private static void DetectLegacyOffset(Plan plan)
        {
            BpcDecode.BBoxRow bb = plan.Rows.BBox;
            if (bb == null) return;
            double minX = double.MaxValue, minZ = double.MaxValue;
            for (int i = 0; i < plan.Rows.Nodes.Count; i++)
            {
                if (plan.Rows.Nodes[i].X < minX) minX = plan.Rows.Nodes[i].X;
                if (plan.Rows.Nodes[i].Z < minZ) minZ = plan.Rows.Nodes[i].Z;
            }
            for (int i = 0; i < plan.Rows.Objects.Count; i++)
            {
                if (plan.Rows.Objects[i].X < minX) minX = plan.Rows.Objects[i].X;
                if (plan.Rows.Objects[i].Z < minZ) minZ = plan.Rows.Objects[i].Z;
            }
            for (int i = 0; i < plan.Rows.Blocks.Count; i++)
            {
                if (plan.Rows.Blocks[i].X < minX) minX = plan.Rows.Blocks[i].X;
                if (plan.Rows.Blocks[i].Z < minZ) minZ = plan.Rows.Blocks[i].Z;
            }
            if (minX == double.MaxValue) return;      // 三节全空：没有可判的坐标
            double offX = (double)bb.MinX - minX;
            double offZ = (double)bb.MinZ - minZ;
            if (Math.Abs(offX) > 5d) plan.SrcOffsetX = offX;
            if (Math.Abs(offZ) > 5d) plan.SrcOffsetZ = offZ;
            if (plan.SrcOffsetX != 0d || plan.SrcOffsetZ != 0d)
                BlueprintHubMod.log.Info("旧格式蓝图（绝对坐标）已按包围盒平移回来：" +
                    plan.SrcOffsetX.ToString("0.##", CultureInfo.InvariantCulture) + ", " +
                    plan.SrcOffsetZ.ToString("0.##", CultureInfo.InvariantCulture));
        }

        /// <summary>下标 → 资产条目；越界或 -1 都算「没有」，绝不回退到 0 号资产（那是 0.7.0 之前的坑）。</summary>
        private static CaptureAsset Resolve(Plan plan, int asset)
        {
            if (asset < 0 || asset >= plan.Assets.Count) return null;
            return plan.Assets[asset];
        }

        // ---------------- 收尾 ----------------

        /// <summary>投喂器跑完了会回来报结果（成功/失败都算跑完）。</summary>
        public static void Finish(string phase, string detail, int queued, int skipped, int undoCount)
        {
            bool preview = s_preview != 0;
            lock (s_gate)
            {
                s_state = new State
                {
                    Phase = phase,
                    BpId = s_state == null ? string.Empty : s_state.BpId,
                    Detail = detail ?? string.Empty,
                    PlanTotal = s_state == null ? 0 : s_state.PlanTotal,
                    Queued = queued,
                    Skipped = skipped,
                    // 预览**不许**留「撤销」那颗按钮：撤销那条路是共用的，但预览的收口是 ESC/退出，
                    // 界面上同时摆两种退出方式只会让人不确定按下去是哪个。
                    CanUndo = !preview && phase == "done" && undoCount > 0,
                    UndoCount = undoCount,
                    Previewing = preview,
                };
                if (phase != "busy") s_plan = null;
            }
            Interlocked.Exchange(ref s_running, 0);
            // 计数只算真套用：预览的东西不进存档，算一次套用就是给那张蓝图刷数据（需求 4 的口径）。
            // undo 那一支传来的 undoCount 恒为 0（结算处写死的），所以它也不会被算成一次套用 —— 撤销不该加分。
            if (phase == "done" && !preview && undoCount > 0 && s_state != null)
            {
                CatalogService cs = CatalogService.Instance;
                if (cs != null) cs.RecordApply(s_state.BpId);      // 需求 4：真落进存档那一次才算一次套用
            }
            Systems.UI.BlueprintHubUISystem.BumpIfAny();
        }

        /// <summary>撤销这次套用：让投喂器把我们造出来的那批实体交回游戏的拆除管线。</summary>
        public static void UndoLast()
        {
            State s = Snapshot;
            if (!s.CanUndo && s.UndoCount <= 0) { Set("failed", s.BpId, "nothing-to-undo"); return; }
            if (Interlocked.CompareExchange(ref s_running, 1, 0) != 0) return;
            Set("busy", s.BpId, "undo");
            Systems.Apply.BlueprintHubApplySystem.BeginUndo();
        }

        /// <summary>已经投喂出去多少（投喂器每帧回报一次，界面那句「正在套用 N/M」用它）。</summary>
        public static void Progress(int queued, int skipped)
        {
            lock (s_gate)
            {
                State old = s_state;
                s_state = new State
                {
                    Phase = "busy",
                    BpId = old.BpId,
                    Detail = old.Detail,
                    PlanTotal = old.PlanTotal,
                    Queued = queued,
                    Skipped = skipped,
                    CanUndo = false,
                    UndoCount = old.UndoCount,
                    Previewing = old.Previewing,
                };
            }
        }

        private static void Set(string phase, string bpId, string detail)
        {
            lock (s_gate)
            {
                s_state = new State
                {
                    Phase = phase,
                    BpId = bpId ?? string.Empty,
                    Detail = detail ?? string.Empty,
                    PlanTotal = s_state == null ? 0 : s_state.PlanTotal,
                    Queued = s_state == null ? 0 : s_state.Queued,
                    Skipped = s_state == null ? 0 : s_state.Skipped,
                    // 预览标记取自 s_preview（那是这一轮的身份，不随相位变）：
                    // 预览跑到失败那一支时界面还得说「退出预览」，不能突然变成套用的话术。
                    Previewing = s_preview != 0,
                };
            }
        }

        /// <summary>模组卸载 / 退出游戏：在飞的计划作废，投喂器下一帧看到世代号不对就停手（需求 9）。</summary>
        public static void CancelAll()
        {
            Interlocked.Increment(ref s_gen);
            Interlocked.Exchange(ref s_running, 0);
            Interlocked.Exchange(ref s_preview, 0);
            lock (s_gate) { s_plan = null; s_state = new State(); }
        }

        public static int Generation { get { return Volatile.Read(ref s_gen); } }
    }
}
