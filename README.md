# Blueprint Hub（蓝图工坊）· 都市天际线2 模组

把一块**市辖区级别的布局**（道路、地形、建筑、设施、功能区）导出成「蓝图」分享到工坊，也能把别人的蓝图套进自己的地图。

**工作原理（一句话版）**：蓝图不是存档、不是资产包，而是**配方** —— 上传时把区域内的实体裁成五节自定义二进制（terrain / nets / objects / zones / areas）加一份 `meta.json` 清单；套用时按中心点与相对高程在目标地图上**造出普通游戏实体**，之后那张地图归游戏自己管。

- 工坊数据面（公开只读）：<https://github.com/yuexian7/blueprinthub-workshop>（仓库本地副本已迁入本目录 `blueprinthub-workshop/`）。读侧冷启动三镜像**并发探一次取最快**（Pages / raw / jsDelivr），之后失败按序降级；内容寻址的 blob 在任何镜像都能自校验

## 这份文档怎么分层（先读这一节）

| 层 | 文件 | 写什么 | 什么时候变 |
|---|---|---|---|
| **现行层** | `README.md`（本文件，目标 ≤400 行；超了先压叙事段再压事实表） | 现在是怎么跑的、机器事实、门禁、版本状态与本轮修订、待办 | 每版收尾必更 |
| **冻结层** | `docs/history/版本史.md` | 每版「做了什么、作者原话、当时错在哪、为什么推翻」的叙事 | 只追加，从不改写 |
| **计划层** | 根目录 `开发计划-vX.Y.Z.md` | 只在**当前迭代**存在 | 发布当天 `git mv` 进 `docs/history/` 并冻结 |
| **考古层** | `docs/history/设计文档.md` 等 | 早期设计与机制分析 | 不动 |

三条判据，决定一段文字该不该留在本文件里：

1. **对下一次改代码还有约束力吗？** 有 → 留；只有「当年为什么那样做」的历史价值 → 版本史。
2. **机器事实表里被推翻的条目当场删**，并在版本史写明为什么推翻 —— 会误导下一个会话的旧断言，和 bug 同级。
3. **自足标准**：新会话只读本文件 + 源码就能继续开发，不需要读 `docs/history/`。

## 目录（一句话一格的版本；细节看文件头注释）
```
Bpc/          纯逻辑，一个游戏类型都不碰 ⇒ t3 直接编进去测：JSON / 分类与面积 / 排序搜索分页 / BPC1 编解码 /
              采集模型与元数据 / 2D 封面与 3D 面貌图渲染 / 蓝图信息与预取判据 / 上传请求体 / 登录态真值表
Workshop/     浏览与采集的宿主：目录三镜像、详情、采集、出草稿、套用计划、本机库、3D 图调度、写入服务、评论账本
Platform/     数据面客户端（复用 HttpClient / 12s 超时 / 三镜像探路 / 哈希复核）+ 本机目录口径 + 身份 + 账号态（只读）
              + 原生「打开文件」对话框（Vista IFileOpenDialog，跑在自建 STA 线程上）
Systems/UI/   Cohtml 桥：一条 GetState（C# 是唯一真值源）+ 一条 Cmd + 把按钮并进游戏那一排的包装
Systems/Apply/ 投喂器：逐帧把计划交给游戏自己的 Generate*/ApplyTool 管线（这段只能实机验）
UI/           React + webpack；样式唯一来源 UI/src/styles.ts；全部玩家文案在 Locale.cs
tools/        门禁与预览台：check-copy/css/classes/glyphs/worker-contract/worker-e2e · emit-css · dev-preview · verify-ui · shot
scripts/      ingest-draft（作者搬运）· publish（发布）· preflight-publish（发布前体检）· deploy-worker（REST 部署）
tests/t3/     离线回归壳：与 Bpc/ 共用同一份源码，不写桩；--draft 造草稿，--viz 出渲染样张，--pkg-body 造请求体
blueprinthub-workshop/  公共数据面仓库（独立 git）：schema · catalog builder · worker/（写服务源码 + 284 条自测）
docs/history/ 冻结层：版本史 · 设计文档 · 各版开发计划
releases/     每次发布的发布物快照（不可变）
research/     反编译与取证产物（不进 git、不编进产物）
```
## 安装 / 设置 / 构建 / 发布

### 玩家向
**安装**：① Paradox Mods 订阅（当前为 Private，测试者由作者加白）；或 ② 本地构建 —— `dotnet build -c Release` 后自动部署到 `%LOCALLOW%\Colossal Order\Cities Skylines II\Mods\BlueprintHub\`。

**设置项（游戏选项 → 模组）**

| 项 | 默认 | 说明 |
|---|---|---|
| 面板透明度 | 100% | 0~100%，1% 一档；调的是面板**背景**，卡片与文字不受影响（0.7.0 起默认 100%） |
| 打开 / 关闭蓝图工坊 | 未绑定 | 默认空，由玩家自己设；左上角那颗按钮常驻可用 |
| 关于 | — | 版本 / 作者 yuexian / Ko-fi / 论坛 / RAINBOW 官网 |

> 透明度滑条 0.2.0 那次「完全没生效」的根因写在 `Setting.cs`：框架把 FloatSlider 的 `min/max/step` **原样**交给界面，只有值乘 `scalarMultiplier`。现在与游戏自己的 `InterfaceSettings.interfaceTransparency` 逐字段一致。

**面板里的数据从哪来（0.3.0 起没有内置模板）**：面板只显示工坊里的真蓝图，空库就是空态（正常，不是坏了）。开发期想造一批假条目拍布局：

```bash
node tools/seed-dev-catalog.mjs --yes-dev-data   # 往 workshop 灌假蓝图 → 跑真 builder → 产物落本机 dev 覆盖目录
node tools/seed-dev-catalog.mjs --clean          # 删掉覆盖，回到真实三镜像
node tools/dev-preview.mjs                       # 不起游戏、不写任何仓库：预览台 ?demo=15
```

覆盖目录 = `%LOCALLOW%\...\ModsData\BlueprintHub\dev-catalog\`，只有本机有该目录时生效；生效时顶栏挂 `测试数据` 标签，日志里也播报一次 —— **报 bug 前先确认这个标签没亮**。

### 开发者向
**构建**

```bash
npm --prefix UI ci && npm --prefix UI run build   # 前端：UI/dist/BlueprintHub.mjs + BlueprintHub.css（改 UI/src 后要重跑）
dotnet build -c Release                           # 模组：0 警告 0 错误；后处理补三平台桩，并把 .mjs + .css + mod.json + images/ 一起部署
dotnet run --project tests/t3 -c Release          # 离线 T3 回归（零游戏 DLL、零网络；条数每次不同，看尾行）
```

**五道日常门禁**（改完最低门槛；其余闸门见《门禁表》）

```bash
node tools/check-copy.mjs     # 文案：12 份词条表键集一致 + 前端零硬编码 + PublishConfiguration.xml 可解析 + 三处版本号一致
node tools/check-css.mjs      # CSS：Cohtml 吃不下的写法一律拦下（R1~R7，见文件头）
node tools/check-classes.mjs  # 类名：styles.ts ↔ tsx ↔ css 三头一致
node tools/check-glyphs.mjs   # 字形：玩家可见文案逐字符查游戏 UI 那 17 份 ttf 的 cmap，查不到就是实机方块
node tools/verify-ui.mjs      # 交互后状态：156 条 DOM 断言（先起 dev-preview）
```

数据面（改契约时要跑）：`cd blueprinthub-workshop && npm ci && npm run check`。

**写入服务地址一键切换**（`*.workers.dev` 在部分网络里被 DNS 污染，解析到别的 IP、连接被拒）

```bash
node tools/use-api.mjs local     # 指向本机 tools/local-worker.mjs（http://127.0.0.1:8701）
node tools/use-api.mjs cloud     # 指向已部署的 Cloudflare Worker
node tools/use-api.mjs off       # 关掉写入通道（改名成 .off，不删你的配置）
node tools/use-api.mjs           # 只显示现在指向哪
```

**已部署状态（2026-10-21，走通了）**：Worker `blueprinthub-write` 在线、KV 命名空间 `blueprinthub`
（`95694eb8a9434e0baeb07e1b1a30a562`）已绑定，**入口是自有域名 `https://bp.deepsuck.icu`**：

| 项 | 值 |
|---|---|
| 域名 | `deepsuck.icu`（腾讯云注册，NS 改到 `meg` / `terin.ns.cloudflare.com`，Cloudflare 状态 active，Free 套餐） |
| 证书 | Let's Encrypt，自动签发（Universal SSL，免费），有效期至 2027-01-19 |
| 路由 | DNS `bp` AAAA `100::`（proxied）+ Worker 路由 `bp.deepsuck.icu/*` → `blueprinthub-write` |
| 端到端 | `POST /bp-publish` → `BP_OK`（5 分节 / 1 预览）；`/bp-meta` 与发出去的**逐字节相同**；`/bp-blob` 每个分节重算 sha256 前 16 位都对得上 |

**为什么不走 `*.workers.dev`**：那台机器上整个 `workers.dev` 域被 DNS 污染（四个公共 DNS 都返回
Facebook/Dropbox 的 IP 段，重启与关 VPN 都不恢复），而 **`*.pages.dev`、`blueprinthub` 自有域名都正常**
—— 所以换成自有域名，这条路是唯一可靠的。`workers.dev` 地址仍然在，只是本机用不了。

**两件容易混的事**：① `pages.dev` 上试过用 direct-upload 部署同一份 worker，**跑不起来**
（`uses_functions: false`，连最小 worker 也 500 —— direct-upload 不编译 Functions），已删掉那个项目；
② 模组的 User-Agent 是 `BlueprintHub/<版本>`，实测**能过** Cloudflare 的机器人拦截
（`Python-urllib` 会被 403，空 UA 反而 200 —— 所以别改成奇怪的 UA）。

**想连「写入服务」那条路一起验（不需要 Cloudflare）**

```bash
node tools/local-worker.mjs --port=8701          # 用的是**真的** worker/src/index.js，KV 落 %TEMP%
# 然后在 ModsData/BlueprintHub/write-config.json 写 {"worker":"http://127.0.0.1:8701"}，重开游戏即可试上传/下载
node tools/check-worker-http.mjs                 # 也可以只跑断言（自己起服务、自己收）
```

客户端那条「只接受 https」的硬规矩有一个**唯一豁免**：本机回环 http（明文不出网卡）。
`check-worker-contract` 的第 ⑤ 组钉住它只认 `127.0.0.1` / `localhost` 两个字面前缀、且不许写成 `Contains`。

**没有写入服务也能端到端验「上传 → 目录 → 下载」（作者本机那条搬运路，2026-10-21 实测过）**

```bash
# ① 造一张草稿（离线编码，不需要游戏）：夹具故意带两种社区类型
dotnet run --project tests/t3 -c Release -- --draft "$TEMP/bph-draft"
# ② 搬进本机那份工坊仓库，并重建 catalog（脚本自己跑 builder）
BLUEPRINTHUB_WORKSHOP=<仓库路径> node scripts/ingest-draft.mjs "<①打印的目录>"
# ③ 校验收口：schema / 索引页数 / 每类型页数
cd <仓库路径> && npm run check
# ④ 让面板读这批本地数据：灌 dev-catalog 覆盖目录
node tools/seed-dev-catalog.mjs --yes-dev-data
```

实测结论（0.13.4）：`meta.categories = ["transit","park"]` **两个都进了索引项**，
`catalog/index.json` 里 park 与 transit **各记 1 页**，`npm run check` 全绿 ——
这条链路不依赖 Worker、不依赖网络，也不写 git。**注意 ④ 之后顶栏会挂「测试数据」标签，报 bug 前先确认它没亮。**

**发布时的一个硬坑（2026-10-21 实录）**：`ModPublisher` 的第一步会把内容从 `releases/<版本>/` **跨卷 Move** 到临时目录。
Git Bash 里 `TEMP` 默认是 `C:\…\Temp`，而本仓库在 `D:` —— 于是第一刀就死在
`[ModsDownloader.StartModDownload][Move] [DiskFailure] IOERR_101 … Move will not work across volumes`，
紧接着一条更有误导性的 `Could not publish new mod version: Game is not found`（**不是**游戏没装，游戏就在 `F:`）。
修法：把 `TEMP`/`TMP` 指到同一个盘再发：

```bash
TEMP="D:\…\BlueprintHub\.tmp" TMP="D:\…\BlueprintHub\.tmp" node scripts/publish.mjs --new-version
```

**发布前先体检**（`publish.mjs` 已经自动调用它，退出码非 0 就不发布、且停在联网之前）：

```bash
node scripts/preflight-publish.mjs --expect-private --allow-released  # 8 项；刚发完就跑要带 --allow-released
```

它拦的是几条「不报错但很贵」的手滑：`<ModId>` 丢了 = 重复上架（不可逆）；版本号没抬 = 线上两个同号版本；
素材文件不存在 = 发布器**静默**换成官方占位图。

**发布（只有作者本人执行）**

> **作者 2026-10-21 定规：不要每个小版本都发布 —— 需求全部完成再发一次。**
> 0.13.0~0.13.15 是「每修一条就发一版」，节奏过快（15 个版本号里大部分只改一句话）。
> 之后的规矩：**本地构建 + 门禁全绿 + 部署到本机 Mods 目录**就算一次可验收的进展；
> 抬版本号与上线攒到「这一批需求做完」时一次做。线上当前是 **0.13.16**（Private，2026-12-07 推送）。
- **红线：`Properties/PublishConfiguration.xml` 的 `<ModId Value="162361">` 绝不能丢** —— 丢了发布器会当首发重新 `Publish`，线上造出重复条目。之后一律走 `node scripts/publish.mjs --new-version`（publish.mjs 有硬闸：ModId 非空时拒绝再 Publish）。
- **流程一句话**：发布前先 `node scripts/pull-live.mjs` 把线上数据拉下来核对、同步到本地（**不直接动线上数据**），有出入以线上为准写回 xml —— 发布文案的真值就是它的 `ChangeLog` —— 然后再推新版。
- 访问控制照旧：Private，匿名打 `api.paradox-interactive.com/mods?modId=162361` 回 **403 "User does not have access to this mod"**（= 条目在、且是 Private），测试者由作者加白。**注意这条 403 带 SessionToken 也一样**（2026-10-20 实测：`mods?modId=` 与两个 `mods/search` 三个接口都不吃 `{"session":…,"type":"Session"}` 这套认证，只有 `mods/versions?modId=` 是匿名 200）⇒ **线上描述类字段有没有被网页端手改过，脚本判不了**，只能作者自己开模组页对一眼；而发布是无条件覆盖元数据的。
- git：本地 `main` 已含 0.8.0 / 0.9.0 / 0.10.0 全部成果；按作者规矩**不推 GitHub**，公开/更新由作者本人处理。

## 机器事实表（细节别靠记忆）

| 结论 | 证据 |
|---|---|
| `UISystemBase.AddUpdateBinding` 存在，`OnUpdate` 主线程逐个 `Update()`；`GetterValueBinding.Update()` 只在视图 active 时调 getter，值不变不推 JS；`CallBinding` 走 `view.BindCall`，`TriggerBinding` 走 `RegisterForEvent` | `ilspycmd Game.dll -t Game.UI.UISystemBase`、`research/UIBinding/Colossal.UI.Binding.decompiled.cs:2291/639/1997` |
| `AddHostLocation(host, path, shouldWatch=true, priority=0)`；前端可用槽位运行时是 **8** 个（含 `GameBottomLeft`，官方模板 `modding.d.ts` 少写一个）；`append(target, comp, index?)` 支持索引 | `ilspycmd Colossal.UI.dll -t Colossal.UI.UISystem:259` + 游戏 UI bundle 里 `ModdingHook` 注册表逐个数 |
| `GameTopLeft` 的容器 = `.info-menu-layout_E8i{position:absolute;top:10rem;left:10rem;display:flex}` + `>*{margin:0 6rem 6rem 0}`：这一排自动排，模组不该自己算 left | `Cities2_Data/Content/Game/UI/index.css`（偏移 ≈380441） |
| 官方 `Button` 合法 variant 含 **floating** → theme `{button:"button_ke4",icon:"icon_be5"}`；有 `src` 时自己渲染 `<img class=icon onError=缺图占位>`，`tinted` 才走 mask | `index.js` 映射表 @713141 + @634027 |
| Cohtml 2.2.1.3：**shorthand 里不能用 `var()`**（每次开机被打警告并整条丢弃）；**`var()` 的逗号兜底解析不了**；不认 `object-fit` / `outline` / `word-wrap` / `text-rendering` / `:focus-within` / `:first-of-type`；mask 只吃能加载的资源 URL（官方 data URI 0 次） | 官方 index.css 全文统计 + 本机 `Logs/UI.log` 实机警告 |
| 官方 token 里**没有** `--normalBorderColor`（0.3.0 用了它 → 边框一条都不生效）；有 `--stroke1/2`、`--gap2`、`--selectedColor:#1e83aa`、`--accentColorNormal` 三套主题值 | 同一份 index.css 逐条 grep |
| **界面字体回退链由游戏 index.css 定死**（zh-HANS 那条）：`Overpass,"Noto Sans","Noto Sans KR",…JP,SC,TC,Thai,Hebrew,Arabic,Bengali,Devanagari`，逐字符回退 ⇒ 一个字符只要链上**任一份** ttf 有 cmap 就能画。实测：`→ · ≈ ㎡ ℃ ① …` 都有 cmap，**`▾ ▴ ✔ ✕ ✖` 一份都没有 = 方块** | `Content/Game/UI/index.css` 的 `--fontFamily` + `tools/check-glyphs.mjs` 解析 17 份 ttf 的 cmap 表 |
| **SVG 里的文字是另一套**：面貌图与封面都作为 `<img>` 的 SVG 被栅格化，`font-family="sans-serif"` 这种泛称在零售版落到哪份字体**没有凭据** ⇒ 现在两张图里**一个玩家字符都不画**（t3 逐字符断言整张 SVG 是 ASCII） | `Bpc/CoverSvg.cs` 的 Build 注释 + t3「封面 SVG 逐字符 ASCII」 |
| 面板 1520rem 宽是**算出来再实测过**的：主区 = 面板 − 左栏 197 − main 内边距 28 − 面板描边 2 = 1293，`.bph-scroll` 的**经典滚动条要啃掉 15rem**（纸面算法最容易漏的一项），加回 `.bph-grid` 的负 margin 10 → grid 1288 ≥ 4×319 | `UI/src/styles.ts` 注释 + `verify-ui` 的 `geom:.bph-grid` 断言（实测 perRow=4 / width=1288） |
| 游戏 Managed 目录里**有** `System.Windows.Forms.dll` ⇒ 原生「打开文件」对话框可用（`OpenFileDialog`，`Multiselect` + 过滤器 + `RestoreDirectory`）。**零售版里弹不弹得出来 = 未验证**，失败兜底是一句 toast，表单其余部分不受影响 | `F:\...\Cities2_Data\Managed\System.Windows.Forms.dll` 列目录实测；实机凭据待批次 D |
| `Colossal.UI.Binding` 里也有 `JsonWriter`（与自写的那个撞名）；游戏 Managed 里**没有** `Colossal.Json.dll`，只有 `Newtonsoft.Json.dll` | 编译期 CS0104 实录 + 列目录 |
| 官方术语：District=市辖区、Zone=功能区、Prop=设施、Industrial=工业、Map Tile=区块、Sort by=排序方式、UI Transparency=UI透明度 | 官方语言包导出（`ToolModeMemory/research/locale/`） |
| 往市辖区面板塞条目 = 继承 `Game.UI.InGame.InfoSectionBase` + `SelectedInfoUISystem.AddBottomSection`，**不需要 Harmony**；`Write()` 用 `GetType().FullName` 当键 ⇒ 前端必须用同一个全名注册；`visible` 基类默认 false 且 `PerformUpdate` 的 `Visible()` 第一个条件就是它 ⇒ **只能在 `OnUpdate` 里置真**（写在 OnProcess 是自锁） | `research/dumps/Game_UI_InGame_InfoSectionBase.cs:123-140`、`Game.UI.InGame.LevelSection`（ilspycmd:135）、0.7.0 实机 |
| v0.13.0 新增两条：`ToolRaycastSystem.CameraRayPlaneIntersect` 是 public static（预览落点用它，与官方工具同口径）；`ObjectToolSystem.UpdateDefinitions` **第一句就是 DestroyDefinitions**（游戏自己也是每帧销毁+重建定义来实现跟随） | `research/dumps-apply/fullasm/Game.Tools/ToolRaycastSystem.cs:80`、`ObjectToolSystem.cs` |
| `1u = 8m × 8m = 64 ㎡`；`1 地图区块 = 623.3043478m` 见方 = `≈6070.44u`（不是整数，界面一律写「≈」） | `ZoneUtils.CELL_SIZE/CELL_AREA`、`Game.Areas.MapTileSystem.LEGACY_CELL_SIZE` |
| 地形高度图是 `4096²` 采样铺满 `14336m` ⇒ 一个采样点 ≈ `3.5m`，**不等于 1u**；读法 `TerrainSystem.GetHeightData(true)` + `TerrainUtils.SampleHeight` | `research/dumps/` |
| 采集没有 manager：区界 = `DynamicBuffer<Game.Areas.Node>`，四类四叉树 = `Game.{Net,Objects,Zones,Areas}.SearchSystem.Get*SearchTree()`，迭代器必须同时实现 `INativeQuadTreeIterator` 与 `IUnsafeQuadTreeIterator` | `research/dumps/`、ZoneSnapper `WorldSampler.cs` |
| 玩家的 SteamID64 **拿不到**：PSI 只暴露 `Social.DisplayName`。所以 `authorId = sha256(userSpecificPath / 设备号)` 前 16 位，`bpId = b<GUID>-<authorId>` | `research/PdxSdkPlatform.cs`、`Bpc/BlueprintId.cs` |
| 平台登录态：`isUserSignedIn => m_PrincipalUserBackend?.isUserSignedIn ?? false`，而登录完成与 backend 交接有先后 ⇒ 0.5.0 用 `userName` 兜底；但**登出后 `userName` 往往仍有值** ⇒ 兜底只能覆盖「本会话还没见过平台报 true」那段窗口（判据在 `Bpc/LoginGate.cs`，16 格真值表由 t3 钉死） | `research/PdxSdkPlatform.cs`、0.8.0 需求 9 的实机现场、t3 `[LoginGate]` |
| `Game.Simulation.WaterSystem` **有**只读的水面数据入口 —— **v0.12.0 更正**：`GetDepths(out JobHandle)` 返回 `m_depthsReader.WaterSurfaceCPUArray`，即 **CPU 侧** `NativeArray<SurfaceWater>`，而 `SurfaceWater` 的第一个字段就是 `float m_Depth`；另有 `GetSurfaceData(out deps)` 给同一份数据的 resolution/scale/offset。0.10.0~0.11.0 那三版写的「只有材质参数、只能按地形推断」**是错的**（照那个结论曾经整层不画水）。数组可能还没建好（刚读档那一帧），调用方必须判 IsCreated/Length 并允许失败；**只读，绝不写** | `research/dumps-apply/fullasm/Game.Simulation/WaterSystem.cs:758` + `SurfaceWater.cs`（m_Depth）+ `WaterSurfaceData.cs` |
| 道路的**真实宽度**在 prefab 上：`Game.Prefabs.NetGeometryData.m_DefaultWidth` / `m_ElevatedWidth`，`Game.Net.GeometryFlags.RaisedIsElevated = 0x20` 表示可高架；桥的**真实高度**来自贝塞尔的 y 与节点 `Game.Net.Elevation.m_Elevation.x`。**不要按「线段长度」猜主次干道**（那会把短的主干道画得比长小巷还细） | `ilspycmd -t Game.Prefabs.NetGeometryData Game.dll` + `-t Game.Net.GeometryFlags` |
| 游戏目录里的 `System.Windows.Forms.dll` 是 **Unity/Mono 版**，它的 `OpenFileDialog` 只调 `comdlg32!GetOpenFileNameW`（**老式**对话框），**不认** `AutoUpgradeEnabled`（微软桌面版才有的开关）⇒ 要「此电脑/地址栏/搜索框」那套资源管理器对话框必须自己走 COM 的 `IFileDialog` | 作者实机看到老式小窗口 + 0.12.0 COM 探针（GetOptions/SetOptions/SetFileTypes/SetFolder/GetFolder 全 S_OK，多选位生效，SetFolder 往返落在截图目录） |
| 本模组**零 WebGL / 零 `<canvas>` / 零 `Texture2D`**，且 `UnityEngine.ImageConversionModule` 未被引用 ⇒ 图只能出 SVG | `BlueprintHub.csproj` 引用清单 |
| 存档写入**只经游戏自己的建造管线**（0.8.0 起）；模组自己的组件只有 `BlueprintHubDefinition`（定义实体的标记，`SweepDefinitions` 负责收干净） | `Systems/Apply/BlueprintHubApplySystem.cs:25-28,801,996` |
| `pull-live.mjs` 的**详情 / search** 三个读接口不吃 Session 认证（一律 403，ModPublisher 走另一条认证路径）；「没查到」≠「线上没有」。0.10.0 发布后实测补一条：**`mods/versions?modId=` 是匿名 200 的** —— 它才是「新版落地没有」的凭据，脚本现在先打它、读到就退 0；仍然判不了的是「线上文案有没有被网页端手改过」 | 2026-10-13 发布实录（线上回 `0.7.0 → 0.10.0`）+ `scripts/pull-live.mjs` |
| `PublishConfiguration.xml` 属性值里不许有裸 `<` / 裸 `&`、根元素必须配平（ModPublisher 只丢一句 `Binder.ParseConfig`，正则取值看不出来） | `tools/check-copy.mjs` [7] |
| **平台的 `changelogEntry` 有 5000 字上限**（0.10.0 首发就被打回：`Must be a string between 1 and 5000 length`）⇒ 线上更新日志**只写当前版本**，历史条目留在 `docs/history/版本史.md`；另外 `publish.mjs` 会核对 `.mjs` 横幅里的 Version，**改完 `UI/mod.json` 必须重跑 webpack** 再发布 | 2026-10-13 发布实录（`scripts/publish.mjs` 的警告行与 API 回文） |
| `tools/dev-preview.mjs` 靠 `indexOf("\n        }")` 定位 `Locale.cs` 里那 12 张表 ⇒ **恢复/改动词条表时花括号那两行必须带 8 空格缩进**，否则十二种语言全变成最后一张（俄语）的内容 | 0.9.0 实录 |
| 桥接口形状已冻结（`GetState` + `Cmd` 两条绑定），后续只在 JSON 里加字段、在 `OnCmd` 里加分支，不加新绑定 | 0.1.0 起的架构决定 |

## 门禁表（没有游戏也要能测）

| 闸门 | 命令 | 钉住什么 |
|---|---|---|
| 读侧算术与判据 | `dotnet run --project tests/t3 -c Release` | 解析 / 排序 / 分页 / 量化 / 桥层键名 / 地形晕渲 / BPC1 编解码（含**颜色变体号的格式三态**）/ 套用计划 / **评论排布（三级排序、回复升顶层、楼中楼封顶、清洗与计数）** / **登录态真值表** / **实拍调度** / **选图白名单与封顶**；同一份 `Bpc/*.cs` 两边编，不写桩。条数不写死在文档里（会漂） |
| 端到端投递 | `dotnet run --project tests/t3 -c Release -- --draft <目录>` → `BLUEPRINTHUB_WORKSHOP=<仓库副本> BPH_STATE=<state 副本> node scripts/ingest-draft.mjs <该目录>`（只发署名：加 `--profile-only`） | 用**真的**编码链造一张草稿，再走 ingest + 工坊 builder：格式一改这条就会红。署名档脏了必须「跳过且不消费」（`--profile-only` 下退出码 1） |
| **桥层 JSON 结构** | `node tools/check-bridge-json.mjs` | **5 项**：每个 `WriteXxx(JsonWriter)` 里 `BeginObj/BeginArr` 与 `End()` 必须配对、方法结束时栈为空、`Begin` 不许跨 `try` 边界。**不编译不运行，纯静态数括号** —— 补的是「桥层从来不在离线范围里」那个洞（2026-10-21 少一个 `End()` 让整条状态坏掉，界面表现为"无法连接工坊 + 登录按钮消失"） |
| 文案 | `node tools/check-copy.mjs` | **12 种官方语言全部 254 条、缺口 0**（0.13.8 补齐）；多出来的键 = 打字错误（拦）、没有裸 slug、没有硬编码句子、占位符白名单、CAT_/DESC_/SORT_ 与 id 表对得上、三处版本号一致、每条 toast 有词条且不带占位符、`worker/README.md` 那 16 条服务端回包 slug 双向对账 |
| 译文缺口 | `node tools/i18n-gap.mjs [--lang=de-DE] [--tsv]` | 按语言列出「哪个键还没翻、英文原文是什么」—— 补翻译是机械活，但**得先知道缺哪几条**；补完再用上面那道门禁兜 |
| 字形 | `node tools/check-glyphs.mjs` | 玩家可见文案的**每一个非 ASCII 字符**都在游戏 UI 那 17 份 ttf 的 cmap 里 —— 查不到就是实机方块（需求 9）。`--probe=→▾✓` 可以手查单个字符 |
| CSS | `node tools/check-css.mjs` | Cohtml 吃不下的一切写法（shorthand 里的 `var()`、逗号兜底、data URI、未支持属性、token 白名单） |
| 类名对账 | `node tools/check-classes.mjs` | `styles.ts` 里定义的每个 `.bph-*` 都被某个 `.tsx` 用到、每个用到的类都在 CSS 里有定义 |
| 交互后状态 | `node tools/dev-preview.mjs &` 然后 `node tools/verify-ui.mjs` | **156** 条 DOM 断言：区面板那一排四种态、下拉互斥与点外面收起、四档面积、**资源管理器多选（含 7 张封顶与失败兜底）**、套用五态、个人页、昵称链、**切语言时玩家数据原样不动**、关面板再开不丢表单、**同一块地重开不重拍 / 换区才重拍**、**名称跟随区且改过就不再跟**、**一排正好 4 张（几何实测 `geom:`）**、**详情页整页不滚（`fit:` 量 scrollHeight−clientHeight）**、三池删除与二次确认、点赞四态、评论区（渲染 / 回复 / 自删 / 软删骨架 / 在读 vs 空）、**传成功留在这一屏 + 「再传一张」出现与收回** |
| **真 HTTP 端到端** | `node tools/check-worker-http.mjs` | **15 条**：把**真的** worker 源码套在 Node 的 http 服务器上（`tools/local-worker.mjs`，KV 用磁盘目录），用**真的 HTTP 请求**跑一遍发布/读回/越权/404/400/下架/幂等重投/列表字段/下载哈希复核。与上一条的分工：上一条验「拼的 JSON 服务端收不收」，这一条额外验**传输层**（路由、状态码、头、UTF-8、base64）。**不需要 Cloudflare 账号** |
| **端到端契约** | `node tools/check-worker-e2e.mjs` | **12 条**：用真的采集模型 → BPC1 编码 → meta → `Bpc/PackageBody.Build` 造一份**真的** `/bp-publish` 请求体，喂进**真的** Worker fetch handler：收下(`BP_OK`) → meta 与每个分节**逐字节**读得回 → 清单行形状对 → 越权被拒 → 空分节 400 → 下架之后包真的没了。**不需要 Cloudflare 账号**：这一条把「C# 拼的 JSON」与「JS 的校验」之间那条 HTTP 缝补上了 |
| **协议契约** | `node tools/check-worker-contract.mjs` | 客户端与服务端**各写一份**的字段名/端点/体积帽/回包 slug 对账（**25 项**）：端点两边都有、蓝图包请求体的必填与内层键一致、`MAX_PACKAGE_BYTES`=16MB 与 `MAX_PREVIEW_BYTES`=3MB 两边同值、客户端按 slug 分支处理的每一条服务端真的会发。两边改一边**谁都不报错**，只有传上去读不回来 —— 所以压回静态门禁 |
| 发布前体检 | `node scripts/preflight-publish.mjs --expect-private` | **8 项**：ModId 没丢（丢了=重复上架，不可逆）、版本号 > 最新快照、ChangeLog 只含当前版本且 ≤5000 字、封面/截图文件存在且 ≤2.1MB、XML 可解析、AccessLevel。**已接进 `publish.mjs` 的联网之前**：不过就不发 |
| 实拍 | `node tools/shot.mjs` | 68 屏状态出图（`?act=` 驱动页面自己点）—— 布局这一类问题 DOM 断言看不出来，只能看图像；假蓝图由 `tools/seed-dev-catalog.mjs --yes-dev-data` 喂进**真的**工坊 builder，杜绝「开发机能跑、线上不能跑」 |

这套全绿只说明**前端、桥层、判据与数据面自洽**。机器测不到的部分仍是四处，报 bug 时请对着这四条描述现场：
① ECS 采集（区界环、路段、道具、prefab 真实尺寸）；② `InfoSectionBase` 注入与游戏的 `ActionsSection` 包装（**游戏版本一换这里就先碎**）；
③ Cohtml 的字体与 rem 基准（预览台是浏览器，不是 Cohtml）；④ **套用的落库与 Windows 原生文件对话框** —— 前者要看 `ApplyTool` 是否真的接受这些定义（界面上计划/完成/跳过三个数就是为这一步准备的）；后者用 `System.Windows.Forms.OpenFileDialog` 在主线程弹出，它在零售版里画不画得出来只有实机能回答 —— 点不开就是一句 `SHOT_FAIL`，表单其余部分不受影响，日志里会有 `文件对话框:` 那一行。

## 版本状态与本轮修订

**0.13.16 已于 2026-12-07 推送线上（Private，ModId 162361）**：按作者「这批需求做完再发」的定规很久没有发版，这一轮他一并说了「直接上传」，于是本地门禁全绿后直接 PublishNewVersion。回读凭据：mods/versions 出现 0.13.16(2026-12-07)，AccessLevel 未动仍是 Private；同一轮把 GitHub 也推了（git push origin main + git push origin v0.13.16）。本地 Mods 目录与本版一致。

**本轮（0.13.16）：适配游戏 1.7.0f1**（本机实测：`Cities2_Data/globalgamemanagers` 里是 `1.7.0f1`，Unity `2022.3.71f1`）。
1.7 给 `Game.Tools.ObjectDefinition` 末尾加了一个 `byte m_ColorVariationNumber`，而
`GenerateObjectsSystem.TryGetMeshColorVariation` 只在它 `!= 0` 时才给实体加 `Game.Rendering.MeshColorVariation`
组件 —— 之前回放时这个字段恒为 0，于是**1.7 的颜色变体既存不进蓝图、也还原不了**（每栋楼都回到默认配色）。
现在：采集侧从实体的 `MeshColorVariation.m_Number` 读（ECS 侧，`Workshop/DistrictCapture.cs`），
写进物体记录的预留字节（偏移 26，记录长度仍是 32）；回放侧写回 `ObjectDefinition.m_ColorVariationNumber`。
0 与「没有该组件」在游戏里是同一件事，所以旧蓝图（那个字节恒为 0）照旧能套、按默认变体还原；
新蓝图被旧版模组读也不会报错，只是把它当默认变体。发布元数据相应改成 `<GameVersion Value="1.7.*" />`。

线上序列（每条的根因、证据与断言都冻结在 `docs/history/版本史.md`）：
0.13.0 主体 8 条 → 0.13.1 预览落点跟手 + 底部提示条 + 蓝图包端点 → 0.13.2 凹形区界渲染修复
→ 0.13.3「放进你的城市」真贴底 → 0.13.4 数据包大小挪到面积右边 → 0.13.5 上传后首页看得到刚传的
→ 0.13.6/7 翻页即预取（含地形预览）→ 0.13.8 12 种语言补齐（254×12，缺口 0）
→ 0.13.9 两页同一个字段同词 → 0.13.10 资产清单两页同源（200 上限 + 同一句截断说明）
→ 0.13.11 预览台补上多选筛选（先前是假绿）→ 0.13.12 本机库版本号进缓存判据
→ 0.13.13 跟随游戏内语言切换 → 0.13.14 自己的草稿不再显示「匿名玩家」
→ 0.13.15 下载失败终于会说话（状态有人写、没人读）→ **0.13.16（2026-12-07 上线，Private）适配游戏 1.7.0f1 的颜色变体**。

**这一轮反复在修的是同一类缺陷**：某个状态有两处读者，只有一处在变的时候被通知。
已抓到的七种形态 —— 两页各写一遍数字（0.13.9/10）、测试台与产品语义不同步（0.13.11）、
缓存判据漏一格（0.13.12）、只在启动时读一次（0.13.13）、一条正确的全局规则被套到不该套的对象上（0.13.14）、
**状态有人写、根本没人读**（0.13.15：下载失败一点反馈都没有）。
两句通用问法：改全局规则前先问「这条规则的例外是谁」；写状态前先问「谁读它、什么时候读」。

**本轮定死的几条口径（下一个人别改回去）**

| 口径 | 为什么 |
|---|---|
| **签出意图优先于平台读数**（`LoginGate` 里判在 `platformSignedIn` 之前） | `SignOut()` 是异步的，返回后几次轮询仍读到 true；旧顺序里「平台说登录=登录」先命中，把玩家刚点的退出顶掉 |
| 签出标记**写盘**（`state/login-state.json`），只有平台亲口报 true **且**玩家已重新点登录才清 | 只放内存的话重启一次就复活（平台退出后 `userName` 常留残值） |
| **未登录就没有身份**：`AuthorName()` 不生成、`account.author/authorId` 发空串、「我发布的」为空 | 上一版删掉 `author.json` 之后，下一次 `Build()` 立刻又造一个写回去 |
| 社区类型是**一组**（空集合 = 全部），多选筛选 = **并集** | 「全部 + 某个具体类」这种自相矛盾的状态在类型上就不该存在；左栏是筛选器不是交集 |
| 「蓝图信息」的行序/单位/取整**只有一处**（`Bpc/BlueprintInfo.cs`），上传页与详情页共用 | 作者要求两页对上；两处各算一遍必然分叉 |
| 数据包大小用 `BpcCodec.Measure`（定长记录算术），**不真的编码** | 它跑在「进上传页那一帧」；t3 钉住「算的 == 编的」 |
| 颜色变体号复用物体记录里**一直写 0 的预留字节**（偏移 26），不加长记录、不加新表 | 加长记录会让旧版的 stride 与 `Measure` 算术同时失真；预留字节就是为这种事留的（`BpcCodec.EncodeObjects`）。旧版从不读这个偏移 ⇒ 两个方向都兼容 |
| 地形边界 = **Sutherland–Hodgman 裁到区多边形**；水深采样**双线性**；水面**不透明** | 只画整格 ⇒ 8m 台阶（作者说的锯齿）；取最近格 ⇒ 河岸马赛克；半透明相邻格 ⇒ 网格 |
| 读侧 Worker 兜底只在**三条镜像都失败之后**发生，且只认 `blob/<sha16>.bin` 与 `blueprints/<a>/<id>/meta.json` 两种路径 | 公共仓库仍是一等来源；不让 Worker 假装成镜像会把「数据在哪」这条边界糊掉 |
| 蓝图包上限三处同值：客户端打包前 16 MB / Worker 解码后 16 MB / 单节 6 MB | 两边不一致的表现是「本地以为行、服务端 413」，玩家白等 |
| **一个 UI 槽位只挂一个组件** | `append` 是覆盖语义；需要并列的东西画在同一个根里（预览提示条就是这么做的） |

**验证台账**

- **已验证（离线，本轮全绿）**：t3 **526** / verify-ui **162** / check-copy / check-css / check-classes / check-glyphs；
  `dotnet build -c Release` 0 错误 0 警告；部署包 0.13.1 字面量在、0.13.0 不在；线上版本清单已见 0.13.1。
- **已验证（Worker 侧，离线）**：`node worker/test.mjs` **284 条**全绿，含蓝图包 30 条（发布/清单/meta/分节/鉴权/路径穿越/体积帽/下架真删包）。
- **已验证（渲染器，离线出样张）**：`t3 -- --viz <目录>` 六张；`ClipToRing` 有独立断言。
- **未验证（要实机）**：① 上传页新版面在 Cohtml 里的排版；② 截图左右移那两颗箭头；③ 对话框默认目录；
  ④ 详情页「立刻铺满」的观感；⑤ 退出登录后用户ID真的消失（含重启一次）；⑥ 3D 图真实数据观感；
  ⑦ 预览落点跟手的手感；⑧ 底部提示条的位置与不吃点击；⑨ 蓝图包上传/下载的端到端（要先部署 Worker）。
- **已知限制**：地形高度与区界不套用；矢量图用平面多边形近似建筑；**预览不是逐帧跟随**（见待办 2）；
  一格之内被凹口劈成两块的极端情形只保留裁剪后的那一块（不拆成两个多边形）。

**待办（按价值排序）**

1. **实机验收**（作者本人，按《CS2 Mod Dev》§9 六步）。
2. ~~需求 8 的另一半：逐帧跟随~~ —— **作者 2026-10-21 定案：不做，以「点哪落哪」为验收边界**。
   现在的行为（预览落在鼠标所指的地面点 + 底部提示条 + 右键返回）就是这一条的最终形态。
   机制研究（游戏自己的工具也是「每帧销毁+重建定义」）记在 `docs/history/开发计划-v0.13.0.md` 第 9 节，留着备将来。
   **旧的待办原文（已作废）**：
   逐帧跟随要每帧重投喂定义（或自写预览），必须先量帧时间；预算与降级方案写在
   `docs/history/开发计划-v0.13.0.md` 第 9 节（超过 `PREVIEW_MAX_STEPS` 就退回一次性预览）。
3. **需求 10 的部署**：作者给 Cloudflare Account ID + 带 Workers KV 权限的 API Token 后
   `wrangler deploy` + 建 KV 命名空间 + 把地址写进本机 `write-config.json`（不入库）。
4. 重建线上目录（多选类型要靠它）；补 9 种语言的新词条。

## 上传这条链怎么跑
游戏里点「上传蓝图」到「工坊里能看到」一共四步，**跨两台机器、一个公共仓库**，中间没有任何凭据：

1. **采集**（`Workshop/DistrictCapture.cs`）：选中市辖区 → 读边界环、四类四叉树、地形相对高差、资产表（含 prefab 的真实尺寸）；每类都有条数上限（`CaptureModel.MAX_*`），超了直接失败并把「哪一类、多少、上限多少」交给词条 `DUPLOAD_TOO_BIG`（上限是**条目数**，不是面积）。
2. **打包**（`Bpc/BpcCodec.cs` + `MetaWriter.cs` + `CoverSvg.cs` / `VizSvg.cs`）：五节各自编码成 `BPC1` 定长记录块，按 sha256 前 16 位内容寻址；`meta.json` 只写 schema 要求的字段。
3. **落草稿**（`Workshop/UploadService.cs`）：写到 `ModsData/BlueprintHub/drafts/<bpId>/`，**到此为止** —— 模组不持有任何能写公共仓库的凭据（这是有意的：客户端里塞可写 token = 谁的仓库都能推）。
4. **投递**（`scripts/ingest-draft.mjs`）：作者本机把草稿搬进工坊仓库（验 bpId/authorId 形状、逐节复算哈希、拒绝草稿目录里的陌生文件、同 ID 不同内容硬失败），顺带把待发布的署名发成 `profiles/<authorId>.json`，再跑工坊的 `tools/build-catalog.mjs` 重建索引，最后由人 `git push`。

**第 4 步有两条路**（v0.13.0 需求 10）：`write-config.json` 里配了写入服务就走
`POST /bp-publish` 直接进 KV（`Bpc/PackageBody` 拼请求体，客户端一上线就从 `/bp-list` 读回自己那些，
并进首页同一份目录）；没配就照旧走作者本机的 `ingest-draft.mjs`。**客户端始终没有仓库写凭据。**

封面与截图：第一选择是玩家从**Windows 资源管理器**挑的照片（多选、≤7 张、白名单 png/jpg/jpeg）；没挑就用 3D 面貌图那张 SVG（同一个文件、一个字节都不转）；两者都没有才退回模组自绘的 `cover.svg`。

## 署名（昵称）这条写路径
署名是**本机**的（`state/author.json`），第一次用时随机分配，玩家可改；**不是** Paradox 账号名 ——
官方只有 async 的 `Profile.Get()`，而把账号名写进公开仓库里每张 meta.json 与「玩家账号不对外展示」相冲。
只收英文（4~48 位、字母起头）：头像就是这个名字的首字母，非拉丁文字取不出那个字母。
改完同时落一份 `state/nickname-pending.json`（待发布档），由 `scripts/ingest-draft.mjs` 发布成
`profiles/<作者键>.json` —— 那是「作者显示名的唯一真值」，改一次名，这个作者所有蓝图同时改名。
**未登录时不生成、不落盘**（v0.13.0 需求 2，理由见版本史）。

## 点赞、评论与那一个套用数（写路径靠 Worker，本机账仍是本机账）
**点赞与评论写的是 Worker，不是工坊仓库**：客户端没有能写公共仓库的凭据（0.3.x 定死的纪律），所以 0.11.0 在旁边另开了一条写路径。
每张蓝图存**全部点赞者的 id 列表**（不是存一个数），于是「每人只能点一次」在服务端成立；客户端**从不本地 +1**，点下去数字不动，等 Worker 那份答案回来再改。
没部署 Worker（`writeOn=false`）时点赞与评论整块不出现 —— 刻意不摆假数。

**v0.13.0 需求 4 新增「我评论的」**：那一栏是本机账本（`state/my-comments.json`），**只在服务端收下评论之后**才记一行，
删掉自己的评论就摘掉那一行。它只是**入口导航**：点进去仍然向 Worker 拉那张的真值，所以「我评论过」这件事不会因为账本没同步而说谎。
退出登录把它一起清掉（评论是账号侧的东西，与署名同一条口径）。

**套用数（下载）与上面无关，仍是两笔账相加**：工坊 `stats/<作者键>/<bpId>.json` 的 `downloads`（跨玩家，只有作者搬运时写）
＋ 本机 `ApplyLedger`（`state/applies.json`，每真的套一次 +1，永不出机器）。热度排序只用 downloads 这一个来源。

## 套用这条链怎么跑（0.8.0 需求 11）
三层分工：`ApplyService` 解包 + 重锚出**计划表**（后台线程，不碰世界）；`Systems/Apply/BlueprintHubApplySystem`
在 `PreTool` 阶段逐帧投喂 ≤600 条**定义实体**，由游戏自己的 `Generate*System` 生成预览；
队列见底后调一次 `Update(ApplyTool)` 让游戏把预览**就地**变成真实体 —— 路口合并、车道、维护费、存档序列化全归游戏。
钱在事后补回（否则一张满区蓝图能扣掉玩家几百万）。撤销 = 删掉这一轮 `Created` 的那批实体。
地形与区界**不投**（前者只有按帧时间缩放的 GPU 刷子，后者会把玩家自己的边界顶掉），界面如实报 `skippedSections`。
预览走同一条管线，但**不调 ApplyTool**、退出即删；落点取**鼠标所指的地面点**（v0.13.0 需求 8）。

## 上传视图左边那块大图（3D 矢量渲染，v0.12.0 回来、v0.13.0 重做边界）
**一句话现状**：`Bpc/VizSvg.cs` 是纯函数渲染器（吃 `CaptureModel` + 一个种子，吐 SVG），落进 TEMP、由 `coui://` 宿主当图片用。
调度在 `Workshop/VizRender`：**同一块地反复进出不重画**，换块地或按「换一幅」才重画，`none / wait / ready / failed` 四态是桥层合同
（`tools/dev-preview.mjs` 必须逐字符镜像）。**0.11.0 那条「截游戏画面」的路线（`DistrictShot` / `ShotGate` / 手动态）已整条删除** ——
作者实机看过后定案「截图效果还不如 3D 矢量图」。

**v0.13.0 改了什么（都是「作者看得出」的三条）**：
- **边界不再是台阶**：地形格用 Sutherland–Hodgman **裁到区多边形**（世界 xz 里裁，顶点高程按格子双线性插值），
  于是边界是区界本身，而不是「格心在区内」的整格拼出的 8m 台阶。
- **水面不再是马赛克**：水深采样从「取最近格」改成**双线性**，等值线跨格点连续，河岸是一条斜线；水面**不透明**（半透明相邻格会各自混色成一张网）。
- **看得清高低**：楼宇有**落影**（平行光 ⇒ 楼底四边形平移到落点），地形明暗仍由半径 2 格的平滑法线给。

**离线怎么验**：`dotnet run --project tests/t3 -c Release -- --viz <目录>` 出六张样张（五个种子 + 一张空模型）；
`ClipToRing` 另有独立断言。**预览台里那张是替身 SVG**，不要拿它当渲染质量的凭据 —— 观感只有实机能回答。

## 区面板那颗按钮：机制与排查清单
条目走 `InfoSectionBase` + `AddBottomSection`（零 Harmony），0.8.0 起按钮**并进游戏自己的「删除」那一排**：把活 map 里的 `ActionsSection` 组件包一层，包装成功时模组那一格 `visible = false`，**结构上不可能出现两颗**；包不上就退回自己那一格，回执 `actok|0/1`。

实机再出问题按这份清单排查（三条根因都真发生过，完整过程见 `docs/history/版本史.md`）：
1. **CSS 一份都没进去** → 样式必须走官方 `hasCSS` + `<link>` 通路，`.css` 由 `tools/emit-css.mjs` 从 `styles.ts` 落盘；csproj 里 **.css 缺失是 Error 不是 Warning**（`hasCSS=true` 而 .css 404 时 loader 计数器永远差一，**所有模组的 registrar 都不跑**）。
2. **`extend` 写进了没人看的副本** → 三条腿：`registry.get` 拿活 map 原地写 → `getModule` 兜底 → `extend`（回调原地改），最后**读回 map 验证**再报 `hookok`。
3. **`visible` 自锁** → 基类默认 false 且 `OnProcess` 只有 `Visible()` 为真才跑，所以置 `visible` 必须在 **OnUpdate**（游戏的 `LevelSection` 就是这么写的）。
4. **回执要证明的是「数据送到了并被渲染」**：`DistrictUploadSectionView` 首次渲染往 `Player.log` 打一行 `[BlueprintHub] 区面板条目已渲染 …`。三种情况一眼分开：没有这行 = C# 没送出去；有这行但看不见 = 样式/布局；有这行且看得见 = 修好了。前端没挂上时 C# 干脆不送（`Cmd("hookok|0")` 关 `visible`），否则游戏的 `selectedInfoSectionComponents[type]` 取到 `undefined`，React 是一条控制台报错。

## 文案为什么绕一大圈，以及字形
**所有玩家可见文字都在 `Locale.cs`**（面板 12 种官方语言各一份表 + 选项页）；桥层只发 slug 与数字，
前端用 `cs2/l10n` 渲染 —— 只有走这条路，BridgeTheLanguageGap 才翻得动面板。缺的键由英文兜底（可发布），
多出来的键是打字错误（拦）。字形单独一道门禁：文案里每一个非 ASCII 字符都要在游戏 UI 那 17 份 ttf 的 cmap 里，
查不到就是实机方块 —— 0.5.5 那次整屏方块就是这么来的。

## 兼容性
只读原版数据、不改原版逻辑、零 Harmony（唯一改钩子的地方是区面板那条 `InfoSectionBase` 条目与
`ActionsSection` 的包装，都包着 try）；组件只加了一个自家的 `IComponentData`，且卸载时收干净。
游戏大版本一换，最先碎的是那两处 UI 挂载（已有回执 `hookok` / `actok` 与兜底入口）。

## 性能红线（不许把游戏拖慢）
照 AccessAnarchy 那次「模拟速度变慢」的三条根因立的规矩：**不进模拟步的活儿一律不占 ECS 依赖链**（全仓库 `OnUpdate` 只出现在区面板条目那一处）；
**getter 每帧跑 ⇒ 值没变必须返回同一个字符串引用**（seq 缓存 + 引用比较器）；**主线程不做磁盘 IO、不 parse JSON**（署名/昵称缓存、扫盘一律后台）；
**只在站那一屏才发那一份数据**（详情/个人页才带资产表与评论）；**一张 SVG 有节点与体积双封顶**（`VizSvg.kMaxNodes`）；
**重活不重复做**（按区缓存采集结果、`VizRender.Ensure` 同区不重画）。v0.13.0 加的两条：**详情页立刻铺、只有 meta 那几项后补**；
**「蓝图信息」与数据包大小算一次就缓存**（`Measure` 要过一次路段表，不能挂在每次 `Build()` 上）。

## 卸载安全（删了模组要能回到原版）
三条判据：**模组没了之后不留自家的东西**、**不在了不再有代码在跑**、**没挂上钩子时游戏也不报错**。
存档写入只经游戏自己的建造管线（套用造出的是**普通游戏实体**，删模组后就是普通存档内容）；
唯一的自定义 `IComponentData`（`BlueprintHubDefinition`）由 `SweepDefinitions()` 在结算与 `Shutdown()` 两条路上收，
`AddComponentData`/`CreateEntity` 只出现在 `BlueprintHubApplySystem` 一个文件里；在飞的请求全带 `CancellationToken`，
`OnDestroy`/`OnDispose` 两处都 `CancelAll()`；词条源按 `RemoveSource` 成对摘掉；区面板那条条目只做「不送 visible」。
仍有三条要实机确认：设置文件里本模组那一段在模组消失后是否被静默忽略；读档重建世界时 `OnCreate` 是否会再跑一次；
套用之后删模组，进存档看得到那些实体（设计如此）且没有 `BlueprintHubDefinition` 残留。

## 闪退怎么归因（别猜，看 dump）
`%LOCALLOW%\Colossal Order\Cities Skylines II\.cache\backtrace\crashpad\reports\*.dmp` 是游戏的 crashpad 落盘处，一个 dmp 一次事件。minidump 可以自己解析：stream 6 = 异常记录（`code` 在 +8、`ExceptionAddress` 在 +24、参数从 +32 起），stream 4 = 模块表（本机实测 stride 108，`base` 在 +0、`size` 在 +8、`nameRVA` 在 +20，UTF-16 串），拿地址去模块区间里查就得到「崩在哪个 dll + 偏移」。`0xc0000005` 是真访问违例；`0x0517a7ed` 是 CLR 的托管异常 / ANR 上报（`ANRException: Blocked thread detected.` = 主线程卡住被看门狗记一笔），不是同一种事。2026-09-28 那六条记录里三条真崩溃全部落在游戏自己的 `lib_burst_generated.dll + 0x164e3ea`。

## 写入侧 Worker（v0.11.0 交付源码，**待作者部署**）
客户端**不带任何仓库写凭据**（硬约束），所以「玩家要改东西」的每个动作都要一台额外的写服务：源码在数据面仓库
`blueprinthub-workshop/worker/`（`wrangler.toml` + 六步部署指南 + `test.mjs` 离线 249 条）。它管**点赞 / 评论 / 署名 / 下架自己发布的**四条。
读侧（`catalog/` `blueprints/` `blob/` `profiles/` `stats/`）仍是三镜像只读 CDN，一个字不改。

**没部署时界面上是什么样（设计如此，不是缺陷）**：`state.writeOn=false` ⇒ 点赞那颗、评论区、个人页的「我评论的」与「下架」全都不出现。
**客户端唯一的开关**是本机小文件 `ModsData\BlueprintHub\write-config.json` 里的 `{ "worker": "https://…" }`（只接受 https；
不存在/坏 JSON/空值 = 没部署，安静地什么都不做）。**v0.13.0 需求 10 的蓝图上传/下载端点还没做**，见《待办》。
