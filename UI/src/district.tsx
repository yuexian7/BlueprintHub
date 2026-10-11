import React from "react";
import * as Modding from "cs2/modding";
import { cmd, useUiState } from "./api";
import { useT } from "./l10n";
import { IconUpload } from "./icons";

/**
 * 市辖区面板上的「上传蓝图」那颗按钮（需求 1/2）。
 *
 * 0.8.0 把它做成了**两条腿**，因为玩家要的位置（删除按钮那一排）不是我们注册的 section：
 *  · **主路**：把游戏那一排的组件**原地换掉**。那一排就是一个普通的 section，
 *    C# 侧 `Game.UI.InGame.ActionsSection` 继承 InfoSectionBase，Write() 用类全名当类型
 *    （FACT：research/dumps/Game_UI_InGame_InfoSectionBase.cs:123-140），所以渲染器就是从
 *    `selectedInfoSectionComponents` 里按 `"Game.UI.InGame.ActionsSection"` 这个键取组件
 *    （FACT：district 那条键名口径的同源证据是 0.5.0 起我们自己的键写进**同一张 map** 就真出现了按钮）。
 *    于是包它的正确位置就是**这张 map**，不是 actions-section.tsx 那个模块 —— 后者导出的是组件本身，
 *    把它当 map 用的话 `map[键]` 恒为 undefined，包不成就静默走兜底，需求 1 永远不会达成（0.8.0 第一版就是这么错的）。
 *    包法：取走原组件 → 写回一个「原组件 + 我们那颗按钮」的包装组件（同一个 map、同一个键、原地写）。
 *    成不成功回告 C#（`actok`）：包上了，我们那条独立 section 立刻不送数据
 *    （`DistrictUploadSection.visible = JsHookOk && !ActionRowTaken`），界面上永远只有一颗按钮。
 *  · **兜底路**：0.4.0 起就在用的自有 section（`DistrictUploadSection` 的 C# 类全名当键）。
 *    游戏大版本改了内部键名、或包不住时走这条 —— 玩家至少还能点得动，不是死路。
 *
 * 需求 2 的另一半：**这里不再出现任何「蓝图已生成」的状态**。上一版把采集管线的全局 phase 塞进这一行，
 * 于是生成过一次之后每一个区的按钮都变成了那句路径描述。现在这颗按钮只写「上传蓝图」，
 * 蓝图与市辖区之间不留任何关联。
 */

export const DISTRICT_SECTION_TYPE = "BlueprintHub.Systems.UI.DistrictUploadSection";

/**
 * 游戏那张 section 组件映射表的路径与导出名。
 * 唯一出处在这里，index.tsx 与 tools/dev-preview.mjs 都从这一处对齐（两处各抄一遍 = 迟早漂移）。
 */
export const SECTIONS_PATH = "game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx";
export const SECTIONS_EXPORT = "selectedInfoSectionComponents";

/** 游戏「聚焦 / 跟随 / 拆除」那一排的组件键 = 它的 C# 类全名（与上面那条键名口径同源）。 */
const ACTIONS_KEY = "Game.UI.InGame.ActionsSection";

/** C# 传过来的 section 属性（DistrictUploadSection.OnWriteProperties 那四项）。 */
export interface DistrictSectionProps {
  type?: string;
  districtName?: string;
  areaU?: string;
  loggedIn?: string;
  [k: string]: unknown;
}

/**
 * 面积数字放在按钮**左边**、靠右对齐（需求 1）：先看这块地多大，再决定要不要上传。
 * `compact` 是给删除那一排用的：那一排的按钮是 28rem 见方的图标块，多一行文字都会把高度顶歪。
 */
const UploadButton = (p: { areaU: string; loggedIn: boolean; compact: boolean }) => {
  const t = useT();
  return (
    <div className={p.compact ? "bph-act-cell" : "bph-drow"}>
      {p.areaU ? <span className="bph-darea">{p.areaU + "u"}</span> : null}
      <button
        type="button"
        className={p.compact ? "bph-act-btn" : "bph-btn bph-btn-main"}
        disabled={!p.loggedIn}
        title={p.loggedIn ? t("DUPLOAD_TITLE") : t("ACCOUNT_LOGIN_TIP")}
        onClick={() => { if (p.loggedIn) cmd("upform"); }}
      >
        <IconUpload size={p.compact ? 18 : 14} />
        {p.compact ? null : <span>{t("DUPLOAD_BTN")}</span>}
      </button>
    </div>
  );
};

/** 首次渲染回执（只打一次）：钩子注册成功 ≠ 组件真的被渲染，0.5.0 那次就是靠这一行分清责任边的。 */
let s_Rendered = false;

/** 兜底那条独立 section（游戏把自己的行给我们）。 */
export const DistrictUploadSectionView = (props: DistrictSectionProps) => {
  const st = useUiState();
  if (!s_Rendered) {
    s_Rendered = true;
    try {
      console.log("[BlueprintHub] 区面板条目已渲染 name=" + (props.districtName || "") +
        " areaU=" + (props.areaU || "") + " loggedIn=" + (props.loggedIn || ""));
    } catch (e) { /* 拿不到 console 就丢掉，绝不影响渲染 */ }
  }
  const areaU = props.areaU || (st.district && st.district.areaU ? String(st.district.areaU) : "");
  const signed = (props.loggedIn || (st.account && st.account.loggedIn ? "1" : "0")) === "1";
  return <UploadButton areaU={areaU} loggedIn={signed} compact={false} />;
};

/**
 * 并进「删除」那一排的那颗按钮。
 *
 * 只在选中的是市辖区时出现 —— 判据取自 C# 的 `district.selected`（那边是 `HasComponent<Game.Areas.District>`
 * 每帧算一次的真值）。这里绝不自己再判一遍：两处判据迟早打架，而打架的表现是「按钮在有区的时后不出现」。
 */
let s_RowRendered = false;
const ActionRowButton = () => {
  const st = useUiState();
  const d = st.district;
  if (!s_RowRendered) {
    s_RowRendered = true;
    try { console.log("[BlueprintHub] 删除那一排已包住，district=" + (d ? (d.selected ? "1" : "0") : "none")); }
    catch (e) { /* 同上 */ }
  }
  if (!d || !d.selected) return null;
  return <UploadButton areaU={String(d.areaU || "")} loggedIn={!!(st.account && st.account.loggedIn)} compact />;
};

/**
 * 游戏的 section 组件映射表 = **活的那一份对象**（不是副本）。两条拿法都试：
 * registry.get（0.5.5 实机证明这条路能写进面板真正看的那张 map）→ cs2/modding 的 getModule。
 * 拿不到返回 null，调用方据此走兜底。
 */
function liveSectionsMap(registry: any): any {
  try {
    const mod: any = registry && registry.registry && typeof registry.registry.get === "function"
      ? registry.registry.get(SECTIONS_PATH) : null;
    const map: any = mod ? mod[SECTIONS_EXPORT] : null;
    if (map && typeof map === "object") return map;
  } catch (e) { /* registry.get 抛的是字符串不是 Error，这里不读 .message；拿不到就是没这个模块 */ }
  try {
    const gm: any = (Modding as any).getModule;
    if (typeof gm === "function") {
      const map: any = gm(SECTIONS_PATH, SECTIONS_EXPORT);
      if (map && typeof map === "object") return map;
    }
  } catch (e) { /* 同上 */ }
  return null;
}

/**
 * 包住游戏「聚焦 / 跟随 / 拆除」那一排：把那张 map 里 `Game.UI.InGame.ActionsSection` 这个键
 * 换成「原组件 + 我们那颗按钮」的包装组件。两条写法都保留，判据始终是**改完之后回去读一遍**。
 */
export function attachActionRow(registry: any): boolean {
  const writeInto = (map: any): boolean => {
    if (!map || typeof map !== "object") return false;
    const orig = map[ACTIONS_KEY];
    if (typeof orig !== "function") return false;                 // 游戏没在这一排注册组件（改了内部键名）→ 走兜底那条行
    if ((orig as any).__bphWrapped === true) return true;         // 已经包过了（重复注册 / 模组热重载不算失败）
    const Wrapped = (props: any) => (
      <div className="bph-act-wrap">
        {React.createElement(orig as any, props || {})}
        <ActionRowButton />
      </div>
    );
    (Wrapped as any).__bphWrapped = true;
    map[ACTIONS_KEY] = Wrapped;
    return map[ACTIONS_KEY] === Wrapped;
  };
  // ① 活 map 原地改键 —— 0.5.0 那条「返回副本等于没写」的教训只针对这一步
  if (writeInto(liveSectionsMap(registry))) return true;
  // ② extend 兜底：回调里同样原地改，绝不返回副本；改完再读一遍活 map 验，不靠「extend 没抛」
  try {
    if (!registry || typeof registry.extend !== "function") return false;
    registry.extend(SECTIONS_PATH, SECTIONS_EXPORT, (orig: any) => {
      writeInto(orig && typeof orig === "object" ? orig : {});
      return orig;
    });
  } catch (e) {
    console.warn("[BlueprintHub] wrap ActionsSection failed", e);
    return false;
  }
  return writeInto(liveSectionsMap(registry));
}

/** 主面板里的兜底入口：两条腿都没挂上时才出现（游戏大版本改了内部路径也不能把玩家堵死）。 */
export const DistrictFallbackHint = () => {
  const t = useT();
  const st = useUiState();
  const hooked = !!(st.hooks && (st.hooks.districtSection || st.hooks.actionRow));
  if (hooked) return null;
  return (
    <div className="bph-fallback">
      <div className="bph-fallback-title">{t("UPLOAD_HINT")}</div>
      <div className="bph-fallback-body">
        <button type="button" className="bph-btn bph-btn-main"
          disabled={!st.account || !st.account.loggedIn}
          onClick={() => cmd("upform")}>
          <IconUpload size={14} />
          <span>{t("DUPLOAD_BTN")}</span>
        </button>
      </div>
    </div>
  );
};
