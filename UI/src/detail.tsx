import React from "react";
import { CAT_COLOR, cmd, coverPlan, CoverPlan, type DetailState, type ItemCard, type UiState } from "./api";
import { IconArea, IconBack, IconBox, IconDownload, IconSpinner, IconWarning } from "./icons";
import { LArgs, Translate, prettyCount } from "./l10n";

/**
 * 蓝图详情页（需求 7，0.5.5 重排版面：图 2/3 + 信息 1/3）。
 *
 * 两条纪律不变：
 *  · **数字与状态一律来自 C#**（`detail.apply` 那一块是 ApplyService 的直接投影，前端不攒第二份）。
 *  · 玩家数据（名称 / 作者 / 描述 / 区名）一律原样渲染，**不进 t()** ——
 *    它们是别人打出来的字，不是界面文案，被机器翻译改一次就永久失真（需求 5）。
 *
 * 0.8.0 这一屏的两处改动：
 *  · 需求 4：**点赞整条撤了**，包括那颗心形按钮和「本机已点过」这种只有开发者机器才懂的状态句。
 *    留下的那一个数是套用次数（工坊那份账 + 本机套过的次数），它不可点。
 *  · 需求 11：「下载 / 套用」是真的能用的两颗 —— 套用要玩家先**选中一块市辖区**当落点，
 *    所以那颗按钮旁边始终有一句说清落点从哪来；进度、跳过、撤销都按 C# 的实数说话。
 *  · 需求 2：这张蓝图是我发的 → 给一颗「编辑」，点它带着原来的字段回上传视图（不再回区面板重走一遍）。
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
  // 0.9.0 需求 7：地形预览从「平面灰度格」升级成**等距 3D 块**（本地渲染，不依赖任何外部地图服务）。
  // 每个格子的高程 h（0..255）画成一根「柱子」：顶面菱形 + 左右两个可见侧面的等距投影。
  // 块数封顶：24×24 全画是 1728 个多边形，Cohtml 的 SVG 能吃但没必要 —— 采样到 ≤16×16，
  // 地图轮廓和山体走势都在，节点数只有全量版的四分之一（性能红线：只在这一屏存在，且只在详情页）。
  const step = Math.max(1, Math.ceil(cells / 16));
  const cols = Math.floor(cells / step);
  const hw = 12;                       // 等距菱形半宽
  const hh = 6;                        // 等距菱形半高
  const heightScale = 46;              // 高程 → 视觉高度的缩放（占满预览框的中部，留顶）
  const originX = cols * hw + 14;
  const originY = 16;
  const rects: React.ReactElement[] = [];
  const groundY = (ix: number, iy: number) => (ix + iy) * hh + originY;
  // 高程 → 山体色：低处草绿 → 中段土黄 → 高处亮白（雪线），按 h 在两端之间线性插值
  const heightColor = (h: number): [string, string] => {
    const low: [number, number, number] = [52, 105, 74];
    const mid: [number, number, number] = [166, 142, 90];
    const high: [number, number, number] = [226, 230, 236];
    let c: [number, number, number];
    if (h < 0.5) {
      const t = h / 0.5;
      c = [
        Math.round(low[0] + (mid[0] - low[0]) * t),
        Math.round(low[1] + (mid[1] - low[1]) * t),
        Math.round(low[2] + (mid[2] - low[2]) * t),
      ];
    } else {
      const t = (h - 0.5) / 0.5;
      c = [
        Math.round(mid[0] + (high[0] - mid[0]) * t),
        Math.round(mid[1] + (high[1] - mid[1]) * t),
        Math.round(mid[2] + (high[2] - mid[2]) * t),
      ];
    }
    return ["rgb(" + c[0] + "," + c[1] + "," + c[2] + ")", "rgb(" + Math.round(c[0] * 0.62) + "," + Math.round(c[1] * 0.62) + "," + Math.round(c[2] * 0.62) + ")"];
  };
  // 行主序遍历：等距投影里 (ix+iy) 大的格子靠前，让它们后画 —— 后画的盖先画的，山体前后关系才对
  for (let iy = 0; iy < cols; iy++) {
    for (let ix = 0; ix < cols; ix++) {
      const v = bytes[(iy * step) * cells + (ix * step)] / 255;
      const gy = groundY(ix, iy);
      const topY = gy - v * heightScale;
      const [col, dark] = heightColor(v);
      const top = [ix * hw * 2 - iy * hw * 2 + originX - hw, topY - hh, ix * hw * 2 - iy * hw * 2 + originX, topY, ix * hw * 2 - iy * hw * 2 + originX + hw, topY + hh, ix * hw * 2 - iy * hw * 2 + originX, topY + hh * 2].join(",");
      const left = [(ix * hw * 2 - iy * hw * 2 + originX) - hw, topY + hh, (ix * hw * 2 - iy * hw * 2 + originX), topY + hh * 2, (ix * hw * 2 - iy * hw * 2 + originX), gy + hh * 2, (ix * hw * 2 - iy * hw * 2 + originX) - hw, gy + hh].join(",");
      const right = [(ix * hw * 2 - iy * hw * 2 + originX) + hw, topY + hh, (ix * hw * 2 - iy * hw * 2 + originX), topY + hh * 2, (ix * hw * 2 - iy * hw * 2 + originX), gy + hh * 2, (ix * hw * 2 - iy * hw * 2 + originX) + hw, gy + hh].join(",");
      rects.push(
        <g key={iy * cols + ix}>
          <polygon points={left} fill={dark} />
          <polygon points={right} fill={dark} />
          <polygon points={top} fill={col} stroke={dark} strokeWidth="0.6" />
        </g>
      );
    }
  }
  return (
    <div className="bph-terr">
      <div className="bph-terr-h">{t("TERRAIN_TITLE")}</div>
      <div className="bph-terr-img">
        <svg className="bph-terr-svg" viewBox={"0 0 " + (cols * hw * 2 + 28) + " " + (cols * hh * 2 + heightScale + 28)}
          preserveAspectRatio="none" xmlns="http://www.w3.org/2000/svg">
          <rect width={(cols * hw * 2 + 28)} height={(cols * hh * 2 + heightScale + 28)} fill="#0d151f" />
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
  const ap = d.apply;
  // 需求 11：套用的落点 = 玩家此刻在游戏里选中的那块市辖区。这个真值只在 C# 有一份
  //（district.selected），这里只读不判 —— 自己再判一次迟早和后端打架。
  const onDistrict = !!(st.district && st.district.selected);
  const busy = !!(ap && ap.phase === "busy");
  // 英文键 → 词条（需求 6 的口径：桥里只走键，句子在这里取）。
  // 键清单与 C# 那两处逐条对过：ApplyService.Set/Finish 与 BlueprintHubApplySystem.Fail ——
  // 认不出的一律落 APPLY_FAIL，并在那一行后面把原始键贴出来（技术串不是文案，不进词条，但排障要看得到）。
  const APPLY_KEYS: { [k: string]: string } = {
    "not-downloaded": "APPLY_NOT_DOWNLOADED",
    "no-anchor": "APPLY_NEEDS_ANCHOR",
    "tool-busy": "APPLY_TOOL_BUSY",
    "nothing-to-place": "APPLY_NO_ASSETS",
    "assets-unresolved": "APPLY_NO_ASSETS",
    "empty": "APPLY_NO_ASSETS",
    "no-prefab-db": "APPLY_NO_PREFABS",
    "rejected": "APPLY_REJECTED",
    "nothing-to-undo": "APPLY_UNDO_NONE",
    "bad-id": "APPLY_FAIL",
    "unloaded": "APPLY_FAIL",
    "no-system": "APPLY_FAIL",
  };
  const failKey = (k: string): string => {
    if (!k) return "APPLY_FAIL";
    if (k.indexOf("too-big") === 0) return "APPLY_TOO_BIG";
    if (k.indexOf("decode") === 0) return "APPLY_BROKEN";
    const head = k.split(":")[0];
    return APPLY_KEYS[head] || "APPLY_FAIL";
  };
  const failTech = (k: string): string => (k && k.indexOf(":") > 0 ? k : "");

  return (
    <div className="bph-detail">
      {/* 0.5.5 需求 4：图区占 2/3 —— 封面 + 地形晕渲，玩家主要想看清的是这块地长什么样 */}
      <div className="bph-dleft">
        <div className="bph-dcover">
          {it.cover ? <img src={it.cover} alt="" /> : <PlanCover it={it} />}
        </div>
        <div className="bph-dstrip">
          <span className="bph-chip bph-chip-flat">{t("CARD_AREA", args)}</span>
          {/* 0.8.0 需求 4：这一屏也只剩一个数 = 套用次数。没有「点一下 +1」这种东西。 */}
          <span className="bph-dstat" title={t("APPLIES_TIP")}>
            <IconDownload size={13} /><span className="bph-dstat-n">{prettyCount(it.applies || 0, st.lang)}</span>
          </span>
          <span className="bph-dstat"><IconArea size={13} /><span className="bph-dstat-n">{it.assets}</span></span>
        </div>
        <TerrainPreview d={d} t={t} />
        {/* 需求 11：能不能套、缺什么、正在套到第几条，这里就说什么；不藏也不假装成功 */}
        <div className="bph-dapply">
          <div className="bph-dapply-t">{t("APPLY_TITLE")}</div>
          {modded.length
            ? <div className="bph-dapply-m"><IconWarning size={13} /><span>{t("APPLY_NEEDS_MOD", { n: String(modded.length) })}</span></div>
            : <div className="bph-dapply-m bph-dapply-ok"><span>{t("APPLY_VANILLA")}</span></div>}
          {/* 这两句是「本版做到哪」的实话，不是错误：套用不动地形，也不改区界 */}
          <div className="bph-dapply-s"><span>{t("APPLY_NO_COST")}</span></div>
          {d.terrain && d.terrain.b64 ? <div className="bph-dapply-s"><span>{t("APPLY_SKIP_TERRAIN")}</span></div> : null}

          {ap && ap.phase === "busy"
            ? <div className="bph-dapply-row"><IconSpinner size={13} />
              <span>{t("APPLY_PROGRESS", { q: String(ap.queued || 0), m: String(ap.planTotal || 0) })}</span></div>
            : null}
          {ap && ap.phase === "done"
            ? <div className="bph-dapply-row bph-dapply-ok"><IconArea size={13} />
              <span>{t("APPLY_DONE", {
                o: String(ap.objects || 0), r: String(ap.edges || 0),
                z: String(ap.zones || 0), n: String(ap.undoCount || 0),
              })}</span></div>
            : null}
          {ap && ap.phase === "failed" && ap.detail
            ? <div className="bph-dapply-row bph-dapply-bad"><IconWarning size={13} /><span>{t(failKey(ap.detail))}</span></div>
            : null}
          {/* 带冒号的那一种（prefab-query:NetPiece / apply:23）是**排障用的原始键**，不是文案：
              句子已经按上面的词条说完了，这一行小字给玩家复制给我们查问题用。没有冒号的（no-anchor 之类）
              本来就是词条的索引，贴出来只会变成一句半生不熟的英文。 */}
          {ap && ap.phase === "failed" && failTech(ap.detail)
            ? <div className="bph-state-tech">{failTech(ap.detail)}</div>
            : null}
          {ap && ap.skipped
            ? <div className="bph-dapply-s"><span>{t("APPLY_SKIPPED", { n: String(ap.skipped) })}</span></div>
            : null}

          <div className="bph-btn-row">
            {!d.downloaded
              ? <div className="bph-btn bph-btn-main" onClick={() => cmd("dl", it.id)}>
                <IconDownload size={13} /><span>{t("BTN_DOWNLOAD")}</span></div>
              : <div className={"bph-btn bph-btn-main" + (busy || !onDistrict ? " bph-btn-off" : "")}
                title={onDistrict ? t("APPLY_GO_TIP") : t("APPLY_NEEDS_ANCHOR")}
                onClick={() => { if (!busy && onDistrict) cmd("apply", it.id); }}>
                <IconArea size={13} /><span>{t("BTN_APPLY")}</span></div>}
            {/* 需求 2：只有我自己发过的那几张有「编辑」—— 点它带着原来的名字/类型/简介回上传视图 */}
            {d.mine
              ? <div className="bph-btn" onClick={() => cmd("upform", it.id)}><span>{t("BTN_EDIT")}</span></div>
              : null}
            {d.apply && d.apply.canUndo
              ? <div className="bph-btn bph-btn-warn" onClick={() => cmd("applyundo")}><span>{t("APPLY_UNDO")}</span></div>
              : null}
            <div className="bph-spacer" />
            {/* 需求 1（0.9.0）+ v0.10.0 需求 13：下载完之后这颗「已下载的蓝图」是玩家唯一的去处，
                所以它不能和「编辑」长得一样 —— 用左栏那颗同一套强调色。
                命令从 cmd("lib") 换成 cmd("libgo")：那条是 toggle（只换数据源，人还停在详情页 = 点了没反应，
                这就是作者报「还是点不进去」的根因），这一颗要的是「进本机库那一屏」。 */}
            {d.downloaded
              ? <div className="bph-btn bph-btn-lib" onClick={() => cmd("libgo")}>
                <IconBox size={13} /><span>{t("BTN_LIBRARY")}</span></div>
              : null}
          </div>
          {/* 落点那一句话只在**还没选中区**的时候说：选中之后它就是废话，而按钮已经不灰了 */}
          {!onDistrict ? <div className="bph-dapply-s"><span>{t("APPLY_NEEDS_ANCHOR")}</span></div> : null}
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
          <div className="bph-btn" onClick={() => cmd("back")}><IconBack size={14} /><span>{t("BTN_BACK")}</span></div>
        </div>
      </div>
    </div>
  );
};
