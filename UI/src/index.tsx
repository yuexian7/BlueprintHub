import React from "react";
import { ModRegistrar } from "cs2/modding";
import * as Modding from "cs2/modding";
import { C, IconBack, IconClose, IconLogo, LAUNCHER_GLYPH_SRC, DEFAULT_AVATAR_SRC } from "./icons";
import { cmd, useUiState } from "./api";
import { BrowseBody } from "./browse";
import { DetailBody } from "./detail";
import { ProfileBody } from "./profile";
import { UploadBody } from "./upload";
import { DistrictUploadSectionView, DISTRICT_SECTION_TYPE, DistrictFallbackHint } from "./district";
import { useT } from "./l10n";
import * as GameUI from "cs2/ui";

/**
 * 蓝图工坊面板外壳。三个挂载点：
 *   GameTopLeft → 入口方块（官方组件 FloatingButton，theme 就是原版的 .button_ke4）
 *   Game        → 面板本体
 *   selectedInfoSectionComponents → 市辖区面板底部那颗「上传蓝图」（需求 2）
 * 三处各自渲染同一份 C# 状态，不做本地镜像 —— 谁都不许自己攒数据。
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
 * 右上角账号按钮（0.5.5 需求 1）。
 * 已登录 = 头像按钮：平台给了头像就用真的；没给 / 拉取失败 / <img> 加载失败，一律落到随包的
 * 默认头像（UI/images/BlueprintHub_Avatar.svg）—— 所有玩家读不到头像时看到的是同一张图，
 * 不露任何账号信息，也不再画「空方框」或首字母那种半成品。
 */
const AvatarButton = ({ st, src, tip }: { st: ReturnType<typeof useUiState>; src: string; tip: string }) => {
  const [cur, setCur] = React.useState<string>(src || DEFAULT_AVATAR_SRC);
  React.useEffect(() => { setCur(src || DEFAULT_AVATAR_SRC); }, [src]);
  return (
    <img
      className="bph-avatar"
      src={cur}
      alt=""
      title={tip}
      onClick={() => cmd("profile")}
      onError={() => { if (cur !== DEFAULT_AVATAR_SRC) setCur(DEFAULT_AVATAR_SRC); }}
    />
  );
};

const Header = ({ st }: { st: ReturnType<typeof useUiState> }) => {
  const t = useT();
  const acc = st.account || { loggedIn: false, avatar: "", author: "", authorId: "" };
  const inView = st.view && st.view !== "list";
  return (
    <div className="bph-head">
      <span className="bph-logo"><IconLogo size={30} /></span>
      <span className="bph-title">{t(st.titleSlug)}</span>
      <span className="bph-ver">v{st.modVersion}</span>
      {st.dev ? <span className="bph-dev">{t("DEV_TAG")}</span> : null}
      <div className="bph-spacer" />
      {st.hotkey ? <span className="bph-hint">{t("HOTKEY_TIP", { key: st.hotkey })}</span> : null}
      {/* 需求 3：右上角那颗 = 账号。未登录 → 登录；已登录 → 进**本模组**的个人页（不再跳平台页，需求 4）。
          文字一律包在 <span> 里：Cohtml 的 flex 容器对「裸文本节点」排布不可靠，0.4.0 那颗按钮就是这么空着的。 */}
      {inView
        ? <div className="bph-hbtn" title={t("BTN_BACK")} onClick={() => cmd("back")}><IconBack size={16} /></div>
        : null}
      {!inView ? <span className="bph-share">{t("UPLOAD_HINT")}</span> : null}
      {acc.loggedIn
        ? <AvatarButton st={st} src={acc.avatar} tip={t("ACCOUNT_PROFILE_TIP")} />
        : <div className="bph-login-box" title={t("ACCOUNT_LOGIN_TIP")} onClick={() => cmd("account")}><span>{t("ACCOUNT_LOGIN")}</span></div>}
      <div className="bph-hbtn" title={t("BTN_CLOSE")} onClick={() => cmd("close")}>
        <IconClose size={16} />
      </div>
    </div>
  );
};

const Toast = ({ st }: { st: ReturnType<typeof useUiState> }) => {
  const t = useT();
  if (!st.toast || !st.toast.slug) return null;
  const kind = st.toast.kind === "error" ? "-err" : st.toast.kind === "warn" ? "-warn" : st.toast.kind === "ok" ? "-ok" : "";
  return <div key={st.toast.id} className={"bph-toast bph-toast" + kind}>{t(st.toast.slug)}</div>;
};

const Panel = () => {
  const st = useUiState();
  const t = useT();
  if (!st.visible) return null;
  // 透明度就是玩家在那根滑条上看到的数：0% = 背景完全透明，不做「其实最少还有 20%」这种小动作
  const alpha = Math.max(0, Math.min(1, st.opacity));
  const a = alpha.toFixed(3);
  const view = st.view || "list";
  return (
    <div className="bph-root">
      <div
        className="bph-panel"
        style={{ background: "linear-gradient(180deg, rgba(23,34,47," + a + ") 0%, rgba(18,26,38," + a + ") 100%)" }}
      >
        <Header st={st} />
        {/* 视图由 C# 说了算（前端不留第二份状态）：详情 / 个人页 / 上传 / 列表 */}
        {view === "detail"
          ? <DetailBody st={st} t={t} />
          : view === "profile"
            ? <ProfileBody st={st} t={t} />
            : view === "upload"
              ? <UploadBody st={st} t={t} />
              : <>
                <DistrictFallbackHint />
                <BrowseBody st={st} t={t} />
              </>}
        <Toast st={st} />
      </div>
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
const SECTIONS_PATH = "game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx";
const SECTIONS_EXPORT = "selectedInfoSectionComponents";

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
  const districtHook = attachDistrictSection(moduleRegistry);
  try { cmd("hookok", districtHook ? "1" : "0"); } catch (e) { /* 报不出去也只是少了一条兜底提示 */ }
  // 这几行日志是排障的第一现场：没有它 = 模块根本没被 loader 拉到
  console.log("[BlueprintHub] UI module registered, slots=" + mounted +
    ", nativeUi=" + (GameButton ? "yes" : "fallback") + ", districtHook=" + (districtHook ? "yes" : "no"));
};

/**
 * 样式走官方通路：loader 读这个导出，为真时把模块 URL 的 .mjs 换成 .css 去拉（load-css.tsx）。
 * 文件由 tools/emit-css.mjs 从 styles.ts 的 PANEL_CSS 落盘，csproj 再拷进包根 —— 缺它 = 全模组 UI 死，
 * 所以 csproj 里是 Error 不是 Warning。
 */
export const hasCSS = true;

export default register;
