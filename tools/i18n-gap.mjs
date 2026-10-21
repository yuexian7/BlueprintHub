#!/usr/bin/env node
/**
 * 词条缺口报告：node tools/i18n-gap.mjs [--lang=de-DE] [--tsv]
 *
 * 为什么要这个工具（而不是直接看 check-copy 那句「最多缺 N 条」）：
 * check-copy 只报**总数**，而补翻译要的是「哪个键、英文原文是什么、按语言分组」。
 * 这一步是纯提取（不改任何文件），补完再用 check-copy 兜门。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");
const LOCALE = fs.readFileSync(path.join(ROOT, "Locale.cs"), "utf8");
const args = process.argv.slice(2);
const only = (args.find((a) => a.startsWith("--lang=")) || "").slice(7);
const tsv = args.includes("--tsv");

/** 抓 `Dictionary<string, string> <fn>() => new Dictionary<...> { { "k", "v" }, ... }` */
function table(fn) {
  const at = LOCALE.indexOf(`Dictionary<string, string> ${fn}()`);
  if (at < 0) throw new Error("找不到 " + fn);
  const end = LOCALE.indexOf("\n        };", at);
  const body = LOCALE.slice(at, end < 0 ? at + 60000 : end);
  const out = {};
  const re = /\{\s*"([^"]+)"\s*,\s*"((?:\\.|[^"\\])*)"\s*,?\s*\}/g;
  let m;
  while ((m = re.exec(body))) out[m[1]] = m[2].replace(/\\"/g, '"');
  return out;
}

const en = table("PanelEn");
const LANGS = ["zh-HANT", "de-DE", "es-ES", "fr-FR", "it-IT", "ja-JP", "ko-KR", "pl-PL", "pt-BR", "ru-RU"];
const FN = {
  "zh-HANT": "PanelZhTw", "de-DE": "PanelDe", "es-ES": "PanelEs", "fr-FR": "PanelFr",
  "it-IT": "PanelIt", "ja-JP": "PanelJa", "ko-KR": "PanelKo", "pl-PL": "PanelPl",
  "pt-BR": "PanelPtBr", "ru-RU": "PanelRu",
};

const targets = only ? [only] : LANGS;
let grand = 0;
for (const lang of targets) {
  const fn = FN[lang];
  if (!fn) { console.error("未知语言：" + lang); process.exit(2); }
  const t = table(fn);
  const missing = Object.keys(en).filter((k) => !(k in t));
  grand += missing.length;
  if (!tsv) {
    console.log("\n== " + lang + "（缺 " + missing.length + " / " + Object.keys(en).length + "）");
    for (const k of missing) console.log("  " + k.padEnd(34) + " ← " + en[k]);
  } else {
    for (const k of missing) console.log([lang, k, en[k]].join("\t"));
  }
}
if (!tsv) {
  console.log("\n合计缺口：" + grand + " 条（按语言相加）");
  console.log("补法：往 Locale.cs 对应 PanelXx() 表的 `};` 前追加 `{ \"KEY\", \"译文\" },` 行；");
  console.log("补完跑 node tools/check-copy.mjs —— 它会同时查键集与占位符，还会确认没有多出 en-US 之外的键。");
}
