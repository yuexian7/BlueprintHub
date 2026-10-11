#!/usr/bin/env node
/**
 * 把模组导出的草稿搬进工坊仓库（M3 的最后一米）：
 *   node scripts/ingest-draft.mjs --latest                 # 草稿箱里最新那一张
 *   node scripts/ingest-draft.mjs "<草稿目录>"              # 指定一张（面板上「选中路径」复制出来的就是它）
 *   node scripts/ingest-draft.mjs --profile-only           # 只发布待发的署名档，不动蓝图（改完昵称想立刻上工坊就用这条）
 *   node scripts/ingest-draft.mjs --latest --dry-run       # 只说会做什么，不落盘
 *
 * 为什么要这个脚本：游戏里点「生成蓝图」只到**本机草稿箱**为止 —— 模组拿不到任何写仓库的凭据
 * （这是有意的：客户端里不许藏能写公共仓库的 token）。投递这一步由作者本人做完，
 * 这个脚本负责把「复制 meta / 复制 blob / 建 stats / 重建 catalog」四步钉成一条命令，
 * 并在搬运前后各校验一次内容哈希，避免手复制把 sha16 与文件对不上这种脏数据带进库。
 *
 * 它**只往工坊仓库里写**，且只写五类路径（blueprints/ blob/ stats/ catalog/ profiles/）；
 * 不 git add / commit / push（提交与发布是人的决定）。
 * 环境变量 BLUEPRINTHUB_WORKSHOP 指工坊仓库位置（默认 <模组根>/blueprinthub-workshop，仓库已迁入模组目录内）。
 */
import crypto from "node:crypto";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const MOD_ROOT = path.join(HERE, "..");
// path.resolve 过一遍：环境变量里常混着 / 与 \（Git Bash 传出来的就是混合分隔符），
// 不归一化的话下面那句「目标必须在仓库内」的前缀比对会假报警，把合法路径当成越界。
const WS = path.resolve(process.env.BLUEPRINTHUB_WORKSHOP || path.resolve(MOD_ROOT, "blueprinthub-workshop"));
const DRAFTS = path.resolve(process.env.BPH_DRAFTS || path.join(
  os.homedir(), "AppData", "LocalLow", "Colossal Order", "Cities Skylines II",
  "ModsData", "BlueprintHub", "drafts"));

const args = process.argv.slice(2);
const DRY = args.includes("--dry-run");
const NO_BUILD = args.includes("--no-build");
const PROFILE_ONLY = args.includes("--profile-only");
const byName = (n) => { const i = args.indexOf(n); return i > 0 ? args[i + 1] : ""; };

const BP_ID = /^b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}-[0-9a-f]{16}$/;
const HEX16 = /^[0-9a-f]{16}$/;
const SECTIONS = ["terrain", "nets", "objects", "zones", "areas"];
const MAX_SECTION_BYTES = 90 * 1024 * 1024;      // 与 schema 的 sections.bytes 上限一致

const fail = (msg) => { console.error("✗ " + msg); process.exit(1); };
const sha16 = (buf) => crypto.createHash("sha256").update(buf).digest("hex").slice(0, 16);
const put = (file, buf) => {
  const abs = path.join(WS, file);
  if (!abs.startsWith(WS + path.sep)) fail("目标路径跑到了仓库外面：" + file);
  if (DRY) { console.log("  · 将写入 " + file + "（" + buf.length + " B）"); return; }
  fs.mkdirSync(path.dirname(abs), { recursive: true });
  fs.writeFileSync(abs, buf);
  console.log("  ✓ " + file + "（" + buf.length + " B）");
};

// ---------- 署名档（0.6.0）：客户端里不许藏能写公共仓库的凭据，所以「昵称上服务器」走的还是
// 作者搬运这条路 —— 游戏里改昵称只写本机 state/nickname-pending.json，这里把它发布成
// profiles/<作者键>.json（跨用户可读：三个镜像都服务它），然后消费掉待发布档。
// 「等下一张蓝图」只是顺路，不是必须：想现在就发，跑 `--profile-only`（同一套判据、同一条校验）。
const STATE = path.resolve(process.env.BPH_STATE || path.join(
  os.homedir(), "AppData", "LocalLow", "Colossal Order", "Cities Skylines II",
  "ModsData", "BlueprintHub", "state"));
const PEND_FILE = path.join(STATE, "nickname-pending.json");

/** 发布待发的署名档。返回 "written" / "skipped"（脏档：不写也不消费，下次还会再试）/ "absent"。 */
function publishPendingProfile(draftAuthorId) {
  if (!fs.existsSync(PEND_FILE)) return "absent";
  let pend = null;
  try { pend = JSON.parse(fs.readFileSync(PEND_FILE, "utf8")); } catch (e) { pend = null; }
  const key = String((pend && pend.authorKey) || "");
  // 与模组 UploadService.SanitizeNick/CheckNick、工坊 build-catalog 的 profiles 校验**同一套判据**（0.8.0 需求 8）：
  // 只留英文字母、数字、空格、点、下划线、连字符，首字符必须是字母，4~48 位。
  // 为什么署名要限英文：默认头像是「纯色底 + 名字首字母大写」，非拉丁文字取不出那个首字母，
  // 头像会在所有玩家的面板上变成空白块。名字是本机自己写的，但头像是 everyone 看的。
  const name = String((pend && pend.name) || "").replace(/[^A-Za-z0-9 ._-]/g, "").trim();
  if (!HEX16.test(key)) { console.log("· 待发布署名档的作者键不合法，跳过（待发布档留着，下次再试）：" + key); return "skipped"; }
  if (name.length < 4 || name.length > 48) { console.log("· 待发布署名长度不合法（4~48），跳过（待发布档留着）"); return "skipped"; }
  if (!/^[A-Za-z]/.test(name)) { console.log("· 待发布署名不是以英文字母开头，跳过（头像取首字母，这条不能松）"); return "skipped"; }
  if (draftAuthorId && key !== draftAuthorId) console.log("· 注意：待发布署名的用户ID 与本张草稿的作者不是同一个键（换过机器？）");
  put("profiles/" + key + ".json", Buffer.from(JSON.stringify({
    schemaVersion: 1, authorKey: key, name: name,
    savedAt: String((pend && pend.savedAt) || ""),
    publishedAt: new Date().toISOString().replace(/\.\d+Z$/, "Z"),
  }, null, 2) + "\n"));
  if (!DRY) { fs.rmSync(PEND_FILE, { force: true }); console.log("  ✓ 待发布档已消费：" + PEND_FILE); }
  return "written";
}

const gitHint = (paths, what, extra) => {
  console.log("\n下一步（提交与发布由你自己做，脚本不碰 git）：");
  console.log("  cd " + WS);
  console.log("  git add " + paths + " && git commit -m \"" + what + "\"");
  console.log("  git push        # 推上去几分钟后三个镜像就能读到" + (extra || ""));
};

if (PROFILE_ONLY) {
  if (!fs.existsSync(path.join(WS, "tools", "build-catalog.mjs")))
    fail("找不到工坊仓库：" + WS + "\n  设一下环境变量 BLUEPRINTHUB_WORKSHOP 指向 blueprinthub-workshop 目录。");
  console.log((DRY ? "预演：只发布署名档 " : "只发布署名档 ") + PEND_FILE);
  const r = publishPendingProfile(null);
  if (r === "absent") { console.log("· 没有待发布的署名档（" + PEND_FILE + " 不存在）—— 什么都没做"); process.exit(0); }
  if (r !== "written") fail("待发布档不合格：没发布、也没消费掉（" + PEND_FILE + "）");
  if (DRY) { console.log("\n（--dry-run：什么都没写）"); process.exit(0); }
  // 署名是**身份层**：catalog 每张卡片的 authorName 与 search.json 都从它解析，所以改完名必须重建索引，
  // 否则旧蓝图还顶着旧名字（工坊的 --check 会因为 index.authors 对不上而红，这里是把那条路走通）
  const run = spawnSync(process.execPath, ["tools/build-catalog.mjs"], { cwd: WS, encoding: "utf8" });
  console.log(((run.stdout || "") + (run.stderr || "")).trim());
  if (run.status !== 0) fail("署名档没通过工坊校验或索引没重建成功：文件已写进仓库，先修数据再提交");
  gitHint("profiles catalog", "nickname: 更新署名档（全部蓝图的显示名一起改）");
  console.log("玩家那边：面板下次打开个人页就会重读（本地 5 分钟限流 + CDN 缓存，实际几分钟到十几分钟）。");
  process.exit(0);
}

// ---------- 1. 定位草稿 ----------
let dir = args.find((a) => !a.startsWith("--")) || "";
if (args.includes("--latest") || !dir) {
  if (!fs.existsSync(DRAFTS)) fail("草稿箱不存在：" + DRAFTS + "\n  先在进游戏里对着市辖区点一次「生成蓝图」。");
  const subs = fs.readdirSync(DRAFTS, { withFileTypes: true }).filter((e) => e.isDirectory())
    .map((e) => ({ p: path.join(DRAFTS, e.name), t: fs.statSync(path.join(DRAFTS, e.name)).mtimeMs }))
    .sort((a, b) => b.t - a.t);
  if (!subs.length) fail("草稿箱是空的：" + DRAFTS);
  dir = subs[0].p;
  console.log("取最新草稿：" + dir + "（共 " + subs.length + " 张）");
}
dir = path.resolve(dir);
if (!fs.existsSync(path.join(dir, "meta.json"))) fail("这不是一张草稿（缺 meta.json）：" + dir);

// ---------- 2. 读 meta 并逐条自检（与工坊 build-catalog 同一套判据，先在这里挡住）----------
let meta;
try { meta = JSON.parse(fs.readFileSync(path.join(dir, "meta.json"), "utf8")); }
catch (e) { fail("meta.json 读不动：" + e.message); }

if (!BP_ID.test(String(meta.bpId || ""))) fail("bpId 形状不对：" + meta.bpId);
if (!/^[0-9a-f]{16}$/.test(String(meta.authorId || ""))) fail("authorId 必须是 16 位小写十六进制：" + meta.authorId);
if (!String(meta.bpId).endsWith("-" + meta.authorId)) fail("bpId 尾段不等于 authorId（这张草稿是别机的）");
if (!Array.isArray(meta.categories) || !meta.categories.length) fail("categories 为空");

// ---------- 图片清单（0.8.0 需求 5）----------
// 0.7.0 及以前这里硬要求 cover 就是 preview/cover.svg，并把别的一切文件当「不认识的文件」直接失败。
// 现在玩家可以在上传视图里选自己的封面照与截图（模组把 meta.cover / meta.screenshots 写成
// preview/shot-0.png、preview/shot-1.jpg…），那些**就是**草稿的一部分：
//  · 按 meta 声明的名字取文件（meta 是唯一真值源），不看目录里有什么 —— 目录里多出的一张没被 meta
//    引用的图片仍然会被下面的 extra 检查挡下来，玩家临时丢进去的东西不会跟着进公共仓库；
//  · 路径一律要求 preview/ 前缀且不含 ..（这是 schema 的 pattern，双保险，因为公共仓库一旦写就永久缓存）；
//  · 类型只放行 png/jpg：Cohtml 与三个 CDN 都吃得下，别的格式在面板里就是一块空白。
const IMG_EXT = /\.(png|jpe?g|svg)$/i;
const shotPath = (rel) => {
  const r = String(rel || "");
  if (!r.startsWith("preview/") || r.includes("..") || r.includes("\\")) fail(`图片路径不合规：${r}`);
  if (!IMG_EXT.test(r)) fail(`图片格式不在允许清单（png/jpg/svg）：${r}`);
  return r;
};
const coverRel = shotPath(meta.cover || "preview/cover.svg");
const shotRels = (Array.isArray(meta.screenshots) ? meta.screenshots : []).map(shotPath);
if (shotRels.length > 7) fail("screenshots 超过 7 张（schema 上限）：" + shotRels.length);

// 只接受这四类文件：草稿目录里混进别的东西就不搬（防止把任意文件塞进公共仓库）
const allowed = new Set(["meta.json", coverRel, ...shotRels]);
for (const s of SECTIONS) {
  const sec = meta.sections?.[s];
  if (!sec) fail("meta.sections 缺 " + s);
  if (sec.sha16 && !HEX16.test(sec.sha16)) fail(s + ".sha16 不是 16 位十六进制：" + sec.sha16);
  if (sec.sha16) allowed.add("blob/" + sec.sha16 + ".bin");
}
const walk = (d, base = d) => fs.readdirSync(d, { withFileTypes: true }).flatMap((e) =>
  e.isDirectory() ? walk(path.join(d, e.name), base) : [path.relative(base, path.join(d, e.name)).split(path.sep).join("/")]);
const present = walk(dir);
// pending-publish.json 是**本机的投递标记**（玩家按过「上传工坊」），它不属于仓库形状，
// 搬运完会被删掉，所以这里先允许它存在，别把它当成「不认识的文件」而把整张草稿卡住。
const extra = present.filter((f) => !allowed.has(f) && f !== "pending-publish.json");
if (extra.length) fail("草稿里有不认识的文件，先手工确认再搬：" + extra.join(", "));
for (const f of allowed) if (f !== "meta.json" && !present.includes(f)) fail("草稿缺文件：" + f);

// blob 逐节验哈希与声明字节数：内容寻址的地基，进来一条脏的就永久污染这个 sha16
const blobs = [];
for (const s of SECTIONS) {
  const sec = meta.sections[s];
  if (!sec.sha16) continue;
  const file = "blob/" + sec.sha16 + ".bin";
  const buf = fs.readFileSync(path.join(dir, file));
  if (buf.length !== sec.bytes) fail(`${s}：声明 ${sec.bytes} B，实际 ${buf.length} B`);
  if (buf.length > MAX_SECTION_BYTES) fail(`${s}：超过单节上限 ${MAX_SECTION_BYTES} B`);
  if (sha16(buf) !== sec.sha16) fail(`${s}：内容与文件名哈希 ${sec.sha16} 不自洽（草稿被改过或写坏了）`);
  blobs.push({ file, buf, section: s });
}
// 封面按 meta 声明的那张取（模组的 SVG 或玩家选的照片），并且**验格式**：
// 图片一旦进了公共仓库就是永久缓存 + 三个镜像同时服务，这里放行一张坏图 = 所有玩家面板上那块是灰的。
const readImg = (rel) => {
  const buf = fs.readFileSync(path.join(dir, rel));
  const head = String(buf.subarray(0, 12));
  if (/\.svg$/i.test(rel)) { if (!/^<svg[\s>]/i.test(head)) fail(rel + " 不是一张 SVG"); return buf; }
  if (/\.png$/i.test(rel)) { if (buf[0] !== 0x89 || String(buf.subarray(1, 4)) !== "PNG") fail(rel + " 不是真的 PNG（文件头不对）"); return buf; }
  if (buf[0] !== 0xff || buf[1] !== 0xd8) fail(rel + " 不是真的 JPEG（文件头不对）");
  return buf;
};
const cover = readImg(coverRel);
const shots = shotRels.map(readImg);

if (!fs.existsSync(path.join(WS, "tools", "build-catalog.mjs")))
  fail("找不到工坊仓库：" + WS + "\n  设一下环境变量 BLUEPRINTHUB_WORKSHOP 指向 blueprinthub-workshop 目录。");

// ---------- 3. 搬运（ID 永不复用：同 bpId 不同内容 = 硬失败）----------
const target = `blueprints/${meta.authorId}/${meta.bpId}`;
const metaBuf = Buffer.from(JSON.stringify(meta, null, 2) + "\n");
const wantMeta = path.join(WS, target, "meta.json");
if (fs.existsSync(wantMeta)) {
  const have = fs.readFileSync(wantMeta);
  if (!have.equals(metaBuf)) fail(`${meta.bpId} 已在库里且内容不同 —— 蓝图 ID 永不复用，这张草稿不能覆盖它`);
  console.log("· meta 与库里一致（之前搬过），继续核对分节");
}
console.log((DRY ? "预演：将搬运 " : "开始搬运 ") + meta.bpId + "　《" + meta.name + "》 / " + blobs.length +
  " 个分节 / " + (1 + shots.length) + " 张图");
put(target + "/meta.json", metaBuf);
put(target + "/" + coverRel, cover);
shots.forEach((buf, i) => put(target + "/" + shotRels[i], buf));
for (const b of blobs) {
  const abs = path.join(WS, b.file);
  if (fs.existsSync(abs)) {
    if (sha16(fs.readFileSync(abs)) !== path.basename(b.file, ".bin")) fail(b.file + " 已存在但内容与哈希不符（库里这条是脏的，先查）");
    if (!DRY) console.log("  = " + b.file + "（已存在，内容寻址不用重复写）");
    continue;
  }
  put(b.file, b.buf);
}
const statsFile = `stats/${meta.authorId}/${meta.bpId}.json`;
if (!fs.existsSync(path.join(WS, statsFile))) {
  // 0.8.0 需求 4：这份账只剩一个数 = **套用次数**（点赞这条交互整条撤了）。
  // 字段名继续叫 downloads：三个镜像与已经发布出去的 stats/*.json 都在读它，改名等于把现有的账清零。
  put(statsFile, Buffer.from(JSON.stringify({ downloads: 0, downloads7d: 0 }, null, 1) + "\n"));
}

// 投递标记消费掉（需求 5：草稿卡上那枚「待上架」说的就是「按过上传工坊、还没被搬进仓库」）。
// 搬成功之后这个标记必须消失，否则那张草稿会一直顶着「待上架」，而工坊里明明已经有这一张了 ——
// 面板上任何状态标记都要能被清除动作走到，留着假状态比不显示更糟。
if (!DRY) {
  const pend = path.join(dir, "pending-publish.json");
  if (fs.existsSync(pend)) {
    try { fs.rmSync(pend); console.log("  ✓ 投递标记已消费（那张卡不再显示「待上架」）"); }
    catch (e) { console.log("  · 投递标记删不掉（" + e.message + "）：工坊里已经有这张了，手工删一下 " + pend); }
  }
}

// ---------- 3.5 署名档：与投递顺路一起发（想单独发就跑 --profile-only）----------
publishPendingProfile(meta.authorId);

if (DRY) { console.log("\n（--dry-run：什么都没写）"); process.exit(0); }

// ---------- 4. 重建 catalog（跑的是工坊里那份真 builder：schema + ajv + 自洽校验）----------
if (!NO_BUILD) {
  const run = spawnSync(process.execPath, ["tools/build-catalog.mjs"], { cwd: WS, encoding: "utf8" });
  console.log(((run.stdout || "") + (run.stderr || "")).trim());
  if (run.status !== 0) fail("catalog 重建失败：草稿已复制进仓库，但索引没更新 —— 修好后再跑一次 node tools/build-catalog.mjs");
}

gitHint(`${target} blob stats catalog profiles`, `add《${meta.name}》 ${meta.bpId}`,
  "，面板里就会出现这张");
console.log("本地先看效果：node tools/seed-dev-catalog.mjs --yes-dev-data 之后开面板（DEV 标签会提示是测试数据）");
