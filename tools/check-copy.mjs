#!/usr/bin/env node
/**
 * 文案门禁（需求 4 的自动化那一半）：
 *   node tools/check-copy.mjs
 *
 * 钉六件事，任何一条不满足就 exit 1：
 *   ① 三份面板词条表（PanelZh / PanelZhTw / PanelEn）键集必须完全一致 —— 少一个键，
 *      那个语言的面板就会露出 slug。
 *   ② 前端与 C# 里出现的每一个 slug 都必须在表里；表里也不许躺着没人用的键。
 *   ②b **每条 toast 单独再查一遍**：toast 不传参数（所以句子里不许有 {占位符}），
 *      而且它是最容易漏配键的地方（② 的兜底规则只认「表里已有的键」，漏配的那批正好隐身）。
 *   ③ 模板里的占位符只允许下面 ALLOWED 那一组（C# 按这套名字发数字，名字漂了占位符就填不上）。
 *   ④ 前端源码里不许出现成品玩家可见文案（引号里带中日韩字符 = 硬编码，BridgeTheLanguageGap 翻不动）。
 *      注释与 console 不算（那是给开发者看的，本来就不该被翻译）；C# 侧的中文全是日志，同样不算。
 *   ⑤ 选项页词条引用的属性名必须在 Setting.cs 里真的存在。
 *
 * 只做静态扫描，不启游戏、不联网；跑一次 < 1 秒，所以每次改文案都该跑。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
// 十二份官方语言表都在 Locale.cs 里（partial 的其余半份在需要时再拆文件）
const LOCALE = fs.readFileSync(path.join(ROOT, "Locale.cs"), "utf8");
const UI_SRC = path.join(ROOT, "UI", "src");
const UISYS = path.join(ROOT, "Systems", "UI", "BlueprintHubUISystem.cs");
/**
 * 类别与排序的 id 清单**从 CatalogKit.cs 现读**，不在工具里手抄第二份 ——
 * 0.3.x 就是因为这里抄了一份，改类别时工具反而变成假警报的源头。
 */
const KIT = fs.readFileSync(path.join(ROOT, "Bpc", "CatalogKit.cs"), "utf8");
const CODEC = fs.readFileSync(path.join(ROOT, "Bpc", "BpcCodec.cs"), "utf8");
const idsOf = (name, src = KIT) => {
  const m = new RegExp("string\\[\\]\\s+(?:readonly\\s+)?" + name + "\\s*=\\s*\\{([\\s\\S]*?)\\}").exec(src)
    || new RegExp("readonly\\s+string\\[\\]\\s+" + name + "\\s*=\\s*\\{([\\s\\S]*?)\\}").exec(src);
  if (!m) throw new Error("找不到 string[] " + name);
  return [...m[1].matchAll(/"([^"]+)"/g)].map((x) => x[1]);
};
const CAT_IDS = ["all", ...idsOf("CategoryIds")];
const SORT_IDS = idsOf("SortIds");
/**
 * 面积档（0.8.0 需求 7 改成四档 + all）同样**现读** CatalogKit.AreaIds：
 * 以前这里手抄了 ["all","small","medium","large"]，加「超大」的那天，门禁会反过来把新档当漏接报掉。
 */
const AREA_IDS = idsOf("AreaIds");
/** 详情页那五个分节名（BpcCodec.kSectionNames）：前端用 "SECTION_" + 节名取词，键集必须由同一份常量推出来。 */
const SECTION_IDS = ["EMPTY", ...idsOf("kSectionNames", CODEC)];
if (!CAT_IDS.length || !SORT_IDS.length) throw new Error("CatalogKit.cs 的 id 表是空的");

const fail = [];
const ok = (m) => console.log("  ✓ " + m);
const bad = (m) => { fail.push(m); console.log("  ✗ " + m); };

/** 抓 `Dictionary<string, string> <fn>() => new Dictionary<...> { { "k", "v" }, ... }` */
function tableOf(fnName) {
  const at = LOCALE.indexOf(`Dictionary<string, string> ${fnName}()`);
  if (at < 0) throw new Error("Locale.cs 里找不到 " + fnName);
  const end = LOCALE.indexOf("\n        };", at);
  const body = LOCALE.slice(at, end < 0 ? at + 40000 : end);
  const re = /\{\s*"([^"]+)"\s*,\s*"((?:\\.|[^"\\])*)"\s*\}/g;
  const out = {};
  let m;
  while ((m = re.exec(body))) out[m[1]] = m[2];
  return out;
}

const ZH = tableOf("PanelZh");
const TW = tableOf("PanelZhTw");
const EN = tableOf("PanelEn");
/**
 * 需求 5：面板有 12 份官方语言表，**每一份都必须与 PanelEn 键集完全一致**。
 * 少一个键不是「显示英文」那么客气 —— 前端拿不到词条就把裸 slug 直接印在界面上。
 */
const EXTRA = ["PanelDe", "PanelFr", "PanelEs", "PanelIt", "PanelJa", "PanelKo", "PanelPl", "PanelPtBr", "PanelRu"];
const EXTRA_LOCALES = ["de-DE", "fr-FR", "es-ES", "it-IT", "ja-JP", "ko-KR", "pl-PL", "pt-BR", "ru-RU"];
const ALL_TABLES = [["zh-HANS", ZH], ["zh-HANT", TW], ["en-US", EN],
  ...EXTRA.map((fn, i) => [EXTRA_LOCALES[i], tableOf(fn)])];

console.log("\n[1] 面板词条表键集：zh-HANS / en-US 两份必须完全一致，其余十份只能少不能多");
/**
 * v0.11.0 作者定案「这个版本先不加多语言」：新增那批句子（点赞 / 评论 / 删除 / 预览 / 实拍
 * 共 60 余条）这一轮**只进 zh-HANS 与 en-US**。其余十份 —— 含 zh-HANT —— 不补。
 *
 * 这里为什么不是简单把门禁关掉：`Locale.BuildPanelMap` 在拼装时**缺的键用英文补**
 * （`if (!d.ContainsKey(kv.Key)) d[kv.Key] = kv.Value;`），所以繁体/德语玩家看到的是
 * 「自己那份界面里夹几句英文」，不是裸 slug —— 缺键是有兜底的、可发布的状态。
 * 但**多出来的键没有兜底**：某份表里躺着一个 en-US 没有的键，那份表就是拼错了名字
 * （比如 PANEL_TIPLE），那种错永远不会自己露头，必须让门禁挡住。
 * 所以这一条改成：① zh-HANS 与 en-US 严格等集（兜底那份漂了才是真事故）；
 * ② 其余十份 ⊆ en-US，缺多少条如实报出来（不判失败），作者补翻译时同名键一存在英文就让位。
 */
const CORE = [["zh-HANS", ZH], ["en-US", EN]];
const AUX = ALL_TABLES.filter(([loc]) => !CORE.some((c) => c[0] === loc));
const keysOf = (t) => Object.keys(t).sort().join(",");
{
  const base = Object.keys(EN);
  const drift = [];
  for (const [loc, tbl] of CORE) {
    const have = Object.keys(tbl);
    if (!have.length) { drift.push(loc + "：一份都没解析出来（函数名写错或表是空的）"); continue; }
    const set = new Set(have);
    const miss = base.filter((k) => !set.has(k));
    const want = new Set(base);
    const extra = have.filter((k) => !want.has(k));
    if (miss.length || extra.length)
      drift.push(`${loc}：缺 ${miss.length ? miss.join("|") : "—"} / 多 ${extra.length ? extra.join("|") : "—"}`);
  }
  if (!drift.length) ok(`核心两份（zh-HANS / en-US）都是 ${base.length} 条，键集完全一致`);
  else bad("核心两份键集漂移:" + String.fromCharCode(10) + "      " + drift.join(String.fromCharCode(10) + "      "));

  const thin = [];
  for (const [loc, tbl] of AUX) {
    const have = Object.keys(tbl);
    if (!have.length) { thin.push(loc + "：空表"); continue; }
    const want = new Set(base);
    const extra = have.filter((k) => !want.has(k));
    if (extra.length) thin.push(`${loc}：有 ${extra.length} 个 en-US 里没有的键（拼错名字，永远不会有兜底）：${extra.slice(0, 6).join("|")}`);
  }
  if (!thin.length) {
    const gaps = AUX.map(([, tbl]) => base.length - Object.keys(tbl).length);
    ok(`其余十份（含 zh-HANT）都是 en-US 的子集，最多缺 ${Math.max(...gaps)} 条 —— 待补翻译，现在由英文兜底`);
  } else bad("辅助语种表有多余键:\n      " + thin.join("\n      "));
}

console.log("\n[2] 用到的 slug 都在表里，表里也没有躺着不用的");
const used = new Set();
const files = [];
const walk = (d) => {
  for (const f of fs.readdirSync(d)) {
    const p = path.join(d, f);
    if (fs.statSync(p).isDirectory()) walk(p);
    else if (/\.(ts|tsx)$/.test(f)) files.push(p);
  }
};
walk(UI_SRC);
/**
 * v0.11.0：C# 侧扫的不再是「只有 UISystem 那一个文件」—— 写入通道（WorkshopWrite）与
 * 实拍（DistrictShot）这些新模块自己会发 slug（Notice("WRITE_NO_ID")），
 * 只扫 UISystem 就等于给「新文件里漏配词条」开了一条免检通道。
 */
for (const dir of ["Systems", "Workshop", "Platform", "Bpc"]) {
  const abs = path.join(ROOT, dir);
  if (!fs.existsSync(abs)) continue;
  const walkCs = (d) => {
    for (const f of fs.readdirSync(d)) {
      const p = path.join(d, f);
      if (fs.statSync(p).isDirectory()) walkCs(p);
      else if (/\.cs$/.test(f)) files.push(p);
    }
  };
  walkCs(abs);
}

const stripComments = (s) => s
  .replace(/\/\*[\s\S]*?\*\//g, "")
  .replace(/^\s*\/\/.*$/gm, "")
  .replace(/(^|[^:"'`\\])\/\/[^\n]*/g, "$1");

for (const f of files) {
  const src = stripComments(fs.readFileSync(f, "utf8"));
  for (const m of src.matchAll(/\bt\(\s*"([A-Z][A-Z0-9_]*)"/g)) used.add(m[1]);
  for (const m of src.matchAll(/Toast\(\s*"([A-Z][A-Z0-9_]*)"/g)) used.add(m[1]);
  // C# 那边是拼出来的（"CAT_" + id / "SORT_" + id / "AREA_" + id / "AGO_" + unit.toUpperCase()）
  for (const m of src.matchAll(/"(CAT|DESC|AREA|SORT|AGO|SECTION)_" *\+/g)) {
    const pre = m[1];
    const ids = pre === "CAT" ? CAT_IDS
      : pre === "DESC" ? CAT_IDS.filter((x) => x !== "all")          // 「全部」按作者要求不配定义说明
      : pre === "AREA" ? AREA_IDS
      : pre === "SORT" ? SORT_IDS
      : pre === "SECTION" ? SECTION_IDS                              // 详情页五个分节 + 「空节」
      : ["NOW", "MIN", "HOUR", "DAY", "MONTH", "YEAR"];      // AGO_* 表里用大写档名
    for (const id of ids) used.add(pre + "_" + id);
  }
  // 兜底：任何「全大写常量字符串」只要表里有对应词条，就算被引用到
  //（C# 里 return "ERR_TITLE"; 这种不是 t("...") 形状，但同样是发给前端的 slug）
  for (const m of src.matchAll(/"([A-Z][A-Z0-9_]{2,})"/g)) if (ZH[m[1]]) used.add(m[1]);
}
for (const s of [...used]) if (/_$/.test(s)) used.delete(s);     // "AGO_" 这类拼接前缀本身不是 slug

/**
 * 「服务端回执」那一类 slug：Worker 回一个 slug、客户端原样递到界面上（WorkshopWrite.Notice）。
 * 代码里 grep 不到 Worker 那侧，所以这份清单必须**显式声明**，而不是靠 grep 兜。
 * 客户端自己起的那几个（连不上 / 没有作者编号 / 对象已不在）也归在这里，同一套口径。
 *
 * 为什么允许「没人引用」：这些句子由 Worker 决定发不发。LIKE_DUP 只在有人重复点赞时出现，
 * 跑一遍门禁不可能触发它；把它算成死键删掉，界面就会在下次有人重复点赞时露出裸 slug。
 */
const SERVER_SLUGS = new Set([
  "LIKE_OK", "LIKE_DUP", "LIKE_CAP", "UNLIKE_OK", "UNLIKE_NOTYET",
  "DEL_OK", "DEL_DENIED", "POST_OK", "REPLY_OK", "POST_DEL_OK", "POST_DENIED",
  "POST_EMPTY", "POST_TOO_LONG", "POST_CAP", "POSTLIKE_CAP",
  "WRITE_OK", "WRITE_REJECTED", "WRITE_FAIL", "WRITE_GONE", "WRITE_NO_ID",
]);

const missing = [...used].filter((s) => !ZH[s] && !EN[s]);
if (!missing.length) ok(`前端与 C# 用到的 ${used.size} 个 slug 全部有词条（zh 或 en 兜底）`);
else bad("这些 slug 被引用但表里没有: " + missing.join(", "));
/**
 * v0.11.0：作者定案「这一版先不加多语言」，新句子的**简体中文优先、英文兜底**，
 * 所以「表里没有」的判据从「zh 没有」放宽成「zh 与 en 都没有」——
 * 真正致命的是两条都没有（那种才是裸 slug），只缺 zh 属于「这句显示英文」，是这一轮的预期状态。
 */
const zhOnly = [...used].filter((s) => !ZH[s] && EN[s]);
if (zhOnly.length) console.log("  · 注意：这些引用在简体中文表里没有，会显示英文兜底：" + zhOnly.join(", "));
else ok("简体中文表覆盖全部引用（没有落到英文兜底的）");
const unused = Object.keys(ZH).filter((s) => !used.has(s) && !SERVER_SLUGS.has(s));
if (!unused.length) ok("表里没有躺着没人用的键（服务端回执那一类除外）");
else bad("这些词条没人引用（要么删掉，要么确实是漏接）: " + unused.join(", "));

console.log("\n[2a] 服务端回执 slug 与 worker/README.md 那张表对得上");
/**
 * 写入通道的句子有一半**不是客户端起的**：Worker 回一个 `{ok,slug,…}`，客户端把那个 slug 原样
 * 递到界面上（WorkshopWrite.Notice）。所以代码里 grep 不到它们 —— 上面 [2] 那条「没人引用」
 * 会把它们全部误报成死键，而真正的风险在另一头：**Worker 改了名字，客户端这边词条就成了孤儿**，
 * 玩家看到裸 slug。这里把 worker/README.md 的那张表读进来双向对一遍。
 */
const README = path.join(ROOT, "blueprinthub-workshop", "worker", "README.md");
if (fs.existsSync(README)) {
  const md = fs.readFileSync(README, "utf8");
  const table = new Set([...md.matchAll(/^\|\s*`?([A-Z][A-Z0-9_]{2,})`?\s*\|/gm)].map((m) => m[1]));
  table.delete("slug");
  const notHere = [...table].filter((k) => !ZH[k] && !EN[k]);
  const notThere = [...SERVER_SLUGS].filter((k) => !table.has(k) && !EN[k]);
  if (notHere.length) bad("Worker 会发这些 slug，但客户端没有词条（玩家会看到裸键）: " + notHere.join(", "));
  if (notThere.length) bad("标了「服务端回执」的键不在 Worker 的表里（名字漂了）: " + notThere.join(", "));
  if (!notHere.length && !notThere.length) ok(`Worker 那张表的 ${table.size} 个 slug 客户端全都有词条`);
} else ok("没有 worker/README.md（未部署状态），跳过服务端对表");

console.log("\n[2b] 每一条 toast 都要有词条，而且句子里不许有占位符");
/**
 * toast 是这条链上最容易漏的一段：C# 发一个字符串，前端 `t(slug)` 取不到词就**把裸 slug 印在界面上**，
 * 而且上面 [2] 那条查不到它 —— 「兜底」只在词条存在时才算它被引用，漏配键的 slug 正好隐身。
 * 0.8.0 就是这么抓出两条真问题的：
 *   · `Toast(publish ? "SUBMIT_OK" : "SAVE_DRAFT_OK", "ok")` 两个键十二份表里一份都没有；
 *   · `DUPLOAD_TOO_BIG` / `DUPLOAD_FAIL` 带 {n}/{max}/{err}，而 toast 永远不传参数 → 玩家看到花括号。
 * 所以这里按**括号配平**把整条 Toast(...) 调用取出来（跨行的三元也要吃得到），再逐条查表 + 查占位符。
 */
{
  const csFiles = [];
  const walkCs = (d) => {
    for (const f of fs.readdirSync(d)) {
      const p = path.join(d, f);
      const st = fs.statSync(p);
      if (st.isDirectory()) walkCs(p);
      else if (/\.cs$/.test(f)) csFiles.push(p);
    }
  };
  walkCs(path.join(ROOT, "Systems"));
  walkCs(path.join(ROOT, "Workshop"));
  const toastSlugs = new Map();       // slug -> 出处（文件:行）
  for (const f of csFiles) {
    const src = stripComments(fs.readFileSync(f, "utf8"));
    let i = 0;
    while ((i = src.indexOf("Toast(", i)) >= 0) {
      let depth = 0, j = i + 5;
      for (; j < src.length; j++) {
        if (src[j] === "(") depth++;
        else if (src[j] === ")") { depth--; if (!depth) break; }
      }
      const call = src.slice(i, j + 1);
      const line = src.slice(0, i).split(/\r?\n/).length;
      for (const m of call.matchAll(/"([A-Z][A-Z0-9_]{2,})"/g)) {
        if (!toastSlugs.has(m[1])) toastSlugs.set(m[1], path.relative(ROOT, f).replace(/\\/g, "/") + ":" + line);
      }
      i = j + 1;
    }
  }
  const noLocale = [];
  const leaky = [];
  for (const [slug, where] of toastSlugs) {
    // v0.11.0：判据同样放宽成「zh 或 en 至少有一个」。toast 走的是 BuildPanelMap 那套英文兜底，
    // 只缺 zh 时德语玩家看到英文句子（可发布），两份都缺才是裸 slug（不可发布）。
    if (!ZH[slug] && !EN[slug]) noLocale.push(`${slug}（${where}）`);
    const v = ZH[slug] || EN[slug];
    if (v && /\{\w+\}/.test(v)) leaky.push(`${slug} = 「${v}」（${where}）`);
  }
  const n = toastSlugs.size;
  if (noLocale.length) bad("这些 toast 词条缺失，玩家会看到裸 slug:\n      " + noLocale.join("\n      "));
  if (leaky.length) bad("toast 不传参数，句子里的占位符会原样露出来:\n      " + leaky.join("\n      "));
  if (!noLocale.length && !leaky.length) ok(`${n} 条 toast 全部有词条，且都不带占位符`);
}

console.log("\n[3] 模板占位符只允许已知的几个");
// 0.4.0 的面积一律按 u 讲：m2 / wan / km2 / tilem2 那四个占位符随「㎡ 说法」一起退役，
// 留在白名单里只会让旧写法悄悄过关，所以这里同时是「删过的项目不许回来」的清单。
const ALLOWED = new Set(["u", "tiles", "tileu", "cellm", "n", "total", "max", "key", "path", "err",
  // 0.8.0 需求 11：套用那一屏的两个数（进度 q/m）与落地清点（建筑 o、道路 r、功能区 z）
  "q", "m", "o", "r", "z",
  // 0.5.5 需求 5：地形晕渲那句要的三个数（C# 从蓝图自己的地形节解出来）
  "min", "step", "kb",
  // 0.6.0：第一个**不是数字**的占位符 = 玩家自己的署名。它不是界面文案、不经翻译，
  // 内容由 C# 的 SanitizeNick + ingest-draft 两头校验过（4~48 字、无引号/竖线/反斜杠）才允许上屏。
  "name"]);
const stray = [];
for (const [name, tbl] of ALL_TABLES) {
  for (const [k, v] of Object.entries(tbl)) {
    for (const m of String(v).matchAll(/\{(\w+)\}/g)) if (!ALLOWED.has(m[1])) stray.push(name + ":" + k + "{" + m[1] + "}");
  }
}
if (!stray.length) ok("十二份表里所有 {占位符} 都在允许集合（" + [...ALLOWED].join(", ") + "）");
else bad("未知占位符（C# 不会发这个数）: " + stray.join(", "));

console.log("\n[3b] 词条里的类别/排序 id 必须与 CatalogKit 的 id 表一模一样");
{
  const drift = [];
  for (const k of Object.keys(ZH)) {
    const m = /^(CAT|DESC|SORT)_([a-z][a-z0-9_]*)$/.exec(k);
    if (!m) continue;
    const id = m[2];
    if (m[1] === "CAT" && !CAT_IDS.includes(id)) drift.push(k + "（CatalogKit.CategoryIds 里没有 " + id + "）");
    if (m[1] === "DESC" && !CAT_IDS.filter((x) => x !== "all").includes(id)) drift.push(k + "（这是个没有对应类别的定义）");
    if (m[1] === "SORT" && !SORT_IDS.includes(id)) drift.push(k + "（CatalogKit.SortIds 里没有 " + id + "）");
  }
  for (const id of CAT_IDS) if (!ZH["CAT_" + id]) drift.push("CAT_" + id + "（词条缺失）");
  for (const id of SORT_IDS) if (!ZH["SORT_" + id]) drift.push("SORT_" + id + "（词条缺失）");
  if (!drift.length) ok(`CAT_/DESC_/SORT_ 与 id 表互相对得上（类别 ${CAT_IDS.length} · 排序 ${SORT_IDS.length}）`);
  else bad("词条与 id 表漂移: " + drift.join(", "));
}

console.log("\n[3c] 需求 9：两页同一个字段必须用同一个词");
{
  // 作者原话（需求 9）：「蓝图界面展示的信息和上传界面的对一下，保持一致。」
  // 「一致」不只是**值**一致，**标签**也得一致 —— 否则玩家看到上传时叫「区域名称」、详情页叫「原市辖区」，
  // 会以为那是两个不同的东西（0.13.0 之后一直是这样，直到 0.13.8 才发现）。
  // 将来再出现这种成对的键，往 PAIRS 里加一行就行。
  // 每一对 = 「上传页用的键」「详情页用的键」，同语义就必须同词。
  const PAIRS = [
    ["DUPLOAD_DISTRICT", "DETAIL_DISTRICT"],
    ["AREA_TITLE", "DETAIL_SIZE"],
  ];
  const TABLES = [["zh-HANS", "PanelZh"], ["zh-HANT", "PanelZhTw"], ["en-US", "PanelEn"],
    ["de-DE", "PanelDe"], ["es-ES", "PanelEs"], ["fr-FR", "PanelFr"], ["it-IT", "PanelIt"],
    ["ja-JP", "PanelJa"], ["ko-KR", "PanelKo"], ["pl-PL", "PanelPl"], ["pt-BR", "PanelPtBr"], ["ru-RU", "PanelRu"]];
  const drift = [];
  for (const [lang, fn] of TABLES) {
    let d;
    try { d = tableOf(fn); } catch (e) { continue; }
    for (const [a, b] of PAIRS) {
      if (!(a in d) || !(b in d)) { drift.push(lang + "：" + a + "/" + b + " 缺键"); continue; }
      if (d[a] !== d[b]) drift.push(lang + "：「" + d[a] + "」≠「" + d[b] + "」");
    }
  }
  if (!drift.length) ok("两页同名语义逐语言同文（" + PAIRS.map((x) => x.join("=")).join(" · ") + "）");
  else bad("两页同一个字段用了不同的词: " + drift.join("; "));
}

console.log("\n[4] 前端不许硬编码玩家可见文案");
// 假名 + 中日韩统一表文 + 扩展 A + 兼容表文（\u 转义写死，避免源码里出现裸字符被编辑器改坏）
const CJK = /[぀-ヿ㐀-䶿一-鿿豈-﫿]/
const hard = [];
for (const f of files) {
  const rel = path.relative(ROOT, f).replace(/\\/g, "/");
  if (!rel.startsWith("UI/src/")) continue;        // C# 侧的中文全是日志，不进词典
  if (/styles\.ts$/.test(rel)) continue;           // 样式里没有文案
  const code = stripComments(fs.readFileSync(f, "utf8"));
  const ls = code.split(/\r?\n/);
  for (let i = 0; i < ls.length; i++) {
    const l = ls[i];
    if (/console\.(log|warn|error|info)/.test(l)) continue;
    const m = l.match(/(["'`])([^"'`\n]*)\1/);
    if (m && CJK.test(m[2])) hard.push(rel + ":" + (i + 1) + ": " + m[2].slice(0, 24));
  }
}
if (!hard.length) ok("UI/src 里没有硬编码的中文句子（全部走 t(slug)）");
else bad("这些地方出现了成品文案，请改成词条:\n      " + hard.join("\n      "));

console.log("\n[5] 选项页词条引用的属性真实存在");
const setting = fs.readFileSync(path.join(ROOT, "Setting.cs"), "utf8");
for (const prop of ["PanelOpacitySlider", "TogglePanelBinding", "AboutVersion", "AboutAuthor", "LinkKofi", "LinkForum", "LinkRainbow"]) {
  if (!new RegExp("public\\s+\\S+\\s+" + prop + "\\b").test(setting))
    bad("Locale.cs 给 " + prop + " 配了词，Setting.cs 却没有这个属性");
}
ok("选项页 7 个属性的词条与属性名对得上");

console.log("\n[6] 版本号三处必须一模一样");
// 游戏里看到的（UI/mod.json）、面板顶栏看到的（kVersion）、工坊页看到的（PublishConfiguration ModVersion）
// 三个数一旦漂移，玩家报「我这是 0.4.0 啊」而日志里是 0.3.1，排查直接废掉一半。
{
  const mod = fs.readFileSync(path.join(ROOT, "BlueprintHubMod.cs"), "utf8");
  const uiMod = fs.readFileSync(path.join(ROOT, "UI", "mod.json"), "utf8");
  const pub = fs.readFileSync(path.join(ROOT, "Properties", "PublishConfiguration.xml"), "utf8");
  const k = (mod.match(/kVersion\s*=\s*"([^"]+)"/) || [])[1] || "";
  const u = (uiMod.match(/"version"\s*:\s*"([^"]+)"/) || [])[1] || "";
  const p = (pub.match(/<ModVersion Value="([^"]*)"/) || [])[1] || "";
  if (k && k === u && k === p) ok(`三处都是 ${k}`);
  else bad(`版本漂移：kVersion=${k} / UI/mod.json=${u} / PublishConfiguration=${p}`);
}

console.log("\n[7] PublishConfiguration.xml 必须是**真的**能解析的 XML");
// 上面那条 [6] 是正则取值的，XML 坏了它照样绿 —— 0.5.0 那条更新日志里有个裸 & 和两个裸 <，
// 一路带病进了仓库，直到 0.7.0 真要发布时才炸：ModPublisher 只丢一句
// "ReturnCodeException ... 在 Binder`1.ParseConfig"，看不出根因是属性值里的一个字符。
// 属性值里合法的写法只有 &lt; &amp; &quot; &#xA;，出现裸 < 或裸 & 就是解析失败。
{
  const pub = fs.readFileSync(path.join(ROOT, "Properties", "PublishConfiguration.xml"), "utf8");
  const badChars = [];
  for (const mm of pub.matchAll(/Value="([^"]*)"/g)) {
    const v = mm[1];
    const lt = v.indexOf("<");
    if (lt >= 0) badChars.push("属性值里有裸 <：…" + v.slice(Math.max(0, lt - 24), lt + 24) + "…");
    for (const am of v.matchAll(/&(?!(?:amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);)/g))
      badChars.push("属性值里有裸 &：…" + v.slice(Math.max(0, am.index - 24), am.index + 24) + "…");
  }
  // 标签也得配平（ModConfiguration 根元素在不在、有没有少个斜杠）
  const open = (pub.match(/<ModConfiguration\b/g) || []).length;
  const close = (pub.match(/<\/ModConfiguration>/g) || []).length;
  if (open !== 1 || close !== 1) badChars.push(`根元素配平不对：<ModConfiguration> ${open} 个 / 闭合 ${close} 个`);
  if (!badChars.length) ok("属性值里没有裸 < 与裸 &，根元素配平（ModPublisher 能解析）");
  else bad("PublishConfiguration.xml 解析不了：\n      " + badChars.join("\n      "));
}

console.log("\n" + (fail.length ? "✗ 文案门禁未过：" + fail.length + " 条" : "✓ 文案门禁全绿"));
process.exit(fail.length ? 1 : 0);
