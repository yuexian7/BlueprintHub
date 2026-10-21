import React from "react";
import { ASSET_CHIP_MAX, cmd, useUiState, type InfoAsset, type InfoRow, type Shot, type UiState, type UploadViewState } from "./api";
import { useT } from "./l10n";
import { C, IconClose, IconEye, IconLogo, IconRefresh, IconUpload, IconWarning } from "./icons";

/**
 * 上传/编辑那一屏（需求 2/3/5）。
 *
 * 三条口径：
 *  · **状态只在 C#**：这一块画的全是 `uploadview` 里发出来的东西（选了哪块地、收件进来几张图、
 *    表单填了什么）。前端不留第二份表单值 —— 0.3.x 的透明度就是因为两边各存一份才对不上的。
 *  · **蓝图与区无关**（需求 2）：这一屏只有「这块地采谁」，生成完不留下「这个区 = 这张蓝图」。
 *  · **句子全在词条里**：这里只发 slug 与数字（需求 6 的口径）。
 *
 * <b>v0.13.0 需求 5 把这一屏整个重排了</b>（作者原话逐条对着做）：
 *  · 「『采集这块地』改成『区域名称』，先选中一个市辖区再上传这句话删掉，就显示区域名称就好了」
 *    → 左栏那一排只留「区域名称 + 区名」，下面一行「面积 + 数据包大小」（作者：面积右边再加数据包大小）。
 *  · 「下面的属性板块，标题改为『蓝图信息』，不要显示封面截图的文件大小什么的，你要显示蓝图的建筑数量、
 *    道具数量、道路总长、树木数量等等，下面再列出所有资产清单」
 *    → 原来那块「封面 2048 KB / 截图 7 · 6144 KB」整段撤掉，换成 C# 算好的 infoRows + 资产清单。
 *  · 「蓝图名称不要默认填 blueprint 了，就默认灰色文字显示『必填』…简介后面的三个字（可留空）也这样放到输入框内」
 *    → 名称与简介都用 placeholder，不再有「（可留空）」这种标签尾巴。
 *  · 「重新选择区域下拉框展开的时候点外面区域都自动缩回去」→ 与面积/排序下拉同一套：一层透明遮罩。
 *  · 「下面这一排4个按钮放到底部去」→ 抽成面板底部的固定页脚（`.bph-up-foot`）。
 *  · 「截图多张上传时左右调整顺序的小按钮没生效」→ 根因在 C# 那侧的两阶段改名（见 UploadService.RenumberThumbs）；
 *    这里顺手把两颗箭头做成**不在可拖拽区域里**，免得撞上 HTML5 的 dragstart（点了没反应）。
 */

/** 面积数字：u 是玩家看得懂的单位（1u = 一个 8m×8m 格）。 */
function areaText(du: number): string {
  if (du <= 0) return "";
  return du + "u";
}

/** C# 发的是英文键（too-big / full / io），句子在这里按 slug 取。 */
function shotErrSlug(err: string): string {
  if (err === "too-big") return "SHOT_TOO_BIG";
  if (err === "full") return "SHOT_FULL";
  return "SHOT_FAIL";
}

/** 蓝图信息那一行：标签走词条 INFO_<K>，值与单位原样拼（数字由 C# 算好）。 */
const InfoLine = ({ row, t }: { row: InfoRow; t: (k: string, a?: { [x: string]: string | number }) => string }) => {
  const unit = row.u ? t("UNIT_" + row.u.toUpperCase()) : "";
  return (
    <div className="bph-info-cell">
      <span className="bph-info-k">{t("INFO_" + row.k)}</span>
      <span className="bph-info-v">{row.v + (unit ? " " + unit : "")}</span>
    </div>
  );
};

/**
 * 左边那块大图（v0.12.0 需求 6）：所选市辖区的 3D 矢量面貌图。
 * 只有「还没算好 / 算好了 / 算不出来」三态 —— 矢量图不会「拍不成」，所以没有手动那一套。
 * 画布与图本身都是 **16:9**（v0.13.0 需求 6），图的 viewBox 与容器 1:1，铺满不需要 object-fit。
 */
const VizCanvas = (p: { uv: UploadViewState }) => {
  const t = useT();
  const v = p.uv.viz || { url: "", state: "none", seed: 0 };
  // 临时目录里那份 SVG 可能在新请求发出时被收走（VizRender.PruneOld），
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
          {/* 「换一幅」：换一颗种子重画 —— 地形/水/路一个字都不改，只换视角与窗灯
              （同一块地反复进出不重画，判据在 VizRender.Ensure）。 */}
          <button type="button" className="bph-up-viz-regen" title={t("VIZ_REGEN")}
            onClick={() => cmd("vizregen")}>
            <IconRefresh size={13} />
          </button>
        </>
        : <div className="bph-up-viz-wait">
          {/* 三态各有各的话：none = 还没选区；failed = 画不出来（给一颗重试）；其余 = 正在画。 */}
          <span>{v.state === "none" || v.state === "" ? t("VIZ_NONE")
            : v.state === "failed" ? t("VIZ_FAILED") : t("VIZ_WAIT")}</span>
          {v.state === "failed"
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
 * 左右移那一颗的小箭头：画 SVG，不用「◀ ▶」这种字符（Cohtml 的字体链不保证有，缺字就是方块）。
 */
const Tri = ({ left }: { left: boolean }) => (
  <svg width="11" height="11" viewBox="0 0 24 24" xmlns="http://www.w3.org/2000/svg">
    <path d={left ? "M15 5 8 12l7 7" : "M9 5l7 7-7 7"} fill="none" stroke={C.text}
      strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
  </svg>
);

/**
 * 一张收件进来的图：缩略 + 删掉 + （截图才有）左右移 + （截图才有）拖拽换位。
 *
 * v0.13.0 需求 5：「截图多张上传时左右调整顺序的小按钮没生效」。
 * 根因在 C# 那侧（相邻改名互相覆盖，见 UploadService.RenumberThumbs），但这里也有一处会**吃掉点击**：
 * 整个格子 `draggable` 时，Cohtml 在按下箭头按钮的那一刻可能先起一次 dragstart，
 * 于是 click 永远不派发 —— 表现同样是「点了没反应」。
 * 现在把 draggable 只挂在图片上（拖图换位照旧），底下那排按钮**不在拖拽区里**，点击就一定到手。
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
    <div className={"bph-shot" + (over ? " bph-shot-over" : "")}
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
      <img className="bph-shot-img" src={p.shot.url} alt="" draggable={!p.isCover}
        onDragStart={drag}
        onClick={() => p.onZoom(p.shot.url)} />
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

/**
 * 「重新选择区域」那一列（需求 2）：点开才让 C# 扫一次存档，不在每帧的 JSON 里挂着几百个区名。
 *
 * v0.13.0 需求 5：「下拉框展开的时候点外面区域都自动缩回去」。
 * 做法与菜单条那两个下拉完全一致：展开时铺一层 position:fixed 的透明遮罩，点它就收起。
 * 不用 blur 事件 —— Cohtml 里它的时序不稳（0.3.x 已经踩过，这条是当时换过来的理由）。
 */
const DistrictPicker = (p: { uv: UploadViewState; open: boolean; onToggle: () => void }) => {
  const t = useT();
  const list = p.uv.districts || [];
  return (
    <div className="bph-dpick">
      {p.open ? <div className="bph-drop-scrim" onClick={p.onToggle} /> : null}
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
    infoReady: false, infoRows: [], infoAssets: [], infoAssetTotal: 0, infoAssetsMore: false,
    viz: { url: "", state: "none", seed: 0 },
    districts: [],
    cover: "", shots: [], shotMax: 7, coverMaxKb: 2048, shotMaxKb: 6144,
    shotErr: "", loggedIn: "0", bytes: "0", missing: "0",
  }) as UploadViewState;

  const [pickOpen, setPickOpen] = React.useState(false);
  const [big, setBig] = React.useState("");
  // 表单值由 C# 发下来，输入框只在玩家改动时把新值写回 C#（失焦 / 打字都算）。
  const [name, setName] = React.useState(uv.name || "");
  const [desc, setDesc] = React.useState(uv.desc || "");
  React.useEffect(() => { setName(uv.name || ""); }, [uv.name]);
  React.useEffect(() => { setDesc(uv.desc || ""); }, [uv.desc]);

  const shots: Shot[] = uv.shots || [];
  const signed = uv.loggedIn === "1";
  // v0.13.0 需求 1：类型是多选，C# 用 ',' 拼。
  const cats: string[] = (uv.cat || "").split(",").filter((x) => x.length > 0);
  const catOn = (id: string) => cats.indexOf(id) >= 0;
  const toggleCat = (id: string) => {
    const next = catOn(id) ? cats.filter((c) => c !== id) : cats.concat([id]);
    // 至少留一个：全取消等于「没有类型」，而 schema 的 categories 是 minItems 1。
    // 与其让玩家连点到一个必然失败的提交，不如在这里就挡住（C# 那边也会兜回住宅区）。
    if (next.length === 0) return;
    syncForm(name, next.join(","), desc);
  };
  // 左边那张图出好了才让「直接用3D矢量图」可按（C# 那条命令要的正是这一份文件的路径）
  const vizReady = !!(uv.viz && uv.viz.state === "ready" && uv.viz.url);
  // 只有点「保存至草稿箱 / 上传工坊」才真的生成；输入框失焦与换类型走 "form"（只把值存回 C#，不产出草稿）。
  // 第三段是**逗号分隔的一组类型**（v0.13.0 需求 1）—— C# 那边按 ',' 切，空项丢掉。
  const submit = (mode: string) => cmd("submit", mode);
  const syncForm = (n: string, c: string, d: string) => cmd("submit", "form|" + n + "|" + c + "|" + d);

  return (
    <div className="bph-upload">
      <div className="bph-up-title">
        <span>{t(uv.editing ? "DUPLOAD_EDIT_TITLE" : "DUPLOAD_TITLE")}</span>
        {uv.editing && uv.created ? <span className="bph-when">{uv.created}</span> : null}
      </div>

      <div className="bph-up-cols">
        {/* ---------- 左：大图 + 区域名称/面积/数据包 + 蓝图信息 ---------- */}
        <div className="bph-up-left">
          <VizCanvas uv={uv} />
          {/* v0.13.0 需求 5：这一排只有「区域名称 + 名字」，下面一行是「面积 + 数据包」。
              作者点名删掉的「先选中一个市辖区再上传」不再出现 —— 从区面板/草稿箱进来时区名早就有了。 */}
          <div className="bph-up-facts">
            <span className="bph-up-fk">{t("DUPLOAD_DISTRICT")}</span>
            <span className="bph-up-fv">{uv.districtName || "—"}</span>
            <span className="bph-up-fk">{t("AREA_TITLE")}</span>
            <span className="bph-up-fv">{areaText(uv.areaU) || "—"}</span>
            {/* v0.13.0 需求 5：**面积右边加数据包大小**（作者原话「也就是蓝图下载大小」）。
                它与「蓝图信息」那张表分开：这张表讲的是「这块地里有什么」，数据包讲的是「这张图多大」。 */}
            <span className="bph-up-fk">{t("INFO_PACKAGE")}</span>
            <span className="bph-up-fv">{uv.pkgValue ? uv.pkgValue + " " + t("UNIT_" + (uv.pkgUnit || "b").toUpperCase()) : "—"}</span>
            <div className="bph-spacer" />
            <DistrictPicker uv={uv} open={pickOpen} onToggle={() => setPickOpen(!pickOpen)} />
          </div>
          {uv.missing && parseInt(uv.missing, 10) > 0
            ? <div className="bph-warn-line"><IconWarning size={13} /><span>{t("DUPLOAD_PARTIAL", { n: uv.missing })}</span></div>
            : null}

          {/* v0.13.0 需求 5：「属性板块，标题改为『蓝图信息』」—— 作者点名不要封面/截图的文件大小，
              要的是建筑数量、道具数量、道路总长、树木数量这些**这张蓝图里有什么**的数字，再往下是资产清单。 */}
          <div className="bph-spec">
            <div className="bph-spec-h"><span>{t("INFO_TITLE")}</span></div>
            {uv.infoReady && (uv.infoRows || []).length > 0
              ? <div className="bph-info-grid">
                {(uv.infoRows || []).map((r) => <InfoLine key={r.k} row={r} t={t as any} />)}
              </div>
              : <div className="bph-spec-l"><span>{t("INFO_WAIT")}</span></div>}
            {(() => {
              // v0.13.0 需求 5/9：清单最多画 ASSET_CHIP_MAX 个（两页同一个数），超了用**同一句**交代
              // 「显示前 M / 共 N」—— 上一版这里只有一个裸「+」，连多出来几个都没说。
              const all: InfoAsset[] = uv.infoAssets || [];
              const total = uv.infoAssetTotal || all.length;
              if (all.length === 0) return null;
              const shown = Math.min(all.length, ASSET_CHIP_MAX);
              const rest = total - shown;
              return <>
                <div className="bph-spec-l bph-assets-h">
                  <span>{t("DETAIL_ASSETS", { n: String(total) })}</span>
                </div>
                <div className="bph-assets">
                  {all.slice(0, shown).map((a: InfoAsset, i: number) => (
                    <span key={i} className={"bph-asset" + (a.fromMod ? " bph-asset-mod" : "")}
                      title={a.fromMod ? t("ASSET_MOD_TIP", { name: a.mod || a.kind }) : a.kind}>
                      {a.name}
                    </span>
                  ))}
                  {rest > 0 ? <span className="bph-asset bph-dim">+{rest}</span> : null}
                </div>
                {rest > 0
                  ? <div className="bph-dasset-note">{t("ASSETS_SHOWN", { m: String(shown), n: String(total) })}</div>
                  : null}
              </>;
            })()}
          </div>
        </div>

        {/* ---------- 右：表单 ---------- */}
        <div className="bph-up-right">
          <div className="bph-form">
            {/* v0.13.0 需求 5：名称不再默认 "Blueprint"，空值是灰字「必填」；简介的「（可留空）」也搬进输入框。
                两者都用真正的 placeholder —— 它天然就是「点了变成光标」的行为。 */}
            <label className="bph-form-label"><span>{t("DUPLOAD_NAME_LABEL")}</span></label>
            <input className="bph-input" type="text" value={name} maxLength={64}
              placeholder={t("DUPLOAD_NAME_PH")}
              onChange={(e: any) => setName(e && e.target ? e.target.value : "")}
              onBlur={() => syncForm(name, uv.cat || "", desc)} />

            {/* v0.13.0 需求 1：社区类型多选（标题尾部的「（可多选）」在词条里）。 */}
            <label className="bph-form-label"><span>{t("DUPLOAD_CAT_LABEL_MULTI")}</span></label>
            <div className="bph-chips">
              {(st.categories || []).filter((c) => c.id !== "all").map((c) => (
                <button key={c.id} type="button"
                  className={catOn(c.id) ? "bph-chip bph-chip-on" : "bph-chip"}
                  onClick={() => toggleCat(c.id)}>
                  <span>{t(c.slug)}</span>
                </button>
              ))}
            </div>

            <label className="bph-form-label"><span>{t("DUPLOAD_DESC_LABEL")}</span></label>
            <textarea className="bph-textarea" value={desc} maxLength={2000}
              placeholder={t("DUPLOAD_DESC_PH")}
              onChange={(e: any) => setDesc(e && e.target ? e.target.value : "")}
              onBlur={() => syncForm(name, uv.cat || "", desc)} />

            <label className="bph-form-label"><span>{t("SPEC_COVER")}</span></label>
            <div className="bph-shots">
              {uv.cover
                ? <ShotCell shot={{ url: uv.cover, bytes: 0 }} index={0} total={1} isCover
                  onZoom={(u: string) => setBig(u)} />
                : <button type="button" className="bph-shot-add"
                  onClick={() => cmd("shotfiles", "1")}>
                  <IconUpload size={16} /><span>{t("SHOT_PICK_COVER")}</span>
                </button>}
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
        </div>
      </div>

      {/* v0.13.0 需求 5：「下面这一排4个按钮放到底部去」。
          四颗按钮原来贴在右栏表单底下（跟着滚动区跑），现在钉在面板底部，与列表页的分页条同一层。
          「刚传成功」之后最右边多出来的那一颗仍在最右 —— 写法与 0.11.0 一致（给它一个把中间顶开的空档）。 */}
      <div className="bph-up-foot">
        <button type="button" className="bph-btn" onClick={() => cmd("back")}>
          <span>{t("BTN_BACK")}</span>
        </button>
        <button type="button" className="bph-btn bph-btn-preview" title={t("PREVIEW_TIP")}
          onClick={() => cmd("preview", "")}>
          <IconEye size={13} /><span>{t("BTN_PREVIEW")}</span>
        </button>
        <div className="bph-spacer" />
        <span className="bph-form-note"><span>{t("UP_KEEP_NOTE")}</span></span>
        <button type="button" className="bph-btn" onClick={() => submit("draft|" + name + "|" + (uv.cat || "") + "|" + desc)}>
          <span>{t("BTN_SAVE_DRAFT")}</span>
        </button>
        <button type="button" className="bph-btn bph-btn-main"
          disabled={!signed}
          title={signed ? "" : t("NEED_LOGIN_UPLOAD")}
          onClick={() => submit("publish|" + name + "|" + (uv.cat || "") + "|" + desc)}>
          <span>{t("BTN_PUBLISH")}</span>
        </button>
        {uv.justPublished
          ? <button type="button" className="bph-btn bph-btn-main bph-form-foot-end"
            title={t("UP_AGAIN_TIP")} onClick={() => cmd("upform", "")}>
            <IconUpload size={13} /><span>{t("BTN_UPLOAD_AGAIN")}</span>
          </button>
          : null}
      </div>

      {/* 大图那一层在 .bph-up-cols **外面**：它是 position:fixed 的整屏遮罩，
          放进左右栏里会被栏目的 overflow 裁掉（Cohtml 与浏览器都一样） */}
      {big ? <Lightbox url={big} onClose={() => setBig("")} /> : null}
    </div>
  );
};
