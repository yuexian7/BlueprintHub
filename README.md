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
tools/       check-copy · check-css · check-classes · **check-glyphs（字体 cmap 逐字符）** · emit-css · dev-preview · verify-ui · shot · seed-dev-catalog
scripts/     ingest-draft.mjs 草稿投递 · pull-live.mjs 线上核对 · publish.mjs 推模组
tests/t3/    离线回归壳：与 Bpc/ 共用同一份源码，不写桩不复制；`-- --draft <目录>` 用真编码链造一张草稿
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
node tools/verify-ui.mjs      # 交互后状态：121 条 DOM 断言（先起 dev-preview）
```

数据面（改契约时要跑）：`cd blueprinthub-workshop && npm ci && npm run check`。

**发布（只有作者本人执行）**
- **红线：`Properties/PublishConfiguration.xml` 的 `<ModId Value="162361">` 绝不能丢** —— 丢了发布器会当首发重新 `Publish`，线上造出重复条目。之后一律走 `node scripts/publish.mjs --new-version`（publish.mjs 有硬闸：ModId 非空时拒绝再 Publish）。
- **流程一句话**：发布前先 `node scripts/pull-live.mjs` 把线上数据拉下来核对、同步到本地（**不直接动线上数据**），有出入以线上为准写回 xml —— 发布文案的真值就是它的 `ChangeLog` —— 然后再推新版。
- 访问控制照旧：Private，匿名打 `api.paradox-interactive.com/mods?modId=162361` 回 **403 "User does not have access to this mod"**（= 条目在、且是 Private），测试者由作者加白。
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
| `Game.Simulation.WaterSystem` **没有只读的水面高度入口**（只有材质参数），水面高度在 GPU 侧缓冲 ⇒ "真实水面"拿不到，只能按地形推断 | `research/dumps-apply/fullasm/Game.Simulation/WaterSystem.cs` |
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
| 读侧算术与判据 | `dotnet run --project tests/t3 -c Release` | 428 条：解析 / 排序 / 分页 / 量化 / 桥层键名 / 地形晕渲 / BPC1 编解码 / 套用计划 / **面貌图渲染（含等距与透视投影几何、区界裁剪、节点与体积封顶、同种子逐字节）** / **登录态真值表 16 格** / **面貌图调度** / **选图白名单与封顶**；同一份 `Bpc/*.cs` 两边编，不写桩 |
| 端到端投递 | `dotnet run --project tests/t3 -c Release -- --draft <目录>` → `BLUEPRINTHUB_WORKSHOP=<仓库副本> BPH_STATE=<state 副本> node scripts/ingest-draft.mjs <该目录>`（只发署名：加 `--profile-only`） | 用**真的**编码链造一张草稿，再走 ingest + 工坊 builder：格式一改这条就会红。署名档脏了必须「跳过且不消费」（`--profile-only` 下退出码 1） |
| 文案 | `node tools/check-copy.mjs` | 12 份表键集一致（191 × 12）、没有裸 slug、没有硬编码句子、占位符白名单、CAT_/DESC_/SORT_ 与 id 表对得上、三处版本号一致、每条 toast 有词条且不带占位符 |
| 字形 | `node tools/check-glyphs.mjs` | 玩家可见文案的**每一个非 ASCII 字符**都在游戏 UI 那 17 份 ttf 的 cmap 里 —— 查不到就是实机方块（需求 9）。`--probe=→▾✓` 可以手查单个字符 |
| CSS | `node tools/check-css.mjs` | Cohtml 吃不下的一切写法（shorthand 里的 `var()`、逗号兜底、data URI、未支持属性、token 白名单） |
| 类名对账 | `node tools/check-classes.mjs` | `styles.ts` 里定义的每个 `.bph-*` 都被某个 `.tsx` 用到、每个用到的类都在 CSS 里有定义 |
| 交互后状态 | `node tools/dev-preview.mjs &` 然后 `node tools/verify-ui.mjs` | 121 条 DOM 断言：区面板那一排四种态、下拉互斥与点外面收起、四档面积、**资源管理器多选（含 7 张封顶与失败兜底）**、套用五态、个人页、昵称链、**切语言时玩家数据原样不动**、关面板再开不丢表单、**同一块地重开不换面貌图 / 换区才重画**、**名称跟随区且改过就不再跟**、**一排正好 4 张（几何实测）** |
| 实拍 | `node tools/shot.mjs` | 52 屏状态出图（`?act=` 驱动页面自己点）—— 布局这一类问题 DOM 断言看不出来，只能看图像；假蓝图由 `tools/seed-dev-catalog.mjs --yes-dev-data` 喂进**真的**工坊 builder，杜绝「开发机能跑、线上不能跑」 |

这套全绿只说明**前端、桥层、判据与数据面自洽**。机器测不到的部分仍是四处，报 bug 时请对着这四条描述现场：
① ECS 采集（区界环、路段、道具、prefab 真实尺寸）；② `InfoSectionBase` 注入与游戏的 `ActionsSection` 包装（**游戏版本一换这里就先碎**）；
③ Cohtml 的字体与 rem 基准（预览台是浏览器，不是 Cohtml）；④ **套用的落库与 Windows 原生文件对话框** —— 前者要看 `ApplyTool` 是否真的接受这些定义（界面上计划/完成/跳过三个数就是为这一步准备的）；后者用 `System.Windows.Forms.OpenFileDialog` 在主线程弹出，它在零售版里画不画得出来只有实机能回答 —— 点不开就是一句 `SHOT_FAIL`，表单其余部分不受影响，日志里会有 `文件对话框:` 那一行。

## 版本状态与本轮修订

**0.10.0 已发到线上，AccessLevel 仍是 Private**（ModId **162361**，发布物快照 `releases/0.10.0/`）｜本机 Mods 目录同一版｜**实机一条都还没验**（见下面《验证台账》）。发布文案的真值就是 `Properties/PublishConfiguration.xml` 的 `ChangeLog`（只装当前版本，理由见机器事实表那条）；本轮的完整计划与三条审查记录已冻结进 `docs/history/开发计划-v0.10.0.md`。

**本轮做完的（作者 2026-10-12 的 R8~R16 + 三轮审查遗留）**：

- **R8 列表右边空一截**：面板 1300→**1520rem**、卡片左右 margin 6→5rem。根因不是"间距没调"而是**纸面算术漏了滚动条那 15rem**（见机器事实表那条）；zh 两份 `TILE_HINT` 里那个写成文字的字面 `\u3000` 换成 ` · `。凭据：`verify-ui` 的 `geom:.bph-grid` 实测 `perRow=4 width=1288`。
- **R9 界面整修**：新增 `tools/check-glyphs.mjs`（字形门禁，见上）；排序词条里的 `→` 整条撤掉改 `A-Z`（24 处）；输入框/搜索框/下拉按钮高度统一 34rem；功能区下拉不再独占一排，并进「规格」那一格。**作者点名的「文字方块」按判据撤到两条**：文案逐字符过 cmap + 两张 SVG 里不再出现任何玩家文本。
- **R10 名称跟随区**：`UploadService.FormNameTouched` + `ApplyDistrictName` —— 新建时名字默认=区名、换区跟着换，玩家输入过一次就**永久停止跟随**（本张表单内）。三条断言钉着（verify-ui）。
- **R11 退出登录没真的退出**：判据抽成 `Bpc/LoginGate.Decide` 四格真值表（t3 把 16 种组合全钉了一遍），根因是 0.5.0 那条 `userName` 兜底在登出后仍把状态钉成 true；`AccountKit.SignOut()` 走平台，日志一行「账号状态：已登录（平台=1 有名=1 曾登录=1 已点退出=0）」留作实机凭据。
- **R12 从 Windows 资源管理器选图**：`Platform/NativeOpenDialog`（`OpenFileDialog` 多选 + 过滤器 + `RestoreDirectory` 不改游戏 CWD）+ `Bpc/ShotPickKit`（白名单→去重→封顶，判据进 t3）；上限 6→**7 张**（= schema `screenshots.maxItems`，封面走 `meta.cover` 不占槽）；0.9.0 那套面板内截图选择器整条撤下（`Workshop/ShotPicker.cs` 删除、84 条 `SHOT_PICKER_*` 词条随之删除）。
- **R13 详情页那颗「已下载的蓝图」点不进去**：根因是它发 `cmd("lib")` 而 `ToggleLibrary` 只切数据源不改视图 —— 新增 `libgo` 命令，从详情页进时**落到列表页并打开本机库**；左栏那颗保持"来回切"的语义。
- **R14 渲染范式升级**：`Bpc/VizSvg.cs` 重写 —— ①地形从体素改**连续网格**（四角各取高程、法线明暗、色带插值）；②楼的**真实占地与楼高**（采集侧读 prefab 的 `ObjectGeometryData.m_Size`）；③正交等距 → **真透视相机**（俯角 55°、四象限偏航由种子定）；④质感（按真实占地数出来的亮窗、女儿墙、楼底假 AO、远景雾化）；⑤道路从线变**贴地爬坡的带**（主路/支路两档宽度）。遮挡改成**分层带**排序（见机器事实表）。**水面推断整条关掉**（`kDrawWater=false`）：洼地是猜的，而猜出来的湖上站着一排排楼，比没水更像假图 —— 代码留着，拿到真实水体再打开。
- **R15 面貌图不自动重渲染**：判据抽成 `Bpc/VizGate`；`DistrictViz.Ensure` 只在「没有图 / 换了区 / 玩家点换一幅」时发起，同一块地重开表单沿用现图；**B3** 按区缓存 `CaptureModel`（键 = 实体+环长+首点，120 秒），连点「换一幅」只换种子重画 SVG，不再重跑采集。
- **B4**：`DistrictViz` 全部写（含 `Shutdown`）进同一把锁，`Version` 改 `volatile`。**C4**：`CatalogService` 状态字段 volatile + 写序固定，重算挪回主线程（`PumpRecompute`）。**C5** dev 目录前缀补分隔符；**C6** `Reset()` 删旧封面；**C7** `PruneDrafts` 先取时间数组再排；**C10** `RenumberThumbs` 逐条 try + 冲突先删后移；**C11** 镜像探路 `Interlocked` 占位防双探；**C12** 全库唯一一处 sync-over-async 就地写明为什么允许。**C8**：下面《卸载安全》那条假断言已改写。**C9**：`BlueprintHub_Avatar.svg` 已从包里删掉（部署目录实测只剩 `BlueprintHub_Glyph.svg`）。

**验证台账**

- **已验证（离线）**：t3 428 / verify-ui 121 / check-copy / check-css / check-classes / check-glyphs 全绿；`dotnet build -c Release` 0 警告 0 错误；部署包内容核对（.css 在、只剩一张随包 svg）；面貌图四张样张人眼复核（`%TEMP%\BlueprintHub\t3\viz-*.svg`）。
- **未验证（要实机）**：① 原生文件对话框在零售版能否弹出并多选；② 登出/重登的真实平台行为（判据已按真值表实现，但 `SignOut()` 之后 `userName` 到底还有没有值只有实机知道）；③ 套用链落库与撤销；④ `InfoSectionBase` 与 `ActionsSection` 包装在当前游戏版本上仍挂得上；⑤ 新面貌图在 Cohtml 的 SVG 栅格化器里画不画得出来（预览台是 Chrome）；⑥ 1520rem 面板在 1080p 之外的分辨率上是否挤。
- **已知限制（不做高风险改动的结果）**：地形高度与区界不套用；水面不画；蓝图上传仍需作者本机 `ingest-draft` 一步；昵称秒级发布与套用计数回传卡在《投递与计数》那节的 B/C 方案；区界外的地皮会露出一格宽的边（地形按整格裁剪）。

**待办（按价值排序）**

1. **批次 D 实机验收**（R16）：按《CS2 Mod Dev》§9 六步走一遍清单 —— 套用（三个数 + 撤销）、上架链（草稿→ingest→catalog→面板可见）、登出/重登、多选上传、区面板那一排、哨兵四行。
2. 面貌图：拿到真实水体（或玩家标注）后打开 `kDrawWater`；区界边缘按多边形裁剪掉那一格外露。
3. 中转写服务部署（要作者给账号 + 仓库级 secret token）—— 上线之前，投递与计数都还是"作者本机一步"。
4. 采集耗时实测（`DistrictCapture` 的 `MAX_TERRAIN_SAMPLES`，慢就改「先粗采样占位、后台补细节」）。
5. 12 语言实机抽查一轮（德/俄/日的长句会不会挤掉顶栏标签）。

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

## 下载量与套用计数（0.8.0：点赞整条撤了）
**删掉的东西**：卡片上的心、详情页那一行、`like` 命令，以及 `state/votes.json` 里 likes 那半边账（现在只剩 `state/applies.json` 一份）。理由：需求要的是「点赞实时」，而这条路在本架构里做不到 —— 客户端没有写公共仓库的凭据，所以那颗心能数到的永远只有玩家自己那一下。**做不到实时就不摆按钮**。

**留下的那一个数** = 套用次数，两笔账相加，边界不同，别混着讲：

| 来源 | 谁能看到 | 怎么涨 | 跨不跨机器 |
|---|---|---|---|
| 工坊 `stats/<作者键>/<bpId>.json` 的 `downloads` | 所有玩家 | 只有作者搬运时写；客户端不写 | 是（这就是公共那一份） |
| 本机 `ApplyLedger`（`state/applies.json`） | 只有这台机器的玩家 | 每真的套一次 +1 | 否，永不出机器 |

界面上没有任何「点一下 +1」的交互（verify-ui 有断言钉着）；热度排序只剩 downloads 一个来源，老索引里若还留着 `hotWeights.likes` 一律忽略（t3 有断言）。**要让公共那份真的涨**只有两条路，都归作者拍板：B 计数回传 + 作者合并（零凭据、半自动）；C 中转写服务（全自动，代价是把写权限放到公开端点后面）。现在做的是 A：本机那份账是真的，公共那份不假装。

## 套用这条链怎么跑（0.8.0 需求 11）
**为什么不自己写实体**：CS2 里一条路 = node/edge/lane/segment/geometry/composition 十几张表，一栋楼 = object/building/instance/lot/spawn 一整套，还要连电网水路、进存档、算维护费。手写必然做出「看得见但存档里没有」或「存档里有但模拟不认」的东西 —— 需求要的是**真的落进存档**，所以模组只做一件事：**把蓝图换算成计划表，逐帧交给游戏自己的建造管线**。

三段分工（`Workshop/ApplyService.cs` = 计划与状态，`Systems/Apply/BlueprintHubApplySystem.cs` = 投喂）：

1. **计划层（后台线程）**：取回内容包 → 解 BPC → 以「玩家当前选中的那块地」的中心重锚坐标 → 出计划表。这一段不碰 ECS（唯一碰的地方是记一个锚点 Entity）。没选中任何地就不给套，界面写 `APPLY_NEEDS_ANCHOR`。
2. **投喂层（游戏工具阶段）**：按游戏自己的时序建**定义实体**（`CreationDefinition` + 一个几何组件 + `Updated`），`Generate*System` 在 Modification1/2 把定义变成 `Temp` 预览，然后我们自己调一次 `UpdateSystem.Update(SystemUpdatePhase.ApplyTool)`（FACT：官方工具自己就是这么调的），`Apply*System` 把预览**就地**变真实体（实体 id 不变）—— 与玩家按下「确认建造」跑的是同一批系统，所以路口合并、车道、花费、存档序列化全都自动成立。**为什么不注册成 `ToolBaseSystem`**：它按类名绑输入动作，模组往 `ToolSystem.tools` 塞新工具要么抢按键、要么拿到 null ProxyAction，而 `applyMode` 是 `protected set`。
3. **结算层**：`Created` 组件被 `CleanUpSystem` 摘掉之前抢先快照成撤销表，「撤销这次套用」把这些实体逐帧交回游戏的拆除路径。计划数 / 投喂数 / `Warning` 数三个都上报到界面，投喂完一个实体都没有则报 `rejected`（那句「放下了」绝不替游戏撒谎）。

**四条钉死的边界**：每帧预算 `PER_FRAME = 600` 条定义（投完才进结算，且每帧开头先 `DestroyBatch()`，否则同一栋楼放两次）；**地形与区界不投**（`TerrainToolSystem` 的预览是跟鼠标走的笔刷圈，没有入口接受外部高程图；区界投下去会顶掉玩家自己画的行政边界 —— 计划里计入 skipped 并用 `APPLY_SKIP_TERRAIN` 明说）；**钱**：ApplyTool 前抄一份 `PlayerMoney`，之后把这次扣掉的差额原样加回去（不花建造费，但放下去之后的维护费仍由游戏照常算），异常路径也必须先 `RestoreMoney()` 再 `Fail()`；**卸载**：`Shutdown()` 把在飞的定义收干净，路径不抛。

详情页那张地形晕渲是同一份数据的读侧解释（`Bpc/TerrainKit.cs`：解出高差网格 → 降采样 24×24 → 西北光 Lambert 着色），纯函数、t3 钉死；地形节超过 512 KB 不下载，界面写「超过预览上限，略过」，不拿一张空图冒充预览。

## 3D 面貌图（v0.10.0 的新渲染）
上传视图左边那块 845×520 的大图 = 所选市辖区的**透视 3D 面貌**：连续地形网格 + 真实路网走向（含贝塞尔）+ 真实位置/占地/楼高的建筑。形状与细节刻意不追求精确（需求原话），要的是一眼看出这块地长什么样。

**为什么渲染放 C# 而不是 Cohtml**：左边预览和封面**必须是同一份字节**，否则「和 3D 面貌图一样」就变成「再画一次 hoping 它一样」。`Workshop/DistrictViz` 把 `Bpc/VizSvg` 渲染出的一张 SVG 落进已挂成虚拟主机的 `%TEMP%\BlueprintHub\`，**同一个 URL** 同时喂给 `<img>` 和那颗封面按钮。顺带画图整段跑在后台线程，Cohtml 主线程一帧都不占。

**种子只驱动表现层**：相机方位（45° 的四个象限）、楼的视觉高度兜底、光照方向 —— 真数据一个字不改，所以同一块地每次点长得不一样，但仍然是「这块地」。

**调度（R15 + B3）**：点上传按钮那一帧只改状态；`Ensure` 用 `Bpc/VizGate.NeedsImage` 判「要不要重画」（ready + 同一块地 + 文件还在 ⇒ 不重画）；真要重画时 `NeedsRecapture` 决定要不要重跑采集（同区 + 缓存命中 + 120 秒内 ⇒ 只换种子重画 SVG）。采集走的是**同一条** `DistrictCapture.Run`，不另写一份。

**四个渲染决定，都属于「编译得过、门禁也绿、只有看图才发现」那一类**：
1. **楼高真实优先，读不到才退回视觉算法**（按种子的像素高度）—— 地形比例尺若按「最大高差铺满画布」反推，一片几乎全平的地会得到上百 px/m，按米给的楼会被放大成针；所以 `Fit` 先把比例尺夹在 `[kMinPxPerM, kMaxPxPerM]`，且真实值再离谱也有两道夹（负数与 >10000m 当没填）。
2. **点在多边形内的除数不能用 `Math.Max(eps, dz)` 夹** —— 那会把所有负的 dz 顶成 `+eps`，区界有一半的边 z 递减，那些交点全算错、内外判反，地形被啃掉一块块。必须 `Math.Abs(dz) < eps` 单独判掉水平边。
3. **遮挡按分层带，不按"单个图元的最近点"** —— 见机器事实表那条（样张里那一排压在楼上的灰木板就是反例）。
4. **图里不写任何玩家文本** —— 见机器事实表那条（`<img>` 的 SVG 用泛称字体，中文没有凭据）。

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

## 投递与计数接上免费中转写服务（0.9.0 需求 6 的方案，未部署）
客户端不带写凭据（硬约束），公共仓库只读 CDN，所以**直接上传在纯静态数据面上不存在** —— 需要一个有状态的写服务端。方案（已定稿，卡在账号资产上）：
- **读**（浏览/详情/下载）：保持现在的三个免费 CDN 镜像，零成本、可扩到上万玩家。
- **写**（上传/署名/计数）：一条免费的 serverless 写通道 —— Cloudflare Worker + KV/R2 队列。玩家上传 = 发一个只读快照给 Worker，Worker 存进 R2 队列并回「已送达」；后台 cron 定时把队列**批量合并**成一次仓库提交、跑 `build-catalog.mjs` 重建索引，再推回工坊仓库。GitHub API 配额与重建成本因此与玩家数量解耦。
- 客户端新增「已送达 / 已排队 / 已发布」三态：送出即反馈，作者合并后才显示「已发布」。
- 代价：需要一个公开写端点 → 必须配配额/限流/封禁与内容审核；端点密钥放服务端，客户端仍只拿只读公钥。
- **部署需要作者提供**：一个免费 Worker 账号 + 一把仓库级 secret token（只放服务端，绝不进客户端）。
