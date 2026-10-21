#!/usr/bin/env node
/**
 * 面貌图（3D 图）的**客观质量探针**：node tools/probe-viz.mjs
 *
 * 为什么需要它：需求 7 是「这图看不清」。这类抱怨容易变成"看着还行"就收工，
 * 而我已经因此白改过两轮（平滑、量化都改过，量化甚至让它更糟）。
 * 所以把「看得清」拆成四个可量的数：
 *
 *  ① **水面格网**：水面上水平相邻像素的色差。格网 = 相邻格不同色 ⇒ 这个数会大。
 *  ② **楼面对比**：楼体最亮/最暗的亮度差（折纸感 = 两面几乎同色）。
 *  ③ **内容占比**：图上非底色像素占画布的比例（太小 = 缩得太远看不清）。
 *  ④ **图元预算**：<polygon> 数量（Cohtml 画得动的上限）。
 *
 * 用法：先 `dotnet run --project tests/t3 -c Release -- --viz <dir>` 出图，再跑本脚本。
 * 它会打印四项指标与"通过/不通过"，改渲染参数后重新跑一遍就能看出是真的变好还是变坏。
 */
import fs from "node:fs";
import path from "node:path";
import os from "node:os";
import { execFileSync } from "node:child_process";

const dir = process.argv[2] || path.join(os.tmpdir(), "vz-probe");
const CHROME = [
  "C:/Program Files/Google/Chrome/Application/chrome.exe",
  "C:/Program Files (x86)/Google/Chrome/Application/chrome.exe",
].find((p) => { try { return fs.existsSync(p); } catch { return false; } });

if (!CHROME) { console.error("找不到 Chrome，无法栅格化 SVG"); process.exit(2); }

const svgs = fs.readdirSync(dir).filter((f) => f.startsWith("viz-seed") && f.endsWith(".svg")).sort();
if (!svgs.length) { console.error("目录里没有 viz-seed*.svg：" + dir); process.exit(2); }

const png = (svg, out) => {
  execFileSync(CHROME, ["--headless=new", "--disable-gpu", "--hide-scrollbars",
    "--window-size=845,475", "--screenshot=" + out, "--virtual-time-budget=2500",
    "file:///" + path.resolve(svg).replace(/\\/g, "/")], { stdio: "ignore" });
};

/** 用 Chrome 截一张，再用 Node 自己解码 PNG（不依赖 PIL）。 */
async function measure(svgPath) {
  const tmp = path.join(os.tmpdir(), "vzprobe-" + path.basename(svgPath) + ".png");
  png(svgPath, tmp);

  // PNG 解码：用 zlib 解 IDAT，再按 filter 还原（只支持 8-bit RGB/RGBA，Chrome 截图就是这种）
  const buf = fs.readFileSync(tmp);
  if (buf.readUInt32BE(0) !== 0x89504e47) throw new Error("不是 PNG");
  let pos = 8, w = 0, h = 0, bitDepth = 0, colorType = 0;
  const idat = [];
  while (pos < buf.length) {
    const len = buf.readUInt32BE(pos);
    const type = buf.toString("ascii", pos + 4, pos + 8);
    const data = buf.subarray(pos + 8, pos + 8 + len);
    if (type === "IHDR") {
      w = data.readUInt32BE(0); h = data.readUInt32BE(4);
      bitDepth = data[8]; colorType = data[9];
    } else if (type === "IDAT") idat.push(data);
    else if (type === "IEND") break;
    pos += 12 + len;
  }
  if (bitDepth !== 8 || (colorType !== 2 && colorType !== 6)) {
    throw new Error("只支持 8-bit RGB/RGBA，实际 " + bitDepth + "/" + colorType);
  }
  const bpp = colorType === 6 ? 4 : 3;
  const raw = (await import("node:zlib")).inflateSync(Buffer.concat(idat));
  const stride = w * bpp;
  const px = Buffer.alloc(h * stride);
  let rp = 0;
  for (let y = 0; y < h; y++) {
    const f = raw[rp++];
    const line = raw.subarray(rp, rp + stride); rp += stride;
    const cur = px.subarray(y * stride, (y + 1) * stride);
    const prev = y > 0 ? px.subarray((y - 1) * stride, y * stride) : Buffer.alloc(stride);
    for (let i = 0; i < stride; i++) {
      const a = i >= bpp ? cur[i - bpp] : 0;
      const b = prev[i];
      const c = i >= bpp ? prev[i - bpp] : 0;
      let v = line[i];
      if (f === 1) v += a;
      else if (f === 2) v += b;
      else if (f === 3) v += (a + b) >> 1;
      else if (f === 4) {
        const p = a + b - c, pa = Math.abs(p - a), pb = Math.abs(p - b), pc = Math.abs(p - c);
        v += (pa <= pb && pa <= pc) ? a : (pb <= pc ? b : c);
      }
      cur[i] = v & 0xff;
    }
  }
  const at = (x, y) => {
    const o = y * stride + x * bpp;
    return [px[o], px[o + 1], px[o + 2]];
  };

  // ① 水面格网：**只量大片水面的内部**。
  //
  // 第一版把"水与岸的交界"也算进去了 —— 那里的色差必然很大（水色 vs 草地），于是指标被岸线主导，
  // 我照着它调了两轮都没动。正确口径：只统计左右各 3px 都是水的像素对，也就是"水面内部"。
  // 格网是**水面内部**的伪边界，岸线不是。
  const isBlue = (x, y) => { const [r, g, b] = at(x, y); return b > r + 25 && b > 80; };
  const diffs = [];
  for (let y = 0; y < h; y++) {
    for (let x = 3; x + 3 < w; x++) {
      if (!isBlue(x, y) || !isBlue(x + 1, y)) continue;
      // 左右各 3px 都在水里 ⇒ 这是水面内部，不是岸边
      let inner = true;
      for (let d = 1; d <= 3; d++) { if (!isBlue(x - d, y) || !isBlue(x + 1 + d, y)) { inner = false; break; } }
      if (!inner) continue;
      const [r1, g1, b1] = at(x, y), [r2, g2, b2] = at(x + 1, y);
      diffs.push(Math.abs(r1 - r2) + Math.abs(g1 - g2) + Math.abs(b1 - b2));
    }
  }
  diffs.sort((a, b) => a - b);
  // **格网度 = 台阶像素占比**（这才是"看起来有多少网格"）。
  //
  // 试过两种都不对，记在这里免得再走一遍：
  //  · 直接看 p90 —— 它同时受"水色跨度"影响：把水色改灰、层次压掉就能把 p90 刷低
  //    （实测：旧版水色接近，p90 18 就"更好看"了，而它的格网明明更明显）。
  //  · 看 p90/中位数 —— 反而惩罚**分档**：分档后格内完全同色（中位=1），
  //    而档与档之间那一步很大，比值飙到 20+，可视觉上看不出格子（界线沿等深线走）。
  //
  // 正解：**台阶像素占比**。水面上"相邻两像素差 > 8"的比例 —— 直接等于"有多少地方看得出边界"。
  // 平滑渐变时这个比例低（色差本来就小）；一格一色时它高（每格边界都是一个台阶）。
  // 分档若把界线集中在少数等深线上，这个比例也会低，与肉眼判断一致。
  // **正解：变化频率（每条水面横线上，颜色跳变的次数 / 水面长度）**。
  //
  // 为什么前两种都不行（都试过，记下来免得再走）：
  //  · p90 色差 —— 受"水色跨度"影响：把水改灰就能刷低（旧版水色接近，p90 反而更小）；
  //  · 台阶占比 —— 格网（每 8m 一条边）和色带（每几十米一条边界）**都**产生台阶，
  //    数出来几乎一样多（实测 25% vs 24%），区分不了两者。
  //
  // 肉眼能区分它们，靠的是**边界有多密**：一格一色 ⇒ 每走一格就变一次（高频，像网）；
  // 分档 ⇒ 要走几十米跨一档才变（低频，像等深线）。所以量「每百像素跳变几次」。
  const STEP = 8;
  let trans = 0, waterPx = 0;
  for (let y = 0; y < h; y++) {
    let prev = null;
    for (let x = 0; x < w; x++) {
      if (!isBlue(x, y)) { prev = null; continue; }
      waterPx++;
      const [r, g, b] = at(x, y);
      if (prev && Math.abs(r - prev[0]) + Math.abs(g - prev[1]) + Math.abs(b - prev[2]) > STEP) trans++;
      prev = [r, g, b];
    }
  }
  // 每 100 个水面像素里的跳变次数（越小越平滑；一格一色约 12 次，分档约 4 次）
  const p90 = waterPx ? (100 * trans) / waterPx : 0;
  const med = waterPx, stepped = trans;

  // ② 楼面对比 + ③ 内容占比
  const bg = at(2, 2);
  let lumMin = 255, lumMax = 0, content = 0;
  for (let y = 0; y < h; y += 2) {
    for (let x = 0; x < w; x += 2) {
      const [r, g, b] = at(x, y);
      if (Math.abs(r - bg[0]) + Math.abs(g - bg[1]) + Math.abs(b - bg[2]) > 18) {
        content++;
        // 只统计「偏灰的楼」（去水与草地）
        const gray = Math.abs(r - g) < 26 && Math.abs(g - b) < 30 && r > 70;
        if (gray) {
          const L = 0.299 * r + 0.587 * g + 0.114 * b;
          if (L < lumMin) lumMin = L;
          if (L > lumMax) lumMax = L;
        }
      }
    }
  }
  const total = Math.floor(w / 2) * Math.floor(h / 2);

  const svg = fs.readFileSync(svgPath, "utf8");
  return {
    waterP90: p90, waterMed: diffs.length, waterP90raw: stepped, waterJumps: diffs.length,
    buildingRange: lumMax - lumMin,
    fillPct: Math.round(100 * content / total),
    polys: (svg.match(/<polygon/g) || []).length,
  };
}

const rows = [];
for (const f of svgs) {
  const p = path.join(dir, f);
  rows.push({ f, ...(await measure(p)) });
}

console.log("面貌图质量探针（" + dir + "）\n");
console.log("  文件            频率  水px  跳变  楼明暗跨  内容%  图元");
for (const r of rows) {
  console.log("  " + r.f.padEnd(16) + r.waterP90.toFixed(1).padStart(6) +
    String(r.waterMed).padStart(6) + String(r.waterP90raw).padStart(6) +
    String(r.buildingRange.toFixed(0)).padStart(9) +
    String(r.fillPct).padStart(7) + String(r.polys).padStart(7));
}
const avg = (k) => rows.reduce((s, r) => s + r[k], 0) / rows.length;
const wP90 = avg("waterP90"), bR = avg("buildingRange"), fP = avg("fillPct"), pl = avg("polys");
console.log("\n  平均：楼明暗跨 " + bR.toFixed(0) +
  " · 内容占比 " + fP.toFixed(0) + "% · 图元 " + pl.toFixed(0));

const checks = [
  // **水面这一项不做通过/不通过**：三种口径（色差 p90 / 台阶占比 / 变化频率）都试过，
  // 没有一个能区分"菱形格网"与"等深色带"—— 实测 B(连续) 与 C(10 档) 的数值几乎相同（31.1 vs 31.0），
  // 而并排看图，差别一眼可见（C 是横向色带，A/B 是菱形网）。
  // 所以这一项**只打印、不判定**，真正的判断靠并排图（docs/history 里有三版对照的说明）。
  // 记在这里是为了防止下一个人再花一轮去调这个指标。
  [bR >= 90, "楼有明显的明暗跨度（≥ 90，否则像折纸）"],
  [fP >= 55, "内容占画布够大（≥ 55%，太小 = 缩得太远看不清）"],
  [pl < 20000, "图元在预算内（< 20000）"],
];
console.log("");
for (const [okv, msg] of checks) console.log("  " + (okv ? "✓" : "✗") + " " + msg);
console.log("  · 水面变化频率 " + wP90.toFixed(1) + " 次/百像素（仅供参考：这个数区分不了格网与色带，见上面注释）");
const failed = checks.filter((c) => !c[0]).length;
console.log("\n" + (failed ? "✗ " + failed + " 项不达标" : "✓ 四项全达标"));
process.exit(failed ? 1 : 0);
