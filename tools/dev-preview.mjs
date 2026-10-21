/**
 * 静态预览台（只给开发用，不进模组产物）：
 *   node tools/dev-preview.mjs        → 起服时打印实际地址（默认 8765，被占/被系统划走会顺延）
 * 作用：在没有游戏的情况下把 UI/dist/BlueprintHub.mjs 真的跑起来，检查布局/配色/四态/交互流转。
 * Cohtml 与 Chrome 仍有差别（字体、rem 基准、backdrop-filter、图片缓存），
 * 所以「预览台里对」不等于「游戏里对」；它的价值是让明显画坏的东西在 5 秒内暴露，而不是等一次游戏启动。
 *
 * 0.3.0 起这个台子还多担一件事：**冒充游戏的本地化面**。
 *   词典直接从 Locale.cs 的 PanelZh/PanelZhTw/PanelEn 解析出来，键由本文件的 keyOf 生成 ——
 *   如果 UI/src/l10n.ts 的 keyOf 与 Bpc/PanelKeyKit.cs 的 Key 写得不一样，截图里会直接露出 slug，
 *   于是「前后端键名不同源」这种只有实机才看得见的错，在这里就能拍到。
 *
 * 数据源优先级：本机 dev-catalog → 线上工坊（真目录，通常是空的）→ 空态。
 *   ?demo=12 才生成 12 条合成条目，纯粹为了拍布局（这条路径不会进任何产物，也不会写进仓库）。
 *
 * 0.4.0 起这个台子还要替「市辖区面板」站位：
 *   registry.extend(...) 与 registry.get(...) 在预览台里是真的实现的（见下面 sectionMap / renderDistrict），
 *   所以 ?dpanel=1 能把区面板画出来 —— 包括 0.8.0 需求 1 那条主路：
 *   预览台在 sectionMap 里备着游戏那一排（`Game.UI.InGame.ActionsSection`），前端把它包住之后
 *   我们的按钮就出现在「拆除」旁边，同时发 actok|1，台子据此**不再渲染**我们那条独立 section
 *   （与 C# 的 `visible = JsHookOk && !ActionRowTaken` 同一条判据）。
 *   采集与套用都不在这里测（没有 ECS），这里测的是**版面、状态机与命令链**。
 *
 * 可选参数：BPH_PREVIEW_CATALOG=<dev-catalog 路径>  PORT=8765
 *   ?lang=zh-HANS|zh-HANT|en-US   ?cat=park  ?area=small  ?sort=createdDesc  ?page=2  ?q=xx
 *   ?status=loading|error|empty   ?native=0  ?neighbors=0 ?alpha=0.9 ?demo=15
 *   ?dpanel=1 拍市辖区面板    ?logged=1 已登录    ?nohook=1 钩子没挂上（拍主面板兜底入口）
 *   ?noact=1 「删除那一排包不住」（拍兜底那条独立 section）
 *   ?lib=1 本机已下载那一屏    ?dl=<bpId> 标记成已下载    ?applied=<bpId> 本机套过的次数
 *   ?view=list|detail|profile|upload 直落某一屏（需求 4/7）；?did=<bpId> 指定详情看哪张；?derr=no-response 拍详情失败态
 *   ?apply=idle|busy|done|failed|undo 详情页那一块的套用状态（需求 11）  ?nodistrict=1 当前没选中区
 *   ?dist=<区名>  ?areaU=<u 数>  ?districts=<a,b,c> 上传视图里那几块可选的地
 *   ?nick=<本机署名>  ?servernick=<工坊上那份>（给了就算已发布）  ?nickpend=1 待搬运档还在 —— 0.6.0 昵称四态
 *   ?uphase=busy|done|failed 采集某一态    ?upmissing=1 带缺采提示    ?upname=<草稿名> ?upqueued=1 已排投递
 *   ?shot=1 上传视图已经收进封面 + 两张截图    ?shoterr=too-big|full|io 拍收件失败那一行
 *   ?dialog=N 假「资源管理器」一次交回 N 个文件（需求 12：台子弹不出系统窗口，只能给同样的结果）
 *   ?dialogfail=1 对话框失败（C# 返回 null）→ 界面给 SHOT_FAIL
 *   ?confirm=logout 直接摊开二次确认那一层（需求 9）
 *   ?viz=none|wait|fail|ready 左边那块 3D 面貌图的四态（0.9.0 需求 10）
 *   ?vizseed=N 换一幅（对应那颗「换一幅」）   ?coverviz=1 封面已经用上 3D 面貌图
 *   ?act=click:<css>;clickN:<css>=<n>;text:<css>=<值>;wait:<ms>;geom:<css> —— 页面自己把动作跑一遍，
 *     配 tools/shot.mjs 拍「点下去之后」；geom 量的是「第一行排了几个、右边还剩多少」（需求 8 的几何判据）
 */
import fs from "node:fs";
import http from "node:http";
import path from "node:path";
import os from "node:os";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.join(HERE, "..");
const UI = path.join(ROOT, "UI");
const NM = path.join(UI, "node_modules");
// persistentDataPath 口径与 Platform/LocalLibrary.cs 一致（LocalLow，不是 LocalAppData）
// path.resolve 过一遍：从 Git Bash 传进来的路径常是 C:\...Local/Temp/... 这种混合分隔符，
// 不归一化的话 path.join 出来的绝对路与 CAT 前缀对不上，/files/ 会整片 404（封面全裂）。
const CAT = path.resolve(process.env.BPH_PREVIEW_CATALOG
  || path.join(os.homedir(), "AppData", "LocalLow", "Colossal Order", "Cities Skylines II",
    "ModsData", "BlueprintHub", "dev-catalog"));
const PORT = Number(process.env.PORT || 8765);
const LIVE = "https://yuexian7.github.io/blueprinthub-workshop/";

// 与 Bpc/CatalogKit.cs 同一组常量：1 地图区块 = 14336/23 见方；1u = 一个 8m×8m 功能区单元格
const TILE_EDGE_M = 14336 / 23;
const TILE_M2 = TILE_EDGE_M * TILE_EDGE_M;          // 388508.31
const U_EDGE_M = 8;
const U_M2 = U_EDGE_M * U_EDGE_M;                    // 64
// 0.4.0：「全部」+ 7 类（作者点名：产业区不叫工业区、文教区不只等于教育、公共区一分为二、去掉混合区）
// 0.8.0 需求 7：面积三档变四档。**这三张清单与四档判据都从 Bpc/CatalogKit.cs 现读**（见 readIf 之后那段），
// 台子要是硬编码，C# 改了档位预览台就永远拍不出新那一档 —— 0.7.0 之前 check-copy 也犯过同样的错。
// 0.5.0 需求 6：一排 4 张 × 5 排 = 20。这是**兜底值**，真生效的是 index.json 的 pageSize（见 buildState）：
// 预览台要是硬编码 20，就永远测不出「线上索引还是 15」这种分页错位。
const PAGE_SIZE_DEFAULT = 20;

const readIf = (p) => { try { return fs.readFileSync(p, "utf8"); } catch { return null; } };

// ---------------- 与 C# 同源的那几张清单 ----------------
const KIT = readIf(path.join(ROOT, "Bpc/CatalogKit.cs")) || "";
/** `public static readonly string[] X = { "a", "b" };` → ["a","b"]（跨行也能抓：字符类本来就吃换行） */
const idsOf = (name) => ((KIT.match(new RegExp(name + "\\s*=\\s*\\{([^}]*)\\}", "m")) || [, ""])[1].match(/"([^"]+)"/g) || [])
  .map((s) => s.slice(1, -1));
const numOf = (name, dft) => { const m = KIT.match(new RegExp(name + "\\s*=\\s*(\\d+)L?")); return m ? Number(m[1]) : dft; };
const CAT_IDS = idsOf("CategoryIds");
const SORT_IDS = idsOf("SortIds");
const AREA_IDS = idsOf("AreaIds");
const AREA_SMALL_MAX_U = numOf("SMALL_MAX_U", 2000);
const AREA_MEDIUM_MAX_U = numOf("MEDIUM_MAX_U", 6000);
const AREA_LARGE_MAX_U = numOf("LARGE_MAX_U", 24000);
if (!CAT_IDS.length || !SORT_IDS.length || AREA_IDS.length < 2) {
  console.error("✗ 从 Bpc/CatalogKit.cs 读不出 CategoryIds / SortIds / AreaIds —— 预览台会拿着旧清单拍新界面");
  process.exit(2);
}
/** 与 CatalogKit.AreaClass 同判据（工坊 build-catalog 的 areaClassOf 也是这一条）：u<2000 / ≤6000 / ≤24000 / 超大 */
const areaClassOfU = (u) => (u < AREA_SMALL_MAX_U ? "small" : u <= AREA_MEDIUM_MAX_U ? "medium"
  : u <= AREA_LARGE_MAX_U ? "large" : "xlarge");
const areaClassOf = (m2) => areaClassOfU(Math.round(m2 / U_M2));

/** 顶栏那个版本号必须是真的：直接从 BlueprintHubMod.cs 读 kVersion，免得预览台拍出一张撒谎的图。 */
function modVersion() {
  const src = readIf(path.join(ROOT, "BlueprintHubMod.cs")) || "";
  return (src.match(/kVersion\s*=\s*"([^"]+)"/) || [null, "0.0.0-dev"])[1];
}
const MODVER = modVersion();

/**
 * 面板样式：0.5.5 起游戏里走官方 hasCSS + <link>，模组 bundle 不再往 <head> 注 <style>。
 * 预览台是浏览器，直接读 styles.ts 里那份 PANEL_CSS 塞进页面 —— 与 emit-css.mjs 同一条来源，
 * 保证「拍到的版面」和「游戏里加载的 .css」是同一份字节。
 * **每次请求现读**（v0.10.0 改）：原先在服务启动时读一次，于是「改了 CSS 没重启服务」会拿到旧字节，
 * 而几何断言照样跑得出数 —— 这次排查需求 8 就被这个坑绕了一圈（纸面 1287 实测 1272 对不上）。
 */
const panelCss = () => {
  const src = readIf(path.join(ROOT, "UI/src/styles.ts")) || "";
  const m = src.match(/PANEL_CSS = `([\s\S]*?)`;/);
  return m ? m[1] : "";
};

// ---------------- 词典：从 Locale.cs 现读，杜绝两份文案漂移 ----------------
// 12 个官方语言 → Locale.cs 里那 12 份表的方法名（需求 5）。预览台按同一份路由取词，
// 这样 ?lang=de-DE 拍出来的就是模组真会给德国玩家看的东西，而不是又一份手抄。
const PANEL_TABLE = {
  "zh-HANS": "PanelZh", "zh-HANT": "PanelZhTw", "en-US": "PanelEn",
  "de-DE": "PanelDe", "es-ES": "PanelEs", "fr-FR": "PanelFr", "it-IT": "PanelIt",
  "ja-JP": "PanelJa", "ko-KR": "PanelKo", "pl-PL": "PanelPl", "pt-BR": "PanelPtBr", "ru-RU": "PanelRu",
};
function panelDict(locale) {
  const src = readIf(path.join(ROOT, "Locale.cs")) || "";
  const fn = PANEL_TABLE[locale] || (/HANT/i.test(locale) ? "PanelZhTw" : (/^zh/i.test(locale) ? "PanelZh" : "PanelEn"));
  const start = src.indexOf("Panel(string locale)") >= 0 ? src.indexOf(`Dictionary<string, string> ${fn}()`) : -1;
  if (start < 0) return {};
  const end = src.indexOf("\n        }", start);
  const body = src.slice(start, end < 0 ? start + 20000 : end);
  const re = /\{\s*"([^"]+)"\s*,\s*"((?:\\.|[^"\\])*)"\s*,?\s*\}/g;
  const out = {};
  let m;
  while ((m = re.exec(body))) out[m[1]] = m[2].replace(/\\"/g, '"').replace(/\\u([0-9a-fA-F]{4})/g, (_, h) => String.fromCharCode(parseInt(h, 16)));
  return out;
}
/** 与 Bpc/PanelKeyKit.cs / UI/src/l10n.ts 三处同形（这里再写一遍就是为了当对照面） */
const SETTING_ID = "BlueprintHub.BlueprintHub.BlueprintHubMod";
const keyOf = (slug) => `Options.BLUEPRINT_HUB.${slug}[${SETTING_ID}.Panel.${slug}]`;
const dictFor = (locale) => {
  // v0.13.0：非英文语言先铺一层**英文兜底**，再盖本语言那份 —— 与 C# 的 Locale.BuildPanelMap 同一条口径
  // （那边也是「本语言表 + 英文兜底」两次 Add）。不铺这一层会怎样：预览台缺一个词就画成裸 slug，
  // 而真机是英文兜底 —— 两边不一样，门禁会把「台子没镜像」当成「词条漏配」报出来。
  const d = /^en/i.test(locale) ? panelDict(locale) : { ...panelDict("en-US"), ...panelDict(locale) };
  const bag = {};
  for (const slug of Object.keys(d)) bag[keyOf(slug)] = d[slug];
  return bag;
};

// ---------------- 数据源：dev-catalog → 线上工坊 → 空 ----------------
const hasCatalog = fs.existsSync(path.join(CAT, "catalog", "index.json"));

function loadDev() {
  if (!hasCatalog) return null;
  try {
    const index = JSON.parse(readIf(path.join(CAT, "catalog", "index.json")));
    const items = [];
    for (let p = 1; p <= Math.max(1, index.allPages ?? 1); p++) {
      const raw = readIf(path.join(CAT, "catalog", "all", `p${p}.json`));
      if (!raw) break;
      items.push(...(JSON.parse(raw).items || []));
    }
    return { index, items, from: "dev-catalog" };
  } catch (e) { console.warn("dev-catalog 读失败:", e.message); return null; }
}

async function loadLive() {
  try {
    const index = JSON.parse(await (await fetch(LIVE + "catalog/index.json", { cache: "no-store" })).text());
    const items = [];
    for (let p = 1; p <= Math.max(1, index.allPages ?? 0); p++) {
      const raw = await (await fetch(`${LIVE}catalog/all/p${p}.json`, { cache: "no-store" })).text();
      items.push(...(JSON.parse(raw).items || []));
    }
    return { index, items, from: LIVE };
  } catch (e) { return { index: null, items: [], from: "unreachable:" + e.message }; }
}

/** 合成条目：只给 ?demo=N 用（拍布局），字段与 catalog 的 item 同形。 */
const hex8 = (n) => (n >>> 0).toString(16).padStart(8, "0");
/** 作者键的形状 = IdentityKit 那 16 位十六进制；每三张里有一张是「我」发的，个人页才拍得出「我发布的」。 */
const demoAuthor = (i) => (i % 3 === 0 ? "0f1e2d3c4b5a6978" : hex8(i * 2654435761) + hex8(i * 40503 + 7));
function demoItems(n) {
  const NAMES_ZH = ["河滨住宅街区", "站前商业圈", "老城产业片区", "临港仓储区", "大学路文教片", "中心公园生活圈", "枢纽立交镇", "山景别墅湾"];
  const out = [];
  for (let i = 0; i < n; i++) {
    const cat = CAT_IDS[i % CAT_IDS.length];
    // 面积铺满**四档**（<2000 / ≤6000 / ≤24000 / 超大），否则需求 7 那一档在预览台里根本拍不到
    const u = [40, 320, 900, 1800, 3200, 6100, 14000, 42000][i % 8];
    out.push({
      id: `demo-${i}-${cat}`, author: demoAuthor(i), authorName: i % 4 === 0 ? "" : "Tester " + i,
      name: NAMES_ZH[i % NAMES_ZH.length] + " " + (i + 1), categories: [cat],
      areaClass: areaClassOf(u * U_M2), areaM2: u * U_M2,
      // 0.8.0 需求 4：catalog 里那个数就叫 downloads（= 套用次数），点赞字段整条没有了
      // v0.11.0 需求 2 又把它加回来了：目录里的 likes 是**兜底**字段（服务端没答案时界面用它），
      // 所以 fixture 里得有一份，且要能拍出「服务端答案与目录字段不一样」那一格。
      likes: (i * 7) % 53,
      downloads: i * 11 % 97, hotTotal: i * 31, hotWeekly: (i * 17) % 41,
      createdAt: new Date(Date.now() - (i * 47 + 3) * 864e5).toISOString(),
      updatedAt: new Date(Date.now() - (i * 11 + 1) * 36e5).toISOString(),
      cover: "", assetCount: 20 + i * 3, desc: "预览台合成数据，只为拍布局。",
    });
  }
  return out;
}

// 与 Bpc/BrowseKit.cs 的 UValue / TilesValue / TileUValue / AgoParts 同口径
const uValue = (m2) => String(Math.round(m2 / U_M2));          // CatalogKit.U：四舍五入到整数 u，不加千分位
// 0.5.0 需求 3：小数保留两位，整块仍然只写整数（判据 ±0.005 与 C# 一模一样）
const tilesValue = (m2) => {
  const t = m2 / TILE_M2;
  if (Math.abs(t - Math.round(t)) < 0.005) return String(Math.round(t));
  return t.toFixed(2);
};
// 「0.#」：整数就不带小数点（C# 的 0.# 与 JS 的 toString 在这件事上一致）
const tileUValue = () => String(Math.round(TILE_M2 / U_M2 * 10) / 10);
const cmpText = (a, b) => String(a || "").localeCompare(String(b || ""), "en");   // ≈ C# StringComparer.Ordinal 的够用近似
function agoParts(iso) {
  const ms = Date.now() - new Date(iso).getTime();
  if (!Number.isFinite(ms) || ms < 0) return { unit: "now", n: 0 };
  const min = ms / 6e4, h = min / 60, d = h / 24;
  if (min < 1) return { unit: "now", n: 0 };
  if (h < 1) return { unit: "min", n: Math.floor(min) };
  if (d < 1) return { unit: "hour", n: Math.floor(h) };
  if (d < 30) return { unit: "day", n: Math.floor(d) };
  if (d < 365) return { unit: "month", n: Math.floor(d / 30) };
  return { unit: "year", n: Math.floor(d / 365) };
}

// 列表项 → 卡片字段：C# 的 WriteItem 是这个形状的唯一出处，详情/个人页里复用它（同一个函数 = 同一份口径）
function cardOf(it, src) {
  const ago = agoParts(it.updatedAt);
  // 0.8.0 需求 4：卡片只有一个数 = 套用次数（工坊那份账 + 这台机器自己套过的次数），
  // 与 WriteItem 里 `it.Downloads + svc.LocalApplies(it.Id)` 同一条加法。liked/used 那套本机去重标记整条撤了。
  const applies = (it.downloads || 0) + (session.applies.get(it.id) || 0);
  return {
    id: it.id, name: it.name, author: it.authorName || "", authorId: it.author,
    cover: src.from === "demo" ? "" : (it.cover ? "files/" + it.cover : ""),
    applies,
    // v0.11.0 需求 2：与 C# 的 WriteItem 逐条同口径 ——
    //   likes = 服务端有答案就用那份，没答案才退回目录字段；
    //   liked = 只有写入通道开着时才可能为真（没配 Worker 时整颗心不出现）。
    // 台子**不自加**：点一次只改 liked 集合，人数照旧（那条纪律在 WorkshopWrite.ApplyResult 里）。
    // 上面那句「服务端有答案」在真机是 LikesOf(id) >= 0（没读过 = -1），这里用 Map 有没有这个键表示同一件事。
    likes: session.serverLikes.has(it.id) ? session.serverLikes.get(it.id) : (it.likes || 0),
    liked: session.writeOn && session.liked.has(it.id),
    areaM2: it.areaM2, tiles: tilesValue(it.areaM2), u: uValue(it.areaM2),
    areaClass: it.areaClass || areaClassOf(it.areaM2),
    areaClassSlug: "AREA_" + (it.areaClass || areaClassOf(it.areaM2)),
    agoUnit: ago.unit, agoN: ago.n, assets: it.assetCount, desc: it.desc || "",
    cats: (it.categories || []).join(","),
    // v0.13.0 需求 4：草稿箱那一屏的「待上架」小标（C# 的 WriteItem 只在 true 时发）
    queued: !!it.queued,
    own: !!it.own,
  };
}

// ---------------- 假 C# 侧：一条 GetState + 一条 Cmd ----------------
const session = {
  category: "", search: "", area: "all", sort: "weekly", page: 1,
  forceStatus: "", toast: null, demo: 0, lang: "zh-HANS", opacity: 1, closed: false,
  // 账号 / 挂钩：预览台不碰平台，只把登录态做成 URL 可驱动的（需求 8：这一层已经**没有头像**了）
  loggedIn: false, hook: true,
  // 0.8.0 需求 1：那颗按钮并进「删除」那一排了没有。台子里默认「并上了」，
  // 因为要拍的正是玩家点名的那个位置；?noact=1 才退回自己那一行（C# 靠 actok 决定送不送数据）。
  actionRow: true,
  // 需求 6：左栏最下面那颗 —— 列表数据源是工坊还是本机已下载
  lib: false,
  // v0.12.0 需求 2（作者追加）：第三个数据源 = 草稿箱。与 lib 互斥（C# 那边进一个清另一个）
  drafts: false,
  commented: 0,
  view: "list",                       // list | detail | profile | upload
  authorId: "0f1e2d3c4b5a6978",       // 16 位作者键：个人页用它挑「我发布的」，与真机同一形状
  // 0.6.0：昵称三态。0.8.0 需求 8 之后署名**必须是英文起头的 ASCII**（头像取首字母），
  // 所以这里的默认值也跟着改成 ASCII —— 台子留着中文署名的话，拍出来的头像就不符合真机判据了。
  nick: "Yuexian", serverName: "", serverKnown: false, nickPending: false,
  // 需求 9：二次确认那一层（现在只有登出用）。句子在 C# 那侧只有 slug，这里同一口径。
  confirm: { id: "", titleSlug: "", bodySlug: "" },
  // 需求 4/6/11：本机那两个账本 —— 这台机器套过几次（进 applies）、下载过哪些（进库）
  applies: new Map(), downloaded: new Set(),
  detail: { open: false, loading: false, error: "", bpId: "" },
  upload: { phase: "idle", detail: "", path: "", bpId: "", name: "", cover: "", missing: 0, bytes: 0, seq: 0 },
  // 需求 11：详情页那一块的套用状态（字段 = ApplyService.WriteBlock 发出去的那一份）
  apply: { phase: "idle", bpId: "", detail: "", planTotal: 0, queued: 0, skipped: 0, canUndo: false, undoCount: 0, anchor: "" },
  // 需求 1/2：当前选中的是不是市辖区、叫什么、多大（那颗按钮与面积数字都画在删除那一排里）
  district: { selected: true, name: "滨江新区", areaU: 12480 },
  // 需求 2：「重新选择区域」那一列（真机由 DistrictGeometry.Rescan 出，四档面积各给一块好拍筛选）
  districts: [
    { i: 0, name: "滨江新区", areaU: 12480 },
    { i: 1, name: "旧城中心", areaU: 820 },
    { i: 2, name: "湖东新区", areaU: 26500 },
    { i: 3, name: "港区", areaU: 5200 },
  ],
  picked: 0,
  // 上传视图那张表单（需求 3：值归 C# 存，前端不留第二份）+ 收件进来的图（需求 5）
  form: { editing: false, bpId: "", name: "", cat: "", desc: "", created: "" },
  // 需求 10：玩家有没有自己动过蓝图名字（= UploadService.FormNameTouched）。
  // 判据与 C# 完全一致：只有 submit("form") 交回来的名字**与存的这份不一样**才置真，置真之后换区不再覆盖。
  formTouched: false,
  // v0.11.0 需求 8：上一张在这块屏传成功了（= UploadService.JustPublished）。
  // 界面据此在最右边多摆一颗「再传一张」；C# 那份是唯一真值，这里只是镜像它的行为。
  justPublished: false,
  cover: "", shots: [], shotErr: "",
  // v0.10.0 需求 12：预览台弹不出真的资源管理器，所以「对话框交回来几个文件」做成 URL 可驱动的：
  // ?dialog=N（默认封面 1 张 / 截图 3 张）；?dialogfail=1 = 对话框失败（C# 那边返回 null）。
  // 0.9.0 那三份 picks / pickErr / pickScan（面板内列表）跟着那条命令一起从台子里退掉。
  dialog: 0, dialogFail: false,
  // 0.9.0 需求 10：左边那块 3D 面貌图。vizState 用 ?viz=none|wait|fail 逼出另外三态，
  // vizSeed 换一次 = 「换一幅」换一张图（真机上由 C# 的 DistrictViz 换种子）。
  // v0.10.0 需求 15：vizFor = 手上这张图是为**哪一块地**画的（-1 = 没有图）。
  // 台子用它复现 DistrictViz.Ensure 的按需语义：同一块地重开表单不重画，换区才重画。
  vizState: "ready", vizSeed: 1, vizFor: -1,
  // v0.11.0 需求 2/3：**写入通道**（点赞 / 评论 / 删除）的三个开关。
  // writeOn 复现的是 C# 那条 `WorkshopWrite.Enabled`（有没有配 write-config.json）——
  // 关掉时评论与点赞整块不出现（作者定案「部署前不给玩家看半成品」），
  // 所以台子必须能拍出这一关的**两面**，否则「关掉时藏干净」这条永远没人验。
  categories: [],
  dlFail: "",
  writeOn: false, likedFlag: false, serverLikeRaw: "", appliedTo: "",
  // 这台假机器点过赞的蓝图；serverLikes 是「服务端那份答案」（Map<bpId, 人数>，**没有这一项 = 未知**）。
  // 关键口径与 WorkshopWrite.ApplyResult 一致：没有答案时界面退回目录里的 likes 字段；
  // 客户端永远不自己 +1（台子同样不自加：点一次只改 liked 集合，人数照旧）。
  liked: new Set(), serverLikes: new Map(),
  // v0.11.0 需求 3：评论区。?posts=N 造 N 条顶层评论（各带若干回复），?postlike=1 让第一条显示成「我赞过」，
  // ?postloading=1 = 服务端那份还没读回来（界面说「评论在读」，不拿空列表冒充「还没有评论」）。
  // 排序**不在这里做** —— 界面拿到的顺序就该是 C# PostKit.Arrange 排好的，
  // 台子按 fixture 的数组顺序原样送出去（排错的断言由 tests/t3 钉，那边是真代码）。
  postCount: 0, postLikedFirst: false, postLoading: false,
  // 台子里「服务端」那份楼：Map<bpId, 顶层评论[]>。按过发送 / 点赞 / 删除都要留在下一帧，
  // 否则「点了没反应」这一整类问题在台子里永远拍不出来（那正是 0.10.0 需求 13 的根因形状）。
  threads: new Map(),
  // v0.11.0 需求 9：预览那一份临时草稿的 id（"" = 现在没有在预览）。
  previewDraft: "", previewSeq: 0,
  // 个人页草稿箱：?drafts=N 造 N 张合成草稿（两栏各 50% 的版面要能拍到「一排两张」）；
  // savedDrafts 是这台「假机器」按过保存至草稿箱之后真攒下来的那几张
  draftCount: 0, savedDrafts: [],
  // 需求 1：按过删除的草稿 id（墓碑）。?drafts=N 那几行是按序号现生成的，不在 savedDrafts 里，
  // 所以「删掉一张」必须有这份名单才表达得出来（否则点删除按钮画面一动不动，像前端的 bug）。
  draftGone: new Set(),
};
let source = null;   // { index, items, from }
let sourceAt = 0;

/** UploadService 那三个图片上限与草稿箱保留数：**从 C# 现读**，免得界面把旧数字当规格说出来。 */
const UP = (() => {
  const src = readIf(path.join(ROOT, "Workshop/UploadService.cs")) || "";
  // 值写成 `2L * 1024L * 1024L` 这种算式，所以先按字符白名单整段取出来再算：
  // 匹配只允许 数字 / L / 乘号 / 空白 —— 别的字符（哪怕有人把常量写成 1<<20）都会退回默认值而不是被执行。
  const num = (name, dft) => {
    const m = src.match(new RegExp(name + "\\s*=\\s*([0-9Ll*\\s]+);"));
    if (!m) return dft;
    const expr = m[1].replace(/[Ll\s]/g, "");
    if (!/^[0-9*]+$/.test(expr)) return dft;
    const v = Number(Function('"use strict";return (' + expr + ")")());
    return Number.isFinite(v) && v > 0 ? v : dft;
  };
  return {
    coverMaxKb: Math.round(num("MAX_COVER_BYTES", 2 * 1048576) / 1024),
    shotMaxKb: Math.round(num("MAX_THUMB_BYTES", 6 * 1048576) / 1024),
    shotMax: num("MAX_THUMBS", 6),
    draftKeep: num("KEEP_DRAFTS", 12),
  };
})();
const RING_POLYS = [
  [[60, 120], [420, 90], [700, 210], [880, 420], [760, 780], [430, 900], [150, 760], [40, 420]],
  [[120, 80], [520, 60], [760, 300], [700, 640], [380, 860], [100, 640], [60, 320]],
  [[40, 300], [300, 60], [640, 60], [900, 300], [900, 640], [640, 900], [300, 900], [40, 640]],
  [[200, 120], [600, 140], [820, 420], [620, 820], [240, 800], [100, 460]],
];

async function getSource(demo) {
  if (demo > 0) return { index: { pageSize: PAGE_SIZE_DEFAULT, total: demo }, items: demoItems(demo), from: "demo" };
  const dev = loadDev();
  if (dev) return dev;
  if (!source || Date.now() - sourceAt > 60000) { source = await loadLive(); sourceAt = Date.now(); }
  return source;
}

async function buildState() {
  advanceApply();                      // 套用的 busy→done 按「出一次状态走一格」推进（见 advanceApply 的注释）
  const src = await getSource(session.demo);
  // 需求 6：同一个左栏、同一套筛选，数据源可以是工坊目录，也可以是**本机已下载**。
  // v0.12.0 需求 2：第三个数据源 = 草稿箱（ProfileService.Rows 那份，drafts 目录扫出来的）。
  // 与 C# 一样：三条列表过同一条筛排算式，不会出现「工坊页能筛、本机页筛不动」。
  const libOn = !!session.lib;
  const draftsOn = !!session.drafts;
  let pool = libOn ? src.items.filter((x) => session.downloaded.has(x.id)) : [...src.items];
  // 刚通过写入服务上传的那些（真机是目录里多出来的行）。
  // **顺序要紧**：真机上「最近更新」会把刚传的排最前，而演示目录有 24 张、一页只放 20，
  // 直接 prepend 之后再排序会被后面的行挤到第二页去（第一版就是这样，断言拿不到它）。
  // 所以把 updatedAt 打到**现在**，并让排序真的跑一遍 —— 这样任何排序档下它的位置都与真机同构。
  if (!libOn && !draftsOn && session.myUploads && session.myUploads.length) {
    const have = new Set(pool.map((x) => x.id));
    const fresh = session.myUploads.filter((x) => !have.has(x.id));
    if (fresh.length) {
      pool = fresh.map((x) => ({ ...x, updatedAt: new Date().toISOString(), createdAt: new Date().toISOString() })).concat(pool);
    }
  }
  if (draftsOn) {
    // 草稿箱：卡片形状与工坊条目一致，所以从 savedDrafts 那一份拼出 ListItem。
    // 没有面积（草稿只记 u），面积档按最小档给（卡片只拿它挑文案），
    // 封面用 drafts 那份 coui 地址（与 C# 的 ProfileService.StageCover 同形）。
    pool = draftRows().map((d) => ({
      id: d.bpId, name: d.name, authorName: session.nick,
      categories: d.category ? [d.category] : [],
      areaClass: "small", areaM2: 0, u: d.areaU || 0, tiles: 0,
      downloads: 0, hotTotal: 0, hotWeekly: 0,
      updatedAt: d.createdAt, createdAt: d.createdAt,
      desc: d.desc || "", assetCount: 0,
      coverUrl: d.cover || "",
      coverRepoPath: "",
      // v0.13.0 需求 4：草稿卡上那枚「已排进投递队列」小标（只有本机草稿可能有）
      queued: d.queued === "1",
      // v0.13.0：草稿是**自己的**内容 —— 卡片不画作者那一格（与 C# 的 it.Own 同名同义）
      own: true,
    }));
  }
  const libTotal = pool.length;
  if (session.categories.length) {
    pool = pool.filter((x) => {
      const cs = x.categories || [];
      return session.categories.some((c) => cs.includes(c));
    });
  }
  if (session.area !== "all") pool = pool.filter((x) => x.areaClass === session.area);
  const q = session.search.trim().toLowerCase();
  if (q && !libOn) {
    const score = (x) => {
      const n = (x.name || "").toLowerCase();
      if (n === q) return 1000; if (n.startsWith(q)) return 600; if (n.includes(q)) return 400;
      if ((x.authorName || "").toLowerCase().includes(q)) return 250;
      if ((x.desc || "").toLowerCase().includes(q)) return 100;
      return null;
    };
    pool = pool.map((x) => [score(x), x]).filter(([s]) => s !== null)
      .sort((a, b) => b[0] - a[0] || b[1].hotWeekly - a[1].hotWeekly).map(([, x]) => x);
  }
  // 与 CatalogKit.MakeComparator 同序（8 项，需求 7）：同分一律落到可预期的次键，避免每次刷新乱跳
  const cmpDt = (a, b) => cmpText(b || "", a || "");          // 新→旧
  const ascDt = (a, b) => cmpText(a || "", b || "");          // 旧→新
  pool.sort({
    weekly: (a, b) => (b.hotWeekly - a.hotWeekly) || (b.hotTotal - a.hotTotal) || cmpText(b.updatedAt, a.updatedAt),
    uploadTime: (a, b) => cmpDt(a.updatedAt, b.updatedAt) || cmpText(a.name, b.name),
    createdDesc: (a, b) => cmpDt(a.createdAt, b.createdAt) || cmpDt(a.updatedAt, b.updatedAt),
    createdAsc: (a, b) => ascDt(a.createdAt, b.createdAt) || ascDt(a.updatedAt, b.updatedAt),
    areaDesc: (a, b) => (b.areaM2 - a.areaM2) || cmpDt(a.updatedAt, b.updatedAt),
    areaAsc: (a, b) => (a.areaM2 - b.areaM2) || cmpDt(a.updatedAt, b.updatedAt),
    nameAsc: (a, b) => cmpText(a.name, b.name),
    nameDesc: (a, b) => cmpText(b.name, a.name),
  }[session.sort] || ((a, b) => b.hotWeekly - a.hotWeekly));

  const total = pool.length;
  const pageSize = (src.index && src.index.pageSize) || PAGE_SIZE_DEFAULT;   // 索引没给才退回常量
  const pages = Math.ceil(total / pageSize);
  const page = Math.max(1, Math.min(session.page, pages || 1));
  const slice = pool.slice((page - 1) * pageSize, page * pageSize).map((it) => cardOf(it, src));

  let status = session.forceStatus || (total === 0 ? (src.index && src.index.total === 0 ? "empty" : "noresult") : "ready");
  // 需求 6：本机库是空的 ≠ 工坊是空的 —— C# 给的状态字面量是 "library"，说的话与引导的下一步都不一样
  if (libOn && !session.forceStatus && libTotal === 0) status = "library";
  // v0.12.0 需求 2：草稿箱空着又是另一句（三个池子三句话，别混用）
  if (draftsOn && !session.forceStatus && libTotal === 0) status = "drafts";
  if (status === "error") session.forceStatus = "";   // 一次性的：点重试就恢复
  return {
    seq: Date.now(), visible: !session.closed, opacity: session.opacity, lang: session.lang,
    dev: src.from === "dev-catalog" || src.from === "demo",
    modVersion: MODVER, titleSlug: "PANEL_TITLE", hotkey: "B",
    status,
    statusSlug: status === "error" ? "ERR_TITLE" : status === "empty" ? "EMPTY_TITLE"
      : status === "loading" ? "STATUS_LOADING" : status === "noresult" ? "NORESULT_TITLE" : "",
    statusDetail: status === "error" ? "pages raw jsdelivr → no response" : "",
    truncated: false, maxItems: 20 * pageSize,
    // 需求 6 那句换算提示的两个数：C# 由常量现算（cellM=8、tileU≈6070.4），这里同一口径
    cellM: String(U_EDGE_M), tileU: tileUValue(),
    // 需求 6：这一屏的数据源（前端据此把左栏最下面那颗写成「返回社区工坊」还是「已下载的蓝图」）
    lib: libOn,
    // v0.12.0 需求 2：草稿箱那一屏（前端把左栏第二颗写成「草稿箱」选中态）
    drafts: draftsOn,
    // 顶栏那颗按钮 = 个人资料（需求 8：**这一层没有 avatar 这个字段了**，头像是署名首字母画出来的）
    account: { loggedIn: session.loggedIn, author: session.nick, authorId: session.authorId },
    // 需求 1/2：两条腿各自回执。没挂上时主面板出兜底入口；并进删除那一排时我们那条 section 不送数据
    hooks: { districtSection: session.hook, actionRow: session.actionRow },
    // 需求 1：按钮画在删除那一排里 = 只在选中的是市辖区时出现，判据只有 C# 这一份
    district: { selected: session.district.selected, name: session.district.name, areaU: session.district.areaU },
    // 需求 9：二次确认那一层（id 空 = 没有确认框开着）
    confirm: session.confirm.id ? { ...session.confirm } : undefined,
    // 桥层到这里为止：0.8.0 之后**没有** upload 这个字段了（采集状态不再常驻在按钮上），
    // 表单那一屏的数据全在 uploadview 里，只在站着那一屏才发出去（需求 8：列表页每帧的 JSON 不该被撑胖）
    toast: session.toast || undefined,
    // 需求 8：左栏最上面是「全部」（不显示定义），其下 7 类各带 DESC_* 词条键
    categories: [
      {
        id: "all", slug: "CAT_all", descSlug: "", label: "all",
        count: src.items.length,
        selected: session.categories.length === 0,
      },
      ...CAT_IDS.map((id) => ({
        id, slug: "CAT_" + id, descSlug: "DESC_" + id, label: id,
        count: src.items.filter((x) => (x.categories || []).includes(id)).length,
        selected: session.categories.includes(id),
      })),
    ],
    catSlug: "CAT_" + (session.categories.length === 1 ? session.categories[0] : "all"),
    catDescSlug: session.categories.length === 1 ? "DESC_" + session.categories[0] : "",
    menu: {
      search: session.search, area: session.area, areaSlug: "AREA_" + session.area,
      areas: AREA_IDS.map((x) => ({ id: x, slug: "AREA_" + x, label: x })),
      sort: session.sort, sortSlug: "SORT_" + session.sort,
      sorts: SORT_IDS.map((x) => ({ id: x, slug: "SORT_" + x, label: x })),
      page, pages, total, pageSize,
    },
    items: status === "ready" ? slice : [],
    // v0.11.0 需求 2/3：写入通道开没开（= C# 那句 WorkshopWrite.Enabled）。
    // 关着的时候界面整块不出现点赞与评论 —— 作者定案「部署前不给玩家看半成品」。
    writeOn: session.writeOn,
    // v0.13.0 需求 8：预览时面板是关着的，但底部那条提示要一直在（C# 顶层同一格）。
    // 判据必须是「有预览草稿 **且** 面板关着」—— 只判前者会让台子把上一次 ?act=click:.bph-btn-preview
    // 留下的状态带到下一张图上（实拍里看到「没预览却挂着提示条」）。C# 那边是 SetVisible(false) 与
    // m_PreviewBpId 同时成立，这里镜像的正是那两条同时为真。
    previewing: !!session.previewDraft && !!session.closed,
    // 需求 4/7：三屏的路由与那两屏的数据（列表屏不带 detail/profile，和 C# 的「只在站那一屏才发」同口径）
    view: session.view,
    detail: session.view === "detail" ? detailPayload(src) : undefined,
    profile: session.view === "profile" ? profilePayload(src) : undefined,
    uploadview: session.view === "upload" ? uploadViewPayload(src) : undefined,
  };
}

/** 当前挑中的那块地（需求 2：表单里换一块地，面积与轮廓都跟着重算）。 */
function pickedDistrict() {
  const d = session.districts;
  const i = Math.max(0, Math.min(session.picked, d.length - 1));
  return d[i] || { i: 0, name: session.district.name, areaU: session.district.areaU };
}
/** 区界轮廓：0..1000 的 "x,y;x,y"。每块地一条确定的多边形，换区要看得出轮廓真的跟着变了。 */
function ringOf(index) {
  const poly = RING_POLYS[Math.abs(index) % RING_POLYS.length];
  return poly.map(([x, y]) => x + "," + y).join(";");
}

/**
 * 上传视图（0.8.0 需求 2/3/5 重做）：字段 = C# WriteUpload 的那一份，一个不多一个不少。
 * 采集状态不再出现在这一屏的常驻文字里（需求 2）；图片是封面 + 截图两条独立的路（需求 5）。
 */
/**
 * 左边那块图的状态（0.9.0 需求 10 → **v0.11.0 需求 6**：不再 SVG 渲染，改成斜拍实拍）。
 *
 * 台子里没有模组在跑、也没有游戏画面可截，所以给一张**形状对得上**的替身图，
 * 要看的是「图铺满那块 845×520 的框、换一幅真的换了一张、manual 那一态两颗按钮出得来」。
 * 这张图是 **VizSvg 画出来的 SVG**（v0.12.0 需求 6：截图路线整条退场），
 * 判据从「要不要重拍」变成「这块地有没有画过」（Workshop/VizRender.Ensure 的 ForRing + State 两格），
 * t3 的 [VizSvg] 一组钉渲染器本身，这里只钉界面表现。
 *
 * 四个态与 C# 的 VizRender.State 一字不差：none / wait / ready / failed。
 * **manual 这一态没了**（那是截图路线的「自动拍不成、镜头留给玩家」，矢量图不会拍不成）。
 * 文件名照 C# 那个形状：`viz-<版次>-<区指纹>.svg`（VizRender 的第 ~107 行），
 * 台子给的是替身 SVG，扩展名留着 .svg 才能被浏览器按图片渲染。
 */
function vizPayload() {
  const st = session.vizState || "ready";
  if (st !== "ready") return { url: "", state: st, seed: session.vizSeed };
  // 版次固定 1、区指纹给个确定值（真机是那块地多边形的指纹，这里取个常数即可复现）
  return { url: `coui://blueprinthubcovers/viz-1-1234.svg`, state: "ready", seed: session.vizSeed };
}

/**
 * v0.11.0 需求 3：评论区那份 fixture。**顺序原样不动**（那是 C# PostKit.Arrange 的活，t3 那边用真代码钉），
 * 台子只负责把「有评论 / 没评论 / 我点过赞 / 我自己发的（才有删除）」四种长相拍出来。
 * 正文与署名是玩家自己写的东西：原样送，不进词条（需求 5 那条纪律）。
 *
 * 台子里台子**就是那个假服务端**，所以按 bpId 存一份可写的楼（session.threads）：
 * 发一条、点一次赞都要能留在下一帧里，否则「按了没反应」这一整类问题在台子里永远拍不出来。
 * ?posts=N 只是**造 fixture 的开关**：这张蓝图还没有楼时按 N 条铺出来，已经有了就原样继续用。
 */
function postsPayload(bpId) {
  let threads = session.threads.get(bpId);
  if (!threads) {
    threads = buildFixturePosts(bpId, session.postCount);
    if (threads.length) session.threads.set(bpId, threads);
  }
  const total = threads.reduce((a, x) => a + 1 + (x.replies || []).length, 0);
  return { posts: threads, postTotal: total };
}

/** onCmd 里也要动同一份楼：没有就照 ?posts= 铺一份（= 真机上「读回来的是空列表」那条路）。 */
function ensureThreads(bpId) {
  let t = session.threads.get(bpId);
  if (!t) { t = buildFixturePosts(bpId, session.postCount); session.threads.set(bpId, t); }
  return t;
}

/** 按 id 哈希造一份**确定的**服务端点赞数（没读过 = 未知，走目录字段；见 cardOf 那条加法）。 */
function demoLikes(id) {
  const h = Math.abs(parseInt(String(id).replace(/[^0-9a-f]/gi, "").slice(-4) || "0", 16) || 97);
  return h % 41;
}

/** 与 Bpc/PostKit.CleanComment 同口径的最小版：丢控制字符、连续换行压一个、剃首尾、300 字封顶。 */
function PostKitClean(raw) {
  if (!raw) return "";
  let out = "", lastNl = true;
  for (const c of String(raw)) {
    // 换行的三种写法都要认：\n 是我们要留的那个，U+2028/U+2029 是行/段分隔符
    // （Cohtml 按 \n 折行，那两种会让那一行的高度算歪）。写成 \u 转义而不是字面字符：
    // 它们在编辑器与 diff 里是隐形的，写成 `c === " "` 谁都看不出比的是哪一个。
    const nl = c === "\n" || c === "\u2028" || c === "\u2029";
    if (c === "\r" || c === "\uFEFF") continue;                 // 回车与 BOM 丢掉
    if (nl) { if (lastNl) continue; out += "\n"; lastNl = true; continue; }
    if (c < " " || c === "\u007F") continue;                     // 其余控制字符直接丢
    out += c; lastNl = false;
    if (out.length >= 300) break;
  }
  return out.replace(/^[\s\n]+|[\s\n]+$/g, "");
}

let threadSeq = 0;

function buildFixturePosts(bpId, n) {
  if (n <= 0) return [];
  const H = Math.abs(parseInt(String(bpId).replace(/[^0-9a-f]/gi, "").slice(-4) || "0", 16) || 97);
  const ago = (min) => new Date(Date.now() - min * 60000).toISOString().replace(/\.\d+Z$/, "Z");
  const ZH = [
    "这套绿化配得很舒服，直接照搬了。", "道路转角那里是不是少了一段？我套完有个缺口。",
    "请问住宅密度调过吗，想参考一下。", "好看，但是缺了两个 MOD，装了才套得动。",
    "第一次用这个，谢谢分享。", "路灯间距可以再大一点，夜里有点晃。",
  ];
  const RE = ["同问。", "作者回过了，在简介里。", "我装上那个 MOD 就正常了。", "我这里也一样。"];
  const top = [];
  for (let i = 0; i < n; i++) {
    const id = "c" + i;
    const mine = i % 4 === 3;                       // 每四条留一条是「我」发的（才有那颗删除）
    const replies = [];
    if (i % 3 === 0) {
      const rc = (H + i) % 3;
      for (let j = 0; j < rc; j++) {
        replies.push({
          id: id + "-r" + j, parentId: id, author: "玩家" + (j + 2 + i), authorId: "u" + (j + 2 + i),
          mine: false, body: RE[(i + j) % RE.length], deleted: false,
          likes: (i * 3 + j) % 5, likedByMe: false, agoUnit: "min", agoN: 10 + j, createdAt: ago(10 + j),
        });
      }
    }
    top.push({
      id, parentId: "", author: mine ? session.nick : "玩家" + (i + 1), authorId: mine ? session.authorId : "u9" + i,
      mine, body: ZH[i % ZH.length],
      deleted: i % 7 === 6,                         // 每七条留一条软删的（那句「已被作者删除」要有东西可拍）
      likes: (n - i) * 2 + (H % 3), likedByMe: i === 0 && session.postLikedFirst,
      agoUnit: i < 2 ? "min" : i < 4 ? "hour" : "day", agoN: i + 1,
      createdAt: ago((i + 1) * 37), replies,
    });
  }
  return top;
}

function uploadViewPayload(src) {
  const d = pickedDistrict();
  const f = session.form;
  // 「编辑」工坊上那一张（详情页那颗）：字段从目录里那条抄回来 —— 与 C# PrepareEdit 同一条路
  if (f.pending) {
    const it = src.items.find((x) => x.id === f.pending);
    if (it) {
      f.name = it.name; f.cat = (it.categories || [])[0] || CAT_IDS[0];
      f.desc = it.desc || ""; f.created = String(it.createdAt || "").slice(0, 10); f.editing = true;
    }
    f.pending = "";
  }
  return {
    editing: !!f.editing, bpId: f.bpId || "", name: f.name || "", cat: f.cat || "",
    desc: f.desc || "", created: f.created || "",
    districtName: d.name, areaU: d.areaU,
    tiles: d.areaU > 0 ? tilesValue(d.areaU * U_M2) : "",
    ring: ringOf(session.picked),
    viz: vizPayload(),
    districts: session.districts.map((o, i) => ({ i, name: o.name, areaU: o.areaU, picked: i === session.picked })),
    cover: session.cover, shots: session.shots.map((s) => ({ url: s.url, bytes: s.bytes })),
    shotMax: UP.shotMax, coverMaxKb: UP.coverMaxKb, shotMaxKb: UP.shotMaxKb,
    shotErr: session.shotErr,
    // v0.13.0 需求 5：「蓝图信息」那一栏（C# 发的是 Bpc.BlueprintInfo.Rows 算好的行）。
    // 台子按同一份行序造数：建筑 / 道具 / 树 / 路长 / 路段 / 功能区 / 数据包。
    // infoReady 跟着左边那张图走 —— 图没出来就没有采集结果，界面显示「采集完成后…」。
    infoReady: session.vizState === "ready",
    infoRows: session.vizState === "ready" ? [
      { k: "BUILDINGS", v: "128", u: "" },
      { k: "PROPS", v: "340", u: "" },
      { k: "TREES", v: "512", u: "" },
      { k: "ROADS", v: "3.4", u: "km" },
      { k: "SEGMENTS", v: "620", u: "" },
      { k: "ZONES", v: "1840", u: "" },
    ] : [],
    infoAssets: session.vizState === "ready" ? [
      { name: "ResidentialLow", kind: "building", mod: "", fromMod: false },
      { name: "CommercialHigh", kind: "building", mod: "", fromMod: false },
      { name: "Small Road", kind: "net", mod: "", fromMod: false },
      { name: "Tree01", kind: "tree", mod: "", fromMod: false },
      { name: "Harbour Crane", kind: "prop", mod: "4123", fromMod: true },
      { name: "Modded Station", kind: "building", mod: "9012", fromMod: true },
    ] : [],
    // v0.13.0 需求 5：数据包大小（显示在面积右边；与 C# 的 pkgValue/pkgUnit 同名同义）
    pkgValue: session.vizState === "ready" ? "2.4" : "",
    pkgUnit: session.vizState === "ready" ? "mb" : "",
    infoAssetTotal: session.vizState === "ready" ? 6 : 0,
    infoAssetsMore: false,
    // v0.10.0 需求 12：pickErr / pickScan / pickTotal / picks 四条跟着面板内选择器一起退场
    //（与 C# 的 WriteUpload 同一口径：那边不发，这里也不能发 —— 少一边就是「预览台能跑、游戏里画不出来」）。
    loggedIn: session.loggedIn ? "1" : "0",
    justPublished: !!session.justPublished,      // = C# 那句 w.Bool("justPublished", ...)
    bytes: String(session.upload.bytes || 0), missing: String(session.upload.missing || 0),
  };
}

/** 24×24 晕渲格的确定假数据：一个偏心的丘 + 一条谷，base64 与 C# 的 TerrainKit 同口径（每格一字节）。 */
function terrainPayload() {
  const n = 24;
  const bytes = Buffer.alloc(n * n);
  for (let y = 0; y < n; y++) {
    for (let x = 0; x < n; x++) {
      const dx = (x - 9) / 6, dy = (y - 10) / 6;
      const hill = 6 * Math.exp(-(dx * dx + dy * dy));
      const vx = (x - 17) / 4, vy = (y - 16) / 9;
      const valley = -3 * Math.exp(-(vx * vx + vy * vy));
      const l = 0.6, lz = 0.53;
      const gx = -(hill * dx / 6) + (valley * vx / 4);
      const gy = -(hill * dy / 6) + (valley * vy / 9);
      const dot = (l * -gx + l * -gy + lz) / Math.sqrt(gx * gx + gy * gy + 1);
      let v = 0.5 + 0.9 * (dot - lz);
      v = Math.max(0, Math.min(1, v));
      bytes[y * n + x] = Math.round(v * 255);
    }
  }
  return { b64: bytes.toString("base64"), cells: n, minCm: -310, maxCm: 620, stepM: 2, nx: 96, ny: 96, note: "", kb: 0 };
}

/** 详情页的 meta.json：预览台按 bpId 现算一份确定值（真实现是 DetailService 拉仓库里的那个文件）。 */
function detailPayload(src) {
  const d = session.detail;
  // 没点名 bpId 就用目录里第一张：?view=detail 这种「拍某一屏」的用法不该依赖具体 fixture id
  const want = d.bpId || (src.items[0] && src.items[0].id) || "";
  const it = src.items.find((x) => x.id === want);
  // ?derr= 是「拍失败态」的开关：它比「能不能找到条目」优先，否则 derr 永远被真目录盖掉
  if (d.error) return { open: true, loading: false, error: d.error };
  if (!it) return { open: true, loading: false, error: "no-response" };
  if (d.loading) return { open: true, loading: true, error: "" };
  // seed(模数)：拿 id 尾部的十六进制当随机源 —— 同一个 id 每次拍出同一张图，截图才可比对。
  // （这里以前写成 seed(it.id)：模数变成 undefined，% undefined = NaN，于是详情页一片 0/NaN/null。）
  const h = parseInt(String(it.id).replace(/[^0-9a-f]/gi, "").slice(-4) || "0", 16) || 137;
  const seed = (mod) => Math.abs(h) % mod;
  const sections = ["terrain", "nets", "objects", "zones", "areas"].map((name, i) => ({
    name, bytes: i === 0 ? 0 : 40960 * (i + 1) + seed(9000),
    sha16: i === 0 ? "" : (it.id.replace(/-/g, "").slice(0, 16)),
  }));
  // v0.13.0 需求 9：详情页那一栏与上传页**同一份口径**（C# 的 Bpc.BlueprintInfo.Rows 算好的行）。
  // 台子按同一行序造：建筑 / 道具 / 树 / 路长 / 路段 / 功能区 / 数据包。
  const infoRows = [
    { k: "BUILDINGS", v: String(60 + seed(90)), u: "" },
    { k: "PROPS", v: String(200 + seed(300)), u: "" },
    { k: "TREES", v: String(300 + seed(400)), u: "" },
    { k: "ROADS", v: (2 + seed(30) / 10).toFixed(1), u: "km" },
    { k: "SEGMENTS", v: String(400 + seed(500)), u: "" },
    { k: "ZONES", v: String(1000 + seed(900)), u: "" },
    // v0.13.0 需求 5：数据包**不在**这张表里（作者要它显示在「面积右边」，见 pkgValue/pkgUnit）
  ];
  const kinds = ["building", "prop", "tree", "other"];
  const assets = [];
  for (let i = 0; i < 14; i++) {
    const modded = i % 5 === 0;
    assets.push({
      name: (modded ? "Asset-" : "Vanilla-") + (i + 1) + " " + kinds[i % 4],
      kind: kinds[i % 4],
      modId: modded ? String(700000000 + i) : "",
      modName: modded ? "某个资产模组" : "",
    });
  }
  return {
    open: true, loading: false, error: "",
    item: cardOf(it, src),
    terrain: terrainPayload(),
    gameBuild: "1.3.0f1", generator: MODVER,
    createdAt: String(it.createdAt || "").slice(0, 10),
    districtName: "滨江新区 " + (1 + seed(9)),
    widthM: 640 + seed(320), depthM: 512 + seed(260),
    counts: { segments: 812 + seed(400), nodes: 233 + seed(90), buildings: 96 + seed(60), props: 140 + seed(70), trees: 511 + seed(300), zones: 74 + seed(40) },
    sections, assets,
    // v0.13.0 需求 5/9：资产总数（C# 发 assetTotal；界面按它决定要不要说「显示前 M / 共 N」）
    assetTotal: assets.length,
    infoRows,
    pkgValue: (sections.reduce((a, x) => a + x.bytes, 0) / 1048576).toFixed(2), pkgUnit: "mb",
    totalBytes: sections.reduce((a, x) => a + x.bytes, 0),
    // 需求 2/6/11：这一屏要知道三件事 —— 是不是我发的（才给「编辑」）、本机库有没有它（下载 vs 套用）、套用到哪了
    mine: it.author === session.authorId,
    downloaded: session.downloaded.has(it.id),
    apply: applyPayload(it.id),
    // v0.11.0 需求 2/3：详情页那两颗 —— 点赞的服务端答案 + 评论区。
    // 上面那两个开关是按 URL 存的「有没有 / 是几」，这里才是它们落到「正在看的那一张」的地方：
    // ?did= 没给时 detailPayload 自己退回目录第一张，所以只有在这里才知道 id 是谁。
    // liked 只有写入通道开着才有意义（关着时整块不画）；likeLoading=1 复现 C# 那条
    // 「服务端还没给答案」，界面显示「评论在读」而不是「还没有评论」—— 拿空数冒充 0 是假话。
    ...resolveWriteFlags(it.id),
    liked: session.writeOn && session.liked.has(it.id),
    likeLoading: session.writeOn ? (session.postLoading ? 1 : 0) : 0,
    ...postsPayload(it.id),
  };
}

/**
 * 把「?liked=1 / ?serverlikes=N」这两个 URL 开关落到**正在看的那一张**上。
 * 必须在 detailPayload 里调，因为只有那边知道 ?did= 没给时实际用的是哪一张
 * —— 在 URL 解析那段用 g("did") 的话，`?view=detail&liked=1`（不给 did）会对着空串置位，
 * 界面上那颗心就是灭的，而玩家看到的明明是另一张有赞的：台子自己骗自己，那条断言就白写了。
 *
 * 已经**点过**的那一张不许被 URL 顶回去（session.appliedTo 记的就是那一张）：
 * 每一次 buildState 都会重跑一遍 URL 驱动，照原样重放的话「按下去心亮了」这条
 * 在下一帧就被抹掉，verify-ui 永远拍不到点赞生效后的样子 —— 而那不界面的错，是台子的。
 */
function resolveWriteFlags(bpId) {
  const clicked = session.appliedTo === bpId;
  if (!clicked) session.liked = new Set(session.writeOn && session.likedFlag && bpId ? [bpId] : []);
  if (!clicked && session.writeOn && bpId && session.serverLikeRaw !== "") {
    const n = Math.max(0, Number(session.serverLikeRaw) || 0);
    session.serverLikes.set(bpId, n);
  }
  if (!session.writeOn) { session.liked = new Set(); session.serverLikes = new Map(); }
  return {};
}

/**
 * 套用那一块（需求 11）：字段与 ApplyService.WriteBlock 一份不多一份不少。
 * 预览台没有 ECS，所以进度是假的；但**相位机**是真的（idle→busy→done/failed、撤销、跳过数），
 * 界面那几行的出现顺序要在开机之前先排一遍。
 */
function applyPayload(bpId) {
  const a = session.apply;
  const p = pickedDistrict();
  const out = {
    phase: a.bpId === bpId || !a.bpId ? a.phase : "idle",
    bpId: a.bpId || "", detail: a.detail || "", planTotal: a.planTotal || 0, queued: a.queued || 0,
    skipped: a.skipped || 0, canUndo: !!a.canUndo, undoCount: a.undoCount || 0, anchor: p.name,
    // v0.11.0 需求 9：预览那一态。真机由 ApplyService.WriteBlock 发（State.Previewing），
    // 表现是「这一趟不算套用次数、也不给撤销按钮」—— 台子里同样按那条走（见 finishApply）。
    previewing: !!a.previewing,
  };
  if (out.phase === "done" || out.phase === "busy") {
    out.objects = a.objects || 0; out.edges = a.edges || 0; out.zones = a.zones || 0;
    out.terrain = a.terrain || 0; out.unresolved = a.unresolved || 0; out.steps = a.steps || 0;
    out.skippedSections = a.skippedSections || "";
  }
  return out;
}

/** 一次确定值的套用计划（同一个 bpId 每次拍出同一组数，截图才可比对）。 */
function fakePlan(bpId) {
  const h = parseInt(String(bpId).replace(/[^0-9a-f]/gi, "").slice(-4) || "0", 16) || 97;
  const n = (mod, add) => add + (Math.abs(h) % mod);
  return {
    planTotal: n(180, 420), objects: n(90, 120), edges: n(120, 260), zones: n(40, 60),
    terrain: n(600, 900), unresolved: n(9, 0), steps: n(60, 200),
    skipped: n(7, 0), skippedSections: "terrain,areas",
  };
}

/**
 * 个人页：草稿箱（本机目录）+ 我发布的（作者键等于本机键的那些）。
 * 0.8.0 需求 5：草稿那一栏要和工坊列表同一种卡片，所以每行都得凑齐封面/面积/是否已排投递。
 */
function profilePayload(src) {
  const mine = src.items.filter((x) => x.author === session.authorId).slice(0, 40).map((x) => cardOf(x, src));
  // v0.13.0 需求 4：个人页不再有草稿箱（它只剩首页左下角那一个入口），右栏改成「我评论的」。
  // 台子照样要能拍出那一栏：?commented=N 造 N 行（其中一行故意指向目录里没有的 bpId，拍「已不在工坊」那一态）。
  const comments = [];
  if (session.loggedIn) {
    const pool = src.items.slice(0, Math.max(1, session.commented));
    for (let i = 0; i < session.commented; i++) {
      const it = pool[i % Math.max(1, pool.length)];
      const gone = i === session.commented - 1 && session.commented > 1;
      comments.push({
        bpId: gone ? fakeBpIdSeed(90 + i) : it.id,
        body: ["Nice junction layout, the roundabout works well.", "Riverside path is lovely.",
          "Could you share the zoning? I cannot get the blocks to line up.", "This one loads fast, thanks!"][i % 4],
        agoUnit: ["now", "min", "hour", "day", "month"][i % 5], agoN: (i % 7) + 1,
        item: gone ? undefined : cardOf(it, src),
        name: gone ? "" : undefined,
      });
    }
  }
  return {
    open: true, mine, comments,
    // 需求 9：没登录时这两栏都不能用（浏览/下载/套用照旧），判据由 C# 发下来
    signedIn: session.loggedIn,
    // 0.6.0：昵称 + 工坊上那份署名的对照（真机由 ProfileService 从 profiles/<用户ID>.json 读回来）
    nick: session.nick, serverName: session.serverKnown ? session.serverName : "",
    serverKnown: session.serverKnown, nickPending: session.nickPending,
  };
}

/**
 * 草稿箱那几行：按过「保存至草稿箱」的那几张排在最前（需求 3：存完立刻在个人页看得见），
 * 然后是 ?uphase=done 那张「刚采完」的 fixture，最后 ?drafts=N 补 N 张合成草稿 ——
 * 只为把「一排两张、两栏各 50%」的版面拍到饱和。
 */
function draftRows() {
  const out = [...session.savedDrafts];
  const u = session.upload;
  if (u.phase === "done" && u.bpId && !out.some((d) => d.bpId === u.bpId)) {
    out.push({
      bpId: u.bpId, name: u.name || "Unnamed", category: session.form.cat || CAT_IDS[0], path: u.path,
      bytes: u.bytes, createdAt: new Date().toISOString().slice(0, 10), missing: u.missing,
      cover: u.cover, areaU: pickedDistrict().areaU, queued: session.upQueued ? "1" : "0",
    });
  }
  for (let i = 0; i < session.draftCount; i++) {
    const bpId = fakeBpIdSeed(i + 1);
    const du = [12480, 820, 26500, 5200, 900, 31000][i % 6];
    out.push({
      bpId, name: "Draft " + (i + 1) + " " + ["Riverside", "Old Town", "Harbour", "Campus", "Junction", "Park"][i % 6],
      category: CAT_IDS[i % CAT_IDS.length],
      path: "%USERPROFILE%/AppData/LocalLow/Colossal Order/Cities Skylines II/ModsData/BlueprintHub/drafts/" + bpId,
      bytes: 3 * 1048576 + i * 512 * 1024, createdAt: new Date(Date.now() - (i * 3 + 1) * 864e5).toISOString().slice(0, 10),
      missing: i % 4 === 1 ? 2 : 0,
      // 每三张留一张没有封面图：占位图案那一格也要在草稿箱里拍到（与工坊列表同一个组件）
      cover: i % 3 === 2 ? "" : shotUrl("cover", i),
      areaU: du, queued: i % 5 === 0 ? "1" : "0",
    });
  }
  // 需求 1：按过删除的那几张不再出现（两条来源一起过，见 session.draftGone 那条注释）。
  // 真机上这一步等价于「目录已经不在了，LocalLibrary 扫不到」。
  return session.draftGone.size ? out.filter((d) => !session.draftGone.has(d.bpId)) : out;
}

async function onCmd(raw) {
  const i = String(raw).indexOf("|");
  const kind = i < 0 ? raw : raw.slice(0, i);
  const arg = i < 0 ? "" : raw.slice(i + 1);
  if (kind === "cat") {
    if (!arg || arg === "all") session.categories = [];
    else if (CAT_IDS.includes(arg)) {
      session.categories = session.categories.includes(arg)
        ? session.categories.filter((c) => c !== arg)
        : session.categories.concat([arg]);
    }
    session.page = 1;
  }
  else if (kind === "search") { session.search = arg; session.page = 1; }
  else if (kind === "area") { session.area = arg; session.page = 1; }
  else if (kind === "sort") { session.sort = arg; session.page = 1; }
  else if (kind === "page") session.page = Number(arg) || 1;
  else if (kind === "retry") session.forceStatus = "";
  // 0.8.0 需求 4：界面上不存在「点一下 +1」这种东西了（客户端写不了公共数据面）。
  // 卡片与详情页那颗 = **下载**（搬进本机库），与 C# 的 `case "dl"` 同一条。
  else if (kind === "dl") {
    // v0.13.0: the download result must say something. `?dlfail=partial|no-meta` mirrors the two
    // failure keys `LibraryService` publishes (before this fix nothing read them at all).
    if (session.dlFail) {
      session.toast = { id: ++toastId, slug: session.dlFail === "partial" ? "DL_PARTIAL" : "DL_FAIL", kind: "warn" };
    } else {
      session.downloaded.add(arg);                   // 已经在库里也不报错：C# 那边给的是同一句 DL_DONE
      session.toast = { id: ++toastId, slug: "DL_DONE", kind: "ok" };
    }
  }
  // 需求 6：左栏最下面那颗 = 换数据源（工坊 ↔ 本机已下载），不是换一个筛选
  else if (kind === "lib") { session.lib = !session.lib; session.page = 1; }
  // v0.10.0 需求 13 / 审查 C2：详情页那颗 = **进本机库那一屏**（数据源 + 视图两条一起动，不 toggle）。
  // 与 C# 的 OpenLibrary 一一对应；还留在列表页的人点左栏那颗才是上面那条 toggle。
  else if (kind === "libgo") { session.lib = true; session.view = "list"; session.page = 1; session.detail = { open: false, loading: false, error: "", bpId: "" }; }
  // v0.12.0 需求 2：左栏第二颗「草稿箱」。与 libgo 同构：不 toggle、进那一屏、两个本机池子互斥。
  else if (kind === "draftsgo") { session.drafts = true; session.lib = false; session.view = "list"; session.page = 1; session.detail = { open: false, loading: false, error: "", bpId: "" }; }
  // v0.13.0 需求 4：两个本机池子里的**唯一**出口 = 回工坊首页（C# 的 case "backshop" → GoList）。
  // 不复用 lib/libgo：那两条是「换数据源」，在这个位置按下去会把人从草稿箱送到「已下载」去。
  else if (kind === "backshop") { session.lib = false; session.drafts = false; session.view = "list"; session.page = 1; session.detail = { open: false, loading: false, error: "", bpId: "" }; }
  // 0.5.0 需求 7：点卡片 = 进详情页。真实现里 C# 会去拉 blueprints/<作者>/<bpId>/meta.json；
  // 预览台用「一次状态刷新 = 一格」的口径模拟在飞状态（?detailbusy=1 时先显示加载态，好截图）。
  else if (kind === "detail") {
    // v0.13.0 需求 4：草稿箱那一屏的卡片点开 = 回那张表单（C# 那边也是 upform draft:<id>）。
    // 台子按「当前池子」判，与前端 `open` 属性同一条判据。
    if (session.drafts) { openUpload("draft:" + arg); return stateJSON(); }
    session.view = "detail";
    session.detail = { open: true, loading: !!session.detailBusy, error: "", bpId: arg };
    if (session.detailLoadingTicks > 0) session.detailLoadingTicks--;
    else session.detail.loading = false;
  }
  // 需求 4：已登录时点右上角那颗 = 进**模组自己的**个人页（真实现不再打平台账号页）
  else if (kind === "profile") { session.view = "profile"; }
  else if (kind === "back") {
    session.view = "list";
    session.confirm = EMPTY_CONFIRM;
    session.detail = { open: false, loading: false, error: "", bpId: "" };
    // v0.12.0：回首页 = 回**工坊**那一屏，两个本机池子（已下载 / 草稿箱）都退出来
    // —— 与 C# 的 GoList 同一口径（那边 m_Lib / m_Drafts 一起清）。
    session.lib = false;
    session.drafts = false;
  }
  // 需求 2/3：那颗按钮把人带进上传视图；带 bpId = 「编辑」那一张（草稿或我自己发的蓝图）
  else if (kind === "upform") openUpload(arg);
  // 需求 8/9：顶栏那颗按钮。预览台不能真登录（也不该真登录），点一下只把登录态翻面 ——
  // 目的是「未登录显示登录 / 已登录显示首字母头像」两态都能拍到，不是冒充平台流程。
  else if (kind === "account") { session.loggedIn = true; }
  // 需求 9：登出**必须**先摊开二次确认（退的是整个游戏的平台账号），按下「确认」才真退
  else if (kind === "logout") { session.confirm = { id: "logout", titleSlug: "LOGOUT_TITLE", bodySlug: "LOGOUT_BODY" }; }
  else if (kind === "confirmno") { session.confirm = EMPTY_CONFIRM; }
  else if (kind === "confirm") {
    if (arg !== session.confirm.id) { session.confirm = EMPTY_CONFIRM; return; }   // 对不上号（过期的一次确认）：什么都不做
    session.confirm = EMPTY_CONFIRM;
    // v0.11.0 需求 1：二次确认之后有三个池子要分别兑现（与 C# ResolveDelete 逐条同构）。
    if (String(arg).indexOf("del:") === 0) {
      const rest = String(arg).slice(4);
      const i2 = rest.indexOf(":");
      const where = i2 > 0 ? rest.slice(0, i2) : "";
      const bpId = i2 > 0 ? rest.slice(i2 + 1) : "";
      if (where === "mine") {
        // 与 C# 那条兜底一模一样：写信道没开时**一句 DEL_SENT 都不能说**。
        // 台子里 writeOn 就是「Worker 部署了没有」那一格（?write=1 才开）。
        if (!session.writeOn) { session.toast = { id: ++toastId, slug: "WRITE_FAIL", kind: "warn" }; return; }
        session.toast = { id: ++toastId, slug: "DEL_SENT", kind: "ok" };
        return;
      }
      if (where === "draft") {
        // ?drafts=N 那些是**按序号现生成**的（不是 savedDrafts 里的对象），所以只 filter 那份数组删不掉它们。
        // 台子用一份墓碑集合记「这张已经被删了」，draftRows 两条来源都过一遍它 ——
        // 真机对应的是文件真没了，个人页那一份列表下次刷新就数不到它。
        session.draftGone.add(bpId);
        session.savedDrafts = session.savedDrafts.filter((d) => d.bpId !== bpId);
        session.toast = { id: ++toastId, slug: "DEL_DONE", kind: "ok" };
        return;
      }
      if (where === "lib") {
        session.downloaded.delete(bpId);     // 是个 Set（见 session 那行），不是数组
        session.toast = { id: ++toastId, slug: "DEL_DONE", kind: "ok" };
        return;
      }
      return;
    }
    session.loggedIn = false;                          // 需求 9：退出之后回到首页
    session.view = "list";
    session.toast = { id: ++toastId, slug: "LOGOUT_DONE", kind: "ok" };
  }
  // 0.6.0：改昵称。判据与 C# 的 UploadService.SanitizeNick + CheckNick 逐条一致：
  // 去掉控制字符与 | " 反斜杠 → 两端 trim → 4..48 字 → **首字符必须是英文字母、其余只用 ASCII 白名单**
  // （需求 8：头像取首字母，非拉丁文字取不出来，界面上会变成一个空白块）。
  else if (kind === "nick") {
    const raw = String(arg);
    const trimmed = raw.trim();
    let name = raw.replace(/[\u0000-\u001f|"\\]/g, "").replace(/[^A-Za-z0-9 ._-]/g, "").trim();
    if (name.length < 4 || name.length > 48) {
      // 与 C# SaveAuthorName 同一条改判：字数够了却被洗光 = 原因在「只能用英文」，不在长度
      if (trimmed.length >= 4 && name.length < trimmed.length) session.toast = { id: ++toastId, slug: "NICK_BAD_CHAR", kind: "warn" };
      else session.toast = { id: ++toastId, slug: "NICK_BAD_LEN", kind: "warn" };
    } else if (!/^[A-Za-z][A-Za-z0-9 ._-]*$/.test(name)) session.toast = { id: ++toastId, slug: "NICK_BAD_CHAR", kind: "warn" };
    else {
      session.nick = name; session.nickPending = true; session.serverKnown = false; session.serverName = "";
      session.toast = { id: ++toastId, slug: "NICK_SAVED", kind: "ok" };
    }
  }
  // v0.10.0：C# 侧的 "nickcancel" 分支已删（前端从不发它，而它写的是 UploadService.Reset()，
  // 接上哪天就会把玩家正在填的表单整个清空）。昵称的编辑态是纯前端状态，取消只在前端收。

  // 需求 2：「重新选择区域」那一列。真机在这里扫一次存档（Rescan），台子里那份清单本来就是现成的，
  // 所以这条命令只当作「点开下拉」的回执；换块地靠 pick，面积与轮廓立刻按挑中的那块重算。
  else if (kind === "districts") { /* 见上：台子不模拟扫描耗时 */ }
  else if (kind === "pick") {
    const n = Number(arg);
    if (Number.isFinite(n)) {
      session.picked = Math.max(0, Math.min(session.districts.length - 1, n));
      const d = pickedDistrict();
      session.district = { selected: true, name: d.name, areaU: d.areaU };
      // 需求 10：换区带着默认名一起换，但**只在玩家没自己起过名字的时候**（= C# ApplyDistrictName）
      if (!session.formTouched && !session.form.editing) session.form.name = d.name;
      // 需求 15：换一块地才重画面貌图（Ensure 的语义：这块地没有图 → 画一幅）
      vizEnsure();
    }
  }

  // 需求 5 + v0.10.0 需求 12：收件 = 让 C# 弹一次 **Windows 资源管理器**（原生多选对话框）。
  // 台子弹不出操作系统的窗口，所以按 ?dialog=N 给同样的**结果**：一次交回 N 个文件，
  // 走与 C# 相同的收件契约（封面只收一张、截图按剩余额度收、超上限 full、取消/失败 SHOT_FAIL）。
  // 「对话框画不画得出来」这一条属于机器测不到、只有实机能答的那一项，已单列进计划的未验证项。
  else if (kind === "shotfiles") {
    const cover = arg === "1";
    const room = cover ? 1 : Math.max(0, UP.shotMax - session.shots.length);
    if (session.dialogFail) {
      session.shotErr = "io"; session.toast = { id: ++toastId, slug: "SHOT_FAIL", kind: "warn" };
    } else if (room === 0) {
      session.shotErr = "full"; session.toast = { id: ++toastId, slug: "SHOT_FULL", kind: "warn" };
    } else {
      const n = session.dialog > 0 ? session.dialog : (cover ? 1 : 3);
      let dropped = 0;
      for (let k = 0; k < n; k++) {
        if (cover) { session.cover = shotUrl("cover", 0); break; }        // 封面单选，多出来的没有意义
        if (session.shots.length >= UP.shotMax) { dropped++; continue; }   // 截图按剩余额度收，超出照实丢掉
        session.shots.push({ url: shotUrl("shot", session.shots.length), bytes: 180000 + session.shots.length * 42000 });
      }
      session.shotErr = dropped > 0 ? "full" : "";
      session.toast = { id: ++toastId, slug: dropped > 0 ? "SHOT_FULL" : "SHOT_OK", kind: dropped > 0 ? "warn" : "ok" };
    }
  }
  // 0.9.0 需求 10 → v0.11.0 需求 6：「换一幅」= 换个方位再拍一张（台子里换成换种子）；
  // 「用左边那张」= 封面直接用左边那个地址。manual 那一态的两颗按钮在下面另两条。
  else if (kind === "vizregen") { session.vizSeed = (session.vizSeed % 4) + 1; session.vizState = "ready"; session.vizFor = session.picked; }
  else if (kind === "shotmanual") {
    // 「用这一张」：手动态收成一张 ready 的图（真机是 CaptureManual 拍当前画面 + 镜头交还）。
    session.vizState = "ready"; session.vizFor = session.picked;
    session.toast = { id: ++toastId, slug: "SHOT_OK", kind: "ok" };
  } else if (kind === "shotdrop") {
    // 「放弃」：不拍了。真机这边把镜头还原给玩家并回到自动路径，台子里就退回 wait。
    session.vizState = "wait"; session.vizFor = -1;
  } else if (kind === "coverviz") {
    const v = vizPayload();
    if (v.state === "ready" && v.url) { session.cover = v.url; session.shotErr = ""; session.toast = { id: ++toastId, slug: "SHOT_OK", kind: "ok" }; }
    else session.shotErr = "io";
  }
  else if (kind === "shotdel") {
    const n = Number(arg);
    if (n < 0) session.cover = "";
    else if (n < session.shots.length) session.shots.splice(n, 1);
  }
  else if (kind === "shotmove") {
    const [a, b] = String(arg).split(":").map(Number);
    if (Number.isFinite(a) && Number.isFinite(b) && a >= 0 && b >= 0 && a < session.shots.length && b < session.shots.length) {
      const t = session.shots[a]; session.shots[a] = session.shots[b]; session.shots[b] = t;
    }
  }

  // ---- v0.11.0 需求 1：右下角那颗垃圾桶 ----
  // 与 C# 的 AskDelete 逐条同形：三种池子三句确认文案（删的是本机文件 / 从工坊下架 / 只删本机副本），
  // 按下**不直接删**，先摊开二次确认；确认文案的 slug 就是那三条之一。
  else if (kind === "del") {
    const i2 = String(arg).indexOf(":");
    const where = i2 > 0 ? arg.slice(0, i2) : "";
    const bpId = i2 > 0 ? arg.slice(i2 + 1) : "";
    const body = where === "draft" ? "DEL_DRAFT_BODY" : where === "mine" ? "DEL_MINE_BODY"
      : where === "lib" ? "DEL_LIB_BODY" : "";
    if (body) session.confirm = { id: "del:" + where + ":" + bpId, titleSlug: "DEL_TITLE", bodySlug: body };
  }

  // ---- v0.11.0 需求 2/3：写入通道。台子里台子**就是那个假服务端** ----
  // 所以这一组允许直接改数字 —— 改的是「服务端那份答案」，客户端那份永远不自加
  // （真机上 ToggleLike 只是把请求投进队列，数字要等 Worker 回执；台子把这一趟压成一次同步）。
  else if (kind === "like" || kind === "unlike") {
    if (session.writeOn) {                              // 关着的时候界面上根本没有这两颗，真机同样拒
      const want = kind === "like";
      const has = session.liked.has(arg);
      const base = session.serverLikes.has(arg) ? session.serverLikes.get(arg) : demoLikes(arg);
      if (want && has) session.toast = { id: ++toastId, slug: "LIKE_DUP", kind: "ok" };      // Worker：重复点赞 = ok:true + LIKE_DUP（语气是「没事」，不是错误）
      else if (!want && !has) session.toast = { id: ++toastId, slug: "UNLIKE_NOTYET", kind: "warn" };
      else {
        if (want) { session.liked.add(arg); session.serverLikes.set(arg, base + 1); }
        else { session.liked.delete(arg); session.serverLikes.set(arg, Math.max(0, base - 1)); }
        session.appliedTo = arg;                        // 告诉 resolveWriteFlags：这一张的答案由点击决定，别再按 URL 重放
        session.toast = { id: ++toastId, slug: want ? "LIKE_OK" : "UNLIKE_OK", kind: "ok" };
      }
    }
  }
  // post 的 arg 形状与 C# 一模一样："op:bpId:postId:body"（body 里可以有冒号，split 限 4 段）。
  else if (kind === "post") {
    const parts = String(arg).split(":");
    const op = parts[0] || "";
    const bpId = parts[1] || "";
    const targetId = parts[2] || "";
    const body = parts.slice(3).join(":") || "";
    const list = ensureThreads(bpId);
    if (op === "add" || op === "reply") {
      const t = PostKitClean(body);
      if (!t) session.toast = { id: ++toastId, slug: "POST_EMPTY", kind: "warn" };
      else {
        const now = new Date().toISOString().replace(/\.\d+Z$/, "Z");
        const one = {
          id: "me" + (++threadSeq), parentId: op === "reply" ? targetId : "", author: session.nick,
          authorId: session.authorId, mine: true, body: t, deleted: false, likes: 0, likedByMe: false,
          agoUnit: "now", agoN: 0, createdAt: now, replies: op === "reply" ? undefined : [],
        };
        if (op === "reply") {
          const parent = list.find((x) => x.id === targetId);
          if (parent) parent.replies.push(one); else list.push(one);   // 找不到父亲 = 当顶层（与 PostKit.Arrange 同口径）
        } else list.unshift(one);                                      // 新评论排最前：排序是 Arrange 的活，台子按「刚发的先看见」摆
        session.toast = { id: ++toastId, slug: op === "reply" ? "REPLY_OK" : "POST_OK", kind: "ok" };
      }
    } else if (op === "like") {
      const want = body === "1";                        // 前端把「现在是不是已赞」当第四个字段发过来
      for (const x of list) {
        const hit = x.id === targetId ? x : (x.replies || []).find((r) => r.id === targetId);
        if (hit) {
          if (hit.likedByMe === want) break;            // 状态没变 = 什么都不做（服务端也会回同样的数）
          hit.likedByMe = want; hit.likes = Math.max(0, (hit.likes || 0) + (want ? 1 : -1));
          session.toast = { id: ++toastId, slug: want ? "LIKE_OK" : "UNLIKE_OK", kind: "ok" };
          break;
        }
      }
    } else if (op === "del") {
      for (const x of list) {
        const hit = x.id === targetId ? x : (x.replies || []).find((r) => r.id === targetId);
        if (hit) { hit.deleted = true; hit.body = ""; session.toast = { id: ++toastId, slug: "POST_DEL_OK", kind: "ok" }; break; }
      }
    }
  }

  // ---- v0.11.0 需求 9：预览 / 测试一下 ----
  // 与 C# 的 RequestPreview / ExitPreview 同形：落一份**临时**草稿 → 关面板 → 套用那套东西「在飞」；
  // previewexit（真机由右键 / ESC 触发）→ 删掉那份临时草稿、面板回来。
  else if (kind === "preview") {
    if (session.view === "upload") {                   // 与 C# RequestPreview 同一条前置判据：只有站在那一屏才可能预览
      const bpId = "preview-tmp-" + (session.previewSeq = (session.previewSeq || 0) + 1);
      session.previewDraft = bpId;
      session.savedDrafts.unshift({
        bpId, name: session.form.name || "Preview", category: session.form.cat || CAT_IDS[0],
        path: "ModsData/BlueprintHub/drafts/" + bpId, bytes: 1240000, createdAt: new Date().toISOString().slice(0, 10),
        missing: 0, cover: session.cover, areaU: pickedDistrict().areaU, queued: "0",
      });
      session.apply = { phase: "busy", bpId, detail: "", planTotal: 420, queued: 420, previewing: true, canUndo: false, undoCount: 0 };
      session.closed = true;                              // = C# 那句 SetVisible(false)
    }
  } else if (kind === "previewexit") {
    if (session.previewDraft) {
      session.savedDrafts = session.savedDrafts.filter((d) => d.bpId !== session.previewDraft);
      session.previewDraft = "";
    }
    session.apply = { phase: "idle", bpId: "", detail: "", planTotal: 0, queued: 0, previewing: false, canUndo: false, undoCount: 0 };
    session.closed = false;
    session.toast = { id: ++toastId, slug: "PREVIEW_EXIT", kind: "ok" };
  }
  // v0.10.0 需求 12：0.9.0 的 "shots"（打开面板内列表 = 扫一次截图目录）与 "shotpick"（点一行收成图）
  // 两条命令整条退场 —— 收件改走资源管理器（上面那条 "shotfiles"），台子里也就不再需要那四行假文件名。

  // 需求 11：套用 / 撤销。这里没有 ECS，投喂是假的，但**相位机**按 ApplyService 的次序走：
  // idle → busy（进度一格一格）→ done（带撤销数）；没选中区 = 直接被 no-anchor 挡下。
  else if (kind === "apply") runApply(arg);
  else if (kind === "applyundo") {
    if (!session.apply.canUndo) session.toast = { id: ++toastId, slug: "APPLY_UNDO_NONE", kind: "warn" };
    else { session.apply.canUndo = false; session.apply.phase = "idle"; session.apply.undoCount = 0; }
  }
  // 需求 3/5：那张表单的三条出口 —— form（只把值存回后端）/ draft（保存至草稿箱）/ publish（上传工坊）
  else if (kind === "submit") submitForm(arg);

  else if (kind === "hookok") session.hook = arg !== "0";
  // 需求 1：那颗按钮并进「删除」那一排了没有。C# 收到 1 就不再送我们那条独立 section（免得出现两颗）
  else if (kind === "actok") session.actionRow = arg === "1";
  // 0.9.0 需求 4：关 / 开面板在预览台里也要真的生效 —— 以前这两条是 no-op，
  // 于是「重开还是不是那一屏、表单里打的字还在不在」根本没法用 verify-ui 钉住。
  // session.closed → buildState 的 visible:!closed，与 C# 的 SetVisible 同一条语义。
  else if (kind === "close") { session.closed = true; console.log("  （预览台：面板已关，左上角入口方块回来了）"); }
  else if (kind === "open") { session.closed = false; console.log("  （预览台：面板已开）"); }
  else if (kind === "toggle") { session.closed = !session.closed; console.log("  （预览台：面板切换 → " + (session.closed ? "关" : "开") + "）"); }
  else if (kind) console.warn("  ⚠ 预览台不认识的命令：" + kind + " —— C# 的 OnCmd 里有没有这一条？");
  return stateJSON();
}
let toastId = 0;
const EMPTY_CONFIRM = { id: "", titleSlug: "", bodySlug: "" };

/** 收件那张图在预览台里的地址：宿主名与 LocalLibrary.CoverHost 一致，服务端对每个名字给一张确定的图。 */
const shotUrl = (kind, i) => `coui://blueprinthubcovers/dev-${kind}-${i}.svg`;

/**
 * 打开上传视图（= C# 的 OpenUpload，**连 arg 的形状一起对齐**）。
 * v0.11.0 需求 7：那条命令的 arg 从「裸 bpId」变成带前缀的三种写法，与 C# 逐字符一致：
 *   "" / 裸 id        = 新建一张（类型跟着左栏当前那一类走）
 *   "draft:<id>"      = 草稿箱那张点进来（详情页/个人页两条路都发这个形状）
 *   "edit:<id>"       = 工坊上我自己发的那张（带原来的名字/类型/简介回填）
 * 需求 2：这里**不**再要求「先选中一个区」—— 表单里那块「重新选择区域」就是不用回区面板也能挑地方的入口。
 */
function openUpload(raw) {
  session.view = "upload";
  session.shotErr = "";
  // 需求 8：任何一次「进表单」= C# 那边 OpenNew/OpenForEdit 都先跑 Reset ⇒ JustPublished 归假。
  // 「再传一张」那颗发的正是 cmd("upform","")，所以按下去之后按钮自己消失（玩家已经在新的一张上了）。
  session.justPublished = false;
  let bpId = String(raw || "");
  if (bpId.indexOf("draft:") === 0) bpId = bpId.slice(6);
  else if (bpId.indexOf("edit:") === 0) bpId = bpId.slice(5);
  const d = draftById(bpId);
  if (d) {
    // 草稿箱那张点进来的「编辑」：带着原来的名字/类型/简介回表单（需求 5）
    session.form = { editing: true, bpId: d.bpId, name: d.name, cat: d.category, desc: d.desc || "", created: d.createdAt, pending: "" };
    // 需求 10：编辑已有蓝图 = 名字已经被人起过了 → 之后换区都不许覆盖它
    session.formTouched = true;
    // 截图**不**回填（与 C# 同一口径：草稿里的图片文件与本机临时目录不同源，宁可让玩家重选）
    session.cover = ""; session.shots = [];
    vizEnsure();
    return;
  }
  session.form = {
    editing: !!bpId, bpId: bpId || "", name: session.district.name,
    cat: (session.categories[0] || CAT_IDS[0]), desc: "", created: "",
    pending: bpId || "",        // 工坊上那一张：字段由 uploadViewPayload 从目录里那条抄回来（= C# PrepareEdit）
  };
  // 需求 10：新建那张表单的名字跟着区名走，touched 归零（= C# OpenNew → Reset 里那句 FormNameTouched = false）；
  // 从详情页「编辑」带 bpId 进来的那一张，名字过一会儿会被 uploadViewPayload 从目录抄回来，那就算被起过了。
  session.formTouched = false;
  session.cover = ""; session.shots = [];
  // 需求 15：重开这张表单**不**重画面貌图 —— 手上已经有一张属于这块地的图就沿用（= C# DistrictViz.Ensure）
  vizEnsure();
}

/**
 * 面貌图的按需重画（v0.10.0 需求 15，等价于 C# 的 DistrictViz.Ensure）。
 * 台子里没有采集，所以「重画」表现为换一颗种子；判据与那边逐条对齐：
 * 画完的（ready）+ 同一块地 + 图还在 = 什么都不做；缺任何一条就换种子重出一幅。
 * 真机那条「同一块地不许重跑 DistrictCapture.Run」由 t3 的 VizGate 断言钉，这里只钉界面表现。
 */
function vizEnsure() {
  if (session.vizState === "ready" && session.vizFor === session.picked) return;
  session.vizSeed = (session.vizSeed % 4) + 1;
  session.vizState = "ready";
  session.vizFor = session.picked;
}
/** 台子里的「草稿」只活在内存里：个人页那张卡点的「编辑」要能带着原来的字段回表单（需求 5）。 */
function draftById(bpId) {
  if (!bpId) return null;
  // 查的是**画出来的那一份**（按过保存的 + ?drafts=N 合成的），不是只查 savedDrafts ——
  // 只查后者的话，拍版面时那些卡点点不动，看起来像前端的 bug
  return draftRows().find((d) => d.bpId === bpId) || null;
}

/**
 * 那张表单的三条出口（= C# 的 SubmitForm）。判据与那边一一对应：
 *  · `form` 只把值存回后端（换类型、输入框失焦都走这条），不产出草稿；
 *  · 没登录**只挡「上传工坊」**，保存草稿照样能存（需求 9）；
 *  · 存完草稿把人带到个人页（需求 3：看得见摸得着的下一步）；
 *  · **传成功留在这一屏**并换一张全新表单，最右边多一颗「再传一张」（需求 8，v0.11.0 改的）。
 */
function submitForm(raw) {
  const seg = String(raw || "").split("|");
  const mode = seg[0] || "";
  const name = String(seg[1] || "").replace(/\|/g, "").trim();
  const cat = seg[2] || session.form.cat || CAT_IDS[0];
  const desc = seg.slice(3).join("|");
  // 需求 10：与 C# 的 SubmitForm 同一条判据 —— 只有**交回来的名字与存的那份不一样**才算「玩家动过手」。
  // 「收到 form 就置真」是错的：区名回填之后输入框失焦、换类型都会把同一个值再发一遍。
  if (mode === "form") {
    if (name !== String(session.form.name || "")) session.formTouched = true;
    session.form = { ...session.form, name, cat, desc };
    // 需求 8：玩家在这一屏动了手 → 那一排回到正常四颗（= C# 那边同一句 JustPublished = false）
    session.justPublished = false;
    return;
  }
  if (mode === "publish" && !session.loggedIn) {
    session.toast = { id: ++toastId, slug: "NEED_LOGIN_UPLOAD", kind: "warn" };
    return;
  }
  if (mode !== "draft" && mode !== "publish") { session.toast = { id: ++toastId, slug: "DUPLOAD_FAIL", kind: "warn" }; return; }
  const d = pickedDistrict();
  const bpId = session.form.editing && session.form.bpId ? session.form.bpId : fakeBpId();
  session.savedDrafts = session.savedDrafts.filter((x) => x.bpId !== bpId);
  session.savedDrafts.unshift({
    bpId, name: name || d.name, category: cat, desc,
    path: "%USERPROFILE%/AppData/LocalLow/Colossal Order/Cities Skylines II/ModsData/BlueprintHub/drafts/" + bpId,
    bytes: 6 * 1048576 + 154321, createdAt: new Date().toISOString().slice(0, 10),
    missing: session.upMissing ? 3 : 0, cover: shotUrl("cover", 0), areaU: d.areaU,
    queued: mode === "publish" ? "1" : "0",
  });
  // v0.13.0 需求 10：真的传到写入服务时（writeOn），首页目录要能立刻看到它 ——
  // 台子把上传成功的那一张直接并进演示目录（真实现是 C# 强制重拉一次目录）。
  if (mode === "publish" && session.writeOn) {
    const d2 = pickedDistrict();
    // v0.13.0 需求 10：真机上 C# 还会把排序切成「最近更新」（见桥层那段注释）——
    // 不切的话新传的这张 hotWeekly=0，在默认的「最热门」里会被挤到最后一页。
    session.sort = "uploadTime";
    session.myUploads = (session.myUploads || []).concat([{
      id: bpId, name: name || d2.name, author: session.authorId, authorName: session.nick,
      categories: String(cat || "").split(",").filter(Boolean), areaClass: areaClassOf(d2.areaU * U_M2),
      areaM2: d2.areaU * U_M2, downloads: 0, hotTotal: 0, hotWeekly: 0,
      createdAt: new Date().toISOString(), updatedAt: new Date().toISOString(),
      desc: desc || "", assetCount: 0, cover: "", source: "worker",
    }]);
  }
  session.upload = { ...IDLE_UPLOAD, phase: "done", bpId, name, bytes: 6 * 1048576 + 154321, missing: session.upMissing ? 3 : 0 };
  session.cover = ""; session.shots = []; session.shotErr = "";
  session.formTouched = false;      // 与 C# 同一句：Reset() 之后下一张表单重新跟着区名（需求 10）
  session.toast = { id: ++toastId, slug: mode === "publish" ? "SUBMIT_OK" : "SAVE_DRAFT_OK", kind: "ok" };
  if (mode === "draft") {
    session.form = { editing: false, bpId: "", name: "", cat: "", desc: "", created: "" };
    session.justPublished = false;
    // v0.13.0 需求 4：草稿箱从个人页搬到首页左下角 —— 存完就**进草稿箱那一屏**（C# 的 OpenDrafts）。
    session.drafts = true;
    session.lib = false;
    session.view = "list";
    session.page = 1;
    return;
  }
  // v0.11.0 需求 8：传成功之后**留在这一屏**，而且这里是一张全新表单
  // （= C# SubmitForm 的 publish 成功那支：OpenNew(NextCategory) → JustPublished = true → 落点归当前选中的区
  //    → 默认名跟着区名 → Ensure 判要不要重拍。以前台子写的是「回首页」，
  //    于是那颗「再传一张」在预览台里永远拍不到 —— 断言写不出来，问题也就看不见）。
  // 新 bpId 也得在这发（= C# OpenNew 里那句 BlueprintId.New）：真机靠它给这一张的截图/副本文件落名字，
  // 台子不发的话下一张的 bpId 就是空串，跟真机对不上。
  session.form = { editing: false, bpId: fakeBpId(), name: session.district.name, cat: (session.categories[0] || CAT_IDS[0]), desc: "", created: "" };
  session.justPublished = true;
  session.view = "upload";
  vizEnsure();
}

/**
 * 套用（需求 11）的假投喂：相位机与 C# 同序 ——
 * 没选中区 → 直接 failed/no-anchor；没下载 → failed/not-downloaded；否则 busy（进度推进）→ done。
 * 成功后**本机计数 +1**（需求 4 那条加法里属于这台机器的那一半），这才叫「套过一次」。
 */
function runApply(bpId) {
  if (!bpId) return;
  if (!session.district.selected) {
    session.apply = { ...IDLE_APPLY, phase: "failed", bpId, detail: "no-anchor" };
    return;
  }
  if (!session.downloaded.has(bpId)) {
    session.apply = { ...IDLE_APPLY, phase: "failed", bpId, detail: "not-downloaded" };
    return;
  }
  const plan = fakePlan(bpId);
  session.apply = {
    ...IDLE_APPLY, ...plan, phase: "busy", bpId, ticks: 0, queued: 0,
    anchor: pickedDistrict().name,
  };
}

/**
 * 采集与套用都不在这里真跑，所以推进方式跟真机一样按「出一次状态 = 走一格」：
 * 不用 setTimeout —— headless 的 --virtual-time-budget 会把客户端时钟压掉，服务端定时器和客户端轮询
 * 不在同一个时钟上，busy→done 那一跳永远拍不到。?apply= 钉住的态不参与推进（pinned）。
 */
function advanceApply() {
  const a = session.apply;
  if (a.phase !== "busy" || a.pinned) return;
  a.ticks = (a.ticks || 0) + 1;
  if (a.ticks < 2) { a.queued = Math.round((a.planTotal || 0) / 2); return; }
  a.phase = "done";
  a.queued = a.planTotal;
  // v0.11.0 需求 9：预览那一趟**不给撤销按钮**（C# 的 Finish 里 preview → CanUndo=false）——
  // 那一份东西退出预览时整批删掉，留一颗「撤销这次套用」只会让人以为撤销的是自己城市里的东西。
  a.canUndo = !a.previewing;
  a.undoCount = a.canUndo ? (a.objects || 0) + (a.edges || 0) : 0;
  // 需求 4：只有**真套用成功**这一次才给本机计数加一（C# 是 ApplyService → CatalogService.RecordApply）。
  // 预览不算：玩家只是想看看效果，那张蓝图一次都没真的「被套用」。
  if (!a.previewing) session.applies.set(a.bpId, (session.applies.get(a.bpId) || 0) + 1);
}

/** ?apply=busy|done|failed|undo：把套用那一块钉成某一态（字段仍是 ApplyService 那一份形状）。 */
function seedApply(phase, bpId, failKey) {
  const id = bpId || "";
  if (!phase || phase === "idle") { session.apply = { ...IDLE_APPLY }; return; }
  if (phase === "failed") {
    session.apply = { ...IDLE_APPLY, phase: "failed", bpId: id, detail: failKey || "no-anchor" };
    return;
  }
  const plan = fakePlan(id || "seed");
  if (phase === "busy") {
    session.apply = {
      ...IDLE_APPLY, ...plan, pinned: true, phase: "busy", bpId: id,
      queued: Math.round(plan.planTotal / 2), anchor: pickedDistrict().name,
    };
    return;
  }
  // done / undo：done 给全套计数；undo 是「套过但撤销按钮还亮着」之后又被点掉的那一态
  const done = {
    ...IDLE_APPLY, ...plan, pinned: true, phase: "done", bpId: id, queued: plan.planTotal,
    skipped: plan.skipped, canUndo: phase !== "undo", undoCount: phase === "undo" ? 0 : plan.objects + plan.edges,
    anchor: pickedDistrict().name,
  };
  session.apply = done;
  // 钉成 done 就等于「这台机器套过它」：计数**写绝对值**而不是 +1 ——
  // 同一个 URL 反复刷新（shot.mjs 就是这么拍的）必须拍出同一张图，累加会让卡片上的数字每次都不一样。
  if (phase !== "undo") session.applies.set(id, 1);
}

/** 逗号分隔的一串（?dl=a,b&applied=a:2） */
const csv = (s) => String(s || "").split(",").map((x) => x.trim()).filter(Boolean);


/**
 * 与 C# 的 getter 同一件事：值没变就还回**同一个字符串**（那边靠 ReferenceStringComparer 省掉比对）。
 * 预览台拿它做同样的缓存，否则 seq 每 400ms 变一次 → 一直在重绘 → 截图永远拍糊。
 */
let lastState = { fp: "", json: "" };
async function stateJSON() {
  const s = await buildState();
  const { seq, ...rest } = s;
  const fp = JSON.stringify(rest);
  if (fp === lastState.fp) return lastState.json;
  lastState = { fp, json: JSON.stringify(s) };
  return lastState.json;
}

// 桥层已经**没有** upload 这个字段了（0.8.0 需求 2：采集状态不再是贴在按钮上的常驻文字）。
// 这里留一份只为 ?uphase=done 造「刚生成完的那张草稿」，以及给上传视图那两个数字（bytes/missing）供数。
const IDLE_UPLOAD = { phase: "idle", detail: "", path: "", bpId: "", name: "", cover: "", missing: 0, bytes: 0 };
// 套用那一块：字段 = ApplyService.WriteBlock 发出去的那一份（ticks 是台子自己推进用的，不发出去）
const IDLE_APPLY = { phase: "idle", bpId: "", detail: "", planTotal: 0, queued: 0, skipped: 0, canUndo: false, undoCount: 0, anchor: "" };

// bpId 形状与 Bpc/BlueprintId.cs 一致：b + 36 位 GUID + '-' + 16 位作者键（预览台造假也照这个形状造）
const hex = (n) => Array.from({ length: n }, () => "0123456789abcdef"[Math.floor(Math.random() * 16)]).join("");
const fakeBpId = () => "b" + [8, 4, 4, 4, 12].map((n) => hex(n)).join("-") + "-" + hex(16);
/** 确定版的假 bpId：同一个 seed 永远同一个串 —— 截图要能逐张对比，随机 id 每次拍出的都不是同一张卡 */
const hexSeed = (n, seed) => Array.from({ length: n }, (_, i) => "0123456789abcdef"[(seed * 31 + i * 17 + 7) % 16]).join("");
const fakeBpIdSeed = (seed) => "b" + [8, 4, 4, 4, 12].map((n, j) => hexSeed(n, seed * 5 + j + 1)).join("-") + "-" + hexSeed(16, seed + 3);

/** ?uphase=busy|done|failed —— 直接**钉**在某一态，专供截图与断言。 */
function seedUpload(phase) {
  if (!phase || phase === "idle") return { ...IDLE_UPLOAD };
  const bpId = fakeBpIdSeed(7);
  const base = { ...IDLE_UPLOAD, phase, name: session.district.name, bpId };
  if (phase === "busy") return base;
  if (phase === "failed") return { ...base, bpId: "", phase: "failed", detail: "too-big:objects:4213:4000" };
  return {
    ...base, missing: session.upMissing ? 3 : 0, bytes: 6 * 1048576 + 154321,
    path: "%USERPROFILE%/AppData/LocalLow/Colossal Order/Cities Skylines II/ModsData/BlueprintHub/drafts/" + bpId,
    cover: shotUrl("cover", 0),
  };
}

/** ?act= 动作串：click:<css> / clickN:<css>=<序号> / text:<css>=<值> / wait:<毫秒>，分号隔开 */
function parseActs(raw) {
  const out = [];
  for (const seg of String(raw || "").split(";")) {
    const i = seg.indexOf(":");
    if (i < 0) continue;
    const op = seg.slice(0, i).trim().toLowerCase();
    const rest = seg.slice(i + 1);
    if (op === "wait") { const ms = Number(rest); if (Number.isFinite(ms)) out.push({ op, ms }); }
    else if (op === "click") { if (rest) out.push({ op, sel: rest }); }
    // clickN:<选择器>=<序号>：同一种元素有多个时必须能指到第 n 个（两个下拉就是这种情况）
    else if (op === "clickn") {
      const eq = rest.lastIndexOf("=");
      if (eq > 0) {
        const n = Number(rest.slice(eq + 1));
        if (Number.isFinite(n)) out.push({ op: "clickN", sel: rest.slice(0, eq), n });
      }
    }
    else if (op === "text") {
      const eq = rest.indexOf("=");
      if (eq > 0) out.push({ op, sel: rest.slice(0, eq), val: rest.slice(eq + 1) });
    }
    // blur:<css> —— 需求 10 那条「玩家改过名字」的判据挂在输入框的**失焦**上（onBlur 才把值交回 C#），
    // 所以台子里必须能模拟「点了一下别处」这个动作，不然那条判据在预览台里永远走不到。
    else if (op === "blur") { if (rest) out.push({ op, sel: rest }); }
    // v0.10.0 需求 8：geom:<选择器> = 量这个容器**第一行**排了几个子元素、右边还剩多少空白。
    // 为什么要它：布局这一类问题原先只能靠人眼看 shot.mjs 那几十张图（DOM 断言看不见几何）。
    // 「一排 4 张、右边不留成片空白」这条恰好是数出来的 —— 数得出来才钉得住，下次改尺寸不会悄悄退回 3 列。
    else if (op === "geom") { if (rest) out.push({ op, sel: rest }); }
    // v0.11.0 需求 3：fit:<选择器> = 量这个容器**自己有没有超出**（scrollHeight − clientHeight，负数归 0）。
    // 作者对详情页的原话是「整个界面不允许出现滚动条」—— 那是几何判据，DOM 里数不出来：
    // 只要有一个子项超出，scrollHeight 就大于 clientHeight，而画面上多出来的部分被裁掉、断言看不见。
    else if (op === "fit") { if (rest) out.push({ op, sel: rest }); }
  }
  return out;
}

/** 生成「页面自己把这套动作跑一遍」的脚本；没给 act 就是空串（页面行为和以前完全一致）。 */
function actScript(raw) {
  const list = parseActs(raw);
  if (!list.length) return "";
  // React 18 的 createRoot().render() 是异步提交的，脚本跑到底时 DOM 还是空的 —— 先等一下再点
  if (list[0].op !== "wait" || list[0].ms < 150) list.unshift({ op: "wait", ms: 150 });
  return `
(async function runActs() {
  const acts = ${JSON.stringify(list)};
  // 量出来的那几行写进一个屏幕外的容器：DOM 断言（tools/verify-ui.mjs）读的就是这份文本。
  // 两个量法（geom / fit）共用这一个出口。
  // 换行分隔符在这里必须写成「反斜杠 + n」的双反斜杠形式：整段是被外面那个模板字符串拼出来的，
  // 单反斜杠会在 Node 侧就变成真换行塞进浏览器那端的字符串字面量里 —— 语法当场错，
  // 表现是**所有带 ?act= 的用例一起红**（42 条那种整齐法，别误会是界面坏了）。
  // 同理：这段里连注释都别写反斜杠序列，注释也会被拼进浏览器那一侧。
  const geomLine = (fn) => {
    let out = document.getElementById("bph-geom");
    if (!out) { out = document.createElement("div"); out.id = "bph-geom"; out.style.cssText = "position:absolute;left:-9999rem;top:0"; document.body.appendChild(out); }
    fn(out);
  };
  for (const a of acts) {
    if (a.op === "wait") { await new Promise((r) => setTimeout(r, a.ms)); continue; }
    const el = document.querySelector(a.sel);
    if (!el) { console.warn("[preview] act 找不到元素: " + a.sel); continue; }
    if (a.op === "click") { el.click(); }
    else if (a.op === "clickN") {
      const all = document.querySelectorAll(a.sel);
      const target = all[a.n];
      if (!target) { console.warn("[preview] act 第 " + a.n + " 个不存在: " + a.sel + "（只有 " + all.length + " 个）"); continue; }
      target.click();
    }
    else if (a.op === "text") {
      // React 受控输入必须走原生 setter，直接赋 .value 它收不到（这一条在真浏览器里也一样）
      const proto = el.tagName === "TEXTAREA" ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
      const setter = Object.getOwnPropertyDescriptor(proto, "value").set;
      try { el.focus({ preventScroll: true }); } catch (e) { try { el.focus(); } catch (e2) { } }
      setter.call(el, a.val);
      el.dispatchEvent(new Event("input", { bubbles: true }));
      el.dispatchEvent(new Event("change", { bubbles: true }));
    }
    // blur:<css> —— 真焦点在失焦时 React 收到的是 focusout，所以这里必须真的 el.blur()（有焦点才有效果，
    // 上面的 text 已经把焦点给过它了）；派发一次 focusout 是兜底：拿不到焦点的控件也能把 onBlur 走一遍。
    else if (a.op === "blur") {
      try { el.blur(); } catch (e) { }
      try { el.dispatchEvent(new FocusEvent("focusout", { bubbles: true })); } catch (e) { }
    }
    else if (a.op === "geom") {
      // 第一行排了几个、右边还剩多少：按子元素的 top 分行（同一个 round 值算同一行），
      // 再拿第一行最右边那个的 right 与容器 right 比 —— 剩得多就是「右边空一截」，数得出来才拦得住回归。
      const box = el.getBoundingClientRect();
      const kids = Array.prototype.slice.call(el.children).filter((k) => k.getBoundingClientRect().width > 0);
      const rows = {};
      kids.forEach((k) => {
        const r = k.getBoundingClientRect();
        const key = Math.round(r.top);
        if (!rows[key]) rows[key] = [];
        rows[key].push(r);
      });
      const keys = Object.keys(rows).map(Number).sort((x, y) => x - y);
      const first = keys.length ? rows[keys[0]] : [];
      const right = first.length ? Math.max.apply(null, first.map((r) => r.right)) : box.left;
      const line = "GEOM[" + a.sel + "] rows=" + keys.length + " perRow=" + first.length
        + " leftover=" + Math.round(box.right - right) + " width=" + Math.round(box.width);
      geomLine(out => out.textContent += line + "\\n");
    }
    else if (a.op === "fit") {
      // v0.11.0 需求 3「整个界面不允许出现滚动条」的几何判据：
      // scrollHeight − clientHeight = 这个容器**装不下多少**。等于 0 才是真的装得下。
      // 为什么不能用 DOM 断言代替：这一屏 overflow:hidden，超出的部分直接裁掉，
      // 「看不见」在 HTML 里和「正好放下」一模一样 —— 只有量出来才分得开这两种。
      const over = Math.round(el.scrollHeight - el.clientHeight);
      const cw = Math.round(el.clientWidth), ch = Math.round(el.clientHeight);
      geomLine((o) => { o.textContent += "FIT[" + a.sel + "] over=" + over + " h=" + ch + " w=" + cw + "\\n"; });
    }
    await new Promise((r) => setTimeout(r, 60));
  }
  console.log("[preview] acts done: " + acts.length);
})();`;
}

const PAGE = (state, locale, native, neighbors, dpanel, acts) => {
  // 下面 :root 那批变量、以及 .info-menu-layout / .ke4 / .be5 三条规则，都是 0.3.1 从游戏
  // index.css 里逐字抄来的。抄来的意义：预览台排得对，游戏里才是真的排得对 ——
  // 尤其 >*{margin:0 6rem 6rem 0} 这条，它就是「左上角这一排本来自动排、模组不该自己算 left」的证据本体。
  return `<!doctype html><html><head><meta charset="utf-8"><title>BlueprintHub 预览台</title>
<style>
${panelCss()}
html{font-size:1px}body{margin:0;height:100vh;overflow:hidden;
  background:url('/files/preview-bg.svg') center/cover no-repeat,#0b1118;
  font:14px "Microsoft YaHei","Noto Sans CJK SC",sans-serif;color:#dfe8f0}
:root{--accentColorNormal:#4bc3f1;--accentColorNormal-hover:#7ad3f5;--accentColorNormal-pressed:#c1eafa;
  --accentColorLight:#9ee2fc;--accentColorDark:#1e83aa;--selectedColor:#1e83aa;
  --normalTextColor:#F0FBFF;--positiveColor:#8bdb46;--warningColor:#ffa42d;--negativeColor:#e95f4a;
  --floatingToggleSize:40rem;--floatingToggleBorderRadius:6rem;--gap2:2px;--stroke1:1px;--stroke2:2px;
  --screenPadding:10rem;--panelRadius:4rem}
.info-menu-layout{pointer-events:auto;position:absolute;top:10rem;left:10rem;display:flex}
.info-menu-layout>*{margin:0 6rem 6rem 0}
.ke4{display:flex;justify-content:center;align-items:center;width:var(--floatingToggleSize);height:var(--floatingToggleSize);
  padding-top:var(--gap2);padding-right:var(--gap2);padding-bottom:var(--gap2);padding-left:var(--gap2);
  background-color:var(--accentColorNormal);border-top-left-radius:var(--floatingToggleBorderRadius);
  border-top-right-radius:var(--floatingToggleBorderRadius);border-bottom-left-radius:var(--floatingToggleBorderRadius);
  border-bottom-right-radius:var(--floatingToggleBorderRadius)}
.ke4:hover{background-color:var(--accentColorNormal-hover)}
.ke4:active{background-color:var(--accentColorNormal-pressed)}
.be5{width:100%;height:100%;--iconColor:rgb(250,250,250)}
#game{position:fixed;inset:0}
/* 左上角容器：与游戏同一个形状，按顺序排「邻居模组 → 我们」，间距由 >* 的 margin 给 */
#topleft{position:absolute;top:10rem;left:10rem;display:flex;pointer-events:auto;z-index:5}
#topleft>*{margin:0 6rem 6rem 0}
.nb{display:flex;justify-content:center;align-items:center;width:40rem;height:40rem;padding:6rem;font-size:13rem;
  font-weight:bold;color:#0d2230;background-color:#4bc3f1;border-top-left-radius:6rem;border-top-right-radius:6rem;
  border-bottom-left-radius:6rem;border-bottom-right-radius:6rem}
/* 假「市辖区」选中信息面板（需求 1/2 的拍摄现场）：右下角那张卡，底部那一排就是 selectedInfoSectionComponents。
   这一段样式只属于预览台，不进模组产物 —— 真游戏里这张卡的样式是游戏自己的。
   .dp-act* 是**假的原版那一排**（聚焦 / 跟随 / 拆除）：尺寸按官方 .button_ke4 那档 40rem 见方，
   这样「我们的按钮有没有把整排高度顶歪」在这张卡上就能看出来（需求 3 点名的就是这一条）。 */
#dpanel{position:absolute;right:24px;bottom:24px;width:360px;max-height:70vh;overflow:hidden;
  background:rgba(16,24,33,.94);border:1px solid #2b3a4a;border-radius:6rem;padding:12px 14px;font-size:13px;color:#dfe8f0;z-index:6}
.dp-head{font-size:15px;font-weight:bold;color:#9ee2fc;margin-bottom:6px}
.dp-orig{font-size:12px;color:#7c8b9a;line-height:1.5;border-bottom:1px solid #22303f;padding-bottom:8px;margin-bottom:8px}
.dp-foot{display:flex;flex-direction:column}
.dp-act{display:flex;flex-direction:row;align-items:center;justify-content:flex-end;}
.dp-act-b{width:40rem;height:40rem;flex:0 0 40rem;display:flex;align-items:center;justify-content:center;
  margin-left:6rem;border-radius:6rem;background-color:rgba(120,140,160,0.22);color:#dfe8f0;font-size:11rem}
#bar{position:fixed;right:10px;bottom:8px;z-index:9;font:12px monospace;color:#8fa0b0}
#bar a{color:#4bc3f1;cursor:pointer;margin-left:8px}
</style>
<script src="/react.js"></script><script src="/react-dom.js"></script>
<script>
window.__state = ${JSON.stringify(JSON.stringify(state))};   // 字符串！与 GetterValueBinding<string> 同形
window.__dict = ${JSON.stringify(dictFor(locale))};            // 假的游戏本地化词典（真键名，从 Locale.cs 现读）
// 游戏把 API 挂在 window 的「cs2/api」这种带斜杠的扁平键上（webpack externalsType:window 就是这个形状）
window["cs2/api"] = {
  bindValue: function () { return {}; },
  useValue: function () { return window.__state; },
  trigger: function (g, n, a) { if (g === "BlueprintHub" && n === "Cmd") window.__cmd(a); },
  call: function () { return Promise.resolve("ok"); },
};
window["cs2/modding"] = {};
// cs2/l10n 的真形状：useLocalization() → { translate(key, fallback) }（从游戏 UI bundle 的 dc() 抄的）
window["cs2/l10n"] = {
  useLocalization: function () {
    return { translate: function (k, fb) { var v = window.__dict[k]; return v === undefined ? (fb || null) : v; } };
  },
  Localized: function () { return null; },
};
// 假 cs2/ui：按 icon-button.tsx 的 $b 真实现画 —— 有 src 就 <img class=be5>，tinted 才上 mask；
// variant="floating" 与 FloatingButton 都落到官方那对 theme 类（.ke4 / .be5）。
// Tooltip 原版把浮层丢进 Portal，不占 flex 行，所以这里也用 Fragment 原样交出 children。
window["cs2/ui"] = ${native ? `{
  _btn: function (p, cls) {
    var kids = [];
    if (p.src) kids.push(React.createElement("img", { src: p.src, className: "be5", alt: "" }));
    if (p.children) { var c = React.Children.toArray(p.children); for (var i = 0; i < c.length; i++) kids.push(c[i]); }
    return React.createElement("button", { className: cls, onClick: function () { p.onSelect && p.onSelect({}); } }, kids);
  },
  Button: function (p) { return window["cs2/ui"]._btn(p, p.variant === "floating" ? "ke4" : "fbx"); },
  FloatingButton: function (p) { return window["cs2/ui"]._btn(p, "ke4"); },
  Icon: function (p) { return React.createElement("img", { src: p.src, className: "be5", alt: "" }); },
  Tooltip: function (p) { return React.createElement(React.Fragment, null, p.children); },
  useTooltip: function () { return {}; },
}` : "undefined"};
window["cohtml/cohtml"] = { call: function () { return Promise.resolve(null); }, on: function () {}, trigger: function () {} };
window.__cmd = async function (a) {
  const r = await fetch("/cmd?a=" + encodeURIComponent(a));
  window.__state = await r.text();
  window.__rerender();
};
</script></head><body>
<div id="topleft">${neighbors ? `<div class="nb">RB</div><div class="nb">WE</div>` : ""}</div>
<div id="game"></div>
${dpanel ? `<div id="dpanel">
  <div class="dp-head">市辖区：<span id="dp-name"></span></div>
  <div class="dp-foot" id="dp-sections"></div>
</div>` : ""}
<div id="bar">预览台 · 只在本机
<a href="/?status=error">失败态</a><a href="/?status=empty">空态</a><a href="/?status=loading">加载态</a>
<a href="/?cat=park">选中类</a><a href="/?page=2">翻页</a><a href="/?lang=en-US">EN</a><a href="/?lang=zh-HANT">繁</a>
<a href="/?demo=15">合成布局</a><a href="/?demo=24">24 张网格</a><a href="/?native=0">降级按钮</a>
<a href="/?dpanel=1&logged=1">区面板（并进删除那一排）</a><a href="/?dpanel=1&logged=1&noact=1">区面板（自己那一行）</a>
<a href="/?dpanel=1&logged=1&nohook=1">两条腿都没挂上</a><a href="/?dpanel=1&nodistrict=1">没选中区</a>
<a href="/?view=detail&demo=24&logged=1&dl=demo-0-residential">详情页（已下载）</a>
<a href="/?view=detail&demo=24&logged=1&dl=demo-0-residential&apply=busy">套用中</a>
<a href="/?view=detail&demo=24&logged=1&dl=demo-0-residential&apply=done">套用完成</a>
<a href="/?view=detail&demo=24&apply=failed&apfail=no-anchor">套用被拒（没选中区）</a>
<a href="/?view=profile&logged=1&demo=24&drafts=4">个人页（两栏各半）</a>
<a href="/?view=profile&demo=24">个人页（没登录）</a>
<a href="/?view=profile&logged=1&confirm=logout">登出二次确认</a>
<a href="/?view=upload&logged=1&shot=1">上传视图（已收图）</a>
<a href="/?view=upload&logged=1&shot=1&shoterr=too-big">收件超限</a>
<a href="/?view=upload&logged=1&vizseed=2">3D 面貌（换一幅）</a><a href="/?view=upload&logged=1&viz=wait">3D 面貌（生成中）</a><a href="/?view=upload&logged=1&viz=none">3D 面貌（没选区）</a><a href="/?view=upload&logged=1&coverviz=1">封面＝3D 面貌</a>
<a href="/?lib=1&demo=24">已下载的蓝图（空）</a><a href="/?lib=1&demo=24&dl=demo-0-residential,demo-3-park">已下载的蓝图</a>
<a href="/">恢复</a></div>
<script type="module">
import register from "/BlueprintHub.mjs";
const roots = { Game: ReactDOM.createRoot(document.getElementById("game")) };
// createRoot 会把容器原有子节点清空 —— 邻居方块就是被它抹掉的。
// 所以另建一个 display:contents 的挂载点：它对 flex 布局透明，我们的 .bph-toggle 仍然是那一行的直接子项，
// 与游戏里 append 进 .info-menu-layout 的形态一致。
const tl = document.getElementById("topleft");
const host = document.createElement("div");
host.style.display = "contents";
tl.appendChild(host);
roots.GameTopLeft = ReactDOM.createRoot(host);
${dpanel ? `roots.District = ReactDOM.createRoot(document.getElementById("dp-sections"));` : ""}
const comps = {};
// 真组件里图片 src 写的是 coui://ui-mods/images/xxx.svg —— Chrome 不吃这个协议。
// 这里统一改写成 /coui/ui-mods/...，服务端再映射回 UI/ 目录（等价于游戏把模组包根挂成 ui-mods 宿主）。
const fixCoui = () => {
  const imgs = document.querySelectorAll("img");
  for (const im of imgs) {
    const s = im.getAttribute("src");
    if (s && s.indexOf("coui://") === 0) im.setAttribute("src", "/coui/" + s.slice(7));
  }
};
new MutationObserver(fixCoui).observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ["src"] });

// ---- 假 moduleRegistry：append 之外还要吃 get 与 extend，否则 index.tsx 的两条腿都挂不上，
//      预览台就只能拍到兜底提示，拍不到市辖区面板里那颗真按钮。
//      ?nohook=1 时反过来：故意不给 get/extend，让前端自己报 hookok|0 —— 与「游戏改了内部模块路径、我们挂不上」同形。
const SECTIONS_PATH = "game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx";
const SECTIONS_EXPORT = "selectedInfoSectionComponents";
const OWN_KEY = "BlueprintHub.Systems.UI.DistrictUploadSection";
const ACTIONS_KEY = "Game.UI.InGame.ActionsSection";
// 原版那张 map：先塞几个**游戏自己的** section，我们的键才是「加进来的一项」而不是替换。
// ActionsSection 就是「聚焦 / 跟随 / 拆除」那一排（需求 1 要我们那颗出现在它最右边），
// 这里给一个像素接近的假组件：三个 40rem 见方的图标块，包住之后一眼能看出高度有没有被顶歪。
const FakeActions = () => React.createElement("div", { className: "dp-act" },
  ["F", "S", "X"].map((k) => React.createElement("div", { key: k, className: "dp-act-b" }, k)));
const FakeBasic = () => React.createElement("div", { className: "dp-orig" }, "原版条目：人口 / 面积 / 日常服务需求 …");
// ?noact=1 拍的是「游戏那一排包不住」：判据不是我们少写一次 map，而是**那张 map 里根本没有这个键**
// （游戏大版本改了内部键名就是这个样子）—— 前端 writeInto 取不到函数，才会退回自己那一行并报 actok|0。
const CAN_WRAP_ACTIONS = ${session.actionRow ? "true" : "false"};
let sectionMap = { "Game.UI.InGame.BasicInfoSection": FakeBasic };
if (CAN_WRAP_ACTIONS) sectionMap[ACTIONS_KEY] = FakeActions;
const registry = {
  append(slot, comp) { comps[slot] = comp; if (roots[slot]) roots[slot].render(React.createElement(comp)); },
  // 0.5.5 的教训：前端必须拿**活 map** 原地写键（游戏面板在模块初始化时就拿走了这张 map 的引用，
  // 返回副本等于没写）。预览台把同一份 sectionMap 交出去，才拍得到「挂上了」这条路径。
  // 0.8.0 需求 1 的主路（包住游戏的 ActionsSection）走的也是这张 map，所以这里必须给它键位。
  ${session.hook ? `registry: {
    get(p) {
      if (p !== SECTIONS_PATH) return null;
      return { selectedInfoSectionComponents: sectionMap };
    },
  },` : ""}
  ${session.hook ? `extend(p, name, fn) {
    if (p !== SECTIONS_PATH || name !== SECTIONS_EXPORT) throw new Error("预览台只 extend selectedInfoSectionComponents");
    sectionMap = fn(sectionMap) || {};
    renderDistrict();
  },` : ""}
};
// section 属性 = DistrictUploadSection.OnWriteProperties 那四项（需求 2：这里不再有采集状态那六个字段）
function districtProps() {
  let st = {};
  try { st = JSON.parse(window.__state) || {}; } catch (e) { /* 状态还没到 */ }
  const d = st.district || {};
  return {
    type: "district-upload",
    districtName: d.name || "",
    areaU: String(d.areaU || ""),
    loggedIn: st.account && st.account.loggedIn ? "1" : "0",
  };
}
/**
 * 渲染那张 map —— 按**游戏的做法**渲染：每个 section 一条，数据为 null 的那条不出现。
 * 0.8.0 需求 1：我们那条独立 section 的 visible = JsHookOk && !ActionRowTaken，
 * 所以台子里 hooks.actionRow 为真时它就是「游戏拿到了一条 null，跳过」，界面上只剩删除那一排里那颗。
 * 少了这一层模拟，预览台会永远拍出两颗按钮，而真游戏里只有一颗 —— 那种差异只能靠实机发现，太贵。
 */
function renderDistrict() {
  if (!roots.District) return;
  let st = {};
  try { st = JSON.parse(window.__state) || {}; } catch (e) { /* 状态还没到 */ }
  const hk = st.hooks || {};
  const p = districtProps();
  const nm = document.getElementById("dp-name");
  if (nm) nm.textContent = p.districtName;
  const kids = Object.keys(sectionMap).filter((k) => {
    if (k !== OWN_KEY) return true;
    const rowTaken = hk.actionRow === true;
    return !rowTaken && (hk.districtSection !== false);
  }).map((k) => React.createElement(sectionMap[k], { key: k, ...p }));
  roots.District.render(React.createElement(React.Fragment, null, kids));
}

register(registry);
renderDistrict();          // 活 map 直写不经过 extend 回调，这里补一次渲染
window.__rerender = () => {
  for (const [slot, comp] of Object.entries(comps)) if (roots[slot]) roots[slot].render(React.createElement(comp));
  renderDistrict();
};
// 状态轮询：游戏里 C# 的 getter 每帧都在推新值，预览台没有帧循环 —— 不轮询就拍不到 busy→done 那一跳。
setInterval(async () => {
  try {
    const t = await (await fetch("/state")).text();
    if (t !== window.__state) { window.__state = t; window.__rerender(); }
  } catch (e) { /* 服务端刚重启 */ }
}, 400);
fixCoui();
renderDistrict();
// ---- ?act= 自动操作：拍「点一下之后」的状态用的（chrome --headless 一次只能交一张图，
//      没有交互能力，所以把交互写进 URL）。支持 click:<选择器> / text:<选择器>=<值> / wait:<毫秒>。
${actScript(acts)}
console.log("[preview] module registered, slots =", Object.keys(comps).join(","), ", sections =", Object.keys(sectionMap).join(","));
</script></body></html>`;
};

const MIME = { ".html": "text/html; charset=utf-8", ".js": "text/javascript; charset=utf-8", ".mjs": "text/javascript; charset=utf-8", ".svg": "image/svg+xml", ".css": "text/css", ".json": "application/json", ".png": "image/png" };
const BG = `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="360"><rect width="640" height="360" fill="#16212e"/>${Array.from({ length: 14 }, (_, i) => `<g stroke="${i % 3 === 0 ? "#2b3a4a" : "#22303f"}" stroke-width="${i % 3 === 0 ? 7 : 3}"><line x1="0" y1="${i * 28}" x2="640" y2="${i * 28 + 30}"/></g>`).join("")}${Array.from({ length: 9 }, (_, i) => `<line x1="${i * 74}" y1="0" x2="${i * 74 + 20}" y2="360" stroke="#22303f" stroke-width="4"/>`).join("")}</svg>`;

/**
 * 左边那块「3D 面貌图」的替身（0.9.0 需求 10）。同形：845×520 的 viewBox、天空渐变底、
 * 一块被区界裁过的地形棱柱群、几条路、几排楼。名字里的种子决定相机方位与楼高，
 * 所以「换一幅」在台子里也能一眼看出换了一张。
 * 渲染算法本身不在这里验 —— 那是 tests/t3 的活（那边跑的是真的 Bpc/VizSvg）。
 */
function vizSvg(name) {
  let h = 2166136261;
  for (let i = 0; i < name.length; i++) { h ^= name.charCodeAt(i); h = Math.imul(h, 16777619); }
  const seed = Math.abs(h);
  const az = (seed % 4) * 90 + 45;                 // 与 C# 的四个方位对齐
  const ct = Math.cos(az * Math.PI / 180), st = Math.sin(az * Math.PI / 180);

  // 先按旋转后的跨度把内容**装进画布**再画 —— 与 Bpc/VizSvg 同一套口径。
  // 不这么做的话，某个方位角下区界会整条跑到画布外，看着像一根竖线（0.9.0 第一版就这毛病）。
  const W = 845, H = 520, GRID = 70, COLS = 11, ROWS = 9;
  const w = (COLS - 1) * GRID, d = (ROWS - 1) * GRID;
  const spanU = w * Math.abs(ct) + d * Math.abs(st);
  const spanV = w * Math.abs(st) + d * Math.abs(ct);
  const sc = Math.min((W - 200) / spanU, (H - 180) / (spanV * 0.5)) * 0.92;
  const cx0 = (COLS - 1) * GRID * 0.5, cz0 = (ROWS - 1) * GRID * 0.5;
  const ox = W * 0.5, oy = H * 0.60;
  const X = (x, z) => ox + ((x - cx0) * ct - (z - cz0) * st) * sc;
  const Y = (x, z, hp) => oy + ((x - cx0) * st + (z - cz0) * ct) * sc * 0.5 - (hp || 0);
  const rand = (n) => ((seed >> n) & 63) / 63;

  let out = `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}">`;
  out += `<defs><linearGradient id="vsky" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#0a1018"/><stop offset="1" stop-color="#17232f"/></linearGradient></defs>`;
  out += `<rect width="100%" height="100%" fill="url(#vsky)"/>`;
  // 地形棱柱：高度按位置起伏，两侧压暗成「一坨地」的侧墙
  const cells = [];
  for (let j = 0; j < ROWS; j++) for (let i = 0; i < COLS; i++) {
    const x = i * GRID, z = j * GRID;
    const dx = (x - 380) / 300, dz = (z - 200) / 220;
    const hh = 26 + Math.max(0, 74 * Math.exp(-(dx * dx + dz * dz)) + rand(i * 5 + j) * 14);
    cells.push({ x, z, hh, v: (x - cx0) * st + (z - cz0) * ct });
  }
  cells.sort((a, b) => a.v - b.v);                    // 画家算法：远的先画
  for (const c of cells) {
    const { x, z, hh } = c;
    const a = [X(x, z), Y(x, z, hh)], b = [X(x + GRID, z), Y(x + GRID, z, hh)];
    const q = [X(x + GRID, z + GRID), Y(x + GRID, z + GRID, hh)], d2 = [X(x, z + GRID), Y(x, z + GRID, hh)];
    const gb = [X(x + GRID, z), Y(x + GRID, z, 0)], gq = [X(x + GRID, z + GRID), Y(x + GRID, z + GRID, 0)];
    const ga = [X(x, z), Y(x, z, 0)], gd = [X(x, z + GRID), Y(x, z + GRID, 0)];
    const g = Math.round(52 + hh * 0.9);
    const top = `rgb(${g},${Math.round(112 + hh * 0.55)},${Math.round(70 + hh * 0.35)})`;
    const side = `rgb(${Math.round(g * 0.62)},${Math.round((112 + hh * 0.55) * 0.62)},${Math.round((70 + hh * 0.35) * 0.62)})`;
    out += `<polygon points="${b[0]},${b[1]} ${q[0]},${q[1]} ${gq[0]},${gq[1]} ${gb[0]},${gb[1]}" fill="${side}"/>`;
    out += `<polygon points="${q[0]},${q[1]} ${d2[0]},${d2[1]} ${gd[0]},${gd[1]} ${gq[0]},${gq[1]}" fill="${side}"/>`;
    out += `<polygon points="${a[0]},${a[1]} ${b[0]},${b[1]} ${q[0]},${q[1]} ${d2[0]},${d2[1]}" fill="${top}" stroke="#000" stroke-opacity="0.22" stroke-width="0.8"/>`;
  }
  // 路：贴着地表（取格子高度）
  const road = (x0, z0, x1, z1) => {
    let p = `M${X(x0, z0).toFixed(1)} ${Y(x0, z0, 30 + rand(1) * 40).toFixed(1)}`;
    for (let t = 1; t <= 6; t++) {
      const tt = t / 6, x = x0 + (x1 - x0) * tt, z = z0 + (z1 - z0) * tt;
      p += `L${X(x, z).toFixed(1)} ${Y(x, z, 30 + rand(t) * 40).toFixed(1)}`;
    }
    return `<path d="${p}" fill="none" stroke="#e6edf5" stroke-opacity="0.85" stroke-width="2.4" stroke-linecap="round"/>`;
  };
  out += road(0, 350, w, 315) + road(180, 0, 330, d);
  // 楼：一栋一块（顶面 + 一个侧面），高度在 8~26px 之间
  for (let k = 0; k < 80; k++) {
    const x = 30 + rand(k) * (w - 90), z = 30 + ((k * 53) % (d - 60));
    const hh = 8 + rand(k + 9) * 18, s = 13;
    const a = [X(x, z), Y(x, z, hh)], b = [X(x + s, z), Y(x + s, z, hh)];
    const q = [X(x + s, z + s), Y(x + s, z + s, hh)], d2 = [X(x, z + s), Y(x, z + s, hh)];
    const gb = [X(x + s, z), Y(x + s, z, 0)], gq = [X(x + s, z + s), Y(x + s, z + s, 0)];
    out += `<polygon points="${b[0]},${b[1]} ${q[0]},${q[1]} ${gq[0]},${gq[1]} ${gb[0]},${gb[1]}" fill="#a8875a"/>`;
    out += `<polygon points="${a[0]},${a[1]} ${b[0]},${b[1]} ${q[0]},${q[1]} ${d2[0]},${d2[1]}" fill="#e8c98a" stroke="#000" stroke-opacity="0.2" stroke-width="0.5"/>`;
  }
  // 区界描边：跟着地表高度走
  const ring = [[0, 0], [w, 0], [w, d], [0, d]];
  const rpts = ring.map(([x, z]) => `${X(x, z).toFixed(1)},${Y(x, z, 8).toFixed(1)}`).join(" ");
  out += `<polygon points="${rpts}" fill="none" stroke="#4bc3f1" stroke-width="2.5" stroke-opacity="0.9"/>`;
  return out + `</svg>`;
}
/**
 * 一张「封面/截图」（coui://blueprinthubcovers/… 的本地替身，见 /coui/ 那条路由）。
 * 16:9、按名字定色，所以同一个 URL 每次拍出的是同一张图 —— 截图才可重复比对。
 * 真机上这些文件由模组写进 %TEMP%，预览台不去碰那个目录。
 */
const coverSvg = (hue, variant) => `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="360">
<rect width="640" height="360" fill="hsl(${hue},32%,16%)"/>
<rect x="0" y="300" width="640" height="60" fill="hsl(${(hue + 40) % 360},30%,20%)"/>
${Array.from({ length: 7 }, (_, i) => `<rect x="${28 + i * 86}" y="${180 + ((i + variant) % 3) * 26}" width="62" height="${160 - ((i + variant) % 3) * 26}" fill="hsl(${(hue + i * 17) % 360},44%,${38 + (i % 3) * 8}%)" opacity="0.85"/>`).join("")}
<path d="M0 240 H640" stroke="#f0fbff" stroke-opacity="0.28" stroke-width="6"/>
<path d="M300 0 V360" stroke="#f0fbff" stroke-opacity="0.18" stroke-width="6"/>
</svg>`;

const server = http.createServer((req, res) => {
  const url = new URL(req.url, "http://127.0.0.1");
  const send = (body, type) => { res.writeHead(200, { "content-type": type, "cache-control": "no-store" }); res.end(body); };
  const g = (k, dft) => (url.searchParams.has(k) ? url.searchParams.get(k) : dft);

  if (url.pathname === "/cmd") {
    const raw = decodeURIComponent(url.searchParams.get("a") || "");
    onCmd(raw).then((s) => send(s, MIME[".json"]));       // onCmd 交出来的已经是 JSON 字符串
    return;
  }
  if (url.pathname === "/state") { stateJSON().then((s) => send(s, MIME[".json"])); return; }
  if (url.pathname === "/" || url.pathname === "/index.html") {
    // 0.9.0：?fresh=1 把上一轮 /cmd 改出来的表单状态清掉 —— verify-ui 的用例必须在独立状态上跑，
    // 不然「点一行收成封面」会把 cover 留着，「收成截图」的断言就在脏状态上数错了。
    // v0.13.0 需求 10：`myUploads` 是**这一次会话里传上去的那些**，必须跟着每次页面加载重铺 ——
    // 否则一条用例里上传的那张会漏进下一条（实测把「?demo=28 → 共 28 张」数成 29，三条分页断言一起红）。
    // 判据：只有 `?keepuploads=1` 才跨请求保留（给「传完再回首页」那种连续动作留一条路）。
    if (url.searchParams.get("keepuploads") !== "1") session.myUploads = [];
    if (url.searchParams.get("fresh") === "1") {
      session.cover = ""; session.shots = []; session.shotErr = "";
      session.form = { editing: false, bpId: "", name: "", cat: "", desc: "", created: "" };
      // v0.10.0：这三格也一起归零 —— 需求 10 的「改过名字」与需求 12 的「对话框给几个文件」
      // 都是**跨请求活着**的会话状态，不清的话上一条用例的结果会漏进下一条（0.9.0 的 picks 就是这么脏过一次）。
      session.formTouched = false; session.dialog = 0; session.dialogFail = false;
    }
    session.categories = String(g("cat", "")).split(",").map((x) => x.trim()).filter((x) => CAT_IDS.includes(x));
    session.area = AREA_IDS.includes(g("area", "all")) ? g("area", "all") : "all";
    session.sort = SORT_IDS.includes(g("sort", "weekly")) ? g("sort", "weekly") : "weekly";
    session.page = Number(g("page", "1")) || 1;
    session.search = g("q", "");
    session.forceStatus = ["error", "empty", "loading"].includes(url.searchParams.get("status")) ? url.searchParams.get("status") : "";
    session.demo = Math.max(0, Math.min(30, Number(g("demo", "0")) || 0));
    session.lang = Object.keys(PANEL_TABLE).includes(g("lang", "zh-HANS")) ? g("lang", "zh-HANS") : "en-US";
    session.opacity = Math.max(0, Math.min(1, Number(g("alpha", "1"))));              // 0.7.0：默认 100%（不透明），?alpha= 仍可拍各档
    session.toast = null;
    session.closed = url.searchParams.get("closed") === "1";
    // 需求 4/6/11：本机那两本账按 URL 摊开 —— ?dl=<id>[,<id>] = 已下载，?applied=<id>:<n> = 这台机器套过 n 次。
    // （真机上这两本账在 ApplyLedger 与 library.json 里，界面上不许出现「本机已经点过」那种话。）
    session.downloaded = new Set(csv(g("dl", "")));
    session.applies = new Map(csv(g("applied", "")).map((s) => {
      const [k, n] = s.split(":");
      return [k, Number(n) || 1];
    }));
    // 需求 6：这一屏的数据源（左栏最下面那颗的两种写法就靠它）
    session.lib = url.searchParams.get("lib") === "1";
    // 需求 4/8：登录态（预览台不碰平台，只翻这个布尔；这一层已经没有 avatar 了）
    session.loggedIn = url.searchParams.get("logged") === "1";
    // 需求 1/2：两条腿分别可关。nohook=1 整条挂不上（主面板出兜底入口）；
    // noact=1 = 「删除那一排包不住」，这时才该看到我们自己那条独立 section —— 两条同时开着也是不许的（会出两颗按钮）。
    session.hook = url.searchParams.get("nohook") !== "1";
    session.actionRow = url.searchParams.get("noact") !== "1";
    // 0.6.0 昵称三态：?nick=本机署名  ?servernick=工坊上那份（给了就算已发布）  ?nickpend=1 待搬运档在
    // 需求 8：默认值改成 ASCII —— 真机判据是「英文字母起头」，台子留着中文署名就拍不出真机允许的那个头像首字母
    const nk = g("nick", "");
    session.nick = String(nk || "Yuexian").slice(0, 48);
    const sv = g("servernick", "");
    session.serverKnown = !!sv;
    session.serverName = sv ? String(sv).slice(0, 48) : "";
    session.nickPending = url.searchParams.get("nickpend") === "1";
    // 需求 9：?confirm=logout 直接把二次确认那一层摊开（真机是按那颗按钮走 AskConfirm 出来的）
    session.confirm = g("confirm", "") === "logout"
      ? { id: "logout", titleSlug: "LOGOUT_TITLE", bodySlug: "LOGOUT_BODY" } : EMPTY_CONFIRM;
    // 需求 1/2：那块地。?nodistrict=1 拍「选中的不是区」—— 那一排的按钮必须消失，套用也要被 no-anchor 挡下
    session.picked = Math.max(0, Math.min(session.districts.length - 1, Number(g("pick", "0")) || 0));
    const dn = String(g("dist", "滨江新区")).slice(0, 48);
    const du = /^\d{1,9}$/.test(g("areaU", "12480")) ? Number(g("areaU", "12480")) : 12480;
    session.districts[session.picked] = { i: session.picked, name: dn, areaU: du };
    session.district = { selected: url.searchParams.get("nodistrict") !== "1", name: dn, areaU: du };
    // 需求 4/7：四屏各拍一张。?view=detail&did=<id>（不给 did 就用目录第一张）/?view=upload&edit=<id> 拍「编辑」
    session.view = ["list", "detail", "profile", "upload"].includes(g("view", "list")) ? g("view", "list") : "list";
    session.detail = {
      open: session.view === "detail", loading: false,
      error: session.view === "detail" ? g("derr", "") : "",
      bpId: session.view === "detail" ? g("did", "") : "",
    };
    session.upMissing = url.searchParams.get("upmissing") === "1";
    session.upQueued = url.searchParams.get("upqueued") === "1";
    session.draftCount = Math.max(0, Math.min(8, Number(g("drafts", "0")) || 0));
    // v0.13.0 需求 4：个人页右栏「我评论的」造几行（台子没有服务器，这一栏本来就是本机账本）
    session.commented = Math.max(0, Math.min(6, Number(g("commented", "0")) || 0));
    session.savedDrafts = [];                        // 台子里的草稿只活一次页面：按过「保存至草稿箱」才攒
    const uph = ["busy", "done", "failed"].includes(g("uphase", "")) ? g("uphase", "") : "";
    session.upload = seedUpload(uph);
    // 需求 5：?shot=1 = 已经收进封面 + 两张截图；?shoterr=too-big|full|io 拍收件失败那一行
    // （顺序有讲究：这一段必须排在 openUpload **之后** —— 打开表单会先把收件清成空，反过来就永远拍不到图）
    const shotOn = url.searchParams.get("shot") === "1";
    // 需求 11：?apply=busy|done|failed|undo 直落某一态（?apfail= 换失败键，默认 no-anchor）
    seedApply(g("apply", ""), g("did", ""), g("apfail", "no-anchor"));
    // v0.13.0 需求 8：**每张实拍/每条用例的 URL 是独立的**，不许继承上一张留下的预览态。
    // 不清的话 `?view=upload` 那张图会挂着「右键返回…」那条提示 —— 而它只在预览期间才该出现
    //（实拍里真的拍到过：`19-upload` 底部多了一条提示条，root 是台子跨请求留着的 session.previewDraft）。
    if (url.searchParams.has("view")) { session.previewDraft = ""; session.closed = false; }
    // 表单那一屏带着「编辑哪一张」进来（= 详情页那颗按钮发的那条 cmd("upform", bpId)）
    if (session.view === "upload") openUpload(g("edit", ""));
    else session.form = { editing: false, bpId: "", name: "", cat: "", desc: "", created: "", pending: "" };
    session.cover = shotOn ? shotUrl("cover", 0) : "";
    session.shots = shotOn
      ? [{ url: shotUrl("shot", 0), bytes: 1820000 }, { url: shotUrl("shot", 1), bytes: 2240000 }]
      : [];
    session.shotErr = ["too-big", "full", "io"].includes(g("shoterr", "")) ? g("shoterr", "") : "";
    // v0.10.0 需求 12：台子弹不出操作系统的文件对话框，所以把「对话框交回来的结果」做成可驱动的：
    //   ?dialog=N         = 一次选中 N 个文件（点「选择截图」时按剩余额度收，超出上限的照实丢掉）
    //   ?dialogfail=1     = 对话框失败（C# 那边返回 null）→ 界面给 SHOT_FAIL
    // 收件的**契约**（封面一张 / 截图按额度 / 满了说满）与 C# 的 PickShotFiles 逐条对齐，
    // 真的那个窗口画不画得出来仍然只有实机能答。
    session.dialog = Math.max(0, Math.min(12, Number(g("dialog", "0")) || 0));
    session.dialogFail = g("dialogfail", "") === "1";
    // 0.9.0 需求 10：左边那块 3D 面貌图的另外几态。?viz=none|wait|failed；
    // ?vizseed=N 换一幅（对应那颗「换一幅」按钮）
    const vz = g("viz", "ready");
    // 四态与 C# 的 VizRender.State 逐字符一致：none / wait / ready / failed。
    // （台子以前叫 "fail"：那边发的是 "failed"，界面按 C# 的字面量判 → 那一态永远拍不到。）
    // v0.12.0 需求 6：manual 这一态随截图路线退场，台子也不收它了 ——
    // 收了而界面不画，等于在台子里养一个线上不存在的分支（下一版有人照它写界面就错了）。
    session.vizState = ["none", "wait", "failed"].includes(vz) ? vz : "ready";
    session.vizSeed = Math.max(1, parseInt(g("vizseed", "1"), 10) || 1);
    // v0.12.0 需求 2（作者追加）：左栏那颗「草稿箱」= 第三个数据源（与 lib 互斥）。
    // ?draftsgo=1 直接停在草稿箱那一屏，让断言能测它（?drafts=N 是「造 N 张草稿」，两回事）。
    session.drafts = url.searchParams.get("draftsgo") === "1";
    if (session.drafts) session.lib = false;
    // v0.11.0 需求 2/3：写入通道那一关的两面 + 评论区那一块。
    //   ?write=1        = 配了 Worker（界面才画点赞与评论）
    //   ?liked=1        = 这台机器给「详情页正在看的那张」点过赞
    //   ?serverlikes=N  = 服务端给的那个赞数（不写 = 没有答案，界面退回目录字段）
    //   ?posts=N        = 造 N 条顶层评论（每三条给最老那几条挂 0~2 条回复）
    //   ?postlike=1     = 第一条评论显示成「我赞过」
    //   ?postloading=1  = 服务端那份还没到（界面说「评论在读」，不冒充 0 条）
    // 后两条只对着**详情那一张**生效，而那一张的 id 是 detailPayload 里才解析出来的
    // （?did= 没给时它退回目录里第一张），所以这里只存「有没有 / 是几」，落到 id 在那边做。
    session.writeOn = g("write", "") === "1";
    session.dlFail = ["partial", "no-meta"].includes(g("dlfail", "")) ? g("dlfail", "") : "";
    session.likedFlag = g("liked", "") === "1";
    session.serverLikeRaw = g("serverlikes", "");
    session.postCount = Math.max(0, Math.min(12, Number(g("posts", "0")) || 0));
    session.postLikedFirst = g("postlike", "") === "1";
    session.postLoading = g("postloading", "") === "1";
    // v0.11.0 需求 2/3：每一次**页面加载**都从 URL 重铺这四份缓存（清干净）。
    // 为什么不在 URL 解析那段做：那几行只存「有没有 / 是几」，真正的落点在 detailPayload（它才知道在看哪张）。
    // 为什么可以放心清：**一次点击 = 一个 /cmd，中间没有 GET**，同一条用例里点的链路不会被打断；
    // 跨用例必然隔着一次 GET，上一条点过的赞、发过的评论就不会再漏进下一条（那 10 条假失败就是这么来的）。
    session.liked = new Set();
    session.serverLikes = new Map();
    session.threads = new Map();
    session.draftGone = new Set();
    session.appliedTo = "";
    session.justPublished = false;   // 需求 8：同一套纪律，上一条用例传完的那一屏不许漏进来
    // 需求 15 的 fixture：这台「假机器」手上这张图属于哪一块地，跟着上面两行一起摆好。
    // 有 ready 的图 = 属于当前挑中的那块地；none/wait/fail = 手上还没有图。
    // （不这么写的话 vizFor 会留着上一条用例的值，同一批断言跑两次结果不一样 —— 那是台子的 bug，不是界面的。）
    session.vizFor = session.vizState === "ready" ? session.picked : -1;
    // ?coverviz=1：直接停在「封面已经按了『和3D面貌图一样』」那一态
    if (g("coverviz", "") === "1" && session.vizState === "ready") session.cover = vizPayload().url;
    const dp = url.searchParams.get("dpanel") === "1";
    buildState().then((s) => send(PAGE(s, session.lang, g("native", "1") !== "0", g("neighbors", "1") !== "0", dp, g("act", "")), MIME[".html"]));
    return;
  }
  if (url.pathname === "/react.js") return send(fs.readFileSync(path.join(NM, "react/umd/react.production.min.js")), MIME[".js"]);
  if (url.pathname === "/react-dom.js") return send(fs.readFileSync(path.join(NM, "react-dom/umd/react-dom.production.min.js")), MIME[".js"]);
  if (url.pathname === "/BlueprintHub.mjs") {
    const dist = path.join(UI, "dist/BlueprintHub.mjs");
    if (!fs.existsSync(dist)) return send("console.warn('先跑 cd UI && npx webpack')", MIME[".js"]);
    return send(fs.readFileSync(dist), MIME[".mjs"]);
  }
  // coui://<host>/<path> 的本地等价：/coui/ui-mods/images/x.svg → UI/images/x.svg。
  // 游戏里 ui-mods 宿主的根 = 模组包目录（ModManager.InitializeUIModules 对每个模组
  // AddHostLocation("ui-mods", 资产所在目录)），所以包里的 images/ 就是 coui://ui-mods/images/。
  if (url.pathname.startsWith("/coui/")) {
    const seg = url.pathname.slice(6).split("/");   // "/coui/ui-mods/images/x.svg" → ["ui-mods","images","x.svg"]
    const host = seg.shift();
    const rel = seg.join(path.sep);
    // 封面宿主：真机上这里是模组写进 %TEMP% 的那几张图（缓存的仓库封面 + 玩家收进来的截图）。
    // 台子不去读那个目录（也读不到：没有模组在跑），按名字给一张**确定的**假图 ——
    // 名字一样图就一样，截图才可重复比对；界面拿的是 coui:// 地址，这条与真机同形。
    if (host === "blueprinthubcovers") {
      const name = seg[seg.length - 1] || "cover";
      // v0.12.0 需求 6：面貌图现在是**真渲染器**画出来的 SVG（Bpc/VizSvg），
      // 台子不该再给一张「假装是 3D 图」的替身 —— 那样截图与断言都验不到真东西。
      // tools/fixtures/viz-real.svg 是 `dotnet run --project tests/t3 -c Release -- --viz <dir>`
      // 产出的**真实**结果（同一份夹具、同一个种子）。找不到那份夹具时退回旧的等距替身（离线也能跑）。
      if (/^viz-/.test(name)) {
        const fx = path.join(ROOT, "tools", "fixtures", "viz-real.svg");
        if (fs.existsSync(fx)) return send(fs.readFileSync(fx), MIME[".svg"]);
        return send(vizSvg(name), MIME[".svg"]);
      }
      // shot-<seed>.svg = 截图路线留下的替身（v0.11.0）。那条路已经退场，这里只为老链接不 404 保留。
      if (/^shot-/.test(name)) return send(vizSvg(name), MIME[".svg"]);
      let h = 2166136261;
      for (let i = 0; i < name.length; i++) { h ^= name.charCodeAt(i); h = Math.imul(h, 16777619); }
      const hue = Math.abs(h) % 360;
      return send(coverSvg(hue, /cover/.test(name) ? 0 : 1), MIME[".svg"]);
    }
    const base = host === "ui-mods" ? UI : null;
    if (base && rel) {
      const f2 = path.join(base, rel);
      if (f2.startsWith(base) && fs.existsSync(f2)) return send(fs.readFileSync(f2), MIME[path.extname(f2)] || "application/octet-stream");
    }
    res.writeHead(404); res.end("coui 宿主不认识: " + url.pathname);
    return;
  }
  if (url.pathname.startsWith("/files/preview-bg.svg")) return send(BG, MIME[".svg"]);
  if (url.pathname.startsWith("/files/")) {
    const f = path.join(CAT, url.pathname.slice(7).replace(/\//g, path.sep));
    if (f.startsWith(CAT) && fs.existsSync(f)) return send(fs.readFileSync(f), MIME[path.extname(f)] || "application/octet-stream");
  }
  res.writeHead(404); res.end("nope");
});

/**
 * 端口被占 / 被系统划走就往后顺延几个再试（这台机器真遇过 8765 报 EACCES：Windows 把它收进了保留范围）。
 * 只认「地址确实是我要的那个端口」这一次成功：迟到或错位的回调一律不作数，
 * 否则日志会指着一个根本没在服务我们的端口，浪费的是自己排查的时间。
 */
let attempt = 0;
let announced = false;
server.on("error", (err) => {
  if (server.listening || announced) return;
  if ((err.code === "EADDRINUSE" || err.code === "EACCES") && attempt < 8) { attempt++; tryListen(); return; }
  console.error("✗ 预览台起不来：" + err.code + " port " + (PORT + attempt));
  process.exit(1);
});
function tryListen() {
  const port = PORT + attempt;
  server.listen(port, "127.0.0.1", () => {
    const a = server.address();
    if (announced || !a || a.port !== port) return;
    announced = true;
    console.log("BlueprintHub 预览台（只监听本机）： http://127.0.0.1:" + port + "/");
    if (port !== PORT) console.log("  （默认端口 " + PORT + " 被占/被系统划走，已顺延到 " + port + "）");
    console.log(hasCatalog ? "dev-catalog 在： " + CAT + "（读的是本地假目录，注意顶栏会挂测试数据标签）"
      : "dev-catalog 不在 → 直连线上工坊（真目录；工坊为空就是正常现象，不是坏了）");
  });
}
tryListen();
