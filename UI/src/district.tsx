import React from "react";
import { cmd, useUiState, type UploadState } from "./api";
import { useT } from "./l10n";
import { IconUpload, IconWarning, IconSpinner } from "./icons";
import { failSlug, failArgs } from "./upload";

/**
 * 市辖区面板底部那一排里的「上传蓝图」条目（需求 2，0.5.5 瘦身）。
 *
 * 这条目是本模组 C# 侧的一个 Game.UI.InGame.InfoSectionBase（DistrictUploadSection），
 * 由 SelectedInfoUISystem.AddBottomSection 注册；游戏把它序列化成一个 section，
 * **键 = 那个 C# 类的全名**（FACT：InfoSectionBase.Write 用 writer.TypeBegin(GetType().FullName)）。
 * 所以 index.tsx 里必须用同一个字符串去写 selectedInfoSectionComponents —— 类名改了这里就得改。
 *
 * 0.5.5 需求 4：这里只留**一颗按钮 + 一行状态**。表单搬进了我们自己的面板视图（cmd("upform")），
 * 游戏的侧栏窄得放不下「图 2/3 + 信息 1/3」的版面，硬塞只会两边都丑。
 *
 * props 全部来自 DistrictUploadSection.OnWriteProperties，都是字符串（游戏的 JSON 通道就这么窄）：
 *   districtName / areaU / phase / detail / draftPath / bpId / missing / bytes / loggedIn
 */

export const DISTRICT_SECTION_TYPE = "BlueprintHub.Systems.UI.DistrictUploadSection";

/** C# 传过来的 section 属性；每一项都可能是 undefined（词条没写、字段缺），所以全部按可选处理。 */
export interface DistrictSectionProps {
  districtName?: string;
  areaU?: string;
  phase?: string;
  detail?: string;
  draftPath?: string;
  bpId?: string;
  missing?: string;
  bytes?: string;
  loggedIn?: string;
  [k: string]: unknown;
}

/**
 * 首次渲染回执（只打一次）。0.5.5 那次「日志说挂上了、玩家什么都没看见」查了很久的教训是：
 * 钩子注册成功 ≠ 组件真的被渲染。游戏渲染器 XU 对 `null` 的 section 是静默跳过的
 * （`if (item == null) return;`），所以 C# 那边 visible 没置真时前端一句错都不会报。
 * 有了这一行，实机日志就能把三种情况分开：没有=数据没送来（C# 侧）、有=组件渲染了（那就是样式/布局）。
 */
let s_Rendered = false;

export const DistrictUploadSectionView = (props: DistrictSectionProps) => {
  const t = useT();
  const st = useUiState();
  if (!s_Rendered) {
    s_Rendered = true;
    try {
      console.log("[BlueprintHub] 区面板条目已渲染 name=" + (props.districtName || "") +
        " areaU=" + (props.areaU || "") + " phase=" + (props.phase || "") + " loggedIn=" + (props.loggedIn || ""));
    } catch (e) { /* 拿不到 console 就丢掉，绝不影响渲染 */ }
  }
  const phase: string = (props.phase || st.upload?.phase || "idle") as string;
  const p: DistrictSectionProps = {
    ...props,
    phase,
    draftPath: props.draftPath ?? st.upload?.path,
    bpId: props.bpId ?? st.upload?.bpId,
    missing: props.missing ?? String(st.upload?.missing ?? 0),
    detail: props.detail ?? st.upload?.detail,
    loggedIn: props.loggedIn ?? (st.account?.loggedIn ? "1" : "0"),
  };

  const busy = phase === "busy";
  const done = phase === "done";
  const failed = phase === "failed";
  const signed = p.loggedIn === "1";

  return (
    <div className="bph-dpanel">
      {failed ? (
        <div className="bph-fail">
          <IconWarning size={14} />
          <span>{t(failSlug(p.detail || ""), failArgs(p.detail || "", p.draftPath || ""))}</span>
        </div>
      ) : null}
      {done ? (
        <div className="bph-dokbox">
          <div className="bph-dok"><span>{t("DUPLOAD_OK", { path: p.draftPath || "" })}</span></div>
          {/* 缺采计数就在按按钮的这一块说：玩家是在这里点的上传，也该在这里看到「有几项没采到」 */}
          {(parseInt(p.missing || "0", 10) || 0) > 0
            ? <div className="bph-warn-line"><IconWarning size={13} /><span>{t("DUPLOAD_PARTIAL", { n: p.missing || "0" })}</span></div>
            : null}
        </div>
      ) : null}
      {!done && !failed && (
        <div className="bph-drow">
          <button type="button" className="bph-btn bph-btn-main"
            disabled={!signed || busy}
            title={signed ? t("DUPLOAD_TITLE") : t("ACCOUNT_LOGIN_TIP")}
            onClick={() => { if (signed && !busy) cmd("upform"); }}>
            <IconUpload size={14} />
            <span>{t("DUPLOAD_BTN")}</span>
          </button>
          {p.areaU ? <span className="bph-darea">{p.areaU}u</span> : null}
          {!signed ? <span className="bph-dneed">{t("ACCOUNT_LOGIN_TIP")}</span> : null}
        </div>
      )}
      {busy ? <div className="bph-busy"><IconSpinner size={14} /><span>{t("DUPLOAD_BUSY")}</span></div> : null}
    </div>
  );
};

/** 主面板里的兜底入口：市辖区那条钩子没挂上时才出现（游戏大版本改了内部路径也不能把玩家堵死）。 */
export const DistrictFallbackHint = () => {
  const t = useT();
  const st = useUiState();
  if (st.hooks?.districtSection) return null;
  const u: UploadState = st.upload || { phase: "idle", detail: "", path: "", bpId: "", name: "", cover: "", missing: 0, bytes: 0 };
  return (
    <div className="bph-fallback">
      <div className="bph-fallback-title">{t("UPLOAD_HINT")}</div>
      <div className="bph-fallback-body">
        <button type="button" className="bph-btn bph-btn-main"
          disabled={!st.account?.loggedIn || u.phase === "busy"}
          onClick={() => cmd("upload", (u.name || "") + "|residential|")}>
          <span>{t("DUPLOAD_BTN")}</span>
        </button>
        {u.phase === "failed" ? <span className="bph-fail-inline">{t(failSlug(u.detail), failArgs(u.detail, u.path))}</span> : null}
        {u.phase === "done" ? <span className="bph-ok-inline">{u.path}</span> : null}
      </div>
    </div>
  );
};
