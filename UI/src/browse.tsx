import React, { useEffect, useRef, useState } from "react";
import { C, IconArea, IconBack, IconBox, IconDownload, IconOutbox, IconSearch, IconSpinner, IconTrash, IconUpload, IconWarning } from "./icons";
import { areaArgs, areaSlugFor, avatarColor, CAT_COLOR, cmd, coverPlan, ItemCard, Option, UiState } from "./api";
import { LArgs, Translate, prettyCount } from "./l10n";

/**
 * 浏览区。两条纪律：
 *  · 所有筛选/排序/翻页只发一条 Cmd 给 C#，面板自己不持有任何列表状态（C# 是唯一真值源，重开面板一定是同一个视图）。
 *  · 句子和单位词一律来自 t(slug)（游戏本地化词典），本文件里**一个玩家可见的中英文字都不许出现**。
 */

/**
 * 左栏：类型清单 + **选中那一类的定义说明**（需求 9）。
 * 说明放在清单下方而不是面板顶部：0.3.1 之前它是跟着标题走的，实机上那一行根本没显示出来，
 * 而且左栏本来就是「看名字选一类」的地方，定义紧贴名字列表才读得下去。
 *
 * <b>v0.13.0 需求 1：类型改成多选（点已选的 = 取消），「全部」是单选语义并用一条分隔线隔开。</b>
 * 作者原话：「首页、我发布的蓝图、草稿箱的界面左侧的社区类型都可以多选（选全部当然只能单一，
 * 把全部和下面的类型隔开来，加一条线之类的）。」
 *  · 选中态由 C# 那格 `selected` 决定（前端不留第二份），点一下发 `cmd("cat", id)`，翻转在服务端；
 *  · 「全部」仍然是 id=all：按它 = 清空整组选择（C# 的 SetCategory 就是这个语义），
 *    所以它永远不会与下面那七颗同时亮着 —— 分隔线就是在视觉上把这条规则讲清楚。
 */
export const SideBar = ({ st, t }: { st: UiState; t: Translate }) => {
  const descSlug = st.catDescSlug || "";
  const all = st.categories.filter((c) => c.id === "all")[0];
  const rest = st.categories.filter((c) => c.id !== "all");
  // 两个本机池子（已下载 / 草稿箱）与工坊首页共用这一栏，但它们「只剩一个出口」：
  // v0.13.0 需求 4：「草稿箱和已下载的蓝图的界面左下角都只显示『返回社区工坊』，不要显示另一个的按钮，
  // 而且返回按钮的位置要一致。」—— 所以在这两屏里只画**那一颗**，位置固定在左栏最下面（同一个槽位）。
  const inPool = !!(st.lib || st.drafts);
  return (
    <div className="bph-side">
      <div className="bph-side-h">{t("TYPE_TITLE")}</div>
      {all ? (
        <div
          className={"bph-cat bph-cat-all" + (all.selected ? " bph-cat-on" : "")}
          title={t("CAT_ALL_TIP")}
          onClick={() => cmd("cat", "all")}
        >
          <span className="bph-cat-dot" style={{ background: CAT_COLOR[all.id] || C.accent }} />
          <span className="bph-cat-name">{t(all.slug)}</span>
          <span className="bph-cat-n">{all.count > 0 ? String(all.count) : ""}</span>
        </div>
      ) : null}
      {/* 分隔线：作者点名「全部和下面的类型隔开来，加一条线之类的」。它不是装饰，是在讲一条规则：
          上面那颗是单选（清空选择），下面这一组才是多选。 */}
      <div className="bph-side-sep" />
      {rest.map((cat) => (
        <div
          key={cat.id}
          className={"bph-cat" + (cat.selected ? " bph-cat-on" : "")}
          title={cat.descSlug ? t(cat.descSlug) : (cat.slug ? t(cat.slug) : cat.label)}
          onClick={() => cmd("cat", cat.id)}
        >
          <span className="bph-cat-dot" style={{ background: CAT_COLOR[cat.id] || C.accent }} />
          <span className="bph-cat-name">{cat.slug ? t(cat.slug) : cat.label}</span>
          {/* 多选时选中态还要有一个**不只靠颜色**的标记：色弱玩家看不出蓝边（作者本轮没提，但这是同一处改动的自然要求）。
              用一颗小勾（内联 SVG，不用字符实体 —— 0.3.x 起界面里不塞字符符号）。 */}
          {cat.selected ? <CheckMark /> : null}
          <span className="bph-cat-n">{cat.count > 0 ? String(cat.count) : ""}</span>
        </div>
      ))}
      {descSlug ? <div className="bph-side-desc">{t(descSlug)}</div> : null}
      <div className="bph-spacer" />
      {/* 需求 6：这一屏的数据源可以是工坊，也可以是**本机已下载**。切换按钮钉在左栏最下面 ——
          它是「换个池子看」而不是「换个筛选」，所以不混进上面那一列类型里。
          0.9.0 需求 1：作者实机说它「简陋」—— 原来它复用类型清单那一行（一个点 + 一行小字），
          现在是一颗正经按钮：固定高度、有底色与描边、图标 + 文字居中成一组，选中态另有反馈。

          v0.12.0 需求 2：下面多了一颗「草稿箱」。作者定案「退出登录不删已下载与草稿」，
          于是这两样本机内容就不能再藏在**个人页**里 —— 个人页未登录时整块是空的，
          草稿箱跟着进不去就说不通了。所以它与「已下载」并排钉在首页左下角，两者同构：
          点一下换数据源、进那一屏，卡片、筛选、分页全部复用同一套。
          两颗互斥（C# 那边进一个清另一个），这里按 st.lib / st.drafts 各自显示选中态。

          v0.13.0 需求 4：进了这两个池子之后**只留一颗返回键**（作者点名），而且位置与其他屏一致。 */}
      {inPool ? (
        <div className="bph-lib bph-lib-on" title={t("BTN_BACK_TO_WORKSHOP")} onClick={() => cmd("backshop")}>
          <IconBack size={15} color={C.accent} />
          <span className="bph-lib-t">{t("BTN_BACK_TO_WORKSHOP")}</span>
        </div>
      ) : (
        <>
          <div className="bph-lib" title={t("BTN_LIBRARY")} onClick={() => cmd("lib")}>
            <IconBox size={15} color={C.accent} />
            <span className="bph-lib-t">{t("BTN_LIBRARY")}</span>
          </div>
          <div className="bph-lib bph-lib-drafts" title={t("BTN_DRAFTBOX")} onClick={() => cmd("draftsgo")}>
            <IconOutbox size={15} color={C.accent} />
            <span className="bph-lib-t">{t("BTN_DRAFTBOX")}</span>
          </div>
        </>
      )}
    </div>
  );
};

/** 选中那个小勾。内联 SVG —— 界面里不塞字符实体（Cohtml 的字体链不保证有 ✔）。 */
const CheckMark = () => (
  <svg className="bph-cat-check" width="10" height="10" viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">
    <path d="M4 12.5 L9.5 18 L20 6.5" fill="none" stroke={C.accent} strokeWidth="3"
      strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

const Chevron = () => (
  <svg width="10" height="10" viewBox="0 0 24 24" style={{ marginLeft: "5rem" }} xmlns="http://www.w3.org/2000/svg">
    <path d="M6 9.5 12 15.5 18 9.5" fill="none" stroke={C.dim} strokeWidth="2.4" strokeLinecap="round" />
  </svg>
);

/**
 * 面积/排序两个下拉（需求 5）：**开合状态不在自己肚子里**，由 MenuBar 统一持有 openId。
 * 于是点另一个 = openId 变成另一个（当前这个自动收起），点别处 = 遮罩把 openId 清空。
 * 遮罩是 position:fixed 铺满屏幕的一层透明 div（Cohtml 里 blur 时序不稳，实测这层比 blur 可靠），
 * .bph-drop 自己 z-index 高于它，菜单才不会被遮罩盖住。
 */
export const Dropdown = ({
  label, current, options, onPick, t, id, open, onToggle,
}: {
  label: string;
  current: string;
  options: Option[];
  onPick: (id: string) => void;
  t: Translate;
  id: string;
  open: boolean;
  onToggle: (id: string | null) => void;
}) => {
  const active = options.filter((o) => o.id === current)[0] || options[0];
  return (
    <div className="bph-drop">
      <div className="bph-drop-btn" onClick={() => onToggle(open ? null : id)}>
        <span className="bph-drop-cur">{label}</span>
        <span>{active ? (active.slug ? t(active.slug) : active.label) : ""}</span>
        <Chevron />
      </div>
      {open ? (
        <div className="bph-drop-menu">
          {options.map((o) => (
            <div
              key={o.id}
              className={"bph-drop-item" + (o.id === current ? " bph-drop-item-on" : "")}
              onClick={() => { onToggle(null); onPick(o.id); }}
            >
              {o.slug ? t(o.slug) : o.label}
            </div>
          ))}
        </div>
      ) : null}
    </div>
  );
};

export const MenuBar = ({ st, t }: { st: UiState; t: Translate }) => {
  const m = st.menu!;
  const [text, setText] = useState(m.search);
  const [focus, setFocus] = useState(false);
  const [openId, setOpenId] = useState<string | null>(null);
  const timer = useRef<number | null>(null);

  // C# 改了条件（例如点「清空筛选」）时把输入框拉回来，否则前端会留着后端已经不用的词
  useEffect(() => { setText(m.search); }, [m.search]);
  useEffect(() => () => { if (timer.current !== null) window.clearTimeout(timer.current); }, []);

  const push = (v: string) => {
    if (timer.current !== null) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => cmd("search", v), 260);   // 打字不逐字符打后端
  };

  return (
    <div className="bph-menu">
      {openId ? <div className="bph-drop-scrim" onClick={() => setOpenId(null)} /> : null}
      {/* 需求 6 的那句换算：1u 是多大的单元格、一个地图区块等于多少 u。数字全由 C# 按常量算 */}
      <span className="bph-tile">{t("TILE_HINT", { cellm: st.cellM || "8", tileu: st.tileU || "6070.4" })}</span>
      {/* :focus-within 在 Cohtml 里不认（实机日志点名），所以高亮框靠自己的 focus 状态类 */}
      <div className={"bph-search" + (focus ? " bph-search-on" : "")}>
        <IconSearch size={15} />
        <input
          type="text"
          value={text}
          placeholder={t("SEARCH_PLACEHOLDER")}
          onChange={(e) => { setText(e.target.value); push(e.target.value); }}
          onFocus={() => setFocus(true)}
          onBlur={() => setFocus(false)}
        />
      </div>
      <div className="bph-spacer" />
      <Dropdown id="area" open={openId === "area"} onToggle={setOpenId}
        label={t("AREA_TITLE")} current={m.area} options={m.areas} onPick={(id) => cmd("area", id)} t={t} />
      <Dropdown id="sort" open={openId === "sort"} onToggle={setOpenId}
        label={t("SORT_TITLE")} current={m.sort} options={m.sorts} onPick={(id) => cmd("sort", id)} t={t} />
    </div>
  );
};

/**
 * 无封面时的占位图案：内联 `<svg>`（不吃 data URI，见 api.coverPlan 的注释）。
 * 0.8.0 需求 5：个人页草稿箱那两栏要「和蓝图列表一样」，所以这一格图案导出共用 ——
 * 两处各写一份的话，改配色时必然只改到一边。
 */
export const CoverPlaceholder = ({ cats, id }: { cats: string; id: string }) => {
  const plan = coverPlan(cats, id);
  return (
    <svg className="bph-cover-svg" viewBox="0 0 100 70" preserveAspectRatio="none" xmlns="http://www.w3.org/2000/svg">
      <rect width="100" height="70" fill="#101a26" />
      <g fill="none" stroke="#ffffff" strokeOpacity="0.07" strokeWidth="0.4">
        <path d="M0 23 H100M0 60 H100M67 0 V70" />
      </g>
      <g fill={plan.color} opacity="0.85">
        {plan.blocks.map((b, i) => <rect key={i} x={b.x} y={b.y} width={b.w} height={b.h} rx="1.5" opacity={b.o} />)}
      </g>
      <g fill="none" stroke={plan.color} strokeWidth="0.7" opacity="0.55">
        <path d="M0 46 H100" />
        <path d="M34 0 V70" />
      </g>
    </svg>
  );
};

/** 相对时间：档位与数字由 C# 算（BrowseKit.AgoParts，离线测过），这里只把词交给词典。 */
const agoText = (t: Translate, it: ItemCard): string => {
  if (!it.agoUnit) return "";
  const args: LArgs = { n: it.agoN };
  return t("AGO_" + it.agoUnit.toUpperCase(), args);
};

/**
 * 一张卡片。`del` 非空时封面右下角（**面积那一排**，不是名字那一排 —— 作者点名过位置）
 * 多一颗红色垃圾桶：v0.11.0 需求 1。
 *  · `mine` = 我发布的（走服务器删，Worker 判 id）；
 *  · `lib`  = 已下载的（只删本机副本）；
 *  · 草稿箱那张用的是 profile.tsx 里的 DraftCard，同一条命令、where 写 `draft`。
 * 点它先弹二次确认（C# 那边的 ConfirmLayer），这里不直接删 —— 删除是不可逆动作。
 * `stopPropagation` 必须有：卡片整张都是「进详情」的点击区，冒泡上去就会变成
 * 「按删除的同时打开了详情页」。
 */
export const Card = ({ it, t, lang, del, open }: {
  it: ItemCard; t: Translate; lang: string;
  del?: "mine" | "lib" | "draft";
  /** v0.13.0 需求 4：草稿箱那一屏的卡片点开 = **回那张表单接着改**（不是详情页）。 */
  open?: "detail" | "draft";
}) => {
  const catColor = CAT_COLOR[((it.cats || "").split(",")[0] || "").trim()] || C.accent;
  const areaText = t(areaSlugFor(it), areaArgs(it));
  // v0.13.0：**本机自己的内容**（草稿）不画作者那一格。
  // 退出登录后没有署名可显示，而画「匿名玩家」会让玩家以为那是别人发的东西 ——
  // 草稿是自己的，这一点比「作者名」重要。工坊与本机库的条目照旧画（那些确实有作者）。
  const own = !!it.own;
  const nick = it.author || t("ANONYMOUS");
  return (
    <div className="bph-card" title={open === "draft" ? t("DRAFT_OPEN_TIP") : ""}
      onClick={() => { if (open === "draft") cmd("upform", "draft:" + it.id); else cmd("detail", it.id); }}>
      <div className="bph-cover">
        {it.cover ? <img src={it.cover} alt="" /> : <CoverPlaceholder cats={it.cats || ""} id={it.id} />}
        <span className="bph-catbar" style={{ background: catColor }} />
        <div className="bph-strip">
          {/* title 是玩家看得见摸得着的悬停提示，必须走词条；面积与卡片脚注同一句（需求 6：按 u 讲） */}
          <span className="bph-area" title={t(areaSlugFor(it), areaArgs(it))}>{areaText}</span>
          <div className="bph-stat" title={t("APPLIES_TIP")}>
            <IconDownload size={13} color={C.download} />
            <span className="bph-stat-n">{pretty(it.applies || 0, lang)}</span>
          </div>
          {/* v0.13.0 需求 4：草稿按过「上传工坊」之后那枚「待上架」小标（0.8.0 需求 5 的同一句实话） */}
          {it.queued ? <span className="bph-tag"><span>{t("DRAFT_QUEUED")}</span></span> : null}
          {/* v0.11.0 需求 1：删除。只有调用方给了 `del` 才画（首页工坊列表不给，删不动别人的东西）。 */}
          {del
            ? <button type="button" className="bph-del"
              title={t(del === "mine" ? "DEL_TIP_MINE" : del === "draft" ? "DEL_TIP_DRAFT" : "DEL_TIP_LIB")}
              onClick={(e) => { e.stopPropagation(); cmd("del", del + ":" + it.id); }}>
              <IconTrash size={13} />
            </button>
            : null}
        </div>
      </div>
      {/* 0.7.0 需求 3：名称 · 作者 · 时间挤同一排，卡片脚注从两行变一行 —— 省下来的竖向空间让封面
          在整张卡片里的占比从 74% 提到 83%（封面本身仍是 16:9 = 256×144rem：Cohtml 不吃 object-fit，
          改高度会把所有玩家封面拉变形，所以「更大」只能靠减少脚注占的垂直空间来给）。 */}
      <div className="bph-foot">
        <span className="bph-name" title={it.desc || it.name}>{it.name}</span>
        <span className={own ? "bph-by bph-by-own" : "bph-by"} title={own ? "" : nick}>
          {own ? null : <>
            <span className="bph-mini-av" style={{ background: avatarColor(it.authorId || it.author) }}>
              <span className="bph-mini-txt">{nick.substr(0, 1).toUpperCase()}</span>
            </span>
            <span>{nick}</span>
          </>}
        </span>
        <span className="bph-when">{agoText(t, it)}</span>
      </div>
    </div>
  );
};

// 计数缩写（原版 UI 同口径）
const pretty = (n: number, lang: string): string => prettyCount(n, lang);

const PageCell = ({ n, cur, onGo }: { n: number; cur: number; onGo: (n: number) => void }) => (
  <div className={"bph-pg" + (n === cur ? " bph-pg-on" : "")} onClick={() => onGo(n)}>{String(n)}</div>
);

const Arrow = ({ left, off, onGo }: { left: boolean; off: boolean; onGo: () => void }) => (
  <div className={"bph-pg" + (off ? " bph-pg-off" : "")} onClick={() => { if (!off) onGo(); }}>
    <svg width="12" height="12" viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">
      <path d={left ? "M15 5l-7 7 7 7" : "M9 5l7 7-7 7"} fill="none" stroke={off ? C.dim : C.text}
        strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  </div>
);

/**
 * 首页 / 末页（需求 6）：一页 20 张之后翻页次数变少但每次跳得更远，来回翻更费事，
 * 所以两端各给一颗双箭头。图形仍然用 path 画（Cohtml 不吃 emoji，也不该往界面里塞字符实体）。
 */
const Edge = ({ left, off, tip, onGo }: { left: boolean; off: boolean; tip: string; onGo: () => void }) => (
  <div className={"bph-pg bph-pg-edge" + (off ? " bph-pg-off" : "")} title={off ? "" : tip}
    onClick={() => { if (!off) onGo(); }}>
    <svg width="15" height="12" viewBox="0 0 26 24" xmlns="http://www.w3.org/2000/svg">
      <path d={left ? "M14 5l-7 7 7 7" : "M12 5l7 7-7 7"} fill="none" stroke={off ? C.dim : C.text}
        strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
      <path d={left ? "M21 5l-7 7 7 7" : "M5 5l7 7-7 7"} fill="none" stroke={off ? C.dim : C.text}
        strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  </div>
);

export const Pager = ({ st, t }: { st: UiState; t: Translate }) => {
  const m = st.menu!;
  if (m.pages <= 0) return null;
  const cells: number[] = [];
  const from = Math.max(1, Math.min(m.page - 2, m.pages - 4));
  for (let i = 0; i < 5; i++) {
    const n = from + i;
    if (n > m.pages) break;
    cells.push(n);
  }
  return (
    <div className="bph-pager">
      <Edge left off={m.page <= 1} tip={t("PAGER_FIRST")} onGo={() => cmd("page", 1)} />
      <Arrow left off={m.page <= 1} onGo={() => cmd("page", m.page - 1)} />
      {cells.map((n) => <PageCell key={n} n={n} cur={m.page} onGo={(v) => cmd("page", v)} />)}
      <Arrow left={false} off={m.page >= m.pages} onGo={() => cmd("page", m.page + 1)} />
      <Edge left={false} off={m.page >= m.pages} tip={t("PAGER_LAST")} onGo={() => cmd("page", m.pages)} />
      <span className="bph-count">
        {t("PAGER_TOTAL", { total: m.total })}
        {st.truncated ? " · " + t("TRUNC_NOTE", { max: st.maxItems || 300 }) : ""}
      </span>
    </div>
  );
};

/** 四态：加载中 / 库里没东西 / 条件太严 / 网络或校验失败。报错一定要给一句人话 + 一行技术信息 + 一个能按的按钮。 */
export const StateArea = ({ st, t }: { st: UiState; t: Translate }) => {
  if (st.status === "loading") {
    return (
      <div className="bph-state">
        <div className="bph-spin"><IconSpinner size={44} /></div>
        <div className="bph-state-t">{t("STATUS_LOADING")}</div>
        {st.statusDetail ? <div className="bph-state-s">{st.statusDetail}</div> : null}
      </div>
    );
  }
  if (st.status === "error") {
    return (
      <div className="bph-state">
        <IconWarning size={40} color={C.danger} />
        <div className="bph-state-t">{t(st.statusSlug || "ERR_TITLE")}</div>
        {st.statusDetail ? <div className="bph-state-tech">{st.statusDetail}</div> : null}
        <div className="bph-btn-row">
          <div className="bph-btn bph-btn-warn" onClick={() => cmd("retry")}><span>{t("BTN_RETRY")}</span></div>
        </div>
      </div>
    );
  }
  // v0.12.0 需求 2：草稿箱空着说的话又不一样（三个池子三句，别混用）
  if (st.status === "drafts") {
    return (
      <div className="bph-state">
        <IconOutbox size={40} color={C.dim} />
        <div className="bph-state-t">{t("DRAFTBOX_EMPTY")}</div>
        <div className="bph-state-s">{t("DRAFTBOX_EMPTY_HINT")}</div>
        <div className="bph-btn-row">
          <div className="bph-btn bph-btn-lib" onClick={() => cmd("upform")}>
            <IconUpload size={13} /><span>{t("DUPLOAD_TITLE")}</span></div>
        </div>
      </div>
    );
  }
  // 需求 6：本机库是空的 ≠ 工坊是空的 —— 说的话要不一样，给的下一步也不一样
  if (st.status === "library") {
    return (
      <div className="bph-state">
        <IconArea size={40} color={C.dim} />
        <div className="bph-state-t">{t("LIB_EMPTY")}</div>
        <div className="bph-state-s">{t("LIB_EMPTY_HINT")}</div>
        <div className="bph-btn-row">
          {/* 裸文字在 Cohtml 的 flex 容器里排布不可靠（0.4.0 那颗登录按钮就是这么空着的），
              所有按钮文字一律包进 <span>；这一颗和左栏、详情页同一套配色（需求 1） */}
          <div className="bph-btn bph-btn-lib" onClick={() => cmd("lib")}>
            <IconBack size={13} /><span>{t("BTN_BACK_TO_WORKSHOP")}</span></div>
        </div>
      </div>
    );
  }
  if (st.status === "empty") {
    return (
      <div className="bph-state">
        <IconArea size={40} color={C.dim} />
        <div className="bph-state-t">{t("EMPTY_TITLE")}</div>
        <div className="bph-state-s">{t("EMPTY_HINT")}</div>
      </div>
    );
  }
  return (
    <div className="bph-state">
      <IconSearch size={34} color={C.dim} />
      <div className="bph-state-t">{t("NORESULT_TITLE")}</div>
      <div className="bph-state-s">{t("NORESULT_HINT")}</div>
      <div className="bph-btn-row">
        <div className="bph-btn" onClick={() => { cmd("search", ""); cmd("area", "all"); }}>
          <span>{t("BTN_CLEAR")}</span></div>
      </div>
    </div>
  );
};

export const BrowseBody = ({ st, t }: { st: UiState; t: Translate }) => (
  <div className="bph-body">
    <SideBar st={st} t={t} />
    <div className="bph-main">
      <MenuBar st={st} t={t} />
      {st.status === "ready" && st.items.length > 0 ? (
        <>
          {/* 网格放进滚动容器里：一页 20 张本来就超出一屏，让它滚，而不是像 0.4.0 那样被裁到面板底（需求 1） */}
          <div className="bph-scroll">
            <div className="bph-grid">
              {/* v0.11.0 需求 1：只有「本机已下载」那一屏给删除（删的是自己盘上的副本）。
                  工坊首页那张不给 —— 那不是我们的东西。
                  v0.13.0 需求 4：草稿箱那一屏同样给一颗红的 —— 作者原话「草稿箱界面的蓝图同样加个删除的红色按钮」。
                  两处都只删本机那一份，语义不同但入口同形（`del` 的 where 段决定 C# 走哪条路）。 */}
              {st.items.map((it) => (
                <Card key={it.id} it={it} t={t} lang={st.lang}
                  open={st.drafts ? "draft" : "detail"}
                  del={st.drafts ? "draft" : st.lib ? "lib" : undefined} />
              ))}
            </div>
          </div>
          <Pager st={st} t={t} />
        </>
      ) : (
        <StateArea st={st} t={t} />
      )}
    </div>
  </div>
);
