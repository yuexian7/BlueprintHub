#!/usr/bin/env node
/**
 * 预览台 DOM 断言（只给开发用，不进模组产物）：
 *   node tools/dev-preview.mjs &   然后   node tools/verify-ui.mjs
 *
 * 与 shot.mjs 的分工：截图给人看，这份给机器判 —— 每条都对应作者点名的一个需求，
 * 用 chrome --headless --dump-dom 把「页面自己把 ?act= 跑完之后的 DOM」抓下来做断言。
 * 于是「点了第二个下拉，第一个必须收起」这种**交互后**的状态也能被反复判，而不是靠人眼盯图。
 *
 * 仍然测不到的是游戏本体：Cohtml 的字体/rem 基准/图片缓存、以及真 ECS 采集。
 * 这份全绿只说明「前端与桥层自洽」，不说明「实机一定对」。
 */
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { findChrome, findBase, encodeQuery } from "./preview-common.mjs";

const args = process.argv.slice(2);
const only = (args.find((a) => a.startsWith("--only=")) || "").slice(7);
const keep = args.includes("--keep-dump");
const BUDGET = Number((args.find((a) => a.startsWith("--budget=")) || "").split("=")[1] || 2600);

const chrome = findChrome();
if (!chrome) { console.error("✗ 找不到 Chrome/Edge（设 BPH_CHROME=<chrome.exe>）"); process.exit(2); }

// ---- 断言表：q=URL 参数；has=必须出现的片段；not=必须不出现；counts=[[css 片段, 期望次数], ...] ----
const CASES = [
  {
    name: "类别 8 项与措辞", q: "",
    has: ["全部", "住宅区", "商业区", "产业区", "公园区", "文教区", "交通枢纽区", "公共服务区"],
    not: ["工业区", "教育区", "混合区", ">公共区<"],
    counts: [["bph-cat-dot", 8]],          // 8 行类型（含「全部」），每行一个色点
  },
  { name: "选中类型才出定义（需求 9）", q: "?cat=transit", has: ["bph-side-desc", "以客运设施、货运设施、大型立交或复杂路网组成的区域"], counts: [["bph-side-desc", 1]] },
  { name: "「全部」不配定义（需求 8）", q: "", not: ["bph-side-desc"] },
  { name: "换算提示（需求 6）", q: "", has: ["1u = 8m × 8m", "1 地图区块 ≈ 6070.4u"] },
  { name: "面积三档按 u（需求 6）", q: "?act=click:.bph-drop-btn", has: ["小 · &lt;1000u", "中 · 1000~4000u", "大 · &gt;4000u"] },
  {
    name: "排序 8 项（需求 7）", q: "?act=clickN:.bph-drop-btn=1",
    has: ["最热门", "最近更新", "最晚创建", "最早创建", "面积最大", "面积最小", "名称 A→Z", "名称 Z→A"],
  },
  { name: "两个下拉互斥（需求 5）", q: "?act=click:.bph-drop-btn;wait:200;clickN:.bph-drop-btn=1", counts: [["bph-drop-menu", 1]], has: ["最晚创建"] },
  { name: "点外面收起（需求 5）", q: "?act=click:.bph-drop-btn;wait:200;click:.bph-drop-scrim", counts: [["bph-drop-menu", 0]] },
  { name: "顶栏：提示语 + 登录框（需求 3/4）", q: "", has: ["分享蓝图请进入市辖区面板上传！", "bph-login-box", "登录"] },
  // 需求 4 报的就是「登录两个字没显示」：文字必须真的在 DOM 里（Cohtml 的 flex 容器不吃裸文本，所以包了 span）
  { name: "登录两个字真的画出来（需求 4）", q: "", has: ["bph-login-box", ">登录<"] },
  // 0.5.5 需求 1：读不到头像 = 随包默认头像（同一张图给所有玩家），不再是首字母块也不是空框
  { name: "已登录没头像：落默认头像（0.5.5 需求 1）", q: "?logged=1&avatar=none", has: ["bph-avatar", "BlueprintHub_Avatar.svg"], not: ["bph-login-box", "bph-avatar-ini", ">登录<"] },
  { name: "登录后换成头像（需求 4）", q: "?logged=1&avatar=/files/avatar.svg", has: ["bph-avatar", "avatar.svg"], not: ["bph-login-box", ">登录<"] },
  { name: "卡片面积一律讲 u（需求 6）", q: "?demo=24", has: ["3200u · 0.53 区块", "900u · 0.15 区块"], not: ["㎡", "km²"] },
  // 需求 3：小数一律两位；整块仍然只写整数（"1 区块"，不是 "1.00"）
  { name: "区块数两位小数（需求 3）", q: "?demo=24", has: ["1800u · 0.30 区块", "6100u · 1 区块"], not: ["0.3 区块", "1.00 区块"] },
  { name: "市辖区面板的上传按钮（需求 2）", q: "?dpanel=1&logged=1", has: ["bph-dpanel", "上传蓝图"] },
  { name: "未登录时不给按（需求 2/4）", q: "?dpanel=1", has: ["bph-dneed", "登录 Paradox 账号后才能上传蓝图"], not: ["bph-form"] },
  { name: "表单：名称 + 7 个类型芯片（需求 2/8）", q: "?dpanel=1&logged=1&act=click:.bph-btn-main", has: ["bph-form", "value=\"滨江新区\"", "社区类型", "简介（可留空）"], counts: [["bph-chip ", 1], ["bph-chip\"", 6]] },
  { name: "改名后提交：名字走完整条命令链（需求 2）", q: "?dpanel=1&logged=1&act=click:.bph-btn-main;wait:200;text:.bph-input=试点区甲;wait:200;click:.bph-btn-main", has: ["试点区甲", "ModsData/BlueprintHub/drafts/"], budget: 3400 },
  { name: "采集进行中（需求 2）", q: "?dpanel=1&logged=1&uphase=busy", has: ["正在采集", "bph-busy"], not: ["bph-form", "bph-done"] },
  { name: "点提交后按钮先收起表单（需求 2）", q: "?dpanel=1&logged=1&act=click:.bph-btn-main;wait:200;click:.bph-btn-main", not: ["bph-form"], budget: 500 },
  { name: "完成态给出草稿路径（需求 2）", q: "?dpanel=1&logged=1&act=click:.bph-btn-main;wait:200;click:.bph-btn-main", has: ["ModsData/BlueprintHub/drafts/", "bph-path", "选中路径"], budget: 3400 },
  { name: "缺采计数进了句子（需求 2）", q: "?dpanel=1&logged=1&uphase=done&upmissing=1", has: ["有 3 项没采到"] },
  { name: "失败态说人话（需求 2）", q: "?dpanel=1&logged=1&uphase=failed", has: ["bph-fail", "这个市辖区内容太多", "单张上限 4000"] },
  { name: "钩子没挂上时留兜底入口（需求 2）", q: "?nohook=1", has: ["bph-fallback"] },
  { name: "钩子挂上了就不该看到兜底（需求 2）", q: "", not: ["bph-fallback"] },
  { name: "词条没漏：DOM 里不许出现裸 slug", q: "?cat=public_service&sort=createdAsc&area=large", not: ["CAT_", "SORT_", "AREA_", "DESC_", "AGO_", "DUPLOAD_", "ERR_", "EMPTY_", "DETAIL_", "PROFILE_", "SECTION_", "APPLY_", "SPEC_"] },
  { name: "详情页词条也没漏（需求 7）", q: "?view=detail&demo=24", not: ["DETAIL_", "SECTION_", "APPLY_", "bph-ddim"] },
  { name: "个人页词条也没漏（需求 4）", q: "?view=profile&logged=1", not: ["PROFILE_", "CAT_", "SECTION_", "DETAIL_"] },
  { name: "英文面板同一批词条", q: "?lang=en-US&cat=public_service", has: ["Public Services", "government offices"] },
  // 需求 5 的另一半：**玩家自己填的数据不参与本地化**。切到英文界面时中文蓝图名必须原样还在 ——
  // 一旦哪天有人把 it.name 塞进 t()，这条就会红（蓝图名被机器翻译改一次就永久失真）。
  { name: "切语言不动玩家数据（需求 5）", q: "?lang=en-US&demo=24", has: ["河滨住宅街区", "大学路文教片"], not: ["Riverside Residential"] },
  { name: "繁体界面下数据仍是原文（需求 5）", q: "?lang=zh-HANT&demo=24", has: ["老城产业片区", "临港仓储区"] },
  // 需求 5：其余官方语言各有一份表 —— 抽两份判「真的换了一套句子、且没有裸 slug」
  { name: "德文面板用的是德文表（需求 5）", q: "?lang=de-DE&cat=public_service", has: ["Öffentliche Dienste", "Blaupausen-Werkstatt"], not: ["CAT_public_service", "蓝图工坊", "bph-ddim"] },
  { name: "日文个人页走日文表（需求 5）", q: "?lang=ja-JP&view=profile&logged=1", has: ["ブループリント工房", "下書き"], not: ["PROFILE_", "DETAIL_"] },
  { name: "cs2/ui 缺席时的降级入口", q: "?closed=1&native=0", has: ["bph-launch"] },
  // ---- 0.5.0 新增的九条里能静态判的部分 ----
  { name: "入口方块用随包 SVG 文件（需求 2）", q: "?closed=1&native=0", has: ["images/BlueprintHub_Glyph.svg"], not: ["data:image"] },
  { name: "一排 4 张 × 一页 20 张（需求 6）", q: "?demo=28", counts: [["bph-card", 20]], has: ["共 28 张"] },
  { name: "网格是可滚动外层 + 内容层（需求 1）", q: "?demo=28", counts: [["bph-scroll", 1], ["bph-grid", 1]] },
  // 首页/末页那颗在**能往那边走**的时候才有 tooltip（到头就禁）：两半分别在第 1 页和第 2 页判
  { name: "页脚有首页/末页两颗（需求 6）", q: "?demo=28", has: ["最后一页"], counts: [["bph-pg-edge", 2]] },
  { name: "末页那颗在第 1 页是亮的（需求 6）", q: "?demo=28&act=clickN:.bph-pg-edge=1;wait:400", has: ["bph-pg-on\">2", "共 28 张"] },
  { name: "首页那颗从末页跳回来（需求 6）", q: "?demo=28&page=2&act=clickN:.bph-pg-edge=0;wait:400", has: ["bph-pg-on\">1"] },
  { name: "末页按钮真的跳到末页（需求 6）", q: "?demo=28&act=clickN:.bph-pg-edge=1;wait:400", has: ["bph-card"], counts: [["bph-card", 8]] },
  // 索引点击的写法是 clickN:<选择器>=<序号>（click: 后面跟的是纯选择器，带 =0 会变成找不到元素）
  { name: "点卡片进详情（需求 7）", q: "?demo=24&act=clickN:.bph-card=0;wait:600", has: ["bph-detail", "构成", "套用这张蓝图"], budget: 4200 },
  { name: "个人页按钮进模组个人页（需求 4）", q: "?logged=1&act=click:.bph-avatar;wait:600", has: ["bph-profile", "草稿箱", "用户ID："], not: ["bph-grid", "作者键"], budget: 4200 },
  { name: "详情页返回键回列表（需求 7）", q: "?demo=24&act=clickN:.bph-card=0;wait:500;click:.bph-btn;wait:500", has: ["bph-grid"], not: ["bph-detail"], budget: 5200 },
  { name: "详情页列分节与资产（需求 7）", q: "?view=detail&demo=24", has: ["地形", "路网", "物件", "功能区", "区界", "资产（"], not: ["SECTION_terrain"] },
  // 0.5.5 需求 5：游戏没有可编程的地形预览，详情页自己带一张晕渲图（24×24 = 576 个 rect）
  { name: "详情页带地形晕渲预览（0.5.5 需求 5）", q: "?view=detail&demo=24", has: ["bph-terr-svg", "地形晕渲预览", "高程"], not: ["TERRAIN_"] },
  // 0.5.5 需求 4：上传视图 = 图 2/3（区界轮廓）+ 信息 1/3（表单）
  { name: "上传视图：轮廓 + 表单 + 规格（0.5.5 需求 4）", q: "?view=upload&logged=1", has: ["bph-upload", "bph-up-canvas", "bph-up-svg", "封面与截图规格"], not: ["DUPLOAD_", "bph-grid"] },
  // 0.5.5 需求 2：市辖区面板那颗按钮点下去进上传视图（活 map 直写这条路径）
  { name: "区面板按钮进上传视图（0.5.5 需求 2/4）", q: "?dpanel=1&logged=1&act=click:.bph-dpanel .bph-btn-main;wait:700", has: ["bph-upload", "bph-up-canvas"], not: ["bph-grid"], budget: 4200 },
  { name: "详情失败态给一句人话（需求 7）", q: "?view=detail&derr=no-response", has: ["详情没拿到", "bph-btn"] },
  { name: "上传界面标了封面与截图规格（需求 7）", q: "?dpanel=1&logged=1&act=click:.bph-btn-main", has: ["封面与截图规格", "640×360", "24 MB"] },
  { name: "个人页：草稿箱与我发布的（需求 4）", q: "?view=profile&logged=1&uphase=done", has: ["草稿箱（1）", "用户ID：", "已登录 Paradox 账号"] },
  { name: "个人页不露账号信息（需求 1 的硬约束）", q: "?view=profile&logged=1", not: ["SteamID", "7656119", "paradox", "邮箱"] },
  // ---- 0.6.0：昵称可改 + 「上服务器」的进度看得见 ----
  { name: "个人页有改昵称那颗（0.6.0）", q: "?view=profile&logged=1", has: ["bph-nick-btn", "改昵称", "本机作者"], counts: [["bph-nick-in", 0]] },
  { name: "点改昵称出输入框（0.6.0）", q: "?view=profile&logged=1&act=click:.bph-nick-btn;wait:300", has: ["bph-nick-in", "value=\"本机作者\"", "保存", "取消"], counts: [["bph-nick-btn", 0]] },
  // 改完保存 = 一条 nick 命令走到底：本机立刻生效（名字换了）+ 成功提示 + 「还没上工坊」那一行
  {
    name: "改昵称保存后立刻生效并给提示（0.6.0）",
    q: "?view=profile&logged=1&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=新署名甲;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700",
    has: ["新署名甲", "昵称已保存：本机立刻生效", "新昵称还没上工坊"], not: ["本机作者", "NICK_"], budget: 5200,
  },
  { name: "太短的昵称被挡下（0.6.0）", q: "?view=profile&logged=1&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=甲;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700", has: ["昵称要 4~48 个字符", "本机作者"], budget: 5200 },
  { name: "取消不改名（0.6.0）", q: "?view=profile&logged=1&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=白改的名字;wait:300;clickN:.bph-nick-edit .bph-btn=1;wait:500", has: ["本机作者", "改昵称"], not: ["白改的名字"], budget: 5200 },
  // 工坊上那份署名读回来对照：一致 / 落后 / 没发布过 三态各拍各判
  { name: "工坊署名与本机一致（0.6.0）", q: "?view=profile&logged=1&servernick=本机作者", has: ["bph-p-server-ok", "工坊上的署名：本机作者（与本机一致）"] },
  { name: "工坊署名落后于本机（0.6.0）", q: "?view=profile&logged=1&nick=新署名甲&servernick=旧名字", has: ["工坊上还是「旧名字」", "新署名甲"], not: ["bph-p-server-ok"] },
  { name: "从没发布过署名（0.6.0）", q: "?view=profile&logged=1", has: ["bph-p-dim", "署名还没上过工坊：投递第一张蓝图时一起发布"] },
  { name: "昵称词条也没漏（0.6.0）", q: "?view=profile&logged=1&nickpend=1", not: ["NICK_", "PROFILE_KEY"] },
  { name: "英文个人页同一批昵称词条（0.6.0）", q: "?lang=en-US&view=profile&logged=1", has: ["Author ID: ", "Edit nickname"], not: ["NICK_", "用户ID"] },
  // ---- 0.7.0 ----
  // 需求 3：名称 · 作者 · 时间收进同一排（一排 = 一个 bph-foot），三样都还在 DOM 里
  {
    name: "卡片一排：名称+作者+时间（0.7.0 需求 3）", q: "?demo=24",
    counts: [["bph-foot", 20], ["bph-name", 20], ["bph-when", 20], ["bph-by", 20]],
    not: ["bph-meta"],
  },
  { name: "封面没被拉变形：仍是 16:9 那一档（0.7.0 需求 3）", q: "?demo=24", has: ["bph-cover"] },
  // 需求 4：那两个数字到底从哪来，写在详情页上（玩家不该靠猜）
  { name: "详情页说清计数是哪来的（0.7.0 需求 4）", q: "?view=detail&demo=24", has: ["数字来自工坊的计数文件", "bph-dstats"], not: ["STATS_NOTE"] },
  { name: "英文详情页同一句计数说明（0.7.0 需求 4）", q: "?lang=en-US&view=detail", has: ["These counts come from the workshop"], not: ["STATS_NOTE", "数字来自"] },
  // 需求 1：默认不透明（预览台与 C# 同一默认值）
  // 需求 1：默认不透明。浏览器会把 alpha=1 的 rgba 归一化回 `rgb(...)`（空格也是它加的），
  // 所以判的是渲染后的样子，不是 React 写出去的那个串 —— 断言写错形态比断言缺失更难查。
  { name: "默认透明度 100%（0.7.0 需求 1）", q: "", has: ["linear-gradient(rgb(23, 34, 47) 0%, rgb(18, 26, 38) 100%)"], not: ["rgba(23, 34, 47, 0.9"] },
  { name: "?alpha=0.5 仍可拍半透明（0.7.0 需求 1）", q: "?alpha=0.5", has: ["rgba(23, 34, 47, 0.5"] },
];

const profile = path.join(os.tmpdir(), "BlueprintHub", "chrome-verify-" + Date.now().toString(16));
const dumps = path.join(os.tmpdir(), "BlueprintHub", "verify-dumps");
if (keep) fs.mkdirSync(dumps, { recursive: true });

const base = await findBase(Number(process.env.BPH_PREVIEW_PORT || 0));
if (!base) { console.error("✗ 预览台没在跑：先 node tools/dev-preview.mjs"); process.exit(2); }
console.log("预览台：" + base + " · 断言 " + CASES.length + " 条\n");

let pass = 0, fail = 0;
/**
 * 判据只看「页面画出来的东西」：
 *   body = 去掉 <script> 与 <style> 的 DOM —— 类名断言用它（模组的 ensureStyles 会把整份 CSS
 *          注进 <style>，不剥掉的话每个 .bph-xxx 都算「出现」，not 断言全成假警报）。
 *   text = body 再剥标签 —— 句子断言用它。
 * 内联 <script> 里躺着 window.__dict（全部 slug 键名）与 window.__state，同样必须排除。
 */
const clean = (s) => s.replace(/<script[\s\S]*?<\/script>/g, "").replace(/<style[\s\S]*?<\/style>/g, "");
const strip = (s) => s.replace(/<[^>]+>/g, "\n");
try {
  for (const c of CASES) {
    if (only && !c.name.includes(only)) continue;
    const url = base + "/" + encodeQuery(c.q);
    const run = spawnSync(chrome, [
      "--headless=new", "--disable-gpu", "--no-first-run", "--window-size=1600,900",
      "--user-data-dir=" + profile, "--virtual-time-budget=" + (c.budget || BUDGET), "--dump-dom", url,
    ], { encoding: "utf8", timeout: 60000 });
    const html = run.stdout || "";
    if (keep) fs.writeFileSync(path.join(dumps, c.name.replace(/[\\/:*?"<>|]/g, "_") + ".html"), html);
    const body = clean(html);
    const text = strip(body);
    const seen = (needle) => body.includes(needle) || text.includes(needle);
    const bad = [];
    for (const h of c.has || []) if (!seen(h)) bad.push("缺「" + h + "」");
    for (const n of c.not || []) if (seen(n)) bad.push("出现了不该出现的「" + n + "」");
    for (const [pat, want] of c.counts || []) {
      const got = body.split(pat).length - 1;
      if (got !== want) bad.push(`「${pat}」出现 ${got} 次，应为 ${want}`);
    }
    if (bad.length) { fail++; console.log("  ✗ " + c.name + "\n     " + bad.join("\n     ") + "\n     url: " + url); }
    else { pass++; console.log("  ✓ " + c.name); }
  }
} finally {
  for (let i = 0; i < 5; i++) {
    try { fs.rmSync(profile, { recursive: true, force: true }); break; }
    catch { const t = Date.now(); while (Date.now() - t < 300) { /* Windows 没有 sleep 可 spawn */ } }
  }
  if (fs.existsSync(profile)) console.log("  ⚠ 临时浏览器目录没删掉：" + profile);
}
console.log(`\n断言 ${pass} 通过 / ${fail} 失败${keep ? " · DOM 留在 " + dumps : ""}`);
process.exitCode = fail ? 1 : 0;
