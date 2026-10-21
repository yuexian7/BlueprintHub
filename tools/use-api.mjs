#!/usr/bin/env node
/**
 * 切换游戏的写入服务地址（`ModsData/BlueprintHub/write-config.json`）。
 *
 *   node tools/use-api.mjs local       # 指向本机 tools/local-worker.mjs（http://127.0.0.1:8701）
 *   node tools/use-api.mjs cloud       # 指向已部署的 Cloudflare Worker
 *   node tools/use-api.mjs off         # 关掉写入通道（改名成 .off，面板回到只读）
 *   node tools/use-api.mjs             # 只显示现在指向哪
 *
 * 为什么需要这个工具：`*.workers.dev` 在部分网络里被 DNS 污染（解析到别的 IP、连接被拒），
 * 于是「服务已经部署好了」和「游戏连得上」是两件事。本机那份（同一份 worker 源码）不受影响，
 * 所以验收交互时用 local、真实部署用 cloud，两边随时可切。
 *
 * `off` 用**改名**而不是删除：玩家的配置不该被脚本抹掉，改回来就能恢复。
 */
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

const CFG_DIR = path.join(os.homedir(), "AppData", "LocalLow", "Colossal Order",
  "Cities Skylines II", "ModsData", "BlueprintHub");
const CFG = path.join(CFG_DIR, "write-config.json");
const OFF = CFG + ".off";

/** 已部署的地址（与 scripts/deploy-worker.mjs 打印的一致）。 */
// v0.13.0：**自有域名**（`*.workers.dev` 在部分网络被 DNS 污染，自有域名不走那条路）。
// 绑定方式：Cloudflare 里加一条 AAAA `bp` → `100::`（proxied）+ Worker 路由 `bp.deepsuck.icu/*`。
const CLOUD = "https://bp.deepsuck.icu";
const LOCAL = "http://127.0.0.1:8701";

const want = (process.argv[2] || "").toLowerCase();

const show = () => {
  const live = fs.existsSync(CFG) ? fs.readFileSync(CFG, "utf8").trim() : null;
  if (live) {
    let url = "(解析失败)";
    try { url = JSON.parse(live).worker || "(空)"; } catch { }
    console.log("当前写入服务：" + url);
    console.log("  （配置文件 " + CFG + "）");
  } else if (fs.existsSync(OFF)) {
    console.log("当前写入服务：已关闭（配置文件是 write-config.json.off）");
    console.log("  打开：node tools/use-api.mjs local   或   cloud");
  } else {
    console.log("当前写入服务：没有配置（面板只读：不能上传、点赞、评论）");
  }
};

if (!want) { show(); process.exit(0); }

if (want === "off") {
  if (fs.existsSync(CFG)) {
    fs.renameSync(CFG, OFF);
    console.log("✓ 写入服务已关闭（改名成 write-config.json.off）");
  } else {
    console.log("· 本来就是关着的");
  }
  show();
  process.exit(0);
}

const url = want === "local" ? LOCAL : want === "cloud" ? CLOUD : null;
if (!url) {
  console.error("用法：node tools/use-api.mjs [local|cloud|off]");
  process.exit(2);
}

fs.mkdirSync(CFG_DIR, { recursive: true });
fs.writeFileSync(CFG, JSON.stringify({ worker: url }, null, 2) + "\n", "utf8");
// 如果之前是 off，把它删掉（留着会让人困惑「到底哪份生效」）
if (fs.existsSync(OFF)) { try { fs.unlinkSync(OFF); } catch { } }
console.log("✓ 写入服务 → " + url);
if (want === "local") {
  console.log("  · 记得先另开一个终端跑：node tools/local-worker.mjs --port=8701");
} else {
  console.log("  · 如果这个地址在你的网络里连不上（DNS 污染），用 `node tools/use-api.mjs local` 切回本机");
}
show();
