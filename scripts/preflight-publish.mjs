#!/usr/bin/env node
/**
 * 发布前门禁（v0.13.0 起）：
 *   node scripts/preflight-publish.mjs                 # 体检当前 PublishConfiguration.xml
 *   node scripts/preflight-publish.mjs --expect-private # 还要求 AccessLevel=Private（本轮的红线）
 *
 * 为什么要有它（每一条都是踩过或差一步踩到的）：
 *  ① **`<ModId>` 丢了 = 重复上架**。发布器把缺 ModId 的配置当「首发」，会给同一个模组造第二个条目，
 *     而且不可逆（PublishNewMod 没有 dry-run）。这一条排第一个。
 *  ② **版本号必须比上一个快照大**。同一个版本号重发，线上会出现两个同号版本，玩家分不清哪个是新的。
 *  ③ **ChangeLog 只能写当前版本一节**，且首行要以这个版本号开头 —— 平台的更新日志按版本分块显示，
 *     粘了两节进去，玩家会以为这一版干了上一版的事。
 *  ④ **`<Thumbnail>` / `<Screenshot>` 指向的文件就是发布物**：文件不存在时发布器**不报错**，
 *     静默换成 Colossal 官方占位图（线上封面突然变默认图，就是这么来的）。
 *  ⑤ **素材单图 ≤ 2.1 MB**（平台限制，超了整次发布失败或者被裁）。
 *  ⑥ **XML 必须真的能解析**（裸 & / 裸 < 会让发布器在最后一步失败）。
 *
 * 只读：不改任何文件、不联网、不发布。跑一次 < 1 秒，所以每次发布前都该跑。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const CFG = path.join(ROOT, "Properties", "PublishConfiguration.xml");
const args = process.argv.slice(2);
const wantPrivate = args.includes("--expect-private");
/** 刚发完就跑体检时允许「本地快照 == 当前版本」（那说明它已经发出去了）。 */
const allowReleased = args.includes("--allow-released");

const fails = [];
const oks = [];
const ok = (m) => oks.push(m);
const bad = (m) => fails.push(m);

if (!fs.existsSync(CFG)) { console.error("✗ 找不到 " + CFG); process.exit(1); }
const xml = fs.readFileSync(CFG, "utf8");
/** 取一个属性值（配置里全是 <Tag Value="…" /> 的形状）。 */
const attr = (tag) => {
  const m = new RegExp("<" + tag + "\\s+Value=\"([^\"]*)\"", "i").exec(xml);
  return m ? m[1] : "";
};

// ---------- ① ModId ----------
const modId = attr("ModId").trim();
if (!modId) bad("① `<ModId>` 是空的 —— 发布器会把它当**首发**，给同一个模组造第二个条目（不可逆）。填回 162361。");
else if (!/^\d+$/.test(modId)) bad("① `<ModId>` 不是纯数字：" + modId);
else ok("① ModId = " + modId);

// ---------- ② 版本号要比上一个快照大 ----------
const ver = attr("ModVersion").trim();
if (!/^\d+\.\d+\.\d+$/.test(ver)) bad("② `<ModVersion>` 不是 x.y.z：" + JSON.stringify(ver));
else {
  const rel = path.join(ROOT, "releases");
  const seen = fs.existsSync(rel)
    ? fs.readdirSync(rel).filter((d) => /^\d+\.\d+\.\d+$/.test(d)).sort((a, b) => cmpVer(a, b))
    : [];
  const last = seen.length ? seen[seen.length - 1] : "";
  if (!last) ok("② 版本号 " + ver + "（还没有任何本地快照，无法比较）");
  else if (cmpVer(ver, last) > 0) ok("② 版本号 " + ver + " > 上一个快照 " + last);
  else if (cmpVer(ver, last) === 0 && allowReleased) ok("② 版本号 " + ver + " == 最新快照（--allow-released：已经发过了）");
  else if (cmpVer(ver, last) === 0) bad("② 版本号 " + ver + " 已经有本地快照 = 这一版已经发过；要再发请先抬版本号（同一个号重发会让线上出现两个同号版本）。");
  else bad("② 版本号 " + ver + " 比上一个快照 " + last + " **还小**。");
}

// ---------- ③ ChangeLog ----------
const change = attr("ChangeLog");
if (!change) bad("③ `<ChangeLog>` 是空的（玩家在更新历史里看不到这一版做了什么）。");
else {
  // 配置里的行首惯例是「v0.13.4 …」，比对前先把可选的 v 去掉 —— 第一版漏了这一条，
  // 明明对的行被判成「不是当前版本」（自己写的门禁自己踩）。
  const stripV = (x) => x.replace(/^v/i, "");
  const first = stripV(change.split("\n")[0].trim());
  if (!first.startsWith(ver)) bad("③ ChangeLog 首行不是以 " + ver + " 开头（实为：" + first.slice(0, 24) + "…）");
  else ok("③ ChangeLog 首行 = 当前版本");
  // 只许当前版本一节：出现**别的**版本号开头的行，说明历史被粘回来了
  const stray = change.split("\n").filter((ln) => {
    const t = ln.trim();
    return /^v?\d+\.\d+\.\d+/.test(t) && !stripV(t).startsWith(ver);
  });
  if (stray.length) bad("③ ChangeLog 里还粘着别的版本行（" + stray.length + " 行）：" + stray[0].trim().slice(0, 40));
  else ok("③ ChangeLog 只有当前版本一节");
  if (change.length > 5000) bad("③ ChangeLog " + change.length + " 字，超平台 5000 上限");
  else ok("③ ChangeLog 长度 " + change.length + " / 5000");
}

// ---------- ④⑤ 素材 ----------
const MAX_IMG = Math.round(2.1 * 1024 * 1024);
const checkImage = (tag, label) => {
  const relPath = attr(tag);
  if (!relPath) { ok("④ 没有 " + label + "（平台会用默认图）"); return; }
  const abs = path.join(ROOT, relPath.replace(/\\/g, "/"));
  if (!fs.existsSync(abs)) { bad("④ `" + label + "` 指向的文件不存在：" + relPath + "（发布器**不报错**，静默换成官方占位图）"); return; }
  const size = fs.statSync(abs).size;
  if (size > MAX_IMG) bad("⑤ " + label + " " + Math.round(size / 1024) + " KB，超平台单图 2.1 MB");
  else ok("④⑤ " + label + " 存在，" + Math.round(size / 1024) + " KB");
};
checkImage("Thumbnail", "封面");
for (const m of xml.matchAll(/<Screenshot\s+Value="([^"]*)"/gi)) {
  const abs = path.join(ROOT, m[1].replace(/\\/g, "/"));
  if (!fs.existsSync(abs)) bad("④ `<Screenshot>` 指向的文件不存在：" + m[1]);
  else ok("④ 截图存在：" + m[1]);
}

// ---------- ⑥ XML 能解析 ----------
// 只做「没有裸 & 与裸 <、标签配平」这三件 —— 真正的解析交给发布器，这里只拦最常见的手滑。
const body = xml.replace(/<!--[\s\S]*?-->/g, "");
const stray = body.replace(/&(amp|lt|gt|quot|apos|#\d+|#x[0-9a-fA-F]+);/g, "").match(/&/);
if (stray) bad("⑥ XML 里有裸 `&`（写成 &amp;）");
const badLt = /<(?![A-Za-z/!?])/.test(body);
if (badLt) bad("⑥ XML 里有裸 `<` 或没闭合的标签");
const opens = (body.match(/<[A-Za-z][^>]*[^/]>/g) || []).length;
const closes = (body.match(/<\/[A-Za-z][^>]*>/g) || []).length;
if (opens !== closes) bad("⑥ 标签开合数不一致（open " + opens + " / close " + closes + "）");
else ok("⑥ XML 形状可解析（标签配平 " + opens + " 对）");

// ---------- AccessLevel ----------
const access = attr("AccessLevel");
if (wantPrivate && access !== "Private") bad("AccessLevel=" + access + "，本轮要求 **Private**");
else ok("AccessLevel=" + (access || "(空)"));

// ---------- 报账 ----------
console.log("发布前体检：" + CFG.replace(ROOT, "."));
for (const m of oks) console.log("  ✓ " + m);
for (const m of fails) console.log("  ✗ " + m);
if (fails.length) {
  console.log("\n✗ 体检未过（" + fails.length + " 条）—— 先修这几条再发布。");
  process.exit(1);
}
console.log("\n✓ 体检通过（" + oks.length + " 项）。可以走了。");

function cmpVer(a, b) {
  const pa = a.split(".").map(Number), pb = b.split(".").map(Number);
  for (let i = 0; i < 3; i++) if ((pa[i] || 0) !== (pb[i] || 0)) return (pa[i] || 0) - (pb[i] || 0);
  return 0;
}
