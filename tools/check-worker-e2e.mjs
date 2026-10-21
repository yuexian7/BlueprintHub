#!/usr/bin/env node
/**
 * 端到端契约验证（v0.13.0 需求 10）：**真的客户端请求体 → 真的 Worker 校验函数**。
 *
 *   node tools/check-worker-e2e.mjs
 *
 * 它做的事（不需要 Cloudflare 账号、不联网、不启游戏）：
 *  ① 调 `dotnet run --project tests/t3 -- --pkg-body <临时文件>`，用**真的**采集模型 → BPC1 编码 →
 *    meta.json → `Bpc/PackageBody.Build` 造一份**真的** `/bp-publish` 请求体；
 *  ② 把这份请求体交给 `blueprinthub-workshop/worker/src/index.js` 的 fetch handler（内存版 KV）；
 *  ③ 断言：发布 `ok:true`、`/bp-meta` 能读回**逐字节相同**的 meta、`/bp-blob` 能读回**逐字节相同**的分节、
 *    `/bp-list` 能列出这一张、越权 userId 被拒、以及「下架之后包真的没了」。
 *
 * 为什么这条比静态门禁值钱：静态门禁只能证明**名字对得上**，这一条证明**真的能收**。
 * 它把「客户端 C# 拼的 JSON」与「服务端 JS 的校验」之间那条 HTTP 缝补上了 ——
 * 而那条缝里出的错（字段名差一个字母、base64 形状不对、体积帽口径不同）在实机上要等一次上传才看得见。
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const WORKER = path.join(ROOT, "blueprinthub-workshop", "worker", "src", "index.js");

// ---------------- 内存版 KV（与 worker/test.mjs 同一套最小接口） ----------------
class FakeKV {
  constructor() { this.store = new Map(); }
  async get(key, type) {
    const e = this.store.get(key);
    if (!e) return null;
    if (type === "json") { try { return JSON.parse(e.value); } catch { return null; } }
    return e.value;
  }
  async put(key, value) { this.store.set(key, { value: String(value) }); }
  async delete(key) { this.store.delete(key); }
  async list({ prefix = "", cursor } = {}) {
    const keys = [...this.store.keys()].filter((k) => k.startsWith(prefix)).sort();
    const start = cursor ? Number(cursor) : 0;
    return { keys: keys.slice(start, start + 100).map((name) => ({ name })), list_complete: true };
  }
}

// ---------------- 断言 ----------------
let pass = 0, fail = 0;
const ok = (m) => { pass++; console.log("  ✓ " + m); };
const bad = (m) => { fail++; console.log("  ✗ " + m); };
const is = (cond, m) => (cond ? ok(m) : bad(m));

const tmp = path.join(os.tmpdir(), "bph-e2e-body-" + Date.now() + ".json");
console.log("端到端契约：客户端请求体 → Worker 校验（不需要 Cloudflare 账号）");

// ---------------- ① 造请求体 ----------------
const gen = spawnSync("dotnet", ["run", "--project", path.join(ROOT, "tests", "t3"), "-c", "Release",
  "--", "--pkg-body", tmp], { cwd: ROOT, encoding: "utf8", timeout: 180000 });
if (gen.status !== 0 || !fs.existsSync(tmp)) {
  console.error("✗ 造不出请求体（--pkg-body 失败）：\n" + (gen.stdout || "") + (gen.stderr || ""));
  process.exit(1);
}
const body = fs.readFileSync(tmp, "utf8");
let parsed;
try { parsed = JSON.parse(body); } catch (e) {
  console.error("✗ 客户端拼出来的**不是合法 JSON**：" + e.message);
  process.exit(1);
}
ok("① 客户端拼出合法 JSON（" + Math.round(body.length / 1024) + " KB，" + parsed.blobs.length
  + " 分节 / " + parsed.previews.length + " 预览）");

// ---------------- ② 喂给真的 Worker ----------------
const mod = await import("file:///" + WORKER.replace(/\\/g, "/"));
const worker = mod.default;
const kv = new FakeKV();
const env = { DB: kv };
const call = async (method, p, b) => {
  const init = { method, headers: { "content-type": "application/json" } };
  if (b !== undefined) init.body = typeof b === "string" ? b : JSON.stringify(b);
  const res = await worker.fetch(new Request("https://x.test" + p, init), env, { waitUntil() { } });
  const text = await res.text();
  let json = null; try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: res.status, json, text };
};

const pub = await call("POST", "/bp-publish", body);
is(pub.status === 200 && pub.json && pub.json.ok === true,
  "② Worker 收下这份请求体（HTTP " + pub.status + " / " + (pub.json && pub.json.slug) + "）");
if (!pub.json || !pub.json.ok) {
  console.log("     Worker 说：" + pub.text.slice(0, 300));
  fs.unlinkSync(tmp);
  console.log("\n断言 " + pass + " 通过 / " + fail + " 失败");
  process.exit(1);
}

// ---------------- ③ 读回来必须逐字节相同 ----------------
const m = await call("GET", "/bp-meta?bpId=" + encodeURIComponent(parsed.bpId));
is(m.status === 200 && m.json.meta === parsed.meta, "③ /bp-meta 读回的 meta 与客户端发的**逐字节相同**");

let blobSame = true;
for (const b of parsed.blobs) {
  const r = await call("GET", "/bp-blob?sha=" + b.sha16);
  if (r.status !== 200 || r.json.b64 !== b.b64) { blobSame = false; console.log("     分节 " + b.sha16 + " 读回不一致"); }
}
is(blobSame, "③ 每个分节读回来都与发的**逐字节相同**（" + parsed.blobs.length + " 个，内容寻址命中）");

// meta 是可解析的、且字段没被削
const metaObj = JSON.parse(parsed.meta);
is(metaObj.bpId === parsed.bpId && Array.isArray(metaObj.categories) && metaObj.categories.length === 2,
  "③ meta 里的 bpId 与**多选类型**（" + (metaObj.categories || []).join("+") + "）都在");

// 卡片：列表页那一行要能直接喂给 BrowseKit.ParseItem 的同名字段
const list = await call("GET", "/bp-list?author=" + parsed.userId);
is(list.status === 200 && list.json.items.length === 1, "③ /bp-list 列出 1 张");
const card = (list.json.items || [])[0] || {};
is(card.id === parsed.bpId && card.name === metaObj.name && Array.isArray(card.categories),
  "③ 清单行的字段形状与工坊目录一致（id / name / categories 都在）");
is(typeof card.u === "number" && card.u >= 0, "③ 清单行带 u（面积单位）=" + card.u);

// ---------------- ④ 越权与下架 ----------------
const forged = JSON.parse(body);
forged.userId = "ffffffffffffffff";
const deny = await call("POST", "/bp-publish", forged);
is(deny.json && deny.json.ok === false && deny.json.slug === "DEL_DENIED", "④ 换一个不是自己的 userId 发不了（DEL_DENIED）");

const badBlob = JSON.parse(body);
badBlob.blobs[0].b64 = "";
const bb = await call("POST", "/bp-publish", badBlob);
is(bb.status === 400 && bb.json.slug === "BAD_BLOB", "④ 空分节被拒（400 BAD_BLOB）—— 客户端也判过，两道都在");

const del = await call("POST", "/write", { v: 1, kind: "delete", bpId: parsed.bpId, userId: parsed.userId, token: "t1" });
is(del.json && del.json.ok === true, "④ 作者下架成功");
const after = await call("GET", "/bp-meta?bpId=" + encodeURIComponent(parsed.bpId));
is(after.status === 404, "④ 下架之后 meta 读不到（404）—— 包真的收干净了");

fs.unlinkSync(tmp);
console.log("\n断言 " + pass + " 通过 / " + fail + " 失败");
if (fail) { console.log("✗ 端到端契约未过"); process.exit(1); }
console.log("✓ 端到端契约通过：客户端拼的请求体，服务端真的收、读得回、删得掉。");
