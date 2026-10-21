#!/usr/bin/env node
/**
 * 本机跑的**写入服务替身**（v0.13.0 需求 10 的本地验收路径）：
 *
 *   node tools/local-worker.mjs                 # 监听 http://127.0.0.1:8701
 *   node tools/local-worker.mjs --port=8701 --data <目录>
 *
 * 它做的事：把**真的** `blueprinthub-workshop/worker/src/index.js`（那一份要部署到 Cloudflare 的代码）
 * 套在一个 Node 的 http 服务器上，KV 用磁盘目录代替。于是：
 *  · **同一份服务端代码**跑在两种宿主上（Cloudflare / 本机）—— 不存在「部署前验证的是另一份实现」；
 *  · 客户端那半（C# 的 `PublishPackage` / `ListMine` / 读侧兜底）可以**端到端真跑一遍**，
 *    不用等 Cloudflare 账号、不用联网；
 *  · 玩家/作者在 `write-config.json` 里把 worker 指向 `http://127.0.0.1:8701` 就能在游戏里试上传下载。
 *
 * 为什么允许 http 127.0.0.1：客户端那条硬规矩是「只接受 https」（玩家的平台 id 派生值不能走明文）。
 * 所以 `WorkshopWrite.LoadConfig` 额外放行**回环地址的 http** —— 明文只走本机回环，不出网卡。
 * 这条豁免写在客户端的注释里，并用 `check-worker-contract` 钉住它只匹配 127.0.0.1/localhost。
 *
 * KV 替身：`<data>/kv/<url-encoded key>` 一个文件一个值（与真 KV 的 get/put/delete/list 语义一致）。
 * 数据目录默认 `%TEMP%/BlueprintHub/local-worker`，用完可以整个删掉。
 */
import http from "node:http";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const WORKER = path.join(ROOT, "blueprinthub-workshop", "worker", "src", "index.js");

const args = process.argv.slice(2);
const opt = (name, dft) => {
  const hit = args.find((a) => a.startsWith("--" + name + "="));
  return hit ? hit.slice(name.length + 3) : dft;
};
const PORT = Number(opt("port", "8701"));
const DATA = path.resolve(opt("data", path.join(os.tmpdir(), "BlueprintHub", "local-worker")));
const KV = path.join(DATA, "kv");

if (!fs.existsSync(WORKER)) {
  console.error("✗ 找不到 Worker 源码：" + WORKER);
  process.exit(1);
}

/** 文件名要能反解回 key：用 base64url（KV 的键里有 `/`，直接用会变成目录层级）。 */
const enc = (k) => Buffer.from(k, "utf8").toString("base64url");
const dec = (f) => Buffer.from(f, "base64url").toString("utf8");

/** 磁盘版 KV：只实现 Worker 真正用到的四个调用（get/put/delete/list）。 */
class DiskKV {
  constructor(dir) { this.dir = dir; fs.mkdirSync(dir, { recursive: true }); }
  file(key) { return path.join(this.dir, enc(key)); }
  async get(key, type) {
    try {
      const text = fs.readFileSync(this.file(key), "utf8");
      if (type === "json") { try { return JSON.parse(text); } catch { return null; } }
      return text;
    } catch { return null; }
  }
  async put(key, value) {
    // 原子写：先 .tmp 再 rename（与模组侧 LocalLibrary.WriteText 同一个理由：不留半截文件）
    const f = this.file(key);
    const tmp = f + ".tmp";
    fs.writeFileSync(tmp, String(value), "utf8");
    fs.renameSync(tmp, f);
  }
  async delete(key) { try { fs.unlinkSync(this.file(key)); } catch { } }
  async list({ prefix = "", cursor } = {}) {
    const keys = fs.readdirSync(this.dir)
      .filter((f) => !f.endsWith(".tmp"))
      .map((f) => dec(f))
      .filter((k) => k.startsWith(prefix))
      .sort();
    const start = cursor ? Number(cursor) : 0;
    const page = keys.slice(start, start + 1000);
    return { keys: page.map((name) => ({ name })), list_complete: start + 1000 >= keys.length, cursor: String(start + 1000) };
  }
}

const mod = await import("file:///" + WORKER.replace(/\\/g, "/"));
const worker = mod.default;
const env = { DB: new DiskKV(KV), ADMIN_TOKEN: process.env.BPH_ADMIN_TOKEN || "" };

/** Node 的 IncomingMessage → 标准 Request（Worker 只吃 Web 标准）。 */
async function toRequest(req) {
  const chunks = [];
  for await (const c of req) chunks.push(c);
  const body = chunks.length ? Buffer.concat(chunks) : undefined;
  return new Request("http://127.0.0.1:" + PORT + req.url, {
    method: req.method,
    headers: req.headers,
    body: req.method === "GET" || req.method === "HEAD" ? undefined : body,
  });
}

const server = http.createServer(async (req, res) => {
  try {
    const r = await worker.fetch(await toRequest(req), env, { waitUntil() { } });
    const buf = Buffer.from(await r.arrayBuffer());
    const headers = {};
    r.headers.forEach((v, k) => { headers[k] = v; });
    res.writeHead(r.status, headers);
    res.end(buf);
    console.log("  " + req.method + " " + req.url + " → " + r.status);
  } catch (e) {
    console.error("local-worker fault:", (e && e.stack) || String(e));
    res.writeHead(500, { "content-type": "application/json" });
    res.end(JSON.stringify({ ok: false, slug: "WORKER_FAULT" }));
  }
});

server.listen(PORT, "127.0.0.1", () => {
  console.log("BlueprintHub 本机写入服务：http://127.0.0.1:" + PORT);
  console.log("  用的是**真的** worker/src/index.js（部署到 Cloudflare 的就是这份）");
  console.log("  KV 落在：" + KV);
  console.log("  在 ModsData/BlueprintHub/write-config.json 里写 {\"worker\":\"http://127.0.0.1:" + PORT + "\"} 即可让游戏连它");
  console.log("  健康检查：curl http://127.0.0.1:" + PORT + "/healthz");
});
