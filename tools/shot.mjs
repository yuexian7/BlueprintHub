#!/usr/bin/env node
/**
 * 预览台实拍（只给开发用，不进模组产物）：
 *   node tools/dev-preview.mjs &            # 先把预览台起起来
 *   node tools/shot.mjs                     # 一轮 12 张，落到 %TEMP%/BlueprintHub/shots/<时间戳>/
 *   node tools/shot.mjs --only=panel,drop-area --size=1600x900
 *
 * 为什么用 Chrome headless 而不是 Qoder 的浏览器：面板要在没有游戏的情况下反复拍同一个态，
 * 命令行一次一张、可脚本化，且不吃「窗口有没有显示在前台」这种环境条件。
 *
 * 交互怎么拍：headless 一次只交一张图，没有点击能力 —— 所以点击动作写进 ?act=（见 dev-preview 的 actScript），
 * 页面自己把 click / 填字 / 等待跑一遍，再配 --virtual-time-budget 让 setTimeout 在预算内走完。
 * 于是「点了面积下拉」「点了排序下拉」「提交上传后 1.2 秒」都是可以被固定拍下来的状态。
 *
 * 临时目录：每次跑都建一个专属 --user-data-dir，跑完（含出错）删掉；截图目录留在 TEMP 里给人看，不写进仓库。
 */
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { findChrome, findBase, encodeQuery } from "./preview-common.mjs";

const args = process.argv.slice(2);
const opt = (name, dft) => {
  const hit = args.find((a) => a.startsWith("--" + name + "="));
  return hit ? hit.slice(name.length + 3) : dft;
};

const PORT = Number(opt("port", process.env.BPH_PREVIEW_PORT || 0)) || 0;
const SIZE = opt("size", "1600x900");
const OUT_ROOT = opt("out", path.join(os.tmpdir(), "BlueprintHub", "shots"));
const BUDGET = Number(opt("budget", "2600"));

const chrome = findChrome();
if (!chrome) {
  console.error("✗ 找不到 Chrome/Edge。设一下环境变量 BPH_CHROME=<chrome.exe 路径>（或 --port= 指给你的预览台）");
  process.exit(2);
}

// ---- 要拍的状态清单：每一条都对应作者点名的一个需求，名字会进文件名 ----
// 0.8.0 重拍的一轮：区面板那颗按钮的**位置**（需求 1）、蓝图与区解耦（需求 2）、四张屏的流转（需求 3）、
// 计数只剩套用（需求 4）、个人页两栏 + 截图收件（需求 5）、已下载的蓝图（需求 6）、面积四档（需求 7）、
// 首字母头像（需求 8）、登出二次确认（需求 9）、个人页「编辑」（需求 10）、下载→套用→撤销（需求 11）。
const SHOTS = [
  { name: "01-closed", q: "?closed=1", note: "左上角入口方块（位置跟官方同一排）" },
  { name: "02-panel", q: "?demo=24", note: "面板首页：8 类左栏 + 最下面那颗「已下载的蓝图」+ 顶栏登录" },
  { name: "03-cat-desc", q: "?cat=transit", note: "选中「交通枢纽区」，定义显示在左栏清单下方" },
  { name: "04-area-4bands", q: "?act=click:.bph-drop-btn", note: "需求 7：面积四档（<2000 / 6000 / 24000 / 超大）" },
  { name: "05-area-xlarge", q: "?area=xlarge&demo=24", note: "需求 7：超大那一档筛出来的样子" },
  { name: "06-sort-created", q: "?sort=createdAsc", note: "排序 8 项" },
  { name: "07-drop-scrim", q: `?act=click:.bph-drop-btn;wait:200;click:.bph-drop-scrim`, note: "需求 5：点遮罩 → 收起" },
  { name: "08-empty", q: "?status=empty", note: "工坊空态" },
  { name: "09-error", q: "?status=error", note: "失败态（一句人话 + 一行技术信息 + 重试）" },
  { name: "10-en", q: "?lang=en-US&demo=24", note: "英文面板（同一批词条，玩家数据不翻译）" },
  { name: "11-grid-4x5", q: "?demo=28", note: "一排 4 张 × 一页 20 张，页脚两端各一颗直跳键" },
  // 需求 4：卡片上只剩「套用次数」这一个数，而且不可点
  { name: "12-card-count", q: "?demo=24&applied=demo-12-transit:4", note: "需求 4：卡片唯一那个数 = 套用次数（工坊账 + 本机套用）" },
  // 需求 1：那颗按钮在「拆除」同一排的最右边，面积数字在它左边
  { name: "13-act-row", q: "?dpanel=1&logged=1", note: "需求 1：并进删除那一排最右 + 面积数字在左（F/S/X 是假的原版三颗）" },
  { name: "14-act-row-ours", q: "?dpanel=1&logged=1&noact=1", note: "需求 1 的兜底腿：包不住时才退回自己那一行" },
  { name: "15-act-row-nodistrict", q: "?dpanel=1&logged=1&nodistrict=1", note: "需求 1/2：选中的不是市辖区 → 那一排没有这颗" },
  { name: "16-act-row-out", q: "?dpanel=1", note: "需求 9：没登录时这颗按住不能点，提示说清要登录" },
  { name: "17-nohook", q: "?nohook=1&noact=1", note: "两条腿都没挂上时主面板的兜底入口（不是死路）" },
  // 需求 2/3：那颗按钮点下去 = 直接进上传视图（不再要求先做什么）
  { name: "18-upform", q: `?dpanel=1&logged=1&act=click:.bph-act-btn;wait:600`, note: "需求 3：点按钮自动打开上传视图", budget: 3200 },
  { name: "19-upload", q: "?view=upload&logged=1&demo=24", note: "需求 6：左边是斜拍实拍 + 表单 + 规格（数字来自 C# 的常量）" },
  { name: "20-upload-shots", q: "?view=upload&logged=1&shot=1", note: "需求 5：封面一格 + 截图两格，各带删除/左右移" },
  { name: "21-lightbox", q: "?view=upload&logged=1&shot=1&act=click:.bph-shot-img;wait:500", note: "需求 5：点开大图（滚轮缩放，右上角百分比）", budget: 3200 },
  { name: "22-district-pick", q: "?view=upload&logged=1&act=click:.bph-dpick .bph-btn;wait:500", note: "需求 2：「重新选择区域」那一列（选完面积立刻重算）", budget: 3200 },
  { name: "23-shot-err", q: "?view=upload&logged=1&shot=1&shoterr=too-big", note: "需求 5：收件超限那一行" },
  { name: "24-edit-draft", q: "?view=upload&logged=1&demo=24&edit=demo-12-transit", note: "需求 2：详情页那颗「编辑」带着原来的字段回表单" },
  // 0.9.0 需求 10 → **v0.11.0 需求 6**：那块大图从「SVG 渲染的 3D 面貌图」换成**斜拍实拍**，
  // 四态（wait/none/manual/ready）与「换一张」都还在，只是拍的句子跟着改了；下面这几张拍的是这五态。
  { name: "24b-viz-regen", q: "?view=upload&logged=1&vizseed=3", note: "需求 6：换一张（换一个方位种子 = 换一张照片）" },
  { name: "24c-viz-wait", q: "?view=upload&logged=1&viz=wait", note: "需求 6：还在拍的时候说清楚，不留一块空白" },
  { name: "24d-viz-none", q: "?view=upload&logged=1&viz=none", note: "需求 6：没选区时给一句人话" },
  { name: "24e-cover-viz", q: "?view=upload&logged=1&coverviz=1", note: "需求 6：封面已经用上左边那张实拍（玩家自己按的，不自动占）" },
  // 需求 11：下载 / 套用 / 撤销 那一块
  { name: "25-detail", q: "?view=detail&demo=24", note: "需求 11：详情页（还没下载 → 那颗写「下载」）" },
  { name: "26-detail-apply", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&logged=1", note: "需求 11：已下载 + 选中了区 → 那颗写「套用」" },
  { name: "27-apply-busy", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&apply=busy", note: "需求 11：套用中给的是 q/m 两个数" },
  { name: "28-apply-done", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&apply=done", note: "需求 11：完成那一句报了落地几个建筑/道路/功能区" },
  { name: "29-apply-fail", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&apply=failed&apfail=no-anchor", note: "需求 11：被拒时说的是落点，不是异常串" },
  { name: "30-detail-err", q: "?view=detail&derr=no-response", note: "详情拉不到时的一句人话" },
  // 需求 6：已下载的蓝图那一屏
  { name: "31-library", q: "?lib=1&demo=24&dl=demo-0-residential,demo-3-park,demo-10-park", note: "需求 6：本机已下载（同一种卡片，那颗键变「返回社区工坊」）" },
  { name: "32-library-empty", q: "?lib=1", note: "需求 6：库是空的 ≠ 工坊是空的，说的话与给的下一步都不一样" },
  // 需求 5/9/10：个人页
  { name: "33-profile", q: "?view=profile&logged=1&demo=24&drafts=4", note: "需求 5：草稿箱与「我发布的」各占一半、各排两张" },
  { name: "34-profile-out", q: "?view=profile&demo=24", note: "需求 9：没登录时这两栏都不能用，浏览下载照旧" },
  { name: "35-nick-edit", q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:400", note: "需求 10：那颗叫「编辑」，用户ID 与值同一排" },
  { name: "36-nick-out", q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:300;text:.bph-nick-in=本机作者甲;wait:300;click:.bph-nick-edit .bph-btn-main;wait:700", note: "需求 8：中文署名被挡下，说清「要用英文」", budget: 5200 },
  { name: "37-logout", q: "?view=profile&logged=1&demo=24&act=click:.bph-p-ops .bph-btn;wait:500", note: "需求 9：登出的二次确认（说清退的是整个游戏）", budget: 3600 },
  { name: "38-avatar", q: "?logged=1&nick=yuexian7", note: "需求 8：顶栏那颗 = 纯色底 + 首字母大写" },
  { name: "39-zh-tw", q: "?lang=zh-HANT&view=profile&demo=24", note: "繁体个人页" },
  { name: "40-fallback-btn", q: "?native=0", note: "cs2/ui 拿不到时的降级入口方块" },

  // ---------------- v0.10.0：作者 9 条里的界面与上传链 ----------------
  // 需求 8 的几何判据（verify-ui 已经在数「一排几个」，这里出图给人眼复核间距与封面大小）
  { name: "41-grid-geom", q: "?demo=28&act=geom:.bph-grid", note: "需求 8：一排正好 4 张、右边不空一截（面板加宽到 1520rem 之后）" },
  // 需求 12：一次多选 —— ?dialog=3 让假对话框一次交回三个文件（真机是资源管理器的多选）
  { name: "42-shot-multi", q: "?view=upload&logged=1&fresh=1&dialog=3&act=clickN:.bph-shot-add=2;wait:900", note: "需求 12：一次选多张，连着进三格", budget: 5200 },
  { name: "43-shot-full", q: "?view=upload&logged=1&fresh=1&dialog=9&act=clickN:.bph-shot-add=2;wait:1100", note: "需求 12：一次 9 个只收 7 个，加号那一格随之消失", budget: 6200 },
  // 需求 10：默认名跟区名，改过就不跟
  { name: "44-name-follow", q: "?view=upload&logged=1&fresh=1&act=click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=2;wait:700", note: "需求 10：没改过名字时换区，名字跟着区名走", budget: 5200 },
  { name: "45-name-kept", q: "?view=upload&logged=1&fresh=1&act=text:.bph-input=我起的城名;blur:.bph-input;wait:500;click:.bph-dpick .bph-btn;wait:400;clickN:.bph-dpick-item=2;wait:700", note: "需求 10：自己起过名字之后换区，不许再被区名顶掉", budget: 6200 },
  // 需求 13：详情页那颗真的进本机库那一屏
  { name: "46-detail-lib", q: "?view=detail&demo=24&dl=demo-12-transit&did=demo-12-transit&fresh=1&act=click:.bph-btn-lib;wait:800", note: "需求 13：详情页那颗「已下载的蓝图」= 真的进本机库那一屏", budget: 6200 },
  // 需求 9：控件高度统一成 34rem（个人页那一行「输入框 + 按钮」原来差 6rem）
  { name: "47-nick-align", q: "?view=profile&logged=1&demo=24&act=click:.bph-nick-btn;wait:500", note: "需求 9：输入框与按钮同高，那一排不再有错边", budget: 4200 },
  // 需求 15（→ v0.11.0 需求 6 换了实现）：同一块地重开上传视图不重拍（看图与上一张是不是同一颗种子）
  { name: "48-viz-reuse", q: "?dpanel=1&logged=1&fresh=1&vizseed=2&act=click:.bph-act-btn;wait:700;clickN:.bph-form-foot .bph-btn=0;wait:600;click:.bph-act-btn;wait:700", note: "需求 6：重开表单还是那一张（shot-00000002），没有自动重拍", budget: 7200 },

  // ---------------- v0.11.0：十条需求的画面凭据 ----------------
  // 需求 1：三池各一颗垃圾桶 + 三种不一样的确认句
  { name: "49-del-draft", q: "?view=profile&logged=1&demo=24&drafts=2&act=clickN:.bph-p-col-l .bph-del=0;wait:500", note: "需求 1：删草稿问的那句（连本机的文件一起没了）", budget: 5200 },
  { name: "50-del-mine", q: "?view=profile&logged=1&demo=24&write=1&act=clickN:.bph-p-col-r .bph-del=0;wait:500", note: "需求 1/2：自己发布的走服务器下架，只有作者删得掉", budget: 5200 },
  { name: "51-del-lib", q: "?lib=1&demo=24&dl=demo-0-residential,demo-3-park&act=clickN:.bph-card .bph-del=0;wait:500", note: "需求 1：已下载那一池只删本机那一份", budget: 5200 },
  // 需求 2：点赞那颗 + 服务端那份数字（台子里台子就是那个假服务端）
  { name: "52-like-on", q: "?view=detail&demo=24&write=1&liked=1&serverlikes=7&did=demo-12-transit", note: "需求 2：点过的样子（亮色 + 数字是服务端那份）", budget: 4600 },
  { name: "53-like-toast", q: "?view=detail&demo=24&write=1&serverlikes=7&did=demo-12-transit&act=click:.bph-dlike;wait:600", note: "需求 2：按下去之后回执与数字（客户端不自己 +1，等回执）", budget: 5200 },
  // 需求 3：详情页那一整屏的新版面 + 评论区
  { name: "54-detail-v11", q: "?view=detail&demo=24&write=1&posts=8&logged=1&dl=demo-12-transit&did=demo-12-transit", note: "需求 3：四块分区（左上封面 / 左下信息 / 右上名字+按钮 / 右下评论），整页不滚", budget: 5200 },
  { name: "55-comments-reply", q: "?view=detail&demo=24&write=1&posts=3&did=demo-3-park&act=clickN:.bph-post-reply-btn=0;wait:500", note: "需求 3：按「回复」才出那一条的输入框（带署名提示）", budget: 5600 },
  { name: "56-comments-empty", q: "?view=detail&demo=24&write=1&posts=0", note: "需求 3：没人评论时那句是「占个楼」，不是空白", budget: 4600 },
  { name: "57-comments-loading", q: "?view=detail&demo=24&write=1&posts=0&postloading=1", note: "需求 3：服务端那份还没读回来时说「在读」，不冒充零条", budget: 4600 },
  { name: "58-comments-off", q: "?view=detail&demo=24&posts=5", note: "需求 2/3 的开关：没部署 Worker 时这两块整块不出现", budget: 4600 },
  // v0.12.0 需求 6：手动态退场了（矢量图不会「拍不成」），这一格改拍**画不出来**那一态：
  // 没有相机可交，只有一句实话 + 一颗重试。这是替代原来那两颗按钮的东西。
  { name: "59-viz-failed", q: "?view=upload&logged=1&viz=failed", note: "需求 6：图画不出来 → 一句实话 + 一颗重试（手动态已退场）", budget: 4600 },
  // 需求 8：表单铺满那一栏（「太窄」只能靠看图复核，verify-ui 已经量过宽度）
  { name: "60-up-input", q: "?view=upload&logged=1&demo=24&act=geom:.bph-up-right", note: "需求 8：名称/简介输入框吃满右栏（627rem），不再挤在左边一小截", budget: 5200 },
  { name: "61-shot-drag", q: "?view=upload&logged=1&fresh=1&dialog=4&act=clickN:.bph-shot-add=2;wait:900", note: "需求 8：四张截图 + 左右移那两颗（拖动没有静态画面，靠那两颗与高亮边框）", budget: 5200 },
  // 需求 9：预览那颗（面板关掉之后游戏画面里的东西机器拍不到，这里只拍按钮与让位那一下）
  { name: "62-preview-btn", q: "?view=upload&logged=1&demo=24", note: "需求 9：那一排第四颗「预览 / 测试一下」" },
  { name: "63-preview-gone", q: "?view=upload&logged=1&act=click:.bph-btn-preview;wait:600", note: "需求 9：按下去面板让位给游戏画面（真机上这一帧开始生成东西）", budget: 5200 },
  // 需求 8：上传成功之后那颗变「再传一张」
  { name: "64-upload-again", q: "?view=upload&logged=1&uphase=done&act=click:.bph-btn-main;wait:700", note: "需求 8：传成功之后那颗右移并改叫「再传一张」", budget: 6200 },
];

const only = opt("only", "");
const wanted = only ? SHOTS.filter((s) => only.split(",").some((k) => s.name.includes(k.trim()))) : SHOTS;

const base = await findBase(PORT);
if (!base) {
  console.error("✗ 预览台没在跑。先起一个：node tools/dev-preview.mjs（默认 8765，被占会自动顺延，日志里有实际地址）");
  process.exit(2);
}
console.log("预览台：" + base + " · 浏览器：" + chrome);

const stamp = new Date().toISOString().replace(/[:.]/g, "-").slice(0, 19);
const OUT = path.join(OUT_ROOT, stamp);
fs.mkdirSync(OUT, { recursive: true });
const profile = path.join(os.tmpdir(), "BlueprintHub", "chrome-profile-" + stamp);
const [w, h] = SIZE.split("x");

let ok = 0, bad = 0;
try {
  for (const s of wanted) {
    const url = base + "/" + encodeQuery(s.q);
    const file = path.join(OUT, s.name + ".png");
    const run = spawnSync(chrome, [
      "--headless=new", "--disable-gpu", "--hide-scrollbars", "--no-first-run",
      "--window-size=" + w + "," + h,
      "--user-data-dir=" + profile,
      "--virtual-time-budget=" + (s.budget || BUDGET),
      "--screenshot=" + file,
      url,
    ], { encoding: "utf8", timeout: 60000 });
    const size = fs.existsSync(file) ? fs.statSync(file).size : 0;
    if (size > 3000) { ok++; console.log(`  ✓ ${s.name.padEnd(20)} ${String(Math.round(size / 1024)).padStart(4)}KB  ${s.note}`); }
    else {
      bad++;
      console.log(`  ✗ ${s.name.padEnd(20)} 没拍出图（${size}B）${(run.stderr || "").split("\n").filter(Boolean).slice(-1)[0] || ""}`);
      console.log(`     url: ${url}`);
    }
  }
} finally {
  // Chrome 偶尔会在退出时留下锁文件 —— 等一下再试几次，别让一次实拍在临时目录里留个垃圾堆
  for (let i = 0; i < 5; i++) {
    try { fs.rmSync(profile, { recursive: true, force: true }); break; }
    catch { const t = Date.now(); while (Date.now() - t < 300) { /* Windows 下没有 sleep 可 spawn */ } }
  }
  if (fs.existsSync(profile)) console.log("  ⚠ 临时浏览器目录没删掉（Chrome 还占着）：" + profile);
  else console.log("✓ 临时浏览器目录已清理");
}

console.log(`\n实拍 ${ok} 张成功 / ${bad} 张失败 → ${OUT}`);
console.log("拍完直接看：" + OUT);
if (bad) process.exitCode = 1;
