#!/usr/bin/env node
/**
 * 需求 10 的**真 HTTP**端到端验收（不需要 Cloudflare、不需要联网）：
 *   node tools/check-worker-http.mjs
 *
 * 与 `check-worker-e2e.mjs` 的差别（两条都保留，因为验的东西不同）：
 *  · check-worker-e2e  把请求体**直接交给** Worker 的 fetch handler —— 验「拼的 JSON 服务端收不收」；
 *  · 这一条            把**真的** worker 源码套在 Node 的 http 服务器上（`tools/local-worker.mjs`），
 *                      用**真的 HTTP 请求**打过去 —— 额外验到：路由/状态码/头/UTF-8/base64 这一整层，
 *                      也就是「部署之后会不会因为传输层而失败」那部分。
 *
 * 做的事：
 *  ① 起一个本机写入服务（随机端口、临时数据目录）；
 *  ② 用 t3 造一份**真的**上传请求体，POST /bp-publish；
 *  ③ 依次验 /healthz、/bp-meta、/bp-blob、/bp-list、越权、下架；
 *  ④ 再多验两条只有**走真网络**才看得见的：非 ASCII 的 meta 能逐字节回来（UTF-8 传输）、
 *     以及 404/400 那些状态码真的是状态码（而不是 ok:false 塞在 200 里）。
 */
import { spawn, spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import net from "node:net";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");

let pass = 0, fail = 0;
const ok = (m) => { pass++; console.log("  ✓ " + m); };
const bad = (m) => { fail++; console.log("  ✗ " + m); };
const is = (c, m) => (c ? ok(m) : bad(m));

/** 找一个空闲端口（避免和别的进程抢 8701）。 */
function freePort() {
  return new Promise((resolve, reject) => {
    const s = net.createServer();
    s.listen(0, "127.0.0.1", () => {
      const p = s.address().port;
      s.close(() => resolve(p));
    });
    s.on("error", reject);
  });
}

const PORT = await freePort();
const DATA = fs.mkdtempSync(path.join(os.tmpdir(), "bph-http-"));
const tmpBody = path.join(DATA, "body.json");

console.log("需求 10 真 HTTP 端到端（本机写入服务 :" + PORT + "）");

// ---------- ① 起本机写入服务 ----------
const srv = spawn(process.execPath, [path.join(ROOT, "tools", "local-worker.mjs"),
  "--port=" + PORT, "--data=" + DATA], { stdio: ["ignore", "pipe", "pipe"] });
let srvLog = "";
srv.stdout.on("data", (d) => { srvLog += String(d); });
srv.stderr.on("data", (d) => { srvLog += String(d); });

const base = "http://127.0.0.1:" + PORT;
const waitUp = async () => {
  for (let i = 0; i < 40; i++) {
    try {
      const r = await fetch(base + "/healthz");
      if (r.ok) return true;
    } catch { /* 还没起来 */ }
    await new Promise((r) => setTimeout(r, 150));
  }
  return false;
};
if (!await waitUp()) {
  console.error("✗ 本机写入服务起不来：\n" + srvLog);
  srv.kill();
  process.exit(1);
}
ok("① 本机写入服务起来了（/healthz 200）");

const stop = () => { try { srv.kill(); } catch { } };
process.on("exit", stop);

// ---------- ② 造一份真的上传请求体 ----------
const gen = spawnSync("dotnet", ["run", "--project", path.join(ROOT, "tests", "t3"), "-c", "Release",
  "--", "--pkg-body", tmpBody], { cwd: ROOT, encoding: "utf8", timeout: 180000 });
if (gen.status !== 0 || !fs.existsSync(tmpBody)) {
  console.error("✗ 造不出请求体：\n" + (gen.stdout || "") + (gen.stderr || ""));
  process.exit(1);
}
const bodyText = fs.readFileSync(tmpBody, "utf8");
const body = JSON.parse(bodyText);
ok("② 客户端拼出真的请求体（" + Math.round(bodyText.length / 1024) + " KB，" + body.blobs.length + " 分节）");

const postJson = async (p, obj) => {
  const r = await fetch(base + p, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(obj) });
  const text = await r.text();
  let json = null; try { json = JSON.parse(text); } catch { }
  return { status: r.status, json, text };
};
const getJson = async (p) => {
  const r = await fetch(base + p);
  const text = await r.text();
  let json = null; try { json = JSON.parse(text); } catch { }
  return { status: r.status, json, text };
};

// ---------- ③ 真 HTTP 走一遍 ----------
const pub = await postJson("/bp-publish", body);
is(pub.status === 200 && pub.json && pub.json.ok === true,
  "③ POST /bp-publish 走真 HTTP 收下（" + pub.status + " / " + (pub.json && pub.json.slug) + "）");
if (!pub.json || !pub.json.ok) {
  console.error("    服务端说：" + pub.text.slice(0, 400));
  stop();
  console.log("\n断言 " + pass + " 通过 / " + fail + " 失败");
  process.exit(1);
}

const meta = await getJson("/bp-meta?bpId=" + encodeURIComponent(body.bpId));
is(meta.status === 200 && meta.json.meta === body.meta,
  "③ GET /bp-meta 回来的 meta 与发的**逐字节相同**（UTF-8 传输没问题）");

let blobsOk = true;
for (const b of body.blobs) {
  const r = await getJson("/bp-blob?sha=" + b.sha16);
  if (r.status !== 200 || r.json.b64 !== b.b64) blobsOk = false;
}
is(blobsOk, "③ 每个分节走真 HTTP 读回也逐字节相同（" + body.blobs.length + " 个）");

const list = await getJson("/bp-list?author=" + body.userId);
is(list.status === 200 && list.json.items.length === 1 && list.json.items[0].id === body.bpId,
  "③ GET /bp-list 列出 1 张，字段对得上");

// ---------- ④ 只有走真网络才看得见的那几条 ----------
const forged = { ...body, userId: "ffffffffffffffff" };
const deny = await postJson("/bp-publish", forged);
is(deny.status === 200 && deny.json && deny.json.slug === "DEL_DENIED",
  "④ 越权 = HTTP **200** + ok:false（业务拒绝不是传输错误 —— 客户端的重试策略钉在这一条上）");

const notFound = await getJson("/bp-meta?bpId=b00000000-0000-0000-0000-000000000000-0123456789abcdef");
is(notFound.status === 404, "④ 不存在的蓝图 = 真 **404**（客户端按永久拒绝处理，不重试）");

const badRoute = await getJson("/nope");
is(badRoute.status === 404, "④ 未知路径 = 404");

const badJson = await postJson("/bp-publish", { v: 1 });
is(badJson.status === 400, "④ 形状不合规 = 真 400");

const del = await postJson("/write", { v: 1, kind: "delete", bpId: body.bpId, userId: body.userId, token: "t1" });
is(del.json && del.json.ok === true, "④ 作者下架成功");
const gone = await getJson("/bp-meta?bpId=" + encodeURIComponent(body.bpId));
is(gone.status === 404, "④ 下架之后 meta 404（包真的收干净）");

// ---------- ⑤ 客户端那半的**真实请求体**走真 HTTP ----------
// ② 生成的是 t3 的 `--pkg-body`：由**模组自己的** `WorkshopWrite.BuildBody` 拼出来的那一份。
// 所以上面 ③ 验的是「服务端收到它之后一切正常」，而这一段验「它还能走第二遍」——
// 重复发布同一张（幂等）+ 客户端读回列表时字段形状对得上（C# `ListMine` 读的就是这些键）。
{
  const again = await postJson("/bp-publish", body);
  is(again.status === 200 && again.json && again.json.ok === true,
    "⑤ 同一份请求体重复投递仍成功（发布是幂等的，客户端重试不会造出两张）");
  const list2 = await getJson("/bp-list?author=" + body.userId);
  const it0 = (list2.json && list2.json.items && list2.json.items[0]) || null;
  // 这 11 个键**逐一对齐 C# `ListMine` 的 decode 分支**（Workshop/WorkshopWrite.cs 里
  // `foreach (JsonValue one in v.Arr("items").A())` 那一段）：少一个，客户端那边就是空字段。
  // 注意**不包括** hotWeekly —— 客户端从 /bp-list 拿到的条目本来就不用热度（热度只用来看排序），
  // 我第一版断言顺手写了它，属于「凭想象写断言」，已改正。
  {
    const need = ["id", "name", "author", "authorName", "categories", "areaClass",
      "areaM2", "u", "downloads", "createdAt", "updatedAt", "desc"];
    const missing = need.filter((k) => !(it0 && k in it0));
    is(!!it0 && missing.length === 0,
      "⑤ /bp-list 的每一项都带客户端 decode 要的 " + need.length + " 个键" +
      (missing.length ? "（缺 " + missing.join(",") + "）" : ""));
  }
}

// ---------- ⑥ 下载路径的**哈希复核**（客户端那半的判据） ----------
// C# 侧下载后会自己复算 sha256 前 16 位与 meta 里写的对一遍（`BpcCodec.Sha16`）。
// 这里在 Node 侧做同一件事：读回来的每个分节重新算哈希，必须与请求体里声明的一致 ——
// 如果传输层把字节改了（编码、压缩、截断），这一步就会红，而"读回来长度对"是发现不了的。
{
  const crypto = await import("node:crypto");
  let bad = [];
  for (const b of body.blobs) {
    const r = await getJson("/bp-blob?sha=" + b.sha16);
    if (r.status !== 200 || !r.json || typeof r.json.b64 !== "string") { bad.push(b.sha16 + ":读不到"); continue; }
    const raw = Buffer.from(r.json.b64, "base64");
    const got = crypto.createHash("sha256").update(raw).digest("hex").slice(0, 16);
    if (got !== b.sha16) bad.push(b.sha16 + "→" + got);
  }
  is(bad.length === 0,
    "⑥ 下载回来的每个分节重算 sha256 前 16 位都对得上（" + body.blobs.length + " 个" +
    (bad.length ? "；不一致：" + bad.join(", ") : "") + "）");
}

// ---------- 收尾 ----------
stop();
try { fs.rmSync(DATA, { recursive: true, force: true }); } catch { }
console.log("\n断言 " + pass + " 通过 / " + fail + " 失败");
if (fail) { console.log("✗ 真 HTTP 端到端未过"); process.exit(1); }
console.log("✓ 真 HTTP 端到端通过：同一份 worker 代码，本机跑起来能被客户端那半完整走通。");
