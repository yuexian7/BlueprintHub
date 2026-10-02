#!/usr/bin/env node
/**
 * 把 UI/src/styles.ts 里的 PANEL_CSS 模板串落成 UI/dist/BlueprintHub.css。
 *
 * 为什么要有这个脚本：游戏 loader 对 UI 模组只认两样导出 —— default（registrar）和 hasCSS
 * （官方研究语料 CitiesSkylinesModding/agents-plugins, ui-build-and-devloop.md finding 8a/8b）。
 * hasCSS 为真时它把模块 URL 的 `.mjs` 换成 `.css` 去 XHR，拿到 200 才挂 <link>、才继续跑各家
 * registrar；拿不到就**所有模组的 UI 一起死**。所以 .css 必须和 .mjs 同目录、同名、且内容就是
 * PANEL_CSS —— 单一来源在 styles.ts（check-css / dev-preview / verify-ui 都读它），这里只做搬运。
 *
 * 0.5.0 的教训：那时样式靠 JS 往 <head> appendChild 一个 <style>，Cohtml 在那一行抛 JS 异常，
 * catch 住了但样式没进去 → 面板在游戏里裸奔。官方通路把 CSS 解析失败隔离在引擎内部。
 *
 * 用法：node tools/emit-css.mjs   （npm --prefix UI run build 会自动带上）
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const SRC = path.join(HERE, "..", "UI", "src", "styles.ts");
const OUT = path.join(HERE, "..", "UI", "dist", "BlueprintHub.css");

const text = fs.readFileSync(SRC, "utf8");
const start = text.indexOf("export const PANEL_CSS = `");
if (start < 0) {
  console.error("✗ styles.ts 里找不到 PANEL_CSS 的模板串开头");
  process.exit(1);
}
const body0 = start + "export const PANEL_CSS = `".length;
// 模板串的结尾是文件里最后一个 "`;"（ensureStyles 已删，PANEL_CSS 之后不再有反引号）
const end = text.lastIndexOf("`;");
if (end <= body0) {
  console.error("✗ styles.ts 里找不到 PANEL_CSS 的模板串结尾");
  process.exit(1);
}
let css = text.slice(body0, end);
// 模板串里只可能转义反引号与 ${；CSS 正文两者都不该出现，出现就是有人手滑
if (css.indexOf("\\`") >= 0 || css.indexOf("${") >= 0) {
  console.error("✗ PANEL_CSS 里出现了转义反引号或 ${}：CSS 正文不允许，先修 styles.ts");
  process.exit(1);
}
// 开头换行去掉，结尾留一个换行；CRLF 统一成 LF（.css 走 XHR，别把 \r 带进 Cohtml 的解析器）
css = css.replace(/^\r?\n/, "").replace(/\r\n/g, "\n");
if (!css.endsWith("\n")) css += "\n";

fs.mkdirSync(path.dirname(OUT), { recursive: true });
fs.writeFileSync(OUT, css, "utf8");
const kb = (Buffer.byteLength(css, "utf8") / 1024).toFixed(1);
console.log(`✓ ${path.relative(process.cwd(), OUT)} 已写出（${kb} KB / ${css.split("\n").length} 行）`);
