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

**0.12.0 已发到线上，AccessLevel 仍是 Private**（ModId **162361**，发布物快照 `releases/0.12.0/`）｜上一版快照 0.11.0 / 0.10.0 同目录留着。

**这一版替换了上一版的一整条技术路线，要照实记着**：0.11.0 把 SVG 渲染撤掉、改截游戏画面，作者实机看过之后判定「截图效果还不如 3D 矢量图」，于是这一版把渲染器请回来并重写。所以 0.11.0 那一节里关于 `DistrictShot` / `ShotGate` / manual 态的描述**全部作废**（那三样已删除），别照旧代码去理解现在。

**v0.12.0 做完的七条**（作者 2026-10-20 的原话逐条落地；完整记录冻结进 `docs/history/版本史.md` 那一节）：

- **需求 1 已下载删不掉**：根因是两条线程池任务没有先后 —— 删完立刻从盘上重读，重读先跑到就把刚删的那行读回来。删除路径改成同步落盘 + 会话内墓碑挡住「删除之前就排队的那条 Load」。
- **需求 2 退出登录还留着个人数据**：`SignOutWipe()` 清内存快照 + 盘上三份身份文件（署名 / 待发布昵称 / 点赞记录）+ 作者键重算；个人页头像与「用户ID」那一行改成「没登录就没有身份」。**作者追加**：草稿箱从个人页搬到首页左下角，与「已下载的蓝图」并排（既然退出登录不删草稿，它就不能藏在账号页里）。
- **需求 3 重新选择区域的下拉框朝上展开**（那一列在面板靠下的位置，往下展开会顶出面板）。
- **需求 4 输入框文字与光标居中**：根因是给了死高度却没给 `line-height`，浏览器按默认行高从顶部排。
- **需求 5 资源管理器对话框**：根因不是参数 —— 游戏目录里那份 `System.Windows.Forms` 是 **Mono 版**，它只会调 `comdlg32!GetOpenFileNameW`（老式窗口），`AutoUpgradeEnabled` 那个开关微软桌面版才认。改走 Vista 起的 COM 接口 `IFileDialog`，那才是带「此电脑」/地址栏/搜索框的那一套；失败退路回 WinForms。按钮改名「直接用3D矢量图」。
- **需求 6 3D 矢量图（本轮最大项）**：截图路线整条退场（`DistrictShot` / `ShotGate` / `ImageConversionModule` / manual 态一起删），渲染器重写 —— 真水深（`WaterSystem.GetDepths` 拿 CPU 侧 `SurfaceWater.m_Depth`，0.10/0.11 那两句「拿不到水面高度」是错的）、真路宽（`NetGeometryData.m_DefaultWidth/m_ElevatedWidth`）、真桥高（贝塞尔带真 y + 节点 Elevation）、真楼高与朝向（四元数解 yaw）、植被单独一层、不画楼里的路；「像素感」的真根因是逐格算法线导致色差网，改用半径 2 格的平滑法线 + 面片外扩半像素盖接缝。
- **需求 7 一行两个属性**：详情页基本信息两列一格，十行压成五行；格子宽度必须写死 `calc(50% - 4rem)`（值的 `nowrap` 配 `flex:1 1 0` 会把值挤成 0 宽）；属性叠挪到晕渲图前面。

**本轮的欠账（照实记）**：`Worker` 仍未部署（部署前界面不画点赞与评论）；0.11.0 那 61 条新词条仍然**只有中英**；实机四条仍是机器测不到的（见下面台账）。

**上一版（0.11.0 的十条）与 0.10.0（R8~R16 + 三轮审查遗留）**已整体冻结进 `docs/history/版本史.md`，这里不再重复（两层制：本文件只保当前版本）。**被 0.12.0 推翻的三条**写在这里免得有人去翻旧代码：`Workshop/DistrictShot.cs`、`Bpc/ShotGate.cs` 两份**已删除**（需求 6：作者定案「截图效果还不如 3D 矢量图」）；`Bpc/VizSvg.cs` **回来了**，但内容是重写的（不是 0.10.0 那份），差别见文件头的「相对 0.10.0 变了什么」。

**验证台账**

- **已验证（离线，本轮全绿）**：t3 **432** / verify-ui **159** / check-copy / check-css / check-classes / check-glyphs 全绿；`dotnet build -c Release` 0 错误；Worker 侧离线自测 `node worker/test.mjs` **249 条全绿**；实拍 68 屏出图；部署包内容核对（.css 在、只剩一张随包 svg）。
- **已验证（渲染器这一侧，`[VizSvg]` 组）**：真数据真的进图（水/路宽/楼高/朝向改了图就变）、没水数据的模型绝不画水、空模型出占位图、同一份数据 + 同一个种子**逐字节一致**（「同一块地不重画」那张缓存的基石）、没有真实尺寸的楼照样画（作者要的「等尺寸方块」）、图里**一个非 ASCII 字符都没有**（SVG 文字没有字体凭据）。人眼验收另有 `t3 -- --viz <目录>` 出样张。
- **已验证（资源管理器对话框）**：`IFileDialog` 的 COM 声明在本机实测**全部 `S_OK`**（GetOptions / SetOptions / SetFileTypes / SetDefaultExtension / SetTitle / SetFolder / GetFolder 回读），多选位 `FOS_ALLOWMULTISELECT` 生效，`SetFolder` 往返**正好落在截图目录**（探针一次过，0 失败）。
- **未验证（要实机）**：① 资源管理器对话框在**游戏进程里**弹出（探针是在独立进程里验的 COM 可用性；游戏内还要过 STA 线程那一道）；② 渲染器在**真实采集数据**上的观感（离线夹具是造出来的，真城里楼更密、路更杂）；③ **预览套用**那条链；④ **Worker 写路径**（点赞/评论/下架）；⑤ 登出/重登的真实平台行为；⑥ `InfoSectionBase` 与 `ActionsSection` 包装仍挂得上。
- **已知限制（不做高风险改动的结果）**：地形高度与区界不套用；蓝图上传仍需作者本机 `ingest-draft` 一步；区界外的地皮会露出一格宽的边；**0.11.0 的 61 条新词条只有中英**；矢量图用**平面多边形**近似建筑（不做真实贴图/阴影/曲面屋顶，那是零 WebGL 的硬边界）。


**待办（按价值排序）**

1. **实机验收**（作者本人，按《CS2 Mod Dev》§9 六步）：重点看需求 6 的**真采集数据**渲染（离线夹具是造的，真城里楼更密、路更杂）、需求 5 的对话框在**游戏进程里**弹出（COM 可用性已在独立进程验过）、需求 9 的预览退出（右键 / ESC / 直接退游戏三条）、需求 1/2 的删除与写路径、需求 2 的退出登录清空。拍出问题就照 §4 走一次补丁版（版本号要抬）。
2. **Worker 部署**（作者本人：Cloudflare + 自己的账号）—— 没部署之前点赞与评论在界面上不出现，这是刻意的（「部署前不给玩家看半成品」）。
3. **补 10 份语言的 61 条新词条**（含 zh-HANT）：`tools/check-copy.mjs` 现在把「缺」放行为英文兜底，补完之后可以把门禁收回严格一致。
4. 数据面：`scripts/build-catalog.mjs` 还不把 `likes` 带进 catalog（点赞的真值在 Worker 的 `/read`，catalog 那个字段只是兜底），下一轮要么补上要么把那个字段从 schema 里说明白。
5. 采集耗时实测（`DistrictCapture` 现在多采一份水深，`MAX_TERRAIN_SAMPLES` 与水面栅格映射都要看一遍，慢就改「先粗采样占位、后台补细节」）。
6. 12 语言实机抽查一轮（德/俄/日的长句会不会挤掉顶栏标签）。
7. 渲染器可以继续往前走的几项（都在零 WebGL 的边界内）：楼顶按建筑类型分色、桥墩按跨度给数量、水面按流速加一点纹理。
8. 区界边缘按多边形裁剪掉那一格外露的地皮。

---

# 设计决策与根因（按主题，一题一节）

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

## 点赞、评论与那一个套用数（0.11.0：写路径靠 Worker，本机账仍是本机账）
**0.8.0 那一句「点赞整条撤了」在 0.11.0 被推翻了，但推翻它的不是新主意，是多了一个组件**：当时撤的理由到今天仍然成立 —— 客户端**没有**写公共仓库的凭据，那颗心能数到的永远只有玩家自己那一下。0.11.0 没有把这个矛盾解开，而是**在旁边另开了一条写路径**：`worker/`（Cloudflare Worker，作者本人部署）不是 GitHub 仓库，它是一份额外的、按用户 id 鉴权的服务，写的是它自己的 KV。所以：

- **点赞回来了，但它写的是 Worker，不是工坊仓库**。每张蓝图存**全部点赞者的 id 列表**（不是存一个数），于是「每人只能点一次」这条规则在服务端成立；重复点回 `LIKE_DUP`（`ok:true`，语气是「没事」），没点过要取消回 `UNLIKE_NOTYET`。
- **客户端从不本地 +1**：点下去之后数字不动，等 Worker 那份答案回来再改（预览台里台子就扮演那个假服务端，`verify-ui` 那两条点赞断言拍的是这条链）。
- **没部署 Worker = 这两块整块不出现**（点赞那颗、评论那一整块）。这是刻意的：作者的定案是「我部署前不给玩家看半成品」，而 0.8.0 那条「拿不到真数就别摆个假数」的纪律说的就是同一件事。判据是 `state.writeOn`，界面只看这一个开关，不在前端猜。
- **昵称**也从这条路走（`SaveNickname` → Worker → 重建 catalog 时那位作者的全部卡片跟着改名）。

**留下的那一个数**（下载/套用）与上面无关，仍是两笔账相加，边界不同，别混着讲：

| 来源 | 谁能看到 | 怎么涨 | 跨不跨机器 |
|---|---|---|---|
| 工坊 `stats/<作者键>/<bpId>.json` 的 `downloads` | 所有玩家 | 只有作者搬运时写；客户端不写 | 是（这就是公共那一份） |
| 本机 `ApplyLedger`（`state/applies.json`） | 只有这台机器的玩家 | 每真的套一次 +1 | 否，永不出机器 |

热度排序仍然只有 downloads 一个来源（Worker 那份点赞数**不**参与排序 —— 排序在作者本机的 catalog builder 里算，Worker 不在那条路上）；老索引里若还留着 `hotWeights.likes` 一律忽略（t3 有断言）。

## 套用这条链怎么跑（0.8.0 需求 11）
**为什么不自己写实体**：CS2 里一条路 = node/edge/lane/segment/geometry/composition 十几张表，一栋楼 = object/building/instance/lot/spawn 一整套，还要连电网水路、进存档、算维护费。手写必然做出「看得见但存档里没有」或「存档里有但模拟不认」的东西 —— 需求要的是**真的落进存档**，所以模组只做一件事：**把蓝图换算成计划表，逐帧交给游戏自己的建造管线**。

三段分工（`Workshop/ApplyService.cs` = 计划与状态，`Systems/Apply/BlueprintHubApplySystem.cs` = 投喂）：

1. **计划层（后台线程）**：取回内容包 → 解 BPC → 以「玩家当前选中的那块地」的中心重锚坐标 → 出计划表。这一段不碰 ECS（唯一碰的地方是记一个锚点 Entity）。没选中任何地就不给套，界面写 `APPLY_NEEDS_ANCHOR`。
2. **投喂层（游戏工具阶段）**：按游戏自己的时序建**定义实体**（`CreationDefinition` + 一个几何组件 + `Updated`），`Generate*System` 在 Modification1/2 把定义变成 `Temp` 预览，然后我们自己调一次 `UpdateSystem.Update(SystemUpdatePhase.ApplyTool)`（FACT：官方工具自己就是这么调的），`Apply*System` 把预览**就地**变真实体（实体 id 不变）—— 与玩家按下「确认建造」跑的是同一批系统，所以路口合并、车道、花费、存档序列化全都自动成立。**为什么不注册成 `ToolBaseSystem`**：它按类名绑输入动作，模组往 `ToolSystem.tools` 塞新工具要么抢按键、要么拿到 null ProxyAction，而 `applyMode` 是 `protected set`。
3. **结算层**：`Created` 组件被 `CleanUpSystem` 摘掉之前抢先快照成撤销表，「撤销这次套用」把这些实体逐帧交回游戏的拆除路径。计划数 / 投喂数 / `Warning` 数三个都上报到界面，投喂完一个实体都没有则报 `rejected`（那句「放下了」绝不替游戏撒谎）。

**四条钉死的边界**：每帧预算 `PER_FRAME = 600` 条定义（投完才进结算，且每帧开头先 `DestroyBatch()`，否则同一栋楼放两次）；**地形与区界不投**（`TerrainToolSystem` 的预览是跟鼠标走的笔刷圈，没有入口接受外部高程图；区界投下去会顶掉玩家自己画的行政边界 —— 计划里计入 skipped 并用 `APPLY_SKIP_TERRAIN` 明说）；**钱**：ApplyTool 前抄一份 `PlayerMoney`，之后把这次扣掉的差额原样加回去（不花建造费，但放下去之后的维护费仍由游戏照常算），异常路径也必须先 `RestoreMoney()` 再 `Fail()`；**卸载**：`Shutdown()` 把在飞的定义收干净，路径不抛。

详情页那张地形晕渲是同一份数据的读侧解释（`Bpc/TerrainKit.cs`：解出高差网格 → 降采样 24×24 → 西北光 Lambert 着色），纯函数、t3 钉死；地形节超过 512 KB 不下载，界面写「超过预览上限，略过」，不拿一张空图冒充预览。

## 上传视图左边那块大图（v0.11.0：实拍，不再自己画）
**这一节整节被推翻过一次，先把结论写在最前面**：0.9.0 用体素、0.10.0 改成连续网格 + 真透视的 SVG 渲染（`Bpc/VizSvg.cs` 那一套），作者实机看完的原话是「生成效果很一般」，随后定案 **「不要 SVG 渲染了，直接截一张斜拍视角的图」**。`Bpc/VizSvg.cs` / `Bpc/VizGate.cs` / `Workshop/DistrictViz.cs` 三份**已删除**，现在这一格是 `Workshop/DistrictShot.cs` 的**游戏画面实拍**。为什么不修补渲染器：自绘的等距图永远追不上游戏自己的画面，而玩家的封面本来就该是他在游戏里看到的那个东西 —— 画得再细也是假的。

**五态与文件名是桥层的合同，一个字都不能差**（`tools/dev-preview.mjs` 必须逐字符镜像，台子以前把 `failed` 写成 `fail`，那一态在预览台里**永远拍不到**，界面判的是 C# 的字面量）：`none / wait / ready / failed / manual`；文件名 `shot-<种子 x8 位十六进制>.png`，挂在 `coui://blueprinthubcovers/` 这个虚拟主机上（第 87 / 390 / 417 行）。

**两条路，第二条是作者点名的兜底**：
- **自动拍**：进上传视图时把镜头挪到那块地的斜俯视方位、按一个方位种子拍一张。玩家看不见这个镜头调度（拍完立刻还原）。
- **拍不成 → `manual`**：镜头**留在斜俯视位置交给玩家**，玩家自己转到满意的角度，再按界面上那颗「用这一张」（`shotmanual` → `DistrictShot.CaptureManual()`）；不想用就按「放弃」（`shotdrop`），相机立刻还给玩家。**这条态是刻意存在的**：CS2 的相机 API 不保证任何情况下都能一键构图，与其给一张糊的，不如让玩家按自己的眼睛拍。
- 图出来之后**玩家自己决定**要不要拿它当封面（那颗「用左边那张当封面」），不自动占封面。

**调度判据抽成了纯函数 `Bpc/ShotGate.NeedsShot`**（`VizGate` 的后继，语义只多一条）：`ready + 有地址 + 同一块地 + 文件还在` 四条同时成立才不重拍 —— 于是「同一块地重开表单沿用现图」「换一块地必须重拍」这两条离线就钉得住（t3 各一条）；**新增的那一条是 `manual`**：玩家正在自己拍的时候，自动路径**永远不许抢走镜头**（两条断言：`manual` 时无论其它条件如何都不发起）。采集仍走**同一条** `DistrictCapture.Run`，不另写一份。

**这条链机器测不到的部分**：拍摄与落盘全是游戏类型（`CameraSystem` / 渲染截图 / 文件 IO），只有实机能回答拍出来长什么样。预览台给一张同尺寸的替身 SVG 只为拍布局与五态切换 —— 这点在《门禁表》下面那四条里明写着，不要拿预览台的图当渲染质量的凭据。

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

## 性能红线（需求 8：不许把游戏拖慢）
另一款模组（AccessAnarchy）出过「模拟速度变慢」的事故，根因是三件事叠在一起：**每 N 步无条件重建全城** + **单线程 IJob 挂在主依赖链上** + **候选过滤太宽导致量级爆炸**。本模组照这三条立规矩：

| 规矩 | 为什么 | 现在落在哪 |
|---|---|---|
| **不进模拟步的活儿一律不占 ECS 依赖链**：没有 `OnUpdate` 覆写、没有定时器、没有每帧遍历城市 | 拖慢「模拟速度」的不是掉帧，是 `SimulationSteps` 里的成本 | 全仓库 `grep -n "OnUpdate" *.cs` 只在桥层缓存处出现 |
| **getter 每帧跑 ⇒ 值没变必须返回同一个字符串引用** | `GetterValueBinding<string>` 的 getter 每帧调，返回新串 = 每帧一次全字符串比对 | `BlueprintHubUISystem.GetState` 的 seq 缓存 + `ReferenceStringComparer` |
| **主线程不做磁盘 IO、不 parse JSON** | 一次 `ReadAllText` + 解析挂在「每次状态刷新」上：拖透明度滑条 = 上百次 | `AuthorName()` 缓存；`NicknamePending()` 读缓存；`DistrictUploadSection.OnProcess` 零分配鞋带 + (实体,环长,首顶点) 缓存；`CatalogService` 的重算挪回主线程但由 `PumpRecompute` 一次点齐 |
| **扫盘一律后台** | `GetFiles(AllDirectories)` + 排序 + 逐个删除是肉眼可见的一次卡顿 | 关面板的 `PruneTemp`、个人页的 `ProfileService`、`DetailService` 都在线程池 |
| **只在站那一屏才发那一份数据** | 列表页每帧的 JSON 不该被资产表撑胖 | `Build()` 里 `view=="detail"/"profile"` 才发；`ProfileService` 5 秒限流；`CatalogService.Refresh` 的「已加载过」判据 |
| **一张 SVG 有节点与体积双封顶** | 面貌图/封面是玩家每次点上传都可能重画的东西 | `VizSvg.kMaxNodes` + 结构层/细节层预算；t3 用一份刻意撑满所有硬闸的压力样本钉住「节点 <12000 且 <6MB」 |
| **重活不重复做** | 连点「换一幅」= 连做 N 次全量采集是需求 8 的反面 | `Bpc/VizGate` + 按区 `CaptureModel` 缓存（120 秒） |

还没做但已知的：`DistrictCapture` 的地形采样上限是 `MAX_TERRAIN_SAMPLES = 1048576`（超了自动放大步长），点击那一下是同步的，实测可能几百毫秒 —— 这一段**只能在游戏里量**，量出来慢就改成「先粗采样占位、后台补细节」，不改判据。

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
客户端不带写凭据（硬约束），公共仓库只读 CDN，所以「玩家要改东西」的每一个动作都需要一份额外的、有状态的写服务。v0.11.0 把**源码交付完成**了，位置在数据面仓库里：`blueprinthub-workshop/worker/`（`index.js` + `wrangler.toml` + `README.md` 六步部署指南 + `test.mjs` 离线自测 **249 条全绿**，不要账号不要网络）。作者按 README 那六步用自己的 Cloudflare 账号走一遍即可，代码不需要改。

| 半边 | 在哪 | 谁能写 |
|---|---|---|
| 读侧 | `catalog/` `blueprints/` `blob/` `profiles/` `stats/`，三镜像 CDN 只读分发 | 只有仓库所有者（git push） |
| **写侧** | Worker + 一个 Cloudflare KV 命名空间 | 任何玩家（`POST /write`），但只能改**自己名下**的记录（按平台用户派生的 `authorId` 鉴权） |

写侧管的四件事（客户端 `Workshop/WorkshopWrite.cs` 是唯一入口，命令形状 `kind|json`）：**点赞**（存全部点赞者 id 列表，不是存一个数 ⇒ 「每人一次」在服务端成立；`LIKE_DUP` / `UNLIKE_NOTYET` 都回 `ok:true` 级别的语气）、**评论**（发/回/赞/删，删是软删保骨架）、**署名**、**作者下架自己发布的蓝图**（`DEL_DENIED` 挡住非作者）。回包只给 slug，句子在客户端词典里 —— `tools/check-copy.mjs` 的 `[2a]` 段双向对 Worker README 那张 16 行表，**名字漂了门禁就红**。

配套的搬运器也在数据面仓库：`blueprinthub-workshop/tools/apply-worker.mjs`（作者本机 cron，把 KV 里「已送达」的结果合并回仓库；客户端新增「已送达 / 已排队 / 已发布」三态的依据就是它）。

**没部署时界面上是什么样（这是设计，不是缺陷）**：`state.writeOn=false` ⇒ 点赞那颗、评论那一整块、个人页「我发布的」的下架那颗**全都不出现**（判据只在前端看 `writeOn` 这一个开关）。理由有两条叠在一起：作者定案「部署前不给玩家看半成品」，和 0.8.0 那条纪律「拿不到真数就不摆个假数」。

**客户端这边永远不碰仓库写凭据**（硬约束不松），Worker 密钥只在服务端。客户端唯一的开关是一个本地小文件：`ModsData\BlueprintHub/write-config.json` 里写 `{ "worker": "https://…" }`（`WorkshopWrite.LoadConfig` 装载时读一次，不在每帧路径上；**只接受 https**，不是 https 就忽略并 warn —— 玩家的平台 id 派生值不能走明文）。文件不存在 / JSON 坏 / 那一格空 = 「没部署」，安静地什么都不做；想临时关掉把文件改名成 `.off` 即可，不用卸模组。
