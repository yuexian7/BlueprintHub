/**
 * C# 桥（组名必须与 BlueprintHubUISystem.kGroup 一致）。
 *
 * 两条通道（其余一律不加，绑定越少越好排障）：
 *   GetState  GetterValueBinding<string> —— C# 是唯一真值源，整块面板状态一个 JSON
 *   Cmd       TriggerBinding<string>     —— 前端回报动作，格式 "kind|arg"
 *
 * 0.3.0 起这条 JSON 里**没有任何成品句子**：只有 slug（词条键）与数字，句子交给 cs2/l10n（见 l10n.ts）。
 *
 * 为什么全裹 try/catch：游戏的模块 loader 是 `import(url).then(...).catch(()=>{})`，
 * 模块顶层任何抛错都会被静默吞掉 → 面板不出现且日志里什么都没有（已踩过的坑）。
 */
import { bindValue, trigger, useValue } from "cs2/api";
import { CATEGORY_COLOR } from "./icons";

export const GROUP = "BlueprintHub";
export const STATE = "GetState";
export const CMD = "Cmd";

/** 命令参数里允许出现 | （搜索词），所以 C# 只按第一个 | 切分。 */
export function cmd(kind: string, arg?: string | number): void {
  try {
    const payload = arg === undefined || arg === null ? kind : kind + "|" + String(arg);
    trigger(GROUP, CMD, payload);
  } catch (e) {
    console.warn("[BlueprintHub] cmd failed", kind, e);
  }
}

function safeBind(): unknown | null {
  try {
    return bindValue<string>(GROUP, STATE, "");
  } catch (e) {
    console.warn("[BlueprintHub] bindValue failed", e);
    return null;
  }
}

const state$ = safeBind();

// ---------------- 与 C# Build() 一一对应的类型 ----------------

export interface CategoryCell {
  id: string;
  slug: string;         // CAT_<id>
  descSlug: string;     // DESC_<id>
  label: string;        // 未知 id 的兜底显示
  count: number;
  selected: boolean;
}

export interface Option { id: string; slug: string; label: string }

export interface ItemCard {
  id: string;
  name: string;
  author: string;       // 空串 = 匿名（前端用 ANONYMOUS 词条）
  authorId: string;
  cover: string;
  /** 0.8.0 需求 4：卡片上只剩这一个数 = 套用次数（工坊那份 + 本机套过的次数）。点赞整条撤了。 */
  applies: number;
  areaM2: number;
  u: string;            // 面积（单位 u = 一个 8m×8m 单元格）—— 0.4.0 起界面只讲 u
  tiles: string;        // 区块数（已按语言无关形态算好）
  areaClass: string;
  areaClassSlug: string;
  agoUnit: string;      // now|min|hour|day|month|year（""= 没有可信时间）
  agoN: number;
  assets: number;
  desc: string;
  cats: string;         // 原始 id，逗号分隔：颜色与占位图按它取
}

export interface AccountState {
  loggedIn: boolean;
  author: string;       // 本机署名（不是 Paradox 账号名，见 UploadService.AuthorName 的注释）
  authorId: string;     // 本机作者键（16 位十六进制）；个人页用它挑出「我发的」
}

/** 详情页：列表项的全部字段 + meta.json 里那些只有点进来才需要的东西。 */
export interface DetailState {
  open: boolean;
  loading: boolean;
  error: string;
  item?: ItemCard;
  gameBuild?: string;
  generator?: string;
  createdAt?: string;
  updatedAt?: string;
  districtName?: string;
  widthM?: number;
  depthM?: number;
  counts?: { segments: number; nodes: number; buildings: number; props: number; trees: number; zones: number };
  sections?: { name: string; bytes: number; sha16: string }[];
  assets?: { name: string; kind: string; modId: string; modName: string }[];
  requiredMods?: string[];
  totalBytes?: number;
  /** 0.5.5 需求 5：地形晕渲预览。游戏没有可编程的地形预览，这张图由蓝图自己的高程节解出来 */
  terrain?: {
    b64: string;          // cells×cells 灰度格 base64；空串 = 这张蓝图没动地形
    cells: number;
    minCm: number;
    maxCm: number;
    stepM: number;
    nx: number;
    ny: number;
    note: "" | "big" | "missing" | string;
    kb: number;
  };
  /** 需求 2：这张蓝图是我发的 → 详情页给「编辑」，点它回到表单 */
  mine?: boolean;
  /** 需求 6/11：本机库里有它才给「套用」，否则先「下载」 */
  downloaded?: boolean;
  apply?: ApplyState;
}

/**
 * 需求 11：套用这一屏的状态。C# 是唯一真值源（相位、进度、跳过数都在 ApplyService 里），
 * 前端只渲染，不自己攒第二份 —— 两边各存一份就会分叉（0.3.x 的透明度就是这么对不上的）。
 */
export interface ApplyState {
  phase: "idle" | "busy" | "done" | "failed" | string;
  bpId: string;
  /** 失败原因：是英文键（not-downloaded / no-anchor / …），不是句子 */
  detail: string;
  planTotal: number;
  queued: number;
  skipped: number;
  canUndo: boolean;
  undoCount: number;
  /** 落点：这块地叫什么 */
  anchor: string;
  objects?: number;
  edges?: number;
  zones?: number;
  terrain?: number;
  unresolved?: number;
  steps?: number;
  /** "terrain" / "areas" / "terrain,areas"：这两节本版不投，界面上要能解释（不假装成功） */
  skippedSections?: string;
}

/**
 * 0.8.0 需求 2/3/5：上传那一屏 = 一张**表单**，不再跟着采集管线的全局状态走。
 * 蓝图与市辖区彻底解耦（需求 2）：这里只有一个「这块地要采谁」的下拉，
 * 生成完之后不留下任何「这个区 = 这张蓝图」的关联，区面板那颗按钮永远只写「上传蓝图」。
 */
export interface Shot { url: string; bytes: number }
/** 0.9.0 需求 8：面板内截图选择器的一行（只有名字/大小/多久以前；完整路径不跨 JS 边界） */
export interface PickRow { i: number; name: string; kb: string; days: number }

export interface DistrictOption { i: number; name: string; areaU: number; picked: boolean }

/**
 * 0.9.0 需求 10：左边那块「3D 面貌图」。
 *
 * 只有一个 url —— 界面显示的与「和3D面貌图一样」那颗按钮收成封面的，是**同一份文件**
 * （C# 侧 Workshop/DistrictViz 把同一张 SVG 同时喂这两头，一个字节都不转）。
 *
 * state 是英文键不是句子：`none` 没选区 / `wait` 正在采 / `ready` / `failed`。
 * seed 挂在 <img> 上当 cache-buster —— 同名文件换了内容，浏览器不会自动重取。
 */
export interface VizState {
  url: string;
  state: "" | "none" | "wait" | "ready" | "failed" | string;
  seed: number;
}

export interface UploadViewState {
  /** true = 从个人页那张草稿卡进来的「编辑」：表单里已经带着上一次填的名字/类型/描述 */
  editing: boolean;
  bpId: string;
  name: string;
  cat: string;
  desc: string;
  created: string;
  districtName: string;
  areaU: number;
  tiles: string;
  ring: string;
  /** 0.9.0 需求 10：左边那块 3D 面貌图（没这一版之前那里画的是 2D 区界轮廓） */
  viz?: VizState;
  /** 「重新选择区域」那一列：C# 只在玩家点开时才扫一次存档 */
  districts: DistrictOption[];
  cover: string;
  shots: Shot[];
  shotMax: number;
  coverMaxKb: number;
  shotMaxKb: number;
  /** "" | "too-big" | "full" | "io" —— 数字与英文键发出来，句子由前端按 slug 取词 */
  shotErr: string;
  /** 0.9.0 需求 8：面板内截图选择器（列 persistentDataPath/Screenshots，后台线程扫） */
  pickErr: string;      // "" | "missing" | "io"（"scan" 由 pickScan 表达）
  pickScan: boolean;
  pickTotal: number;    // 目录里合格文件总数（可能超过展示上限）
  picks: PickRow[];
  loggedIn: string;
  bytes: string;
  missing: string;
}

/** 个人页：本机草稿箱 + 我在工坊发过的蓝图。 */
export interface DraftRow {
  bpId: string;
  name: string;
  category: string;
  path: string;
  bytes: number;
  createdAt: string;
  missing: number;
  /** 0.8.0 需求 5：草稿箱要做成和工坊列表同一种卡片，所以封面/面积也要发出去 */
  cover: string;
  areaU: number;
  /** 按过「上传工坊」= 这份已经排进投递队列（作者的 ingest 认这个文件） */
  queued: string;
}

export interface ProfileState {
  open: boolean;
  drafts: DraftRow[];
  mine: ItemCard[];
  draftsBytes: number;
  /** 草稿箱保留几张（C# 的 UploadService.KEEP_DRAFTS）：那句提示要的是这个数，不是目录封顶 400 */
  draftKeep?: number;
  /** 0.6.0：本机昵称（= 之后每张蓝图 meta.json 的 authorName） */
  nick?: string;
  /** 工坊 profiles/<作者键>.json 里的署名；没发布过 = 空串 */
  serverName?: string;
  serverKnown?: boolean;
  /** 本机还有没随投递发布的昵称改动 */
  nickPending?: boolean;
  /** 需求 9：没登录时草稿箱与「我发布的」都不给用（浏览与下载照旧） */
  signedIn?: boolean;
}

export interface UiState {
  seq: number;
  visible: boolean;
  opacity: number;              // 0~1，直接当背景 alpha 用
  lang: string;                 // zh-HANS / en-US / …（C# 取 activeLocaleId）
  dev: boolean;                 // 读的是本地 dev-catalog（只有开发者机器可能为 true）
  modVersion: string;
  titleSlug: string;
  hotkey: string;
  status: "loading" | "ready" | "empty" | "error" | "noresult" | string;
  statusSlug: string;
  statusDetail: string;         // 一行技术信息（镜像名 / 文件 / 异常类型），不是句子
  truncated?: boolean;
  maxItems?: number;
  cellM?: string;               // 1u 的边长（米），换算提示句子里的那个 8
  tileU?: string;               // 1 地图区块 ≈ 多少 u（C# 由常量算，不写死）
  catSlug?: string;             // 当前选中类型的词条键
  catDescSlug?: string;         // 当前选中类型的定义词条键（「全部」时为空）
  account?: AccountState;
  hooks?: { districtSection: boolean; actionRow: boolean };
  /** 需求 6：列表的数据源可以是工坊，也可以是本机已下载 */
  lib?: boolean;
  /** 需求 1/2：当前选中的是不是市辖区、它叫什么、多大（那颗按钮与面积数字都画在删除那一排里） */
  district?: { selected: boolean; name: string; areaU: number };
  /** 需求 9：二次确认那一层（现在只有登出用） */
  confirm?: { id: string; titleSlug: string; bodySlug: string };
  /** 0.5.0：面板有三个视图（需求 4 的个人页、需求 7 的详情页），由 C# 决定当前是哪个，前端不留副本 */
  view?: "list" | "detail" | "profile" | "upload" | string;
  detail?: DetailState;
  profile?: ProfileState;
  /** 0.5.5 需求 4：上传视图（市辖区面板那颗按钮把人带到这里） */
  uploadview?: UploadViewState;
  toast?: { id: number; slug: string; kind: string };
  categories: CategoryCell[];
  menu?: {
    search: string;
    area: string;
    areaSlug: string;
    areas: Option[];
    sort: string;
    sortSlug: string;
    sorts: Option[];
    page: number;
    pages: number;
    total: number;
    pageSize: number;
  };
  items: ItemCard[];
}

export const EMPTY_STATE: UiState = {
  seq: 0,
  visible: false,
  opacity: 1,
  lang: "en-US",
  dev: false,
  modVersion: "",               // 空串 = 还没拿到 C# 推来的第一份状态；顶栏那颗版本号此时不渲染（宁可什么都不显示，也不闪一个假版本号）
  titleSlug: "PANEL_TITLE",
  hotkey: "",
  status: "loading",
  statusSlug: "STATUS_LOADING",
  statusDetail: "",
  // 兜底形状 = C# Build() 的同一份口径：「全部」在最上面，其下 7 类（需求 8），排序 8 项（需求 7）。
  categories: [
    "all", "residential", "commercial", "industrial", "park", "education", "transit", "public_service",
  ].map((id) => ({
    id, slug: "CAT_" + id, descSlug: id === "all" ? "" : "DESC_" + id,
    label: id, count: 0, selected: id === "all",
  })),
  catSlug: "CAT_all",
  catDescSlug: "",
  cellM: "8",
  tileU: "6070.4",
  account: { loggedIn: false, author: "", authorId: "" },
  hooks: { districtSection: true, actionRow: false },
  lib: false,
  district: { selected: false, name: "", areaU: 0 },
  view: "list",
  detail: { open: false, loading: false, error: "" },
  profile: { open: false, drafts: [], mine: [], draftsBytes: 0, draftKeep: 12, signedIn: false },
  uploadview: {
    editing: false, bpId: "", name: "", cat: "", desc: "", created: "",
    districtName: "", areaU: 0, tiles: "", ring: "",
    viz: { url: "", state: "none", seed: 0 },
    districts: [],
    cover: "", shots: [], shotMax: 6, coverMaxKb: 2048, shotMaxKb: 6144,
    pickErr: "", pickScan: false, pickTotal: 0, picks: [],
    shotErr: "", loggedIn: "0", bytes: "0", missing: "0",
  },
  menu: {
    search: "",
    area: "all",
    areaSlug: "AREA_all",
    // 0.8.0 需求 7：三档变四档（2000u / 6000u / 24000u，最后一档叫「超大」）。生效值由 C# 从 CatalogKit 发。
    areas: [
      { id: "all", slug: "AREA_all", label: "all" },
      { id: "small", slug: "AREA_small", label: "small" },
      { id: "medium", slug: "AREA_medium", label: "medium" },
      { id: "large", slug: "AREA_large", label: "large" },
      { id: "xlarge", slug: "AREA_xlarge", label: "xlarge" },
    ],
    sort: "weekly",
    sortSlug: "SORT_weekly",
    sorts: [
      { id: "weekly", slug: "SORT_weekly", label: "weekly" },
      { id: "uploadTime", slug: "SORT_uploadTime", label: "uploadTime" },
      { id: "createdDesc", slug: "SORT_createdDesc", label: "createdDesc" },
      { id: "createdAsc", slug: "SORT_createdAsc", label: "createdAsc" },
      { id: "areaDesc", slug: "SORT_areaDesc", label: "areaDesc" },
      { id: "areaAsc", slug: "SORT_areaAsc", label: "areaAsc" },
      { id: "nameAsc", slug: "SORT_nameAsc", label: "nameAsc" },
      { id: "nameDesc", slug: "SORT_nameDesc", label: "nameDesc" },
    ],
    page: 1,
    pages: 0,
    total: 0,
    pageSize: 20,      // 0.5.0 需求 6：一排 4 张 × 5 排；真正生效的值由 C# 从 index.json 带过来
  },
  items: [],
};

/**
 * 解析失败 / 后端还没起来时一律回退到 EMPTY_STATE：面板永远能画出来。
 *
 * 0.5.0 需求 8：加一层「同一条字符串只解析一次」的缓存。入口方块、面板壳、顶栏、列表、区面板条目
 * 五个组件都调这个 hook，而 C# 的 getter **每帧都跑**（值没变时返回同一个字符串引用）。
 * 不缓存 = 每帧把一条几十 KB 的 JSON parse 五遍 —— 这是 Cohtml 主线程上的纯浪费，
 * 面板开着就一直吃帧时间。判据用字符串引用/相等比较：C# 那边已经是「没变就返回同一实例」，
 * 所以 `raw === lastRaw` 一次引用比较就能挡住全部重复。
 */
let lastRaw = "";
let lastParsed: UiState = EMPTY_STATE;

export function useUiState(): UiState {
  if (!state$) return EMPTY_STATE;
  let raw = "";
  try {
    raw = useValue<string>(state$) ?? "";
  } catch (e) {
    console.warn("[BlueprintHub] useValue failed", e);
    return EMPTY_STATE;
  }
  if (!raw) return EMPTY_STATE;
  if (raw === lastRaw) return lastParsed;
  try {
    const parsed = JSON.parse(raw) as UiState;
    if (!parsed || typeof parsed !== "object") return EMPTY_STATE;
    lastRaw = raw;
    lastParsed = {
      ...EMPTY_STATE,
      ...parsed,
      categories: Array.isArray(parsed.categories) && parsed.categories.length
        ? parsed.categories
        : EMPTY_STATE.categories,
      menu: parsed.menu ? { ...EMPTY_STATE.menu!, ...parsed.menu } : EMPTY_STATE.menu!,
      items: Array.isArray(parsed.items) ? parsed.items : [],
    };
    return lastParsed;
  } catch (e) {
    console.warn("[BlueprintHub] state json parse failed", e);
    return EMPTY_STATE;
  }
}

/** 7 类色标：唯一出处是 icons.tsx 的 CATEGORY_COLOR（前端两处共用一份，改色不会漏）。 */
export const CAT_COLOR: { [id: string]: string } = CATEGORY_COLOR;

/**
 * 卡片脚注的面积：不足 1u 的东西讲「不足 1u」，其余讲「Nu · M 区块」。
 * 判据用 u 而不是 ㎡（需求 6）：1u = 64 ㎡，所以「不到一格」= round(areaM2/64) < 1。
 */
export const U_AREA_M2 = 64;    // 与 CatalogKit.U_AREA_M2 同值；只用来兜「C# 没给 u 字段」的老目录

export function uOf(it: ItemCard): number {
  const n = parseInt(it.u || "", 10);
  if (!isNaN(n)) return n;
  return it.areaM2 > 0 ? Math.round(it.areaM2 / U_AREA_M2) : 0;
}

export function areaSlugFor(it: ItemCard): string {
  return uOf(it) < 1 ? "CARD_AREA_TINY" : "CARD_AREA";
}

export function areaArgs(it: ItemCard): { [k: string]: string } {
  return { u: it.u || String(uOf(it)), tiles: it.tiles || "0" };
}

/**
 * 卡片没有封面时的占位图案。
 * 0.3.1 改动的原因：这里原本返回 `data:image/svg+xml,...`，而 Cohtml 对 data URI 的支持是
 * 「mask 完全不吃、图片路径按资源加载」—— 官方整份 index.css/index.js 里 data URI 出现 0 次，
 * 左上角那颗方块就是被这个坑成实心白块的。占位图不再走 URL，改成前端**内联 `<svg>` 元素**：
 * 面板里的图标（心形/箭头/警告）一直是内联 SVG，实机确认画得出来，所以这条路比 data URI 稳。
 * 这个函数只负责「画什么」（按 seed 稳定哈希出几块楼），不负责「怎么画」。
 */
export interface CoverBlock { x: number; y: number; w: number; h: number; o: string }
export interface CoverPlan { color: string; blocks: CoverBlock[] }

export function coverPlan(categoryIds: string, seed: string): CoverPlan {
  const first = (categoryIds || "").split(",")[0].trim();
  const color = CAT_COLOR[first] || "#4bc3f1";
  let h = 2166136261;
  for (let i = 0; i < seed.length; i++) {
    h ^= seed.charCodeAt(i);
    h = Math.imul(h, 16777619);
  }
  const rand = (n: number): number => {
    h ^= h << 13; h ^= h >>> 17; h ^= h << 5;
    return Math.abs(h % n);
  };
  const blocks: CoverBlock[] = [];
  for (let i = 0; i < 9; i++) {
    blocks.push({
      x: 6 + rand(84), y: 10 + rand(50), w: 8 + rand(26), h: 6 + rand(18),
      o: (0.1 + rand(28) / 100).toFixed(2),
    });
  }
  return { color, blocks };
}

/** 首字母头像的小色块（作者名哈希出来的颜色，不是身份）。 */
export function avatarColor(seed: string): string {
  let h = 0;
  for (let i = 0; i < (seed || "").length; i++) h = (h * 31 + seed.charCodeAt(i)) & 0xffffff;
  const palette = ["#4bc3f1", "#6ea8fe", "#f0b429", "#ff8f5e", "#9b8cff", "#4caf7d", "#ff6b81", "#c0cb78"];
  return palette[h % palette.length];
}
