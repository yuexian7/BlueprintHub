/**
 * 面板样式：整份 CSS 内联成一个字符串，构建时由 tools/emit-css.mjs 落成 dist/BlueprintHub.css，
 * 再由 index.tsx 的 `export const hasCSS = true` 让游戏 loader 用 XHR + <link> 加载
 * （source.js:140016-140019 / game-ui/modding/utils/load-css.tsx）。
 *
 * 0.5.5 之前是 ensureStyles() 往 <head> 里 appendChild 一个 <style> —— 0.5.0 实机 Player.log 里
 * 那一行抛了 Cohtml 的 JS 异常（`While executing JS coui://ui-mods/BlueprintHub.mjs:1311:23`），
 * catch 住了但样式一份没进去，面板在游戏里是裸的。官方通路把 CSS 解析失败隔离在引擎里，
 * 不会再变成我们帧里的 JS 异常。**代价（官方研究语料 finding 8b）**：hasCSS=true 而 .css 不在 =
 * 所有模组的 registrar 都不跑（整片 modded UI 死掉），所以 csproj 里 .css 缺失直接 Error 停构建。
 *
 * 单位：全部 rem。Cohtml 里 1rem ≈ 1080p 下的 1px（与已上架的 BusLineAutoStops 面板同一口径）。
 * 故意不设 font-family：让游戏自己的字体注册表决定，中文走原版 CJK 字体，避免出现方块。
 *
 * ============ Cohtml 能吃什么（0.3.1 用游戏自己 50 万行 index.css 的统计 + 实机 UI.log 校准）============
 * 这三条是 0.3.0「面板很丑 / 选中态看不见 / 入口变成白块」的真正原因，写在前面，改样式前先读：
 *
 * 1. **var() 不能出现在 shorthand 里。** 官方 CSS 统计：`background:<var>` 只有 1 处、`border:<var>` 0 处，
 *    而那 1 处每次开机都会在 UI.log 里打一条
 *    「Custom CSS expressions are not supported in shorthand declaration, please use the long versions…」，
 *    并且整条声明被丢弃。0.3.0 我写的 `border:1rem solid var(--x,#兜底)`、`background:var(--x,#兜底)`、
 *    `border-color:var(--x,#兜底)` 全中 → 边框、选中底色、激活页码**整条没生效**，所以看起来又平又丑。
 *    字面量放 shorthand 是合法的（官方 `border:2.4rem solid #4ac0f0` 有 15 处、`border-color:rgba(...)` 176 处）。
 * 2. **var() 的逗号兜底写法 Cohtml 解析不了。** 会把「normalTextColor,#F0FBFF」整串当成变量名去查，
 *    于是每次刷新刷一片「Unable to resolve custom variable: normalTextColor,#F0FBFF」。
 *    官方 CSS 里带逗号兜底的 var() 是 **0 处** —— 不是风格问题，是不支持。
 * 3. **不认的属性 / 伪类**（实机日志逐条抓到的）：object-fit、outline、word-wrap、text-rendering、
 *    :focus-within、:first-of-type。官方 CSS 里 mask 全部是无前缀 `mask-image`（26 处，-webkit- 0 处），
 *    而且 **data URI 出现 0 次** —— mask 只吃能当资源加载的 URL，所以入口图案改成随包的 .svg 文件。
 *
 * 所以现在的写法约定：
 *  · 需要跟着玩家 UI 主题走的颜色 → 只用 var(--token)，且只放在**长写法**属性上
 *    （color / background-color / border-*-color / width / height / border-*-radius / font-size）。
 *    用到的 token 全部在官方 index.css 里核对过名字（见 tools/check-css.mjs 里的白名单）；
 *    --accentColorNormal 在官方主题表里有蓝 / 深蓝 / 橙三套值，所以走 var() 才真的等于「和原版一个规范」。
 *  · 面板自己的深海军蓝底、发丝分隔线、dim 文本 → 官方没有对应 token，直接用字面量（这就是最稳的）。
 *  · 禁止：var() 进 shorthand、var() 带逗号兜底、data URI、上面那六个不认的属性/伪类。
 *    tools/check-css.mjs 会把这些钉成门禁，跑不过就不许提交。
 */

export const PANEL_CSS = `
.bph-root{position:absolute;left:0;top:0;width:100%;height:100%;pointer-events:none;z-index:900;}
/* 0.5.0 需求 6：一排 4 张 × 一页 20 张，面板跟着加宽加高一档（1080p 下仍留得出上下边距） */
.bph-panel{position:absolute;left:50%;top:50%;width:1300rem;height:800rem;margin-left:-650rem;margin-top:-400rem;
  border-radius:14rem;border:1rem solid rgba(150,178,200,0.20);box-shadow:0 18rem 60rem rgba(0,0,0,0.62);
  display:flex;flex-direction:column;pointer-events:auto;overflow:hidden;color:#F0FBFF;}
.bph-body{flex:1 1 auto;display:flex;flex-direction:row;min-height:0;}

/* ---------- 顶栏：48rem 高、底部一条发丝线，标题跟面板同名 ---------- */
.bph-head{height:60rem;flex:0 0 60rem;display:flex;flex-direction:row;align-items:center;padding:0 12rem 0 16rem;
  border-bottom:1rem solid rgba(150,178,200,0.20);background-color:rgba(255,255,255,0.03);}
.bph-logo{width:28rem;height:28rem;flex:0 0 28rem;margin-right:10rem;}
.bph-title{font-size:22rem;font-weight:bold;letter-spacing:1rem;white-space:nowrap;color:#F0FBFF;
  /* 顶栏这一排里**标题是可以被挤的那个**（flex:0 1 auto + min-width:0 + overflow:hidden）：
     Cohtml 的字宽与浏览器不一样，实机里长标题（德/俄尤其长）以前会把右边的版本号与「测试数据」标签
     挤出可视区 —— 作者实机就报了「顶栏没有测试数据标签」。宁可标题少几个字，也不能让那枚安全标签消失。 */
  flex:0 1 auto;min-width:0;overflow:hidden;}
.bph-ver{font-size:11rem;color:#b6c6d6;margin:6rem 0 0 8rem;flex:0 0 auto;
  border:1rem solid rgba(150,178,200,0.28);border-radius:5rem;padding:1rem 6rem;white-space:nowrap;}
.bph-dev{font-size:11rem;color:#ffeccb;background-color:rgba(255,164,45,0.18);flex:0 0 auto;
  border:1rem solid rgba(255,164,45,0.65);border-radius:5rem;padding:1rem 6rem;margin-left:8rem;white-space:nowrap;}
.bph-spacer{flex:1 1 auto;}
/* 提示句同样让路：它可以截断，账号按钮与关闭按钮不行（那两颗是 flex:0 0 34rem）。 */
.bph-hint{font-size:11.5rem;color:#b6c6d6;margin-right:12rem;white-space:nowrap;flex:0 1 auto;min-width:0;overflow:hidden;}
/* 右上角两颗图标按钮（需求 5）：34rem 方块 + 图标，不是一句话 */
.bph-hbtn{width:34rem;height:34rem;flex:0 0 34rem;border-radius:7rem;display:flex;align-items:center;justify-content:center;
  cursor:pointer;border:1rem solid rgba(150,178,200,0.28);background-color:rgba(255,255,255,0.05);margin-left:8rem;}
.bph-hbtn:hover{border-color:rgba(122,211,245,0.75);background-color:rgba(255,255,255,0.10);}

/* ---------- 左栏 ---------- */
.bph-side{width:196rem;flex:0 0 196rem;border-right:1rem solid rgba(150,178,200,0.20);padding:14rem 0 10rem 0;
  display:flex;flex-direction:column;min-height:0;}
.bph-side-h{font-size:11rem;color:#9fb2c6;letter-spacing:2rem;padding:0 16rem 8rem 16rem;}
.bph-cat{display:flex;flex-direction:row;align-items:center;padding:9rem 12rem;margin:1rem 8rem;border-radius:8rem;
  cursor:pointer;border:1rem solid rgba(255,255,255,0.00);}
.bph-cat:hover{background-color:rgba(255,255,255,0.06);}
/* 选中底（0.9.0 需求 3）：**不再用 var(--selectedColor) 当底色**。
   那个 token 在官方主题里是一套偏亮的选择色 —— 白字压在它上面就是作者这次点名的「看不清」。
   底色由我们自己给（暗面板上的半透明强调蓝），文字一律 #F0FBFF，主题怎么换都不会翻车；
   描边继续走长写法（shorthand 里放 var() 会被 Cohtml 整条丢掉，见文件头）。 */
.bph-cat-on{background-color:rgba(75,195,241,0.26);color:#F0FBFF;border-top-color:rgba(122,211,245,0.42);
  border-left-color:rgba(122,211,245,0.42);border-right-color:rgba(122,211,245,0.42);border-bottom-color:rgba(122,211,245,0.42);}
.bph-cat-dot{width:10rem;height:10rem;border-radius:6rem;margin-right:9rem;flex:0 0 10rem;}
.bph-cat-name{font-size:15rem;white-space:nowrap;color:#F0FBFF;}
.bph-cat-on .bph-cat-name{font-weight:bold;color:#FFFFFF;}
.bph-cat-n{font-size:11rem;color:#b6c6d6;margin-left:auto;padding-left:6rem;}
.bph-cat-on .bph-cat-n{color:#cfe6f5;}

/* ---------- 右区 ---------- */
.bph-main{flex:1 1 auto;display:flex;flex-direction:column;min-width:0;padding:0 14rem;overflow:hidden;}
.bph-menu{height:46rem;flex:0 0 46rem;display:flex;flex-direction:row;align-items:center;}
.bph-tile{font-size:11.5rem;color:#b6c6d6;white-space:nowrap;}
.bph-search{display:flex;flex-direction:row;align-items:center;margin-left:14rem;width:300rem;height:32rem;
  border-radius:8rem;border:1rem solid rgba(150,178,200,0.28);background-color:rgba(255,255,255,0.04);padding:0 8rem;}
/* :focus-within Cohtml 不认（实机日志点名）→ 改成 React 的 focus/blur 状态类 */
.bph-search-on{border-color:rgba(122,211,245,0.85);background-color:rgba(255,255,255,0.07);}
.bph-search input{flex:1 1 auto;background-color:rgba(0,0,0,0);border-width:0;color:#F0FBFF;
  font-size:14rem;margin-left:6rem;min-width:0;}
.bph-drop{position:relative;margin-left:10rem;z-index:520;}
/* 占位文字（0.9.0 需求 3「有字看不清」里唯一一处不是我们自己的 class 管得着的）：
   浏览器与 Cohtml 都给 placeholder 一套自己的默认灰，不吃 input 的 color。
   单独成一条规则而不是并到别的选择器组里 —— Cohtml 认不出 ::placeholder 时只会丢这一条，
   不会把同组里其它有用的声明一起带走。 */
.bph-search input::placeholder{color:#9fb2c6;}
.bph-input::placeholder{color:#9fb2c6;}
.bph-drop-btn{display:flex;flex-direction:row;align-items:center;height:32rem;padding:0 10rem;border-radius:8rem;
  border:1rem solid rgba(150,178,200,0.28);background-color:rgba(255,255,255,0.04);cursor:pointer;font-size:13rem;white-space:nowrap;}
.bph-drop-btn:hover{border-color:rgba(122,211,245,0.85);}
.bph-drop-cur{color:#b6c6d6;margin-right:5rem;font-size:12rem;}
.bph-drop-menu{position:absolute;left:0;top:38rem;min-width:180rem;background-color:#17222f;
  border:1rem solid rgba(150,178,200,0.28);border-radius:8rem;box-shadow:0 10rem 26rem rgba(0,0,0,0.55);
  z-index:600;padding:4rem 0;pointer-events:auto;}
.bph-drop-item{padding:8rem 12rem;font-size:13rem;cursor:pointer;white-space:nowrap;}
.bph-drop-item:hover{background-color:rgba(255,255,255,0.06);}
.bph-drop-item-on{color:var(--accentColorNormal);}

/* ---------- 卡片网格（0.9.0 需求 2：一屏就要看完一页，不要靠滚）----------
   作者实机报「第一页只有 15 个」。根因是尺寸算错而不是数据错：dev-catalog 的 index 写 pageSize=20、
   p1.json 里确实 20 条，但**一排 4 张 × 5 排在 1080p 上装不下**（封面 16:9，5 排要 940rem，
   面板可视区只有 ≈646rem），剩下的一排半被面板底裁掉了，看起来就是「只有 15 张」。
   0.9.0 第一版试过**一排 5 张 × 4 排**硬塞满 20 张 —— 作者实机看了说封面太小。
   这版回到**一排 4 张**，但把卡片做宽、间距收紧：卡片 309rem → 封面 174rem（比 5 列那版的
   115rem 大 51%），4 张正好填满整行不留右边空隙；一页 20 张多出来的排由 .bph-scroll 滚动，
   分页条固定在最下面不再裁卡（0.8.0 起 .bph-scroll 就是可滚动的，0.4.0「裁在面板底」的根因已解）。 */
.bph-scroll{flex:1 1 auto;min-height:0;overflow-y:auto;overflow-x:hidden;}
.bph-grid{display:flex;flex-direction:row;flex-wrap:wrap;align-content:flex-start;margin:2rem -6rem 2rem -6rem;}
.bph-card{width:309rem;margin:0 6rem 10rem 6rem;border-radius:9rem;overflow:hidden;cursor:pointer;
  background-color:#1d2b3a;border:1rem solid rgba(150,178,200,0.16);transition:border-color 120ms,background-color 120ms;}
.bph-card:hover{border-top-color:var(--accentColorNormal);border-right-color:var(--accentColorNormal);border-bottom-color:var(--accentColorNormal);border-left-color:var(--accentColorNormal);background-color:#22303f;}
.bph-cover{position:relative;width:100%;height:174rem;overflow:hidden;background-color:#0d151f;}
/* object-fit 不认（官方 CSS 也 0 使用）→ 封面按 100%×100% 铺，出图比例由 M3 导出侧固定 16:9 */
.bph-cover img{width:100%;height:100%;display:block;}
.bph-cover-svg{width:100%;height:100%;display:block;}
.bph-catbar{position:absolute;left:0;top:0;width:3rem;height:100%;}
.bph-strip{position:absolute;left:0;right:0;bottom:0;height:26rem;display:flex;flex-direction:row;align-items:center;
  padding:0 6rem;background-color:rgba(10,16,24,0.72);}
.bph-area{font-size:10rem;color:#dbe6f0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;max-width:190rem;}
.bph-stat{display:flex;flex-direction:row;align-items:center;cursor:pointer;padding:2rem 3rem;border-radius:5rem;}
/* :first-of-type 不认 → 第一颗统计按钮由 JS 带这个类，作用还是「把统计推到右侧」 */
.bph-stat+.bph-stat{margin-left:2rem;}
.bph-stat-n{font-size:11rem;color:#dbe6f0;margin-left:3rem;}
/* 0.7.0 需求 3：名称 · 作者 · 时间同一排；0.9.0 需求 5：这一排**垂直居中对齐**，
   头像块、文字、时间三者同高同中线（以前头像 14rem 与 13rem 文字混在一排，看着一高一低）。
   名字吃掉剩余宽度并最先截断（min-width:0），作者名给上限，时间永远不缩。 */
.bph-foot{display:flex;flex-direction:row;align-items:center;height:28rem;padding:0 7rem;}
.bph-name{font-size:13rem;color:#F0FBFF;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;
  flex:1 1 auto;min-width:0;line-height:1.2;}
.bph-mini-av{width:14rem;height:14rem;border-radius:7rem;display:flex;align-items:center;justify-content:center;flex:0 0 14rem;}
.bph-mini-txt{font-size:9rem;color:#121a26;font-weight:bold;}
.bph-by{font-size:10.5rem;color:#c4d2df;margin-left:6rem;display:flex;flex-direction:row;align-items:center;
  white-space:nowrap;overflow:hidden;text-overflow:ellipsis;flex:0 1 auto;max-width:96rem;line-height:1.2;}
.bph-when{font-size:10rem;color:#b6c6d6;margin-left:6rem;white-space:nowrap;flex:0 0 auto;line-height:1.2;}

/* ---------- 状态位（加载中 / 空 / 无结果 / 失败）---------- */
.bph-state{flex:1 1 auto;display:flex;flex-direction:column;align-items:center;justify-content:center;min-height:0;padding:0 40rem;}
.bph-state-t{font-size:17rem;margin-top:14rem;text-align:center;line-height:1.5;color:#F0FBFF;}
.bph-state-s{font-size:12.5rem;color:#b6c6d6;margin-top:8rem;text-align:center;line-height:1.5;max-width:620rem;}
.bph-state-tech{font-size:11rem;color:#9fb2c6;margin-top:10rem;text-align:center;max-width:700rem;
  border:1rem solid rgba(150,178,200,0.22);border-radius:6rem;padding:4rem 8rem;}
.bph-spin{width:44rem;height:44rem;animation:bph-rot 1.1s linear infinite;}
@keyframes bph-rot{from{transform:rotate(0deg);}to{transform:rotate(360deg);}}
/* 0.9.0 需求 3：按钮是**按钮**，不是一行字。三件事一起钉死：
   ① 有底色 + 描边（原来只有描边，深色面板上看着就像文字）；
   ② 内容**居中**（justify-content:center）—— 作者点的「图标没出来，文字跑到按钮右侧」就是
      flex-start + 一个空图标槽造成的，没图标的按钮现在文字自动居中；
   ③ 文字颜色写死（不靠继承），深色底上永远是 #F0FBFF。
   高度统一 34rem：同一排里所有按钮同高（需求 5「不要一个高一个低」）。 */
.bph-btn{display:flex;flex-direction:row;align-items:center;justify-content:center;height:34rem;
  padding:0 16rem;border-radius:8rem;color:#F0FBFF;text-align:center;line-height:1.2;
  border:1rem solid rgba(150,178,200,0.34);cursor:pointer;font-size:13.5rem;background-color:rgba(255,255,255,0.07);background-image:none;white-space:nowrap;}
/* 0.9.0 需求 3 的一条真根因：面板里有 20 处用的是**真的 <button>**（表单语义要留着），
   而 UA 默认给 button 一套浅灰底 + 渐变 + outset 边框，压在深色面板上就是「简陋 / 看不清」。
   这里只扒**没有任何 class 会用到**的两样（渐变、字体），**不写 background-color 和 color** ——
   .bph-panel button 的特异度是 (0,1,1)，比任何单类规则（0,1,0）都高，一旦在这里写死底色和字色，
   它会把 .bph-chip / .bph-shot-add / .bph-btn-lib 那些自己的配色全部盖掉（这一版就差点踩进去）。
   确实没有底色的那一处（区界下拉里的 .bph-dpick-item）在自己那条规则里写明白。 */
.bph-panel button{background-image:none;font-family:inherit;}
/* 输入框与简介框同理：UA 给它们一套 Arial/等宽，和面板其余文字（游戏自己的字体）对不上，
   同一屏里就会出现两种字形重量。只写 font-family —— 底色与字色上面解释过，不能写在这里。 */
.bph-panel input,.bph-panel textarea{font-family:inherit;}
.bph-btn:hover{border-top-color:var(--accentColorNormal);border-right-color:var(--accentColorNormal);border-bottom-color:var(--accentColorNormal);border-left-color:var(--accentColorNormal);background-color:rgba(255,255,255,0.12);}
.bph-btn-warn{color:var(--warningColor);}
.bph-btn-row{display:flex;flex-direction:row;align-items:center;justify-content:center;margin-top:18rem;}
/* 计数说明（0.7.0 需求 4）：紧贴在那两个数字下面一行小字 —— 解释的是它们，不该跑到屏幕外 */

/* ---------- 分页 ---------- */
.bph-pager{height:42rem;flex:0 0 42rem;display:flex;flex-direction:row;align-items:center;justify-content:center;
  border-top:1rem solid rgba(150,178,200,0.20);}
.bph-pg{min-width:26rem;height:26rem;padding:0 5rem;margin:0 3rem;border-radius:6rem;display:flex;align-items:center;
  justify-content:center;font-size:13rem;color:#b6c6d6;cursor:pointer;border:1rem solid rgba(255,255,255,0.00);}
.bph-pg:hover{color:#F0FBFF;border-color:rgba(150,178,200,0.34);}
/* 0.3.0 这两条写在 background/border-color 里 → 整条丢弃，激活页码当时是「看不见的高亮」 */
.bph-pg-on{color:#08222a;background-color:var(--accentColorNormal);font-weight:bold;}
.bph-pg-off{opacity:0.3;cursor:default;}
/* 首页/末页（需求 6）：同一排里只改宽度，高度一个数都不动 —— 一排里出现两种高度最显眼 */
.bph-pg-edge{min-width:32rem;padding:0 6rem;}
.bph-count{font-size:12rem;color:#b6c6d6;margin-left:auto;white-space:nowrap;}

/* ---------- 浮层提示：三种状态色只走长写法 --- */
.bph-toast{position:absolute;left:50%;bottom:24rem;margin-left:-260rem;width:520rem;padding:10rem 14rem;border-radius:9rem;
  font-size:13.5rem;text-align:center;pointer-events:none;border:1rem solid rgba(150,178,200,0.28);
  background-color:rgba(12,18,26,0.95);color:#F0FBFF;}
.bph-toast-err{border-left-color:var(--negativeColor);border-left-width:4rem;}
.bph-toast-warn{border-left-color:var(--warningColor);border-left-width:4rem;}
.bph-toast-ok{border-left-color:var(--positiveColor);border-left-width:4rem;}

/* ---------- 顶栏：账号按钮 + 那一句淡蓝提示（需求 3/4）---------- */
/* 提示语用字面量淡蓝而不是 var：它必须明显是「一句提醒」，跟主题色走会在橙色主题下变成橙字 */
.bph-share{font-size:12rem;color:#7ec8f2;margin-right:14rem;white-space:nowrap;}
/* 需求 8：这颗 = 纯色底 + 署名首字母大写（底色由前端按署名哈希给到 style 上）。
   以前它是 <img>：现在里面是一个 <span>，所以必须是 flex 居中，字母才不会贴左上角。 */
.bph-avatar{width:34rem;height:34rem;flex:0 0 34rem;border-radius:7rem;cursor:pointer;display:flex;
  align-items:center;justify-content:center;border:1rem solid rgba(150,178,200,0.38);}
.bph-avatar span{font-size:16rem;font-weight:bold;color:#08222a;}
.bph-login-box{height:34rem;min-width:60rem;padding:0 12rem;border-radius:8rem;display:flex;align-items:center;
  justify-content:center;cursor:pointer;font-size:13rem;font-weight:bold;color:#08222a;background-color:var(--accentColorNormal);}
.bph-login-box:hover{background-color:var(--accentColorNormal-hover);}

/* ---------- 左栏底部：选中那一类的定义（需求 9）---------- */
.bph-side-desc{margin:12rem 8rem 0 8rem;padding:9rem 10rem;border-radius:8rem;font-size:11.5rem;line-height:1.45;
  color:#b6c6d6;background-color:rgba(255,255,255,0.04);border:1rem solid rgba(150,178,200,0.16);}

/* ---------- 下拉遮罩（需求 5）：整屏一层透明 div，点哪儿都收；菜单自己的 .bph-drop 比它高一级 ---------- */
.bph-drop-scrim{position:fixed;left:0;top:0;width:100%;height:100%;z-index:500;pointer-events:auto;}

/* ---------- 市辖区面板底部那颗上传（需求 2，条目挂进游戏自己的 footer，所以尺寸按它那一排来）---------- */
.bph-drow{display:flex;flex-direction:row;align-items:center;}
.bph-btn-main{color:#08222a;font-weight:bold;background-color:var(--accentColorNormal);border-color:rgba(255,255,255,0.22);}
.bph-btn-main:hover{background-color:var(--accentColorNormal-hover);border-color:rgba(255,255,255,0.34);}
.bph-btn-main[disabled]{opacity:0.45;cursor:default;}
.bph-btn-off{color:#F0FBFF;background-color:rgba(255,255,255,0.06);}
/* 0.9.0 需求 1：详情页那颗「已下载的蓝图」原来和普通 .bph-btn 一模一样 —— 玩家刚把蓝图下完，
   最想做的就是「我那张图去哪了」，这一颗必须看得出它通向本机库。和左栏那颗同一套强调色。 */
.bph-btn-lib{background-color:rgba(75,195,241,0.16);border-color:rgba(122,211,245,0.42);color:#F0FBFF;}
.bph-btn-lib:hover{background-color:rgba(75,195,241,0.28);}
.bph-btn+.bph-btn{margin-left:8rem;}
/* 0.9.0 需求 3 的「图标没出来，文字却跑到按钮右边」：间距原来写在 .bph-btn span 上
   （margin-left:5rem），于是**没有图标的按钮**也凭空多出 5rem 左边距 —— justify-content:center
   把「空槽+文字」这一整组居中，文字就永久偏右半格。间距改成挂在**图标自己**的右侧：
   有图标的按钮照常分开，纯文字按钮真正居中。 */
.bph-btn svg{margin-right:5rem;flex:0 0 auto;}
.bph-darea{font-size:11.5rem;color:#7ec8f2;margin-left:10rem;white-space:nowrap;}
.bph-form{display:flex;flex-direction:column;}
/* 表单标签：这一屏是**列**布局，所以标签就是一行（0.5.5 那版它是 row 里的一格，定宽 88rem）。
   列里再写 flex:0 0 88rem 会变成「高度 88rem」—— 实拍里那一大段空白就是这么来的，现在去掉。 */
.bph-form-label{font-size:11.5rem;color:#b6c6d6;margin-top:8rem;}
/* flex 只给**收缩**不给生长（0 1 auto）：这一屏的表单是 column，写成 1 1 auto 的输入框会沿主轴长高，
   实拍里那个「蓝图名称」框被拉成 150rem 的一条空白 —— 宽度本来就有 align-items:stretch 兜着，不需要 grow。 */
.bph-input{flex:0 1 auto;height:28rem;padding:0 8rem;border-radius:6rem;font-size:12.5rem;color:#F0FBFF;min-width:0;
  border:1rem solid rgba(150,178,200,0.28);background-color:rgba(255,255,255,0.05);}
/* 简介框：原来只写了 height/padding，**底色与文字色都没给** → 浏览器与 Cohtml 都按默认画成一块白，
   在深色面板里就是一张刺眼的白纸（0.8.0 实拍抓到的第二条）。写法与 .bph-input 对齐，
   另外把 resize 关掉：玩家拖出一个 600rem 高的框会把整栏顶歪。 */
.bph-textarea{height:76rem;padding:6rem 8rem;border-radius:6rem;font-size:12.5rem;color:#F0FBFF;
  border:1rem solid rgba(150,178,200,0.28);background-color:rgba(255,255,255,0.05);resize:none;line-height:1.5;}
.bph-chips{display:flex;flex-direction:row;flex-wrap:wrap;flex:1 1 auto;}
.bph-chip{font-size:11.5rem;padding:3rem 8rem;margin:2rem;border-radius:6rem;cursor:pointer;color:#c9d7e4;
  border:1rem solid rgba(150,178,200,0.24);background-color:rgba(255,255,255,0.04);}
.bph-chip-on{color:#FFFFFF;font-weight:bold;background-color:rgba(75,195,241,0.30);border-color:rgba(122,211,245,0.55);}
.bph-form-foot{display:flex;flex-direction:row;align-items:center;justify-content:center;margin-top:9rem;}
/* 表单底下那句「关面板不丢数据」：小字、靠右（它离按钮最近，解释的就是这一排） */
.bph-form-note{margin-top:7rem;font-size:11rem;color:#b6c6d6;text-align:right;}
.bph-warn-line{display:flex;flex-direction:row;align-items:center;font-size:11.5rem;color:var(--warningColor);margin-top:5rem;}
.bph-warn-line svg{margin-right:5rem;}

/* ---------- 主面板里的兜底：游戏条目没挂上时才出现（不把玩家堵死）---------- */
.bph-fallback{display:flex;flex-direction:column;margin:10rem 14rem 0 14rem;padding:10rem 12rem;border-radius:9rem;
  border:1rem solid rgba(150,178,200,0.20);background-color:rgba(126,200,242,0.08);}
.bph-fallback-title{font-size:12.5rem;color:#7ec8f2;line-height:1.4;}
.bph-fallback-body{display:flex;flex-direction:row;align-items:center;margin-top:8rem;}

/* ---------- 顶栏账号区（需求 4）---------- */
/* 文字一律包在 <span> 里，所以这里给 span 定字号：Cohtml 的 flex 容器排「裸文本节点」不可靠，
   0.4.0 那颗登录按钮在实机上就是空白的 —— 预览台（Chrome）里却是好的，属于只能靠实机反馈抓的那类。 */
.bph-login-box span{font-size:13rem;font-weight:bold;color:#08222a;}

/* ---------- 上传表单里的规格说明（需求 7）---------- */
.bph-spec{margin-top:9rem;padding:8rem 10rem;border-radius:8rem;background-color:rgba(255,255,255,0.03);
  border:1rem solid rgba(150,178,200,0.16);}
.bph-spec-h{font-size:11.5rem;color:#7ec8f2;margin-bottom:4rem;}
.bph-spec-l{font-size:10.5rem;color:#b6c6d6;line-height:1.5;}

/* ---------- 详情页（需求 7）---------- */
.bph-detail{flex:1 1 auto;display:flex;flex-direction:row;min-height:0;padding:14rem 16rem;}
.bph-dleft{width:845rem;flex:0 0 845rem;display:flex;flex-direction:column;margin-right:16rem;min-height:0;overflow-y:auto;}
.bph-dcover{width:845rem;height:475rem;border-radius:10rem;overflow:hidden;background-color:#0d151f;
  border:1rem solid rgba(150,178,200,0.18);}
.bph-dcover img{width:100%;height:100%;display:block;}
.bph-dstrip{display:flex;flex-direction:row;align-items:center;margin-top:9rem;}
.bph-dstat{display:flex;flex-direction:row;align-items:center;margin-left:12rem;}
.bph-dstat svg{margin-right:4rem;}
.bph-dstat-n{font-size:12rem;color:#dbe6f0;}
.bph-chip-flat{cursor:default;}
.bph-dapply{margin-top:12rem;padding:10rem 12rem;border-radius:9rem;background-color:rgba(255,255,255,0.04);
  border:1rem solid rgba(150,178,200,0.18);}
.bph-dapply-t{font-size:13rem;color:#F0FBFF;font-weight:bold;}
.bph-dapply-s{font-size:11.5rem;color:#b6c6d6;line-height:1.45;margin-top:4rem;}
.bph-dapply-m{display:flex;flex-direction:row;align-items:center;font-size:11.5rem;color:var(--warningColor);margin-top:6rem;}
.bph-dapply-m svg{margin-right:5rem;}
.bph-dapply-ok{color:var(--positiveColor);}
.bph-dright{flex:1 1 auto;min-width:0;width:407rem;display:flex;flex-direction:column;overflow-y:auto;}
.bph-dname{font-size:21rem;font-weight:bold;color:#F0FBFF;line-height:1.3;}
.bph-dby{display:flex;flex-direction:row;align-items:center;margin-top:7rem;flex-wrap:wrap;}
.bph-dby-n{font-size:13rem;color:#cfe6f5;margin:0 8rem 0 6rem;}
.bph-ddesc{font-size:13rem;color:#c9d7e4;line-height:1.5;margin-top:10rem;}
.bph-ddim{color:#9fb2c6;font-style:italic;}
.bph-dsec-h{font-size:11.5rem;color:#9fb2c6;letter-spacing:1.4rem;margin:14rem 0 4rem 0;}
.bph-drow2{display:flex;flex-direction:row;align-items:flex-start;padding:3rem 0;border-bottom:1rem solid rgba(150,178,200,0.10);}
.bph-dk{width:150rem;flex:0 0 150rem;font-size:12rem;color:#b6c6d6;}
.bph-dv{flex:1 1 auto;font-size:12rem;color:#F0FBFF;min-width:0;}
.bph-dassets{display:flex;flex-direction:row;flex-wrap:wrap;margin-top:4rem;}
.bph-dasset{font-size:11rem;color:#c9d7e4;padding:3rem 7rem;margin:3rem;border-radius:6rem;
  background-color:rgba(255,255,255,0.04);border:1rem solid rgba(150,178,200,0.16);}
.bph-dasset-mod{border-color:rgba(255,164,45,0.55);color:#ffd9a3;}
.bph-dim{color:#9fb2c6;}

/* ---------- 个人页（需求 4）---------- */
.bph-profile{flex:1 1 auto;display:flex;flex-direction:column;min-height:0;padding:16rem 18rem;overflow-y:auto;}
.bph-p-head{display:flex;flex-direction:row;align-items:center;padding-bottom:12rem;
  border-bottom:1rem solid rgba(150,178,200,0.18);}
.bph-p-ava{width:52rem;height:52rem;flex:0 0 52rem;border-radius:10rem;display:flex;align-items:center;justify-content:center;
  margin-right:12rem;}
.bph-p-ava span{font-size:24rem;font-weight:bold;color:#08222a;}
.bph-p-id{display:flex;flex-direction:column;min-width:0;flex:1 1 auto;}
.bph-p-name{font-size:18rem;font-weight:bold;color:#F0FBFF;}
.bph-p-key{font-size:11.5rem;color:#b6c6d6;margin-top:3rem;}
.bph-p-mono{color:#cfe6f5;margin-left:6rem;}
.bph-p-ops{display:flex;flex-direction:row;align-items:center;margin-left:14rem;flex:0 0 auto;}
/* 需求 5：两栏**均分**。这里必须是 flex:1 1 0（等分基准），
   以前写的是 1 1 auto —— 内容多的一栏会把另一栏挤窄，玩家看到的就不是 50-50。 */
.bph-p-cols{display:flex;flex-direction:row;align-items:flex-start;flex:1 1 auto;min-height:0;margin-top:12rem;}
.bph-p-col{flex:1 1 0;min-width:0;display:flex;flex-direction:column;}
/* 中缝各出一半：左右两栏的**内宽**因此完全相等，卡片列数不会一栏 2 张、另一栏挤成 1 张 */
.bph-p-col-l{margin-right:9rem;}
.bph-p-col-r{margin-left:9rem;}
.bph-sec-h{display:flex;flex-direction:row;align-items:center;font-size:14rem;font-weight:bold;color:#F0FBFF;}
.bph-sec-h svg{margin-right:6rem;}
.bph-p-note{font-size:11rem;color:#9fb2c6;line-height:1.45;margin:5rem 0 8rem 0;}
.bph-p-empty{font-size:12rem;color:#9fb2c6;padding:14rem;border-radius:8rem;text-align:center;line-height:1.45;
  background-color:rgba(255,255,255,0.03);border:1rem solid rgba(150,178,200,0.14);}
/* 需求 5：一栏里一排两张，卡片与首页同一形状，只是按这一栏的宽度重算。
   288rem 宽配 162rem 高的封面 = 正好 16:9（Cohtml 不吃 object-fit，比例错了玩家封面会被拉扁）；
   左右各 10rem 外边距 → 两张之间 20rem 中缝，比首页那 10rem 松一点（点名的就是这一点）。 */
.bph-p-grid{display:flex;flex-direction:row;flex-wrap:wrap;align-content:flex-start;margin:0 -10rem;}
.bph-p-grid .bph-card{width:288rem;margin:0 10rem 12rem 10rem;}
.bph-p-grid .bph-cover{height:162rem;}

/* ---------- 入口方块（GameTopLeft）---------- */
/* 外层只负责「在自动排列的那一行里占住自己、不伸不缩」：
   容器 .info-menu-layout 是 absolute top/left:10rem 的 display:flex 行，官方与所有模组的方块都在这一行，
   间距由容器的 >*{margin:0 6rem 6rem 0} 给 —— 位置本来就是自动的，模组不需要算 left。 */
.bph-toggle{position:relative;display:flex;flex-direction:row;align-items:stretch;flex:0 0 auto;pointer-events:auto;}
/* 只有拿不到 cs2/ui 的 Button 时才用：按官方 .button_ke4 的四个数画同一个方块（尺寸走 var 长写法）。 */
.bph-launch{width:40rem;height:40rem;padding:6rem;display:flex;align-items:center;justify-content:center;cursor:pointer;
  border-top-left-radius:var(--floatingToggleBorderRadius);border-top-right-radius:var(--floatingToggleBorderRadius);
  border-bottom-left-radius:var(--floatingToggleBorderRadius);border-bottom-right-radius:var(--floatingToggleBorderRadius);
  background-color:var(--accentColorNormal);}
.bph-launch:hover{background-color:var(--accentColorNormal-hover);}
.bph-launch:active{background-color:var(--accentColorNormal-pressed);}
/* 图案 = 随包的 .svg 文件（官方 .icon_be5 同口径：100%×100%，白色描边画在文件里，不用 mask 也不用 data URI） */
.bph-launch-img{width:100%;height:100%;display:block;}
/* ---------- 地形晕渲预览（0.5.5 需求 5）---------- */
.bph-terr{margin-top:12rem;}
.bph-terr-h{font-size:11.5rem;color:#9fb2c6;letter-spacing:1.4rem;margin-bottom:5rem;}
.bph-terr-img{width:845rem;height:300rem;border-radius:10rem;overflow:hidden;background-color:#0d151f;
  border:1rem solid rgba(150,178,200,0.18);}
.bph-terr-svg{width:100%;height:100%;display:block;}
.bph-terr-note{font-size:11rem;color:#b6c6d6;margin-top:5rem;}

/* ---------- 上传视图（0.5.5 需求 4：图 2/3 + 信息 1/3；0.8.0 需求 5 在这一屏加收件）---------- */
/* 0.8.0 实拍抓到的一条：这一屏原来是**一个 row**，标题「上传蓝图」也被当成 row 的一项，
   被左边那 845rem 挤到只剩几个字宽 → 标题折成两行压在轮廓图上。现在改成
   列（标题在上，下面才是 .bph-up-cols 那一行），结构对了才不用给标题写负 margin。 */
.bph-upload{flex:1 1 auto;display:flex;flex-direction:column;min-height:0;padding:14rem 16rem;}
.bph-up-title{font-size:18rem;font-weight:bold;color:#F0FBFF;margin-bottom:10rem;}
.bph-up-cols{flex:1 1 auto;display:flex;flex-direction:row;min-height:0;}
.bph-up-left{width:845rem;flex:0 0 845rem;margin-right:16rem;display:flex;flex-direction:column;
  min-height:0;overflow-y:auto;}
.bph-up-canvas{width:845rem;height:520rem;border-radius:12rem;overflow:hidden;background-color:#0d151f;
  border:1rem solid rgba(150,178,200,0.18);display:flex;align-items:center;justify-content:center;
  position:relative;}
/* ---------- 0.9.0 需求 10：左边那块 3D 面貌图 ---------- */
/* 0.9.0 之前这里是「一张 2D 区界多边形」与「没有区时的兜底」两条规则，都已撤掉 ——
   需求说「直接换成 3D 图」，留着就是没人用的死规则，check-classes 会当场报出来。
   （这里刻意不把那两条的类名原样写出来：check-classes 扫的是整份文本，注释里也算。） */
/* 图由 C# 侧渲染成一份 SVG 落进 %TEMP%，这里只是 <img>。Cohtml 不认 object-fit，
   而这张图的 viewBox 就是 845×520（与这块容器 1:1），所以铺满不需要任何额外声明。
   ?s=<seed> 是必须的：换种子后文件名一样、内容不同，浏览器会拿缓存里那张旧的。 */
.bph-up-viz{width:100%;height:100%;display:block;}
/* 「换一幅」压在大图右下角。用绝对定位而不是塞进 flex 行：它要盖在图上，
   .bph-up-canvas 已经是 relative 的定位上下文。 */
.bph-up-viz-regen{position:absolute;right:8rem;bottom:8rem;width:26rem;height:26rem;
  display:flex;align-items:center;justify-content:center;cursor:pointer;color:#F0FBFF;
  background-color:rgba(9,15,22,0.72);
  border-top:1rem solid rgba(150,178,200,0.28);border-right:1rem solid rgba(150,178,200,0.28);
  border-bottom:1rem solid rgba(150,178,200,0.28);border-left:1rem solid rgba(150,178,200,0.28);
  border-radius:6rem;background-image:none;}
.bph-up-viz-regen:hover{background-color:rgba(75,195,241,0.55);}
.bph-up-viz-wait{display:flex;flex-direction:column;align-items:center;justify-content:center;
  color:#b6c6d6;font-size:12rem;}
/* 0.9.0 需求 5：这一排「区名 + 面积」是**同一排文字**，必须同一条中线。
   原来 align-items:flex-start 且值带 margin-top:4rem —— 11rem 的标签贴顶、14rem 的值往下坐，
   实拍就是一高一低。改成整排居中，两边都不加 margin-top，行高统一。 */
.bph-up-facts{display:flex;flex-direction:row;align-items:center;margin-top:12rem;}
/* 标签与值之间原来没有水平间距（四个 flex 项首尾贴在一起），实拍里「采集这块地」和区名直接连成一串。
   间距一律用 margin 而不是 gap：Cohtml 对 gap 的支持按版本漂，0.3.x 起这条已经吃过亏。 */
.bph-up-fk{display:flex;flex-direction:row;align-items:center;font-size:11rem;color:#9fb2c6;margin-right:6rem;
  line-height:1.2;white-space:nowrap;flex:0 0 auto;}
.bph-up-fk svg{margin-right:5rem;}
.bph-up-fv{font-size:14rem;font-weight:bold;color:#F0FBFF;margin-right:18rem;line-height:1.2;
  flex:0 1 auto;min-width:0;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}
.bph-up-right{flex:1 1 auto;min-width:0;width:407rem;display:flex;flex-direction:column;overflow-y:auto;}

/* ---------- 昵称编辑（0.6.0）---------- */
.bph-p-namerow{display:flex;flex-direction:row;align-items:center;}
.bph-nick-btn{margin-left:10rem;padding:3rem 8rem;font-size:11rem;}
.bph-nick-btn svg{margin-right:4rem;}
.bph-nick-edit{display:flex;flex-direction:row;align-items:center;}
.bph-nick-in{width:280rem;flex:0 0 280rem;margin-right:8rem;}
.bph-p-server{font-size:11rem;color:#b6c6d6;margin-top:5rem;line-height:1.45;}
.bph-p-server-ok{color:var(--positiveColor);}
.bph-p-dim{color:#9fb2c6;}

/* ---------- 0.8.0 需求 1：并进游戏「拆除」那一排的按钮 ---------- */
/* 那一排本来就是游戏自己的 flex 行（聚焦 / 跟随 / 拆除），我们只在它**后面**补一格，
   所以外层只能是「原样穿过」的容器：不改它的对齐，也不给它底色，否则整排会错位。
   尺寸按那一排自己的图标块（官方 .button_ke4 同档 = 40rem 见方的浮动块），
   比自己高的按钮会把整排的垂直居中顶歪 —— 需求 3 点名的「不许有比别的高/矮的按钮」就是这条。 */
.bph-act-wrap{display:flex;flex-direction:row;align-items:center;flex-wrap:nowrap;}
.bph-act-cell{display:flex;flex-direction:row;align-items:center;margin-left:8rem;flex:0 0 auto;}
.bph-act-btn{width:40rem;height:40rem;flex:0 0 40rem;display:flex;align-items:center;justify-content:center;
  cursor:pointer;border-radius:8rem;color:#F0FBFF;
  border-top:1rem solid rgba(150,178,200,0.28);border-right:1rem solid rgba(150,178,200,0.28);
  border-bottom:1rem solid rgba(150,178,200,0.28);border-left:1rem solid rgba(150,178,200,0.28);
  background-color:rgba(75,195,241,0.18);}
.bph-act-btn:hover{background-color:var(--accentColorNormal);}
.bph-act-btn[disabled]{opacity:0.4;cursor:default;}
.bph-act-btn[disabled]:hover{background-color:rgba(75,195,241,0.18);}

/* ---------- 0.9.0 需求 1：左栏最下面那颗「已下载的蓝图 / 返回社区工坊」 ----------
   0.8.0 那版它复用了类型清单的 .bph-cat 形状（一行小字 + 一个点），作者实机的评价是「简陋」。
   现在是一颗正经按钮：固定 38rem 高、有底色与描边、图标 + 文字**居中成一组**、hover 与选中都有反馈。
   它仍然是「换池子看」而不是第八个类型，所以与上面那列之间留一条空隙，不再粘在一起。 */
.bph-lib{display:flex;flex-direction:row;align-items:center;justify-content:center;height:38rem;flex:0 0 38rem;
  margin:12rem 8rem 0 8rem;border-radius:8rem;cursor:pointer;
  background-color:rgba(75,195,241,0.12);
  border-top:1rem solid rgba(122,211,245,0.34);border-right:1rem solid rgba(122,211,245,0.34);
  border-bottom:1rem solid rgba(122,211,245,0.34);border-left:1rem solid rgba(122,211,245,0.34);}
.bph-lib:hover{background-color:rgba(75,195,241,0.22);}
.bph-lib-on{background-color:rgba(75,195,241,0.30);}
.bph-lib-on:hover{background-color:rgba(75,195,241,0.36);}
.bph-lib-t{font-size:13rem;color:#F0FBFF;margin-left:7rem;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}

/* ---------- 0.8.0 需求 5：封面 / 截图两条收件口 ---------- */
.bph-shots{display:flex;flex-direction:row;flex-wrap:wrap;align-content:flex-start;margin:2rem 0 0 0;}
.bph-shot{position:relative;width:128rem;height:96rem;margin:0 8rem 8rem 0;border-radius:8rem;overflow:hidden;
  background-color:#0d151f;
  border-top:1rem solid rgba(150,178,200,0.22);border-right:1rem solid rgba(150,178,200,0.22);
  border-bottom:1rem solid rgba(150,178,200,0.22);border-left:1rem solid rgba(150,178,200,0.22);}
.bph-shot-img{width:128rem;height:96rem;display:block;cursor:pointer;}
.bph-shot-bar{position:absolute;left:0;right:0;bottom:0;height:22rem;display:flex;flex-direction:row;align-items:center;
  background-color:rgba(9,15,22,0.78);}
.bph-shot-tag{font-size:10rem;color:#dbe6f0;margin:0 5rem;white-space:nowrap;}
/* 三颗小键同宽同高（需求 3）：左右移两颗一样大，删掉那颗也只比它们宽一点，绝不高一点 */
.bph-shot-mv{width:20rem;height:22rem;flex:0 0 20rem;display:flex;align-items:center;justify-content:center;
  cursor:pointer;background-color:rgba(255,255,255,0.06);color:#F0FBFF;
  border-top:1rem solid rgba(150,178,200,0.16);border-right:1rem solid rgba(150,178,200,0.16);
  border-bottom:1rem solid rgba(150,178,200,0.16);border-left:1rem solid rgba(150,178,200,0.16);
  border-radius:0;background-image:none;}
.bph-shot-mv:hover{background-color:var(--accentColorNormal);}
.bph-shot-mv[disabled]{opacity:0.32;cursor:default;}
.bph-shot-mv[disabled]:hover{background-color:rgba(255,255,255,0.06);}
.bph-shot-x{width:24rem;height:22rem;flex:0 0 24rem;margin-left:auto;display:flex;align-items:center;justify-content:center;
  cursor:pointer;color:var(--negativeColor);background-color:rgba(255,255,255,0.06);
  border-top:1rem solid rgba(150,178,200,0.16);border-right-width:0;border-bottom-width:0;
  border-left:1rem solid rgba(150,178,200,0.16);border-radius:0;background-image:none;}
.bph-shot-x:hover{background-color:rgba(233,95,74,0.35);}
.bph-shot-add{width:128rem;height:96rem;margin:0 8rem 8rem 0;border-radius:8rem;display:flex;
  flex-direction:column;align-items:center;justify-content:center;cursor:pointer;color:#b6c6d6;font-size:10.5rem;
  background-color:rgba(255,255,255,0.03);
  border-top:1rem dashed rgba(150,178,200,0.34);border-right:1rem dashed rgba(150,178,200,0.34);
  border-bottom:1rem dashed rgba(150,178,200,0.34);border-left:1rem dashed rgba(150,178,200,0.34);}
.bph-shot-add:hover{color:#F0FBFF;border-top-color:var(--accentColorNormal);border-right-color:var(--accentColorNormal);
  border-bottom-color:var(--accentColorNormal);border-left-color:var(--accentColorNormal);}
.bph-shot-add span{font-size:10.5rem;margin-top:4rem;}
/* 「和3D面貌图一样」：和上面那颗收件口同宽同高（需求 3：三颗小键不许高矮不一）。
   disabled 时用实打实的降透明度 + 默认光标 —— 不可按的按钮必须**看起来**不可按，
   而不是按下去没反应让人猜。 */
.bph-shot-add-viz{border-top-style:solid;border-right-style:solid;border-bottom-style:solid;border-left-style:solid;
  border-top-color:rgba(75,195,241,0.5);border-right-color:rgba(75,195,241,0.5);
  border-bottom-color:rgba(75,195,241,0.5);border-left-color:rgba(75,195,241,0.5);}
.bph-shot-add-viz:hover{color:#F0FBFF;}
.bph-shot-add-viz[disabled]{opacity:0.4;cursor:default;border-top-color:rgba(150,178,200,0.34);
  border-right-color:rgba(150,178,200,0.34);border-bottom-color:rgba(150,178,200,0.34);
  border-left-color:rgba(150,178,200,0.34);}
.bph-shot-add-viz[disabled]:hover{color:#b6c6d6;}

/* 点开的大图（需求 5：滚轮缩放、再点一下关）。
   遮罩必须是 position:fixed：.bph-panel 自己有 overflow:hidden，绝对定位的子层会被它裁掉。 */
.bph-lightbox{position:fixed;left:0;top:0;width:100%;height:100%;z-index:1200;pointer-events:auto;
  display:flex;flex-direction:column;align-items:center;justify-content:center;
  background-color:rgba(6,10,15,0.88);cursor:pointer;}
.bph-lb-img{width:900rem;height:506rem;display:block;}
.bph-lb-hint{margin-top:12rem;font-size:12rem;color:#b6c6d6;}

/* ---------- 0.9.0 需求 8：面板内截图选择器 ---------- */
.bph-pick{position:fixed;left:0;top:0;width:100%;height:100%;z-index:1250;pointer-events:auto;
  display:flex;flex-direction:row;align-items:center;justify-content:center;
  background-color:rgba(6,10,15,0.72);}
.bph-pick-card{width:640rem;max-height:560rem;display:flex;flex-direction:column;border-radius:12rem;
  background-color:#17222f;padding:14rem 16rem;
  border-top:1rem solid rgba(150,178,200,0.30);border-right:1rem solid rgba(150,178,200,0.30);
  border-bottom:1rem solid rgba(150,178,200,0.30);border-left:1rem solid rgba(150,178,200,0.30);
  box-shadow:0 18rem 46rem rgba(0,0,0,0.66);}
.bph-pick-head{display:flex;flex-direction:row;align-items:center;}
.bph-pick-h{font-size:16rem;font-weight:bold;color:#F0FBFF;}
.bph-pick-x{width:26rem;height:26rem;margin-left:auto;display:flex;align-items:center;justify-content:center;
  cursor:pointer;border-radius:6rem;color:#F0FBFF;background-color:rgba(255,255,255,0.07);border-width:0;}
.bph-pick-x:hover{background-color:rgba(255,255,255,0.16);}
.bph-pick-hint{font-size:11.5rem;color:#b6c6d6;margin-top:4rem;line-height:1.4;}
.bph-pick-note{font-size:12.5rem;color:#b6c6d6;margin-top:10rem;padding:14rem;text-align:center;line-height:1.5;
  border-radius:8rem;background-color:rgba(255,255,255,0.03);
  border-top:1rem solid rgba(150,178,200,0.14);border-right:1rem solid rgba(150,178,200,0.14);
  border-bottom:1rem solid rgba(150,178,200,0.14);border-left:1rem solid rgba(150,178,200,0.14);}
.bph-pick-bad{color:var(--warningColor);}
.bph-pick-list{flex:1 1 auto;min-height:0;margin-top:10rem;overflow-y:auto;border-radius:8rem;
  background-color:rgba(255,255,255,0.02);
  border-top:1rem solid rgba(150,178,200,0.14);border-right:1rem solid rgba(150,178,200,0.14);
  border-bottom:1rem solid rgba(150,178,200,0.14);border-left:1rem solid rgba(150,178,200,0.14);}
.bph-pick-row{display:flex;flex-direction:row;align-items:center;padding:8rem 10rem;cursor:pointer;}
.bph-pick-row:hover{background-color:rgba(255,255,255,0.08);}
.bph-pick-n{flex:1 1 auto;min-width:0;font-size:12.5rem;color:#F0FBFF;
  white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}
.bph-pick-m{flex:0 0 auto;font-size:11rem;color:#b6c6d6;margin-left:10rem;white-space:nowrap;}
.bph-pick-foot{display:flex;flex-direction:row;align-items:center;margin-top:10rem;}
.bph-pick-trunc{font-size:10.5rem;color:#b6c6d6;margin-right:10rem;white-space:nowrap;}

/* ---------- 0.8.0 需求 2：「重新选择区域」那一列 ---------- */
/* 0.9.0 需求 3：这颗「重新选择区域」以前被拉成整行宽 —— button 元素设了 display:flex 之后
   就成了块级 flex 容器，会吃掉整行。把外层做成 flex 列 + align-items:flex-start，
   按钮就只占自己那几个字的宽度（下拉列表仍然是绝对定位，位置不受影响）。 */
.bph-dpick{position:relative;margin-top:12rem;z-index:520;display:flex;flex-direction:column;align-items:flex-start;}
.bph-dpick-list{position:absolute;left:0;top:36rem;width:340rem;max-height:260rem;overflow-y:auto;
  border-radius:9rem;background-color:#17222f;
  border-top:1rem solid rgba(150,178,200,0.28);border-right:1rem solid rgba(150,178,200,0.28);
  border-bottom:1rem solid rgba(150,178,200,0.28);border-left:1rem solid rgba(150,178,200,0.28);
  box-shadow:0 12rem 30rem rgba(0,0,0,0.55);}
.bph-dpick-item{display:flex;flex-direction:row;align-items:center;padding:7rem 10rem;cursor:pointer;min-width:0;
  /* 这一行真的是 <button>：不给底色与边框就吃 UA 那套浅灰块，整列区名会变成一排气泡 */
  color:#F0FBFF;background-color:rgba(0,0,0,0);border-width:0;border-radius:0;}
.bph-dpick-item:hover{background-color:rgba(255,255,255,0.06);}
.bph-dpick-on{background-color:rgba(75,195,241,0.26);}
.bph-dpick-on .bph-dpick-n{color:#FFFFFF;font-weight:bold;}
.bph-dpick-n{flex:1 1 auto;min-width:0;font-size:12.5rem;color:#F0FBFF;
  white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}
.bph-dpick-a{flex:0 0 auto;font-size:11.5rem;color:#7ec8f2;margin-left:10rem;white-space:nowrap;}

/* ---------- 0.8.0 需求 9：二次确认那一层 ---------- */
.bph-modal{position:fixed;left:0;top:0;width:100%;height:100%;z-index:1300;pointer-events:auto;
  display:flex;flex-direction:row;align-items:center;justify-content:center;
  background-color:rgba(6,10,15,0.66);}
.bph-modal-card{width:520rem;border-radius:12rem;background-color:#17222f;padding:16rem 18rem;
  border-top:1rem solid rgba(150,178,200,0.30);border-right:1rem solid rgba(150,178,200,0.30);
  border-bottom:1rem solid rgba(150,178,200,0.30);border-left:1rem solid rgba(150,178,200,0.30);
  box-shadow:0 18rem 46rem rgba(0,0,0,0.66);display:flex;flex-direction:column;}
.bph-modal-title{font-size:17rem;font-weight:bold;color:#F0FBFF;line-height:1.35;}
.bph-modal-body{font-size:12.5rem;color:#c9d7e4;line-height:1.5;margin-top:8rem;}
.bph-modal-foot{display:flex;flex-direction:row;align-items:center;margin-top:16rem;}
.bph-btn-danger{color:#08222a;font-weight:bold;background-color:var(--negativeColor);border-color:rgba(255,255,255,0.22);}
.bph-btn-danger:hover{background-color:#f2705c;}
.bph-btn-ghost{color:#F0FBFF;background-color:rgba(255,255,255,0.06);}

/* ---------- 0.8.0 需求 11：详情页那一屏的套用状态 ---------- */
.bph-dapply-row{display:flex;flex-direction:row;align-items:center;font-size:12rem;color:#dbe6f0;margin-top:6rem;line-height:1.45;}
.bph-dapply-row svg{margin-right:5rem;}
.bph-dapply-bad{color:var(--negativeColor);}

/* 卡片与详情页共用的「待上架」小标（需求 5：草稿按过上传工坊之后要看得见） */
.bph-tag{display:flex;flex-direction:row;align-items:center;margin-left:auto;font-size:10.5rem;color:#ffeccb;
  padding:2rem 6rem;border-radius:5rem;white-space:nowrap;flex:0 0 auto;
  background-color:rgba(255,164,45,0.20);}
`;
