import React from "react";
import { CAT_COLOR, cmd, coverPlan, CoverPlan, type DetailState, type ItemCard, type UiState } from "./api";
import { IconArea, IconBox, IconDownload, IconHeart, IconSpinner, IconWarning } from "./icons";
import { LArgs, Translate, prettyCount } from "./l10n";

/**
 * 蓝图详情页（需求 7，0.5.5 重排版面：图 2/3 + 信息 1/3）。
 *
 * 两条纪律不变：
 *  · **这里不放任何"看起来能套"的暗示**。套用（M4）要往玩家世界里造实体，
 *    没在实机验过之前把它做成一个可点的按钮，等于拿别人的存档当试验田。
 *  · 玩家数据（名称 / 作者 / 描述 / 区名）一律原样渲染，**不进 t()** ——
 *    它们是别人打出来的字，不是界面文案，被机器翻译改一次就永久失真（需求 5）。
 *
 * 0.5.5 需求 5 加的一块：地形晕渲预览。游戏里道路 / 建筑 / 摆件的放置预览是各自工具自带的，
 * 地形没有可编程的预览钩子（TerrainToolSystem 的预览是跟鼠标的笔刷圈），所以预览自己带 ——
 * 把蓝图地形节里那张 cm 精度的高差网格解出来画成晕渲图，放在 2/3 的图区里。
 */

const fmtBytes = (n: number): string => {
  if (!n || n < 1024) return String(n) + " B";
  if (n < 1024 * 1024) return (n / 1024).toFixed(0) + " KB";
  return (n / 1048576).toFixed(2) + " MB";
};

const Row = ({ k, v }: { k: string; v: React.ReactNode }) => (
  <div className="bph-drow2"><span className="bph-dk">{k}</span><span className="bph-dv">{v}</span></div>
);

const PlanCover = ({ it }: { it: ItemCard }) => {
  const plan: CoverPlan = coverPlan(it.cats || "", it.id);
  return (
    <svg className="bph-cover-svg" viewBox="0 0 100 70" preserveAspectRatio="none" xmlns="http://www.w3.org/2000/svg">
      <rect width="100" height="70" fill="#101a26" />
      <g fill="none" stroke="#ffffff" strokeOpacity="0.07" strokeWidth="0.4">
        <path d="M0 23 H100M0 60 H100M67 0 V70" />
      </g>
      <g fill={plan.color} opacity="0.85">
        {plan.blocks.map((b, i) => <rect key={i} x={b.x} y={b.y} width={b.w} height={b.h} rx="1.5" opacity={b.o} />)}
      </g>
    </svg>
  );
};

/** 不用 atob（Cohtml 不保证有）：手写 6bit 解码，输入只可能是 C# 的 Convert.ToBase64String 产物 */
function b64Bytes(s: string): number[] {
  const ALPHA = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  const idx: Record<string, number> = {};
  for (let i = 0; i < ALPHA.length; i++) idx[ALPHA.charAt(i)] = i;
  const out: number[] = [];
  let buf = 0, bits = 0;
  for (let i = 0; i < s.length; i++) {
    const c = s.charAt(i);
    if (c === "=") break;
    const v = idx[c];
    if (v === undefined) continue;
    buf = (buf << 6) | v;
    bits += 6;
    if (bits >= 8) { bits -= 8; out.push((buf >> bits) & 0xff); }
  }
  return out;
}

const fmtM = (cm: number): string => {
  const m = cm / 100;
  const r = Math.round(m * 10) / 10;
  return (r > 0 ? "+" : "") + r.toFixed(1);
};

/** 地形晕渲：cells×cells 的灰度 rect。576 个静态节点，Cohtml 吃得下，且只在详情页这一屏存在 */
const TerrainPreview = ({ d, t }: { d: DetailState; t: Translate }) => {
  const tr = d.terrain;
  if (!tr) return null;
  if (!tr.b64) {
    if (tr.note === "big") {
      return (
        <div className="bph-terr">
          <div className="bph-terr-h">{t("TERRAIN_TITLE")}</div>
          <div className="bph-terr-note">{t("TERRAIN_BIG", { kb: String(tr.kb || 0) })}</div>
        </div>
      );
    }
    if (tr.note === "missing") {
      return (
        <div className="bph-terr">
          <div className="bph-terr-h">{t("TERRAIN_TITLE")}</div>
          <div className="bph-terr-note">{t("TERRAIN_MISS")}</div>
        </div>
      );
    }
    return null;                       // 这张蓝图没动地形：不占地方，也不说废话
  }
  const cells = tr.cells || 24;
  const bytes = b64Bytes(tr.b64);
  if (bytes.length < cells * cells) return null;
  const rects: React.ReactElement[] = [];
  for (let y = 0; y < cells; y++) {
    for (let x = 0; x < cells; x++) {
      const v = bytes[y * cells + x];
      rects.push(<rect key={y * cells + x} x={x} y={y} width="1.02" height="1.02"
        fill={"rgb(" + v + "," + v + "," + v + ")"} />);
    }
  }
  return (
    <div className="bph-terr">
      <div className="bph-terr-h">{t("TERRAIN_TITLE")}</div>
      <div className="bph-terr-img">
        <svg className="bph-terr-svg" viewBox={"0 0 " + cells + " " + cells}
          preserveAspectRatio="none" xmlns="http://www.w3.org/2000/svg">
          <rect width={cells} height={cells} fill="#0d151f" />
          {rects}
        </svg>
      </div>
      <div className="bph-terr-note">{t("TERRAIN_RANGE", {
        min: fmtM(tr.minCm || 0), max: fmtM(tr.maxCm || 0), step: String(tr.stepM || 0),
      })}</div>
    </div>
  );
};

export const DetailBody = ({ st, t }: { st: UiState; t: Translate }) => {
  const d = st.detail;
  if (!d || !d.open) {
    return <div className="bph-detail"><div className="bph-state"><IconSpinner size={40} /></div></div>;
  }
  const it = d.item;
  // 判序有讲究：失败时 C# 根本没有 item（meta 没到手）。先判 loading 再判 error 的话，
  // 「!it」会把失败态吞进转圈里，玩家看到的就是永远在加载 —— 需求 7 要的是那句人话 + 一个能按的返回。
  if (d.error) {
    return (
      <div className="bph-detail">
        <div className="bph-state">
          <IconWarning size={36} />
          <div className="bph-state-t">{t("DETAIL_ERR")}</div>
          <div className="bph-state-tech">{d.error}</div>
          <div className="bph-btn-row">
            <div className="bph-btn" onClick={() => cmd("back")}><IconBox size={14} /><span>{t("BTN_BACK")}</span></div>
          </div>
        </div>
      </div>
    );
  }
  if (d.loading || !it) {
    return (
      <div className="bph-detail">
        <div className="bph-state">
          <div className="bph-spin"><IconSpinner size={40} /></div>
          <div className="bph-state-t">{t("DETAIL_LOADING")}</div>
        </div>
      </div>
    );
  }

  const cats = (it.cats || "").split(",").map((x) => x.trim()).filter(Boolean);
  const counts = d.counts;
  const assets = d.assets || [];
  const modded = assets.filter((a) => a.modId || a.modName);
  const nick = it.author || t("ANONYMOUS");
  const args: LArgs = { u: it.u || "0", tiles: it.tiles || "0" };

  return (
    <div className="bph-detail">
      {/* 0.5.5 需求 4：图区占 2/3 —— 封面 + 地形晕渲，玩家主要想看清的是这块地长什么样 */}
      <div className="bph-dleft">
        <div className="bph-dcover">
          {it.cover ? <img src={it.cover} alt="" /> : <PlanCover it={it} />}
        </div>
        <div className="bph-dstrip">
          <span className="bph-chip bph-chip-flat">{t("CARD_AREA", args)}</span>
          <span className="bph-dstat"><IconHeart size={13} filled={it.liked} /><span className="bph-dstat-n">{prettyCount(it.likes, st.lang)}</span></span>
          <span className="bph-dstat"><IconDownload size={13} /><span className="bph-dstat-n">{prettyCount(it.downloads, st.lang)}</span></span>
          <span className="bph-dstat"><IconArea size={13} /><span className="bph-dstat-n">{it.assets}</span></span>
        </div>
        {/* 0.7.0 需求 4：那两个数字到底是什么，紧贴在它们下面一句，不让玩家靠猜 */}
        <div className="bph-dstats"><span>{t("STATS_NOTE")}</span></div>
        <TerrainPreview d={d} t={t} />
        {/* 需求 7：能不能套、缺什么，这里就说什么；不藏 */}
        <div className="bph-dapply">
          <div className="bph-dapply-t">{t("APPLY_TITLE")}</div>
          <div className="bph-dapply-s">{t("APPLY_NOTE")}</div>
          {modded.length
            ? <div className="bph-dapply-m"><IconWarning size={13} /><span>{t("APPLY_NEEDS_MOD", { n: String(modded.length) })}</span></div>
            : <div className="bph-dapply-m bph-dapply-ok"><span>{t("APPLY_VANILLA")}</span></div>}
        </div>
      </div>

      {/* 信息列 1/3 */}
      <div className="bph-dright">
        <div className="bph-dname">{it.name}</div>
        <div className="bph-dby">
          <span className="bph-mini-av" style={{ background: CAT_COLOR[cats[0]] || "#4bc3f1" }}>
            <span className="bph-mini-txt">{nick.substr(0, 1).toUpperCase()}</span>
          </span>
          <span className="bph-dby-n">{nick}</span>
          {cats.map((c) => (
            <span key={c} className="bph-chip bph-chip-flat" style={{ borderColor: CAT_COLOR[c] || "#4bc3f1" }}>{t("CAT_" + c)}</span>
          ))}
        </div>
        {it.desc ? <div className="bph-ddesc">{it.desc}</div> : <div className="bph-ddesc bph-ddim">{t("DETAIL_NODESC")}</div>}

        <div className="bph-dsec-h">{t("DETAIL_FACTS")}</div>
        <Row k={t("DETAIL_DISTRICT")} v={d.districtName || "—"} />
        <Row k={t("DETAIL_SIZE")} v={t("CARD_AREA", args)} />
        <Row k={t("DETAIL_EXTENT")} v={Math.round(d.widthM || 0) + " × " + Math.round(d.depthM || 0) + " m"} />
        {counts ? <>
          <Row k={t("DETAIL_BUILDINGS")} v={String(counts.buildings)} />
          <Row k={t("DETAIL_PROPS")} v={String(counts.props + counts.trees)} />
          <Row k={t("DETAIL_ZONES")} v={String(counts.zones)} />
          <Row k={t("DETAIL_ROADS")} v={String(counts.segments)} />
        </> : null}
        <Row k={t("DETAIL_BYTES")} v={fmtBytes(d.totalBytes || 0)} />
        <Row k={t("DETAIL_CREATED")} v={d.createdAt || "—"} />
        <Row k={t("DETAIL_UPDATED")} v={it.agoUnit ? t("AGO_" + it.agoUnit.toUpperCase(), { n: it.agoN }) : "—"} />
        <Row k={t("DETAIL_GAMEBUILD")} v={d.gameBuild || "—"} />

        <div className="bph-dsec-h">{t("DETAIL_SECTIONS")}</div>
        {(d.sections || []).map((s) => (
          <Row key={s.name} k={t("SECTION_" + s.name)} v={s.bytes ? fmtBytes(s.bytes) + " · " + s.sha16 : t("SECTION_EMPTY")} />
        ))}

        <div className="bph-dsec-h">{t("DETAIL_ASSETS", { n: String(assets.length) })}</div>
        <div className="bph-dassets">
          {assets.slice(0, 60).map((a, i) => (
            <span key={i} className={"bph-dasset" + (a.modId || a.modName ? " bph-dasset-mod" : "")}
              title={a.modName || a.kind}>{a.name}</span>
          ))}
          {assets.length > 60 ? <span className="bph-dasset bph-dim">+{assets.length - 60}</span> : null}
        </div>

        <div className="bph-btn-row">
          <div className="bph-btn" onClick={() => cmd("back")}><IconBox size={14} /><span>{t("BTN_BACK")}</span></div>
          <div className="bph-btn" onClick={() => cmd("like", it.id)}><span>{it.liked ? t("CARD_LIKED_TIP") : t("CARD_LIKE_TIP")}</span></div>
        </div>
      </div>
    </div>
  );
};
