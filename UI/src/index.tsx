import React from "react";
import { ModRegistrar } from "cs2/modding";
import * as Modding from "cs2/modding";
import { C, IconBack, IconClose, LAUNCHER_GLYPH_SRC } from "./icons";
import { avatarColor, cmd, useUiState, type UiState } from "./api";
import { BrowseBody } from "./browse";
import { DetailBody } from "./detail";
import { ProfileBody } from "./profile";
import { UploadBody } from "./upload";
/**
 * 市辖区面板的条目映射表（游戏自己的模块路径与导出名）—— 唯一出处在 district.tsx，
 * 那颗按钮的兜底路（我们的键）与主路（游戏的 ActionsSection 键）写的是**同一张 map**，
 * 两边各存一份路径字符串就会在游戏改内部结构时只改到一边。
 */
import {
  DistrictUploadSectionView, DISTRICT_SECTION_TYPE, DistrictFallbackHint, attachActionRow,
  SECTIONS_PATH, SECTIONS_EXPORT,
} from "./district";
import { useT } from "./l10n";
import * as GameUI from "cs2/ui";

/**
 * 蓝图工坊面板外壳。四个挂载点：
 *   GameTopLeft → 入口方块（官方组件 FloatingButton，theme 就是原版的 .button_ke4）
 *   Game        → 面板本体
 *   selectedInfoSectionComponents → 兜底：市辖区面板里我们自己那一行（需求 1 的第二条腿）
 *   ActionsSection               → 需求 1 的主路：把按钮并进「拆除」那一排最右边
 * 四处各自渲染同一份 C# 状态，不做本地镜像 —— 谁都不许自己攒数据。
 *
 * 槽位（FACT，运行时从游戏 bundle 里数出来的 ModdingHook 名字，共 8 个）：
 * Menu / Editor / Game / GameTopLeft / GameTopRight / GameBottomLeft / GameBottomRight / UniversalModMenu。
 * 官方模板的 .d.ts 少写了 GameBottomLeft —— 以 bundle 为准（0.4.0 复核）。
 */

// 原版组件库是 window["cs2/ui"]（webpack externals）。拿不到时退成自画的同款方块，
// 而不是让入口凭空消失 —— 游戏的模块 loader 会静默吞掉顶层抛错，这一层降级是本模组唯一的报警面。
let GameButton: React.ComponentType<Record<string, unknown>> | null = null;
let GameFloatingButton: React.ComponentType<Record<string, unknown>> | null = null;
let GameTooltip: React.ComponentType<Record<string, unknown>> | null = null;
try {
  const ui: any = GameUI;
  if (ui) {
    if (ui.Button) GameButton = ui.Button as React.ComponentType<Record<string, unknown>>;
    if (ui.FloatingButton) GameFloatingButton = ui.FloatingButton as React.ComponentType<Record<string, unknown>>;
    if (ui.Tooltip) GameTooltip = ui.Tooltip as React.ComponentType<Record<string, unknown>>;
  }
} catch (e) {
  console.warn("[BlueprintHub] cs2/ui unavailable", e);
}

/**
 * 右上角那颗账号按钮（0.8.0 需求 8）。
 *
 * 已登录 = **纯色底 + 署名首字母大写**，颜色由署名哈希出来（api.avatarColor，和卡片脚注那个
 * 小头像同一个函数，所以同一个人在列表里和顶栏上一定是同一个颜色）。
 * 平台头像整条不取了：0.5.5 那版是「读不到就退回随包的 BlueprintHub_Avatar.svg」，实机看下来
 * 结果是所有人未登录/读不到时都是同一张图 —— 那张图既不表示身份，也占着一个随包资源。
 * 现在这颗由署名直接画出来，**所有客户端画法语完全一致**，不露任何账号信息（需求 1 的硬约束）。
 *
 * 未登录 = 还是一颗「登录」文字按钮（需求 8 点名要保持原样），点它走平台登录面板。
 */
const AccountButton = ({ st, tip }: { st: UiState; tip: string }) => {
  const t = useT();
  const acc = st.account;
  const nick = (acc && acc.author) || "";
  if (!acc || !acc.loggedIn) {
    return (
      <div className="bph-login-box" title={t("ACCOUNT_LOGIN_TIP")} onClick={() => cmd("account")}>
        <span>{t("ACCOUNT_LOGIN")}</span>
      </div>
    );
  }
  return (
    <div className="bph-avatar" style={{ background: avatarColor(nick || acc.authorId || "") }}
      title={tip} onClick={() => cmd("profile")}>
      <span>{(nick || acc.authorId || "?").substr(0, 1).toUpperCase()}</span>
    </div>
  );
};

const Header = ({ st }: { st: UiState }) => {
  const t = useT();
  const acc = st.account;
  const inView = st.view && st.view !== "list";
  return (
    <div className="bph-head">
      {/* v0.11.0 需求 10：顶栏图标与左上角入口方块用**同一份图**（coui://ui-mods/images/…svg），
          不再各画各的 —— 作者点名「左上角那颗和面板里那个对不上」。
          0.10.0 的「测试数据」标签整条撤掉（作者定案：正式版不挂状态标签），dev 字段不再上屏。 */}
      <img className="bph-logo" src={LAUNCHER_GLYPH_SRC} alt="" />
      <span className="bph-title">{t(st.titleSlug)}</span>
      {st.modVersion ? <span className="bph-ver">v{st.modVersion}</span> : null}
      <div className="bph-spacer" />
      {st.hotkey ? <span className="bph-hint">{t("HOTKEY_TIP", { key: st.hotkey })}</span> : null}
      {/* 需求 3：右上角那颗 = 账号。未登录 → 登录；已登录 → 进**本模组**的个人页（不再跳平台页，需求 4）。
          文字一律包在 <span> 里：Cohtml 的 flex 容器对「裸文本节点」排布不可靠，0.4.0 那颗按钮就是这么空着的。 */}
      {/* 需求 5（v0.11.0）：这颗是**回来源视图**（个人页 → 草稿 → 表单 → 返回 = 回个人页），
          判据在 C# 的 m_ReturnView，这里只负责画。
          单独一个类名 bph-hbtn-back：verify-ui 要点准它（旁边那颗关闭按钮也是 bph-hbtn，
          只写 .bph-hbtn 的话 clickN 会点到谁全看 DOM 顺序 —— 需求 4 撤掉详情底部那颗「返回」之后，
          这一颗是玩家唯一的退路，断言必须钉得住它）。 */}
      {inView
        ? <div className="bph-hbtn bph-hbtn-back" title={t("BTN_BACK")} onClick={() => cmd("back")}><IconBack size={16} /></div>
        : null}
      {!inView ? <span className="bph-share">{t("UPLOAD_HINT")}</span> : null}
      <AccountButton st={st} tip={t("ACCOUNT_PROFILE_TIP")} />
      <div className="bph-hbtn" title={t("BTN_CLOSE")} onClick={() => cmd("close")}>
        <IconClose size={16} />
      </div>
    </div>
  );
};

/**
 * 二次确认那一层（需求 9：退出登录必须确认）。
 *
 * 文案与「要不要执行」全在 C# 那侧（`logout` 先 AskConfirm 再等 `confirm`），
 * 所以这一层只管画两个按钮，不自己决定什么时候出现 —— 面板换了视图也不会残留一个没人取消的弹窗。
 * 遮罩与那两个下拉用的是同一套做法（position:fixed 一层透明 div + 上面 z-index 更高的卡片），
 * blur 事件在 Cohtml 里时序不稳，0.3.x 起这条已经实测确认。
 */
const ConfirmLayer = ({ st }: { st: UiState }) => {
  const t = useT();
  const c = st.confirm;
  if (!c || !c.id) return null;
  return (
    <div className="bph-modal">
      <div className="bph-modal-card">
        <div className="bph-modal-title">{t(c.titleSlug)}</div>
        <div className="bph-modal-body">{t(c.bodySlug)}</div>
        <div className="bph-modal-foot">
          <button type="button" className="bph-btn" onClick={() => cmd("confirmno")}>
            <span>{t("CONFIRM_NO")}</span>
          </button>
          <div className="bph-spacer" />
          <button type="button" className="bph-btn bph-btn-danger" onClick={() => cmd("confirm", c.id)}>
            <span>{t("CONFIRM_YES")}</span>
          </button>
        </div>
      </div>
    </div>
  );
};

/**
 * toast 的那一条。kind 是 C# 给的（ok / warn / error），这里查表得到**完整类名**：
 * 0.7.0 之前是 "bph-toast" + "-err" 这样拼出来的，拼出来的半截字符串在 CSS 与代码两边都搜不到，
 * 结果「NICK_IO 明明发了 warn，界面却没有红色」查了半天 —— 前端认的字面量是 bph-toast-err，
 * C# 当时发的却是 "warn"。表在这里，两边对不对得上是一眼能看出来的事。
 */
const TOAST_CLASS: { [kind: string]: string } = {
  error: "bph-toast bph-toast-err",
  warn: "bph-toast bph-toast-warn",
  ok: "bph-toast bph-toast-ok",
};

const Toast = ({ st }: { st: UiState }) => {
  const t = useT();
  if (!st.toast || !st.toast.slug) return null;
  const cls = TOAST_CLASS[st.toast.kind] || "bph-toast";
  return <div key={st.toast.id} className={cls}>{t(st.toast.slug)}</div>;
};

/**
 * v0.13.0 需求 8：**预览时的底部提示条**（作者原话：「预览时在游戏界面下方显示
 * 『右键返回——预览仅显示资产，不支持显示地形、水流等变化。如需套用请先下载。』」）。
 *
 * 为什么单独一个根挂在 `Game` 槽里、而不是画在面板里：预览期间**面板是关着的**
 * （`SetVisible(false)` 让玩家看真实游戏画面），面板那棵树 `display:none`，里面画什么都看不见。
 * 所以这一条必须与面板并列、自己判断该不该出现（`st.previewing` 由 C# 顶层发）。
 *
 * 位置用 `position:fixed` 贴屏幕底部居中：作者说的是「游戏界面下方」，不是面板下方。
 * 面板那条 `.bph-root` 是 `pointer-events:none`（只在面板本体上开启），这一条同样不吃点击 ——
 * 预览期间玩家的右键要落到游戏里（那是退出预览的方式），被我们截住就退不出去了。
 */
const PreviewHint = ({ st }: { st: UiState }) => {
  const t = useT();
  if (!st.previewing) return null;
  return (
    <div className="bph-prevhint">
      <span>{t("PREVIEW_HINT")}</span>
    </div>
  );
};

const Panel = () => {
  const st = useUiState();
  const t = useT();
  // 0.9.0 需求 4：关面板**不再把这棵树卸掉**。以前这里写的是 `if (!st.visible) return null`，
  // 后果是「关掉面板」= 整棵 React 子树销毁 = 上传表单里刚打的名称、简介、已选的截图全没了 ——
  // 玩家中途关一次面板就得从头再填一遍（他点名的数据丢失）。
  // 现在改成 display:none 藏起来：Cohtml 对 display:none 的子树不做布局也不绘制（不占每帧开销，
  // 性能红线不动），但组件还挂着 → 视图、输入框内容、截图清单全部原地留着，再开还是那一屏。
  // 透明度就是玩家在那根滑条上看到的数：0% = 背景完全透明，不做「其实最少还有 20%」这种小动作
  const alpha = Math.max(0, Math.min(1, st.opacity));
  const a = alpha.toFixed(3);
  const view = st.view || "list";
  return (
    // 根**一直显示**，藏的是里面那块面板 —— 因为预览期间面板要关掉、而底部那条提示要留着。
    // 面板关着时它仍然 `display:none`（Cohtml 对 display:none 的子树不布局不绘制，性能红线不动），
    // 只是这一层壳从「整个根都不画」变成「只不画面板」。
    <div className="bph-root" style={{ display: st.visible || st.previewing ? "block" : "none" }}>
      <div
        className="bph-panel"
        style={{
          display: st.visible ? "flex" : "none",
          background: "linear-gradient(180deg, rgba(23,34,47," + a + ") 0%, rgba(18,26,38," + a + ") 100%)",
        }}
      >
        <Header st={st} />
        {/* 视图由 C# 说了算（前端不留第二份状态）：详情 / 个人页 / 上传 / 列表 */}
        {view === "detail"
          ? <DetailBody st={st} t={t} />
          : view === "profile"
            ? <ProfileBody st={st} t={t} />
            : view === "upload"
              ? <UploadBody />
              : <>
                <DistrictFallbackHint />
                <BrowseBody st={st} t={t} />
              </>}
        <ConfirmLayer st={st} />
        <Toast st={st} />
      </div>
      {/* v0.13.0 需求 8：预览时屏幕底部那条提示（面板关着也看得见） */}
      <PreviewHint st={st} />
    </div>
  );
};

/**
 * 左上角入口方块。三处都是照游戏自己的做法来的（证据见 README「入口方块为什么长这样」）：
 *  · 位置**不用模组自己算**：GameTopLeft 的容器 .info-menu-layout 是 position:absolute;top/left:10rem
 *    的 display:flex 行，且 `>*{margin:0 6rem 6rem 0}` —— 官方方块和所有模组的方块都在这一行里自动排。
 *    0.3.0 之所以和 Road Builder / Write Everywhere 叠在一起，是因为我方块里塞了一个
 *    `width:100%;height:100%` 的涂色 span（mask 没生效 → 变成实心白块），方块本身又没有
 *    flex:0 0 auto 保护 → 被当成可伸缩、可撑破的内容。现在：外层只管占位（不伸不缩），
 *    尺寸由官方 .button_ke4 决定，图案交给 Button 的 src（缺图时官方占位图顶上，最差是蓝底无图案）。
 *  · 组件优先用官方 FloatingButton（= Button + tinted + floating theme），拿不到再退 Button
 *    variant="floating"，连 cs2/ui 都没有才自画同款。
 */
const Launcher = () => {
  const st = useUiState();
  const t = useT();
  if (st.visible) return null;               // 面板开着就不占左上角的位置
  const tip = st.hotkey ? t("HOTKEY_TIP", { key: st.hotkey }) : t("PANEL_TITLE");
  const open = () => cmd("open");
  let tile: React.ReactElement;
  if (GameFloatingButton) {
    tile = <GameFloatingButton src={LAUNCHER_GLYPH_SRC} onSelect={open} />;
  } else if (GameButton) {
    tile = <GameButton variant="floating" src={LAUNCHER_GLYPH_SRC} onSelect={open} />;
  } else {
    tile = <div className="bph-launch" onClick={open}><img className="bph-launch-img" src={LAUNCHER_GLYPH_SRC} alt="" /></div>;
  }
  const inner = GameTooltip ? <GameTooltip tooltip={tip}>{tile}</GameTooltip> : tile;
  return <div className="bph-toggle">{inner}</div>;
};

/**
 * 市辖区面板的条目映射表（游戏自己的模块路径）。
 * FACT（官方研究语料 CitiesSkylinesModding/agents-plugins, frontend-and-injection.md）：
 *  · 这张 map 在 source.js:127539-127544，「加一个键 = 多一个 section」；
 *  · `extend` 的实现只是 `override(path, name, cb(current))`（:13422），而**导出被读过一次就是值，
 *    不是订阅**（:1341 的 composition finding）—— 面板模块若在自己初始化时拿走了这张 map 的引用，
 *    我们返回一个**副本**就等于把键写进了没人看的对象：extend 成功、无报错、section 不出现。
 *    0.5.0 实机正是这个症状（Player.log 无错、BlueprintHub.log 里 section 已注册、按钮就是没有）。
 *  · 语料里七个上架模组（Anarchy / Recolor / Platter / InfoLoom / Time2Work …）的回调都是
 *    **原地改 input 再 return input**；TransitTimetables 更进一步直接 getModule 拿活 map 写键。
 * 所以这里两条腿都走：先拿活 map 原地写键，再 extend 一次（回调同样原地改、返回同一个对象），
 * 最后读回 map 验一遍，把真实结果报给 C#（hookok），不再靠「extend 没抛」猜。
 */
/** 挂上去成不成，一定要回告 C#：不然 hooks.districtSection 会报假阳性，玩家点了按钮找不到入口。 */
function attachDistrictSection(registry: any): boolean {
  const Comp = (props: any) => <DistrictUploadSectionView {...(props || {})} />;
  const writeInto = (map: any): boolean => {
    if (!map || typeof map !== "object") return false;
    map[DISTRICT_SECTION_TYPE] = Comp;                 // 原地写：面板手里那份引用也看得见
    return map[DISTRICT_SECTION_TYPE] === Comp;
  };
  // ① 活 map 直写（registry.get 抛的是字符串不是 Error，catch 里别读 .message）
  try {
    const mod: any = registry && registry.registry && typeof registry.registry.get === "function"
      ? registry.registry.get(SECTIONS_PATH) : null;
    if (mod && writeInto(mod[SECTIONS_EXPORT])) return true;
  } catch (e) { console.warn("[BlueprintHub] live map write failed", e); }
  // ② cs2/modding 的 getModule 兜底（TransitTimetables 的写法）。
  //    用 namespace import 再取成员：cs2/modding 是 window external，直接解构会在模块顶层抛错，
  //    而游戏 loader 会静默吞掉顶层抛错（整个模组 UI 消失）。
  try {
    const gm: any = (Modding as any).getModule;
    if (typeof gm === "function" && writeInto(gm(SECTIONS_PATH, SECTIONS_EXPORT))) return true;
  } catch (e) { console.warn("[BlueprintHub] getModule write failed", e); }
  // ③ extend 兜底：回调原地改并返回**同一个对象**（语料七个模组的口径），绝不返回副本
  try {
    if (!registry || typeof registry.extend !== "function") return false;
    registry.extend(SECTIONS_PATH, SECTIONS_EXPORT, (orig: any) => {
      const map: any = orig && typeof orig === "object" ? orig : {};
      map[DISTRICT_SECTION_TYPE] = Comp;
      return map;
    });
    const mod: any = registry.registry && registry.registry.get(SECTIONS_PATH);
    return !!(mod && mod[SECTIONS_EXPORT] && mod[SECTIONS_EXPORT][DISTRICT_SECTION_TYPE] === Comp);
  } catch (e) {
    console.warn("[BlueprintHub] extend selectedInfoSectionComponents failed", e);
    return false;
  }
}

const register: ModRegistrar = (moduleRegistry) => {
  // 样式不再由 JS 注入：0.5.0 实机 Player.log 里 `document.head.appendChild(<style>)` 那一行抛了
  // Cohtml 的 JS 异常（catch 住了，但样式一份都没进去 → 面板裸奔）。官方通路是 hasCSS=true +
  // 同名 .css 由游戏 loader 用 XHR+<link> 加载（source.js:140016-140019 / load-css.tsx）。
  let mounted = 0;
  try {
    moduleRegistry.append("GameTopLeft", () => <Launcher />);
    mounted++;
  } catch (e) { console.warn("[BlueprintHub] append GameTopLeft failed", e); }
  try {
    moduleRegistry.append("Game", () => <Panel />);
    mounted++;
  } catch (e) { console.warn("[BlueprintHub] append Game failed", e); }
  // v0.13.0 需求 8：底部那条提示**不能**用第二个 append —— 一个槽位只放得下一个组件
  // （`tools/dev-preview.mjs` 的 append 就是 `comps[slot] = comp`，第二次调用会把面板整棵换掉；
  //  实机侧同样没有「一个槽挂两个根」的凭据）。它改成画在**同一个根**里、面板元素之外。
  const districtHook = attachDistrictSection(moduleRegistry);
  // 需求 1：主路是把按钮并进「拆除」那一排。两条腿各自回执，C# 才知道该送哪一份数据
  //（包上了 → 我们那条独立 section 立刻不画，界面上永远只有一颗按钮，不会上下重复）。
  const actionRow = attachActionRow(moduleRegistry);
  try { cmd("hookok", districtHook ? "1" : "0"); } catch (e) { /* 报不出去也只是少了一条兜底提示 */ }
  try { cmd("actok", actionRow ? "1" : "0"); } catch (e) { /* 同上 */ }
  // 这几行日志是排障的第一现场：没有它 = 模块根本没被 loader 拉到
  console.log("[BlueprintHub] UI module registered, slots=" + mounted +
    ", nativeUi=" + (GameButton ? "yes" : "fallback") +
    ", districtHook=" + (districtHook ? "yes" : "no") +
    ", actionRow=" + (actionRow ? "yes" : "no"));
};

/**
 * 样式走官方通路：loader 读这个导出，为真时把模块 URL 的 .mjs 换成 .css 去拉（load-css.tsx）。
 * 文件由 tools/emit-css.mjs 从 styles.ts 的 PANEL_CSS 落盘，csproj 再拷进包根 —— 缺它 = 全模组 UI 死，
 * 所以 csproj 里是 Error 不是 Warning。
 */
export const hasCSS = true;

export default register;
