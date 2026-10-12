#!/usr/bin/env node
/**
 * 字形门禁（v0.10.0 需求 9「文字方块」的机器判据）
 *
 * 为什么需要这一份：作者实机截图里有点名的「文字方块」。预览台是 Chrome，装的是系统字体（雅黑 / Noto），
 * 什么符号都画得出来 —— 于是「预览里好看」对游戏里的 tofu **一分钱证据都没有**。游戏用的是 Cohtml 的
 * **逐字符回退链**，链条由游戏自己的 index.css 定死（本机实测，zh-HANS 那条）：
 *   Overpass, "Noto Sans", "Noto Sans KR", "Noto Sans JP", "Noto Sans SC", "Noto Sans TC",
 *   "Noto Sans Thai", "Noto Sans Hebrew", "Noto Sans Arabic", "Noto Sans Bengali", "Noto Sans Devanagari"
 * 一个字符只要**这条链上任意一份字体有它的 cmap 映射**就能画出来；一份都没有 = 玩家看到方块。
 *
 * 所以这里做的事很直白：把 Locale.cs（以及 UI/src 里的字面量）里出现的每一个非 ASCII 字符，
 * 拿去这些 ttf 的 cmap 里查一遍。查不到就红。
 *
 * 用法：
 *   node tools/check-glyphs.mjs
 *   node tools/check-glyphs.mjs --fonts "<游戏目录>\\Cities2_Data\\Content\\Game\\UI\\Fonts"
 *   BPH_UI_FONTS=<同一目录> node tools/check-glyphs.mjs
 *
 * 退出码：0 全绿；1 有画不出来的字符；2 字体目录找不到（**这种情况不算通过**，别当绿）。
 */
import fs from "node:fs";
import path from "node:path";
import os from "node:os";

const ROOT = path.resolve(import.meta.dirname, "..");
const args = process.argv.slice(2);
const argFonts = (args.find((a) => a.startsWith("--fonts=")) || "").slice(8);

// 默认按本机游戏目录找；找不到再试常见的其它盘符。
const CANDIDATES = [
  argFonts,
  process.env.BPH_UI_FONTS || "",
  "F:\\SteamLibrary\\steamapps\\common\\Cities Skylines II\\Cities2_Data\\Content\\Game\\UI\\Fonts",
  "D:\\SteamLibrary\\steamapps\\common\\Cities Skylines II\\Cities2_Data\\Content\\Game\\UI\\Fonts",
  "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Cities Skylines II\\Cities2_Data\\Content\\Game\\UI\\Fonts",
].filter(Boolean);

let FONT_DIR = CANDIDATES.find((d) => { try { return fs.statSync(d).isDirectory(); } catch { return false; } });

// 游戏 UI 真正会用的那几份（回退链里的名字，Regular + Bold 都收：粗体是另一份 cmap）
const CHAIN = [
  "Overpass-Regular.ttf", "Overpass-Bold.ttf",
  "NotoSans-Regular.ttf", "NotoSans-Bold.ttf",
  "NotoSansKR-Regular.ttf", "NotoSansKR-Bold.ttf",
  "NotoSansJP-Regular.ttf", "NotoSansJP-Bold.ttf",
  "NotoSansSC-Regular.ttf", "NotoSansSC-Bold.ttf",
  "NotoSansTC-Regular.ttf", "NotoSansTC-Bold.ttf",
  "NotoSansThai.ttf", "NotoSansHebrew.ttf", "NotoSansArabic.ttf",
  "NotoSansBengali.ttf", "NotoSansDevanagari.ttf",
];

// ---------------- 最小 TTF cmap 读取 ----------------
// 只读 sfnt 头 + table 目录 + cmap；不引第三方字体库（预览台那条「依赖只用得上的」规矩）。
function readCmap(file) {
  const buf = fs.readFileSync(file);
  const dv = new DataView(buf.buffer, buf.byteOffset, buf.byteLength);
  const u16 = (o) => dv.getUint16(o, false);
  const u32 = (o) => dv.getUint32(o, false);
  let numTables;
  try { numTables = u16(4); } catch { return null; }
  let cmapOff = -1;
  for (let i = 0; i < numTables; i++) {
    const rec = 12 + i * 16;
    const tag = String.fromCharCode(buf[rec], buf[rec + 1], buf[rec + 2], buf[rec + 3]);
    if (tag === "cmap") { cmapOff = u32(rec + 8); break; }
  }
  if (cmapOff < 0) return null;
  const n = u16(cmapOff + 2);
  const set = new Set();
  for (let i = 0; i < n; i++) {
    const rec = cmapOff + 4 + i * 8;
    const platform = u16(rec);
    const off = u32(rec + 4);
    // 只吃 Unicode 侧的子表：platform 0（Unicode）与 platform 3（Windows，enc 1=BMP / 10=UCS-4）
    if (platform !== 0 && platform !== 3) continue;
    const sub = cmapOff + off;
    const fmt = u16(sub);
    if (fmt === 4) readFmt4(sub, set, u16, u32);
    else if (fmt === 12) readFmt12(sub, set, u16, u32);
  }
  return set.size ? set : null;
}

function readFmt4(sub, set, u16) {
  const segX2 = u16(sub + 6);
  const seg = segX2 / 2;
  const ends = sub + 14;
  const starts = ends + segX2 + 2;
  const deltas = starts + segX2;
  const ranges = deltas + segX2;
  for (let i = 0; i < seg; i++) {
    const end = u16(ends + i * 2);
    const start = u16(starts + i * 2);
    if (end === 0xffff && start === 0xffff) continue;         // 收尾那段
    const delta = u16(deltas + i * 2);
    const ro = u16(ranges + i * 2);
    for (let c = start; c <= end; c++) {
      let g;
      if (ro === 0) g = (c + delta) & 0xffff;
      else {
        const p = ranges + i * 2 + ro + (c - start) * 2;
        const gRaw = u16(p);
        g = gRaw === 0 ? 0 : (gRaw + delta) & 0xffff;
      }
      if (g !== 0) set.add(c);
    }
  }
}

function readFmt12(sub, set, u16, u32) {
  const groups = u32(sub + 12);
  for (let i = 0; i < groups; i++) {
    const g = sub + 16 + i * 12;
    const start = u32(g), end = u32(g + 4);
    if (end < start) continue;
    if (end - start > 0x10000) {                              // 整段压进去会吃掉几万个数，按段标记即可
      set.add(RANGE_TAG + start + "-" + end);
      continue;
    }
    for (let c = start; c <= end; c++) set.add(c);
  }
}
const RANGE_TAG = "R:";

function covers(set, cp) {
  if (set.has(cp)) return true;
  for (const v of set) {                                      // format 12 的整段
    if (typeof v !== "string") continue;
    const m = /^R:(\d+)-(\d+)$/.exec(v);
    if (m && cp >= +m[1] && cp <= +m[2]) return true;
  }
  return false;
}

// ---------------- 被检文本 ----------------
const literalsOf = (src, re) => {
  const out = [];
  let m;
  while ((m = re.exec(src))) out.push(m[0]);
  return out;
};

function collect() {
  // C# 字符串字面量（Locale.cs 的 12 份表全是它；注释里的中文不会被算进来，因为注释先整段抹掉）
  const stripComments = (s) => s.replace(/\/\*[\s\S]*?\*\//g, "").replace(/^\s*\/\/.*$/gm, "");
  const cs = stripComments(fs.readFileSync(path.join(ROOT, "Locale.cs"), "utf8"));
  const csLits = literalsOf(cs, /"(?:[^"\\\n]|\\.)*"/g).map((t) => t.slice(1, -1));

  // 前端与 CSS：单引号 / 双引号 / 反引号里的字面量（模板里的 ${} 不参与，只是符号检查）
  const tsLits = [];
  const files = [];
  for (const f of fs.readdirSync(path.join(ROOT, "UI/src"))) {
    if (/^(styles\.ts|.*\.(tsx|ts))$/.test(f)) files.push(path.join("UI/src", f));
  }
  for (const rel of files) {
    const src = stripComments(fs.readFileSync(path.join(ROOT, rel), "utf8"));
    for (const t of literalsOf(src, /"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\.)*`/g)) {
      tsLits.push(t.slice(1, -1));
    }
  }
  return { csLits, tsLits };
}

// ---------------- 主流程 ----------------
if (!FONT_DIR) {
  console.error("✗ 找不到游戏 UI 字体目录（试过的路径如下）—— 这一条**不算通过**：");
  for (const c of CANDIDATES) console.error("   " + c);
  console.error("  设 BPH_UI_FONTS=<...\\Cities2_Data\\Content\\Game\\UI\\Fonts> 或 --fonts=<同一目录> 再跑。");
  process.exit(2);
}

const chain = [];
for (const name of CHAIN) {
  const p = path.join(FONT_DIR, name);
  if (!fs.existsSync(p)) continue;                            // 少一份不影响判断（链上别的还在）
  const set = readCmap(p);
  if (set) chain.push({ name, set });
}
if (chain.length === 0) {
  console.error("✗ 字体目录里一份 cmap 都没读出来：" + FONT_DIR + " —— 不算通过");
  process.exit(2);
}

// 手查工具：`--probe=→✓㎡…` 逐字符报「哪几份字体画得出」，写新文案之前先问一句，别等实机发现方块。
const probe = (args.find((a) => a.startsWith("--probe=")) || "").slice(8);
if (probe) {
  for (const ch of probe) {
    const cp = ch.codePointAt(0);
    if (cp < 0x80) continue;
    const hit = chain.filter((f) => covers(f.set, cp)).map((f) => f.name.replace(/\.ttf$/, ""));
    console.log(JSON.stringify(ch) + "  U+" + cp.toString(16).toUpperCase().padStart(4, "0") +
      "  " + (hit.length ? "✓ " + hit.slice(0, 3).join(",") + (hit.length > 3 ? " …共" + hit.length : "") : "✗ 全链都没有 = 方块"));
  }
  process.exit(0);
}

const { csLits, tsLits } = collect();

const missing = new Map();        // codepoint -> {count, where}
const count = (lit, where) => {
  for (const ch of lit) {
    const cp = ch.codePointAt(0);
    if (cp < 0x80) {
      // ASCII 一律认为能画（真出问题的话是别的事）；但控制字符与 DEL 是另一回事：那是「脏字符串」不是字形
      // 水平制表 / 换行 / 回车不算脏：模板字符串（CSS 那一整块）里到处都是。
      if (cp < 0x20 && cp !== 0x09 && cp !== 0x0a && cp !== 0x0d || cp === 0x7f) {
        const k = "ctl:U+" + cp.toString(16).toUpperCase().padStart(4, "0");
        if (!missing.has(k)) missing.set(k, { cp: -1, ch, where: new Set(), n: 0 });
        missing.get(k).where.add(where); missing.get(k).n++;
      }
      continue;
    }
    let ok = false;
    for (const f of chain) if (covers(f.set, cp)) { ok = true; break; }
    if (ok) continue;
    const k = "U+" + cp.toString(16).toUpperCase().padStart(4, "0");
    if (!missing.has(k)) missing.set(k, { cp, ch, where: new Set(), n: 0 });
    missing.get(k).where.add(where); missing.get(k).n++;
  }
};
for (const l of csLits) count(l, "Locale.cs");
for (const l of tsLits) count(l, "UI/src");

console.log(`字形门禁：字体 ${chain.length} 份（回退链，逐字符）· 文本 Locale.cs ${csLits.length} 条字面量 + UI/src ${tsLits.length} 条`);
if (missing.size === 0) {
  console.log("✓ 玩家可见文案里的每一个字符，游戏 UI 的字体回退链都画得出来");
  process.exit(0);
}
console.log("✗ 这些字符在游戏的 11 份回退字体里**都没有 cmap** = 玩家看到的是方块：");
for (const [k, v] of [...missing.entries()].sort((a, b) => b[1].n - a[1].n)) {
  const sample = v.cp < 0 ? "（控制字符，不是字形问题：清洗它）" : "「" + v.ch + "」";
  console.log(`   ${k} ${sample} 出现 ${v.n} 次 @ ${[...v.where].join(" / ")}`);
}
process.exit(1);
