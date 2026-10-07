using System;
using System.Globalization;
using BlueprintHub.Bpc;
using BlueprintHub.Workshop;
using Colossal.UI.Binding;
using Game.UI.InGame;
using Unity.Entities;
using UnityEngine.Scripting;   // [Preserve]：OnUpdate 由游戏的 PerformUpdate 反射式调到基类虚方法，跟内置 section 同一标注

namespace BlueprintHub.Systems.UI
{
    /// <summary>
    /// 市辖区面板底部那一排里的「上传蓝图」条目（需求 2）。
    ///
    /// 官方做法，零 Harmony：继承 <c>Game.UI.InGame.InfoSectionBase</c> 并把自己
    /// <c>AddBottomSection(...)</c> 进 <c>SelectedInfoUISystem</c>。
    /// FACT（research/dumps/Game_UI_InGame_SelectedInfoUISystem.cs）：
    ///  · <c>public void AddBottomSection(ISectionSource section)</c>（:255）—— 底部那一排正是 ActionsSection（删除键）所在的 footer；
    ///  · <c>public Entity selectedEntity</c>（:111）与 <c>selectedPrefab</c>（:113）是选中项的唯一入口；
    ///  · InfoSectionBase.Write() 用 <c>writer.TypeBegin(GetType().FullName)</c> 把自己交出去
    ///    （research/dumps/Game_UI_InGame_InfoSectionBase.cs:123-140）⇒ 前端必须用**本类全名**当键注册组件：
    ///    moduleRegistry.extend("game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx",
    ///    "selectedInfoSectionComponents", m =&gt; ({...m, "BlueprintHub.Systems.UI.DistrictUploadSection": Comp}))
    ///    —— 这条键名口径有已上架模组 AdvancedBuildingControl 的同款用法可对照（它的 .mjs 里就是 map["AdvancedBuildingControl.Systems.SIP_ABC"]）。
    ///
    /// 本文件只搬数据与状态，不产出任何玩家可见句子（句子全在 Locale.cs 的 DUPLOAD_* 词条里）。
    /// </summary>
    public sealed partial class DistrictUploadSection : InfoSectionBase
    {
        /// <summary>前端注册组件用的键 = 本类全名。改类名/命名空间必须同时改 UI/src/district.tsx。</summary>
        public const string kTypeName = "BlueprintHub.Systems.UI.DistrictUploadSection";

        /// <summary>
        /// 上传视图（0.5.5 需求 4）要画的三样：区名 / 面积 u / 区界轮廓。
        /// 轮廓在 OnProcess 里顺带算（它本来就要遍历整条环算面积），按包围盒归一到 0..1000 并保持长宽比，
        /// 超过 128 点就抽稀 —— 前端只拿一条 "x,y;x,y" 的串画 SVG，不再碰 ECS。
        /// 缓存键与面积共用同一组（实体 + 环长 + 首点坐标），区界没动就一个字符都不重算。
        /// </summary>
        public static string ReadyName = string.Empty;
        public static long ReadyAreaU;
        public static string ReadyRingPts = string.Empty;

        /// <summary>
        /// 前端那条 moduleRegistry.extend 到底挂上没有（由 Cmd "hookok|0|1" 回报）。
        /// 默认 true = 没听到回报就按 0.4.0 的老行为画；**只有明确听到 0 才关掉 visible**：
        /// 因为 C# 写了这个 section 而 JS 里没有对应组件，游戏的 selectedInfoSectionComponents[type] 会取到
        /// undefined，React 拿到 undefined 当组件用 = 控制台一条报错。玩家没装齐前端时不该有报错（需求 9）。
        /// </summary>
        public static bool JsHookOk = true;

        private string m_Name = string.Empty;
        private long m_AreaU;
        private bool m_HasArea;

        // 面积缓存的三个键（需求 8：OnProcess 会被 SelectedInfoUISystem 反复触发，不能每次都算一边）
        private Entity m_AreaEntity = Entity.Null;
        private int m_AreaRing = -1;
        private double m_AreaKeyX = double.NaN;
        private double m_AreaKeyZ = double.NaN;
        private string m_AreaKeyErr = string.Empty;

        protected override string group
        {
            get { return "BlueprintHub"; }
        }

        protected override void Reset()
        {
            m_Name = string.Empty;
            m_AreaU = 0L;
            m_HasArea = false;
            m_AreaEntity = Entity.Null;
            m_AreaRing = -1;
            m_AreaKeyX = double.NaN;
            m_AreaKeyZ = double.NaN;
        }

        /// <summary>
        /// **0.7.0 修的那条死锁**：`visible` 必须在这里设，不能留在 OnProcess 里。
        ///
        /// FACT（ilspycmd 反编译 Game.dll，逐字对照）：
        ///  · `InfoSectionBase.PerformUpdate()` = `OnPreUpdate(); if (m_Dirty) { Reset(); Update(); if (Visible()) OnProcess(); }`
        ///    —— OnProcess 被 Visible() 挡着；
        ///  · `Visible()` 的第一个条件就是 `visible`，而它是 `public bool visible { get; protected set; }` 自动属性，
        ///    **默认 false**，基类没有任何地方替我们置真；
        ///  · 游戏自己的 section 全都在 OnUpdate 里置它：`Game.UI.InGame.LevelSection.OnUpdate()` 第 135 行
        ///    `base.visible = Visible(); if (base.visible) {...采样...}`。
        /// 我们 0.4.0~0.6.0 只在 OnProcess 里写 `visible = ...` ⇒ 永远进不去 ⇒ <c>Write()</c> 走
        /// `writer.WriteNull()` ⇒ 游戏渲染器 `XU` 里 `if (item == null) return;` 静默跳过。
        /// 这一条把作者看到的现象整个解释完了：**没有按钮、也没有报错**。组件名对不上才会红底黄字
        /// （`Unknown element type …`），而实机从来没红过 —— 说明前端钩子（日志那句"挂上了"）一直是好的，
        /// 坏的是数据根本没送出去。
        ///
        /// 顺带修掉同源的第二个洞：「选中的不是区」那段清理以前也在 OnProcess 里，于是永远不跑 ——
        /// 玩家从市辖区切到建筑/车辆时，<c>UploadService.ReadyDistrict</c> 会留在上一个区上。
        /// 这一段每帧都可能跑，所以只做一次 HasComponent 判定，不碰 buffer（采样仍在 OnProcess）。
        /// 整段包 try：游戏的 PerformUpdate 不 catch（FACT：SelectedInfoUISystem.cs:554）。
        /// </summary>
        [Preserve]
        protected override void OnUpdate()
        {
            try
            {
                Entity e = selectedEntity;
                bool isDistrict = false;
                try { isDistrict = e != Entity.Null && EntityManager.HasComponent<Game.Areas.District>(e); }
                catch (Exception ex) { WarnOnce("OnUpdate", ex); isDistrict = false; }

                if (!isDistrict)
                {
                    visible = false;
                    UploadService.ReadyDistrict = Entity.Null;   // 切走选中项：上传目标立刻清空
                    ReadyName = string.Empty;
                    ReadyAreaU = 0L;
                    ReadyRingPts = string.Empty;
                    return;
                }
                UploadService.ReadyDistrict = e;
                // 前端没挂上组件时干脆不送（需求 9）：C# 送了而 JS 没有对应组件 = 红底 Unknown element
                visible = JsHookOk;
            }
            catch (Exception ex) { WarnOnce("OnUpdate", ex); visible = false; }
        }

        /// <summary>异常只报第一次：这一段跟着面板刷新反复跑，刷屏本身就是性能问题。</summary>
        private void WarnOnce(string where, Exception ex)
        {
            if (m_HasWarned) return;
            m_HasWarned = true;
            BlueprintHubMod.log.Warn("DistrictUploadSection." + where + ": " + ex.GetType().Name + " " + ex.Message);
        }

        /// <summary>
        /// 采样：区名 / 面积 u / 区界轮廓。跑到这里就说明 <see cref="OnUpdate"/> 已经判定「选中的是个市辖区」
        /// 且 Visible() 通过（Destroyed / OutsideConnection / UnderConstruction / Upgrade 四种情形基类替我们挡掉）。
        /// 0.7.0 起这里**不再写 visible** —— 开关只有 OnUpdate 一个写者，两处写同一个标志迟早再打架。
        ///
        /// 0.5.0 需求 8 改的两处（行为等价，只是不再产生垃圾）：
        ///  · 原来每次 OnProcess 都 `new double[n]` 两份并把整条环复制进去再算鞋带公式 ——
        ///    SelectedInfoUISystem 在选中项没变时也会重新 Process 这个条目，等于只要市辖区面板开着就在
        ///    连续制造 Gen0 垃圾。现在直接遍历 buffer，零分配；
        ///  · 结果按 (实体, 环长, 首顶点坐标) 缓存：区界被改动时这三项必然有一项变（加/删节点改长度，
        ///    挪节点改坐标），所以缓存不会把旧面积留在界面上。
        /// 整段包 try：这一段跑在游戏的 PerformUpdate 里，而它**不 catch**（FACT：
        /// research/dumps/Game_UI_InGame_SelectedInfoUISystem.cs:554），我们抛出去就是整块信息面板报错。
        /// </summary>
        protected override void OnProcess()
        {
            try
            {
                Entity e = selectedEntity;

                try { m_Name = m_NameSystem != null ? (m_NameSystem.GetRenderedLabelName(e) ?? string.Empty) : string.Empty; }
                catch (Exception) { m_Name = string.Empty; }
                ReadyName = m_Name;

                m_HasArea = false;
                m_AreaU = 0L;
                if (!EntityManager.HasBuffer<Game.Areas.Node>(e)) return;

                DynamicBuffer<Game.Areas.Node> ring = EntityManager.GetBuffer<Game.Areas.Node>(e, true);
                int n = ring.Length;
                if (n < 3) { m_AreaEntity = e; m_AreaRing = n; ReadyAreaU = 0L; ReadyRingPts = string.Empty; return; }

                Unity.Mathematics.float3 first = ring[0].m_Position;
                if (m_AreaEntity == e && m_AreaRing == n && m_AreaKeyX == (double)first.x && m_AreaKeyZ == (double)first.z)
                {
                    m_HasArea = true;          // 同一条环：面积没变，上一轮的结果继续用，一次算术都不跑
                    ReadyAreaU = m_AreaU;
                    return;
                }

                double a = 0d;
                double minX = double.MaxValue, maxX = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    Unity.Mathematics.float3 pi = ring[i].m_Position;
                    Unity.Mathematics.float3 pj = ring[j].m_Position;
                    a += (double)pi.x * (double)pj.z - (double)pj.x * (double)pi.z;
                    double x = (double)pi.x, z = (double)pi.z;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (z < minZ) minZ = z;
                    if (z > maxZ) maxZ = z;
                }
                m_AreaU = CatalogKit.U((long)Math.Round(Math.Abs(a) * 0.5d));
                m_HasArea = true;
                m_AreaEntity = e;
                m_AreaRing = n;
                m_AreaKeyX = (double)first.x;
                m_AreaKeyZ = (double)first.z;
                ReadyAreaU = m_AreaU;
                ReadyRingPts = BuildRingPts(ring, n, minX, maxX, minZ, maxZ);
            }
            catch (Exception ex)
            {
                m_HasArea = false;
                m_AreaKeyErr = ex.GetType().Name;
                WarnOnce("OnProcess", ex);      // 只报第一次：这一段跟着面板刷新反复跑，刷屏本身就是性能问题
            }
        }

        private bool m_HasWarned;

        /// <summary>
        /// 区界轮廓 → "x,y;x,y;…"（0..1000，保持长宽比，短轴居中）。
        /// 超过 128 点按步长抽稀：轮廓只是给玩家看「这块地是什么形状」，不是拿去做几何计算的。
        /// 全在 try 里：这一段跑在游戏的 PerformUpdate 里，它不 catch。
        /// </summary>
        private static string BuildRingPts(DynamicBuffer<Game.Areas.Node> ring, int n,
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
                int stride = n > 128 ? (n + 127) / 128 : 1;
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

        /// <summary>
        /// 属性表：全部先在 try 里取成局部变量，再一次性写出去。
        /// 原因（需求 9）：OnWriteProperties 跑在基类 Write() 的 TypeBegin 之后，
        /// 中途抛异常会把整块 bottomSections 的 JSON 截断 —— 玩家看到的就不是「我们的条目没了」，
        /// 而是整个区面板坏掉。取值失败最多是让某个字段为空串。
        /// </summary>
        public override void OnWriteProperties(IJsonWriter writer)
        {
            string phase = string.Empty, detail = string.Empty, path = string.Empty, bpId = string.Empty;
            string missing = "0", bytes = "0", areaU = string.Empty;
            string loggedIn = "0";
            try
            {
                phase = UploadService.PhaseName ?? string.Empty;
                detail = UploadService.Detail ?? string.Empty;
                path = UploadService.DraftPath ?? string.Empty;
                bpId = UploadService.BpId ?? string.Empty;
                missing = UploadService.MissingCount.ToString(CultureInfo.InvariantCulture);
                bytes = UploadService.TotalBytes.ToString(CultureInfo.InvariantCulture);
                areaU = m_HasArea ? m_AreaU.ToString(CultureInfo.InvariantCulture) : string.Empty;
                loggedIn = Platform.AccountKit.LoggedIn ? "1" : "0";
            }
            catch (Exception ex)
            {
                if (!m_HasWarned) { m_HasWarned = true; BlueprintHubMod.log.Warn("DistrictUploadSection.read: " + ex.GetType().Name); }
            }

            try
            {
                writer.PropertyName("type"); writer.Write("district-upload");
                writer.PropertyName("districtName"); writer.Write(m_Name ?? string.Empty);
                writer.PropertyName("areaU"); writer.Write(areaU);
                writer.PropertyName("phase"); writer.Write(phase);
                writer.PropertyName("detail"); writer.Write(detail);
                writer.PropertyName("draftPath"); writer.Write(path);
                writer.PropertyName("bpId"); writer.Write(bpId);
                writer.PropertyName("missing"); writer.Write(missing);
                writer.PropertyName("bytes"); writer.Write(bytes);
                writer.PropertyName("loggedIn"); writer.Write(loggedIn);
            }
            catch (Exception ex)
            {
                if (!m_HasWarned) { m_HasWarned = true; BlueprintHubMod.log.Warn("DistrictUploadSection.write: " + ex.GetType().Name); }
            }
        }
    }
}
