import React from "react";
import { CAT_COLOR, cmd, coverPlan, CoverPlan, type ItemCard, type UiState } from "./api";
import { IconArea, IconBox, IconDownload, IconHeart, IconSpinner, IconWarning } from "./icons";
import { LArgs, Translate, prettyCount } from "./l10n";

/**
 * 蓝图详情页（需求 7）。
 *
 * 一条纪律：**这里不放任何"看起来能套"的暗示**。套用（M4）要往玩家世界里造实体，
 * 没在实机验过之前把它做成一个可点的按钮，等于拿别人的存档当试验田。
 * 所以详情页把「这张蓝图由什么组成、需要哪些模组、多大」讲清楚，
 * 并按 C# 给的 `canApply` 决定那颗按钮是启用还是写明「下个版本开放」。
 *
 * 玩家数据（名称 / 作者 / 描述 / 区名）一律原样渲染，**不进 t()** ——
 * 它们是别人打出来的字，不是界面文案，被机器翻译改一次就永久失真（需求 5）。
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
            <div className="bph-btn" onClick={() => cmd("back")}><span>{t("BTN_BACK")}</span></div>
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
  if (d.error) {
    return (
      <div className="bph-detail">
        <div className="bph-state">
          <IconWarning size={36} />
          <div className="bph-state-t">{t("DETAIL_ERR")}</div>
          <div className="bph-state-tech">{d.error}</div>
          <div className="bph-btn-row">
            <div className="bph-btn" onClick={() => cmd("back")}>{t("BTN_BACK")}</div>
          </div>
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
        {/* 需求 7：能不能套、缺什么，这里就说什么；不藏 */}
        <div className="bph-dapply">
          <div className="bph-dapply-t">{t("APPLY_TITLE")}</div>
          <div className="bph-dapply-s">{t("APPLY_NOTE")}</div>
          {modded.length
            ? <div className="bph-dapply-m"><IconWarning size={13} /><span>{t("APPLY_NEEDS_MOD", { n: String(modded.length) })}</span></div>
            : <div className="bph-dapply-m bph-dapply-ok"><span>{t("APPLY_VANILLA")}</span></div>}
        </div>
      </div>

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
          <div className="bph-btn" onClick={() => cmd("like", it.id)}>{it.liked ? t("CARD_LIKED_TIP") : t("CARD_LIKE_TIP")}</div>
        </div>
      </div>
    </div>
  );
};
