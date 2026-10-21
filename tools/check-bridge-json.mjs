#!/usr/bin/env node
/**
 * 桥层 JSON 结构门禁：node tools/check-bridge-json.mjs
 *
 * 为什么必须有这一道（2026-10-21 的真实事故）：
 * `WriteUpload` 里少了一个 `w.End()`（`BeginArr("infoAssets")` 没有闭合）。后果不是"上传页少一项"，
 * 而是**整条状态 JSON 差一层** —— `JsonWriter.Parse` 抛 `JSON 未闭合，剩 1 层`，
 * `Build()` 被兜底成 `{"status":"error","statusSlug":"ERR_TITLE","statusDetail":"JsonException"}`，
 * 于是玩家看到「无法连接工坊」，顺带右上角登录、区面板那颗上传按钮**一起消失**（都由同一条状态驱动）。
 *
 * 为什么 t3 和 verify-ui 都没抓到：
 *  · t3 编不动 `Systems/UI/BlueprintHubUISystem.cs`（它 `using Game.*` / `Unity.*`），桥层从来不在离线范围里；
 *  · verify-ui 打的是预览台（Node 里那份替身），它自己的 JSON 是手写的，不经过 `JsonWriter`。
 * 两边都不跑这条 getter ⇒ 这一类错误**只能等玩家撞上**。这个脚本就是补那一段：
 * 不编译、不运行，只**静态数括号**，把 `BeginObj/BeginArr` 与 `End()` 逐个配对。
 *
 * 判据（三条，都是静态可判）：
 *  ① 每个 `WriteXxx(JsonWriter w)` 方法里，`BeginObj/BeginArr` 总数 == `End()` 总数；
 *  ② 方法结束时栈必须为空（不能"多关"也不能"少关"）；
 *  ③ `try { ... } catch { ... }` 里 `Begin` 的东西不能跨到 try 外面才 `End`
 *     （那样异常路径会漏掉闭合，而正常路径又可能多关一层）。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const SRC = path.join(ROOT, "Systems", "UI", "BlueprintHubUISystem.cs");

if (!fs.existsSync(SRC)) {
  console.error("✗ 找不到 " + SRC);
  process.exit(2);
}
const text = fs.readFileSync(SRC, "utf8");
const lines = text.split("\n");

let pass = 0, fail = 0;
const ok = (m) => { pass++; console.log("  ✓ " + m); };
const bad = (m) => { fail++; console.log("  ✗ " + m); };

/** 找所有以 `void WriteXxx(JsonWriter` 或 `string Build(` 开头的桥层 JSON 方法。 */
function findMethods() {
  const out = [];
  const re = /^\s{8}(?:private|internal|public)\s+[\w<>\[\]]+\s+(\w+)\s*\(([^)]*JsonWriter[^)]*)\)\s*$/;
  for (let i = 0; i < lines.length; i++) {
    const m = re.exec(lines[i]);
    if (!m) continue;
    // 方法体结束：下一个同级方法声明
    let j = i + 1;
    while (j < lines.length && !/^\s{8}(?:private|internal|public)\s+[\w<>\[\]]+\s+\w+\s*\(/.test(lines[j])) j++;
    out.push({ name: m[1], start: i, end: j });
  }
  return out;
}

/** 在给定行区间里数 Begin/End，并检测 try 边界。 */
function analyze(m) {
  let depth = 0, maxDepth = 0;
  const stack = [];
  const crossesTry = [];
  let tryDepth = null;         // 进入 try 时的深度
  let tryStartLine = 0;
  for (let i = m.start; i < m.end; i++) {
    const line = lines[i];
    // 跳过注释行（注释里写 BeginObj 会干扰计数 —— 这一版就踩过）
    const code = line.replace(/\/\/.*$/, "");

    if (/\btry\s*$|\btry\s*\{/.test(code) && tryDepth === null) {
      tryDepth = depth;
      tryStartLine = i + 1;
    }
    if (/\bcatch\s*(\(|\{)/.test(code) && tryDepth !== null) {
      if (depth !== tryDepth) {
        crossesTry.push({
          line: tryStartLine,
          detail: "try 内 Begin 了 " + (depth - tryDepth) + " 层却到 catch 都没关（深度 " + depth + "，进 try 时 " + tryDepth + "）",
        });
      }
      tryDepth = null;
    }

    const begins = [...code.matchAll(/\bw\.Begin(Obj|Arr)\(\s*(?:"([^"]*)")?/g)];
    for (const b of begins) {
      stack.push({ line: i + 1, kind: b[1], name: b[2] || "(元素)" });
      depth++; if (depth > maxDepth) maxDepth = depth;
    }
    const ends = (code.match(/\bw\.End\(\)/g) || []).length;
    for (let k = 0; k < ends; k++) {
      if (stack.length === 0) {
        stack.push({ line: i + 1, kind: "EXTRA_END", name: "多出来的 End()" });
        depth--;
        continue;
      }
      stack.pop();
      depth--;
    }
  }
  return { depth, maxDepth, stack, crossesTry };
}

console.log("桥层 JSON 结构门禁（" + path.relative(ROOT, SRC) + "）\n");

const methods = findMethods();
if (!methods.length) {
  bad("一个桥层 JSON 方法都没找到 —— 正则失效了？这道门禁会变成假绿");
  process.exit(1);
}

for (const m of methods) {
  const r = analyze(m);
  if (r.depth === 0 && r.stack.length === 0 && r.crossesTry.length === 0) {
    ok(m.name + "：Begin/End 配对（最深 " + r.maxDepth + " 层）");
  } else {
    const why = [];
    if (r.depth !== 0) why.push("净差 " + (r.depth > 0 ? "+" : "") + r.depth);
    for (const s of r.stack) why.push("行" + s.line + " " + (s.kind === "EXTRA_END" ? s.name : s.kind + " \"" + s.name + "\" 未闭合"));
    for (const c of r.crossesTry) why.push("行" + c.line + " " + c.detail);
    bad(m.name + "：Begin/End 不配对 —— " + why.join("；"));
  }
}

// 额外一条：`m_CacheJson` 的兜底分支必须带 statusSlug（否则前端只能显示裸 slug）
if (/statusSlug\\":\\"ERR_TITLE/.test(text) || /"statusSlug":"ERR_TITLE"/.test(text) || text.includes('\\"statusSlug\\":\\"ERR_TITLE\\"')) {
  ok("Build 的异常兜底带 ERR_TITLE（前端至少能说一句「无法连接工坊」）");
} else {
  bad("Build 的异常兜底没有 statusSlug —— 前端会显示裸 slug");
}

console.log("\n" + (fail ? "✗ " + fail + " 项不通过（桥层 JSON 会整条坏掉，必须修）" : "✓ 全部通过（" + pass + " 项）"));
process.exit(fail ? 1 : 0);
