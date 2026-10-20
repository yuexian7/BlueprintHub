# Blueprint Hub（蓝图工坊）· 都市天际线2 模组

把一块**市辖区级别的布局**（道路、地形、建筑、设施、功能区）导出成「蓝图」分享到工坊，也能把别人的蓝图套进自己的地图。

**工作原理（一句话版）**：蓝图不是存档、不是资产包，而是**配方** —— 上传时把区域内的实体裁成五节自定义二进制（terrain / nets / objects / zones / areas）加一份 `meta.json` 清单；套用时按中心点与相对高程在目标地图上**造出普通游戏实体**，之后那张地图归游戏自己管。

- 工坊数据面（公开只读）：<https://github.com/yuexian7/blueprinthub-workshop>（仓库本地副本已迁入本目录 `blueprinthub-workshop/`）。读侧冷启动三镜像**并发探一次取最快**（Pages / raw / jsDelivr），之后失败按序降级；内容寻址的 blob 在任何镜像都能自校验

## 这份文档怎么分层（先读这一节）

| 层 | 文件 | 写什么 | 什么时候变 |
|---|---|---|---|
| **现行层** | `README.md`（本文件，硬上限 300 行） | 现在是怎么跑的、机器事实、门禁、版本状态与本轮修订、待办 | 每版收尾必更 |
| **冻结层** | `docs/history/版本史.md` | 每版「做了什么、作者原话、当时错在哪、为什么推翻」的叙事 | 只追加，从不改写 |
| **计划层** | 根目录 `开发计划-vX.Y.Z.md` | 只在**当前迭代**存在 | 发布当天 `git mv` 进 `docs/history/` 并冻结 |
| **考古层** | `docs/history/设计文档.md` 等 | 早期设计与机制分析 | 不动 |

三条判据，决定一段文字该不该留在本文件里：

1. **对下一次改代码还有约束力吗？** 有 → 留；只有「当年为什么那样做」的历史价值 → 版本史。
2. **机器事实表里被推翻的条目当场删**，并在版本史写明为什么推翻 —— 会误导下一个会话的旧断言，和 bug 同级。
3. **自足标准**：新会话只读本文件 + 源码就能继续开发，不需要读 `docs/history/`。

## 目录
```
Bpc/         纯逻辑：JSON、分类/面积档/排序/相关度/镜像轮转/失败分类/质心/相对高程/ID/词条键 + 采集模型与 BPC1 编码/元数据/封面/面貌图渲染器 + 三条压回离线层的判据（LoginGate 登录态真值表、VizGate 面貌图调度、ShotPickKit 选图收口）—— 一个游戏类型都不碰，可离线测
Workshop/    浏览态（拉 index → 拉分页 → 本地筛选排序分页 → 封面预热 → 本机套用账 ApplyLedger）+ 采集（DistrictCapture）+ 出草稿（UploadService）+ 套用计划（ApplyService）+ 本机已下载清单（LibraryService）+ 区界轮廓（DistrictGeometry）+ 3D 面貌图的生成与调度（DistrictViz）
Platform/    数据面客户端（复用 HttpClient、12s 超时、三镜像并发探路、哈希复核）、本地目录口径、本机身份、账号态（只读官方登录，不存任何凭据）
             + 原生「打开文件」对话框（NativeOpenDialog：Windows 资源管理器多选，游戏自带的 System.Windows.Forms.dll）
Systems/UI/  Cohtml 桥：一条 GetState（C# 是唯一真值源）+ 一条 Cmd（前端只回报动作）；市辖区面板条目 + 把按钮并进游戏那一排 ActionsSection 的包装
Systems/Apply/ 投喂器：逐帧把计划表交给游戏自己的 Generate*/ApplyTool 管线，含撤销与卸载路径（这一段只能在实机验）
UI/          React + webpack 面板源码（入口方块 = 原版 FloatingButton + 随包 images/*.svg 图案；样式唯一来源 UI/src/styles.ts）；全部玩家可见文案在 `Locale.cs`：选项页 + 面板 191 条 × 12 个官方语言（zh-HANS / zh-HANT / en-US 全量，其余 9 种同表同量）
tools/       check-copy · check-css · check-classes · **check-glyphs（字体 cmap 逐字符）** · emit-css · dev-preview · verify-ui · shot · seed-dev-catalog · **refresh-viz-fixture（把真渲染器的面貌图刷成预览台夹具）**
scripts/     ingest-draft.mjs 草稿投递 · pull-live.mjs 线上核对 · publish.mjs 推模组
tests/t3/    离线回归壳：与 Bpc/ 共用同一份源码，不写桩不复制；`-- --draft <目录>` 用真编码链造一张草稿 · `-- --viz <目录>` 把面貌图按夹具画出来落盘（人眼验收渲染器用）
blueprinthub-workshop/   公共数据面仓库（已迁入本目录）：schema、catalog 生成器、容量与限速实据
docs/history/        冻结层：版本史 · 设计文档 · RoadBuilder机制分析 · 开发计划-v0.1.0 · 开发计划-v0.10.0
releases/    每次发布的**发布物快照**（不可变）：dll + mjs + mod.json + images/ + 当次的 PublishConfiguration.xml
research/    反编译与取证产物（不进 git、不编进产物）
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

> 透明度滑条 0.2.0 那次「完全没生效」的根因与修法写在 `Setting.cs` 的滑条注释里：框架给 FloatSlider 的 `min/max/step` 是**原样**交给界面的，只有值会乘 `scalarMultiplier`。现在与游戏自己的 `InterfaceSettings.interfaceTransparency` 逐字段一致。

**面板里的数据从哪来（0.3.0 起没有内置模板）**：面板只显示工坊里的真蓝图，空库就是空态 —— 正常状态，不是坏了。开发期想造一批假条目只为拍布局：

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
dotnet run --project tests/t3 -c Release          # 离线 T3 回归：428 条断言（零游戏 DLL、零网络）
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

**发布（只有作者本人执行）**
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
| 建筑的**真实长宽高** = `Game.Prefabs.ObjectGeometryData.m_Size`（x/z 占地、y 楼高），且它在 **prefab 实体**上（放置出来的对象实体没有）；v0.10.0 起采集侧顺着 `PrefabRef` 读出来填进 `CaptureObject.SizeXM/SizeZM/HeightM`，**只给渲染用，不进 BPC1 编码** | `research/api-Prefab.txt:7980` + `Workshop/DistrictCapture.cs` 的 PrefabRef 分支 |
| 游戏 Managed 目录里**有** `System.Windows.Forms.dll` ⇒ 原生「打开文件」对话框可用（`OpenFileDialog`，`Multiselect` + 过滤器 + `RestoreDirectory`）。**零售版里弹不弹得出来 = 未验证**，失败兜底是一句 toast，表单其余部分不受影响 | `F:\...\Cities2_Data\Managed\System.Windows.Forms.dll` 列目录实测；实机凭据待批次 D |
| 面貌图的遮挡用**分层带**：贴地物（水/功能区/路带/区界）不与楼比视深 —— 一条路横跨半张图却只有一个排序键，混排的结果就是「压在楼上的悬空灰木板」 | `Bpc/VizSvg.cs` 的 `kBand*` 注释 + 样张 `viz-*.svg` |
| `RegisterInOptionsUI` 只在世界为 null 时失败，且对模组是 `void`（静默）；`PlatformManager.instance.userSpecificPath` 平台未就绪时为 null | `decompiled/Game/Settings/Setting.cs:179`、`research/api-PlatformManager.txt:200` |
| `Colossal.UI.Binding` 里也有 `JsonWriter`（与自写的那个撞名）；游戏 Managed 里**没有** `Colossal.Json.dll`，只有 `Newtonsoft.Json.dll` | 编译期 CS0104 实录 + 列目录 |
| 官方术语：District=市辖区、Zone=功能区、Prop=设施、Industrial=工业、Map Tile=区块、Sort by=排序方式、UI Transparency=UI透明度 | 官方语言包导出（`ToolModeMemory/research/locale/`） |
| 往市辖区面板塞条目 = 继承 `Game.UI.InGame.InfoSectionBase` + `SelectedInfoUISystem.AddBottomSection`，**不需要 Harmony**；`Write()` 用 `GetType().FullName` 当键 ⇒ 前端必须用同一个全名注册；`visible` 基类默认 false 且 `PerformUpdate` 的 `Visible()` 第一个条件就是它 ⇒ **只能在 `OnUpdate` 里置真**（写在 OnProcess 是自锁） | `research/dumps/Game_UI_InGame_InfoSectionBase.cs:123-140`、`Game.UI.InGame.LevelSection`（ilspycmd:135）、0.7.0 实机 |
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
| 读侧算术与判据 | `dotnet run --project tests/t3 -c Release` | 426 条：解析 / 排序 / 分页 / 量化 / 桥层键名 / 地形晕渲 / BPC1 编解码 / 套用计划 / **评论排布（三级排序、回复升顶层、楼中楼封顶、清洗与计数）48 条** / **登录态真值表 16 格** / **实拍调度** / **选图白名单与封顶**；同一份 `Bpc/*.cs` 两边编，不写桩 |
| 端到端投递 | `dotnet run --project tests/t3 -c Release -- --draft <目录>` → `BLUEPRINTHUB_WORKSHOP=<仓库副本> BPH_STATE=<state 副本> node scripts/ingest-draft.mjs <该目录>`（只发署名：加 `--profile-only`） | 用**真的**编码链造一张草稿，再走 ingest + 工坊 builder：格式一改这条就会红。署名档脏了必须「跳过且不消费」（`--profile-only` 下退出码 1） |
| 文案 | `node tools/check-copy.mjs` | 核心两份（zh-HANS / en-US）**243 × 2 键集完全一致**；其余十份只许是 en-US 的子集（**缺 = 由英文兜底，可发布**；多 = 打字错误，拦）—— v0.11.0 作者定案本轮只进中英，**61 条待补翻译**记在这里；没有裸 slug、没有硬编码句子、占位符白名单、CAT_/DESC_/SORT_ 与 id 表对得上、三处版本号一致、每条 toast 有词条且不带占位符、`worker/README.md` 那 16 条服务端回包 slug 双向对账 |
| 字形 | `node tools/check-glyphs.mjs` | 玩家可见文案的**每一个非 ASCII 字符**都在游戏 UI 那 17 份 ttf 的 cmap 里 —— 查不到就是实机方块（需求 9）。`--probe=→▾✓` 可以手查单个字符 |
| CSS | `node tools/check-css.mjs` | Cohtml 吃不下的一切写法（shorthand 里的 `var()`、逗号兜底、data URI、未支持属性、token 白名单） |
| 类名对账 | `node tools/check-classes.mjs` | `styles.ts` 里定义的每个 `.bph-*` 都被某个 `.tsx` 用到、每个用到的类都在 CSS 里有定义 |
| 交互后状态 | `node tools/dev-preview.mjs &` 然后 `node tools/verify-ui.mjs` | **156** 条 DOM 断言：区面板那一排四种态、下拉互斥与点外面收起、四档面积、**资源管理器多选（含 7 张封顶与失败兜底）**、套用五态、个人页、昵称链、**切语言时玩家数据原样不动**、关面板再开不丢表单、**同一块地重开不重拍 / 换区才重拍**、**名称跟随区且改过就不再跟**、**一排正好 4 张（几何实测 `geom:`）**、**详情页整页不滚（`fit:` 量 scrollHeight−clientHeight）**、三池删除与二次确认、点赞四态、评论区（渲染 / 回复 / 自删 / 软删骨架 / 在读 vs 空）、**传成功留在这一屏 + 「再传一张」出现与收回** |
| 实拍 | `node tools/shot.mjs` | 68 屏状态出图（`?act=` 驱动页面自己点）—— 布局这一类问题 DOM 断言看不出来，只能看图像；假蓝图由 `tools/seed-dev-catalog.mjs --yes-dev-data` 喂进**真的**工坊 builder，杜绝「开发机能跑、线上不能跑」 |

这套全绿只说明**前端、桥层、判据与数据面自洽**。机器测不到的部分仍是四处，报 bug 时请对着这四条描述现场：
① ECS 采集（区界环、路段、道具、prefab 真实尺寸）；② `InfoSectionBase` 注入与游戏的 `ActionsSection` 包装（**游戏版本一换这里就先碎**）；
③ Cohtml 的字体与 rem 基准（预览台是浏览器，不是 Cohtml）；④ **套用的落库与 Windows 原生文件对话框** —— 前者要看 `ApplyTool` 是否真的接受这些定义（界面上计划/完成/跳过三个数就是为这一步准备的）；后者用 `System.Windows.Forms.OpenFileDialog` 在主线程弹出，它在零售版里画不画得出来只有实机能回答 —— 点不开就是一句 `SHOT_FAIL`，表单其余部分不受影响，日志里会有 `文件对话框:` 那一行。

## 版本状态与本轮修订

**0.13.4 已发到线上（Private，ModId 162361）**，本地 Mods 目录同一版本。线上序列：0.13.0（8 条主体）→ 0.13.1（预览落点跟手 + 底部提示条 + 蓝图包端点）→ 0.13.2（凹形区界渲染修复 + 三组离线断言）→ 0.13.3（「放进你的城市」真贴右栏底部）→ 0.13.4（数据包大小挪到面积右边）。

**0.13.4 改的那条**：需求 5 的原话是「面积右边再加个蓝图的数据包大小」，0.13.0 把它放进了「蓝图信息」表的最后一行 ——
位置不对（那张表讲的是「这块地里有什么」）。现在两页都把它画在**面积右边**：上传页那一排是
`区域名称 | 面积 | 数据包`，详情页的「构成」是 `原市辖区 面积 数据包 外接尺寸 …`。
t3 加了一条「数据包**不在** infoRows 里」的断言，防止下次又被放回表里。

**0.13.3 修的那条**：需求 9 的「放进你的城市放到底部」上一版只改了 DOM 顺序 —— 没部署写入服务时评论区整块不出现，
它上面没有东西撑高度，于是仍紧贴着简介。现在 `.bph-dapply` 用 `margin-top:auto` 吃掉剩余空间，
在任何状态下都贴在右栏最下面（实拍 `25-detail` 已确认）。

**0.13.2 修的那条（值得单记）**：**凹形市辖区（L 形区界）的 3D 图会缺一块地形**。
根因是边界裁剪拿「整条区界」跑半平面裁剪 —— 那些半平面是**无限大**的，遇到凹口时远处的边会把本来在区内的那块也切掉。
现在只对那些**真正穿过这一格**的边界边裁剪，并用格心做一次在区判定兜底；t3 新增 15 条逐形状断言（含 L 形区三段：竖条上段必须原样保留、凹口里必须一颗不留）。
这条是被「加断言」这个动作自己抓出来的 —— 第一版实现配着测试写，跑出来才发现凹多边形整块不见。

**0.13.1 补的三件**
- **预览落点跟着鼠标**（需求 8 的可测那一半）：点「预览」时用 `ToolRaycastSystem.CameraRayPlaneIntersect`（相机射线 × 过区地面的水平面）
  算出鼠标所指的地面点当锚，元素就落在你正指着的地方；高度仍取那块地的地面高。拿不到鼠标就退回区中心。
- **预览底部提示条**（需求 8 的另一半）：面板关着的时候也一直在（同一个根里、面板元素之外 --
  **一个 UI 槽位只放得下一个组件**，第二次 `append` 会把面板整棵换掉，预览台就是这么实现的）。
- **蓝图包上传/下载**（需求 10 的代码那一半）：Worker 新增 `/bp-publish` `/bp-list` `/bp-meta` `/bp-blob`；
  客户端 `WorkshopWrite.PublishPackage/ListMine` + `WorkshopClient` 的 Worker 兜底；首页把「我上传的」并进同一份目录，
  于是传完立刻看得见、点得进、下得了。**还没部署**（等 Cloudflare token）。

**本轮定死的几条口径（下一个人别改回去）**

| 口径 | 为什么 |
|---|---|
| **签出意图优先于平台读数**（`LoginGate` 里判在 `platformSignedIn` 之前） | `SignOut()` 是异步的，返回后几次轮询仍读到 true；旧顺序里「平台说登录=登录」先命中，把玩家刚点的退出顶掉 |
| 签出标记**写盘**（`state/login-state.json`），只有平台亲口报 true **且**玩家已重新点登录才清 | 只放内存的话重启一次就复活（平台退出后 `userName` 常留残值） |
| **未登录就没有身份**：`AuthorName()` 不生成、`account.author/authorId` 发空串、「我发布的」为空 | 上一版删掉 `author.json` 之后，下一次 `Build()` 立刻又造一个写回去 |
| 社区类型是**一组**（空集合 = 全部），多选筛选 = **并集** | 「全部 + 某个具体类」这种自相矛盾的状态在类型上就不该存在；左栏是筛选器不是交集 |
| 「蓝图信息」的行序/单位/取整**只有一处**（`Bpc/BlueprintInfo.cs`），上传页与详情页共用 | 作者要求两页对上；两处各算一遍必然分叉 |
| 数据包大小用 `BpcCodec.Measure`（定长记录算术），**不真的编码** | 它跑在「进上传页那一帧」；t3 钉住「算的 == 编的」 |
| 截图重排 = **两阶段改名**（先全改唯一临时名，再改最终名） | 逐张直接改会在交换时把另一张的文件删掉 |
| 地形边界 = **Sutherland–Hodgman 裁到区多边形**；水深采样**双线性**；水面**不透明** | 只画整格 ⇒ 8m 台阶（作者说的锯齿）；取最近格 ⇒ 河岸马赛克；半透明相邻格 ⇒ 网格 |
| 读侧 Worker 兜底只在**三条镜像都失败之后**发生，且只认 `blob/<sha16>.bin` 与 `blueprints/<a>/<id>/meta.json` 两种路径 | 公共仓库仍是一等来源；不让 Worker 假装成镜像会把「数据在哪」这条边界糊掉 |
| 蓝图包上限三处同值：客户端打包前 16 MB / Worker 解码后 16 MB / 单节 6 MB | 两边不一致的表现是「本地以为行、服务端 413」，玩家白等 |
| **一个 UI 槽位只挂一个组件** | `append` 是覆盖语义；需要并列的东西画在同一个根里（预览提示条就是这么做的） |

**验证台账**

- **已验证（离线，本轮全绿）**：t3 **513** / verify-ui **161** / check-copy / check-css / check-classes / check-glyphs；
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
2. **需求 8 的另一半：逐帧跟随**。现在是「点预览那一刻落在鼠标处」，不是「元素跟着鼠标走」。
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

封面与截图：第一选择是玩家从**Windows 资源管理器**挑的照片（多选、≤7 张、白名单 png/jpg/jpeg）；没挑就用 3D 面貌图那张 SVG（同一个文件、一个字节都不转）；两者都没有才退回模组自绘的 `cover.svg`。

## 署名（昵称）这条写路径
「改昵称并保存到服务器」这句话在本项目里必须拆开答，因为**客户端没有任何写公共仓库的凭据**（硬约束，不是遗漏）。所以做成「本机立即生效 + 随投递发布 + 读回来对照」三段，每条通道的边界都标清楚：

| 通道 | 位置 | 跨用户读 | 谁写 | 何时生效 |
|---|---|---|---|---|
| 本机署名 | `ModsData/BlueprintHub/state/author.json` | **不能**（在玩家自己机器上） | `UploadService.SaveAuthorName()`，点保存那一下 | 立刻：之后每张草稿 `meta.json` 的 `authorName` 都是它 |
| 待发布档 | `state/nickname-pending.json` | **不能** | 同上一条一起写 | 只是个「欠一次发布」的标记，被 ingest 消费后删除 |
| 工坊署名档 | 仓库 `profiles/<authorId>.json` | **能**（三个 CDN 镜像，与 catalog 同一条读路径） | 只有跑 `scripts/ingest-draft.mjs` 的作者本人 | **随时**：`--profile-only` 只发署名、不动蓝图 |
| 面板上那行「工坊上的署名」 | `ProfileService.ServerName` | — | 读上面那个文件 | 打开个人页时后台取一次，**5 分钟限流**（跟着 UI 刷新走 = 每帧一次网络请求，红线） |

**改名之后旧蓝图怎么办**：`meta.json` 里的 `authorName` 是发布那一刻的快照，而 meta 与 blob 一旦写下不可变（内容寻址 + CDN 永久缓存的地基），所以**不能靠回写历史 meta 改名**。做法是把 `profiles/<authorId>.json` 定成**作者显示名的唯一真值（身份层）**：工坊的 `build-catalog.mjs` 生成 catalog 时按它解析 —— 卡片、搜索结果、`index.json` 的 `authors` 表都取身份层，没有署名档才退回 meta 快照。于是**改一次名、这位作者的所有蓝图同时改名**。代价：改了 `profiles/` 必须重建 catalog，否则工坊 `--check` 直接红。历史 meta 里那份快照**有意留着**，它是出处信息，不是显示依据。

界面上因此有四种状态，全走词条：与本机一致 / 工坊还是旧名字 / 有未投递的改动 / 从没发布过。**没做到的那一条要说清**：改完昵称不会**自动**出现在别人机器上 —— 中间那一步只有作者本人能做。真要玩家秒级发布，只有两条路（可写 token —— 已明确否决；中转写服务 —— 见最后一节），都归作者拍板。

`ingest-draft` 对这份文件只做三件事：校验 `authorKey` 是 16 位小写十六进制、校验名字清洗后 4~48 字符（清洗规则与 C# `SanitizeNick`、工坊 builder 三处同源），然后写进仓库并重建索引；不合格就**跳过且不消费**待发布档。**它不接受面板直接送来的任意字符串** —— 两处任一不过都进不了仓库。

**临时文件**：载入时 `LocalLibrary.PurgeTemp()` 清整个 TempDir；面板关闭再清一次（正在预览的封面用 pinned 名单保住）；封面缓存限量 240 个 / 160 MB，按最后访问时间淘汰；草稿箱只留最近 12 张；写入先落 `.tmp` 再改名；登出与卸载删掉旧头像缓存（0.8.0 起界面不再向平台要任何图片）。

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
**为什么不自己写实体**：CS2 里一条路 = node/edge/lane/segment/geometry/composition 十几张表，一栋楼 = object/building/instance/lot/spawn 一整套，还要连电网水路、进存档、算维护费。手写必然做出「看得见但存档里没有」或「存档里有但模拟不认」的东西 —— 需求要的是**真的落进存档**，所以模组只做一件事：**把蓝图换算成计划表，逐帧交给游戏自己的建造管线**。

三段分工（`Workshop/ApplyService.cs` = 计划与状态，`Systems/Apply/BlueprintHubApplySystem.cs` = 投喂）：

1. **计划层（后台线程）**：取回内容包 → 解 BPC → 以「玩家当前选中的那块地」的中心重锚坐标 → 出计划表。这一段不碰 ECS（唯一碰的地方是记一个锚点 Entity）。没选中任何地就不给套，界面写 `APPLY_NEEDS_ANCHOR`。
2. **投喂层（游戏工具阶段）**：按游戏自己的时序建**定义实体**（`CreationDefinition` + 一个几何组件 + `Updated`），`Generate*System` 在 Modification1/2 把定义变成 `Temp` 预览，然后我们自己调一次 `UpdateSystem.Update(SystemUpdatePhase.ApplyTool)`（FACT：官方工具自己就是这么调的），`Apply*System` 把预览**就地**变真实体（实体 id 不变）—— 与玩家按下「确认建造」跑的是同一批系统，所以路口合并、车道、花费、存档序列化全都自动成立。**为什么不注册成 `ToolBaseSystem`**：它按类名绑输入动作，模组往 `ToolSystem.tools` 塞新工具要么抢按键、要么拿到 null ProxyAction，而 `applyMode` 是 `protected set`。
3. **结算层**：`Created` 组件被 `CleanUpSystem` 摘掉之前抢先快照成撤销表，「撤销这次套用」把这些实体逐帧交回游戏的拆除路径。计划数 / 投喂数 / `Warning` 数三个都上报到界面，投喂完一个实体都没有则报 `rejected`（那句「放下了」绝不替游戏撒谎）。

**四条钉死的边界**：每帧预算 `PER_FRAME = 600` 条定义（投完才进结算，且每帧开头先 `DestroyBatch()`，否则同一栋楼放两次）；**地形与区界不投**（`TerrainToolSystem` 的预览是跟鼠标走的笔刷圈，没有入口接受外部高程图；区界投下去会顶掉玩家自己画的行政边界 —— 计划里计入 skipped 并用 `APPLY_SKIP_TERRAIN` 明说）；**钱**：ApplyTool 前抄一份 `PlayerMoney`，之后把这次扣掉的差额原样加回去（不花建造费，但放下去之后的维护费仍由游戏照常算），异常路径也必须先 `RestoreMoney()` 再 `Fail()`；**卸载**：`Shutdown()` 把在飞的定义收干净，路径不抛。

详情页那张地形晕渲是同一份数据的读侧解释（`Bpc/TerrainKit.cs`：解出高差网格 → 降采样 24×24 → 西北光 Lambert 着色），纯函数、t3 钉死；地形节超过 512 KB 不下载，界面写「超过预览上限，略过」，不拿一张空图冒充预览。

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
桥层 JSON 里**没有任何成品句子**，只有词条 slug 与数字；句子在游戏本地化词典里（`Locale.BuildPanelMap` 注册 12 个语言），前端用 `cs2/l10n` 的 `useLocalization().translate(key, fallback)` 取词。三个理由：① 键形如 `Options.BLUEPRINT_HUB.<SLUG>[…Panel.<SLUG>]`，BridgeTheLanguageGap 会把命中模组 setting.id 的词条归入「模组选项及说明」→ 玩家侧十种语言由它机翻；② 前端硬编码中文 = 翻不动，`check-copy` 把这条钉成门禁；③ `useLocalization()` 返回的是 `{translate, unitSettings}` 而**不是**扁平词典。

**字形是另一条独立的红线**：游戏 UI 用 Cohtml 的逐字符字体回退链（11 份 Noto/Overpass），一个字符只要链上任一份 ttf 有 cmap 就能画。`tools/check-glyphs.mjs` 就是把这条判据变成门禁（写新文案前先 `--probe=` 查一下，别等实机看到方块）。同时**任何以 `<img>` 加载的 SVG 里都不许出现玩家文本** —— 那里没有 `--fontFamily` 这条链。

## 兼容性
零 Harmony：不与任何模组抢补丁、不引入共享 `0Harmony.dll` 的版本抢占问题。区面板那颗按钮同样是零侵入（`InfoSectionBase` + `AddBottomSection` + 包一层 `ActionsSection`），所以游戏大版本改了内部实现，最坏结果是那颗按钮不出现，而主面板会显示兜底入口。

## 性能红线（不许把游戏拖慢）
照 AccessAnarchy 那次「模拟速度变慢」的三条根因立的规矩：**不进模拟步的活儿一律不占 ECS 依赖链**（全仓库 `OnUpdate` 只出现在区面板条目那一处）；
**getter 每帧跑 ⇒ 值没变必须返回同一个字符串引用**（seq 缓存 + 引用比较器）；**主线程不做磁盘 IO、不 parse JSON**（署名/昵称缓存、扫盘一律后台）；
**只在站那一屏才发那一份数据**（详情/个人页才带资产表与评论）；**一张 SVG 有节点与体积双封顶**（`VizSvg.kMaxNodes`）；
**重活不重复做**（按区缓存采集结果、`VizRender.Ensure` 同区不重画）。v0.13.0 加的两条：**详情页立刻铺、只有 meta 那几项后补**；
**「蓝图信息」与数据包大小算一次就缓存**（`Measure` 要过一次路段表，不能挂在每次 `Build()` 上）。

## 卸载安全（需求 9：删了模组要能回到原版）
判据三条：**模组没了之后不留自家的东西**、**模组不在了不再有任何代码在跑**、**没挂上钩子时游戏也不报错**。

- **存档写入只经游戏自己的建造管线**（0.8.0 起，这条是 C8 纠正过来的假断言）：套用会在玩家存档里造出**普通游戏实体**（node/edge/building…），那是有意为之的功能，不是泄漏 —— 与玩家自己用建造工具放下去的东西同一种形状，删掉模组之后它们就是普通存档内容，游戏照常读。
- **自家定义的组件类型不留**：模组唯一自定义的 `IComponentData` 是 `BlueprintHubDefinition`（投喂期给定义实体打的标记），`SweepDefinitions()` 在结算与 `Shutdown()` 两条路径上都收；`AddComponentData` / `CreateEntity` 只出现在 `Systems/Apply/BlueprintHubApplySystem.cs` 那一个文件里（`grep` 可核）。所以「取消订阅 / 删文件夹」之后进存档 = 原版行为，不会有半截的定义实体。
- **在飞的活儿全部作废**：`CatalogService` / `DetailService` / `ProfileService` 的 `CancelAll()` 在 UISystem `OnDestroy` 与 `OnDispose` 两处都调；后台请求全部带 `CancellationToken`；`DistrictViz.Shutdown()` 也在同一把锁里（B4）。
- **词条源按官方成对接口摘掉**：`LocalizationManager.RemoveSource(localeId, source)`，12 个语言 × 2 份源都存了引用，`OnDispose` 逐个摘。
- **区面板那条条目不会留下报错**：`InfoSectionBase` 没有移除口（`m_BottomSections` 是 private）⇒ 做的是「前端没挂上组件时 C# 干脆不送」（`hookok|0` 关 `visible`）。
- **条目自身不抛，临时产物也不留**：`OnProcess` / `OnWriteProperties` 整段包 try（游戏的 `PerformUpdate` 不 catch），属性先取成局部变量再一次性写出 —— 中途抛异常会截断整块 `bottomSections`，坏掉的是整个区面板而不是我们那一格；`OnDestroy` 删旧头像缓存与面貌图，`AddHostLocation` 有配对的 `RemoveHostLocation`，草稿/封面缓存各有数量与体积上限并按 mtime 淘汰。

仍需实机确认的三条（离线测不到，别当已验）：① 游戏的设置文件里本模组那一段在模组消失后是否被静默忽略；② 读档重建世界时 `BlueprintHubUISystem.OnCreate` 是否会被再跑一次（若会，重复注册都各自包了 try，最坏是一条警告）；③ **套用之后删模组**，进存档看得到那些实体（这是设计如此），确认没有 `BlueprintHubDefinition` 残留。

## 闪退怎么归因（别猜，看 dump）
`%LOCALLOW%\Colossal Order\Cities Skylines II\.cache\backtrace\crashpad\reports\*.dmp` 是游戏的 crashpad 落盘处，一个 dmp 一次事件。minidump 可以自己解析：stream 6 = 异常记录（`code` 在 +8、`ExceptionAddress` 在 +24、参数从 +32 起），stream 4 = 模块表（本机实测 stride 108，`base` 在 +0、`size` 在 +8、`nameRVA` 在 +20，UTF-16 串），拿地址去模块区间里查就得到「崩在哪个 dll + 偏移」。`0xc0000005` 是真访问违例；`0x0517a7ed` 是 CLR 的托管异常 / ANR 上报（`ANRException: Blocked thread detected.` = 主线程卡住被看门狗记一笔），不是同一种事。2026-09-28 那六条记录里三条真崩溃全部落在游戏自己的 `lib_burst_generated.dll + 0x164e3ea`。

## 写入侧 Worker（v0.11.0 交付源码，**待作者部署**）
客户端**不带任何仓库写凭据**（硬约束），所以「玩家要改东西」的每个动作都要一台额外的写服务：源码在数据面仓库
`blueprinthub-workshop/worker/`（`wrangler.toml` + 六步部署指南 + `test.mjs` 离线 249 条）。它管**点赞 / 评论 / 署名 / 下架自己发布的**四条。
读侧（`catalog/` `blueprints/` `blob/` `profiles/` `stats/`）仍是三镜像只读 CDN，一个字不改。

**没部署时界面上是什么样（设计如此，不是缺陷）**：`state.writeOn=false` ⇒ 点赞那颗、评论区、个人页的「我评论的」与「下架」全都不出现。
**客户端唯一的开关**是本机小文件 `ModsData\BlueprintHub\write-config.json` 里的 `{ "worker": "https://…" }`（只接受 https；
不存在/坏 JSON/空值 = 没部署，安静地什么都不做）。**v0.13.0 需求 10 的蓝图上传/下载端点还没做**，见《待办》。
