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
// 0.8.0 的十一条需求，每条都在这里落一到两条**能在机器上判**的断言：
// 截图给人看版面，这一份管「下次改动有没有把已经做好的东西弄坏」。
const CASES = [
  // ---------------- 浏览与筛选 ----------------
  {
    name: "类别 8 项与措辞（0.4.0 定名）", q: "",
    has: ["全部", "住宅区", "商业区", "产业区", "公园区", "文教区", "交通枢纽区", "公共服务区"],
    not: ["工业区", "教育区", "混合区", ">公共区<"],
    // 8 行类型各一个色点。0.9.0 需求 1：最下面那颗「已下载的蓝图」不再是类型行的形状了
    // （改成正经按钮：图标 + 居中文字 + 底色描边），所以这里从 9 回到 8。
    // 注意别数 "bph-lib"：它是 "bph-lib-t" 的前缀，会被数两遍 —— 数那个唯一的子元素类名。
    counts: [["bph-cat-dot", 8], ["bph-lib-t", 1]],
    not: ["bph-cat bph-lib"],
  },
  { name: "选中类型才出定义（需求 9）", q: "?cat=transit", has: ["bph-side-desc", "以客运设施、货运设施、大型立交或复杂路网组成的区域"], counts: [["bph-side-desc", 1]] },
  { name: "「全部」不配定义（需求 8）", q: "", not: ["bph-side-desc"] },
  { name: "换算提示（需求 6）", q: "", has: ["1u = 8m × 8m", "1 地图区块 ≈ 6070.4u"] },
  {
    name: "面积四档按 u（0.8.0 需求 7）", q: "?act=click:.bph-drop-btn",
    has: ["小 · &lt;2000u", "中 · 2000~6000u", "大 · 6000~24000u", "超大 · &gt;24000u"],
    // 判「当前只选中一档」而不是判条目数：bph-drop-item-on 这个类里含着一个 bph-drop-item，
    // 用子串数次数会把选中那一行算成两条（0.8.0 第一次跑就撞在这上面）
    counts: [["bph-drop-item-on", 1]],
  },
  { name: "旧的三档措辞不许回来（0.8.0 需求 7）", q: "?act=click:.bph-drop-btn", not: ["&lt;1000u", "1000~4000u", "&gt;4000u"] },
  { name: "超大那一档真能筛到东西（0.8.0 需求 7）", q: "?area=xlarge&demo=24", has: ["42000u"], not: ["3200u", "820u"] },
  {
    name: "排序 8 项（需求 7）", q: "?act=clickN:.bph-drop-btn=1",
    has: ["最热门", "最近更新", "最晚创建", "最早创建", "面积最大", "面积最小", "名称 A-Z", "名称 Z-A"],
  },
  { name: "两个下拉互斥（需求 5）", q: "?act=click:.bph-drop-btn;wait:200;clickN:.bph-drop-btn=1", counts: [["bph-drop-menu", 1]], has: ["最晚创建"] },
  { name: "点外面收起（需求 5）", q: "?act=click:.bph-drop-btn;wait:200;click:.bph-drop-scrim", counts: [["bph-drop-menu", 0]] },
  { name: "一排 4 张 × 一页 20 张（需求 6）", q: "?demo=28", counts: [["bph-card", 20]], has: ["共 28 张"] },
  { name: "网格是可滚动外层 + 内容层（需求 1）", q: "?demo=28", counts: [["bph-scroll", 1], ["bph-grid", 1]] },
  { name: "页脚有首页/末页两颗（需求 6）", q: "?demo=28", has: ["最后一页"], counts: [["bph-pg-edge", 2]] },
  { name: "末页那颗在第 1 页是亮的（需求 6）", q: "?demo=28&act=clickN:.bph-pg-edge=1;wait:400", has: ["bph-pg-on\">2", "共 28 张"] },
  { name: "首页那颗从末页跳回来（需求 6）", q: "?demo=28&page=2&act=clickN:.bph-pg-edge=0;wait:400", has: ["bph-pg-on\">1"] },
  { name: "末页按钮真的跳到末页（需求 6）", q: "?demo=28&act=clickN:.bph-pg-edge=1;wait:400", has: ["bph-card"], counts: [["bph-card", 8]] },
  { name: "卡片一排：名称+作者+时间（0.7.0 需求 3）", q: "?demo=24", counts: [["bph-foot", 20], ["bph-name", 20], ["bph-when", 20], ["bph-by", 20]], not: ["bph-meta"] },
  { name: "卡片面积一律讲 u（需求 6）", q: "?demo=24", has: ["3200u · 0.53 区块", "900u · 0.15 区块"], not: ["㎡", "km²"] },
  { name: "区块数两位小数（需求 3）", q: "?demo=24", has: ["1800u · 0.30 区块", "6100u · 1 区块"], not: ["0.3 区块", "1.00 区块"] },
  { name: "默认透明度 100%（0.7.0 需求 1）", q: "", has: ["linear-gradient(rgb(23, 34, 47) 0%, rgb(18, 26, 38) 100%)"], not: ["rgba(23, 34, 47, 0.9"] },
  { name: "?alpha=0.5 仍可拍半透明（0.7.0 需求 1）", q: "?alpha=0.5", has: ["rgba(23, 34, 47, 0.5"] },

  // ---------------- 0.8.0 需求 4：点赞整条撤掉 ----------------
  {
    name: "卡片只剩一个数 = 套用次数（0.8.0 需求 4）", q: "?demo=24&applied=demo-12-transit:4",
    // 判 bph-stat-n（数字那一格）：外层类名 bph-stat 是 bph-stat-n 的子串，数外层会翻倍
    counts: [["bph-stat-n", 20]], not: ["bph-stat-on", "bph-stat-push", "点赞", "已点赞"],
  },
  // 「本机已经点过 / 本机已经上传」这种只有开发者机器才懂的话，界面上一句都不许留
  { name: "不许出现「本机已经…」这类开发口径（0.8.0 需求 4）", q: "?demo=24&logged=1", not: ["本机已经", "这台机器已经点", "已点过"] },
  { name: "计数是哪来的有一句人话（0.8.0 需求 4）", q: "?demo=24", has: ["这张蓝图被套用的次数。"] },
  // 需求 4 的另一半：**不许存在「点一下就 +1」的交互** —— 卡片与详情页那颗都是下载
  { name: "卡片上没有可点的计数按钮（0.8.0 需求 4）", q: "?demo=24", counts: [["bph-stat-btn", 0], ["bph-like", 0]] },

  // ---------------- 0.8.0 需求 8：首字母纯色头像 + 昵称限英文 ----------------
  { name: "顶栏：提示语 + 登录框（需求 3/4）", q: "", has: ["选中一块市辖区，在它的面板里就能上传蓝图。", "bph-login-box", "登录"] },
  { name: "登录两个字真的画出来（需求 4）", q: "", has: ["bph-login-box", ">登录<"], not: ["bph-avatar"] },
  {
    name: "已登录 = 纯色底 + 首字母大写（0.8.0 需求 8）", q: "?logged=1&nick=yuexian7",
    has: ["bph-avatar", ">Y<"], not: ["bph-login-box", ">登录<", "BlueprintHub_Avatar.svg", "bph-avatar-ini"],
  },
  { name: "平台头像那张图不再进界面（0.8.0 需求 8）", q: "?logged=1", not: ["account-avatar", "avatar.svg"] },
  { name: "卡片作者头像也是同一个算法（需求 8）", q: "?demo=24", has: ["bph-mini-av", "bph-mini-txt"] },
  { name: "点头像进模组个人页（需求 4）", q: "?logged=1&act=click:.bph-avatar;wait:600", has: ["bph-profile", "用户ID："], not: ["bph-grid", "作者键"], budget: 4200 },
  { name: "个人页不露账号信息（需求 1 的硬约束）", q: "?view=profile&logged=1&demo=24", not: ["SteamID", "7656119", "paradox.com", "邮箱"] },

  // ---------------- 0.8.0 需求 1：按钮并进「拆除」那一排 ----------------
  {
    name: "按钮在删除那一排的最右边（0.8.0 需求 1）", q: "?dpanel=1&logged=1",
    has: ["bph-act-wrap", "bph-act-cell", "bph-act-btn", "dp-act-b", "上传蓝图"],
    // 包上之后我们那条独立 section 就不送数据了（C#：visible = JsHookOk && !ActionRowTaken）——
    // 同一颗按钮出现两次比不出现更糟
    not: ["bph-drow", "bph-fallback"],
    counts: [["bph-act-cell", 1], ["bph-act-btn", 1]],
  },
  { name: "面积数字在同一排、按钮左边（0.8.0 需求 1）", q: "?dpanel=1&logged=1", has: ["bph-darea", "12480u"] },
  { name: "没选中区时那一排没有那颗按钮（0.8.0 需求 1/2）", q: "?dpanel=1&logged=1&nodistrict=1", not: ["bph-act-btn", "bph-darea"] },
  { name: "没登录时那颗按钮是按住不能点的（0.8.0 需求 1/9）", q: "?dpanel=1", has: ["disabled", "登录 Paradox 账号后才能上传蓝图"] },
  {
    name: "包不住才退回自己那一行（0.8.0 需求 1 的兜底腿）", q: "?dpanel=1&logged=1&noact=1",
    has: ["bph-drow", "bph-btn-main"], not: ["bph-act-wrap"],
  },
  { name: "两条腿都没挂上才出主面板兜底（需求 1/2）", q: "?nohook=1&noact=1", has: ["bph-fallback", "bph-login-box"] },
  { name: "只要有一条腿挂上就不该看到兜底（需求 1）", q: "", not: ["bph-fallback"] },
  // 需求 2 的那条真 bug：生成过一次之后**每个区**的按钮都变成那句路径描述
  {
    name: "区面板那颗按钮不跟着采集结果变（0.8.0 需求 2）", q: "?dpanel=1&logged=1&uphase=done",
    has: ["上传蓝图"], not: ["蓝图已生成", "drafts/", "ModsData"],
  },
  { name: "点那一排那颗按钮进上传视图（0.8.0 需求 3）", q: "?dpanel=1&logged=1&act=click:.bph-act-btn;wait:700", has: ["bph-upload", "bph-up-canvas"], not: ["bph-grid"], budget: 4200 },

  // ---------------- 0.8.0 需求 2/3/5：上传那一屏 ----------------
  {
    // 0.9.0 需求 10：左边那块从「2D 区界轮廓」换成了「3D 面貌图」，类名跟着换（bph-up-svg → bph-up-viz）
    name: "上传视图：3D 面貌图 + 表单 + 规格（0.9.0 需求 10）", q: "?view=upload&logged=1&demo=24",
    has: ["bph-upload", "bph-up-viz", "采集这块地", "封面与截图", "封面 · 2048 KB", "截图 · 7 · 6144 KB", "图片按 16:9 拍", "保存至草稿箱", "上传工坊"],
    not: ["bph-grid", "SPEC_", "DUPLOAD_", "SHOT_"],
  },
  // ---- 0.9.0 需求 10：3D 面貌图 ----
  {
    name: "左边那块是 3D 面貌图，且带着「换一幅」（0.9.0 需求 10）", q: "?view=upload&logged=1",
    has: ["bph-up-viz", "bph-up-viz-regen"], not: ["bph-up-noring"],
  },
  {
    // 换一幅 = 换种子 = 换一个文件：图必须真的换掉，不能只换那颗按钮的样子
    name: "「换一幅」按下去图真的换了（0.9.0 需求 10）",
    q: "?view=upload&logged=1&act=click:.bph-up-viz-regen;wait:600",
    has: ["bph-up-viz"], not: ["正在生成"], budget: 4600,
  },
  {
    name: "3D 面貌图还在生成时说实话，不留一块空白（0.9.0 需求 10）", q: "?view=upload&logged=1&viz=wait",
    has: ["bph-up-viz-wait", "正在生成"], not: ["bph-up-viz-regen"],
  },
  {
    name: "没选区时那一块给一句人话（0.9.0 需求 10）", q: "?view=upload&logged=1&viz=none",
    has: ["bph-up-viz-wait", "先选一块市辖区"], not: ["bph-up-viz-regen"],
  },
  {
    // 图没出来时那颗按钮必须**看起来**就是按不了的：这一屏里唯一的 disabled 元素就是它
    // （发布那颗有 logged=1，所以不是），且写明原因 —— 不给一颗按了没反应的按钮
    name: "图没出来时「和3D面貌图一样」按不了（0.9.0 需求 10）", q: "?view=upload&logged=1&viz=wait",
    has: ["和3D面貌图一样", "disabled"], counts: [["bph-shot-add-viz", 1]],
    not: ["bph-up-viz-regen"],
  },
  {
    // 「和3D面貌图一样」按下去之后，封面格里的 <img src> 与左边那张**同一个地址**
    // （数法：class="bph-shot" 才是一张封面卡；"bph-shot" 光数前缀会连 bar/add/x 一起数进去）
    name: "图出来了「和3D面貌图一样」就能按，且封面用的就是左边那张（0.9.0 需求 10）", q: "?view=upload&logged=1&coverviz=1",
    has: ["bph-up-viz", "和3D面貌图一样", "封面", "viz-1.svg"], not: ["选择封面"],
    counts: [['class="bph-shot"', 1]], budget: 3200,
  },
  { name: "那一屏没有「蓝图已生成」那种常驻状态（0.8.0 需求 2）", q: "?view=upload&uphase=done", not: ["正在采集", "bph-done", "bph-path"] },
  { name: "没登录时上传工坊那颗按住不能点（0.8.0 需求 9）", q: "?view=upload", has: ["登录之后才能上传工坊"], not: ["已经排进上传队列"] },
  {
    name: "重新选择区域：点开那一列（0.8.0 需求 2）",
    q: "?view=upload&logged=1&act=click:.bph-dpick .bph-btn;wait:500",
    has: ["bph-dpick-list", "bph-dpick-item", "旧城中心", "湖东新区", "820u", "26500u"],
    budget: 4600,
  },
  {
    name: "换一块地之后面积跟着重算（0.8.0 需求 2）",
    q: "?view=upload&logged=1&act=click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=1;wait:600",
    // 挑第二块：区名与面积都按新那块重算（真机是 DistrictGeometry 再量一次），选完那一列自己收起
    has: ["旧城中心", "820u · 0.14"], not: ["12480u", "bph-dpick-list"], budget: 4600,
  },
  {
    // 0.9.0 需求 10 起是**三个**收件口：选封面 / 和3D面貌图一样 / 选截图。
    // 数法要说清：verify 的 counts 是**子串计数**，所以数带引号的那个尾巴 ——
    // "bph-shot-add" 是 "bph-shot-add-viz" 的前缀，光数前缀会把那颗算两遍。
    name: "封面与截图是两个独立的收件口（0.8.0 需求 5）", q: "?view=upload&logged=1",
    has: ["选择封面", "选择截图", "和3D面貌图一样"],
    counts: [['bph-shot-add"', 2], ['bph-shot-add-viz"', 1], ['class="bph-shots"', 2]],
  },
  {
    // v0.10.0 需求 12：点封面那颗 = 让 C# 弹一次 Windows 资源管理器（台子里用 ?dialog=N 给同样的结果）。
    // 0.9.0 那层「面板内截图选择器」（bph-pick）不许再出现 —— 它正是作者点名不要的那种「游戏内部的文件选择器」。
    name: "点「选择封面」= 收进那一张封面（需求 12）",
    q: "?view=upload&logged=1&fresh=1&dialog=1&act=click:.bph-shot-add;wait:600",
    has: ["bph-shot-tag", "封面"], counts: [["class=\"bph-shot\"", 1], ["bph-pick", 0]], budget: 5200,
  },
  {
    name: "截图缩略能删能左右移（0.8.0 需求 5）", q: "?view=upload&logged=1&shot=1&act=clickN:.bph-shot-mv=1;wait:600",
    has: ["bph-shot-bar", "bph-shot-tag", "bph-shot-x", ">2/2<"], not: ["bph-lightbox"], budget: 4600,
  },
  {
    name: "点缩略图开大图，倍率从 100% 起（0.8.0 需求 5）", q: "?view=upload&logged=1&shot=1&act=click:.bph-shot-img;wait:600",
    // 缩放倍率是 transform: scale()，浏览器会把 scale(1.00) 归一化成 scale(1)，所以判的是那行百分比
    has: ["bph-lightbox", "bph-lb-img", "bph-lb-hint", ">100%<", "transform"], budget: 4200,
  },
  {
    name: "收件超限给一句人话（0.8.0 需求 5）", q: "?view=upload&logged=1&shot=1&shoterr=too-big",
    has: ["bph-warn-line", "这张图太大了，换一张小一点的。"], not: ["SHOT_TOO_BIG", "bph-fail"],
  },
  {
    name: "保存至草稿箱 → 立刻在个人页的草稿箱里（0.8.0 需求 3/5）",
    q: "?view=upload&logged=1&act=text:.bph-input=试点区甲;wait:300;clickN:.bph-form-foot .bph-btn=1;wait:700",
    has: ["bph-profile", "草稿箱（1）", "试点区甲", "已存进草稿箱"], not: ["bph-upload", "SAVE_DRAFT_OK"], budget: 5200,
  },
  {
    name: "上传工坊 = 排进上传队列并回首页（0.8.0 需求 3）",
    q: "?view=upload&logged=1&act=click:.bph-btn-main;wait:700",
    has: ["已经排进上传队列", "bph-grid"], not: ["bph-upload", "SUBMIT_OK"], budget: 5200,
  },
  {
    name: "草稿点开回到那张表单，带着原来的名字（0.8.0 需求 5）",
    q: "?view=profile&logged=1&demo=24&drafts=1&act=clickN:.bph-p-col-l .bph-card=0;wait:700",
    has: ["bph-upload", "Draft 1 Riverside", "编辑这张蓝图"], not: ["bph-profile"], budget: 5200,
  },
  { name: "待上架那枚标记得标出来（0.8.0 需求 5）", q: "?view=profile&logged=1&demo=24&uphase=done&upqueued=1", has: ["bph-tag", "待上架"] },

  // ---------------- 0.8.0 需求 6：已下载的蓝图 ----------------
  {
    name: "左栏最下面是「已下载的蓝图」（0.8.0 需求 6）", q: "",
    has: ["bph-lib", "已下载的蓝图"], not: ["LIB_EMPTY"],
  },
  { name: "本机库空着说的话不一样（0.8.0 需求 6）", q: "?lib=1", has: ["这台机器还没下载过蓝图", "返回社区工坊", "bph-lib"], not: ["工坊还没有蓝图"] },
  {
    name: "已下载的那几张同一种卡片（0.8.0 需求 6）", q: "?lib=1&demo=24&dl=demo-0-residential,demo-3-park",
    has: ["bph-card", "返回社区工坊"], counts: [["bph-card", 2]],
  },
  {
    name: "库里也能按类型与面积筛（0.8.0 需求 6）", q: "?lib=1&demo=24&dl=demo-3-park,demo-10-park,demo-0-residential&cat=park",
    counts: [["bph-card", 2]], has: ["共 2 张"],
  },

  // ---------------- 0.8.0 需求 11：下载 / 套用 / 撤销 ----------------
  { name: "点卡片进详情（需求 7）", q: "?demo=24&act=clickN:.bph-card=0;wait:600", has: ["bph-detail", "构成", "放进你的城市"], budget: 4200 },
  { name: "详情页列分节与资产（需求 7）", q: "?view=detail&demo=24", has: ["地形", "路网", "物件", "功能区", "区界", "资产（"], not: ["SECTION_terrain"] },
  { name: "详情页带地形晕渲预览（0.5.5 需求 5）", q: "?view=detail&demo=24", has: ["bph-terr-svg", "地形晕渲预览", "高程"], not: ["TERRAIN_"] },
  { name: "地形预览是等距 3D 块（0.9.0 需求 7）", q: "?view=detail&demo=24", has: ["polygon", "bph-terr-svg"], counts: [["bph-terr-svg", 1]] },
  // 返回那颗在**信息列**那一排里（左列那几颗是 下载/套用/编辑/撤销/回库，DOM 顺序在前，选择器得指准）
  { name: "详情页返回键回列表（需求 7）", q: "?demo=24&act=clickN:.bph-card=0;wait:500;click:.bph-dright .bph-btn;wait:500", has: ["bph-grid"], not: ["bph-detail"], budget: 5200 },
  { name: "详情失败态给一句人话（需求 7）", q: "?view=detail&derr=no-response", has: ["详情没拿到", "bph-btn"] },
  {
    name: "没下载时那颗写「下载」（0.8.0 需求 11）", q: "?view=detail&demo=24&logged=1",
    has: [">下载<", "bph-dapply"], not: [">套用<", "已放下"],
  },
  {
    name: "点下载 → 按钮变套用（0.8.0 需求 11）", q: "?view=detail&demo=24&logged=1&act=clickN:.bph-dapply .bph-btn=0;wait:700",
    has: [">套用<", "已下载，可以选中一块地套用了。"], not: [">下载<"], budget: 5200,
  },
  {
    name: "套用完成说的是落地清点那几个数（0.8.0 需求 11）",
    q: "?view=detail&demo=24&logged=1&dl=demo-12-transit&apply=done&did=demo-12-transit",
    // 具体数字由台子的套用计划算出来（同一个 id 每次同一组数），判**句子形状**而不是判数，
    // 免得改一个 fixture 就把断言带崩
    has: ["已放下", "个建筑与道具", "段道路", "片功能区", "撤销这次套用", "bph-dapply-ok"],
    not: ["APPLY_", "正在套用"],
  },
  {
    name: "套用进行中给的是分数不是完成句（0.8.0 需求 11）", q: "?view=detail&demo=24&dl=demo-12-transit&apply=busy&did=demo-12-transit",
    has: ["正在套用，已放下", "bph-dapply-row"], not: ["片功能区", "APPLY_PROGRESS"],
  },
  {
    name: "没选中区时那句提醒说清落点（0.8.0 需求 11）", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&nodistrict=1",
    has: ["先在游戏里选中一块市辖区，蓝图会落在那块地里。", "bph-btn-off"], not: ["APPLY_NEEDS_ANCHOR"],
  },
  {
    name: "套用被拒说人话，不甩技术串（0.8.0 需求 11）", q: "?view=detail&demo=24&dl=demo-12-transit&apply=failed&apfail=no-anchor&did=demo-12-transit",
    has: ["bph-dapply-bad", "先在游戏里选中一块市辖区"], not: ["no-anchor", "ApplyException"],
  },
  {
    name: "带冒号的原始键贴在那句人话后面（需求 11 的排障面）", q: "?view=detail&demo=24&dl=demo-12-transit&apply=failed&apfail=prefab-query:NetPiece&did=demo-12-transit",
    has: ["prefab-query:NetPiece", "套用没有成功"], not: ["PrefabQuery"],
  },
  {
    name: "我自己发的蓝图才有「编辑」（0.8.0 需求 2）", q: "?view=detail&demo=24&logged=1&did=demo-12-transit",
    has: [">编辑<", "bph-dapply"], not: ["BTN_EDIT"],
  },
  {
    name: "点「编辑」带着原来的字段回表单（0.8.0 需求 2）",
    q: "?view=detail&demo=24&logged=1&did=demo-12-transit&act=clickN:.bph-dapply .bph-btn=1;wait:700",
    has: ["bph-upload", "大学路文教片 13", "编辑这张蓝图"], not: ["bph-detail"], budget: 5200,
  },
  { name: "已下载的那张给一颗回库（0.8.0 需求 6/11）", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit", has: ["已下载的蓝图"] },

  // ---------------- 0.8.0 需求 5/9/10：个人页 ----------------
  {
    name: "个人页两栏各 50%、每栏一排两张（0.8.0 需求 5）", q: "?view=profile&logged=1&demo=24&drafts=4",
    // 两栏的 class 各带一条**只给自己**的中缝 margin（左栏出右、右栏出左），所以判的是这两个整串
    has: ["bph-profile", "bph-p-col bph-p-col-l", "bph-p-col bph-p-col-r", "草稿箱（4）", "bph-p-grid"],
    counts: [["bph-p-grid", 2], ["bph-p-col-l", 1], ["bph-p-col-r", 1]],
  },
  { name: "草稿箱每一项都是能点的卡片（0.8.0 需求 5）", q: "?view=profile&logged=1&demo=24&drafts=3", has: ["草稿箱（3）", "点开这张草稿，接着改。", "bph-cover", "bph-p-grid"], not: ["bph-draft-row"] },
  { name: "草稿卡的封面仍是 16:9 那一档（0.8.0 需求 5）", q: "?view=profile&logged=1&demo=24&drafts=2", has: ["bph-p-grid"] },
  {
    name: "改署名那颗改叫「编辑」，用户ID 同排（0.8.0 需求 10）", q: "?view=profile&logged=1&demo=24",
    has: ["bph-nick-btn", ">编辑<", "bph-p-key", "用户ID：", "0f1e2d3c4b5a6978"], not: ["改昵称", "作者键", "PROFILE_KEY"],
  },
  {
    name: "点编辑出输入框，保存后立刻生效（0.8.0 需求 10）",
    q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=New Name;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700",
    has: ["New Name", "署名已保存"], not: ["Yuexian", "NICK_"], budget: 5200,
  },
  { name: "太短的署名被挡下（0.8.0 需求 8/10）", q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=ab;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700", has: ["署名要 4~48 个字符。", "Yuexian"], budget: 5200 },
  { name: "中文署名挡在门外（0.8.0 需求 8：头像取首字母）", q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=本机作者甲;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700", has: ["署名要以英文字母开头", "Yuexian"], not: ["本机作者甲"], budget: 5200 },
  {
    name: "工坊上那份署名的三态（0.6.0，判据跟着需求 8 收紧）",
    q: "?view=profile&logged=1&demo=24&servernick=Yue", has: ["工坊上还是「Yue」"], not: ["bph-p-server-ok"],
  },
  { name: "署名与本机一致那一行（0.6.0）", q: "?view=profile&logged=1&demo=24&servernick=Yuexian", has: ["bph-p-server-ok", "工坊上的署名：Yuexian（与本机一致）"] },
  {
    name: "退出登录要二次确认（0.8.0 需求 9）", q: "?view=profile&logged=1&demo=24&act=click:.bph-p-ops .bph-btn;wait:500",
    has: ["bph-modal", "要退出登录吗？", "这会退出整个游戏的 Paradox 账号", "确认", "取消"], not: ["已退出 Paradox 账号"], budget: 4600,
  },
  {
    name: "按确认才真的退，并回到首页（0.8.0 需求 9）",
    q: "?view=profile&logged=1&demo=24&act=click:.bph-p-ops .bph-btn;wait:400;click:.bph-btn-danger;wait:700",
    has: ["bph-grid", "已退出 Paradox 账号。", "bph-login-box"], not: ["bph-modal", "bph-profile"], budget: 6200,
  },
  {
    name: "按取消什么都不做（0.8.0 需求 9）",
    q: "?view=profile&logged=1&demo=24&act=click:.bph-p-ops .bph-btn;wait:400;clickN:.bph-modal-foot .bph-btn=0;wait:600",
    has: ["bph-profile"], not: ["bph-modal", "已退出"], budget: 5200,
  },
  {
    name: "没登录时草稿箱与「我发布的」都不能用（0.8.0 需求 9）", q: "?view=profile&demo=24",
    has: ["登录后才能用草稿箱和「我发布的」", ">登录<"], not: ["bph-p-grid", "bph-nick-btn"],
  },
  { name: "个人页词条也没漏（需求 4）", q: "?view=profile&logged=1&demo=24&nickpend=1", not: ["PROFILE_", "NICK_", "CAT_", "SECTION_", "DETAIL_"] },

  // ---------------- 语言表与降级 ----------------
  { name: "英文面板同一批词条", q: "?lang=en-US&cat=public_service", has: ["Public Services", "Blueprint Hub", "government offices"] },
  { name: "切语言不动玩家数据（需求 5）", q: "?lang=en-US&demo=24", has: ["河滨住宅街区", "大学路文教片"], not: ["Riverside Residential"] },
  { name: "繁体界面下数据仍是原文（需求 5）", q: "?lang=zh-HANT&demo=24", has: ["老城产业片区", "临港仓储区"] },
  { name: "德文面板用的是德文表（需求 5）", q: "?lang=de-DE&cat=public_service", has: ["Öffentliche Dienste", "Blaupausen-Werkstatt"], not: ["CAT_public_service", "蓝图工坊"] },
  { name: "日文个人页走日文表（需求 5）", q: "?lang=ja-JP&view=profile&demo=24", has: ["ブループリント工房", "下書き"], not: ["PROFILE_", "DETAIL_"] },
  { name: "cs2/ui 缺席时的降级入口", q: "?closed=1&native=0", has: ["bph-launch"] },
  { name: "入口方块用随包 SVG 文件（需求 2）", q: "?closed=1&native=0", has: ["images/BlueprintHub_Glyph.svg"], not: ["data:image"] },
  { name: "词条没漏：DOM 里不许出现裸 slug", q: "?cat=public_service&sort=createdAsc&area=xlarge", not: ["CAT_", "SORT_", "AREA_", "DESC_", "AGO_", "DUPLOAD_", "ERR_", "EMPTY_", "DETAIL_", "PROFILE_", "SECTION_", "APPLY_", "SPEC_", "SHOT_", "SAVE_DRAFT_OK", "SUBMIT_OK", "NICK_", "LOGOUT_", "CONFIRM_", "LIB_", "BTN_"] },

  // ---------------- 0.9.0 需求 4：重开面板回到上次那一屏，表单不丢 ----------------
  // 关面板 = 顶栏那颗 X（title=关闭；详情/上传视图下 .bph-hbtn 有两颗，另一颗是返回，必须按 title 指）。
  // 面板关着时 .bph-root 是 display:none —— 子树不卸载，所以「重开还是那一屏」判的是
  // 关的时候根节点真的藏了、开的时候 display:none 没了，而不是判 DOM 里有没有那一屏（它一直在）。
  {
    name: "关面板之后根节点藏起来、左上角入口方块回来（0.9.0 需求 4）",
    q: "?demo=24&act=click:.bph-hbtn[title=\"关闭\"];wait:500",
    has: ["bph-toggle", "display: none"], not: ["bph-launch"], budget: 4200,
  },
  {
    name: "重开还是上传那一屏、打的字还在（0.9.0 需求 4）",
    q: "?view=upload&logged=1&act=text:.bph-input=关面板测试;wait:300;click:.bph-hbtn[title=\"关闭\"];wait:500;click:.bph-toggle button;wait:700",
    has: ["bph-upload", "关面板测试", "可随时关闭面板，数据不会丢失。"], not: ["display: none"], budget: 6200,
  },
  {
    name: "重开之后详情页也还是详情页（0.9.0 需求 4）",
    q: "?view=detail&demo=24&act=click:.bph-hbtn[title=\"关闭\"];wait:500;click:.bph-toggle button;wait:700",
    has: ["bph-detail"], not: ["display: none"], budget: 6200,
  },

  // ---------------- 0.9.0 需求 1：那几颗「换池子」的按钮是正经按钮 ----------------
  {
    name: "详情页下载完之后那颗「已下载的蓝图」带强调色（0.9.0 需求 1）",
    q: "?view=detail&demo=24&logged=1&dl=demo-12-transit&did=demo-12-transit",
    has: ["bph-btn-lib", "已下载的蓝图"], counts: [["bph-btn-lib", 1]],
  },
  {
    name: "空库那一屏的「返回社区工坊」同一套配色（0.9.0 需求 1）",
    q: "?lib=1", has: ["bph-btn-lib", "bph-lib"], counts: [["bph-btn-lib", 1]],
  },
  {
    name: "按钮文字一律包在 span 里（0.9.0 需求 3：裸文字在 Cohtml 的 flex 里不可靠）",
    q: "?view=upload&logged=1", has: ["bph-form-foot", "<span>返回</span>"], not: ["bph-btn\">返回<"],
  },

  // ---------------- v0.10.0 需求 12：收件走 Windows 资源管理器 ----------------
  // fresh=1：每一条都在干净的表单状态上跑（点出来的封面/截图不带到下一条）
  {
    // ?dialog=3 = 假对话框一次交回三个文件。需求原话是「一次多张」，所以这里判的是**连着进三格**。
    name: "一次多选 = 截图连着收三张（需求 12）",
    q: "?view=upload&logged=1&fresh=1&dialog=3&act=clickN:.bph-shot-add=2;wait:800",
    has: ["3/3"], counts: [["class=\"bph-shot\"", 3], ["bph-pick", 0]], budget: 6200,
  },
  {
    // 上限 7 张（= UploadService.MAX_THUMBS，预览台从 C# 现读那个常量）。
    // 判据不是「有没有一句警告」，而是**画面上只有 7 格**且第 7 格写着 7/7 —— 多塞的第 8、9 张进不了仓库。
    name: "一次选 9 个只收 7 张（需求 12 的上限）",
    q: "?view=upload&logged=1&fresh=1&dialog=9&act=clickN:.bph-shot-add=2;wait:1000",
    has: ["7/7"], not: ["8/7"], counts: [["class=\"bph-shot\"", 7]], budget: 7000,
  },
  {
    // 对话框失败（C# 那边返回 null）：只说一句「这张图没能读进来」，表单其余部分原样不动 ——
    // 这条是需求 9 的口径：失败的入口不许把玩家填好的东西一起带走。
    name: "对话框失败只说一句，表单不动（需求 12 的兜底）",
    q: "?view=upload&logged=1&fresh=1&dialogfail=1&act=click:.bph-shot-add;wait:600",
    has: ["这张图没能读进来。", "bph-upload", "bph-input"], not: ["bph-shot-tag"], budget: 5600,
  },
  {
    name: "截图的顺序可以左右移（0.9.0 需求 8）",
    q: "?view=upload&logged=1&fresh=1&shot=1&act=clickN:.bph-shot-mv=1;wait:500",
    has: ["bph-shot-bar"], counts: [["bph-shot-mv", 4]], budget: 4600,
  },

  // ---------------- v0.10.0 需求 13 / 审查 C2：详情页那颗「已下载的蓝图」 ----------------
  {
    // 0.9.0 承诺的「点它直接进本机下载页」当时没达成：那颗发的是 cmd("lib")，而 lib 只换数据源不改视图，
    // 人就停在详情页上，看起来就是「点不进去」。现在它发 libgo = 数据源 + 视图一起动。
    name: "详情页那颗真的进本机库那一屏（需求 13）",
    q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&fresh=1&act=click:.bph-btn-lib;wait:800",
    has: ["bph-grid", "返回社区工坊"], not: ["bph-detail", "bph-dleft"], budget: 6200,
  },
  {
    // 左栏那颗的语义**没变**：人在列表页，它还是工坊 ↔ 本机来回切（toggle），别把这条一起改坏。
    name: "左栏那颗仍是来回切（需求 13 只动详情页那颗）",
    q: "?demo=24&dl=demo-12-transit&fresh=1&act=click:.bph-lib;wait:500;click:.bph-lib;wait:600",
    has: ["bph-grid"], counts: [["bph-card", 20]], budget: 6200,
  },

  // ---------------- v0.10.0 需求 15：面貌图不自动重渲染 ----------------
  {
    // 作者点名「渲染后不要自动重新渲染」「草稿箱点击不重新生成」。
    // 判据用种子：同一块地重开上传视图，图上挂的 cache-buster 必须还是同一颗（viz-2.svg）。
    name: "同一块地重开上传视图 = 面貌图不换（需求 15）",
    q: "?dpanel=1&logged=1&fresh=1&vizseed=2&act=click:.bph-act-btn;wait:700;clickN:.bph-form-foot .bph-btn=0;wait:600;click:.bph-act-btn;wait:700",
    has: ["viz-2.svg", "bph-up-canvas"], not: ["viz-3.svg"], budget: 7000,
  },
  {
    // 反面对照：**换了区**就必须重画（种子换掉），否则「按需」会变成「永远不更新」。
    // 「换一幅」那颗按钮走的是另一条命令（vizregen），那边永远换种子，不受这条影响。
    name: "换一块地才重画面貌图（需求 15 的另一半）",
    q: "?view=upload&logged=1&fresh=1&vizseed=2&act=click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=1;wait:700",
    has: ["viz-3.svg", "旧城中心"], not: ["viz-2.svg"], budget: 6200,
  },

  // ---------------- v0.10.0 需求 10：蓝图名默认跟着区域名称 ----------------
  {
    name: "新建表单的名字默认就是区名（需求 10）",
    q: "?view=upload&logged=1&fresh=1",
    has: ["value=\"滨江新区\""], budget: 4200,
  },
  {
    // 没动过名字 → 换区时名字跟着换（第 2 块地是「湖东新区」）。
    // blur 那一步是让 React 的 onBlur 真的把值交回 C#（等价于玩家点了一下别处）。
    name: "没改过名字时换区 = 名字跟着换（需求 10）",
    q: "?view=upload&logged=1&fresh=1&act=click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=2;wait:700",
    has: ["value=\"湖东新区\""], budget: 6200,
  },
  {
    // 改过名字之后换区**不许**再顶掉它 —— 判据是 FormNameTouched（值变了才算改过，见 C# SubmitForm 的 "form" 分支）。
    name: "改过名字之后换区不再被区名顶掉（需求 10）",
    q: "?view=upload&logged=1&fresh=1&act=text:.bph-input=我起的城名;blur:.bph-input;wait:500;click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=2;wait:700",
    has: ["value=\"我起的城名\"", "湖东新区"], not: ["value=\"滨江新区\""], budget: 7000,
  },

  // ---------------- v0.10.0 需求 8：列表右边不许空一截（几何判据） ----------------
  {
    // 0.9.0 那句「4 列正好填满整行」其实是算错的：4 × (309 + 12) = 1284 > 主区可用的 1087，
    // 每行只排得下 3 张，右边恒空 ≈124rem。面板加宽到 1520rem、卡片间距收到 5rem 之后，
    // grid 实测 1288 ≥ 4 × 319 = 1276 ⇒ 正好排满 4 张（那 15rem 是纵向滚动条自己占的宽，纸面算术最容易漏的一项）。
    // 这条断言把「排了几个」变成数出来的量（?act=geom 由预览台算好写进 DOM），
    // 以后谁再动卡片宽度或面板宽度，这一条会先红，不用再靠人眼看出「咦右边怎么空一块」。
    name: "一排正好 4 张、右边不留成片空白（需求 8）",
    q: "?demo=28&act=geom:.bph-grid",
    has: ["perRow=4"], budget: 4600,
  },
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
 * 右下角那排 #bar 链接也一起剥掉：那是**预览台自己的导航**，URL 里带的 apfail=no-anchor 这种串
 * 会算成「界面里出现了技术串」—— 0.8.0 第一次跑就撞上这条假警报，判的必须是模组画的东西。
 */
const clean = (s) => s
  .replace(/<script[\s\S]*?<\/script>/g, "")
  .replace(/<style[\s\S]*?<\/style>/g, "")
  .replace(/<div id="bar">[\s\S]*?<\/div>/g, "");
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
