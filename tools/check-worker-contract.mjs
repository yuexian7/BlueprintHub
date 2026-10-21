#!/usr/bin/env node
/**
 * 客户端 ↔ 写入服务的**协议契约**门禁（v0.13.0 需求 10）：node tools/check-worker-contract.mjs
 *
 * 为什么要有它：客户端（C# `Workshop/WorkshopWrite.cs`）与服务端（`worker/src/index.js`）
 * 各写一份**字段名与端点路径**，两边不同源时**谁都不报错** —— 表现只有一种：
 * 「传上去了但读不回来」或「服务端说 BAD_META，客户端只看到一句 WRITE_REJECTED」。
 * 这种错在实机上极难查（一边在 C# 里、一边在 Worker 里，中间隔着一层 HTTP），所以压回静态门禁。
 *
 * 钉四件事：
 *  ① **端点路径**：客户端发起的每一个 `/xxx` 都必须在 Worker 的路由表里出现；
 *  ② **蓝图包请求体的字段名**：客户端拼的键 ⊆ Worker 读的键，且 Worker 要求的必填键客户端都发了；
 *  ③ **体积帽同值**：`MAX_PACKAGE_BYTES` / `MAX_BP_TOTAL_BYTES` 与预览图那两对数字必须相等
 *     （不等 = 本地以为行、服务端 413，玩家白等一次上传）；
 *  ④ **回包 slug**：客户端认得的每一个 slug 都在 Worker 的出口里出现过（否则那句提示永远不出现）。
 *
 * 只读静态扫描，不联网、不启游戏、不跑 wrangler。跑一次 < 1 秒。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const CS = fs.readFileSync(path.join(ROOT, "Workshop", "WorkshopWrite.cs"), "utf8");
const CLIENT = fs.readFileSync(path.join(ROOT, "Platform", "WorkshopClient.cs"), "utf8");
// v0.13.0：读侧兜底的路径映射搬到了纯函数 Bpc/WorkerPathKit（t3 也钉它），端点字符串在那里
const PATHS = fs.readFileSync(path.join(ROOT, "Bpc", "WorkerPathKit.cs"), "utf8");
// v0.13.0：请求体的拼装搬进了纯逻辑层（Bpc/PackageBody.cs），字段名现在只在那一处
const PKG = fs.readFileSync(path.join(ROOT, "Bpc", "PackageBody.cs"), "utf8");
const WORKER = fs.readFileSync(path.join(ROOT, "blueprinthub-workshop", "worker", "src", "index.js"), "utf8");

const fails = [];
const oks = [];
const ok = (m) => oks.push(m);
const bad = (m) => fails.push(m);

// ---------------- ① 端点 ----------------
// 客户端：BaseUrl + "/xxx" 这种拼法（WorkshopWrite 与 WorkshopClient 各一处）
const clientRoutes = new Set();
for (const src of [CS, CLIENT, PATHS]) {
  // 两种拼法都认：`BaseUrl + "/x"` 与 `root + "/x?…"`（后者是 WorkerPathKit 里的写法）
  for (const m of src.matchAll(/(?:BaseUrl|root)\s*\+\s*"(\/[a-z-]+)/g)) clientRoutes.add(m[1]);
}
// Worker：path === '/xxx'
const workerRoutes = new Set();
for (const m of WORKER.matchAll(/path\s*===\s*'(\/[a-z-]+)'/g)) workerRoutes.add(m[1]);

if (clientRoutes.size === 0) bad("① 客户端一个端点都没扫到（拼法变了？看 WorkshopWrite 里 BaseUrl + \"/…\"）");
for (const r of clientRoutes) {
  if (workerRoutes.has(r)) ok("① 端点 " + r + " 两边都有");
  else bad("① 客户端发 " + r + "，Worker 没有这条路（会拿到 404 = 永久拒绝，客户端不会重试）");
}
// Worker 里给玩家用的路由，客户端可以不用（/export /admin/nick 是作者工具），只提示不算错
const adminOnly = new Set(["/export", "/admin/nick", "/healthz", "/read", "/write"]);
for (const r of workerRoutes) {
  if (!clientRoutes.has(r) && !adminOnly.has(r)) ok("① 端点 " + r + " 只有服务端/作者工具在用（允许）");
}

// ---------------- ② 蓝图包请求体字段 ----------------
// 客户端：PublishPackage 里 sb.Append("{\"v\"…") 那一串
const bodyStart = PKG.indexOf("public static string Build(");
if (bodyStart < 0) bad("② 找不到 PackageBody.Build（门禁要跟着它的形状一起改）");
else {
  // v0.13.0：拼装搬到了 Bpc/PackageBody.cs（纯逻辑，t3 能用 --pkg-body 落一份真的请求体）。
  // 这一门禁跟着它走 —— 如果哪天拼装又被搬回宿主，这里会立刻红（那是**有意的**：宿主里的拼装测不到）。
  const seg = PKG.slice(bodyStart);
  const sent = new Set();
  for (const m of seg.matchAll(/\\"([a-zA-Z][a-zA-Z0-9]*)\\":/g)) sent.add(m[1]);
  // Worker：handleBpPublish 里读的 body.xxx
  const hStart = WORKER.indexOf("async function handleBpPublish");
  const hEnd = WORKER.indexOf("async function handleBpList");
  const workerSeg = hStart >= 0 && hEnd > hStart ? WORKER.slice(hStart, hEnd) : "";
  const need = new Set();
  for (const m of workerSeg.matchAll(/body\.([a-zA-Z][a-zA-Z0-9]*)/g)) need.add(m[1]);

  if (!workerSeg) bad("② 找不到 handleBpPublish（门禁要跟着它的形状一起改）");
  else {
    const REQUIRED = ["v", "bpId", "userId", "meta"];
    for (const k of REQUIRED) {
      if (sent.has(k) && need.has(k)) ok("② 必填字段 " + k + " 两边都有");
      else bad("② 必填字段 " + k + " —— 客户端" + (sent.has(k) ? "有" : "**缺**") + " / Worker" + (need.has(k) ? "有" : "**缺**"));
    }
    for (const k of ["blobs", "previews"]) {
      if (sent.has(k) && need.has(k)) ok("② 可选字段 " + k + " 两边都有（缺了也不致命，但当心静默丢图）");
      else bad("② 可选字段 " + k + " 两边不一致（客户端" + (sent.has(k) ? "有" : "缺") + " / Worker" + (need.has(k) ? "有" : "缺") + "）");
    }
    // 分节与预览图里层的键。**注意**：Worker 读的是 `b.sha16` / `p.name`（循环变量），
    // 不是 `body.sha16` —— 第一版只用 body.xxx 收集，于是这三条永远判「两不一致」（假红）。
    const inner = new Set();
    const INNER_RE = /(?:^|[^A-Za-z0-9_$])[bps][.]([A-Za-z][A-Za-z0-9_]*)/g;
    for (const m of workerSeg.matchAll(INNER_RE)) inner.add(m[1]);
    for (const k of ["sha16", "b64", "name"]) {
      if (sent.has(k) && inner.has(k)) ok("② 内层字段 " + k + " 两边都有");
      else bad("② 内层字段 " + k + " 两边不一致（客户端" + (sent.has(k) ? "有" : "缺")
        + " / Worker" + (inner.has(k) ? "有" : "缺") + "）");
    }
  }
}

// ---------------- ③ 体积帽同值 ----------------
const csNum = (name) => {
  const m = new RegExp("const\\s+long\\s+" + name + "\\s*=\\s*([0-9]+)L\\s*\\*\\s*([0-9]+)L\\s*\\*\\s*([0-9]+)L").exec(PKG);
  return m ? Number(m[1]) * Number(m[2]) * Number(m[3]) : NaN;
};
const wkNum = (name) => {
  const m = new RegExp("const\\s+" + name + "\\s*=\\s*([0-9]+)\\s*\\*\\s*([0-9]+)\\s*\\*\\s*([0-9]+)").exec(WORKER);
  return m ? Number(m[1]) * Number(m[2]) * Number(m[3]) : NaN;
};
const pairs = [["MAX_TOTAL_BYTES", "MAX_BP_TOTAL_BYTES"], ["MAX_PREVIEW_BYTES", "MAX_BP_PREV_BYTES"]];
for (const [c, w] of pairs) {
  const a = csNum(c), b = wkNum(w);
  if (!Number.isFinite(a)) bad("③ 读不到客户端常量 " + c);
  else if (!Number.isFinite(b)) bad("③ 读不到 Worker 常量 " + w);
  else if (a === b) ok("③ " + c + " = " + w + " = " + (a / 1048576) + " MB");
  else bad("③ " + c + "(" + a + ") ≠ " + w + "(" + b + ") —— 本地以为行、服务端 413，玩家白等");
}

// ---------------- ④ 回包 slug ----------------
// Worker 在蓝图包那几条路上可能回的 slug（json(...slug: 'X')）
const workerSlugs = new Set();
for (const m of WORKER.matchAll(/slug:\s*'([A-Z][A-Z0-9_]+)'/g)) workerSlugs.add(m[1]);
// 客户端自己认得（PublishPackage 的返回键）—— 它把服务端的 slug 原样交给界面，界面按词条说话，
// 所以这里只需要确认「客户端专门判过的那几个」服务端真的会发。
const CLIENT_HANDLED = ["BP_OK", "BP_TOO_BIG", "BAD_META", "BAD_NAME", "BAD_BLOB", "BAD_PREVIEW", "DEL_DENIED", "NOT_FOUND"];
for (const s of CLIENT_HANDLED) {
  if (workerSlugs.has(s)) ok("④ 回包 slug " + s + " 服务端会发");
  else bad("④ 客户端按 " + s + " 分支处理，但 Worker 从来不发它（那条提示永远不会出现）");
}

// ---------------- 报账 ----------------
console.log("协议契约门禁（客户端 ↔ 写入服务）");
for (const m of oks) console.log("  ✓ " + m);
for (const m of fails) console.log("  ✗ " + m);
if (fails.length) {
  console.log("\n✗ 契约不一致（" + fails.length + " 条）—— 两边改一边就会这样，改齐再发布。");
  process.exit(1);
}
// ---------------- ⑤ 回环 http 豁免只能匹配回环 ----------------
// 客户端有一条硬规矩：write-config 里的 worker 地址只接受 https（玩家的平台 id 派生值不能走明文）。
// v0.13.0 为「本机验收」放行了 http，但**只许回环** —— 这两条钉住那个豁免没有被放宽。
{
  const seg = CS.slice(Math.max(0, CS.indexOf("bool loopback")), CS.indexOf("bool loopback") + 700);
  if (!seg) bad("⑤ 找不到回环 http 的豁免判据（被删了或改了形状 —— 都得人看一眼）");
  else {
    const hasv4 = seg.indexOf('"http://127.0.0.1"') >= 0;
    const hasLocal = seg.indexOf('"http://localhost"') >= 0;
    if (hasv4 && hasLocal) ok("⑤ 回环豁免只认 127.0.0.1 与 localhost 两个字面前缀");
    else bad("⑤ 回环豁免的前缀不对（127.0.0.1=" + hasv4 + " localhost=" + hasLocal + "）");
    // 反例：豁免必须是 StartsWith 而不是 Contains —— Contains 会放过 http://127.0.0.1.attacker.com
    if (seg.indexOf("Contains(") >= 0) bad("⑤ 回环豁免里出现了 Contains（会被 xxx127.0.0.1 这类域名骗过）");
    else ok("⑤ 回环豁免里没有 Contains");
  }
}

console.log("\n✓ 契约一致（" + oks.length + " 项）。");
