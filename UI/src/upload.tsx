import React from "react";
import { cmd, useUiState, type PickRow, type Shot, type UploadViewState } from "./api";
import { useT } from "./l10n";
import { C, IconClose, IconLogo, IconRefresh, IconUpload, IconWarning } from "./icons";

/**
 * 上传/编辑那一屏（需求 2/3/5）。
 *
 * 三条口径：
 *  · **状态只在 C#**：这一块画的全是 `uploadview` 里发出来的东西（选了哪块地、收件进来几张图、
 *    表单填了什么）。前端不留第二份表单值 —— 0.3.x 的透明度就是因为两边各存一份才对不上的。
 *  · **蓝图与区无关**（需求 2）：这一屏只有「这块地采谁」，生成完不留下「这个区 = 这张蓝图」。
 *    要改内容就点这张卡的「编辑」重新进来；要换地就用「重新选择区域」下拉，选完立刻按新那块重算。
 *  · **句子全在词条里**：这里只发 slug 与数字（需求 6 的口径）。
 *
 * 图片是两条独立的路（需求 5）：封面一张 + 截图若干，各自的按钮、各自的上限，
 * 走的是游戏自己的文件选择面板（`Game.UI.Editor.DirectoryBrowserPanel`，`Editor.SELECT_FILE` 那颗键）。
 * 收件进来的图可以点开大图滚轮缩放（点第二下关），截图可以用 ◀ ▶ 调顺序 —— 顺序就是工坊详情页里的顺序。
 */

/** 面积数字：u 是玩家看得懂的单位（1u = 一个 8m×8m 格），超过 1 区块再补一句区块数。 */
function areaText(du: number, tiles: string): string {
  if (du <= 0) return "";
  return tiles ? du + "u · " + tiles : du + "u";
}

/** C# 发的是英文键（too-big / full / io），句子在这里按 slug 取。 */
function shotErrSlug(err: string): string {
  if (err === "too-big") return "SHOT_TOO_BIG";
  if (err === "full") return "SHOT_FULL";
  return "SHOT_FAIL";
}

/**
 * 左边那块大图（0.9.0 需求 10）：**所选市辖区的 3D 面貌**。
 *
 * 为什么是 `<img>` 而不是内联 SVG：这张图由 C# 侧渲染成一份 SVG 文件（Workshop/DistrictViz），
 * 落进已挂成虚拟主机的 %TEMP%\BlueprintHub\，然后**同一个 URL** 同时喂给这里和那颗
 * 「和3D面貌图一样」—— 所以「封面就等于左边这张」不是两句承诺，是同一个文件的同一个地址。
 * 顺带的好处：画图整段跑在后台线程，Cohtml 主线程一帧都不占（README《性能红线》那条）。
 *
 * 三态：没选区 / 在采 / 出图了。在采的时候说清楚「正在生成」而不是留一块空白 ——
 * 采集要走一遍四棵四叉树，玩家点一下到看见图之间是有那么一下的。
 */
const VizCanvas = (p: { uv: UploadViewState }) => {
  const t = useT();
  const v = p.uv.viz || { url: "", state: "none", seed: 0 };
  // v0.10.0 B2：临时目录里的 viz 文件可能在新请求发出时被收走（DistrictViz.PruneOld），
  // 若 <img> 恰好还在加载就 404 —— 不能留一块碎图，退回占位面板并保留「换一幅」重试。
  const [broken, setBroken] = React.useState(false);
  React.useEffect(() => { setBroken(false); }, [v.url, v.seed]);
  const ready = v.state === "ready" && !!v.url && !broken;
  return (
    <div className="bph-up-canvas">
      {ready
        ? <>
          <img className="bph-up-viz" src={v.url + "?s=" + v.seed} alt=""
            title={t("VIZ_TITLE")} onError={() => setBroken(true)} />
          {/* 「换一幅」：种子换一个，同一块地重画。种子每换一次相机方位/楼高/光照都跟着换 */}
          <button type="button" className="bph-up-viz-regen" title={t("VIZ_REGEN")}
            onClick={() => cmd("vizregen")}>
            <IconRefresh size={13} />
          </button>
        </>
        : <div className="bph-up-viz-wait">
          <span>{v.state === "wait" ? t("VIZ_WAIT") : t("VIZ_NONE")}</span>
          {broken
            ? <button type="button" className="bph-up-viz-regen" title={t("VIZ_REGEN")}
                onClick={() => cmd("vizregen")}>
              <IconRefresh size={13} />
            </button>
            : null}
        </div>}
    </div>
  );
};

/**
 * 左右移那一颗的小箭头：画 SVG，不用「◀ ▶」这种字符。
 * 两个原因：① 本模组的纪律是界面里不塞字符实体（0.3.x 起 check-css 就钉着）；
 * ② U+25C0/U+25B6 在不少字体里是 emoji 表现形式，Cohtml 取的那套字体不一定有，缺字就是一个方块。
 */
const Tri = ({ left }: { left: boolean }) => (
  <svg width="11" height="11" viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">
    <path d={left ? "M15 5 8 12l7 7" : "M9 5l7 7-7 7"} fill="none" stroke={C.text}
      strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

/**
 * 一张收件进来的图：缩略 + 删掉 + （截图才有）左右移。
 * 点开走大图（滚轮缩放），不在这个小格子里硬看。
 */
const ShotCell = (p: {
  shot: Shot; index: number; total: number; isCover: boolean;
  onZoom: (url: string) => void;
}) => {
  const t = useT();
  return (
    <div className="bph-shot">
      <img className="bph-shot-img" src={p.shot.url} alt="" onClick={() => p.onZoom(p.shot.url)} />
      <div className="bph-shot-bar">
        {p.isCover
          ? <span className="bph-shot-tag">{t("SPEC_COVER")}</span>
          : <>
            <button type="button" className="bph-shot-mv" disabled={p.index <= 0}
              title={t("SHOT_MOVE_LEFT")} onClick={() => cmd("shotmove", p.index + ":" + (p.index - 1))}>
              <Tri left />
            </button>
            <span className="bph-shot-tag">{p.index + 1 + "/" + p.total}</span>
            <button type="button" className="bph-shot-mv" disabled={p.index >= p.total - 1}
              title={t("SHOT_MOVE_RIGHT")} onClick={() => cmd("shotmove", p.index + ":" + (p.index + 1))}>
              <Tri left={false} />
            </button>
          </>}
        <button type="button" className="bph-shot-x" title={t("SHOT_DEL")}
          onClick={() => cmd("shotdel", p.isCover ? "-1" : String(p.index))}>
          <IconClose size={12} />
        </button>
      </div>
    </div>
  );
};

/**
 * 0.9.0 需求 8：面板**内部**的截图选择器。
 *
 * 作者实机点「上传封面/截图」打开的是编辑器那个系统文件浏览器 —— 零售版里它不保证注册、
 * 看起来也像「外部的文件夹」。这一版改成在我们自己的面板里列游戏的截图目录：
 *  · 打开时先发 `shots` 让 C# 在后台线程扫一次目录（结果在 uv.picks，路径不跨 JS 边界）；
 *  · 点一行 = 发 `shotpick:<i>:<1封面 0截图>`，C# 复用 AddShot 那条收件路（拷贝、限重、出缩略图）；
 *  · 底部留一颗「从其他文件夹选择…」= 原来的系统文件浏览器，照片存在别处的玩家不被堵死。
 */
const ShotPickerPanel = ({ uv, cover, onClose }: { uv: UploadViewState; cover: boolean; onClose: () => void }) => {
  const t = useT();
  const picks: PickRow[] = uv.picks || [];
  return (
    <div className="bph-pick">
      <div className="bph-pick-card">
        <div className="bph-pick-head">
          <span className="bph-pick-h">{t("SHOT_PICKER_TITLE")}</span>
          <div className="bph-pick-x" title={t("CONFIRM_NO")} onClick={onClose}><IconClose size={12} /></div>
        </div>
        <div className="bph-pick-hint"><span>{t("SHOT_PICKER_HINT")}</span></div>

        {uv.pickScan
          ? <div className="bph-pick-note"><span>{t("SHOT_PICKER_SCAN")}</span></div>
          : uv.pickErr === "missing"
            ? <div className="bph-pick-note"><span>{t("SHOT_PICKER_MISSING")}</span></div>
            : uv.pickErr === "io"
              ? <div className="bph-pick-note bph-pick-bad"><span>{t("SHOT_FAIL")}</span></div>
              : picks.length === 0
                ? <div className="bph-pick-note"><span>{t("SHOT_PICKER_EMPTY")}</span></div>
                : (
                  <div className="bph-pick-list">
                    {picks.map((p) => (
                      <div key={p.i} className="bph-pick-row"
                        title={t("SHOT_PICKER_TITLE")}
                        onClick={() => { cmd("shotpick", String(p.i) + ":" + (cover ? "1" : "0")); onClose(); }}>
                        <span className="bph-pick-n">{p.name}</span>
                        <span className="bph-pick-m">{p.kb + " · " + t("AGO_DAY", { n: String(p.days) })}</span>
                      </div>
                    ))}
                  </div>
                )}

        <div className="bph-pick-foot">
          <button type="button" className="bph-btn" onClick={() => { cmd(cover ? "shotcover" : "shotthumb"); onClose(); }}>
            <span>{t("SHOT_PICKER_BROWSE")}</span>
          </button>
          <div className="bph-spacer" />
          {/* 目录里照片比展示上限多时给一句实话（只显示最新 N 张），别让玩家以为照片丢了 */}
          {!uv.pickScan && uv.pickErr.length === 0 && uv.pickTotal > picks.length
            ? <span className="bph-pick-trunc">{t("SHOT_PICKER_TRUNC", { n: String(uv.pickTotal) })}</span>
            : null}
          <button type="button" className="bph-btn bph-btn-main" onClick={onClose}>
            <span>{t("CONFIRM_NO")}</span>
          </button>
        </div>
      </div>
    </div>
  );
};

/**
 * 大图预览：滚轮缩放（需求 5）。
 * Cohtml 没有 CSS 的 `object-fit`，所以缩放全靠 transform: scale + 一个我们自己维护的倍率；
 * 再点一下任意处关闭 —— 与玩家在其他看图界面的习惯一致。
 *
 * 滚轮这里是**原生 addEventListener**而不是 React 的 onWheel：合成事件在 Cohtml 上只保证
 * 有标准 `wheel`，而 Cohtml 同时还在派发老的 `mousewheel`（游戏自己的缩放控件两种都听过）。
 * 只接一种的表现是「某些机器上滚轮没反应」，而这是玩家唯一能试出我们错的地方。
 * 两种都接、用同一个 handler，靠一次调用只算一步 —— 重复派发时后一次与前一次同号，就把它吃掉。
 */
const Lightbox = (p: { url: string; onClose: () => void }) => {
  const [zoom, setZoom] = React.useState(1);
  const box = React.useRef<HTMLDivElement | null>(null);
  const last = React.useRef<number>(0);
  React.useEffect(() => { setZoom(1); last.current = 0; }, [p.url]);
  React.useEffect(() => {
    const el = box.current;
    if (!el) return;
    const step = (e: any) => {
      try {
        if (e && e.preventDefault) e.preventDefault();
        // 归一化：deltaY 向下为正（放大取反），wheelDelta 向上为正
        const raw = typeof e.deltaY === "number" && e.deltaY !== 0 ? -e.deltaY : (e.wheelDelta || 0);
        if (!raw) return;
        const now = Date.now();
        const sameDir = (raw > 0) === (last.current > 0);
        last.current = raw;
        if (sameDir && now - (el as any).__bphWheelAt < 40) return;   // 同一次滚动的双份事件
        (el as any).__bphWheelAt = now;
        setZoom((z: number) => Math.max(0.5, Math.min(6, z + (raw > 0 ? 0.2 : -0.2))));
      } catch (err) { /* 拿不到滚轮就只是不能缩放，图照样能关 */ }
    };
    el.addEventListener("wheel", step, { passive: false } as any);
    el.addEventListener("mousewheel", step, { passive: false } as any);
    return () => {
      try { el.removeEventListener("wheel", step, { passive: false } as any); } catch (e) { }
      try { el.removeEventListener("mousewheel", step, { passive: false } as any); } catch (e) { }
    };
  }, []);
  return (
    <div className="bph-lightbox" ref={box} onClick={p.onClose}>
      <img className="bph-lb-img" src={p.url} alt="" style={{ transform: "scale(" + zoom.toFixed(2) + ")" }} />
      <div className="bph-lb-hint"><span>{Math.round(zoom * 100) + "%"}</span></div>
    </div>
  );
};

/** 「重新选择区域」那一列（需求 2）：点开才让 C# 扫一次存档，不在每帧的 JSON 里挂着几百个区名。 */
const DistrictPicker = (p: { uv: UploadViewState; open: boolean; onToggle: () => void }) => {
  const t = useT();
  const list = p.uv.districts || [];
  return (
    <div className="bph-dpick">
      <button type="button" className="bph-btn" onClick={() => {
        if (!p.open && (!list || list.length === 0)) cmd("districts");
        p.onToggle();
      }}>
        <span>{t("DUPLOAD_REPICK")}</span>
      </button>
      {p.open
        ? <div className="bph-dpick-list">
          {list.length === 0
            ? <div className="bph-p-empty"><span>{t("DUPLOAD_NO_DISTRICT")}</span></div>
            : list.map((o) => (
              <button key={o.i} type="button"
                className={o.picked ? "bph-dpick-item bph-dpick-on" : "bph-dpick-item"}
                onClick={() => { cmd("pick", String(o.i)); p.onToggle(); }}>
                <span className="bph-dpick-n">{o.name || t("ANONYMOUS")}</span>
                <span className="bph-dpick-a">{o.areaU + "u"}</span>
              </button>
            ))}
        </div>
        : null}
    </div>
  );
}

export const UploadBody = () => {
  const t = useT();
  const st = useUiState();
  const uv: UploadViewState = (st.uploadview || {
    editing: false, bpId: "", name: "", cat: "", desc: "", created: "",
    districtName: "", areaU: 0, tiles: "", ring: "",
    viz: { url: "", state: "none", seed: 0 },
    districts: [],
    cover: "", shots: [], shotMax: 6, coverMaxKb: 2048, shotMaxKb: 6144,
    shotErr: "", loggedIn: "0", bytes: "0", missing: "0",
  }) as UploadViewState;

  const [pickOpen, setPickOpen] = React.useState(false);
  const [big, setBig] = React.useState("");
  // 0.9.0 需求 8：面板内截图选择器 —— "" = 关；"cover" / "shots" = 正在为哪个口挑图
  const [pickFor, setPickFor] = React.useState("");
  // 表单值由 C# 发下来，输入框只在玩家改动时把新值写回 C#（失焦 / 打字都算；打字用 onChange 但只发 Cmd，不本地攒）
  const [name, setName] = React.useState(uv.name || "");
  const [desc, setDesc] = React.useState(uv.desc || "");
  React.useEffect(() => { setName(uv.name || ""); }, [uv.name]);
  React.useEffect(() => { setDesc(uv.desc || ""); }, [uv.desc]);

  const shots: Shot[] = uv.shots || [];
  const signed = uv.loggedIn === "1";
  const cat = uv.cat || "residential";
  // 左边那张图出好了才让「和3D面貌图一样」可按（C# 那条命令要的正是这一份文件的路径）
  const vizReady = !!(uv.viz && uv.viz.state === "ready" && uv.viz.url);
  // 只有点「保存至草稿箱 / 上传工坊」才真的生成；输入框失焦与换类型走 "form"（只把值存回 C#，不产出草稿）
  const submit = (mode: string) => cmd("submit", mode + "|" + name + "|" + cat + "|" + desc);
  const sync = () => submit("form");

  return (
    <div className="bph-upload">
      <div className="bph-up-title">
        <span>{t(uv.editing ? "DUPLOAD_EDIT_TITLE" : "DUPLOAD_TITLE")}</span>
        {uv.editing && uv.created ? <span className="bph-when">{uv.created}</span> : null}
      </div>

      {/* 标题在这一屏的**上面**，下面才是「图 2/3 + 表单 1/3」那一行 ——
          原来三个块并排放在同一个 flex row 里，标题被挤到只剩几个字宽（0.8.0 实拍） */}
      <div className="bph-up-cols">
        <div className="bph-up-left">
        <VizCanvas uv={uv} />
        <div className="bph-up-facts">
          <span className="bph-up-fk">{t("DUPLOAD_DISTRICT")}</span>
          <span className="bph-up-fv">{uv.districtName || t("DUPLOAD_NONE")}</span>
          <span className="bph-up-fk">{t("AREA_TITLE")}</span>
          <span className="bph-up-fv">{areaText(uv.areaU, uv.tiles)}</span>
        </div>
        <DistrictPicker uv={uv} open={pickOpen} onToggle={() => setPickOpen(!pickOpen)} />
        {uv.missing && parseInt(uv.missing, 10) > 0
          ? <div className="bph-warn-line"><IconWarning size={13} /><span>{t("DUPLOAD_PARTIAL", { n: uv.missing })}</span></div>
          : null}
        <div className="bph-spec">
          <div className="bph-spec-h"><span>{t("SPEC_TITLE")}</span></div>
          {/* 上限的两个 KB 数与「最多几张」都由 C# 发（UploadService 的三个常量），
              这里只把词接上 —— 数字写死在句子里，改常量时界面就会开始说谎。 */}
          <div className="bph-spec-l"><span>{t("SPEC_COVER") + " · " + uv.coverMaxKb + " KB"}</span></div>
          <div className="bph-spec-l"><span>{t("SPEC_SHOTS") + " · " + uv.shotMax + " · " + uv.shotMaxKb + " KB"}</span></div>
          <div className="bph-spec-l"><span>{t("SPEC_RATIO")}</span></div>
        </div>
        </div>      {/* /bph-up-left */}

        <div className="bph-up-right">
        <div className="bph-form">
          <label className="bph-form-label"><span>{t("DUPLOAD_NAME_LABEL")}</span></label>
          <input className="bph-input" type="text" value={name} maxLength={64}
            onChange={(e: any) => setName(e && e.target ? e.target.value : "")}
            onBlur={sync} />

          <label className="bph-form-label"><span>{t("DUPLOAD_CAT_LABEL")}</span></label>
          <div className="bph-chips">
            {(st.categories || []).filter((c) => c.id !== "all").map((c) => (
              <button key={c.id} type="button"
                className={c.id === cat ? "bph-chip bph-chip-on" : "bph-chip"}
                onClick={() => { cmd("submit", "form|" + name + "|" + c.id + "|" + desc); }}>
                <span>{t(c.slug)}</span>
              </button>
            ))}
          </div>

          <label className="bph-form-label"><span>{t("DUPLOAD_DESC_LABEL")}</span></label>
          <textarea className="bph-textarea" value={desc} maxLength={2000}
            onChange={(e: any) => setDesc(e && e.target ? e.target.value : "")}
            onBlur={sync} />

          <label className="bph-form-label"><span>{t("SPEC_COVER")}</span></label>
          <div className="bph-shots">
            {uv.cover
              ? <ShotCell shot={{ url: uv.cover, bytes: 0 }} index={0} total={1} isCover
                onZoom={(u: string) => setBig(u)} />
              : <button type="button" className="bph-shot-add"
                onClick={() => { cmd("shots"); setPickFor("cover"); }}>
                <IconUpload size={16} /><span>{t("SHOT_PICK_COVER")}</span>
              </button>}
            {/* 0.9.0 需求 10：「和3D面貌图一样」—— 封面就用左边那张。
                存在的理由：玩家已经有一张自己满意的脸貌图了，再去翻截图目录找一张图裁成封面
                纯属重复劳动。按下去走的是同一个文件，所以两边永远一模一样。
                图还没出来时禁用并写明原因，不给一颗按了没反应的按钮。 */}
            <button type="button" className="bph-shot-add bph-shot-add-viz"
              disabled={!vizReady}
              title={vizReady ? t("COVER_AS_VIZ") : t("VIZ_WAIT")}
              onClick={() => cmd("coverviz")}>
              <IconLogo size={16} /><span>{t("COVER_AS_VIZ")}</span>
            </button>
          </div>

          <label className="bph-form-label"><span>{t("SPEC_SHOTS")}</span></label>
          <div className="bph-shots">
            {shots.map((s, i) => (
              <ShotCell key={s.url + i} shot={s} index={i} total={shots.length} isCover={false}
                onZoom={(u: string) => setBig(u)} />
            ))}
            {shots.length < (uv.shotMax || 6)
              ? <button type="button" className="bph-shot-add"
                onClick={() => { cmd("shots"); setPickFor("shots"); }}>
                <IconUpload size={16} /><span>{t("SHOT_PICK")}</span>
              </button>
              : null}
          </div>
          {uv.shotErr ? <div className="bph-warn-line"><IconWarning size={13} /><span>{t(shotErrSlug(uv.shotErr))}</span></div> : null}
        </div>

        <div className="bph-form-foot">
          <button type="button" className="bph-btn" onClick={() => cmd("back")}>
            <span>{t("BTN_BACK")}</span>
          </button>
          <div className="bph-spacer" />
          <button type="button" className="bph-btn" onClick={() => submit("draft")}>
            <span>{t("BTN_SAVE_DRAFT")}</span>
          </button>
          <button type="button" className="bph-btn bph-btn-main" disabled={!signed}
            title={signed ? "" : t("NEED_LOGIN_UPLOAD")} onClick={() => submit("publish")}>
            <span>{t("BTN_PUBLISH")}</span>
          </button>
        </div>
        {/* 0.9.0 需求 4：他问过「填到一半关掉面板，写的东西还在不在」—— 这一版答案是「在」
            （前端关面板不再卸载那一棵树），但光做到不够，得在原地告诉玩家一声。 */}
        <div className="bph-form-note"><span>{t("UP_KEEP_NOTE")}</span></div>
      </div>      {/* /bph-up-right */}
      </div>      {/* /bph-up-cols —— 标题在上面，这一行才是图 2/3 + 表单 1/3 */}

      {/* 大图那一层在 .bph-up-cols **外面**：它是 position:fixed 的整屏遮罩，
          放进左右栏里会被栏目的 overflow 裁掉（Cohtml 与浏览器都一样） */}
      {big ? <Lightbox url={big} onClose={() => setBig("")} /> : null}
      {/* 0.9.0 需求 8：面板内截图选择器也是整屏遮罩，理由同上 */}
      {pickFor ? <ShotPickerPanel uv={uv} cover={pickFor === "cover"} onClose={() => setPickFor("")} /> : null}
    </div>
  );
};
