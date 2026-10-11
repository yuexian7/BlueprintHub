#!/usr/bin/env node
/**
 * 门禁：TSX 里用到的 bph-* 类名必须在 styles.ts 里有规则，规则里出现的 bph-* 也必须在 TSX 里被用到。
 *
 * 为什么要这一条：Cohtml 的 CSS 是**整份 .css 由 loader 加载**的，写错一个类名不会报错 ——
 * 面板照样画出来，只是那一块没有样式（0.5.0「面板裸奔」和 0.7.0 那颗空按钮都是这一类：
 * 预览台里看得到，是因为浏览器宽容；游戏里看的是同一条规则，缺的就是缺的）。
 * 死规则反过来也要抓：留着会让下一个人以为某个界面还有那个部件。
 *
 * 用法：node tools/check-classes.mjs [--quiet]
 */
import fs from "node:fs";
import path from "node:path";

const ROOT = path.resolve(import.meta.dirname, "..");
const SRC = path.join(ROOT, "UI", "src");
const STYLE_FILE = path.join(SRC, "styles.ts");

const TSX = ["index.tsx", "browse.tsx", "detail.tsx", "profile.tsx", "upload.tsx", "district.tsx", "icons.tsx"];

/** 类名在 TSX 里有三种写法：静态串、三元里的串、拼接。全都按「带引号的 bph-x」抓，宁可宽不可漏。 */
function usedClasses() {
  const set = new Set();
  for (const f of TSX) {
    const p = path.join(SRC, f);
    if (!fs.existsSync(p)) continue;
    const s = fs.readFileSync(p, "utf8");
    for (const m of s.matchAll(/["'`]([^"'`\n]*?)["'`]/g)) {
      for (const tok of m[1].split(/\s+/)) {
        if (/^bph-[a-z0-9-]+$/.test(tok)) set.add(tok);
      }
    }
  }
  return set;
}

function styledClasses() {
  const css = fs.readFileSync(STYLE_FILE, "utf8");
  const set = new Set();
  for (const m of css.matchAll(/\.(bph-[a-z0-9-]+)/g)) set.add(m[1]);
  return set;
}

const used = usedClasses();
const styled = styledClasses();
const missing = [...used].filter((c) => !styled.has(c)).sort();
const dead = [...styled].filter((c) => !used.has(c)).sort();

// @media / 动画名之类的辅助选择器不在这两个集合里，所以只报真正的类名差集。
const quiet = process.argv.includes("--quiet");
if (!missing.length && !dead.length) {
  if (!quiet) console.log(`check-classes: ${used.size} 个类名全部有规则，规则也没有残留（共 ${styled.size} 条）`);
  process.exit(0);
}
if (missing.length) console.error("check-classes: 这些类名界面里在用，styles.ts 却没有规则：\n  " + missing.join("\n  "));
if (dead.length) console.error("check-classes: 这些规则还在 styles.ts 里，界面已经不用了：\n  " + dead.join("\n  "));
process.exit(1);
