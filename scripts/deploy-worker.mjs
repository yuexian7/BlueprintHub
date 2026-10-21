#!/usr/bin/env node
/**
 * 用 **Cloudflare REST API** 部署写入侧 Worker（不需要 wrangler、不需要 npm install）：
 *
 *   node scripts/deploy-worker.mjs --account <ACCOUNT_ID> --token <API_TOKEN>            # 真部署
 *   node scripts/deploy-worker.mjs --account <ACCOUNT_ID> --token <API_TOKEN> --dry-run  # 只体检凭据与现状
 *   node scripts/deploy-worker.mjs ... --write-config                                    # 顺带写本机 write-config.json
 *
 * 为什么不用 wrangler：
 *  · 本机 `npm install wrangler` 会挂（实测 5 分钟无输出），而**部署一次只要四个 REST 调用**；
 *  · wrangler 还会往仓库里拉 package-lock、写 .wrangler/ 目录 —— 这四条调用不留任何本机垃圾；
 *  · 这个脚本的每一步都能在日志里读出来（「哪一步、哪个 HTTP 码、哪句错误」），排障比看 wrangler 的彩色进度条快。
 *
 * 需要的 token 权限（最小集）：**Workers Scripts:Edit** + **Workers KV Storage:Edit**（Account 级）。
 * 只需要 Work**ers**，不需要 Workers Routes / DNS / R2。
 *
 * 做四件事（顺序与 wrangler 的 deploy 等价）：
 *  ① 找一个同名 KV 命名空间，没有就建一个（键值是 `DB`，与 worker/src/index.js 里 env.DB 对应）；
 *  ② 把 worker/src/index.js 作为 **ES module** 上传，绑定 KV；
 *  ③ 打开 workers.dev 子域路由；
 *  ④ 打一次 /healthz 确认线上真的活着（不是「上传成功」就算完）。
 *
 * 纪律：token 只从命令行/环境变量进，**不写盘、不进日志、不进 git**。
 *      写进本机 write-config.json 的只有 Worker 的公开地址。
 */
import dns from "node:dns";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

// **这一句是这个脚本能不能跑起来的关键**（2026-10-21 实测）：
// 本机 Node 的 fetch 默认按系统顺序解析，api.cloudflare.com 的 AAAA 先出来、而这条路不通
// ⇒ 每一次调用都 `fetch failed / UND_ERR_CONNECT_TIMEOUT`（同一个域名 curl 却是 200）。
// 强制 IPv4 优先之后立刻正常；`npm install wrangler` 挂五分钟也是同一个病根。
dns.setDefaultResultOrder("ipv4first");

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const WORKER_SRC = path.join(ROOT, "blueprinthub-workshop", "worker", "src", "index.js");

const args = process.argv.slice(2);
const opt = (name, dft) => {
  const i = args.indexOf("--" + name);
  return i >= 0 && i + 1 < args.length && !args[i + 1].startsWith("--") ? args[i + 1] : dft;
};
const flag = (name) => args.includes("--" + name);

const ACCOUNT = opt("account", process.env.CF_ACCOUNT_ID || "");
const TOKEN = opt("token", process.env.CF_API_TOKEN || "");
const NAME = opt("name", "blueprinthub-write");
const KV_TITLE = opt("kv", "blueprinthub");
const COMPAT = opt("compat", "2024-09-23");
const DRY = flag("dry-run");
const WRITE_CFG = flag("write-config");

const API = "https://api.cloudflare.com/client/v4";
const log = (...a) => console.log(...a);
const die = (m) => { console.error("✗ " + m); process.exit(1); };

if (!ACCOUNT) die("缺 --account（Cloudflare Account ID，32 位十六进制）");
if (!TOKEN) die("缺 --token（API Token，需 Workers Scripts:Edit + Workers KV Storage:Edit）");
if (!fs.existsSync(WORKER_SRC)) die("找不到 Worker 源码：" + WORKER_SRC);

/** 统一的 API 调用：只回 JSON，非 2xx 直接抛（把 Cloudflare 的 errors 数组原样带出来）。 */
async function cf(method, rel, body, isForm) {
  const init = { method, headers: { Authorization: "Bearer " + TOKEN } };
  if (body !== undefined) {
    if (isForm) init.body = body;
    else { init.headers["content-type"] = "application/json"; init.body = JSON.stringify(body); }
  }
  const res = await fetch(API + rel, init);
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  if (!res.ok || !json || json.success === false) {
    const detail = json && Array.isArray(json.errors)
      ? json.errors.map((e) => (e.code || "?") + " " + (e.message || "")).join("; ")
      : text.slice(0, 300);
    throw new Error(method + " " + rel + " → HTTP " + res.status + "：" + detail);
  }
  return json.result;
}

(async () => {
  log("Cloudflare 部署：" + NAME + "（account " + ACCOUNT.slice(0, 6) + "…）");

  // 凭据体检：先看一眼这个 token 能不能列 KV（只读，不改任何东西）
  let namespaces;
  try {
    namespaces = await cf("GET", "/accounts/" + ACCOUNT + "/storage/kv/namespaces?per_page=100");
  } catch (e) {
    die("凭据不可用（Account ID 或 token 权限不对）：" + e.message);
  }
  log("  ✓ 凭据可用，现有 KV 命名空间 " + namespaces.length + " 个");

  // ① KV
  let ns = namespaces.find((n) => n.title === KV_TITLE);
  if (ns) log("  ✓ 复用 KV 命名空间 " + KV_TITLE + "（" + ns.id + "）");
  else if (DRY) log("  · 还没有 KV 命名空间 " + KV_TITLE + "（真部署时会建）");
  else {
    ns = await cf("POST", "/accounts/" + ACCOUNT + "/storage/kv/namespaces", { title: KV_TITLE });
    log("  ✓ 新建 KV 命名空间 " + KV_TITLE + "（" + ns.id + "）");
  }

  // ② 上传脚本（ES module + KV 绑定）
  const src = fs.readFileSync(WORKER_SRC, "utf8");
  if (DRY) {
    log("  · 会以 module 形式上传 " + Math.round(src.length / 1024) + " KB 的 index.js，绑定 DB → " + (ns ? ns.id : "<new>"));
  } else {
    const form = new FormData();
    form.append("metadata", new Blob([JSON.stringify({
      main_module: "index.js",
      compatibility_date: COMPAT,
      bindings: [{ type: "kv_namespace", name: "DB", namespace_id: ns.id }],
    })], { type: "application/json" }), "metadata");
    form.append("index.js", new Blob([src], { type: "application/javascript+module" }), "index.js");
    await cf("PUT", "/accounts/" + ACCOUNT + "/workers/scripts/" + NAME, form, true);
    log("  ✓ 脚本已上传（module + KV 绑定）");

    // ③ workers.dev 子域
    try {
      await cf("POST", "/accounts/" + ACCOUNT + "/workers/scripts/" + NAME + "/subdomain",
        { enabled: true, previews_enabled: false });
      log("  ✓ workers.dev 路由已开");
    } catch (e) {
      log("  · workers.dev 路由这一步报错（通常是已经开过了，无害）：" + e.message);
    }
  }

  // ④ 拼地址 + 健康检查
  let sub = "";
  try {
    const r = await cf("GET", "/accounts/" + ACCOUNT + "/workers/subdomain");
    sub = (r && r.subdomain) || "";
  } catch (e) { log("  · 读不到 workers.dev 子域：" + e.message); }
  const url = sub ? "https://" + NAME + "." + sub + ".workers.dev" : "";
  if (!url) die("拿不到 workers.dev 子域 —— 请在控制台确认账号已启用 workers.dev（Workers & Pages → 你的子域）");

  if (DRY) { log("\n（dry-run）部署后会得到：" + url); return; }

  let healthy = false;
  for (let i = 0; i < 6 && !healthy; i++) {
    try {
      const res = await fetch(url + "/healthz");
      healthy = res.ok;
      if (!healthy) log("  · /healthz 还没通（HTTP " + res.status + "），等 3 秒再试");
    } catch (e) { log("  · /healthz 连不上（边缘传播中）：" + e.message); }
    if (!healthy) await new Promise((r) => setTimeout(r, 3000));
  }
  if (!healthy) log("  ! /healthz 仍未通 —— 边缘传播可能要几分钟；地址先按下面写，稍后自己 curl 一下。");
  else log("  ✓ /healthz 通过：" + url);

  log("\nWorker 地址：" + url);
  log("把这一行写进 ModsData/BlueprintHub/write-config.json：");
  log('  { "worker": "' + url + '" }');

  if (WRITE_CFG) {
    const root = path.join(os.homedir(), "AppData", "LocalLow", "Colossal Order", "Cities Skylines II",
      "ModsData", "BlueprintHub");
    fs.mkdirSync(root, { recursive: true });
    const file = path.join(root, "write-config.json");
    fs.writeFileSync(file, JSON.stringify({ worker: url }, null, 2) + "\n", "utf8");
    log("✓ 已写 " + file + "（不入库；想临时关掉把它改名成 .off 即可）");
  }
})().catch((e) => die("部署失败：" + e.message));
