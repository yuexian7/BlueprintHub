using System;
using System.Globalization;
using BlueprintHub.Bpc;
using BlueprintHub.Workshop;
using Colossal.UI.Binding;
using Game.UI.InGame;
using Unity.Entities;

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
        /// 只有「选中的是一个市辖区」时才亮起来：visible 是基类交给 Visible() 的开关，
        /// Destroyed / OutsideConnection / UnderConstruction / Upgrade 四种情形基类已经替我们挡掉了。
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
                bool isDistrict = false;
                try { isDistrict = e != Entity.Null && EntityManager.HasComponent<Game.Areas.District>(e); }
                catch (Exception ex) { m_AreaKeyErr = ex.GetType().Name; }

                if (!isDistrict)
                {
                    visible = false;
                    UploadService.ReadyDistrict = Entity.Null;   // 选中的不是区：上传目标清空，按钮也不会出现
                    m_AreaEntity = Entity.Null;
                    m_AreaRing = -1;
                    return;
                }
                UploadService.ReadyDistrict = e;
                visible = JsHookOk;

                try { m_Name = m_NameSystem != null ? (m_NameSystem.GetRenderedLabelName(e) ?? string.Empty) : string.Empty; }
                catch (Exception) { m_Name = string.Empty; }

                m_HasArea = false;
                m_AreaU = 0L;
                if (!EntityManager.HasBuffer<Game.Areas.Node>(e)) return;

                DynamicBuffer<Game.Areas.Node> ring = EntityManager.GetBuffer<Game.Areas.Node>(e, true);
                int n = ring.Length;
                if (n < 3) { m_AreaEntity = e; m_AreaRing = n; return; }

                Unity.Mathematics.float3 first = ring[0].m_Position;
                if (m_AreaEntity == e && m_AreaRing == n && m_AreaKeyX == (double)first.x && m_AreaKeyZ == (double)first.z)
                {
                    m_HasArea = true;          // 同一条环：面积没变，上一轮的结果继续用，一次算术都不跑
                    return;
                }

                double a = 0d;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    Unity.Mathematics.float3 pi = ring[i].m_Position;
                    Unity.Mathematics.float3 pj = ring[j].m_Position;
                    a += (double)pi.x * (double)pj.z - (double)pj.x * (double)pi.z;
                }
                m_AreaU = CatalogKit.U((long)Math.Round(Math.Abs(a) * 0.5d));
                m_HasArea = true;
                m_AreaEntity = e;
                m_AreaRing = n;
                m_AreaKeyX = (double)first.x;
                m_AreaKeyZ = (double)first.z;
            }
            catch (Exception ex)
            {
                m_HasArea = false;
                m_AreaKeyErr = ex.GetType().Name;
                // 只报第一次：这一段每帧都可能跑到，刷屏本身就是性能问题
                if (m_HasWarned == false)
                {
                    m_HasWarned = true;
                    BlueprintHubMod.log.Warn("DistrictUploadSection.OnProcess: " + ex.GetType().Name + " " + ex.Message);
                }
            }
        }

        private bool m_HasWarned;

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
