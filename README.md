# Blueprint Hub（蓝图工坊）· 都市天际线2 模组

把一块**市辖区级别的布局**（道路、地形、建筑、设施、功能区）导出成「蓝图」分享到工坊，也能把别人的蓝图套进自己的地图。

**工作原理（一句话版）**：蓝图不是存档、不是资产包，而是**配方** —— 上传时把区域内的实体裁成五节自定义二进制（terrain / nets / objects / zones / areas）加一份 `meta.json` 清单；套用时按中心点与相对高程在目标地图上**造出普通游戏实体**，之后那张地图归游戏自己管。

- 工坊数据面（公开只读）：<https://github.com/yuexian7/blueprinthub-workshop>
- 读侧地址：冷启动三镜像**并发探一次取最快**（Pages / raw / jsDelivr），之后失败按序降级；内容寻址的 blob 在任何镜像都能自校验

## 安装
1. Paradox Mods 订阅（当前为 Private，测试者由作者加白）；或
2. 本地：`dotnet build -c Release` 后自动部署到 `%LOCALLOW%\Colossal Order\Cities Skylines II\Mods\BlueprintHub\`

## 设置项（游戏选项 → 模组）
| 项 | 默认 | 说明 |
|---|---|---|
| 面板透明度 | 100% | 0~100%，1% 一档；调的是面板**背景**，卡片与文字不受影响（0.4.0 把默认从 80% 提到 90%，0.7.0 起默认 100%） |
| 打开 / 关闭蓝图工坊 | 未绑定 | 默认空，由玩家自己设；左上角那颗按钮常驻可用 |
| 关于 | — | 版本 / 作者 yuexian / Ko-fi / 论坛 / RAINBOW 官网 |

> 0.2.0 那次「透明度完全没生效」的根因与修法写在 `Setting.cs` 的滑条注释里：框架给 FloatSlider 的
> `min/max/step` 是**原样**交给界面的，只有值会乘 `scalarMultiplier` —— 量程写成了内部刻度，滑块就落在量程外，
> 拖到哪都被下限夹住。现在与游戏自己的 `InterfaceSettings.interfaceTransparency` 逐字段一致。

## 构建
```bash
npm --prefix UI ci && npm --prefix UI run build   # 前端：UI/dist/BlueprintHub.mjs（改 UI/src 后要重跑）
dotnet build -c Release                           # 模组：0 错误；后处理补三平台桩，并把 .mjs + mod.json + images/ 一起部署
dotnet run --project tests/t3 -c Release          # 离线 T3：纯逻辑断言（零游戏 DLL、零网络）
node tools/check-copy.mjs                         # 文案门禁：三份词条表键集一致 + 前端零硬编码文案
node tools/check-css.mjs                          # CSS 门禁：Cohtml 吃不下的写法一律拦下（R1~R7，见文件头）
node tools/dev-preview.mjs &                       # 预览台（默认 8765，被占会顺延并把实际地址打在日志里）
node tools/verify-ui.mjs                          # 交互后状态的 DOM 断言（下拉互斥、上传四态、词条没漏…）
node tools/shot.mjs                               # 同一批状态实拍成 PNG，给人眼复核布局
```
数据面（改契约时要跑）：
```bash
cd ../blueprinthub-workshop && npm ci && npm run check     # 校验；npm run build 重建 catalog
```

## 面板里的数据从哪来（0.3.0 起没有内置模板）
面板**只显示工坊里的真蓝图**。工坊是空库时面板就是空态，这是正常状态，不是坏了 —— 测试蓝图由作者自己在游戏里对着市辖区点「上传蓝图」导出（0.4.0 起这条通了：草稿箱 → `scripts/ingest-draft.mjs` → 工坊）。
开发期想造一批假条目只为拍布局，两条路，都必须显式表态：
```bash
node tools/seed-dev-catalog.mjs --yes-dev-data    # 往 workshop 灌假蓝图 → 跑真 builder → 产物落本机 dev 覆盖目录
node tools/seed-dev-catalog.mjs --clean           # 删掉覆盖，回到真实三镜像
node tools/dev-preview.mjs                        # 不起游戏、不写任何仓库：预览台 ?demo=15
```
覆盖目录 = `%LOCALLOW%\Colossal Order\Cities Skylines II\ModsData\BlueprintHub\dev-catalog\`，
只有本机有该目录时生效，玩家机器上不存在；生效时面板顶栏会挂 `测试数据` 标签，日志里也会播报一次。

## 目录
```
Bpc/         纯逻辑：JSON、分类/面积档/排序/相关度/镜像轮转/失败分类/质心/相对高程/ID/词条键 + 采集模型与 BPC1 编码/元数据/封面 —— 一个游戏类型都不碰，可离线测
Workshop/    浏览态（拉 index → 拉分页 → 本地筛选排序分页 → 封面预热 → 本机去重计数）+ 采集（DistrictCapture）+ 出草稿（UploadService）
Platform/    数据面客户端（复用 HttpClient、12s 超时、三镜像并发探路、哈希复核）、本地目录口径、本机身份、账号态（只读官方登录，不存任何凭据）
Systems/UI/  Cohtml 桥：一条 GetState（C# 是唯一真值源）+ 一条 Cmd（前端只回报动作）；市辖区面板条目（InfoSectionBase）
UI/          React + webpack 面板源码（入口方块 = 原版 FloatingButton + 随包 images/*.svg 图案）
Locale.cs    全部玩家可见文案：选项页 + 面板 82 条 × zh-HANS / zh-HANT / en-US，其余 9 个官方语言回退 en
tools/       check-copy · check-css · dev-preview 预览台 · verify-ui DOM 断言 · shot 实拍 · seed-dev-catalog 开发覆盖
scripts/     ingest-draft.mjs 草稿投递 · pull-live.mjs 线上核对 · publish.mjs 推模组
tests/t3/    离线回归壳：与 Bpc/ 共用同一份源码，不写桩不复制；`-- --draft <目录>` 用真编码链造一张草稿
(同级仓库) ../blueprinthub-workshop/   公共数据面：schema、catalog 生成器、容量与限速实据
research/    反编译与取证产物（不进 git、不编进产物）
```

## 左上角那颗入口方块为什么长这样（0.3.1 重写）
0.3.0 的实机反馈是两条：「只有白底」和「和 Road Builder / Write Everywhere 叠在一起」。两条同一个根因 —— 我没按游戏自己的做法来：

1. **位置本来就是自动排的，不需要模组算。** `GameTopLeft` 这个槽位背后的容器是
   `.info-menu-layout_E8i{position:absolute;top:10rem;left:10rem;display:flex}`，并且
   `.info-menu-layout_E8i>*{margin:0 6rem 6rem 0}` —— 游戏自己那颗信息面板方块和所有模组的方块都是这一行的 flex 子项，
   间距由这条 margin 给。已上架的 Road Builder / Write Everywhere 里**没有任何一个**算过 left/offset（15 个用 GameTopLeft 的模组 bundle 全扫过）。
   我这边会叠，是因为方块里塞了一个 `width:100%;height:100%` 的涂色 `<span>`，而 flex 子项默认可伸可缩 —— 撑破以后就压到邻居身上。
   现在：外层 `.bph-toggle` 只负责 `position:relative;flex:0 0 auto`（占位、不伸不缩），尺寸由官方 `.button_ke4` 决定。
2. **图案交给官方组件画，路径用真文件。** 官方 `Button` 的 `variant="floating"` 映射到 theme `{button:"button_ke4",icon:"icon_be5"}`，
   且有 `src` 时它自己渲染 `<img class=icon_be5 onError=缺图占位>`（`tinted` 才上 mask）。
   0.3.0 用的是 `mask-image:url("data:image/svg+xml,...")` + `background-color:#fff` 的空 span：
   Cohtml 不吃 data URI 的 mask（官方整份 index.css / index.js 里 data URI **0 次**，mask 全是 `url(Media/...svg)` 文件路径），
   mask 一失效，剩下的就是一整块实心白方 —— 玩家看到的「白底」就是这个。
   现在图案是随包发布的 `UI/images/BlueprintHub_Glyph.svg`（白色描边的区划图），引用写 `coui://ui-mods/images/...`；
   模组包根就是 `ui-mods` 宿主（FACT：`ModManager.InitializeUIModules` 对每个模组 `AddHostLocation("ui-mods", 资产目录)`）。
   csproj 会硬检查这个 svg 在不在，`scripts/publish.mjs` 会把 `images/` 一起打进内容包（漏了它 = 线上版本只剩蓝底）。
3. **面板"丑"是同一条规则的连带结果**：`border:1rem solid var(--x,兜底)`、`background:var(--x,兜底)` 这类
   「shorthand + var()」Cohtml 直接整条丢弃，所以 0.3.0 的卡片描边、类别选中底色、当前页码高亮**根本没画出来**。
   这条连同其它几条钉成了 `tools/check-css.mjs`，规则出处写在文件头。

## 闪退怎么归因（别猜，看 dump）
`%LOCALLOW%\Colossal Order\Cities Skylines II\.cache\backtrace\crashpad\reports\*.dmp` 是游戏的 crashpad 落盘处，
一个 dmp 一次事件（`metadata` 里还带着上传回执）。minidump 可以自己解析：
stream 6 = 异常记录（`code` 在 +8、`ExceptionAddress` 在 +24、参数从 +32 起），stream 4 = 模块表（本机实测 stride 108，
`base` 在 +0、`size` 在 +8、`nameRVA` 在 +20，UTF-16 串），拿地址去模块区间里查就得到「崩在哪个 dll + 偏移」。
`0xc0000005` 是真访问违例；`0x0517a7ed` 是 CLR 的托管异常 / ANR 上报（`ANRException: Blocked thread detected.` = 主线程卡住被看门狗记一笔），
不是同一种事。2026-09-28 那六条记录里三条真崩溃全部落在游戏自己的 `Cities2_Data\Plugins\x86_64\lib_burst_generated.dll + 0x164e3ea`。

## 文案为什么绕一大圈（需求 4 的架构决定）
桥层 JSON 里**没有任何成品句子**，只有词条 slug 与数字；句子在游戏本地化词典里（`Locale.BuildPanelMap` 注册 12 个语言），
前端用 `cs2/l10n` 的 `useLocalization().translate(key, fallback)` 取词。三个理由：
1. 键形如 `Options.BLUEPRINT_HUB.<SLUG>[BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.<SLUG>]`，
   BridgeTheLanguageGap 会把 identifier 命中模组 setting.id 的词条归入「模组选项及说明」→ 玩家侧十种语言由它机翻，我们不必自己交。
2. 前端硬编码中文 = 翻不动（TrafficToolEssentials 的面板就是这个毛病），所以 `tools/check-copy.mjs` 直接把这条钉成门禁。
3. `useLocalization()` 返回的是 `{translate, unitSettings}` 而**不是**扁平词典（游戏 UI bundle 里 `dc()` 的实现）——
   按 `bag[key]` 取值取不到东西，这个坑在兄弟模组的旧写法里踩过一次。

## 兼容性
零 Harmony：不与任何模组抢补丁、不引入共享 `0Harmony.dll` 的版本抢占问题。0.4.0 把市辖区面板那颗上传按钮也做成了零侵入（继承 `InfoSectionBase` + `AddBottomSection`，见下面的 FACT 行），所以整支模组仍然没有 Harmony 依赖 —— 游戏大版本改了内部实现，最坏结果是那颗按钮不出现，而主面板会显示兜底入口（`hooks.districtSection` 报假阳性这件事已被 `cmd("hookok")` 堵掉）。

## 已定死的机器事实（细节别靠记忆）
| 结论 | 证据 |
|---|---|
| `UISystemBase.AddUpdateBinding` 存在，`OnUpdate` 主线程逐个 `Update()` | `ilspycmd Game.dll -t Game.UI.UISystemBase` |
| `GetterValueBinding.Update()` 只在视图 active 时调 getter，值不变不推 JS | `research/UIBinding/Colossal.UI.Binding.decompiled.cs:2291` |
| `CallBinding` 走 `view.BindCall`，`TriggerBinding` 走 `RegisterForEvent` | 同文件 :639 / :1997 |
| `AddHostLocation(host, path, shouldWatch=true, priority=0)` | `ilspycmd Colossal.UI.dll -t Colossal.UI.UISystem` :259 |
| 前端可用槽位：Menu / Editor / Game / GameTopLeft / GameTopRight / GameBottomRight / UniversalModMenu（**没有** GameBottomLeft）；`append(target, comp, index?)` 支持第三个索引参数 | 官方模板 `Content/Game/.ModdingToolchain/npx-create-csii-ui-mod/template/types/modding.d.ts` |
| `GameTopLeft` 的容器 = `.info-menu-layout_E8i{position:absolute;top:10rem;left:10rem;display:flex}` + `>*{margin:0 6rem 6rem 0}`：这一排自动排，模组不该自己算 left | `Cities2_Data/Content/Game/UI/index.css`（偏移 ≈380441） |
| `Button` 的合法 variant = flat / primary / round / menu / icon / **floating** / text / default；floating → theme `{button:"button_ke4",icon:"icon_be5"}`；`cs2/ui` 另导出 `FloatingButton`、`Icon`、`Panel`、`PanelSection`、`Portal`、`Scrollable`、`Dropdown` | `index.js` 映射表 @713141 + 官方模板 `types/ui.d.ts` |
| 官方 Button 有 `src` 时自己渲染 `<img class=icon onError=缺图占位>`，`tinted` 才走 TintedIcon（div + `mask-image`） | `index.js` @634027（icon-button.tsx 的 `$b`） |
| Cohtml 2.2.1.3：**shorthand 里不能用 `var()`**（官方 `background:<var>` 仅 1 处，每次开机都被打警告并整条丢弃；`border:<var>` 0 处）；**`var()` 的逗号兜底解析不了**（把 `normalTextColor,#F0FBFF` 整串当变量名）；不认 `object-fit` / `outline` / `word-wrap` / `text-rendering` / `:focus-within` / `:first-of-type`；mask 只吃能加载的资源 URL（官方 data URI 0 次、`-webkit-mask*` 0 次、`mask-image` 26 次） | 官方 index.css 全文统计 + 本机 `Logs/UI.log` 实机警告 |
| 官方 token 里**没有** `--normalBorderColor`（0.3.0 用了它 → 边框一条都不生效）；有 `--stroke1/2`、`--gap2`（px 刻度）、`--selectedColor:#1e83aa`、`--accentColorNormal` 三套主题值（蓝 / 深蓝 / 橙） | 同一份 index.css 逐条 grep |
| `RegisterInOptionsUI` 只在世界为 null 时失败，且对模组是 `void`（静默） | `decompiled/Game/Settings/Setting.cs:179`、`Game/Modding/ModSetting.cs:46` |
| `PlatformManager.instance.userSpecificPath` 平台未就绪时为 null | `research/api-PlatformManager.txt:200` |
| `Colossal.UI.Binding` 里也有 `JsonWriter`（与自写的那个撞名） | 编译期 CS0104 实录 |
| 游戏 Managed 里**没有** `Colossal.Json.dll`，只有 `Newtonsoft.Json.dll` | 列目录实测 |
| FloatSlider：`getter = property × scalarMultiplier`、`setter = property = ui ÷ scalarMultiplier`，而 `min/max/step` 原样交给界面 | `decompiled/Game/UI/Menu/AutomaticSettings.cs:1333` |
| 原版强调色 `--accentColorNormal:#4bc3f1`、文本 `--normalTextColor:#F0FBFF`、正/警/负 `#8bdb46 / #ffa42d / #e95f4a` | `Cities2_Data/Content/Game/UI/index.css` |
| `useLocalization()` → `{translate(key,fallback), unitSettings}`，不是扁平词典 | 游戏 UI bundle `index.js` 里 `dc()`（偏移 ≈433500） |
| 官方术语：District=市辖区、Zone=功能区、Prop=设施、Industrial=工业、Map Tile=区块、Sort by=排序方式、UI Transparency=UI透明度 | `ToolModeMemory/research/locale/zh_en.json`（官方语言包导出） |
| 往市辖区面板塞条目 = 继承 `Game.UI.InGame.InfoSectionBase` + `SelectedInfoUISystem.AddBottomSection(...)`（:255，底部那排就是删除键所在的 footer），**不需要 Harmony**；`InfoSectionBase.Write()` 用 `writer.TypeBegin(GetType().FullName)` 交出类型名 ⇒ 前端必须用同一个全名当键：`moduleRegistry.extend("game-ui/game/components/selected-info-panel/selected-info-sections/selected-info-sections.tsx", "selectedInfoSectionComponents", m => ({...m, "<C# 类全名>": Comp}))` | `research/dumps/Game_UI_InGame_InfoSectionBase.cs:123-140`、`Game_UI_InGame_SelectedInfoUISystem.cs:111/255`；先例：已上架的 AdvancedBuildingControl（它的 `.mjs` 里就是 `map["AdvancedBuildingControl.Systems.SIP_ABC"]`） |
| 运行时槽位有 **8** 个（含 `GameBottomLeft`）：Menu / Editor / Game / GameTopLeft / GameTopRight / GameBottomLeft / GameBottomRight / UniversalModMenu —— 官方模板的 `modding.d.ts` 少写了一个，以 bundle 为准 | 游戏 UI bundle 里 `ModdingHook` 注册表逐个数（0.4.0 复核） |
| `1u = 8m × 8m = 64 ㎡`（一个可划分单元格）；`1 地图区块 = 14336/23 = 623.3043478m` 见方 = `388508.31 ㎡ ≈ 6070.44u`（不是整数，所以界面一律写「≈」） | `ZoneUtils.CELL_SIZE=8f / CELL_AREA=64f`、`Game.Areas.MapTileSystem.LEGACY_CELL_SIZE=623.3043f`、`MapTilePurchaseSystem.kMapTileSizeModifier=1/623.3043478²` |
| 地形高度图是 `4096²` 采样铺满 `14336m` ⇒ 一个采样点 ≈ `3.5m`，**不等于 1u**；读法 `TerrainSystem.GetHeightData(true)` + `TerrainUtils.SampleHeight` | `research/dumps/`（TerrainHeightData / TerrainSystem） |
| 采集没有 manager：区域边界 = `DynamicBuffer<Game.Areas.Node>`，四类四叉树 = `Game.{Net,Objects,Zones,Areas}.SearchSystem.Get*SearchTree()`，用法照 ZoneSnapper 的 `WorldSampler.cs`（`deps.Complete()` → `AddNetSearchTreeReader` → `tree.Iterate(ref gather)`），迭代器必须同时实现 `INativeQuadTreeIterator` 与 `IUnsafeQuadTreeIterator` | `research/dumps/`、ZoneSnapper 源码 |
| 玩家的 SteamID64 **拿不到**：PSI 只暴露 `Social.DisplayName`。所以 `authorId = sha256(userSpecificPath / 设备号)` 前 16 位十六进制，`bpId = b<GUID>-<authorId>` —— 不把账号号编进公开仓库每张 meta.json | `research/PdxSdkPlatform.cs`、`Bpc/BlueprintId.cs` |

## 上传这条链怎么跑（0.4.0）
游戏里点「生成蓝图」到「工坊里能看到」一共四步，**跨两台机器、一个公共仓库**，中间没有任何凭据：

1. **采集**（`Workshop/DistrictCapture.cs`）：选中市辖区 → 读边界环、四类四叉树、地形相对高差、资产表；每类都有条数上限（`CaptureModel.MAX_*`），超了直接失败，并把「哪一类、多少、上限多少」交给词条 `DUPLOAD_TOO_BIG`（上限是**条目数**，不是面积）。
2. **打包**（`Bpc/BpcCodec.cs` + `MetaWriter.cs` + `CoverSvg.cs`）：五节各自编码成 `BPC1` 定长记录块，按 sha256 前 16 位内容寻址；`meta.json` 只写 schema 要求的字段，封面是一张自绘 SVG。
3. **落草稿**（`Workshop/UploadService.cs`）：写到 `ModsData/BlueprintHub/drafts/<bpId>/`，**到此为止** —— 模组不持有任何能写公共仓库的凭据（这是有意的：客户端里塞可写 token = 谁的仓库都能推）。
4. **投递**（`scripts/ingest-draft.mjs`）：作者本机把草稿搬进工坊仓库（验 bpId/authorId 形状、逐节复算哈希、拒绝草稿目录里的陌生文件、同 ID 不同内容硬失败），顺带把待发布的署名发成 `profiles/<authorId>.json`（见下一节），再跑工坊的 `tools/build-catalog.mjs` 重建索引，最后由人 `git push`。

## 署名（昵称）这条写路径（0.6.0）
「改昵称并保存到服务器」这句话在本项目里必须拆开答，因为**客户端没有任何写公共仓库的凭据**（这是硬约束，不是遗漏：可写 token 塞进分发给所有人的客户端 = 谁都能往公共仓库推东西）。所以做成了「本机立即生效 + 随投递发布 + 读回来对照」三段，每条通道的边界都标清楚：

| 通道 | 位置 | 跨用户读 | 谁写 | 何时生效 |
|---|---|---|---|---|
| 本机署名 | `ModsData/BlueprintHub/state/author.json` | **不能**（在玩家自己机器上） | `UploadService.SaveAuthorName()`，点保存那一下 | 立刻：`AuthorName()` 的缓存同时换掉，之后每张草稿 `meta.json` 的 `authorName` 都是它 |
| 待发布档 | `state/nickname-pending.json` | **不能** | 同上一条一起写 | 只是个「欠一次发布」的标记，被 ingest 消费后删除 |
| 工坊署名档 | 仓库 `profiles/<authorId>.json` | **能**（三个 CDN 镜像，与 catalog 同一条读路径） | 只有跑 `scripts/ingest-draft.mjs` 的作者本人 | **随时**：`node scripts/ingest-draft.mjs --profile-only` 只发署名、不动蓝图；投递草稿时也会顺路发 |
| 面板上那行「工坊上的署名」 | `ProfileService.ServerName` | — | 读上面那个文件 | 打开个人页时后台取一次，**5 分钟限流**（跟着 UI 刷新走 = 每帧一次网络请求，红线） |

**改名之后旧蓝图怎么办（一致性问题，0.6.0 之后想清楚的一条）**：`meta.json` 里的 `authorName` 是「这张蓝图发布那一刻作者叫什么」的快照，而 meta 与 blob 一旦写下不可变（内容寻址 + CDN 永久缓存的地基），所以**不能靠回写历史 meta 来改名**。做法是把 `profiles/<authorId>.json` 定成**作者显示名的唯一真值（身份层）**：工坊的 `build-catalog.mjs` 在生成 catalog 时按它解析 —— 分页里每张卡片的 `authorName`、`search.json` 的作者列、以及 `index.json` 新增的 `authors`（authorId → 当前显示名）都取身份层那一份，没有署名档的作者才退回 meta 快照。于是**改一次名、这个作者的所有蓝图同时改名**，面板上不会出现同一个人顶着两个名字（卡片、详情页、搜索结果、个人页「我发布的」读的都是同一份解析结果，客户端零改动）。代价与保险：改了 `profiles/` 必须重建 catalog，否则工坊 `--check` 会因为 `index.authors` 与分页内容对不上直接红（`--profile-only` 已经把「发布 + 重建 + 校验」串成一条命令）。历史 meta 里那份快照**有意留着**，它是出处信息（当时叫什么），不是显示依据。

界面上因此有四种状态，全走词条：与本机一致 / 工坊还是旧名字（新昵称随下一次投递更新）/ 有未投递的改动 / 从没发布过。**没做到的那一条要说清**：改完昵称不会**自动**出现在别人机器上 —— 中间那一步（写仓库）只有作者本人能做，`--profile-only` 只是把它从「等下一张蓝图」变成「随时可发」。真要玩家自己秒级发布，只有两种改法，都需要作者拍板：① 给客户端配一个能写仓库的 token（已被明确否决）；② 在 GitHub 前面挂一个有写权限的中转服务（那就不是「静态数据面 + 无服务器」这套架构了，还要配限流与内容审核）。**同一件事也说明白：现在这条投递链是作者本机的，非 owner 玩家的草稿与署名都还上不去 —— 那是 M4「一键投递 / PR 收件」要解的问题，不是昵称独有的。**

`ingest-draft` 对这份文件只做三件事：校验 `authorKey` 是 16 位小写十六进制、校验名字清洗后 4~48 字符（清洗规则与 C# `SanitizeNick`、工坊 builder 三处同源：去控制字符与 `| " \`，空格与 `<` `'` 允许），然后写进仓库并重建索引；不合格就**跳过且不消费**待发布档（下次还会再试）。**它不接受面板直接送来的任意字符串** —— 两处任一不过都进不了仓库。


**临时文件**（作者点名要自动清理）：载入时 `LocalLibrary.PurgeTemp()` 清整个 TempDir；面板关闭时再清一次（正在预览的封面用 pinned 名单保住）；封面缓存限量 240 个 / 160 MB，超了按最后访问时间淘汰；草稿箱只留最近 12 张；写入先落 `.tmp` 再改名，异常路径上 `.tmp` 必删；登出与卸载删掉头像缓存文件。上一版遗留的旧命名草稿/封面（bpId 换代之前的形状）也会被这一轮清理带走。

## 性能红线（需求 8：不许把游戏拖慢）
另一款模组（AccessAnarchy）出过「模拟速度变慢」的事故，根因是三件事叠在一起：**每 N 步无条件重建全城** + **单线程 IJob 挂在主依赖链上** + **候选过滤太宽导致量级爆炸**。本模组照这三条立规矩，并且 0.5.0 起按同样的口径把自己过了一遍：

| 规矩 | 为什么 | 现在落在哪 |
|---|---|---|
| **不进模拟步的活儿一律不占 ECS 依赖链**：本模组没有 `OnUpdate` 覆写、没有定时器、没有每帧遍历城市 | 拖慢「模拟速度」的不是掉帧，是 `SimulationSteps` 里的成本；UI 侧的活儿全留在 UI 世界与线程池 | 全仓库：`grep -n "OnUpdate" *.cs` 只在 UISystem 的桥层缓存处出现 |
| **getter 每帧跑 ⇒ 值没变必须返回同一个字符串引用** | `GetterValueBinding<string>` 的 getter 是每帧调的，返回新串就是每帧一次全字符串比对 | `BlueprintHubUISystem.GetState` 的 seq 缓存 + `ReferenceStringComparer` |
| **主线程不做磁盘 IO、不 parse JSON**（0.5.0 修的两条必修） | 一次 `File.ReadAllText` + JSON 解析看起来便宜，但它挂在「每次状态刷新」上：拖透明度滑条 = 上百次 | `UploadService.AuthorName()` 结果缓存；`UploadService.NicknamePending()` 读的是缓存、真查盘在后台扫描里（0.6.0）；`DistrictUploadSection.OnProcess` 改为零分配鞋带 + (实体,环长,首顶点) 缓存 |
| **扫盘一律后台** | `GetFiles(AllDirectories)` + 排序 + 逐个删除是肉眼可见的一次卡顿 | 关面板的 `PruneTemp`、个人页的 `ProfileService` 都在线程池；`DetailService` 只发网络请求 |
| **只在站那一屏才发那一份数据** | 列表页每帧的 JSON 不该被资产表撑胖；开一屏扫一次盘也不该跟着 UI 刷新走 | `Build()` 里 `view=="detail"/"profile"` 才发；`ProfileService` 5 秒限流；`CatalogService.Refresh` 的「已加载过」判据（0.4.0 写的是 `Items.Count>=0`，恒真 = 每开一次面板全量重下） |
| **前端同一条状态串只 parse 一次** | 五个组件都读 `GetState`，不缓存 = 每帧 parse 五遍几十 KB | `UI/src/api.ts` 的 `lastRaw/lastParsed` |

还没做但已知的：`DistrictCapture` 的地形采样上限是 `MAX_TERRAIN_SAMPLES = 1048576`（超了自动放大步长），点击那一下是同步的，实测可能几百毫秒到几秒 —— 这一段**只能在游戏里量**，量出来慢就改成「先粗采样占位、后台补细节」，不改判据。

## 卸载安全（需求 9：删了模组要能回到原版）
判据是三条：**存档里没有我们的东西**、**模组没了之后不再有任何代码在跑**、**没挂上钩子时游戏也不报错**。

- **不写存档**（机器证据，不是推测）：全仓库搜 `IComponentData` / `ISharedComponentData` / `IBufferElementData` / `AddComponentData` / `SetComponent` / `CreateEntity` / `Instantiate` / `ISerialization` / `ContentManager` / `PrefabRef` → **0 命中**；对游戏数据只有 `HasComponent` / `GetComponentData` / `GetBuffer` 三种只读用法。落盘只进 `ModsData/BlueprintHub/` 与 `%TEMP%/BlueprintHub/`，都是本模组私有目录。所以「取消订阅 / 删文件夹」之后进存档 = 原版行为，没有孤儿实体。
- **在飞的活儿全部作废**：`CatalogService.CancelAll()` / `DetailService.CancelAll()` / `ProfileService.CancelAll()` 在 UISystem `OnDestroy` 与 `OnDispose` 两处都调；后台请求全部带 `CancellationToken`（0.4.0 有三处写的是 `CancellationToken.None`，卸载后还会继续写临时目录并刷超时日志）。
- **词条源按官方成对接口摘掉**：`LocalizationManager.RemoveSource(localeId, source)`（FACT：ilspycmd 反编译 Colossal.Localization.dll:357），12 个语言 × 2 份源都存了引用，`OnDispose` 逐个摘。
- **区面板那条条目不会留下报错**：`InfoSectionBase` 只有 `AddBottomSection`，**没有**移除口（FACT：`m_BottomSections` 是 private）→ 所以做的是「让 C# 明确知道前端没挂上组件时干脆不送」：`Cmd("hookok|0")` 会把 `visible` 关掉。不这么做的话游戏的 `selectedInfoSectionComponents[type]` 取到 `undefined`，React 就是一条控制台报错。
- **条目自身不抛**：`OnProcess` / `OnWriteProperties` 整段包 try（游戏的 `PerformUpdate` 不 catch，FACT：`SelectedInfoUISystem.cs:554`），属性先取成局部变量再一次性写出 —— 中途抛异常会截断整块 `bottomSections`，坏掉的就是整个区面板而不是我们那一格。
- **临时产物不留**：`OnDestroy` 删头像缓存、`Flush` 落投票计数；`AddHostLocation` 有配对的 `RemoveHostLocation`。

仍需实机确认的两条（离线测不到，别当已验）：① 游戏的设置文件里本模组那一段在模组消失后是否被静默忽略；② 读档重建世界时 `BlueprintHubUISystem.OnCreate` 是否会被再跑一次（若会，`AddHostLocation` / `AddBinding` 的重复注册都各自包了 try，最坏是日志里一条警告，不会崩）。

## 本地怎么测（没有游戏也要测）
| 闸门 | 命令 | 钉住什么 |
|---|---|---|
| 读侧算术 | `dotnet run --project tests/t3 -c Release` | 解析 / 排序 / 分页 / 量化 / 桥层键名 / 地形晕渲，294 条断言；同一份 `Bpc/*.cs` 两边编，不写桩 |
| 端到端投递 | `dotnet run --project tests/t3 -c Release -- --draft <目录>` → `BLUEPRINTHUB_WORKSHOP=<仓库副本> BPH_STATE=<state 副本> node scripts/ingest-draft.mjs <该目录>`（只发署名：加 `--profile-only`） | 用**真的**编码链造一张草稿，再走 ingest + 工坊 builder：格式一改这条就会红。0.6.0 起这条链还要带走 `state/nickname-pending.json` → `profiles/<用户ID>.json`，脏的待发布档必须「跳过且不消费」（`--profile-only` 下退出码 1），脏的署名档必须被 builder 拒 |
| 文案 | `node tools/check-copy.mjs` | **12 份**面板词条表键集一致（139 条 × 12 语言）、没有裸 slug 上界面、没有硬编码句子、占位符白名单、CAT_/DESC_/SORT_/SECTION_ 与 id 表互相对得上、三处版本号一致 |
| CSS | `node tools/check-css.mjs` | Cohtml 吃不下的一切写法（shorthand 里的 `var()`、逗号兜底、data URI、未支持属性、token 白名单） |
| 交互后状态 | `node tools/dev-preview.mjs &` 然后 `node tools/verify-ui.mjs` | 68 条 DOM 断言：下拉互斥、点外面收起、u 面积与两位小数、上传四态、4×5 网格与首页/末页直跳、详情页三态、个人页、昵称改名的整条命令链（改 → 保存 → 提示 → 工坊那行四态）、卡片一排（名称·作者·时间）与默认 100% 不透明、**切语言时玩家数据必须原样不动** |
| 实拍 | `node tools/shot.mjs` | 同一批状态出图（`?act=` 驱动页面自己点），给人眼复核布局 |
| 有目录可读 | `node tools/seed-dev-catalog.mjs --yes-dev-data` | 假蓝图喂进**真的**工坊 builder 再复制成 dev-catalog，杜绝「开发机能跑、线上不能跑」。**注意**：dev-catalog 在玩家机器上不存在，所以它只会出现在开发者的面板上（顶栏挂「测试数据」标签）—— 报 bug 前先确认这个标签有没有亮 |

这套全绿只说明**前端、桥层与数据面自洽**。ECS 采集、`InfoSectionBase` 注入、Cohtml 的字体与 rem 基准仍然只能实机验 —— 这三处是本仓库已知的、机器测不到的部分。

## 样式与区面板条目：0.5.5 从实机日志里挖出来的两条根因
0.5.0 实机后作者报「区面板的上传按钮测试好多次都没有」「面板没什么设计感」。两份日志把根因钉死了：

- **`Logs/BlueprintHub.log`**：section 已注册、登录态与头像都正常 —— 排除 C# 侧。
- **`Player.log`** 一行 `While executing JS coui://ui-mods/BlueprintHub.mjs:1311:23` —— 正是 JS 往 `<head>`
  appendChild 那个 `<style>` 的那一行。catch 住了异常，但**样式一份都没进去**：面板在游戏里是裸的，
  「没设计感」不是审美问题，是 CSS 根本没加载。

两条修法都有外部证据，不是猜的：

1. **样式改走官方通路**：loader 读模块导出的 `hasCSS`，为真时把模块 URL 的 `.mjs` 换成 `.css` 去 XHR，
   200 才挂 `<link>`、才继续跑各家 registrar（官方研究语料 `ui-build-and-devloop.md` finding 8a/8b，
   FindIt / HallOfFame 等上架模组同款）。`.css` 由 `tools/emit-css.mjs` 从 `styles.ts` 的 `PANEL_CSS` 落盘
   （单一来源不变，check-css / 预览台 / verify-ui 都还读 styles.ts），csproj 里**.css 缺失是 Error 不是
   Warning** —— finding 8b 钉死：`hasCSS=true` 而 .css 404 时 loadCss 的回调永不触发，loader 计数器永远
   差一，**所有模组的 registrar 都不跑**。JS 注入那条路（`ensureStyles`）已删。
2. **区面板条目改成原地写活 map**：`extend` 的实现只是 `override(path, name, cb(current))`，而「导出被读过
   一次就是值，不是订阅」—— 游戏面板模块在初始化时拿走了 map 的**引用**，我们 0.5.0 的回调返回的是
   **副本**，键写进了没人看的对象：extend 成功、无报错、section 不出现。语料里七个上架模组
   （Anarchy / Recolor / Platter / InfoLoom / Time2Work …）的回调都是原地改再 return 同一个对象；
   TransitTimetables 更进一步直接 `getModule` 拿活 map 写键。现在三条腿：`registry.get` 拿活 map 原地写 →
   `cs2/modding` 的 `getModule` 兜底 → `extend`（回调同样原地改），最后**读回 map 验证**再报 `hookok`，
   回执进 `BlueprintHub.log`，下次实机一眼能看出挂没挂上。

## 区面板按钮：0.7.0 找到的第三条根因（0.5.5 那条只修对了一半）
0.5.5 把「原地写活 map」修完之后，作者实机仍然**看不到那颗按钮**，而日志里明明白白写着「区面板钩子回执：挂上了」。这一次把游戏的代码逐字读了一遍，根因在 C# 侧，而且和前端完全无关：

```csharp
// FACT：InfoSectionBase（ilspycmd 反编译 Game.dll）
public bool visible { get; protected set; }        // 自动属性 ⇒ 默认 false，基类不替我们置真
public void PerformUpdate() { OnPreUpdate(); if (m_Dirty) { Reset(); Update(); if (Visible()) OnProcess(); } }
private bool Visible() => visible && (!Destroyed || …) && (!UnderConstruction || …) …;
public void Write(IJsonWriter w) { if (Visible()) { w.TypeBegin(GetType().FullName); … } else w.WriteNull(); }
```

我们把 `visible = JsHookOk` 写在 **OnProcess** 里 —— 而 OnProcess 只有 `Visible()` 为真时才会被调用，`Visible()` 的第一个条件就是 `visible`。**这是个自锁**：false → 不跑 OnProcess → 永远 false → `Write()` 送出 `null`。游戏渲染器对 null 是静默跳过的（FACT：UI bundle 里 `function XU({components,data}){ … data.map(t=>{ if(null==t) return; … }) }`），所以**既不显示、也不报错** —— 与作者看到的现场完全吻合。（如果数据送出去了而组件没注册，看到的会是红底黄字 `Unknown element type …`，实机从来没红过。）

正解就是游戏自己的写法：`Game.UI.InGame.LevelSection` 在 **OnUpdate** 里 `base.visible = Visible(); if (base.visible) {…采样…}`（ilspycmd:135）。现在 `DistrictUploadSection.OnUpdate` 只做「选中的是不是市辖区 + 前端钩子在不在」这两个便宜判断并置 `visible`，采样仍留在 OnProcess（那里保证已经是个区）。顺带修掉同源的第二个洞：「选中的不是区时清空 `UploadService.ReadyDistrict`」那段以前也在 OnProcess 里，永远不跑，玩家从区切到建筑时上传目标会留在上一个区上。

**这条留给以后的规矩**：实机回执要证明的是「数据送到了并被渲染」，不是「钩子挂上了」。所以 `DistrictUploadSectionView` 现在首次渲染会往 `Player.log` 打一行 `[BlueprintHub] 区面板条目已渲染 name=… areaU=… phase=…`。下次实机三种情况一眼分开：没有这行 = C# 没送出去；有这行但看不见 = 样式/布局；有这行且看得见 = 修好了。

## 点赞与下载计数（0.7.0：数字到底从哪来）
**先说现状，三句**：① 工坊 `stats/<作者键>/<bpId>.json` 是这两个数的唯一真值源，`build-catalog.mjs` 把它读进 catalog，`hotWeekly` 排序也算它；② 这份文件现在**只有作者搬运时才会创建，创建时是 0**，没有任何自动累加通道 —— 所以线上所有蓝图的点赞/下载目前恒为 0；③ 玩家点一下卡片上的心，模组记的是**本机账**（`state/votes.json`，按 `设备键|bpId|类型` 去重，一人一张一次），它让你自己看到 +1 与「点过了」的状态，**不会**变成别人看到的数。这三件事现在写在详情页那两个数字下面一行小字（`STATS_NOTE`，12 语言），不让玩家靠猜。

**为什么不能自动**：与署名同一个原因 —— 计数是**写**，而客户端没有任何写公共仓库的凭据。三条候选路，代价各不同：

| 方案 | 能自动吗 | 要什么 | 滥用面 |
|---|---|---|---|
| A 现状 + 诚实措辞（**0.7.0 已做**） | 否 | 无 | 无 |
| B 计数回传，作者合并 | 半自动 | 面板把本机增量导出成 `state/votes-out.json`；玩家随投稿一起给作者；作者跑一个 `ingest-votes.mjs` 合并进 `stats/` 再重建。仍然零凭据 | 需要合并侧按 设备键+bpId 去重 + 只加不减；作者成为审核点 |
| C 中转写服务 | 是 | 一个能写仓库的服务端凭据 + 常驻小函数（免费档即可）+ 限流 | 最大：等于把写权限放到一个公开端点后面，必须配配额与封禁 |

B 是唯一一条既不动「客户端零凭据」这条纪律、又能让数字真的涨起来的办法，代价是多一个脚本与「玩家得把文件交上来」这一步。**要不要做 B、什么时候做 C，归作者拍板**；0.7.0 先把 A 做实（措辞 + 这份边界写进文档），不把 B 的收件格式假装成已经存在。


## 地形预览与套用（0.5.5 需求 5 的结论）
**套用能不能打通**：道路 / 建筑 / 摆件的放置预览是各自工具自带的 gizmo，套用走游戏的放置入口即可；
地形不一样 —— `Game.Tools.TerrainToolSystem` 的预览是**跟着鼠标走的笔刷圈**（`TerraformingBrushValues` /
`TerrainToolTooltipSystem`），没有任何入口接受一张外部高程图「先看看」。所以：

- **预览自己带**：蓝图的地形节本来就存了一张 cm 精度的高差网格（`meta: nx/ny/stepCm/origin` +
  `h: i16 高差`，见 `BpcCodec.EncodeTerrain`）。`Bpc/TerrainKit.cs` 把它解出来、降采样成 24×24、
  按西北光做 Lambert 着色，详情页 2/3 的图区里画成晕渲图 —— 玩家先看清这块地是堆山还是挖湖。
  纯函数，t3 钉死「同输入两次逐字节相同」「全平给中灰不给全黑」「坏节 false 不抛」。
- **上限与实话**：地形节超过 512 KB 不下载，界面写「{kb} KB，超过预览上限，略过」；读不到就写「略过」。
  不偷偷拖慢打开详情页，也不拿一张空图冒充预览。
- **套用时的地形**（M4）：写进游戏自己的高程修改入口、**单一可撤销事务**，套坏了一次 Ctrl+Z 回到原样；
  动手前先把当前地面采样出来与蓝图高程做差，差值超过阈值就在套用确认里报出来 —— 预览解决「看」，
  这一步解决「落下去之前再确认一次」。

## 当前状态
**0.7.0**（作者实机四条）：① **区面板那颗「上传蓝图」以前从来没出现过** —— 第三条根因是 `visible` 自锁（详见上面那节），现在按游戏自己的写法在 `OnUpdate` 里置开关，并给前端组件加了首次渲染回执；② 面板透明度默认 100%；③ 卡片把名称·作者·时间收进同一排，封面在卡片里占得更大（封面本身仍是 16:9，Cohtml 不吃 `object-fit`，改比例会把玩家封面拉变形）；④ 详情页写清点赞与套用次数到底从哪来（三条候选通道的边界在《点赞与下载计数》那节）。

**0.6.0**（个人页署名可改）：昵称有「改昵称 → 输入 → 保存」的编辑态，保存成功有 toast；本机立刻生效（之后每张蓝图的 `authorName` 都是它），并留一份待发布标记，由作者跑 `ingest-draft` 时发布成工坊的 `profiles/<用户ID>.json`；个人页把那一份读回来对照，四种状态（一致 / 落后 / 待投递 / 从没发布）都写进界面。同时「作者键 / 用户键」在 12 份语言表里统一改叫**用户ID**。写路径的边界与「为什么不能秒级上服务器」见上面那节《署名（昵称）这条写路径》。

**0.5.5**（实机反馈五条）：样式走官方 .css 通路、默认头像、上传视图与地形晕渲预览；0.5.0 的九条不变 —— ①~⑨ 见下（0.5.0 记录）。**这条当时写的「区面板按钮真的挂上」只对了一半**：钩子确实挂上了，但条目因为 `visible` 自锁从来没被渲染（见 0.7.0 那节）。

**0.5.0**
① 搜索结果不再被拉到底：网格拆成「可滚动外层 + 按内容长高的内层」（0.4.0 那层既撑满又裁切，两个职责叠在一起就是那个样子）；
② 入口图案改成「蓝图 + HUB」（仍然是一个随包的 `.svg` 文件，只用 `M/H/V/L` + `rect`/`circle`）；
③ 区块数保留两位小数（整块仍然写整数）；
④ 顶栏那颗按钮：未登录真的显示「登录」两个字（Cohtml 的 flex 容器不吃裸文本，全部包进 `<span>`），已登录且没拿到头像时退成署名首字母块，点进去是**模组自己的个人页**（作者键 + 草稿箱 + 我发布的），不再打平台账号页；
⑤ 面板词条补齐 12 个官方语言，玩家自己填的名称/作者/简介**一律不进词典**（有断言钉着：切语言时中文蓝图名必须原样还在）；
⑥ 列表改成一排 4 张 × 一页 20 张，页脚两端各一颗直跳首页/末页；一页几张由 `index.json` 的 `pageSize` 说了算，客户端不硬切；
⑦ 详情页（构成 / 五个分节 / 资产表 / 需要哪些模组）+ 上传界面标出封面与截图规格；**套用仍然没做**，理由见详情页那句 `APPLY_NOTE`：往别人存档里造东西必须先过实机验证；
⑧⑨ 性能与卸载两条规矩写进上面的两节，并各自修掉了实机才会暴露的问题。

M4 待做：**套用**（spawn 道路是最难的一段，判据已在设计文档里）、截图收件（规格已定，`ingest-draft` 的白名单还只收封面）、草稿的一键投递（现在要作者本机跑脚本）。昵称的**秒级**发布同样落在这一档：要么给客户端配可写凭据（已被明确否决），要么在仓库前面挂一个有写权限的中转服务（那就不是「静态数据面 + 无服务器」这套架构）—— 两条都要作者拍板，所以 0.6.0 做的是「随投递一起发布」。

**0.7.0 已经发到线上（Private）**：`ModPublisher Publish` 成功，**ModId = 162361**，已写回 `Properties/PublishConfiguration.xml` 的 `<ModId>` —— 之后一律走 `node scripts/publish.mjs --new-version`（publish.mjs 有硬闸：ModId 非空时拒绝再 Publish，防造重复条目）。之前挡路的 "too many private mods, max 3" 是账号名额问题，作者腾出名额并重新登录后解除。访问控制照旧：匿名打 `api.paradox-interactive.com/mods?modId=162361` 回 **403 "User does not have access to this mod"**（= 条目在、且是 Private），测试者要由作者加白。

两条这次踩出来的工具链事实（都已经有门禁兜着）：
- **`PublishConfiguration.xml` 以前一直是坏的**：0.5.0 那条更新日志里有一个裸 `&` 和两个裸 `<`，ModPublisher 解析时只丢一句 `ReturnCodeException … Binder.ParseConfig`，完全看不出根因。`check-copy` 的 [6] 是正则取值，XML 烂了照样绿 —— 现在多了 [7]：属性值里不许有裸 `<` / 裸 `&`，根元素必须配平。
- **`pull-live.mjs` 的三个读接口不吃 Session 认证**（一律 403，而 ModPublisher 走的是另一条认证路径，能成功）。旧逻辑把 403 当成「线上没有条目」打印出来 —— 这句话被当成检查通过就会去造重复条目。现在区分「没查到」与「没有」：没有任何一次 200 就退码 2 并指向 `<ModId>`。
桥接口形状已冻结（`GetState` + `Cmd`），后续只在 JSON 里加字段、在 `OnCmd` 里加分支，不加新绑定。
