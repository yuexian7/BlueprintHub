import React from "react";

/**
 * 图标全部内联成 SVG 组件，不走 coui:// 外部文件：
 * 省掉一个 host location，也省掉「图片没到 → 面板上出现空洞」这类只有实机才看得见的故障。
 *
 * 配色（0.3.0 换成原版 UI 自己的色板，取游戏 CSS 变量 + 同值兜底）：
 *   主强调  --accentColorNormal #4bc3f1（原版蓝）  文本 --normalTextColor #F0FBFF
 *   正向    --positiveColor #8bdb46   警告 --warningColor #ffa42d   危险 --negativeColor #e95f4a
 *   面板底  #121a26 / 卡片 #17222f / 分隔 rgba(255,255,255,.08)
 * 这里必须是**字面量**：SVG 的 presentation 属性不吃 var()，只有 styles.ts 里的 CSS 才用 var() 走原版主题。
 */
export const C = {
  bg: "#121a26",
  panel: "#17222f",
  panelHi: "#1d2b3a",
  line: "rgba(255,255,255,0.08)",
  accent: "#4bc3f1",
  action: "#ffa42d",
  // v0.11.0 需求 2/3：点赞与评论的点赞回到界面上（这次背后是服务端真值），心形那色一并请回来。
  // 0.8.0 删它的理由是「假计数」，那条理由现在由 Worker 顶掉了 —— 键不留，下个版本又会以为没这状态。
  like: "#ff6b81",
  download: "#4bc3f1",
  danger: "#e95f4a",
  text: "#F0FBFF",
  dim: "#b6c6d6",
};

/**
 * 7 类社区各自的色标（左侧栏选中态与封面角标都用它，玩家靠颜色认类别）。
 * 键集必须与 C# 的 CatalogKit.CategoryIds 逐字符一致（residential / commercial / industrial /
 * park / education / transit / public_service）—— 以前这里写的是 public 与 mixed，
 * 于是交通枢纽与公共服务两类一直悄悄落回默认蓝，七种颜色其实只有五种。
 */
export const CATEGORY_COLOR: Record<string, string> = {
  residential: "#6ea8fe",
  commercial: "#ffa42d",
  industrial: "#9b8cff",
  park: "#8bdb46",
  education: "#4bc3f1",
  transit: "#ff8f5e",
  public_service: "#c0cb78",
};

type P = { size?: number; color?: string; style?: React.CSSProperties };

const wrap = (size: number, color: string, style: React.CSSProperties | undefined, children: React.ReactNode) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth={1.7}
       strokeLinecap="round" strokeLinejoin="round" style={style} xmlns="http://www.w3.org/2000/svg">
    {children}
  </svg>
);

/** 面板标志：一张蓝图上有路网与地块，右下角一个图钉 —— 蓝图工坊的本体隐喻。 */
export const IconLogo = ({ size = 22, color = C.accent, style }: P) =>
  wrap(size, color, style, (
    <>
      <path d="M3 6.5 12 3l9 3.5-9 3.5-9-3.5Z" />
      <path d="M3 6.5v10L12 20v-7" />
      <path d="M21 6.5v10L12 20" />
      <path d="M7.5 12.2 12 14l4.5-1.8" opacity=".75" />
      <path d="M12 14v6" opacity=".5" />
    </>
  ));

export const IconClose = ({ size = 16, color = C.text, style }: P) =>
  wrap(size, color, style, <><path d="M6 6l12 12" /><path d="M18 6 6 18" /></>);

/* 返回：详情页/个人页回到列表。只用直线段 —— Cohtml 的 SVG 光栅对曲线命令没把握，
   面板里的图标（心形/箭头/警告）一直靠直线描边也画得好好的。 */
export const IconBack = ({ size = 16, color = C.text, style }: P) =>
  wrap(size, color, style, <><path d="M14.5 5 7.5 12l7 7" /></>);

export const IconBox = ({ size = 16, color = C.dim, style }: P) =>
  wrap(size, color, style, <><path d="M4 8l8-4 8 4v8l-8 4-8-4Z" /><path d="M4 8l8 4 8-4" /><path d="M12 12v8" /></>);

export const IconOutbox = ({ size = 16, color = C.dim, style }: P) =>
  wrap(size, color, style, <><path d="M4 13v5h16v-5" /><path d="M12 4v9" /><path d="M8 9l4 4 4-4" /></>);

export const IconSearch = ({ size = 15, color = C.dim, style }: P) =>
  wrap(size, color, style, <><circle cx="10.5" cy="10.5" r="5.5" /><path d="M15 15l4 4" /></>);

// 0.8.0 需求 4 那次「点赞整条撤了」把心形图标一起删了 —— 当时撤的是**假计数**（客户端没有写通道，
// 那个数永远是 0，摆着一颗心就是在骗人）。v0.11.0 需求 2/3 有了写入信道（作者部署的 Worker，
// 服务端存每条蓝图/每条评论的所有点赞人 id），这颗心背后是真数字了，图标跟着回来。
// 画法是**直线段**（与本文件其余图标同一套笔画语言，Cohtml 的 SVG 光栅对曲线命令没把握）。

/** 点赞：一颗空心 / 实心（filled = 服务端说「我点过」）心形，只用直线段画。 */
export const IconHeart = ({ size = 14, color = C.dim, filled = false, style }: P & { filled?: boolean }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill={filled ? color : "none"} stroke={color}
       strokeWidth={1.7} strokeLinecap="round" strokeLinejoin="round" style={style} xmlns="http://www.w3.org/2000/svg">
    <path d="M12 20.5 4.2 13.1V8.4L8 5l4 3.3L16 5l3.8 3.4v4.7L12 20.5Z" />
  </svg>
);

/**
 * v0.11.0 需求 1：卡片封面右下角那颗删除。
 * 桶身 + 盖 + 盖上那道提手，三道竖纹是桶身的常见记号；全部直线段。
 * 颜色由调用方给（危险红 C.danger），默认跟随文本色。
 */
export const IconTrash = ({ size = 14, color = C.danger, style }: P) =>
  wrap(size, color, style, <>
    <path d="M4.5 7h15" />
    <path d="M9.5 7V4.8h5V7" />
    <path d="M6.5 7 7.6 20.2h8.8L17.5 7" />
    <path d="M10.2 10.5v6.4" opacity=".8" />
    <path d="M13.8 10.5v6.4" opacity=".8" />
  </>);

/** v0.11.0 需求 3：评论（一个方框 + 一条尾巴，直线段）。 */
export const IconComment = ({ size = 14, color = C.dim, style }: P) =>
  wrap(size, color, style, <>
    <path d="M4 5.5h16v10.5H9.5L5.5 20v-4H4Z" />
    <path d="M8 9.5h8" opacity=".75" />
    <path d="M8 12.5h5" opacity=".55" />
  </>);

/** v0.11.0 需求 3：回复（一支回旋的箭，直线段）。 */
export const IconReply = ({ size = 13, color = C.dim, style }: P) =>
  wrap(size, color, style, <>
    <path d="M9 5.5 4 10.5l5 5" />
    <path d="M4 10.5h9.5c3 0 5 2 5 5.5" />
  </>);

/** v0.11.0 需求 9：预览 / 测试一下（一只眼睛：看效果但不落东西）。直线段。 */
export const IconEye = ({ size = 13, color = C.text, style }: P) =>
  wrap(size, color, style, <>
    <path d="M2.5 12S6 6 12 6s9.5 6 9.5 6-3.5 6-9.5 6-9.5-6-9.5-6Z" />
    <circle cx="12" cy="12" r="2.6" />
  </>);

export const IconDownload = ({ size = 14, color = C.download, style }: P) =>
  wrap(size, color, style, <><path d="M12 4v10" /><path d="M7.5 10 12 14.5 16.5 10" /><path d="M5 19h14" /></>);

/** 顶栏那颗上传按钮：方框 + 向上箭头（与原版「上传资产」同族语义）。 */
export const IconUpload = ({ size = 18, color = C.text, style }: P) =>  wrap(size, color, style, <><path d="M12 19.5V9" /><path d="M7.5 13.5 12 9l4.5 4.5" /><path d="M4.5 5.5h15" /></>);

/**
 * 0.9.0 需求 10：3D 面貌图角上那颗「换一幅」。
 * 画成一条首尾相接的弧 + 一个箭头尖（标准的重画记号），两段都是圆头，
 * 与本文件其余图标同一套描边语言 —— 不塞字符实体（U+21BB 在 Cohtml 取的那套字体里未必有）。
 */
export const IconRefresh = ({ size = 14, color = C.text, style }: P) =>
  wrap(size, color, style, <>
    <path d="M19 12a7 7 0 1 1-2.05-4.95" />
    <path d="M19 4.5V9h-4.5" />
  </>);

/** 改昵称（0.6.0）：一支方角铅笔，直线段画成，与入口图案同一套笔画语言 */
export const IconPencil = ({ size = 13, color = C.dim, style }: P) =>
  wrap(size, color, style, <><path d="M4 20h4l11-11-4-4L4 16v4Z" /><path d="M13.5 6.5 17.5 10.5" /></>);

export const IconArea = ({ size = 14, color = C.dim, style }: P) =>
  wrap(size, color, style, <><path d="M4 7.5 12 4l8 3.5v9L12 20l-8-3.5Z" /><path d="M12 4v16" opacity=".55" /></>);

export const IconSpinner = ({ size = 18, color = C.accent, style }: P) =>
  <svg width={size} height={size} viewBox="0 0 24 24" style={style} xmlns="http://www.w3.org/2000/svg">
    <circle cx="12" cy="12" r="8" fill="none" stroke={color} strokeOpacity=".25" strokeWidth="2.4" />
    <path d="M20 12a8 8 0 0 0-8-8" fill="none" stroke={color} strokeWidth="2.4" strokeLinecap="round" />
  </svg>;

export const IconWarning = ({ size = 18, color = C.action, style }: P) =>
  wrap(size, color, style, <><path d="M12 4.5 20 19H4Z" /><path d="M12 10v4.2" /><path d="M12 16.6v.6" /></>);

// ---------------- 入口方块的图案（左上角 GameTopLeft）----------------

/**
 * FACT（0.3.1 定位到的两处实测结论，别再倒回去）：
 *  1. Cohtml 2.2.1.3 认 mask，但**只认能当成图片资源加载的 URL**。整份游戏 index.css / index.js 里
 *     data URI 出现 0 次，官方图标全是 `url(Media/Glyphs/Checkmark.svg)` 这种文件路径。
 *     0.3.0 用 `mask-image:url("data:image/svg+xml,...")` + `background-color:#fff` 的空 span，
 *     mask 没生效 → 剩下的就是一整块实心白方 —— 玩家看到的「只有白底」就是这么来的。
 *  2. 游戏的 Button 有 `src` 属性：`src` 存在时它自己渲染 `<img class=icon_be5 onError=缺图占位>`，
 *     `tinted` 时才走官方 TintedIcon（div + mask）。所以图案交给官方组件画，我只给路径。
 *     这样即使 svg 没到，官方占位图会顶上，最坏是蓝底没图案，不会再变成白块。
 * 图案本身随包发布在 UI/images/，宿主根 = UIModuleAsset 所在目录（FACT：ModManager.InitializeUIModules
 * 对每个模组 AddHostLocation("ui-mods", 资产目录)），所以引用写成 coui://ui-mods/images/xxx.svg。
 */
export const LAUNCHER_GLYPH_SRC = "coui://ui-mods/images/BlueprintHub_Glyph.svg";

/**
 * 0.8.0 需求 8：默认头像不再是随包的一张 svg，而是**前端画出来的**纯色块 + 用户名首字母大写
 * （`.bph-avatar` / `.bph-avatar-ini`，见 index.tsx 的 AccountButton）。
 * 平台头像整条不取：读了也不用，就不碰任何账号图片接口，`BlueprintHub_Avatar.svg` 因此退出随包清单。
 * v0.10.0 审查 C9 把这条注释兑现了：**文件本体也已从 UI/images/ 删掉**（作者 2026-10-13 点头）。
 * 之前它虽然没人引用，却被 csproj 那条 `UI\images\**\*.svg` 通配一路收进发布包 ——
 * 「注释说退了、包里还躺着」这种不一致最坏的地方是让下一个人以为还有另一张随包图。
 */
