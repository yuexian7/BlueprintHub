#!/usr/bin/env node
/**
 * 把**同一份** Worker 代码部署到 Cloudflare Pages（`*.pages.dev`）。
 *
 * 为什么需要这条路：`*.workers.dev` 在部分网络里被 DNS 污染（解析到 Facebook/Dropbox 的 IP，
 * 连接被拒），而 `*.pages.dev` 解析到真实的 Cloudflare 边缘、能连。两者跑的是同一套运行时：
 * Pages 的**高级模式** `_worker.js` 用的就是 `export default { fetch(request, env, ctx) }` ——
 * 与 Worker 一字不差。所以这里不复制代码逻辑，只是把 `worker/src/index.js` 原样作为 `_worker.js` 上传。
 *
 *   node scripts/deploy-pages.mjs --dry-run
 *   node scripts/deploy-pages.mjs --write-config
 *
 * 凭据：环境变量 CF_ACCOUNT_ID / CF_API_TOKEN（与 deploy-worker.mjs 同一套）。
 * Token 需要 Pages:Edit（本脚本会先探一下，没权限就明确报出来）。
 */
import crypto from "node:crypto";
import dns from "node:dns";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

// api.cloudflare.com 在本机 AAAA 先解析且那条路超时（见 deploy-worker.mjs 的同一处理）
dns.setDefaultResultOrder("ipv4first");

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const WORKER = path.join(ROOT, "blueprinthub-workshop", "worker", "src", "index.js");
const PROJECT = "blueprinthub-write";
const KV_TITLE = "blueprinthub";

const args = process.argv.slice(2);
const DRY = args.includes("--dry-run");
const WRITE_CFG = args.includes("--write-config");
const ACCOUNT = process.env.CF_ACCOUNT_ID || "";
const TOKEN = process.env.CF_API_TOKEN || "";
const API = "https://api.cloudflare.com/client/v4";

if (!ACCOUNT || !TOKEN) {
  console.error("缺凭据：请设 CF_ACCOUNT_ID 与 CF_API_TOKEN（Pages:Edit 权限）");
  process.exit(2);
}
if (!fs.existsSync(WORKER)) {
  console.error("找不到 Worker 源码：" + WORKER);
  process.exit(2);
}

const call = async (method, p, body, isForm) => {
  const opt = { method, headers: { Authorization: "Bearer " + TOKEN } };
  if (body && !isForm) { opt.headers["content-type"] = "application/json"; opt.body = JSON.stringify(body); }
  if (body && isForm) opt.body = body;
  const r = await fetch(API + p, opt);
  const text = await r.text();
  let j = null; try { j = JSON.parse(text); } catch { }
  return { status: r.status, ok: r.ok, json: j, text };
};

const fail = (msg, r) => {
  console.error("✗ " + msg);
  if (r) {
    const e = (r.json && r.json.errors) || [];
    for (const x of e) console.error("    [" + x.code + "] " + x.message);
    if (!e.length) console.error("    HTTP " + r.status + " " + (r.text || "").slice(0, 300));
  }
  process.exit(1);
};

console.log("Cloudflare Pages 部署：" + PROJECT + "（account " + ACCOUNT.slice(0, 6) + "…）");

// ---------- ① 找 KV 命名空间（与 Worker 共用同一个，数据不分裂） ----------
const kv = await call("GET", "/accounts/" + ACCOUNT + "/storage/kv/namespaces?per_page=100");
if (!kv.json || !kv.json.success) fail("读 KV 命名空间失败（Token 需要 Workers KV Storage:Read）", kv);
const ns = (kv.json.result || []).find((n) => n.title === KV_TITLE);
if (!ns) fail("找不到 KV 命名空间「" + KV_TITLE + "」—— 先跑 node scripts/deploy-worker.mjs 建一份", kv);
console.log("  ✓ KV 命名空间 " + KV_TITLE + "（" + ns.id + "）");

// ---------- ② 建/取 Pages 项目（带 KV 绑定） ----------
let proj = await call("GET", "/accounts/" + ACCOUNT + "/pages/projects/" + PROJECT);
if (proj.status === 404) {
  if (DRY) {
    console.log("  · 还没有 Pages 项目，真部署时会建（并把 DB 绑到上面那个 KV）");
  } else {
    const created = await call("POST", "/accounts/" + ACCOUNT + "/pages/projects", {
      name: PROJECT,
      production_branch: "main",
      deployment_configs: {
        production: { kv_namespaces: { DB: { namespace_id: ns.id } } },
        preview: { kv_namespaces: { DB: { namespace_id: ns.id } } },
      },
    });
    if (!created.json || !created.json.success) {
      fail("建 Pages 项目失败（Token 需要 Pages:Edit）", created);
    }
    proj = created;
    console.log("  ✓ 新建 Pages 项目，DB 已绑定");
  }
} else if (proj.json && proj.json.success) {
  console.log("  · Pages 项目已存在");
  // 已存在也要确保绑定在（可能之前是手建的、没绑 KV）
  if (!DRY) {
    const sub = proj.json.result && proj.json.result.subdomain;
    const patch = await call("PATCH", "/accounts/" + ACCOUNT + "/pages/projects/" + PROJECT, {
      deployment_configs: {
        production: { kv_namespaces: { DB: { namespace_id: ns.id } } },
        preview: { kv_namespaces: { DB: { namespace_id: ns.id } } },
      },
    });
    if (!patch.json || !patch.json.success) fail("更新 Pages 项目的 KV 绑定失败", patch);
    console.log("  ✓ KV 绑定已确认（subdomain " + (sub || "?") + "）");
  }
} else {
  fail("读 Pages 项目失败", proj);
}

// ---------- ③ 组产物：_worker.js = 那份 Worker 源码 ----------
const stage = fs.mkdtempSync(path.join(os.tmpdir(), "bph-pages-"));
const workerSrc = fs.readFileSync(WORKER, "utf8");
fs.writeFileSync(path.join(stage, "_worker.js"), workerSrc, "utf8");
// Pages 要求有静态产物；根路径给一句人话（这个域只当 API 用）
fs.writeFileSync(path.join(stage, "index.html"),
  "<!doctype html><meta charset=\"utf-8\"><title>BlueprintHub write service</title>" +
  "<p>BlueprintHub 写入服务在跑。健康检查：<code>/healthz</code></p>\n", "utf8");

const files = ["_worker.js", "index.html"];
const manifest = {};
const parts = [];
for (const f of files) {
  const buf = fs.readFileSync(path.join(stage, f));
  const hash = crypto.createHash("sha256").update(buf).digest("hex");
  manifest["/" + f] = hash;
  parts.push({ hash, name: f, buf });
}
console.log("  · 产物：_worker.js " + Math.round(Buffer.byteLength(workerSrc) / 1024) + " KB（与 Worker 同一份源码）+ index.html");

if (DRY) {
  console.log("\n（dry-run）部署后会得到：https://" + PROJECT + ".pages.dev");
  fs.rmSync(stage, { recursive: true, force: true });
  process.exit(0);
}

// ---------- ④ 直传部署（multipart：manifest + 各文件按 sha256 命名） ----------
const form = new FormData();
form.set("manifest", JSON.stringify(manifest));
for (const p of parts) form.set(p.hash, new Blob([p.buf]), p.name);
const dep = await call("POST", "/accounts/" + ACCOUNT + "/pages/projects/" + PROJECT + "/deployments", form, true);
fs.rmSync(stage, { recursive: true, force: true });
if (!dep.json || !dep.json.success) fail("部署失败", dep);
const url = (dep.json.result && dep.json.result.url) || ("https://" + PROJECT + ".pages.dev");
console.log("  ✓ 已部署");

// ---------- ⑤ 探活（Pages 首次部署要几十秒） ----------
console.log("\n等 Pages 生效（首次通常 20~60 秒）…");
let up = false;
for (let i = 0; i < 12; i++) {
  await new Promise((r) => setTimeout(r, 8000));
  try {
    const r = await fetch("https://" + PROJECT + ".pages.dev/healthz", { signal: AbortSignal.timeout(12000) });
    const t = await r.text();
    if (r.ok && t.includes('"ok":true')) { up = true; console.log("  ✓ /healthz → " + t.trim()); break; }
    console.log("  · 还没通（HTTP " + r.status + "）");
  } catch (e) {
    console.log("  · 还没通（" + (e.cause?.code || e.name) + "）");
  }
}

const base = "https://" + PROJECT + ".pages.dev";
console.log("\nPages 地址：" + base + (up ? "" : "（尚未探通，稍后自己 curl 一下）"));
if (WRITE_CFG) {
  const dir = path.join(os.homedir(), "AppData", "LocalLow", "Colossal Order",
    "Cities Skylines II", "ModsData", "BlueprintHub");
  fs.mkdirSync(dir, { recursive: true });
  const cfg = path.join(dir, "write-config.json");
  fs.writeFileSync(cfg, JSON.stringify({ worker: base }, null, 2) + "\n", "utf8");
  console.log("✓ 已写 " + cfg);
}
