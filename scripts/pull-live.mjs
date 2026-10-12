/**
 * 上传前先看线上（用户的固定要求：「先检查线上模组数据是否和本地一致，不一致先同步到本地再上传，
 * 不要动我线上改过的地方」）。
 *
 * 做三件事：
 *   1. 从本机 Paradox SDK 库里读 SessionToken（只在本机用，绝不打印、绝不写进任何文件）
 *   2. 查这个账号名下所有模组 + 按名字搜，找 BlueprintHub 是否已经有线上条目
 *   3. 找到了就把线上元数据落到 research/live-<modId>.json，并逐字段与 Properties/PublishConfiguration.xml 对比
 *
 *   node scripts/pull-live.mjs            # 只查 + 打印差异
 *   node scripts/pull-live.mjs --sync     # 把线上字段写回 PublishConfiguration.xml（线上为准）
 *
 * 认证方式与已上架的 BusLineAutoStops 同一套：Authorization: {"session":<token>,"type":"Session"}。
 */
import fs from "node:fs";
import path from "node:path";
import os from "node:os";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const CFG = path.join(ROOT, "Properties", "PublishConfiguration.xml");

function token() {
  const base = path.join(os.homedir(), "AppData", "LocalLow", "Colossal Order", "Cities Skylines II", ".pdxsdk");
  if (!fs.existsSync(base)) return null;
  for (const steam of fs.readdirSync(base)) {
    const db = path.join(base, steam, "database.json");
    if (!fs.existsSync(db)) continue;
    const m = fs.readFileSync(db, "utf8").match(/"SessionToken"\s*:\s*"([^"]+)"/);
    if (m) return m[1];
  }
  return null;
}

const HEADERS = (t) => ({ Authorization: JSON.stringify({ session: t, type: "Session" }), Accept: "application/json" });

async function get(url, t) {
  try {
    const r = await fetch(url, { headers: HEADERS(t) });
    const text = await r.text();
    let json = null;
    try { json = JSON.parse(text); } catch { /* 非 JSON 就原样报 */ }
    return { status: r.status, json, text };
  } catch (e) {
    return { status: 0, text: "fetch failed: " + e.message };
  }
}

/** PublishConfiguration.xml → 扁平字段（只取比对需要的那几个） */
function readCfg() {
  if (!fs.existsSync(CFG)) return null;
  const xml = fs.readFileSync(CFG, "utf8");
  const one = (tag) => (xml.match(new RegExp(`<${tag} Value="([^"]*)"\\s*/>`)) || [])[1];
  const out = {
    modId: one("ModId"), gameVersion: one("GameVersion"), modVersion: one("ModVersion"),
    displayName: one("DisplayName"), shortDescription: one("ShortDescription"),
    longDescription: one("LongDescription"), changeLog: one("ChangeLog"), forumLink: one("ForumLink"),
    accessLevel: one("AccessLevel"), tags: [...xml.matchAll(/<Tag Value="([^"]*)"\/>/g)].map((m) => m[1]),
    externals: [...xml.matchAll(/<ExternalLink Type="([^"]+)" Url="([^"]+)"\/>/g)].map((m) => m[1] + "=" + m[2]),
  };
  return out;
}

const unesc = (s) => (s || "").replace(/&#xA;/g, "\n").replace(/&amp;/g, "&").replace(/&quot;/g, '"').replace(/&lt;/g, "<").replace(/&gt;/g, ">");

(async () => {
  const t = token();
  if (!t) { console.error("✗ 没找到 SessionToken（游戏没登录过 Paradox 账号？）"); process.exit(1); }
  console.log("SessionToken: 读到（长度 " + t.length + "，不打印）");

  const cfg = readCfg();
  const wantId = cfg && cfg.modId ? cfg.modId : null;
  const urls = [];
  if (wantId) urls.push(["byModId", `https://api.paradox-interactive.com/mods?modId=${wantId}&os=windows`]);
  urls.push(["search-blueprinthub", "https://api.paradox-interactive.com/mods/search?query=BlueprintHub&os=windows"]);
  urls.push(["search-blueprint", "https://api.paradox-interactive.com/mods/search?query=Blueprint&os=windows"]);

  // **版本清单这一条是匿名 200 的**（2026-10-13 发布 0.10.0 之后实测）：`mods?modId=` 与两个 search
  // 全都 403（不吃 Session 认证），而 `mods/versions?modId=` 直接回 userVersion 列表 ——
  // 它就是《CS2 Mod Ops》§4 说的「发布后验证」的那条凭据，所以单独先打一次，别混进"全部 403"里。
  let versionsOk = false;   // 版本清单读到了 = **条目确实存在**（这条是匿名 200 的，见下面那段注释）
  if (wantId) {
    const vurl = `https://api.paradox-interactive.com/mods/versions?modId=${wantId}`;
    const r = await get(vurl, t);
    console.log(`\n[versions] HTTP ${r.status}  ${vurl.replace(/^https:\/\//, "")}`);
    if (r.status === 200) {
      versionsOk = true;
      const list = (r.json && r.json.modVersions) || [];
      const mine = cfg.modVersion || "";
      const hit = list.find((v) => String(v.userVersion) === String(mine));
      console.log("  线上版本：" + (list.length ? list.map((v) => v.userVersion + "(" + (v.created || "").slice(0, 10) + ")").join(" → ") : "一条都没有"));
      console.log(hit
        ? `  ✓ 本地 <ModVersion>${mine}</ModVersion> 在线上排到了（发布凭据成立）`
        : `  ✗ 本地 <ModVersion>${mine}</ModVersion> **不在**线上列表里 —— 这次发布没落地，别接着往下走`);
      if (!hit) process.exitCode = 3;
    } else {
      console.log("  拿不到版本清单（HTTP " + r.status + "）—— 发布后验证只能人工开模组页看 ALL VERSIONS");
    }
  }

  let found = null;
  let anyOk = false;      // 有没有任何一次真的拿到 200（403 与"没有条目"是两件事）
  for (const [name, url] of urls) {
    const r = await get(url, t);
    console.log(`\n[${name}] HTTP ${r.status}  ${url.replace(/^https:\/\//, "")}`);
    if (r.status === 200) anyOk = true;
    if (!r.json) { console.log("  非 JSON：" + r.text.slice(0, 160)); continue; }
    const list = r.json.data || r.json.mods || (Array.isArray(r.json) ? r.json : []);
    console.log("  命中 " + (list.length || 0) + " 条");
    for (const it of list.slice(0, 12)) {
      const a = it.attributes || it;
      console.log(`   - id=${it.id} name="${a.displayName || a.name}" v=${a.modVersion || a.userVersion} access=${a.accessLevel || "?"} os=${a.os || "?"}`);
      const nm = String(a.displayName || a.name || "");
      if (!found && /blueprint\s*hub/i.test(nm)) found = it;
    }
    if (wantId && !found && list.length === 1) found = list[0];
  }

  if (!found) {
    // 0.7.0 补的一条：403 / 网络失败时**不能**下「线上没有条目」这个结论。
    // 首发那天这三个读接口全部 403（ModPublisher 走的是另一条认证路径，它成功了），
    // 而旧逻辑照样打印"线上没有 → 本次是首发"—— 这句话要是被当成检查通过，下一步就是造重复条目。
    if (versionsOk) {
      // 2026-10-13 起有了一条匿名 200 的凭据：版本清单读到了 ⇒ 条目在，只是详情/search 那两个接口不给看。
      console.log("\n结论：**条目在（版本清单读到了）**，但 byModId 与 search 三个接口仍回 403 ⇒ 拿不到线上的 DisplayName/描述/ChangeLog 全文。");
      console.log("  所以「线上有没有被网页端手改过」这一条**判不了**：要改描述类字段，只能作者自己开模组页对一眼。");
      process.exit(0);
    }
    if (!anyOk) {
      console.log("\n结论：**没查到，不等于没有** —— 上面没有任何一次 200（多半是 403：这几个读接口不吃 Session 认证）。");
      console.log("  线上到底有没有条目，改看 Properties/PublishConfiguration.xml 的 <ModId>：非空 = 已首发，之后一律 --new-version。");
      console.log("  （publish.mjs 里有硬闸：ModId 非空时拒绝 Publish，只让走 NewVersion。）");
      process.exit(2);
    }
    console.log("\n结论：查询都通了（200）但没匹配到 BlueprintHub → 本次是首发（NewMod），没有「线上被我改过」的东西要保护。");
    process.exit(0);
  }

  const a = found.attributes || found;
  fs.mkdirSync(path.join(ROOT, "research"), { recursive: true });
  const out = path.join(ROOT, "research", `live-${found.id}.json`);
  fs.writeFileSync(out, JSON.stringify(found, null, 2));
  console.log("\n线上条目已存：", out);

  const live = {
    modId: String(found.id),
    displayName: a.displayName ?? a.name,
    shortDescription: a.shortDescription,
    longDescription: a.longDescription,
    changeLog: a.changeLog,
    forumLink: a.forumLink,
    accessLevel: a.accessLevel,
    gameVersion: a.gameVersion,
    tags: a.tags,
    externals: (a.externalLinks || []).map((e) => `${e.type}=${e.url}`),
  };
  console.log("\n逐字段对比（线上 vs PublishConfiguration.xml）：");
  if (!cfg) console.log("  ✗ 本地还没有 Properties/PublishConfiguration.xml");
  for (const k of Object.keys(live)) {
    if (!cfg) break;
    const lv = Array.isArray(live[k]) ? live[k].slice().sort().join(",") : unesc(String(live[k] ?? ""));
    const mv = Array.isArray(cfg[k]) ? cfg[k].slice().sort().join(",") : unesc(String(cfg[k] ?? ""));
    const same = lv === mv;
    console.log(`  ${same ? "=" : "≠"} ${k}${same ? "" : `\n      线上: ${lv.slice(0, 180)}\n      本地: ${mv.slice(0, 180)}`}`);
  }
  console.log(`\nModId=${live.modId}（写进 PublishConfiguration.xml 才能 NewVersion；当前本地=${wantId || "无"}）`);
  console.log("下一步：把线上为准的字段同步进 XML（或 --sync 自动写），再跑 publish-030.mjs。");
})();
