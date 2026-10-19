import React from "react";
import { cmd, useUiState, type Shot, type UiState, type UploadViewState } from "./api";
import { useT } from "./l10n";
import { C, IconClose, IconEye, IconLogo, IconRefresh, IconUpload, IconWarning } from "./icons";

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
 * 图片是两条独立的路（需求 5 + v0.10.0 需求 12）：封面一张 + 截图若干，各自的按钮、各自的上限，
 * 点的都是**Windows 资源管理器**那一层（`Platform/NativeOpenDialog.cs`，封面单选、截图多选）。
 * 0.8.0 用游戏的 `DirectoryBrowserPanel`、0.9.0 用面板内自列截图目录，两条都不是资源管理器，
 * 作者实机看过之后点名换成现在这条 —— 于是 `shots` / `shotpick` / `shotcover` / `shotthumb`
 * 四条命令与那份面板内列表一起退场，`Workshop/ShotPicker.cs` 整个删掉。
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
 * 左边那块大图（0.9.0 需求 10 → **v0.11.0 需求 6**）：所选市辖区的**斜拍实拍**。
 *
 * 作者这一版的定案（原话）：「直接截一张斜拍视角的图当做上传界面的大图吧（刷新按钮就换个方向截一张，
 * 整个过程最好不要让玩家有感知，做不到就直接进入相机模式让玩家自己拍照，但你加个确定按钮来返回
 * 上传蓝图界面），玩家自己选择要不要当封面」。
 *
 * 于是这一格有四个态（C# 发英文键，句子在词典里）：
 *  · `none`   没选区 —— 说清楚要先选一块地；
 *  · `wait`   正在拍 —— 一句话，不留空白（拍摄是主线程上的一次离屏渲染，玩家会看到一瞬间）；
 *  · `ready`  出图了 —— 一张 PNG，右上角一颗「换一幅」（换个方位再截一张，转 72°）；
 *  · `manual` **自动拍不成，镜头已经留在斜拍位置** —— 亮出「用这一张 / 放弃」两颗按钮：
 *             玩家自己转视角、自己按「用这一张」落图；按「放弃」把镜头交还给他并回到自动路径。
 *             这一态是作者点名的那条兜底，必须有，否则自动拍失败时玩家只剩一块空白。
 *
 * 为什么是 `<img>` 而不是内联 SVG：这一版**没有任何 SVG 渲染**了 —— 图是游戏画面的真实截图，
 * 由 C# 侧离屏渲染 + EncodeToPNG 落进已挂成虚拟主机的 %TEMP%\BlueprintHub\。
 * 同一个 URL 同时喂给这里和「用这一张当封面」，所以「封面 = 左边这张」是同一个文件的同一个地址。
 */
const VizCanvas = (p: { uv: UploadViewState }) => {
  const t = useT();
  const v = p.uv.viz || { url: "", state: "none", seed: 0 };
  // 临时目录里那份 PNG 可能在新请求发出时被收走（DistrictShot.PruneOld），
  // 若 <img> 恰好还在加载就 404 —— 不能留一块碎图，退回占位面板并保留「换一幅」重试。
  const [broken, setBroken] = React.useState(false);
  React.useEffect(() => { setBroken(false); }, [v.url, v.seed]);
  const ready = v.state === "ready" && !!v.url && !broken;
  const manual = v.state === "manual";
  return (
    <div className="bph-up-canvas">
      {ready
        ? <>
          <img className="bph-up-viz" src={v.url + "?s=" + v.seed} alt=""
            title={t("VIZ_TITLE")} onError={() => setBroken(true)} />
          {/* 「换一幅」：C# 里换一个方位角（每次 +72°）再截一张。玩家感知不到镜头动过 ——
              挪相机与还原在同一个帧内完成，屏幕上什么都不曾发生（见 DistrictShot.Shoot 的注释）。 */}
          <button type="button" className="bph-up-viz-regen" title={t("VIZ_REGEN")}
            onClick={() => cmd("vizregen")}>
            <IconRefresh size={13} />
          </button>
        </>
        : <div className={"bph-up-viz-wait" + (manual ? " bph-up-viz-manual" : "")}>
          <span>{manual ? t("VIZ_MANUAL") : v.state === "wait" ? t("VIZ_WAIT") : t("VIZ_NONE")}</span>
          {manual
            // 手动态那两颗：作者的兜底路径。镜头此刻已经停在斜拍位置上，玩家自己转到满意为止。
            ? <div className="bph-up-viz-acts">
              <button type="button" className="bph-btn bph-btn-main" title={t("SHOT_USE_TIP")}
                onClick={() => cmd("shotmanual")}>
                <span>{t("SHOT_USE")}</span></button>
              <button type="button" className="bph-btn" title={t("SHOT_DISCARD_TIP")}
                onClick={() => cmd("shotdrop")}>
                <span>{t("SHOT_DISCARD")}</span></button>
            </div>
            : null}
          {broken || (!manual && v.state === "failed")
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
 * 一张收件进来的图：缩略 + 删掉 + （截图才有）左右移 + （截图才有）拖拽换位。
 * 点开走大图（滚轮缩放），不在这个小格子里硬看。
 *
 * v0.11.0 需求 8：「截图可以拖动调换位置」。两条入口并存是有意的：
 *  · **拖**：HTML5 draggable，源下标放进**模块级**这一个变量（Cohtml 的 dataTransfer.setData/getData
 *    没保证，不能像桌面浏览器那样取回），drop 时算 from→to 发一条 `shotmove`；
 *  · ◀ ▶ 两颗小箭头：给拖不动的场合（触控板、残障辅助输入、或者就是没看见能拖）。
 *    两条路都走 C# 那一个 MoveThumb，所以不会出现「拖过去 A、按箭头却是 B」。
 */
let dndFrom = -1;

const ShotCell = (p: {
  shot: Shot; index: number; total: number; isCover: boolean;
  onZoom: (url: string) => void;
}) => {
  const t = useT();
  const [over, setOver] = React.useState(false);
  const drag = (e: any) => {
    if (p.isCover) { try { if (e && e.preventDefault) e.preventDefault(); } catch (err) { } return; }
    dndFrom = p.index;
    try { if (e && e.dataTransfer !== undefined) e.dataTransfer.effectAllowed = "move"; }
    catch (err) { /* 拿不到 dataTransfer 就当没拖成，dndFrom 仍被置上，drop 那边自己会读 */ }
  };
  return (
    // 类名保持稳定（封面那格就是光一个 bph-shot）：verify-ui 有十二条断言按 `class="bph-shot"`
    // 这个**完整串**数格子的数量，多挂一个后缀类会让它们全部数成 0（改了样式却报「图没出来」）。
    // 拖动的可见提示走属性选择器（见样式里 .bph-shot[draggable]）—— 不新增类名也能给到 cursor:move。
    <div className={"bph-shot" + (over && !p.isCover ? " bph-shot-over" : "")}
      draggable={!p.isCover}
      onDragStart={drag}
      onDragOver={(e: any) => { if (p.isCover || dndFrom < 0) return; try { if (e && e.preventDefault) e.preventDefault(); } catch (err) { } setOver(true); }}
      onDragLeave={() => setOver(false)}
      onDrop={(e: any) => {
        if (p.isCover || dndFrom < 0) return;
        try { if (e && e.preventDefault) e.preventDefault(); } catch (err) { }
        setOver(false);
        const from = dndFrom;
        dndFrom = -1;
        // from == to（落在自己身上）= 什么都没做，C# MoveThumb 对 from==to 直接返回，不装作动了。
        if (from !== p.index) cmd("shotmove", from + ":" + p.index);
      }}>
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
    cover: "", shots: [], shotMax: 7, coverMaxKb: 2048, shotMaxKb: 6144,
    shotErr: "", loggedIn: "0", bytes: "0", missing: "0",
  }) as UploadViewState;

  const [pickOpen, setPickOpen] = React.useState(false);
  const [big, setBig] = React.useState("");
  // v0.11.0 需求 8：「刚传成功」这一格**不在前端存**（判据 = uv.justPublished，C# 那份）。
  // 以前这里是一个 React state 加两个 useEffect（看 toast 置真、看 uv.bpId 归假），两条都靠不住：
  //  · toast 三秒二自己没了 ⇒ 那颗按钮会凭空消失，而它是个停留态不是一段动画；
  //  · 传成功之后这一屏换的是一张**全新表单（新 bpId）**，第二条 effect 在同一帧就把刚置的真抹掉 ⇒ 一辈子出不来。
  // v0.10.0 需求 12：这里原本还有一格 pickFor（面板内那份截图列表为哪个口开着）。
  // 收件改走 Windows 资源管理器之后没有那一层了，也就没有「面板里再开一个选择界面」的状态要存。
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
          {/* v0.10.0 需求 9：「重新选择区域」从**自己单独一排**挪进这一排的右端。
              原来那一行只有颗按钮，左边是面积数字、右边空一大片，看着像漏了一块；
              挪进来之后它就在它要改的那两个数旁边 —— 动作与对象同一排，也少占一列竖向空间。 */}
          <div className="bph-spacer" />
          <DistrictPicker uv={uv} open={pickOpen} onToggle={() => setPickOpen(!pickOpen)} />
        </div>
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
                onClick={() => cmd("shotfiles", "1")}>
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
            {shots.length < (uv.shotMax || 7)
              ? <button type="button" className="bph-shot-add"
                onClick={() => cmd("shotfiles", "0")}>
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
          {/* v0.11.0 需求 9：预览 / 测试一下 —— 把这张表单按当前内容落到草稿目录，然后**关掉模组面板**
              在游戏里真的生成一遍，右键或 ESC 退出（面板自动回来）。玩家上传之前就能看见效果，
              不用先存草稿箱再跑去别处找它。
              它不替代「保存到草稿箱」：预览那一份是临时的，退出时删掉（C# 侧 m_PreviewTempDraft）。 */}
          <button type="button" className="bph-btn bph-btn-preview" title={t("PREVIEW_TIP")}
            onClick={() => cmd("preview", "")}>
            <IconEye size={13} /><span>{t("BTN_PREVIEW")}</span>
          </button>
          <div className="bph-spacer" />
          <button type="button" className="bph-btn" onClick={() => submit("draft")}>
            <span>{t("BTN_SAVE_DRAFT")}</span>
          </button>
          <button type="button" className="bph-btn bph-btn-main"
            disabled={!signed}
            title={signed ? "" : t("NEED_LOGIN_UPLOAD")} onClick={() => submit("publish")}>
            <span>{t("BTN_PUBLISH")}</span>
          </button>
          {/* v0.11.0 需求 8 的原话：「上传成功之后按钮往右移动，给后面的上传留位置」。
              做法 = 传成功之后**最右边多出一颗**「再传一张」（bph-form-foot-end 把它顶到最右端之外，
              中间那段空就是「给后面的上传留的位置」），而原来那四颗一颗不少。
              为什么不能把「上传工坊」替换掉：替换了玩家就传不了第二张 ——
              他在这张空表单上打字、加截图，按下去的那颗却写着「再传一张」，第二张永远传不出去。
              判据是 C# 那一格 UploadService.JustPublished（不是前端看 toast 自己记，理由写在那个字段的注释里）。 */}
          {uv.justPublished
            ? <button type="button" className="bph-btn bph-btn-main bph-form-foot-end"
              title={t("UP_AGAIN_TIP")} onClick={() => cmd("upform", "")}>
              <IconUpload size={13} /><span>{t("BTN_UPLOAD_AGAIN")}</span>
            </button>
            : null}
        </div>
        {/* 0.9.0 需求 4：他问过「填到一半关掉面板，写的东西还在不在」—— 这一版答案是「在」
            （前端关面板不再卸载那一棵树），但光做到不够，得在原地告诉玩家一声。 */}
        <div className="bph-form-note"><span>{t("UP_KEEP_NOTE")}</span></div>
      </div>      {/* /bph-up-right */}
      </div>      {/* /bph-up-cols —— 标题在上面，这一行才是图 2/3 + 表单 1/3 */}

      {/* 大图那一层在 .bph-up-cols **外面**：它是 position:fixed 的整屏遮罩，
          放进左右栏里会被栏目的 overflow 裁掉（Cohtml 与浏览器都一样） */}
      {big ? <Lightbox url={big} onClose={() => setBig("")} /> : null}
      {/* v0.10.0 需求 12：这里原本还要挂一层面板内截图选择器（ShotPickerPanel）。
          选图改走 Windows 资源管理器 —— 那一层是**操作系统**的窗口，不由我们画，也就不占这一行的 DOM。 */}
    </div>
  );
};
