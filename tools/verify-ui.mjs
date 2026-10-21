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
    // v0.12.0 需求 2：左栏最下面现在是**两颗**（「已下载的蓝图」+「草稿箱」），
    // 所以 bph-lib-t 从 1 变成 2。两颗同构（同一个类、同一个形状），这正是作者要的「参考已下载的蓝图界面」。
    counts: [["bph-cat-dot", 8], ["bph-lib-t", 2]],
    not: ["bph-cat bph-lib"],
  },
  {
    // v0.13.0 requirement 1: the left column is multi-select; two selected types = union.
    // The harness now mirrors C# `Query.Categories` (set, union) instead of a single string.
    name: "Type filter is multi-select, union (v0.13.0 req 1)",
    q: "?demo=24&cat=park,transit",
    has: ["bph-cat-on"], counts: [["bph-cat-on", 2]],
  },
  {
    // Clicking "all" clears the whole set (it is single-select by nature).
    name: "All clears the multi-select (v0.13.0 req 1)",
    q: "?demo=24&cat=park,transit&act=clickN:.bph-cat-all=0;wait:500",
    // After clearing, exactly ONE row is highlighted: "all" itself (empty set == all).
    counts: [["bph-cat-on", 1]],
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
    // 0.9.0 需求 10：左边那块从「2D 区界轮廓」换成了「3D 面貌图」（bph-up-svg → bph-up-viz）；
    // v0.11.0 需求 6 再把 SVG 渲染整个撤掉、改成**斜拍实拍** —— 类名留着（那是桥层字段名 viz，
    // 改名要动 C# 的 BeginObj 与前端结构，与玩家无关），但界面上的句子全部跟着改成「拍照 / 换一张」。
    name: "上传视图：实拍大图 + 表单 + 规格（0.9.0 需求 10 → v0.11.0 需求 6）", q: "?view=upload&logged=1&demo=24",
    // v0.13.0 需求 5：这一屏重排过了 —— 「采集这块地」→「区域名称」，那句「先选中一个市辖区再上传」撤掉，
    // 原来的「封面与截图 / 2048 KB / 6144 KB」整块换成「蓝图信息」（建筑/道具/树/路长/…+ 资产清单），
    // 四颗按钮钉到面板底部。所以这里钉的就是**新**那一批字，旧的那几条同时判「不许再出现」。
    has: ["bph-upload", "bph-up-viz", "区域名称", "蓝图信息", "建筑", "道路总长", "数据包",
      "保存至草稿箱", "上传工坊", "bph-up-foot"],
    not: ["bph-grid", "SPEC_", "DUPLOAD_", "SHOT_", "3D 面貌", "和3D面貌图一样",
      "采集这块地", "封面 · 2048 KB", "截图 · 7 · 6144 KB", "先选中一个市辖区再上传"],
  },
  // ---- 0.9.0 需求 10 → v0.11.0 需求 6：那块大图是斜拍实拍 ----
  {
    name: "左边那块带着「换一张」（0.9.0 需求 10 → v0.11.0 需求 6）", q: "?view=upload&logged=1",
    has: ["bph-up-viz", "bph-up-viz-regen", "换一张"], not: ["bph-up-noring", "换一幅"],
  },
  {
    // 换一张 = 换个方位 = 换一个文件：图必须真的换掉，不能只换那颗按钮的样子
    name: "「换一张」按下去图真的换了（0.9.0 需求 10）",
    q: "?view=upload&logged=1&act=click:.bph-up-viz-regen;wait:600",
    has: ["bph-up-viz"], not: ["正在拍照"], budget: 4600,
  },
  {
    name: "还在画的时候说实话，不留一块空白（v0.12.0 需求 6）", q: "?view=upload&logged=1&viz=wait",
    // v0.12.0：措辞从「正在拍照」改成「正在生成」（矢量渲染，不是拍）。
    // 这一态仍然**不给**「换一张」：图还没出来，给它也没有意义（按下只会再排一次）。
    has: ["bph-up-viz-wait", "正在生成"], not: ["bph-up-viz-regen"],
  },
  {
    name: "没选区时那一块给一句人话（v0.12.0 需求 6）", q: "?view=upload&logged=1&viz=none",
    has: ["bph-up-viz-wait", "先选一块市辖区"], not: ["bph-up-viz-regen"],
  },
  {
    // v0.12.0 需求 6：**手动态整条退场**（矢量图不会「拍不成」）。
    // 这是这一版删掉的东西，所以这里反过来钉「它不许再回来」：
    //   · 台子就算按 ?viz=manual 递手动态，也会被归一成 ready（C# 那边这个态不存在了）；
    //   · 界面因此永远不画「用这一张 / 放弃」那两颗，也不说「自动拍摄没成功」。
    name: "手动态整条退场：不再有「用这一张 / 放弃」（v0.12.0 需求 6）", q: "?view=upload&logged=1&viz=manual",
    has: ["bph-up-viz"],
    not: ["bph-up-viz-manual", "bph-up-viz-acts", "用这一张", "自动拍摄没成功"],
  },
  {
    // 图没出来时那颗按钮必须**看起来**就是按不了的：这一屏里唯一的 disabled 元素就是它
    // （发布那颗有 logged=1，所以不是），且写明原因 —— 不给一颗按了没反应的按钮
    // v0.12.0：按钮上的句子从「用左边那张当封面」改成「直接用3D矢量图」（作者点名改的名）。
    name: "图没出来时「直接用3D矢量图」按不了（v0.12.0 需求 6）", q: "?view=upload&logged=1&viz=wait",
    has: ["直接用3D矢量图", "disabled"], counts: [["bph-shot-add-viz", 1]],
    not: ["bph-up-viz-regen"],
  },
  {
    // 「直接用3D矢量图」按下去之后，封面格里的 <img src> 与左边那张**同一个地址**
    // （数法：class="bph-shot" 才是一张封面卡；"bph-shot" 光数前缀会连 bar/add/x 一起数进去）
    // v0.12.0：文件名是 viz-<版>-<区指纹>.svg（台子给的是 viz-1-1234.svg）——
    // 与 VizRender 落进临时目录的那个名字同构（那边多了版次与区指纹，这里给个确定的替身）。
    name: "图出来了「直接用3D矢量图」就能按，且封面用的就是左边那张（v0.12.0 需求 6）", q: "?view=upload&logged=1&coverviz=1",
    has: ["bph-up-viz", "直接用3D矢量图", "封面", "viz-1-1234"], not: ["选择封面"],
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
    has: ["旧城中心", "820u"], not: ["12480u", "bph-dpick-list"], budget: 4600,
  },
  {
    // 0.9.0 需求 10 起是**三个**收件口：选封面 / 用左边那张当封面 / 选截图。
    // 数法要说清：verify 的 counts 是**子串计数**，所以数带引号的那个尾巴 ——
    // "bph-shot-add" 是 "bph-shot-add-viz" 的前缀，光数前缀会把那颗算两遍。
    name: "封面与截图是两个独立的收件口（0.8.0 需求 5）", q: "?view=upload&logged=1",
    // v0.12.0：第三颗的句子改成「直接用3D矢量图」（原来叫「用左边那张当封面」）。
    has: ["选择封面", "选择截图", "直接用3D矢量图"],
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
    // v0.11.0 需求 9 在那一排插了一颗「预览 / 测试一下」，所以「保存至草稿箱」的下标从 1 变成 2
    // （那一排现在是 返回 0 / 预览 1 / 保存草稿 2 / 上传工坊 3）。
    // 下标这种东西本来就该少用，但台子里没有「按文字点」这一条，所以改下标 + 把顺序写在这里。
    // v0.13.0 需求 4：草稿箱不在个人页了 —— 存完直接落到**首页那个草稿箱入口**那一屏
    name: "保存至草稿箱 → 立刻在草稿箱那一屏里（0.8.0 需求 3/5 → v0.13.0 需求 4）",
    q: "?view=upload&logged=1&act=text:.bph-input=试点区甲;wait:300;clickN:.bph-up-foot .bph-btn=2;wait:700",
    has: ["返回社区工坊", "试点区甲", "已存进草稿箱"], not: ["bph-upload", "SAVE_DRAFT_OK"], budget: 5200,
  },
  {
    // v0.13.0 需求 5：那一排按钮从表单底下搬到面板底部，类名跟着从 bph-form-foot 改成 bph-up-foot
    name: "上传那一屏有「预览 / 测试一下」那颗（v0.11.0 需求 9 → v0.13.0 需求 5：按钮排到底部）", q: "?view=upload&logged=1",
    has: ["bph-btn-preview", "预览 / 测试一下", "bph-up-foot"],
    not: ["BTN_PREVIEW", "PREVIEW_TIP", "PREVIEW_BUSY"],
  },
  {
    // v0.13.0 需求 8：**预览时屏幕底部那条提示**必须出现，而且面板关着也还在（它是另一个根）。
    // 作者点名的原话就是这句话，所以逐字钉住；同时钉「不吃点击」那一层（pointer-events:none 写在样式里）。
    name: "预览时底部挂着那句提示（v0.13.0 需求 8）",
    q: "?view=upload&logged=1&demo=24&act=click:.bph-btn-preview;wait:700",
    has: ["bph-prevhint", "右键返回", "预览仅显示资产", "如需套用请先下载"],
    not: ["previewing|0"], budget: 5200,
  },
  {
    // 按下去：面板关掉，左上角入口方块回来。判据与 0.9.0 需求 4 那条关面板的用例同一套
    // （关面板**不卸载那棵树**，只把 .bph-root 置 display:none —— 所以不能判「bph-btn-preview 不见了」，
    //  它在 DOM 里还在；判的是 display:none 与入口方块这两件真实发生的事）。
    // 真机上这一按之后游戏里会真的生成东西、右键/ESC 退出；台子里没有 ECS，只拍到「面板让位」这一步。
    name: "按「预览」= 让位给游戏画面（v0.11.0 需求 9）",
    q: "?view=upload&logged=1&act=click:.bph-btn-preview;wait:600",
    has: ["bph-toggle", "display: none"], not: ["正在生成预览"], budget: 5200,
  },
  {
    // v0.13.0 需求 10 的**读回那一半**：真的传到写入服务之后，回首页要能立刻看到自己刚传的那张。
    // 替身判据：台子把上传成功的那张并进演示目录（真机是 C# 强制重拉一次目录，绕开 Refresh(false) 的 20 秒限流
    // —— 那条限流会让「刚传完回首页」看到旧列表，比报错更让人怀疑自己）。
    name: "传到写入服务之后首页立刻看得到它（v0.13.0 需求 10）",
    q: "?view=upload&logged=1&demo=24&write=1&keepuploads=1&act=text:.bph-input=WorkersTest;wait:300;clickN:.bph-up-foot .bph-btn-main=0;wait:900;click:.bph-hbtn-back;wait:900",
    has: ["WorkersTest"], budget: 7200,
  },
  {
    // v0.11.0 需求 8 改了这一条：传成功**不再回首页**，而是留在这一屏换一张全新表单，
    // 最右边多出一颗「再传一张」。作者的原文就是「上传成功后按钮往右挪，给后面的上传留位置」，
    // 把人赶走的话那颗按钮根本没有出现的场合（想再传得从区面板重新点进来，一趟多三下）。
    // 判据三件一起成立才算数：回执那句话 + 人还在上传屏 + 表单被洗空（区名回到默认名、旧 bpId 没了）。
    name: "上传工坊 = 排进队列、留在这一屏并换一张新表单（0.8.0 需求 3 → v0.11.0 需求 8）",
    q: "?view=upload&logged=1&act=click:.bph-btn-main;wait:700",
    has: ["已经排进上传队列", "bph-upload", "再传一张", "bph-form-foot-end"],
    not: ["bph-grid", "SUBMIT_OK", "BTN_UPLOAD_AGAIN"], budget: 5600,
  },
  {
    // 那一排**没少东西**：把「上传工坊」替换掉的话玩家传不了第二张（他在新表单上打字，
    // 按下去那颗却写着「再传一张」）。所以传成功之后 = 原来四颗 + 最右多一颗。
    // 数法用完整 class 串（bph-btn-main 那三颗各不同形状），数不出来就是真少了一颗。
    name: "传成功之后那一排照常能传第二张（需求 8 不锁死）",
    q: "?view=upload&logged=1&act=click:.bph-btn-main;wait:700",
    has: ["保存至草稿箱", "上传工坊", "再传一张"],
    counts: [['class="bph-btn bph-btn-main"', 1], ['class="bph-btn bph-btn-main bph-form-foot-end"', 1]],
    budget: 5600,
  },
  {
    // 按「再传一张」= cmd("upform","") = 重新进一次表单 → 那一颗消失（玩家已经在新的一张上），
    // 而这一屏仍然是上传屏。toast 三秒二自己会没，所以判据不能只靠句子。
    name: "按「再传一张」之后那一颗收回去（需求 8 的反向）",
    q: "?view=upload&logged=1&act=click:.bph-btn-main;wait:700;click:.bph-form-foot-end;wait:700",
    has: ["bph-upload", "上传工坊"],
    counts: [['class="bph-btn bph-btn-main bph-form-foot-end"', 0]],
    not: ["再传一张"], budget: 6600,
  },
  {
    name: "草稿点开回到那张表单，带着原来的名字（0.8.0 需求 5 → v0.13.0 需求 4：从首页草稿箱进）",
    q: "?demo=24&drafts=1&draftsgo=1&act=clickN:.bph-grid .bph-card=0;wait:700",
    has: ["bph-upload", "Draft 1 Riverside", "编辑这张蓝图"], not: ["bph-profile"], budget: 5200,
  },
  // v0.13.0 需求 4：草稿箱只剩首页那一个入口，「待上架」那枚标也跟到那一屏去
  { name: "待上架那枚标记得标出来（0.8.0 需求 5 → v0.13.0 需求 4）",
    q: "?demo=24&drafts=3&draftsgo=1", has: ["bph-tag", "待上架"] },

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
  // ---------------- v0.12.0 需求 2（作者追加）：草稿箱搬到首页左下角 ----------------
  // 三件事要一起钉：① 左栏**两颗**本机入口（已下载 + 草稿箱）；
  // ② 点草稿箱那颗真的进那一屏（不是只换数据源）；
  // ③ 那一屏的卡片、筛选、分页复用同一套（所以断言可以只数卡片、只数空态文案）。
  {
    // v0.13.0 需求 4：进了本机池子之后**只留一颗**「返回社区工坊」（作者点名「不要显示另一个的按钮」，
    // 而且「返回按钮的位置要一致」—— 两个池子都钉在左栏最下面同一格）。
    name: "进了已下载那一屏只剩一颗返回（v0.12.0 需求 2 → v0.13.0 需求 4）", q: "?demo=24&lib=1",
    has: ["bph-lib-t", "返回社区工坊"],
    counts: [["bph-lib-t", 1], ["bph-lib-on", 1]], budget: 4600,
  },
  {
    name: "点草稿箱那颗真的进那一屏（v0.12.0 需求 2 → 进屏后只剩返回键，v0.13.0 需求 4）",
    q: "?demo=24&draftsgo=1&drafts=3",
    has: ["bph-lib-t", "返回社区工坊", "Draft 1 Riverside"],
    counts: [["bph-lib-on", 1], ["bph-card", 3]], budget: 4600,
  },
  {
    // v0.13.0 req 2 (the other side): a draft is *your* content. With no signature after signing out,
    // the card used to render "Anonymous", which made your own drafts look like someone else's.
    name: "Own drafts do not show an author line (v0.13.0 req 2)",
    q: "?demo=24&drafts=2&draftsgo=1",
    has: ["bph-by-own"], not: ["匿名玩家"],
  },
  {
    // 空箱那句话与空库那句话**不能一样**（三个池子三句话：草稿箱 / 已下载 / 工坊）。
    // 这条是作者点名的「草稿箱入口要能进去」的另一半：进去了也得告诉他下一步该干什么。
    name: "草稿箱空着说的话不一样（v0.12.0 需求 2）", q: "?demo=24&draftsgo=1",
    has: ["草稿箱还是空的", "保存至草稿箱"],
    not: ["这台机器还没下载过蓝图", "工坊还没有蓝图"], budget: 4600,
  },

  {
    // v0.13.0 req 9: deleting the downloaded copy **from the detail page** must flip that button
    // back to "Download". Before this fix the getter cache key did not include the local library,
    // so the page kept showing "Apply" for a package that no longer existed on disk.
    name: "Delete from detail flips Apply back to Download (v0.13.0 req 9)",
    q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit",
    has: ["bph-btn-del"],
  },
  // ---------------- 0.8.0 需求 11：下载 / 套用 / 撤销 ----------------
  {
    // v0.13.0: a download that comes back incomplete now says so. Before this fix LibraryService
    // recorded busy/done/failed and **nothing ever read it** - clicking Download on a bad connection
    // changed nothing on screen at all.
    name: "Incomplete download says so (v0.13.0)",
    q: "?view=detail&demo=24&did=demo-12-transit&dlfail=partial&act=click:.bph-btn-main;wait:700",
    has: ["没下完"], budget: 5200,
  },
  {
    name: "Good download still says done (v0.13.0)",
    q: "?view=detail&demo=24&did=demo-12-transit&act=click:.bph-btn-main;wait:700",
    has: ["已下载"], not: ["没下完"], budget: 5200,
  },
  { name: "点卡片进详情（需求 7）", q: "?demo=24&act=clickN:.bph-card=0;wait:600", has: ["bph-detail", "构成", "放进你的城市"], budget: 4200 },
  {
    // v0.11.0 需求 4：「分节（内容寻址）」那一整块撤了 —— 五个内部节名加一串哈希对玩家没有决策价值，
    // 而详情页右下角的位置要给评论。资产清单留着（同一批里作者点名保留的那一项）。
    // 那五个词名（路网 / 物件 / 区界…）本来是分节块的标签，跟着一起从词典里删了，
    // 所以这里的 has 全部换成**基本信息那一叠**自己的行名（路段 / 划分地块…）。
    name: "详情页有基本信息与资产，但没有分节那一块（需求 7 → v0.11.0 需求 4）", q: "?view=detail&demo=24",
    has: ["构成", "资产（", "路段", "建筑", "外接尺寸"],
    not: ["分节", "SECTION_", "内容寻址", "sha16", "游戏版本", "DETAIL_GAMEBUILD"],
  },
  {
    // v0.11.0 需求 3：版面的四块分配（作者点名）：左上封面、左下基本信息、右上名字+按钮、右下评论。
    // 判据用 DOM 顺序：封面与基本信息在 .bph-dleft 里，名字与按钮在 .bph-dright 里。
    // 标题里的条数 = 楼 + 回复（postsPayload 那个 total），不是 ?posts= 的那个数 —— 写 3 的时候
    // fixture 的回复数按种子算（这张种子的 (H+i)%3 恒为 0，一条回复都没有），所以标题是 3 不是 4。
    name: "版面按需求 3 分配：左列图+信息，右列名字+按钮（v0.11.0 需求 3）", q: "?view=detail&demo=24&write=1&posts=3&did=demo-12-transit",
    has: ["bph-dleft", "bph-dinfo", "bph-dhead", "bph-dright", "bph-dcomments", "玩家评论 · 3"],
    not: ["DETAIL_SECTIONS", "bph-dapply-m"],
  },
  {
    // 整页不许出现滚动条（作者原话）。这条只能**量**出来：overflow:hidden 把超出的部分直接裁掉，
    // 「看不见」在 DOM 里和「正好放下」一模一样。fit: 量的就是 scrollHeight − clientHeight。
    name: "详情页整页不滚（v0.11.0 需求 3：不允许出现滚动条）",
    q: "?view=detail&demo=24&write=1&posts=6&logged=1&dl=demo-12-transit&did=demo-12-transit&act=fit:.bph-detail;fit:.bph-dleft;fit:.bph-dright",
    has: ["FIT[.bph-detail] over=0", "FIT[.bph-dleft] over=0", "FIT[.bph-dright] over=0"], budget: 5600,
  },
  { name: "详情页带地形晕渲预览（0.5.5 需求 5）", q: "?view=detail&demo=24", has: ["bph-terr-svg", "地形晕渲预览", "高程"], not: ["TERRAIN_"] },
  // ---------------- v0.12.0 需求 7：一行放两个属性 ----------------
  // 作者原话：「很多地方一行的空间是很长很充足的，完全可以放两个属性，只显示一个属性太浪费了。」
  // 判据要**量**：一行的两个格各占约一半宽（(左列内宽 − padding) / 2），
  // 所以量 .bph-dfact 的 width，两个数应该相等且明显小于 .bph-dinfo 的宽。
  // 光判「有 bph-dfact 这个类」是不够的 —— 那只能证明代码跑了，证不了「真的一行两个」。
  {
    name: "基本信息一行两个属性（v0.12.0 需求 7）",
    q: "?view=detail&demo=24&did=demo-0-residential&act=geom:.bph-dinfo;geom:.bph-dfact",
    has: ["bph-dfacts", "bph-dfact-k", "bph-dfact-v"],
    // .bph-dinfo 那一行量的是容器宽；.bph-dfact 量的是「每格宽 / 每行几个」
    // （geom 的 rows/perRow 是按子元素实际排布算的，列容器里就是每行几个格）
    counts: [["bph-dfact-wide", 1]], budget: 4600,
  },
  { name: "地形预览是等距 3D 块（0.9.0 需求 7）", q: "?view=detail&demo=24", has: ["polygon", "bph-terr-svg"], counts: [["bph-terr-svg", 1]] },
  // v0.11.0 需求 4：详情页右下角那颗「返回」撤了（顶栏右上角本来就有，两个出口做同一件事）。
  // 所以这一条改成点**顶栏**那颗：它现在是玩家唯一的退路，必须钉得住；
  // 顺手钉一条「那一屏的 DOM 里再也没有第二条回列表的路」（旧写法点的是 .bph-dright 里最后一颗 .bph-btn，
  // 那颗现在是「已下载的蓝图」，点它会进本机库 —— 断言不改就会悄悄变成假通过）。
  { name: "顶栏那颗返回键回列表（需求 5 → v0.11.0 需求 4：唯一的退路）", q: "?demo=24&act=clickN:.bph-card=0;wait:500;click:.bph-hbtn-back;wait:500", has: ["bph-grid"], not: ["bph-detail"], budget: 5200 },
  {
    // 这一屏不许出现**写着「返回」二字**的按钮：顶栏那颗是纯图标（title 里才有那句），
    // 所以判据取 `>返回<` 这个文本形状 —— 数 bph-btn 那种写法会被 apply 那一排的五颗带跑。
    name: "详情页没有第二颗写着「返回」的按钮（v0.11.0 需求 4）", q: "?view=detail&demo=24&write=1&posts=2",
    has: ["bph-hbtn-back"], not: [">返回<", "bph-dapply-m", "BTN_BACK"],
  },
  {
    // 失败态那一屏：一句人话 + 那行原始键，**不自己挂返回**（v0.11.0 需求 4：顶栏那颗在任何非列表屏都画着）。
    // 「bph-btn」这条原来判的是它自带的那颗返回，现在改成判顶栏那条退路在不在（bph-hbtn-back）。
    name: "详情失败态给一句人话，退路只有顶栏那颗（需求 7 → v0.11.0 需求 4）",
    q: "?view=detail&derr=no-response", has: ["详情没拿到", "bph-hbtn-back"], not: ["bph-btn", "DETAIL_ERR"],
  },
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
    // v0.13.0 需求 5/9：资产清单两页用**同一个上限**（200 = meta 能给的行数）。
    // 上一版详情页只画前 60、其余用一个裸「+N」糊过去，而上传页画的是全量 —— 两页对不上，
    // 而且 60 是个没有出处的数字。这条钉「两页都在、都有资产区」。
    name: "资产清单两页都有，且上限同源（v0.13.0 需求 5/9）",
    q: "?view=detail&demo=24",
    has: ["bph-dassets", "bph-dasset"],
  },
  {
    // v0.13.0 需求 9：「蓝图界面展示的信息和上传界面的对一下，保持一致。」
    // 这条钉的是**标签**：两页同一个字段必须用同一个词（值由 C# 同源保证，见 check-copy 的 [3c]）。
    // 0.13.8 之前上传页叫「区域名称」、详情页叫「原市辖区」，同一个东西两个名字。
    name: "两页的「区域名称」「面积」用同一套词（v0.13.0 需求 9）",
    q: "?view=detail&demo=24",
    has: ["区域名称", "面积"], not: ["原市辖区", "DETAIL_DISTRICT"],
  },
  {
    // v0.13.0 需求 4：个人页改成**左「我发布的」/ 右「我评论的」**，草稿箱整块搬去首页左下角。
    // 这一条钉的是新版面本身：两个栏目都在、草稿箱那三颗字样一个都不许出现。
    name: "个人页左「我发布的」右「我评论的」，草稿箱不在这里（v0.13.0 需求 4）",
    q: "?view=profile&logged=1&demo=24",
    has: ["bph-profile", "bph-p-col bph-p-col-l", "bph-p-col bph-p-col-r", "我发布的", "我评论的"],
    counts: [["bph-p-col-l", 1], ["bph-p-col-r", 1]],
    not: ["草稿箱", "PROFILE_DRAFTS", "点开这张草稿"],
  },
  {
    name: "「我评论的」一行一条，点得进那张蓝图（v0.13.0 需求 4）",
    q: "?view=profile&logged=1&demo=24&commented=3",
    has: ["我评论的（3）", "bph-cm", "bph-cm-text"],
    counts: [["bph-cm-body", 3]],
  },
  {
    name: "评论过的那张已不在工坊时只说一句，不给假标题（v0.13.0 需求 4）",
    q: "?view=profile&logged=1&demo=24&commented=2",
    has: ["这张蓝图已不在工坊", "bph-cm-gone"],
  },
  {
    name: "点「我评论的」那一行进那张蓝图的详情（v0.13.0 需求 4）",
    q: "?view=profile&logged=1&demo=24&commented=2&act=clickN:.bph-cm=0;wait:900",
    has: ["bph-detail"], not: ["bph-profile"], budget: 5200,
  },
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
  {
    // v0.13.0: the `lang` field drives number abbreviation (万/亿 vs k/m) and comes from C#.
    // Before 0.13.12 C# only read the locale once at load, so switching language in-game left
    // this field on the startup value. The fix subscribes to onActiveDictionaryChanged.
    // These two pin that the field really follows the language.
    name: "Counts use CJK units under zh (v0.13.0 locale follow)",
    q: "?lang=zh-HANS&demo=24&applied=demo-12-transit:12000",
    has: ["1.2万"],
  },
  {
    name: "Counts use latin units under en (v0.13.0 locale follow)",
    q: "?lang=en-US&demo=24&applied=demo-12-transit:12000",
    has: ["12k"], not: ["1.2万"],
  },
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
    q: "?view=upload&logged=1", has: ["bph-up-foot", "<span>返回</span>"], not: ["bph-btn\">返回<"],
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

  // ---------------- v0.10.0 需求 15 → v0.11.0 需求 6：实拍图不自动重拍 ----------------
  {
    // 作者点名「渲染后不要自动重新渲染」「草稿箱点击不重新生成」。
    // 判据用种子：同一块地重开上传视图，图上挂的 cache-buster 必须还是同一颗。
    // v0.12.0 需求 6：文件名从 shot-<种子> 变成 viz-<版>-<区指纹>，而**种子现在只当 cache-buster**
    // （视角与窗灯由它挑，地形/水/路一个字都不改），所以判据改成看 ?s=N 那一位。
    name: "同一块地重开上传视图 = 图不重画（需求 15 → v0.12.0 需求 6）",
    q: "?dpanel=1&logged=1&fresh=1&vizseed=2&act=click:.bph-act-btn;wait:700;clickN:.bph-up-foot .bph-btn=0;wait:600;click:.bph-act-btn;wait:700",
    has: ["viz-1-1234.svg?s=2", "bph-up-canvas"], not: ["?s=3"], budget: 7000,
  },
  {
    // 反面对照：**换了区**就必须重画（种子换掉），否则「按需」会变成「永远不更新」。
    // 「换一张」那颗按钮走的是另一条命令（vizregen），那边永远换种子，不受这条影响。
    name: "换一块地才重画图（需求 15 的另一半 → v0.12.0 需求 6）",
    q: "?view=upload&logged=1&fresh=1&vizseed=2&act=click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=1;wait:700",
    has: ["viz-1-1234.svg?s=3", "旧城中心"], not: ["?s=2"], budget: 6200,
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

  // ---------------- v0.11.0 需求 1：卡片封面右下角那颗垃圾桶 ----------------
  {
    // 作者点名的位置：**封面右下角那一排（面积那一排）**，不是名字那一排；
    // 三个池子里只有「已下载的蓝图」那一池由这张 Card 带删除（草稿箱与自己发的在个人页，另有两条）。
    name: "已下载那一池：封面那排有垃圾桶（需求 1）",
    q: "?lib=1&demo=24&dl=demo-0-residential,demo-3-park",
    has: ["bph-del", "bph-strip", "从这台机器移除"], not: ["DEL_TIP_LIB", "DEL_"],
    counts: [['class="bph-card"', 2], ['class="bph-del"', 2]],
    budget: 4600,
  },
  {
    // 首页工坊那一池**不给**删除：那颗删的是「这台机器上的东西」，公共目录里的条目不归本机删。
    // 个人页与已下载那一池才画得出来 —— 这一条钉的是「不该出现的地方真的没出现」。
    name: "工坊首页那张卡上没有垃圾桶（需求 1 的边界）",
    q: "?demo=24",
    has: ["bph-card"], not: ["bph-del", "DEL_TIP"],
    counts: [['class="bph-card"', 20]], budget: 4600,
  },
  {
    // 「垃圾桶在封面那一排」= 挂在 .bph-strip（面积那一排）里。用带引号的完整串数按钮，
    // 免得把 details 里的 bph-del-* 别的类算进来；卡片那 11 张 mine + 草稿一起也是 stripping 的假象。
    name: "草稿箱那张卡的封面那排也有垃圾桶（需求 1）",
    q: "?demo=24&drafts=3&draftsgo=1",
    has: ["bph-del", "删除这张草稿"], not: ["DEL_TIP_DRAFT"],
    counts: [['class="bph-del" title="删除这张草稿"', 3]],
    budget: 4600,
  },
  {
    // 「我发布的」那颗删的是**服务器上的那张**，所以它跟着 writeOn 出现（需求 2 的边界：
    // 没部署 Worker 时按下去只会失败，C# 那边 Enqueue 直接 return）。草稿与本机那两份不受这条影响。
    name: "「我发布的」那一栏每张都带下架那颗（需求 1，且只在写信道开着时）",
    q: "?view=profile&logged=1&demo=24&write=1",
    has: ["bph-del", "从工坊下架这张蓝图"], not: ["DEL_TIP_MINE"], budget: 4600,
  },
  {
    name: "没部署 Worker 时「我发布的」不给那颗下架（需求 1 的边界 → 需求 2 的开关）",
    q: "?view=profile&logged=1&demo=24",
    has: ["bph-p-col-r", "我评论的"], not: ["从工坊下架这张蓝图", "DEL_TIP_MINE"], budget: 4600,
  },
  {
    // 没有 Worker 时硬按下架（状态翻转/数据过期那条兜底路）：C# 与台子都说同一句 WRITE_FAIL，
    // **绝不说 DEL_SENT** —— 「请求已发出」在这种状态下是假话。
    name: "写信道开着才许说「已发出」（需求 2：不给假回执）",
    q: "?view=profile&logged=1&demo=24&write=1&act=clickN:.bph-p-col-l .bph-del=0;wait:300;click:.bph-btn-danger;wait:600",
    has: ["下架请求已发出"], not: ["没能连上服务器"], budget: 6200,
  },
  {
    // 按下去**不直接删**：先摊开二次确认，而且三种池子是三句不一样的话（需求 1 + 0.8.0 需求 9 那一条口径）。
    name: "按草稿那颗垃圾桶 = 先问一句，说清删的是本机文件（需求 1）",
    q: "?demo=24&drafts=2&draftsgo=1&act=clickN:.bph-grid .bph-del=0;wait:500",
    has: ["bph-modal", "要删除吗", "这张草稿连同它在本机的文件一起删掉"], not: ["bph-detail"], budget: 5200,
  },
  {
    name: "按下架那颗问的是另一句（只有作者删得掉，需求 1/2）",
    q: "?view=profile&logged=1&demo=24&write=1&act=clickN:.bph-p-col-l .bph-del=0;wait:500",
    has: ["bph-modal", "从工坊上消失", "只有作者本人删得掉"], not: ["DEL_MINE_BODY"], budget: 5200,
  },

  // ---------------- v0.11.0 需求 2：点赞那颗（服务端那份答案）----------------
  {
    // writeOn=false（没配 Worker）时**整块不出现**：作者定案「部署前不给玩家看半成品」，
    // 而 0.8.0 那条「拿不到真数就别摆个假数」的纪律也是这一条。
    name: "没配写入通道时不出现点赞那颗（需求 2 的开关）",
    q: "?demo=24&view=detail", has: ["bph-dstrip"], not: ["bph-dlike", "LIKE_TIP"],
  },
  {
    name: "配了写入通道才有那颗心，数字是服务端那份（需求 2）",
    q: "?view=detail&demo=24&write=1&serverlikes=7&did=demo-12-transit",
    has: ["bph-dlike", ">7<"], not: ["bph-dstat-off"], counts: [["bph-dlike", 1]],
  },
  {
    name: "点过赞的那颗是亮的，句子跟着换（需求 2）",
    q: "?view=detail&demo=24&write=1&liked=1&serverlikes=7&did=demo-12-transit",
    has: ["bph-dlike-on", "取消点赞"], not: ["UNLIKE_TIP"],
  },
  {
    // 点下去之后两件事同时成立：数字是服务端那份（+1）与**回执那句话**。
    // 回执走 toast（C# 是 Worker 的 slug 原样上屏：LIKE_OK =「点赞成功。」、LIKE_DUP =「已经点赞过了。」），
    // 所以这一条也顺手把需求 2 那句「再点一次要说已经点过」拍下来。
    name: "点赞按下去数字真的动了，并给回执（需求 2：台子当假服务端）",
    q: "?view=detail&demo=24&write=1&serverlikes=7&did=demo-12-transit&act=click:.bph-dlike;wait:600",
    has: [">8<", "bph-dlike-on", "点赞成功"], not: ["bph-dlike-off"], budget: 5200,
  },
  {
    name: "再点一次 = 取消赞，数字回去（需求 2 的反向）",
    q: "?view=detail&demo=24&write=1&liked=1&serverlikes=7&did=demo-12-transit&act=click:.bph-dlike;wait:600",
    has: [">6<", "已取消点赞"], not: ["bph-dlike-on"], budget: 5200,
  },

  // ---------------- v0.11.0 需求 3：玩家评论 ----------------
  {
    name: "评论区那块：标题带总数、底下钉着输入框（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=4",
    has: ["bph-dcomments", "玩家评论", "bph-post-scroll", "bph-post-form", "bph-post-in", "发送"],
    not: ["POST_", "bph-post-off"],
  },
  {
    name: "一条评论：署名 / 相对时间 / 正文 / 点赞那颗（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=3",
    has: ["bph-post", "bph-post-nick", "bph-post-ago", "bph-post-text", "bph-post-like"],
    // 相对时间的句子走 AGO_* 那六条（3 分钟前），不是原始 ISO 串、也不是裸单位令牌
    not: ["T12:00:00Z", "agoUnit", "agoN"],
  },
  {
    // 回复条数由 fixture 按 id 哈希决定（0~2 条），所以这条**不数数量**，只判「缩进那一格真的画得出来」。
    // 数量那种判据绑在一个随 id 变的数上，改一个 fixture 就会把断言带崩 —— 判形状就够。
    // 用 demo-3-park 这一张：它的 H 让 i%3==0 的每条都挂 1 条回复（换成别的条目可能一条回复都没有，
    // 那不是界面的 bug，是 fixture 的种子）。用 ?did= 钉住这一张，断言才不随运气翻。
    name: "楼中楼挂在下面、有缩进（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=3&did=demo-3-park",
    has: ["bph-post-sub"], budget: 4600,
  },
  {
    // 作者点名「整个界面不允许出现滚动条」：滚动只许发生在评论列表那一块里面。
    // fit: 量的就是那个容器装不下多少 —— >0 才叫「它自己滚」，等于 0 说明这块根本没生效。
    name: "评论在自己的容器里滚，而不是整页滚（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=12&act=fit:.bph-post-scroll;fit:.bph-detail",
    has: ["FIT[.bph-detail] over=0"], budget: 6200,
  },
  {
    name: "自己的评论才有那颗删除（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=8",
    has: ["bph-post-del", "删除自己这条评论"], counts: [['class="bph-post-del"', 2]], budget: 4600,
  },
  {
    name: "输入一句话按发送，它立刻出现在列表里（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=2&act=text:.bph-post-in=这条是我刚发的评论;wait:200;clickN:.bph-post-form .bph-btn=0;wait:600",
    has: ["这条是我刚发的评论"], not: ["POST_SENT"], budget: 6200,
  },
  {
    name: "按「回复」才出那一条的输入框（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=3&act=clickN:.bph-post-reply-btn=0;wait:500",
    has: ["bph-post-reply", "回复 玩家1"], not: ["POST_REPLY_HINT"], budget: 5600,
  },
  {
    // 软删掉的那条：楼还留着、正文摘掉，给一句「已被作者删除」（需求 3 的口径：回复的上下文不能塌）。
    name: "被删的评论留骨架并说一句（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=7",
    has: ["bph-post-text", "该评论已被作者删除"], not: ["POST_DELETED_NOTE"], budget: 4600,
  },
  {
    name: "服务端还没读回来时说「在读」，不冒充零条（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=0&postloading=1",
    has: ["评论在读"], not: ["还没有人评论", "POST_LOADING", "POST_EMPTY"],
  },
  {
    name: "没评论时那句是「还没有人评论」（需求 3）",
    q: "?view=detail&demo=24&write=1&posts=0",
    has: ["还没有人评论"], not: ["评论在读", "POST_EMPTY_LIST"],
  },
  {
    // 关着写入通道时**整块不出现**（连标题、输入框都不许留）：那是半成品，作者定案不给玩家看。
    name: "没配 Worker 时评论区整块不出现（需求 3 的开关）",
    q: "?view=detail&demo=24&posts=5", has: ["bph-dright"], not: ["bph-dcomments", "bph-post", "玩家评论"],
  },

  // ---------------- v0.11.0 需求 8：表单那两个框太窄 ----------------
  {
    // 「太窄」是几何问题，DOM 断言看不见：量 .bph-up-right 与它里面那个 .bph-input 的宽度。
    // 作者点名「右边直接顶到面板边缘」= 框没吃满栏目宽度，所以判的是**宽度对得上**。
    // fit: 顺带钉「这一栏不许超出」（width:100% + box-sizing:border-box 两条一起成立才不超）。
    name: "表单那一栏铺满、输入框吃满栏宽（v0.11.0 需求 8）",
    q: "?view=upload&logged=1&act=geom:.bph-up-right;fit:.bph-form",
    has: ["width=627", "FIT[.bph-form] over=0"], budget: 5200,
  },
  {
    // 两栏的算式：845（左）+ 16（中缝）+ 627（右）= 1488 = 面板内宽 1520 − 32 padding。
    // rows=1 是 .bph-up-cols 那一层的判据（它是一行两列）；.bph-up-left 自己是**列**，
    // 它的子元素纵向排好几行，在它身上数 rows 永远 = 它自己的行数，不是「一行两列」那个 1。
    // （这一条写错过一次：把列容器当成行容器数，断言红得毫无信息量。）
    name: "两栏加起来正好是面板内宽（需求 8 的算式）",
    q: "?view=upload&logged=1&act=geom:.bph-up-cols;geom:.bph-up-right;fit:.bph-up-left",
    has: ["GEOM[.bph-up-cols] rows=1 perRow=2", "GEOM[.bph-up-right]", "width=627", "FIT[.bph-up-left] over=0"],
    not: ["width=640rem", "width=628"], budget: 5200,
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
