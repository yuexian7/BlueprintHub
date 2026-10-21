import React from "react";
import { ASSET_CHIP_MAX, avatarColor, CAT_COLOR, cmd, coverPlan, CoverPlan, type DetailState, type ItemCard, type PostRow, type UiState } from "./api";
import { C, IconArea, IconBack, IconBox, IconClose, IconComment, IconDownload, IconHeart, IconReply, IconSpinner, IconTrash, IconWarning } from "./icons";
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

/**
 * v0.12.0 需求 7：「很多地方一行的空间是很长很充足的，完全可以放两个属性，只显示一个属性太浪费了。」
 *
 * 做法：把基本信息那一叠拆成**两列一格**（`.bph-dfacts` 是一个 flex 行、每格宽 50%、内部再分「名 / 值」），
 * 于是同一行并排放两个「名字 + 值」，竖向占用直接减半 —— 而这一屏最缺的就是竖向空间
 * （详情页整页不许滚，左下那块要和封面、面积条、地形预览一起挤进 800rem 预算）。
 *
 * 为什么不用 CSS grid：Cohtml 2.2 对 grid 的支持没有凭据（官方 index.css 里一次都没用），
 * 而 flex + 50% 宽度是它天天在用的写法。所以两列靠「flex-direction:row + flex:1 1 0」实现。
 *
 * 属性个数是奇数时最后一个自动占满整行（`bph-dfact-wide`）——
 * 半格空着会让人以为「这里还有一个属性没加载出来」。
 */
const FactList = ({ rows, t }: { rows: { k: string; v: React.ReactNode }[]; t: Translate }) => (
  <div className="bph-dfacts">
    {rows.map((r, i) => (
      <div key={i} className={"bph-dfact" + (i === rows.length - 1 && rows.length % 2 === 1 ? " bph-dfact-wide" : "")}>
        <span className="bph-dfact-k">{r.k}</span>
        <span className="bph-dfact-v">{r.v}</span>
      </div>
    ))}
  </div>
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

/** 缓存的网格：一串 <g> 节点 + 画布尺寸（由 b64 决定，内容变了才重算）。 */
interface TerrainMesh { node: React.ReactElement[]; w: number; h: number; viewBox: string }

/** 把 C# 那份 24×24 灰度格画成等距柱。纯函数、无副作用 —— 好让 useMemo 直接吃它。 */
function buildTerrainMesh(tr: { b64: string; cells: number }): TerrainMesh | null {
  const cells = tr.cells || 24;
  const bytes = b64Bytes(tr.b64);
  if (bytes.length < cells * cells) return null;
  const step = Math.max(1, Math.ceil(cells / 16));
  const cols = Math.floor(cells / step);
  const hw = 12;                       // 等距菱形半宽
  const hh = 6;                        // 等距菱形半高
  const heightScale = 46;              // 高程 → 视觉高度的缩放
  const originX = cols * hw + 14;
  const originY = 16;
  const rects: React.ReactElement[] = [];
  const groundY = (ix: number, iy: number) => (ix + iy) * hh + originY;
  const heightColor = (h: number): [string, string] => {
    const low: [number, number, number] = [52, 105, 74];
    const mid: [number, number, number] = [166, 142, 90];
    const high: [number, number, number] = [226, 230, 236];
    let c: [number, number, number];
    if (h < 0.5) {
      const k = h / 0.5;
      c = [
        Math.round(low[0] + (mid[0] - low[0]) * k),
        Math.round(low[1] + (mid[1] - low[1]) * k),
        Math.round(low[2] + (mid[2] - low[2]) * k),
      ];
    } else {
      const k = (h - 0.5) / 0.5;
      c = [
        Math.round(mid[0] + (high[0] - mid[0]) * k),
        Math.round(mid[1] + (high[1] - mid[1]) * k),
        Math.round(mid[2] + (high[2] - mid[2]) * k),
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
      const cx = ix * hw * 2 - iy * hw * 2 + originX;
      const top = [cx - hw, topY - hh, cx, topY, cx + hw, topY + hh, cx, topY + hh * 2].join(",");
      const left = [cx - hw, topY + hh, cx, topY + hh * 2, cx, gy + hh * 2, cx - hw, gy + hh].join(",");
      const right = [cx + hw, topY + hh, cx, topY + hh * 2, cx, gy + hh * 2, cx + hw, gy + hh].join(",");
      rects.push(
        <g key={iy * cols + ix}>
          <polygon points={left} fill={dark} />
          <polygon points={right} fill={dark} />
          <polygon points={top} fill={col} stroke={dark} strokeWidth="0.6" />
        </g>
      );
    }
  }
  const w = cols * hw * 2 + 28;
  const h = cols * hh * 2 + heightScale + 28;
  return { node: rects, w: w, h: h, viewBox: "0 0 " + w + " " + h };
}

/**
 * 地形晕渲：cells×cells 的等距柱。只在详情页这一屏存在。
 *
 * <b>v0.13.0 需求 3：整段用 useMemo 缓存（按 b64 那份数据），不再每次渲染重建。</b>
 * 作者那条「点进一张蓝图要卡一会」的另一半根因就在这里：这一块最多要建 16×16×3 = 768 个多边形，
 * 而它是**每次 React 重渲染**都从头算一遍 —— 而详情页在 meta 回来、点赞数回来、评论回来……
 * 任何一次状态变化都会重渲染。于是一次进页要算好几遍，每一遍都在 UI 线程上。
 * 缓存键是那一串 b64（内容变了才重算），与 C# 的缓存口径一致。
 */
const TerrainPreview = ({ d, t }: { d: DetailState; t: Translate }) => {
  const tr = d.terrain;
  const mesh = React.useMemo(() => (tr && tr.b64 ? buildTerrainMesh(tr) : null), [tr ? tr.b64 : ""]);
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
  // 这里开始是**纯计算**：mesh 由 useMemo 缓存（见函数头注释），重渲染不再重建这几百个节点。
  if (!mesh) return null;
  return (
    <div className="bph-terr">
      <div className="bph-terr-h">{t("TERRAIN_TITLE")}</div>
      <div className="bph-terr-img">
        <svg className="bph-terr-svg" viewBox={mesh.viewBox} preserveAspectRatio="none"
          xmlns="http://www.w3.org/2000/svg">
          <rect width={mesh.w} height={mesh.h} fill="#0d151f" />
          {mesh.node}
        </svg>
      </div>
      <div className="bph-terr-note">{t("TERRAIN_RANGE", {
        min: fmtM(tr.minCm || 0), max: fmtM(tr.maxCm || 0), step: String(tr.stepM || 0),
      })}</div>
    </div>
  );
};

/**
 * v0.11.0 需求 3：「玩家评论」这一块。位置在右栏下面、自己的滚动容器里（整页不滚，见样式 .bph-dcomments）。
 *
 * 三条与作者点名同源的口径：
 *  · **排序不信界面**：顺序是 C# 那边按「点赞数降序 → 最近回复时间降序 → 创建时间降序」算好的
 *    （Bpc/PostKit.Arrange，t3 离线钉着），前端只做渲染。这里绝不再排一遍 —— 两处排序迟早打架。
 *  · **数字只信服务端**：点赞数与「我点过没有」都是 Worker 那份答案。这里不本地 +1；
 *    点下去之后按钮先不动，等 C# 推回来的那一份新状态（否则网络一慢就是「数字跳两次」）。
 *  · 没部署 Worker（writeOn=false）时**整块不出现** —— 0.8.0 那条「假计数别摆着」的纪律照旧。
 *
 * 输入框钉在评论区底部（作者原话：「最底下有一个框，输入完点发送」）。
 * 删除只在自己的帖子上出现（判据是 C# 发的 `mine`，不是前端比对昵称字符串 —— 昵称会变，id 不变）。
 */
const Comments = ({ d, st, t }: { d: DetailState; st: UiState; t: Translate }) => {
  const [text, setText] = React.useState("");
  const [replyTo, setReplyTo] = React.useState<string>("");
  const [replyText, setReplyText] = React.useState("");
  const posts = d.posts || [];
  const bpId = (d.item && d.item.id) || "";
  const canPost = st.writeOn && !!bpId;
  const lang = st.lang;

  const ago = (unit: string, n: number): string => (unit ? t("AGO_" + unit.toUpperCase(), { n: n }) : "");
  // 一条帖子（评论或回复共用这一颗，回复只是缩进 + 没有「回复」那颗按钮）
  const Post = (p: PostRow, depth: number) => {
    const nick = p.author || t("ANONYMOUS");
    const isReply = depth > 0;
    return (
      <div key={p.id} className={"bph-post" + (isReply ? " bph-post-sub" : "")}>
        <span className="bph-post-av" style={{ background: avatarColor(p.authorId || nick) }}>
          <span className="bph-mini-txt">{nick.substr(0, 1).toUpperCase()}</span>
        </span>
        <div className="bph-post-body">
          <div className="bph-post-h">
            <span className="bph-post-nick">{nick}</span>
            {p.agoUnit ? <span className="bph-post-ago">{ago(p.agoUnit, p.agoN)}</span> : null}
          </div>
          {p.deleted
            // 软删的只摘正文、楼还在：一句「该评论已删除」把骨架说明白，别留一片空白让人以为渲染坏了
            ? <div className="bph-post-text bph-dim"><span>{t("POST_DELETED_NOTE")}</span></div>
            : <div className="bph-post-text">{p.body}</div>}
          <div className="bph-post-ops">
            {canPost && !p.deleted
              ? <button type="button" className={"bph-post-like" + (p.likedByMe ? " bph-post-like-on" : "")}
                title={t(p.likedByMe ? "POST_UNLIKE_TIP" : "POST_LIKE_TIP")}
                onClick={() => cmd("post", "like:" + bpId + ":" + p.id + ":" + (p.likedByMe ? "1" : "0"))}>
                <IconHeart size={12} color={p.likedByMe ? C.like : C.dim} filled={p.likedByMe} />
                <span className="bph-post-n">{prettyCount(p.likes || 0, lang)}</span>
              </button>
              : <span className="bph-post-like bph-post-off"><IconHeart size={12} color={C.dim} />
                <span className="bph-post-n">{prettyCount(p.likes || 0, lang)}</span></span>}
            {canPost && !isReply && !p.deleted
              ? <button type="button" className="bph-post-like bph-post-reply-btn" title={t("POST_REPLY_TIP")}
                onClick={() => { setReplyTo(replyTo === p.id ? "" : p.id); setReplyText(""); }}>
                <IconReply size={12} /><span>{t("POST_REPLY")}</span>
              </button>
              : null}
            {canPost && p.mine && !p.deleted
              ? <button type="button" className="bph-post-del" title={t("POST_DEL_TIP")}
                onClick={() => cmd("post", "del:" + bpId + ":" + p.id + ":")}>
                <IconTrash size={12} />
              </button>
              : null}
          </div>
          {p.replies && p.replies.length ? p.replies.map((r) => Post(r, 1)) : null}
          {/* 回复的输入框就在被回复那条下面：玩家不用往下滚去找那个通用输入框 */}
          {!isReply && replyTo === p.id
            ? <div className="bph-post-reply">
              <input className="bph-input bph-post-in" type="text" value={replyText} maxLength={90}
                placeholder={t("POST_REPLY_HINT", { name: nick })}
                onChange={(e: any) => setReplyText(String(e && e.target ? e.target.value : ""))}
                onKeyDown={(e: any) => {
                  if (e && e.key === "Enter" && replyText.trim()) {
                    cmd("post", "reply:" + bpId + ":" + p.id + ":" + replyText);
                    setReplyText(""); setReplyTo("");
                  }
                }}
              />
              <button type="button" className="bph-btn bph-btn-main bph-post-send"
                onClick={() => { if (!replyText.trim()) return; cmd("post", "reply:" + bpId + ":" + p.id + ":" + replyText); setReplyText(""); setReplyTo(""); }}>
                <span>{t("POST_SEND")}</span></button>
              <button type="button" className="bph-btn bph-post-cancel"
                onClick={() => { setReplyTo(""); setReplyText(""); }}>
                <IconClose size={11} /><span>{t("POST_CANCEL")}</span></button>
            </div>
            : null}
        </div>
      </div>
    );
  };

  return (
    <div className="bph-dcomments">
      <div className="bph-dsec-h"><IconComment size={14} />
        <span>{t("POST_TITLE", { n: String(d.postTotal || 0) })}</span></div>
      {/* 列表在自己肚子里滚（需求 3：整页不许滚）。输入框在滚动区**外面**，永远钉在底部。 */}
      <div className="bph-post-scroll">
        {posts.length === 0
          ? <div className="bph-post-empty"><span>{t(d.likeLoading ? "POST_LOADING" : "POST_EMPTY_LIST")}</span></div>
          : posts.map((p) => Post(p, 0))}
      </div>
      {canPost
        ? <div className="bph-post-form">
          <input className="bph-input bph-post-in" type="text" value={text} maxLength={90}
            placeholder={t("POST_PLACEHOLDER")} title={t("POST_RULE")}
            onChange={(e: any) => setText(String(e && e.target ? e.target.value : ""))}
            onKeyDown={(e: any) => { if (e && e.key === "Enter" && text.trim()) { cmd("post", "add:" + bpId + "::" + text); setText(""); } }}
          />
          <button type="button" className="bph-btn bph-btn-main bph-post-send"
            onClick={() => { if (!text.trim()) return; cmd("post", "add:" + bpId + "::" + text); setText(""); }}>
            <span>{t("POST_SEND")}</span></button>
        </div>
        : <div className="bph-post-form bph-dim"><span>{t("POST_OFF")}</span></div>}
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
  // 「!it」会把失败态吞进转圈里，玩家看到的就是永远在加载 —— 需求 7 要的是那句人话。
  // v0.11.0 需求 4：这一屏**不再自己挂一颗返回** —— 顶栏右上角那颗在任何非列表屏都画着，
  // 这里再放一颗就是「两个出口做同一件事」（作者点名的就是这一条）。
  // 那句人话 + 那行原始键留着：失败态要交代的是「为什么没东西可看」，不是再多给一个按钮。
  if (d.error) {
    return (
      <div className="bph-detail">
        <div className="bph-state">
          <IconWarning size={36} />
          <div className="bph-state-t">{t("DETAIL_ERR")}</div>
          <div className="bph-state-tech">{d.error}</div>
        </div>
      </div>
    );
  }
  // v0.13.0 需求 3：**进详情页不再先转一圈圈**。作者原话「为什么每次点进首页的一张模拟蓝图都要卡一会？」
  // 根因有两条，这一条是主体验：
  //  · 上一版这里 `d.loading || !it` 就直接返回一整屏转圈 —— 而卡片那一份数据（名字/封面/作者/面积/计数）
  //    **在点下去的那一刻 C# 就已经有了**（DetailService.Item 是同步塞进去的），只有 meta.json 还在网上跑。
  //    于是玩家看到的是「点了 → 整屏空白转圈 → 一两秒后突然全出来」。
  //  · 现在改成：拿不到 item 才转圈（那才是真的还没东西可画）；item 有了就**立刻铺满整页**，
  //    meta 里才有的那几项（资产清单、地形、道路总长、创建时间）先显示「—」，回来再自己补上。
  //    页面结构一帧都不跳，只是数字从「—」变成真值 —— 这就是「不卡」的观感来源。
  if (!it) {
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
  // v0.13.0 需求 9：**与上传页完全一致**的那一栏（建筑/道具/树/路长/路段/功能区/数据包）。
  // 行序、单位、取整都由 C# 的 Bpc.BlueprintInfo.Rows 决定，这里只负责画 —— 两页不许各算一遍。
  const infoRows = d.infoRows || [];
  const counts = d.counts;
  const assets = d.assets || [];
  // 资产清单的上限**两页共用一个数**（上传页也用这个）；200 是 C# 侧 BlueprintInfo.MAX_ASSETS，
  // 也就是「一份 meta 里最多会带这么多行」—— 再往上多画只会拖慢 Cohtml，而多出来的名字玩家也不看。
  const assetTotal = d.assetTotal || assets.length;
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
      {/* v0.11.0 需求 3：这一屏的版面按作者点名的分配走 ——
          · 左上 = 封面与地形（图占大头，玩家主要想看清这块地长什么样）
          · 左下 = **基本信息**（那一叠数字行 + 资产清单）
          · 右上 = 名称 / 类型 / 简介 + 「下载 / 套用」两颗
          · 右下 = 玩家评论（在自己的容器里滚，整页不滚）
          0.5.5 那版是「图 2/3 + 信息 1/3 一整列」，信息列从头排到尾，于是评论只能挤在最底下
          —— 那一屏其实是要滚的，而作者明确说「整个界面不允许出现滚动条」。 */}
      <div className="bph-dleft">
        <div className="bph-dcover">
          {it.cover ? <img src={it.cover} alt="" /> : <PlanCover it={it} />}
        </div>
        {/* v0.11.0 需求 3：这一排只留**两个可点的数**（点赞 / 套用）。
            面积、资产数在下面的基本信息那一叠里有，这里再摆一遍就是作者点名要的「重复信息」。 */}
        <div className="bph-dstrip">
          {st.writeOn
            ? <button type="button" className={"bph-dstat bph-dlike" + (d.liked ? " bph-dlike-on" : "")}
              title={t(d.liked ? "UNLIKE_TIP" : "LIKE_TIP")}
              onClick={() => cmd(d.liked ? "unlike" : "like", it.id)}>
              <IconHeart size={13} color={d.liked ? C.like : C.dim} filled={!!d.liked} />
              <span className="bph-dstat-n">{prettyCount(it.likes || 0, st.lang)}</span>
            </button>
            : null}
          <span className="bph-dstat" title={t("APPLIES_TIP")}><IconDownload size={13} />
            <span className="bph-dstat-n">{prettyCount(it.applies || 0, st.lang)}</span></span>
        </div>
        {/* 基本信息：压在左下（需求 3）。这一块自己滚 —— 它是这一列里唯一「内容可多可少」的部分，
            地形预览与那一叠数字行、资产清单都住在它肚子里（固定开销只剩封面与面积条两笔，
            「整页不滚」才立得住；量出来的那条判据见 verify-ui 里 fit:.bph-dleft 那一行）。
            v0.11.0 需求 4：「分节」那一整块撤了（五个内部节名与哈希对玩家没有决策价值）；
            资产清单留着：它回答「我要不要先装某个 MOD」，是决定套不套用的依据。 */}
        <div className="bph-dinfo">
          <div className="bph-dsec-h">{t("DETAIL_FACTS")}</div>
          {/* v0.12.0 需求 7：这一叠改成**两列一格**（一行放两个属性），竖向占用减半。
              顺序有意排过：同类的挨着 —— 名字/面积、范围/楼数、道具/分区、路段/体积、
              创建/更新，最后「要不要装 MOD」自己占满一整行（它是最长的一句，半格会被压断行）。

              v0.12.0 补：**属性排在晕渲图前面**。原来晕渲图在最上面，它是一张定高 96rem 的图，
              一进来就把这一屏的可见高度吃掉一半 —— 属性被挤到滚动区底下，玩家得先滚一下才看得见
              「这块地多大、几栋楼」。数字是决策依据，图是锦上添花，所以数字在前、图在后。 */}
          {/* meta 还没到：给一句不刺眼的「正在补全」，别让「—」看起来像失败 */}
          {d.loading ? <div className="bph-dloading"><IconSpinner size={12} /><span>{t("DETAIL_LOADING")}</span></div> : null}
          <FactList t={t} rows={[
            { k: t("DETAIL_DISTRICT"), v: d.districtName || "—" },
            { k: t("DETAIL_SIZE"), v: t("CARD_AREA", args) },
            // v0.13.0 需求 5/9：数据包大小与上传页同一位置（面积右边），两页对得上
            { k: t("INFO_PACKAGE"), v: d.pkgValue ? d.pkgValue + " " + t("UNIT_" + (d.pkgUnit || "b").toUpperCase()) : "—" },
            { k: t("DETAIL_EXTENT"), v: Math.round(d.widthM || 0) + " × " + Math.round(d.depthM || 0) + " m" },
            // v0.13.0 需求 9：这一叠与上传页的「蓝图信息」**同一份口径**（C# 的 BlueprintInfo.Rows 算好的）。
            // 上一版这里自己数 counts 里的字段，于是两页的单位与取整迟早各说一套。
            ...infoRows.map((r) => ({
              k: t("INFO_" + r.k),
              v: r.v + (r.u ? " " + t("UNIT_" + r.u.toUpperCase()) : ""),
            })),
            { k: t("DETAIL_CREATED"), v: d.createdAt || "—" },
            { k: t("DETAIL_UPDATED"), v: it.agoUnit ? t("AGO_" + it.agoUnit.toUpperCase(), { n: it.agoN }) : "—" },
            // 「要不要先装 MOD」是决定套不套用的依据，所以它留在基本信息这一叠里（需求 4 撤的是分节/哈希那一类）。
            { k: t("DETAIL_NEEDS_MOD"), v: modded.length
                ? t("APPLY_NEEDS_MOD", { n: String(modded.length) })
                : t("APPLY_VANILLA") },
          ]} />

          {/* 晕渲图排在属性之后（理由见上）。它是「这块地长什么样」的一眼印象，
              96rem 定高，player 想看地形就往这里看；但它不该挡在数字前面。 */}
          <div className="bph-terr-gap" />
          <TerrainPreview d={d} t={t} />

          {/* 资产清单留着（需求 4 点名「保留 assets 与路网名」）：它回答的是「我要不要先装某个 MOD」，
              是决定套不套用的依据，不是装饰。v0.11.0 只把上面那块「分节」撤了 ——
              五个内部节名加一串哈希对玩家没有决策价值，而那一屏的位置要留给评论。 */}
          {assets.length
            ? <>
              <div className="bph-dsec-h">{t("DETAIL_ASSETS", { n: String(assetTotal) })}</div>
              <div className="bph-dassets">
                {/* v0.13.0 需求 5：「下面再列出**所有**资产清单」；需求 9：两页一致。
                    上一版这里只画前 60 项、剩下用一个「+N」糊过去 —— 而上传页画的是 200 项，两页对不上，
                    而且 60 是个没有任何出处的数字。现在两页用**同一个上限**（ASSET_CHIP_MAX），
                    真超了就按同一句话交代「显示前 M / 共 N」，不再拿一个裸 +N 让人猜。 */}
                {assets.slice(0, ASSET_CHIP_MAX).map((a, i) => (
                  <span key={i} className={"bph-dasset" + (a.modId || a.modName ? " bph-dasset-mod" : "")}
                    title={a.modName || a.kind}>{a.name}</span>
                ))}
                {assetTotal > assets.length || assets.length > ASSET_CHIP_MAX
                  ? <span className="bph-dasset bph-dim">
                    +{assetTotal - Math.min(assets.length, ASSET_CHIP_MAX)}
                  </span>
                  : null}
              </div>
              {assetTotal > Math.min(assets.length, ASSET_CHIP_MAX)
                ? <div className="bph-dasset-note">
                  {t("ASSETS_SHOWN", { m: String(Math.min(assets.length, ASSET_CHIP_MAX)), n: String(assetTotal) })}
                </div>
                : null}
            </>
            : null}
        </div>
      </div>

      {/* 右列：上面是「这是什么 + 我要不要把它放进我的城市」，下面是玩家评论 */}
      <div className="bph-dright">
        <div className="bph-dhead">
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
        </div>{/* /bph-dhead —— 「放进你的城市」不在这里面了（v0.13.0 需求 9 把它挪到右栏底部） */}

        {/* 评论在自己的容器里滚，整页不滚（0.11.0 需求 3 的口径不变）。
            没部署 Worker 时这一整块不出现（writeOn=false）。 */}
        {st.writeOn ? <Comments d={d} st={st} t={t} /> : null}

        {/* v0.13.0 需求 9：「放进你的城市」这一块**放到右栏底部**（作者原话），
            并且「下面的套用不扣钱这些不用显示说明」—— 那两句（不扣钱 / 地形不套）整条撤掉。
            留下的只有**真实状态**：落点从哪来、进度多少、跳过了几项、失败为什么。
            已下载的那一张：套用右边多一颗**删除**，删的是本机那一份（与本机库同一份数据，`del:lib:`）。 */}
        <div className="bph-dapply">
          <div className="bph-dapply-t">{t("APPLY_TITLE")}</div>
          <div className="bph-btn-row">
            {!d.downloaded
              ? <div className="bph-btn bph-btn-main" onClick={() => cmd("dl", it.id)}>
                <IconDownload size={13} /><span>{t("BTN_DOWNLOAD")}</span></div>
              : <div className={"bph-btn bph-btn-main" + (busy || !onDistrict ? " bph-btn-off" : "")}
                title={onDistrict ? t("APPLY_GO_TIP") : t("APPLY_NEEDS_ANCHOR")}
                onClick={() => { if (!busy && onDistrict) cmd("apply", it.id); }}>
                <IconArea size={13} /><span>{t("BTN_APPLY")}</span></div>}
            {/* v0.13.0 需求 9：下载过的蓝图，套用右边一颗删除（作者原话「如果下载过了，在套用按钮右边再加个删除的按钮，
                这些操作都是跟已下载的蓝图界面的数据打通的」）。走的就是本机库那条删除（先二次确认）。 */}
            {d.downloaded
              ? <div className="bph-btn bph-btn-del" title={t("DEL_TIP_LIB")}
                onClick={() => cmd("del", "lib:" + it.id)}>
                <IconTrash size={13} /><span>{t("BTN_DELETE")}</span></div>
              : null}
            {/* 需求 2：只有我自己发过的那几张有「编辑」—— 点它带着原来的名字/类型/简介回上传视图 */}
            {d.mine
              ? <div className="bph-btn" onClick={() => cmd("upform", "edit:" + it.id)}><span>{t("BTN_EDIT")}</span></div>
              : null}
            {d.apply && d.apply.canUndo
              ? <div className="bph-btn bph-btn-warn" onClick={() => cmd("applyundo")}><span>{t("APPLY_UNDO")}</span></div>
              : null}
            <div className="bph-spacer" />
            {d.downloaded
              ? <div className="bph-btn bph-btn-lib" onClick={() => cmd("libgo")}>
                <IconBox size={13} /><span>{t("BTN_LIBRARY")}</span></div>
              : null}
          </div>
          {/* 落点那一句话只在**还没选中区**的时候说：选中之后它就是废话，而按钮已经不灰了 */}
          {!onDistrict ? <div className="bph-dapply-s"><span>{t("APPLY_NEEDS_ANCHOR")}</span></div> : null}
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
          {/* 带冒号的那一种（prefab-query:NetPiece / apply:23）是**排障用的原始键**，不是文案。 */}
          {ap && ap.phase === "failed" && failTech(ap.detail)
            ? <div className="bph-state-tech">{failTech(ap.detail)}</div>
            : null}
          {ap && ap.skipped
            ? <div className="bph-dapply-s"><span>{t("APPLY_SKIPPED", { n: String(ap.skipped) })}</span></div>
            : null}
        </div>
      </div>
    </div>
  );
};
