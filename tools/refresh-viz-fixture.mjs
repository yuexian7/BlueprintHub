/**
 * 刷新「预览台那张真实面貌图」的夹具。
 *
 * 为什么要有这一条：v0.12.0 需求 6 之后，上传视图左边那张图是 **Bpc/VizSvg 真画出来的 SVG**。
 * 预览台（tools/dev-preview.mjs）是离线跑的，它自己画不出那张图（渲染器是 C# 纯函数），
 * 于是它读 `tools/fixtures/viz-real.svg` 当替身 —— 但那份替身必须是**真渲染器的输出**，
 * 否则截图与断言验的都是一个假东西（v0.11 的等距替身就是这么漂掉的）。
 *
 * 做法：让 t3 把夹具那一景画出来（`--viz`），挑其中一张复制成固定文件名。
 * 改过渲染器之后跑一次这条，截图与预览台就跟着更新。
 *
 *   node tools/refresh-viz-fixture.mjs
 */
import { spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const OUT = path.join(ROOT, "tools", "fixtures");
const TMP = path.join(os.tmpdir(), "BlueprintHub", "viz-fixture-" + Date.now().toString(16));

fs.mkdirSync(OUT, { recursive: true });

console.log("→ 让 t3 画出夹具那一景…");
const r = spawnSync("dotnet", ["run", "--project", "tests/t3", "-c", "Release", "--", "--viz", TMP], {
  cwd: ROOT, encoding: "utf8",
});
if (r.status !== 0) {
  console.error("✗ t3 --viz 失败：");
  console.error((r.stdout || "") + (r.stderr || ""));
  process.exit(1);
}

// seed 0 是「默认视角」，用哪一张都行 —— 固定 seed 0 是为了让 diff 有意义（同一景每次同一张）
const src = path.join(TMP, "viz-seed0.svg");
if (!fs.existsSync(src)) {
  console.error("✗ 没找到 " + src + "（--viz 应该写出 viz-seed0.svg）");
  process.exit(1);
}
const dst = path.join(OUT, "viz-real.svg");
fs.copyFileSync(src, dst);
const kb = Math.round(fs.statSync(dst).size / 1024);
console.log("✓ 已刷新 " + path.relative(ROOT, dst) + "（" + kb + " KB）");

// 顺手把空图那张也留一份：界面在「没选区 / 还没画」时显示的就是它，截图里要对得上
const empty = path.join(TMP, "viz-empty.svg");
if (fs.existsSync(empty)) {
  fs.copyFileSync(empty, path.join(OUT, "viz-empty.svg"));
  console.log("✓ 已刷新 tools/fixtures/viz-empty.svg");
}

try { fs.rmSync(TMP, { recursive: true, force: true }); } catch { /* 临时目录删不掉不影响结果 */ }
console.log("改过 Bpc/VizSvg.cs 之后记得重跑这一条，否则预览台与截图还停在旧图上。");
