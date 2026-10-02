import React from "react";
import { cmd, useUiState, type UploadViewState } from "./api";
import { useT, type LArgs } from "./l10n";
import { IconUpload, IconClose, IconWarning, IconSpinner, IconArea } from "./icons";

/**
 * 上传视图（0.5.5 需求 4）：图 2/3 + 信息 1/3。
 *
 * 0.4.0 的表单挤在游戏的市辖区侧栏里，窄得连一句规格都排不下；0.5.5 把表单搬进我们自己的面板，
 * 左边 2/3 放「这块地长什么样」—— 区界轮廓实时取自 ECS 的区界环（DistrictUploadSection 顺带算的），
 * 右边 1/3 才是名称 / 类型 / 简介。玩家先看清要上传的是哪块地，再落笔。
 *
 * 句子一律走词条；区名是玩家自己起的，原样直出（需求 5 的口径）。
 */

/** 采集失败的那些键 → 玩家看得懂的词条。too-big:* 单独走「太大」那一句。 */
export function failSlug(detail: string): string {
  if (!detail) return "DUPLOAD_FAIL";
  if (detail.indexOf("too-big") === 0) return "DUPLOAD_TOO_BIG";
  if (detail === "not-district" || detail === "empty") return "DUPLOAD_NONE";
  return "DUPLOAD_FAIL";
}

/**
 * 失败键的占位符参数。C# 给的形状是 too-big:<哪一类>:<多少>:<上限>（DistrictCapture.Oversize），
 * 「太大」那句要的是后两个数 —— 上限是**条目数**不是面积 u，所以句子和这里必须一起改，
 * 不然玩家会看到「太大（u）」这种驴唇不对马嘴的提示。
 */
export function failArgs(detail: string, path: string): LArgs {
  const seg = String(detail || "").split(":");
  const a: LArgs = { err: seg[0] || detail || "", path: path || "" };
  if (seg[0] === "too-big") { a.n = seg[2] || ""; a.max = seg[3] || ""; }
  return a;
}

/** "x,y;x,y;…"（0..1000）→ SVG 的 points 串；坏串给空串，画出来就是「没有轮廓」而不是报错 */
function ringPoints(ring: string): string {
  if (!ring) return "";
  const pts: string[] = [];
  const parts = ring.split(";");
  for (let i = 0; i < parts.length; i++) {
    const xy = parts[i].split(",");
    if (xy.length !== 2) continue;
    const x = Number(xy[0]), y = Number(xy[1]);
    if (!isFinite(x) || !isFinite(y)) continue;
    pts.push((x / 10).toFixed(1) + "," + (y / 10).toFixed(1));   // 0..1000 → viewBox 0..100
  }
  return pts.join(" ");
}

const RingPreview = ({ u }: { u: UploadViewState }) => {
  const t = useT();
  const pts = ringPoints(u.ring || "");
  return (
    <div className="bph-up-left">
      <div className="bph-up-canvas">
        {pts
          ? <svg className="bph-up-svg" viewBox="0 0 100 100" preserveAspectRatio="xMidYMid meet">
            <g stroke="#2b4257" strokeWidth="0.4" fill="none">
              <path d="M0 25 H100" /><path d="M0 50 H100" /><path d="M0 75 H100" />
              <path d="M25 0 V100" /><path d="M50 0 V100" /><path d="M75 0 V100" />
            </g>
            <polygon points={pts} fill="rgba(79,209,197,0.14)" stroke="#4fd1c5" strokeWidth="0.9" />
          </svg>
          : <div className="bph-up-noring"><IconWarning size={18} /><span>{t("DUPLOAD_NONE")}</span></div>}
      </div>
      <div className="bph-up-facts">
        <div className="bph-up-fact">
          <span className="bph-up-fk">{t("DETAIL_DISTRICT")}</span>
          <span className="bph-up-fv">{u.districtName || "—"}</span>
        </div>
        <div className="bph-up-fact">
          <span className="bph-up-fk"><IconArea size={13} />{t("DETAIL_SIZE")}</span>
          <span className="bph-up-fv">{u.areaU ? t("CARD_AREA", { u: String(u.areaU), tiles: u.tiles || "0" }) : "—"}</span>
        </div>
      </div>
      {/* 需求 7：封面与截图的规格写在上传界面里，而不是让人猜 */}
      <div className="bph-spec">
        <div className="bph-spec-h">{t("SPEC_TITLE")}</div>
        <div className="bph-spec-l">{t("SPEC_COVER")}</div>
        <div className="bph-spec-l">{t("SPEC_SHOTS")}</div>
        <div className="bph-spec-l">{t("SPEC_LIMIT")}</div>
        <div className="bph-spec-l">{t("SPEC_TEXT")}</div>
      </div>
    </div>
  );
};

const UploadForm = ({ u, cats }: { u: UploadViewState; cats: { id: string; slug: string }[] }) => {
  const t = useT();
  const [name, setName] = React.useState<string>(u.districtName || "");
  const [cat, setCat] = React.useState<string>(cats.length ? cats[0].id : "residential");
  const [desc, setDesc] = React.useState<string>("");

  const submit = () => {
    // 命令形状 upload|名称|类型|简介 —— C# 按前两个 | 切三段，简介允许含 |（见 SubmitUpload）
    cmd("upload", (name || "").trim() + "|" + cat + "|" + (desc || "").trim());
  };

  return (
    <div className="bph-form">
      <div className="bph-form-row">
        <span className="bph-form-label">{t("DUPLOAD_NAME_LABEL")}</span>
        <input className="bph-input" type="text" value={name} maxLength={48}
          onInput={(e: any) => setName(String(e?.target?.value ?? ""))}
          onChange={(e: any) => setName(String(e?.target?.value ?? ""))} />
      </div>
      <div className="bph-form-row">
        <span className="bph-form-label">{t("DUPLOAD_CAT_LABEL")}</span>
        <div className="bph-chips">
          {cats.map((c) => (
            <button key={c.id} type="button"
              className={"bph-chip" + (cat === c.id ? " bph-chip-on" : "")}
              onClick={() => setCat(c.id)}>{t(c.slug)}</button>
          ))}
        </div>
      </div>
      <div className="bph-form-row">
        <span className="bph-form-label">{t("DUPLOAD_DESC_LABEL")}</span>
        <textarea className="bph-input bph-textarea" value={desc} maxLength={2000} rows={3}
          onInput={(e: any) => setDesc(String(e?.target?.value ?? ""))}
          onChange={(e: any) => setDesc(String(e?.target?.value ?? ""))} />
      </div>
      <div className="bph-form-foot">
        <button type="button" className="bph-btn bph-btn-main" onClick={submit}>
          <IconUpload size={14} /><span>{t("DUPLOAD_SUBMIT")}</span>
        </button>
        <button type="button" className="bph-btn" onClick={() => cmd("back")}>
          <span>{t("DUPLOAD_CANCEL")}</span>
        </button>
      </div>
    </div>
  );
};

const DoneBlock = ({ u }: { u: UploadViewState }) => {
  const t = useT();
  const box = React.useRef<HTMLInputElement | null>(null);
  const select = () => { try { const el = box.current; if (el) el.select(); } catch (e) { /* 选不中也还能用鼠标 */ } };
  const missing = parseInt(u.missing || "0", 10) || 0;
  return (
    <div className="bph-done">
      <div className="bph-done-title">{t("DUPLOAD_OK", { path: u.draftPath || "" })}</div>
      {missing > 0 ? <div className="bph-warn-line"><IconWarning size={14} /><span>{t("DUPLOAD_PARTIAL", { n: String(missing) })}</span></div> : null}
      <div className="bph-hint-line">{t("DUPLOAD_OUTBOX")}</div>
      <div className="bph-path-row">
        <input ref={box} className="bph-input bph-path" type="text" readOnly value={u.draftPath || ""} />
        <button type="button" className="bph-btn" onClick={select}><span>{t("DUPLOAD_COPY")}</span></button>
      </div>
    </div>
  );
};

export const UploadBody = ({ st, t }: { st: ReturnType<typeof useUiState>; t: (s: string, a?: LArgs) => string }) => {
  const u: UploadViewState = st.uploadview || {
    districtName: "", ring: "", areaU: 0, tiles: "", phase: "idle", detail: "",
    draftPath: "", bpId: "", missing: "0", bytes: "0", loggedIn: "0",
  };
  const cats = (st.categories || []).filter((c) => c.id && c.id !== "all");
  const signed = u.loggedIn === "1" || !!st.account?.loggedIn;
  const phase = u.phase || (st.upload && st.upload.phase) || "idle";
  const detail = u.detail || (st.upload && st.upload.detail) || "";
  const done = phase === "done";
  const failed = phase === "failed";
  const busy = phase === "busy";

  return (
    <div className="bph-upload">
      <RingPreview u={u} />
      <div className="bph-up-right">
        <div className="bph-up-title">{t("DUPLOAD_TITLE")}</div>
        {!signed ? <div className="bph-warn-line"><IconWarning size={14} /><span>{t("ACCOUNT_LOGIN_TIP")}</span></div> : null}
        {busy ? <div className="bph-busy"><IconSpinner size={16} /><span>{t("DUPLOAD_BUSY")}</span></div> : null}
        {failed ? <div className="bph-fail"><IconWarning size={14} /><span>{t(failSlug(detail), failArgs(detail, u.draftPath || (st.upload && st.upload.path) || ""))}</span></div> : null}
        {done ? <DoneBlock u={{ ...u, draftPath: u.draftPath || (st.upload && st.upload.path) || "", missing: u.missing || String((st.upload && st.upload.missing) || 0) }} /> : null}
        {!done && !busy && signed ? <UploadForm u={u} cats={cats} /> : null}
        {!done && !busy && !failed ? <div className="bph-up-close">
          <button type="button" className="bph-btn" onClick={() => cmd("back")}>
            <IconClose size={13} /><span>{t("BTN_BACK")}</span>
          </button>
        </div> : null}
      </div>
    </div>
  );
};
