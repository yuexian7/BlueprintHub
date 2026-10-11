# Blueprint Hub（蓝图工坊）· 都市天际线2 模组

把一块**市辖区级别的布局**（道路、地形、建筑、设施、功能区）导出成「蓝图」分享到工坊，也能把别人的蓝图套进自己的地图。

**工作原理（一句话版）**：蓝图不是存档、不是资产包，而是**配方** —— 上传时把区域内的实体裁成五节自定义二进制（terrain / nets / objects / zones / areas）加一份 `meta.json` 清单；套用时按中心点与相对高程在目标地图上**造出普通游戏实体**，之后那张地图归游戏自己管。

- 工坊数据面（公开只读）：<https://github.com/yuexian7/blueprinthub-workshop>（仓库本地副本已迁入本目录 `blueprinthub-workshop/`）
- 读侧地址：冷启动三镜像**并发探一次取最快**（Pages / raw / jsDelivr），之后失败按序降级；内容寻址的 blob 在任何镜像都能自校验

## 目录
```
Bpc/         纯逻辑：JSON、分类/面积档/排序/相关度/镜像轮转/失败分类/质心/相对高程/ID/词条键 + 采集模型与 BPC1 编码/元数据/封面/**3D 面貌图等距渲染器** —— 一个游戏类型都不碰，可离线测
Workshop/    浏览态（拉 index → 拉分页 → 本地筛选排序分页 → 封面预热 → 本机套用账 ApplyLedger）+ 采集（DistrictCapture）+ 出草稿（UploadService）+ 套用计划（ApplyService）+ 本机已下载清单（LibraryService）+ 首张截图的区界轮廓（DistrictGeometry）+ **3D 面貌图的生成与调度（DistrictViz）**
Platform/    数据面客户端（复用 HttpClient、12s 超时、三镜像并发探路、哈希复核）、本地目录口径、本机身份、账号态（只读官方登录，不存任何凭据）
Systems/UI/  Cohtml 桥：一条 GetState（C# 是唯一真值源）+ 一条 Cmd（前端只回报动作）；市辖区面板条目（InfoSectionBase）+ 把按钮并进游戏那一排 ActionsSection 的包装
Systems/Apply/ 投喂器：逐帧把计划表交给游戏自己的 Generate*/ApplyTool 管线，含撤销与卸载路径（这一段只能在实机验）
UI/          React + webpack 面板源码（入口方块 = 原版 FloatingButton + 随包 images/*.svg 图案）
Locale.cs    全部玩家可见文案：选项页 + 面板 185 条 × 12 个官方语言（zh-HANS / zh-HANT / en-US 全量，其余 9 种同表同量）
tools/       check-copy · check-css · check-classes · emit-css · dev-preview 预览台 · verify-ui DOM 断言 · shot 实拍 · seed-dev-catalog 开发覆盖
scripts/     ingest-draft.mjs 草稿投递 · pull-live.mjs 线上核对 · publish.mjs 推模组
tests/t3/    离线回归壳：与 Bpc/ 共用同一份源码，不写桩不复制；`-- --draft <目录>` 用真编码链造一张草稿
blueprinthub-workshop/   公共数据面仓库（已迁入本目录）：schema、catalog 生成器、容量与限速实据
开发计划-v0.10.0.md  **当前迭代计划**：需求 R1~R7、五个已确认缺陷（B1/B2/B5 已于 2026-10-11 修掉）、渲染新方案、三个批次（B3/B4 与批次 B/C 未做）
docs/history/        归档文档：设计文档.md · RoadBuilder机制分析.md · 开发计划-v0.1.0.md · 版本史.md（各文件头注明归档口径）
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

> 透明度滑条 0.2.0 那次「完全没生效」的根因与修法写在 `Setting.cs` 的滑条注释里：框架给 FloatSlider 的 `min/max/step` 是**原样**交给界面的，只有值会乘 `scalarMultiplier` —— 量程曾被写成内部刻度，滑块落在量程外，拖到哪都被下限夹住。现在与游戏自己的 `InterfaceSettings.interfaceTransparency` 逐字段一致。

**面板里的数据从哪来（0.3.0 起没有内置模板）**：面板只显示工坊里的真蓝图，工坊空库时面板就是空态 —— 正常状态，不是坏了（测试蓝图由作者在游戏里对着市辖区点「上传蓝图」导出：草稿箱 → `scripts/ingest-draft.mjs` → 工坊）。开发期想造一批假条目只为拍布局，两条路都必须显式表态：

```bash
node tools/seed-dev-catalog.mjs --yes-dev-data   # 往 workshop 灌假蓝图 → 跑真 builder → 产物落本机 dev 覆盖目录
node tools/seed-dev-catalog.mjs --clean          # 删掉覆盖，回到真实三镜像
node tools/dev-preview.mjs                       # 不起游戏、不写任何仓库：预览台 ?demo=15
```

覆盖目录 = `%LOCALLOW%\Colossal Order\Cities Skylines II\ModsData\BlueprintHub\dev-catalog\`，只有本机有该目录时生效，玩家机器上不存在；生效时面板顶栏会挂 `测试数据` 标签，日志里也会播报一次 —— **报 bug 前先确认这个标签没亮**。

### 开发者向
**构建**

```bash
npm --prefix UI ci && npm --prefix UI run build   # 前端：UI/dist/BlueprintHub.mjs（改 UI/src 后要重跑）
dotnet build -c Release                           # 模组：0 警告 0 错误；后处理补三平台桩，并把 .mjs + mod.json + images/ 一起部署
dotnet run --project tests/t3 -c Release          # 离线 T3 回归：338 条断言（零游戏 DLL、零网络）
```

**三门禁**（日常改动的最低门槛；预览台 / verify-ui / shot 等其余闸门见《门禁表》）

```bash
node tools/check-copy.mjs     # 文案门禁：12 份词条表键集一致 + 前端零硬编码文案 + PublishConfiguration.xml 可解析
node tools/check-css.mjs      # CSS 门禁：Cohtml 吃不下的写法一律拦下（R1~R7，见文件头）
node tools/check-classes.mjs  # 类名对账：styles.ts ↔ tsx ↔ css 三头一致
```

数据面（改契约时要跑）：

```bash
cd blueprinthub-workshop && npm ci && npm run check   # 校验；npm run build 重建 catalog
```

**发布（只有作者本人执行）**
- **红线：`Properties/PublishConfiguration.xml` 的 `<ModId Value="162361">` 绝不能丢** —— 文件丢了或 ModId 空了，发布器会当首发重新 `Publish`，线上造出重复条目。之后一律走 `node scripts/publish.mjs --new-version`（publish.mjs 有硬闸：ModId 非空时拒绝再 Publish，防造重复条目）。
- **流程一句话**：发布前先 `node scripts/pull-live.mjs` 把线上数据拉下来核对、同步到本地（作者新规：**不直接动线上数据**），有出入以线上为准写回 `PublishConfiguration.xml` —— 发布文案的真值就是它的 `ChangeLog` —— 然后再推新版。
- 访问控制照旧：Private，匿名打 `api.paradox-interactive.com/mods?modId=162361` 回 **403 "User does not have access to this mod"**（= 条目在、且是 Private），测试者由作者加白。（当年挡路的 "too many private mods, max 3" 是账号名额问题，作者腾出名额并重新登录后解除。）
- git：本地 `main` 已含 0.8.0 / 0.9.0 全部成果；按作者规矩**不推 GitHub**，公开/更新由作者本人处理。

## 机器事实表（细节别靠记忆）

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
| 建筑的**真实长宽高** = `Game.Prefabs.ObjectGeometryData.m_Bounds / m_Size`，且它在 **prefab 实体**上（放置出来的对象实体上没有）。要拿就得顺着 prefab 引用走一步 —— `DistrictCapture` 已经在解析 prefab 资产了 | `research/api-Prefab.txt:7980` |
| `Game.Simulation.WaterSystem` **没有只读的水面高度入口**：对外只有 `WaterMaterialParams`（`m_waterColor` / `m_ripplesWindSpeed` 那一类**材质**参数），水面高度在 GPU 侧缓冲里。所以"真实水面"拿不到，只能按地形推断低洼处，且界面要写明是推断 | `research/dumps-apply/fullasm/Game.Simulation/WaterSystem.cs` |
| 本模组**零 WebGL / 零 `<canvas>` / 零 `Texture2D`**（全仓库 grep 0 命中），且 `UnityEngine.ImageConversionModule` **未被引用** ⇒ 走不了 `EncodeToPNG`，图只能出 SVG。SVG 只有 fill/stroke ⇒ 没有真实贴图与阴影，只有结构与光照模拟 | `BlueprintHub.csproj` 引用清单 |
| `pull-live.mjs` 的三个读接口**不吃 Session 认证**（一律 403，而 ModPublisher 走的是另一条认证路径，能成功）；「没查到」≠「线上没有」—— 没有任何一次 200 就退码 2 并指向 `<ModId>`，把 403 当成「线上没有条目」就会去造重复条目 | `scripts/pull-live.mjs`（0.7.0 实录） |
| `PublishConfiguration.xml` 属性值里不许有裸 `<` / 裸 `&`、根元素必须配平（0.5.0 那条更新日志里曾有，ModPublisher 只丢一句 `ReturnCodeException … Binder.ParseConfig`，check-copy [6] 的正则取值看不出来） | `tools/check-copy.mjs` [7] |
| 桥接口形状已冻结（`GetState` + `Cmd` 两条绑定），后续只在 JSON 里加字段、在 `OnCmd` 里加分支，不加新绑定 | 0.1.0 起的架构决定（交付实录） |

## 门禁表（没有游戏也要能测）

| 闸门 | 命令 | 钉住什么 |
|---|---|---|
| 读侧算术 | `dotnet run --project tests/t3 -c Release` | 解析 / 排序 / 分页 / 量化 / 桥层键名 / 地形晕渲 / 套用计划 / **3D 面貌图（含等距投影几何与区界裁剪）**，338 条断言；同一份 `Bpc/*.cs` 两边编，不写桩 |
| 端到端投递 | `dotnet run --project tests/t3 -c Release -- --draft <目录>` → `BLUEPRINTHUB_WORKSHOP=<仓库副本> BPH_STATE=<state 副本> node scripts/ingest-draft.mjs <该目录>`（只发署名：加 `--profile-only`） | 用**真的**编码链造一张草稿，再走 ingest + 工坊 builder：格式一改这条就会红。0.6.0 起这条链还要带走 `state/nickname-pending.json` → `profiles/<用户ID>.json`，脏的待发布档必须「跳过且不消费」（`--profile-only` 下退出码 1），脏的署名档必须被 builder 拒 |
| 文案 | `node tools/check-copy.mjs` | **12 份**面板词条表键集一致（185 条 × 12 语言）、没有裸 slug 上界面、没有硬编码句子、占位符白名单、CAT_/DESC_/SORT_/SECTION_ 与 id 表互相对得上、三处版本号一致、**每一条 `Toast(...)` 用到的 slug 在 12 份表里都有且值里不许留 `{占位符}`**（toast 天生不带参数） |
| CSS | `node tools/check-css.mjs` | Cohtml 吃不下的一切写法（shorthand 里的 `var()`、逗号兜底、data URI、未支持属性、token 白名单） |
| 类名对账 | `node tools/check-classes.mjs` | `styles.ts` 里定义的每个 `.bph-*` 都被某个 `.tsx` 用到、每个用到的类都在 CSS 里有定义 —— 0.8.0 那一屏「输入框被拉成一条空白」就是 flex 基准写错 + 类名两头对不上漏出来的 |
| 交互后状态 | `node tools/dev-preview.mjs &` 然后 `node tools/verify-ui.mjs` | 112 条 DOM 断言，按需求分组：区面板那一排（包装成功/失败/没区/超出四种）、下拉互斥与点外面收起、四档面积、上传四态与截图收件、套用五态与失败键、个人页 50/50 与两列卡片、已下载的蓝图页、昵称「编辑」整条命令链、登出确认、首字母头像、**切语言时玩家数据必须原样不动**、0.9.0 的关面板再开不丢表单、面板内截图选择器、3D 地形预览、**3D 面貌图的四态 + 换一幅 + 封面用 3D 面貌图** |
| 实拍 | `node tools/shot.mjs` | 44 屏状态出图（`?act=` 驱动页面自己点），给人眼复核布局 —— 布局这一类问题 DOM 断言看不出来，只能看图像 |
| 有目录可读 | `node tools/seed-dev-catalog.mjs --yes-dev-data` | 假蓝图喂进**真的**工坊 builder 再复制成 dev-catalog，杜绝「开发机能跑、线上不能跑」。**注意**：dev-catalog 在玩家机器上不存在，所以它只会出现在开发者的面板上（顶栏挂「测试数据」标签）—— 报 bug 前先确认这个标签有没有亮 |

这套全绿只说明**前端、桥层与数据面自洽**。机器测不到的部分 0.8.0 起变成四处，报 bug 时请对着这四条描述现场：
① ECS 采集（区界环、路段、道具）；② `InfoSectionBase` 注入与游戏的 `ActionsSection` 包装（**游戏版本一换这里就先碎**）；
③ Cohtml 的字体与 rem 基准（预览台是浏览器，不是 Cohtml）；④ **套用的落库与截图的文件选择器** —— 前者要看
`ApplyTool` 是否真的接受这些定义（界面报的计划/完成/跳过三个数就是为这一步准备的）；后者用的是
`Game.UI.Editor.DirectoryBrowserPanel`（官方自己的「选择文件」面板，带扩展名白名单，我们不写一行遍历），
它在**零售版**里到底画不画得出来只有实机能回答 —— 点不开就是 `SHOT_FAIL` 一句提示，表单其余部分不受影响，
日志里会有 `文件浏览器:` 那一行。

## 版本状态

- 本地 **0.9.0**（已构建，未实机完整验证，未发布）｜线上（Paradox Mods）**0.7.0**｜ModId **162361**。
- README 不再维护版本日志：发布文案的真值在 `Properties/PublishConfiguration.xml` 的 `ChangeLog`；版本史（0.5.0 → 0.10.0 计划、2026-10-11 审计记录）见 **`docs/history/版本史.md`**，当前迭代计划见 `开发计划-v0.10.0.md`。

---

# 设计决策与根因（按主题，一题一节）

## 上传这条链怎么跑（0.4.0）
游戏里点「生成蓝图」到「工坊里能看到」一共四步，**跨两台机器、一个公共仓库**，中间没有任何凭据：

1. **采集**（`Workshop/DistrictCapture.cs`）：选中市辖区 → 读边界环、四类四叉树、地形相对高差、资产表；每类都有条数上限（`CaptureModel.MAX_*`），超了直接失败，并把「哪一类、多少、上限多少」交给词条 `DUPLOAD_TOO_BIG`（上限是**条目数**，不是面积）。
2. **打包**（`Bpc/BpcCodec.cs` + `MetaWriter.cs` + `CoverSvg.cs`）：五节各自编码成 `BPC1` 定长记录块，按 sha256 前 16 位内容寻址；`meta.json` 只写 schema 要求的字段，封面是一张自绘 SVG。
3. **落草稿**（`Workshop/UploadService.cs`）：写到 `ModsData/BlueprintHub/drafts/<bpId>/`，**到此为止** —— 模组不持有任何能写公共仓库的凭据（这是有意的：客户端里塞可写 token = 谁的仓库都能推）。
4. **投递**（`scripts/ingest-draft.mjs`）：作者本机把草稿搬进工坊仓库（验 bpId/authorId 形状、逐节复算哈希、拒绝草稿目录里的陌生文件、同 ID 不同内容硬失败），顺带把待发布的署名发成 `profiles/<authorId>.json`（见下一节），再跑工坊的 `tools/build-catalog.mjs` 重建索引，最后由人 `git push`。

## 署名（昵称）这条写路径（0.6.0 → 0.8.0，一节说完）
「改昵称并保存到服务器」这句话在本项目里必须拆开答，因为**客户端没有任何写公共仓库的凭据**（这是硬约束，不是遗漏：可写 token 塞进分发给所有人的客户端 = 谁都能往公共仓库推东西）。所以做成了「本机立即生效 + 随投递发布 + 读回来对照」三段，每条通道的边界都标清楚：

| 通道 | 位置 | 跨用户读 | 谁写 | 何时生效 |
|---|---|---|---|---|
| 本机署名 | `ModsData/BlueprintHub/state/author.json` | **不能**（在玩家自己机器上） | `UploadService.SaveAuthorName()`，点保存那一下 | 立刻：`AuthorName()` 的缓存同时换掉，之后每张草稿 `meta.json` 的 `authorName` 都是它 |
| 待发布档 | `state/nickname-pending.json` | **不能** | 同上一条一起写 | 只是个「欠一次发布」的标记，被 ingest 消费后删除 |
| 工坊署名档 | 仓库 `profiles/<authorId>.json` | **能**（三个 CDN 镜像，与 catalog 同一条读路径） | 只有跑 `scripts/ingest-draft.mjs` 的作者本人 | **随时**：`node scripts/ingest-draft.mjs --profile-only` 只发署名、不动蓝图；投递草稿时也会顺路发 |
| 面板上那行「工坊上的署名」 | `ProfileService.ServerName` | — | 读上面那个文件 | 打开个人页时后台取一次，**5 分钟限流**（跟着 UI 刷新走 = 每帧一次网络请求，红线） |

**改名之后旧蓝图怎么办（一致性问题，0.6.0 之后想清楚的一条）**：`meta.json` 里的 `authorName` 是「这张蓝图发布那一刻作者叫什么」的快照，而 meta 与 blob 一旦写下不可变（内容寻址 + CDN 永久缓存的地基），所以**不能靠回写历史 meta 来改名**。做法是把 `profiles/<authorId>.json` 定成**作者显示名的唯一真值（身份层）**：工坊的 `build-catalog.mjs` 在生成 catalog 时按它解析 —— 分页里每张卡片的 `authorName`、`search.json` 的作者列、以及 `index.json` 新增的 `authors`（authorId → 当前显示名）都取身份层那一份，没有署名档的作者才退回 meta 快照。于是**改一次名、这个作者的所有蓝图同时改名**，面板上不会出现同一个人顶着两个名字（卡片、详情页、搜索结果、个人页「我发布的」读的都是同一份解析结果，客户端零改动）。代价与保险：改了 `profiles/` 必须重建 catalog，否则工坊 `--check` 会因为 `index.authors` 与分页内容对不上直接红（`--profile-only` 已经把「发布 + 重建 + 校验」串成一条命令）。历史 meta 里那份快照**有意留着**，它是出处信息（当时叫什么），不是显示依据。

界面上因此有四种状态，全走词条：与本机一致 / 工坊还是旧名字（新昵称随下一次投递更新）/ 有未投递的改动 / 从没发布过。**没做到的那一条要说清**：改完昵称不会**自动**出现在别人机器上 —— 中间那一步（写仓库）只有作者本人能做，`--profile-only` 只是把它从「等下一张蓝图」变成「随时可发」。真要玩家自己秒级发布，只有两种改法，都需要作者拍板：① 给客户端配一个能写仓库的 token（已被明确否决）；② 在 GitHub 前面挂一个有写权限的中转服务（那就不是「静态数据面 + 无服务器」这套架构了，还要配限流与内容审核）。**同一件事也说明白：现在这条投递链是作者本机的，非 owner 玩家的草稿与署名都还上不去 —— 那是 M4「一键投递 / PR 收件」要解的问题，不是昵称独有的。**

**「传一个只装署名 + 用户ID 的空蓝图包，让后端改名、把包删掉、回一个成功」——0.8.0 需求 10 问的这条，答复是：做不到，但你要的效果已经有了。** 三步各自卡在哪：① 「上传」这一步在这套架构里不存在 —— 客户端只写本机草稿箱，公共仓库的写权限只在 owner 手上（开头那条硬约束），数据面是三个只读 CDN 镜像，没有任何进程能接收 POST；② 「后端改完名再删掉这个包、返回成功」需要一个**有状态的写服务端**，那已经不是「静态数据面 + 无服务器」了（要它就得同时配凭据托管、限流与内容审核）；③ 「所有旧蓝图跟着改名」根本不需要回写历史 meta —— `profiles/<用户ID>.json` 就是身份层，重建 catalog 时那位作者的全部卡片、搜索结果与个人页都从它取名（上面那段已写明，工坊 `--check` 钉着一致性）。所以界面做的是：署名改动立刻落本机 + 记一份欠发布标记，由 `--profile-only` 随时发布，没同步上去的时候界面**照实说没同步**，不假装成功。

`ingest-draft` 对这份文件只做三件事：校验 `authorKey` 是 16 位小写十六进制、校验名字清洗后 4~48 字符（清洗规则与 C# `SanitizeNick`、工坊 builder 三处同源：去控制字符与 `| " \`，空格与 `<` `'` 允许），然后写进仓库并重建索引；不合格就**跳过且不消费**待发布档（下次还会再试）。**它不接受面板直接送来的任意字符串** —— 两处任一不过都进不了仓库。

**临时文件**（作者点名要自动清理）：载入时 `LocalLibrary.PurgeTemp()` 清整个 TempDir；面板关闭时再清一次（正在预览的封面用 pinned 名单保住）；封面缓存限量 240 个 / 160 MB，超了按最后访问时间淘汰；草稿箱只留最近 12 张；写入先落 `.tmp` 再改名，异常路径上 `.tmp` 必删；登出与卸载删掉头像缓存文件。上一版遗留的旧命名草稿/封面（bpId 换代之前的形状）也会被这一轮清理带走。

## 下载量与套用计数（0.8.0：点赞整条撤了）
**这一版删掉的东西**：卡片上的心、详情页那一行、`like` 这条命令，以及 `state/votes.json` 里 likes 那半边账（文件本身只剩套用次数一份账，键名也换成了 `state/applies.json`）。理由只有一条：需求 4 要的是「点赞实时」，而这条路在本架构里做不到 —— 客户端没有任何写公共仓库的凭据（这条纪律是作者定的，见上面《署名》那节），所以那颗心能数到的永远只有玩家自己那一下。**做不到实时就不摆按钮**，这是本轮的结论，不是偷懒。

**留下的那一个数**：下载量 = 套用次数。它是两笔账相加，两笔账的边界不同，别再混着讲：

| 来源 | 谁能看到 | 怎么涨 | 跨不跨机器 |
|---|---|---|---|
| 工坊 `stats/<作者键>/<bpId>.json` 的 `downloads` | 所有玩家 | 只有作者搬运时写；客户端不写 | 是（这就是公共那一份） |
| 本机 `ApplyLedger`（`state/applies.json`：蓝图 ID → 次数） | 只有这台机器的玩家 | 每真的套一次 +1，落盘在 `LocalLibrary` | 否，永不出机器 |

界面上没有任何「点一下 +1」的交互（`bph-stat-btn` 这类节点已经从 DOM 里消失，verify-ui 有断言钉着）；热度排序也只剩 downloads 一个来源 —— 工坊侧 `build-catalog.mjs` 的热度兜底与 `index.json` 的 `hotWeights` 都不再写 likes，客户端 `BrowseKit.Meta.WLikes` 恒为 0，老索引里若还留着 `hotWeights.likes` 也一律忽略（t3 有断言）。

**要让公共那份真的涨**，仍然只有文档里早就写过的两条路，都归作者拍板：B 计数回传 + 作者合并（零凭据、半自动，代价是多一个脚本和「玩家得把账本交上来」这一步）；C 中转写服务（全自动，代价是把写权限放到一个公开端点后面，必须配配额与封禁）。0.8.0 做的是 A：本机那份账是真的，公共那份不假装。

## 套用这条链怎么跑（0.8.0 需求 11）
**为什么不自己写实体**：CS2 里一条路 = node/edge/lane/segment/geometry/composition 十几张表，一栋楼 =
object/building/instance/lot/spawn 一整套，还要连电网水路、进存档、算维护费。手写这些必然做出
「看得见但存档里没有」或者「存档里有但模拟不认」的东西 —— 需求 11 要的是**真的落进存档**，所以模组只做一件事：
**把蓝图换算成一张计划表，逐帧交给游戏自己的建造管线**。

三段分工（`Workshop/ApplyService.cs` = 计划与状态，`Systems/Apply/BlueprintHubApplySystem.cs` = 投喂）：

1. **计划层（后台线程）**：取回内容包 → 解 BPC → 以「玩家当前选中的那块地」的中心重锚坐标 → 出计划表。
   这一段不碰 ECS（唯一碰的地方是记一个锚点 Entity）。没选中任何地就不给套，界面写 `APPLY_NEEDS_ANCHOR`：
   比起猜个坐标把一片城区糊在玩家脸上，一句「先选中一块地」更负责任。
2. **投喂层（游戏工具阶段）**：按游戏自己的时序建**定义实体**（`CreationDefinition` + 一个几何组件
   `NetCourse` / `ObjectDefinition` / `Zoning` + `Updated`），`Generate{Objects,Nodes,Zones}System` 在
   Modification1、`GenerateEdgesSystem` 在 Modification2（FACT：`SystemOrder.cs:95-111`）把定义变成 `Temp`
   预览，然后我们自己调一次 `UpdateSystem.Update(SystemUpdatePhase.ApplyTool)`（FACT：`ToolOutputSystem.cs:20-32`
   官方自己就是这么调的），`Apply*System` 把预览**就地**变真实体（FACT：`ApplyNetSystem.cs:691` 摘 `Temp`、
   加 `Applied+Created+Updated`，实体 id 不变）—— 与玩家按下「确认建造」跑的是同一批系统，所以路口合并、
   车道、花费、存档序列化全都自动成立。
   **为什么不注册成 `ToolBaseSystem`**：它的 `OnCreate` 按类名绑输入动作（`GetActionState("Apply", name)`），
   模组往 `ToolSystem.tools` 塞一个新工具要么抢按键、要么在 `ResetActions` 里拿到 null ProxyAction；
   而 `applyMode` 是 `protected set`，不成为当前工具就没人替我们跑 ApplyTool —— 于是这里自己调它。
3. **结算层**：`Created` 组件被 `CleanUpSystem` 摘掉之前抢先快照成撤销表（`SnapshotCreated`），
   「撤销这次套用」把这些实体逐帧交回游戏的拆除路径。计划数 / 投喂数 / 游戏报出的 `Warning` 数三个都上报到界面，
   投喂完一个实体都没有则报 `rejected`（那句「放下了」绝不会替游戏撒谎）。

**四条钉死的边界**：
- **每帧预算 `PER_FRAME = 600` 条定义**，投完才进 `ST_SETTLE`。满区蓝图几千条路段，一次全量结构性写入
  会让帧时间直接掉下来 —— 需求 8 的红线优先于「一秒套完」。定义实体挂着不拆 = 下一帧又生成一遍 = 同一栋楼放两次，
  所以每帧开头先 `DestroyBatch()`，这也是我们不是工具、吃不到官方 `DestroyDefinitions()` 的代价。
- **地形与区界不投**（下面那节）。
- **钱**：`ReadMoney` 在 ApplyTool 前抄一份 `PlayerMoney`，`RestoreMoney` 把这一次扣掉的差额原样加回去 ——
  套用不花玩家的建造费（`APPLY_NO_COST` 在 12 份语言表里就是这么讲的），但**放下去之后的维护费一点没改，
  仍由游戏照常计算**；异常路径也必须先 `RestoreMoney()` 再 `Fail()`，不然玩家会为一次失败的套用掏钱。
- **卸载**：`Shutdown()` 把在飞的定义收干净，路径不抛（需求 9）。

**这条链唯一没被本地门禁覆盖的一段**：t3、verify-ui、shot 能钉住计划表、状态机、契约字段与每一屏画面，
但「游戏是否真的接受这些定义」只能在实机上看 —— 所以 `ApplyService` 每一步都留了数字（计划 / 已投 / 跳过 /
Warning），实机一次就能定位是「计划错」「投喂被挡」还是「ApplyTool 拒绝」。这一版**作者实机之前不发布**。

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
- **套用时的地形**（M4，0.8.0 的结论）：**这一版没有投地形**。`TerrainSystem.ApplyBrush` 只有
  一条按帧时间缩放的 GPU 路径，一次调用做不出确定高差；区界（areas 节）投下去会把玩家自己画的行政边界顶掉。
  所以计划里遇到 terrain / areas 就计入 skipped，界面用 `APPLY_SKIP_TERRAIN` 明说「这一版不会改动地形高度与区界」，
  不拿「大概一样」冒充「套上了」。上面那句「先采样做差再报阈值」也随之作废：没有写入就没有对比对象。

## 3D 面貌图：为什么放 C# 画、种子怎么用、三个踩过的坑（0.9.0 需求 10）

> **这一节写的是 0.9.0 的实现。作者实机反馈「生成效果很一般」，0.10.0 要把它换成
> 连续地形网格 + 真实占地高度 + 真透视 —— 方案与那五个缺陷见 `开发计划-v0.10.0.md`。**
> 根因一句话：0.9.0 的地形是**体素**渲染（逐格挤方柱、栅格边界全露），那不是地形。

上传视图左边那块 845×520 的大图，从前是「一张 2D 区界多边形」，现在是**所选市辖区的等距 3D 面貌**：地形起伏取 `TerrainDeltasCm`、道路取 `Edges` 的真实走向（含贝塞尔）、建筑取 `Objects` 的真实位置。形状与细节刻意不追求精确（需求原话），要的是一眼看出这块地长什么样。

**为什么渲染放 C# 而不是 Cohtml**（这一条决定了整份实现）：

> 左边预览和封面**必须是同一份字节**，否则「和3D面貌图一样」就变成「再画一次 hoping 它一样」。

`Workshop/DistrictViz` 把 `Bpc/VizSvg` 渲染出的一张 SVG 落进已挂成虚拟主机的 `%TEMP%\BlueprintHub\`，**同一个 URL** 同时喂给 `<img>` 和那颗按钮 —— 所以「封面就等于左边这张」不是两句承诺，是同一个文件的同一个地址。顺带画图整段跑在后台线程，Cohtml 主线程一帧都不占（见《性能红线》那条）。

**为什么封面可以直接用 SVG**：schema 的 `cover` 只要求 `^preview/`，`scripts/ingest-draft.mjs:191` 明确放行 `.svg`，模组自己的默认封面 `preview/cover.svg` 早就是这么发的。所以 `UploadService.SetCoverFromViz` 不走 `AddShot`（那条只收 png/jpg，是给玩家挑的照片用的），而是把同一份文件挂成封面，一个字节都不转。

**种子怎么用**（需求要「每次都是新的」）：**真数据一个字不改** —— 地形、路网、建筑位置都是真的。种子只驱动三件表现层的事：相机方位（45° 的四个象限）、楼的视觉高度、光照方向。所以同一个区每次点长得不一样，但仍然是「这块地」。

**采集怎么不卡**：点上传按钮那一帧只改状态（`Request` 只记一个请求），真正的采集推到下一帧由 `DistrictViz.Tick` 做（挂在 `GetState` 里，没待办时**立刻返回**），画图丢线程池。采集走的是**同一条** `DistrictCapture.Run`，不另写一份 —— 两处各采一次迟早对不上。

### 三个坑（都写在代码注释里，这里再钉一遍，因为它们都属于「编译得过、门禁也绿、只有看图才发现」）

1. **楼不能按米给高度**。地形比例尺若按「最大高差铺满画布」反推，一片几乎全平的地会得到上百 px/m，于是按米给的 26m 楼被放大成 4600px 的针。比例尺先夹在 `[0.45, 6.0] px/m`，而**楼高一律用像素给**（7~22px），再除以比例尺换回米 —— 楼永远就那么高，与地形夸张程度无关。
2. **点在多边形内的除数不能用 `Math.Max(eps, dz)` 去夹**。写成这样会把所有**负的** dz 顶成 `+eps`，而区界有一半边是 z 递减的，那些交点 x 全算错、内外判反，地形被啃掉一块块（实拍里区界描边是完整六边形，地形却只剩一条斜带）。必须 `Math.Abs(dz) < eps` 单独判掉水平边。
3. **`tools/dev-preview.mjs` 是靠 `indexOf("\n        }")` 定位 `Locale.cs` 里那 12 张表的**。所以恢复/改动词条表时，花括号那两行**必须带 8 空格缩进** —— C# 不在乎，但缩进一丢，每张表就会一路读进下一张，十二种语言最后全变成最后一张（俄语）的内容，界面上表现为「所有中文都没了」。这条同样适用于任何改动 `Locale.cs` 表格边界的人。

t3 钉住了这三条能钉的部分：同种子逐字节相同 / 换种子必换 / 空采集也出一幅画 / 顶面是 2:1 菱形且四角对称 / **地形按区界裁剪且区内画满**（区界刻意用一个 z 递减的斜多边形 —— 用正方形会碰巧对，0.9.0 就是这样漏过去的）/ 节点数与体积封顶。渲染器本身能离线跑：t3 每次把四张样张落到 `%TEMP%\BlueprintHub\t3\viz-*.svg`，人眼可以直接开。

### 0.9.0 留下的两个缺陷 —— 已于 2026-10-11 修掉（v0.10.0 批次 A 的 B1/B2/B5）

- `DistrictViz.PruneOld()` **写了但从未被调用**（文件名带种子 ⇒ 永不重名、永不覆盖，每换一幅就在 `%TEMP%\BlueprintHub\` 落一个 ~250 KB 的 `viz-*.svg`，无人清理）→ **已接线（B1/B5）**：`Request()` 发出新请求时把旧图与历史残留一并收走 —— 删旧留新（只删当前世代 −1 及更早，不碰刚要发布那张）、发布前再 `File.Exists` 确认一次，不在就当失败走 `onError` 兜底。
- `VizCanvas` 的 `<img>` **没有 `onError`**（文件被删时界面留一个破碎图片图标）→ **已加（B2）**：viz 文件被清后（重开游戏 `PurgeTemp`、卸载、或 PruneOld 收走旧图）界面退回占位面板，并保留「换一幅」重试按钮。

仍欠的一条：`Tick` 目前**没有任何缓存**（B3，未做）—— 换一幅只是换种子、这块地的数据一个字没变，却要重跑一遍 `DistrictCapture.Run`（落叶四叉树 + 地形采样），连点 5 次就是主线程连卡 5 下。方案见 `开发计划-v0.10.0.md`。

## 区面板那颗按钮：三条根因与一次结构改造（0.5.5 → 0.8.0，一节说完）
「区面板的上传按钮测试好多次都没有」在实机上先后查出了**三条互不相干的根因**，之后又做了一次结构改造。四件事按发现顺序钉在这里，实机再出问题先对照这份清单排查：

1. **CSS 一份都没进去（0.5.5，样式根因）**。两份日志把现场钉死：`Logs/BlueprintHub.log` 里 section 已注册、登录态与头像都正常 —— 排除 C# 侧；`Player.log` 一行 `While executing JS coui://ui-mods/BlueprintHub.mjs:1311:23` —— 正是 JS 往 `<head>` appendChild 那个 `<style>` 的那一行，catch 住了异常，但**样式一份都没进去**：面板在游戏里是裸的，「没设计感」不是审美问题，是 CSS 根本没加载。修法：**样式改走官方通路** —— loader 读模块导出的 `hasCSS`，为真时把模块 URL 的 `.mjs` 换成 `.css` 去 XHR，200 才挂 `<link>`、才继续跑各家 registrar（官方研究语料 `ui-build-and-devloop.md` finding 8a/8b，FindIt / HallOfFame 等上架模组同款）。`.css` 由 `tools/emit-css.mjs` 从 `styles.ts` 的 `PANEL_CSS` 落盘（单一来源不变，check-css / 预览台 / verify-ui 都还读 styles.ts），csproj 里 **.css 缺失是 Error 不是 Warning** —— finding 8b 钉死：`hasCSS=true` 而 .css 404 时 loadCss 的回调永不触发，loader 计数器永远差一，**所有模组的 registrar 都不跑**。JS 注入那条路（`ensureStyles`）已删。
2. **`extend` 写进了没人看的副本（0.5.5，注入根因）**。`extend` 的实现只是 `override(path, name, cb(current))`，而「导出被读过一次就是值，不是订阅」—— 游戏面板模块在初始化时拿走了 map 的**引用**，我们 0.5.0 的回调返回的是**副本**，键写进了没人看的对象：extend 成功、无报错、section 不出现。语料里七个上架模组（Anarchy / Recolor / Platter / InfoLoom / Time2Work …）的回调都是原地改再 return 同一个对象；TransitTimetables 更进一步直接 `getModule` 拿活 map 写键。现在三条腿：`registry.get` 拿活 map 原地写 → `cs2/modding` 的 `getModule` 兜底 → `extend`（回调同样原地改），最后**读回 map 验证**再报 `hookok`，回执进 `BlueprintHub.log`，下次实机一眼能看出挂没挂上。
3. **`visible` 自锁（0.7.0，C# 根因 —— 0.5.5 那两条只修对了一半）**。钩子挂上了、日志明明白白写着「区面板钩子回执：挂上了」，按钮仍然不出现。把游戏的代码逐字读了一遍，根因在 C# 侧，而且和前端完全无关：

```csharp
// FACT：InfoSectionBase（ilspycmd 反编译 Game.dll）
public bool visible { get; protected set; }        // 自动属性 ⇒ 默认 false，基类不替我们置真
public void PerformUpdate() { OnPreUpdate(); if (m_Dirty) { Reset(); Update(); if (Visible()) OnProcess(); } }
private bool Visible() => visible && (!Destroyed || …) && (!UnderConstruction || …) …;
public void Write(IJsonWriter w) { if (Visible()) { w.TypeBegin(GetType().FullName); … } else w.WriteNull(); }
```

   我们把 `visible = JsHookOk` 写在 **OnProcess** 里 —— 而 OnProcess 只有 `Visible()` 为真时才会被调用，`Visible()` 的第一个条件就是 `visible`。**这是个自锁**：false → 不跑 OnProcess → 永远 false → `Write()` 送出 `null`。游戏渲染器对 null 是静默跳过的（FACT：UI bundle 里 `function XU({components,data}){ … data.map(t=>{ if(null==t) return; … }) }`），所以**既不显示、也不报错** —— 与作者看到的现场完全吻合。（如果数据送出去了而组件没注册，看到的会是红底黄字 `Unknown element type …`，实机从来没红过。）
   正解就是游戏自己的写法：`Game.UI.InGame.LevelSection` 在 **OnUpdate** 里 `base.visible = Visible(); if (base.visible) {…采样…}`（ilspycmd:135）。现在 `DistrictUploadSection.OnUpdate` 只做「选中的是不是市辖区 + 前端钩子在不在」这两个便宜判断并置 `visible`，采样仍留在 OnProcess（那里保证已经是个区）。顺带修掉同源的第二个洞：「选中的不是区时清空 `UploadService.ReadyDistrict`」那段以前也在 OnProcess 里，永远不跑，玩家从区切到建筑时上传目标会留在上一个区上。
4. **结构改造：并进游戏自己的那一排（0.8.0）**。把游戏活 map 里的 `ActionsSection` 组件包一层，按钮与面积数字进「删除」同一排的最右；包装成功时模组自己的那一格 `visible = false`，**结构上不可能出现两颗**；包不上就退回自己那一格，回执仍是 `actok|0/1`。同轮修掉「从区面板点了没反应」：`OpenUpload` 现在会 `SetVisible(true)`，因为那颗按钮长在**游戏的**面板里，玩家可能一次都没开过模组面板。

**这条留给以后的规矩**：实机回执要证明的是「数据送到了并被渲染」，不是「钩子挂上了」。所以 `DistrictUploadSectionView` 现在首次渲染会往 `Player.log` 打一行 `[BlueprintHub] 区面板条目已渲染 name=… areaU=… phase=…`。下次实机三种情况一眼分开：没有这行 = C# 没送出去；有这行但看不见 = 样式/布局；有这行且看得见 = 修好了。前端没挂上时 C# 干脆不送：`Cmd("hookok|0")` 会把 `visible` 关掉 —— 不这么做的话游戏的 `selectedInfoSectionComponents[type]` 取到 `undefined`，React 就是一条控制台报错（卸载安全那节有对应条目）。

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

## 文案为什么绕一大圈（需求 4 的架构决定）
桥层 JSON 里**没有任何成品句子**，只有词条 slug 与数字；句子在游戏本地化词典里（`Locale.BuildPanelMap` 注册 12 个语言），
前端用 `cs2/l10n` 的 `useLocalization().translate(key, fallback)` 取词。三个理由：
1. 键形如 `Options.BLUEPRINT_HUB.<SLUG>[BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.<SLUG>]`，
   BridgeTheLanguageGap 会把 identifier 命中模组 setting.id 的词条归入「模组选项及说明」→ 玩家侧十种语言由它机翻，我们不必自己交。
2. 前端硬编码中文 = 翻不动（TrafficToolEssentials 的面板就是这个毛病），所以 `tools/check-copy.mjs` 直接把这条钉成门禁。
3. `useLocalization()` 返回的是 `{translate, unitSettings}` 而**不是**扁平词典（游戏 UI bundle 里 `dc()` 的实现）——
   按 `bag[key]` 取值取不到东西，这个坑在兄弟模组的旧写法里踩过一次。

## 兼容性
零 Harmony：不与任何模组抢补丁、不引入共享 `0Harmony.dll` 的版本抢占问题。市辖区面板那颗上传按钮同样是零侵入（继承 `InfoSectionBase` + `AddBottomSection`，整条故事见上面《区面板那颗按钮》一节），所以整支模组没有 Harmony 依赖 —— 游戏大版本改了内部实现，最坏结果是那颗按钮不出现，而主面板会显示兜底入口（`hooks.districtSection` 报假阳性这件事已被 `cmd("hookok")` 堵掉）。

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

还没做但已知的：`DistrictCapture` 的地形采样上限是 `MAX_TERRAIN_SAMPLES = 1048576`（超了自动放大步长），点击那一下是同步的，实测可能几百毫秒到几秒 —— 这一段**只能在游戏里量**，量出来慢就改成「先粗采样占位、后台补细节」，不改判据。**0.9.0 的 3D 面貌图已经先按后一条做了**：点上传按钮那一帧只记请求（`DistrictViz.Request`），采集推到下一帧（`DistrictViz.Tick`），画图整段在后台线程。

## 卸载安全（需求 9：删了模组要能回到原版）
判据是三条：**存档里没有我们的东西**、**模组没了之后不再有任何代码在跑**、**没挂上钩子时游戏也不报错**。

- **不写存档**（机器证据，不是推测）：全仓库搜 `IComponentData` / `ISharedComponentData` / `IBufferElementData` / `AddComponentData` / `SetComponent` / `CreateEntity` / `Instantiate` / `ISerialization` / `ContentManager` / `PrefabRef` → **0 命中**；对游戏数据只有 `HasComponent` / `GetComponentData` / `GetBuffer` 三种只读用法。落盘只进 `ModsData/BlueprintHub/` 与 `%TEMP%/BlueprintHub/`，都是本模组私有目录。所以「取消订阅 / 删文件夹」之后进存档 = 原版行为，没有孤儿实体。
- **在飞的活儿全部作废**：`CatalogService.CancelAll()` / `DetailService.CancelAll()` / `ProfileService.CancelAll()` 在 UISystem `OnDestroy` 与 `OnDispose` 两处都调；后台请求全部带 `CancellationToken`（0.4.0 有三处写的是 `CancellationToken.None`，卸载后还会继续写临时目录并刷超时日志）。
- **词条源按官方成对接口摘掉**：`LocalizationManager.RemoveSource(localeId, source)`（FACT：ilspycmd 反编译 Colossal.Localization.dll:357），12 个语言 × 2 份源都存了引用，`OnDispose` 逐个摘。
- **区面板那条条目不会留下报错**：`InfoSectionBase` 只有 `AddBottomSection`，**没有**移除口（FACT：`m_BottomSections` 是 private）→ 所以做的是「让 C# 明确知道前端没挂上组件时干脆不送」：`Cmd("hookok|0")` 会把 `visible` 关掉。不这么做的话游戏的 `selectedInfoSectionComponents[type]` 取到 `undefined`，React 就是一条控制台报错。
- **条目自身不抛**：`OnProcess` / `OnWriteProperties` 整段包 try（游戏的 `PerformUpdate` 不 catch，FACT：`SelectedInfoUISystem.cs:554`），属性先取成局部变量再一次性写出 —— 中途抛异常会截断整块 `bottomSections`，坏掉的就是整个区面板而不是我们那一格。
- **临时产物不留**：`OnDestroy` 删头像缓存、`Flush` 落投票计数；`AddHostLocation` 有配对的 `RemoveHostLocation`。

仍需实机确认的两条（离线测不到，别当已验）：① 游戏的设置文件里本模组那一段在模组消失后是否被静默忽略；② 读档重建世界时 `BlueprintHubUISystem.OnCreate` 是否会被再跑一次（若会，`AddHostLocation` / `AddBinding` 的重复注册都各自包了 try，最坏是日志里一条警告，不会崩）。

## 闪退怎么归因（别猜，看 dump）
`%LOCALLOW%\Colossal Order\Cities Skylines II\.cache\backtrace\crashpad\reports\*.dmp` 是游戏的 crashpad 落盘处，
一个 dmp 一次事件（`metadata` 里还带着上传回执）。minidump 可以自己解析：
stream 6 = 异常记录（`code` 在 +8、`ExceptionAddress` 在 +24、参数从 +32 起），stream 4 = 模块表（本机实测 stride 108，
`base` 在 +0、`size` 在 +8、`nameRVA` 在 +20，UTF-16 串），拿地址去模块区间里查就得到「崩在哪个 dll + 偏移」。
`0xc0000005` 是真访问违例；`0x0517a7ed` 是 CLR 的托管异常 / ANR 上报（`ANRException: Blocked thread detected.` = 主线程卡住被看门狗记一笔），
不是同一种事。2026-09-28 那六条记录里三条真崩溃全部落在游戏自己的 `Cities2_Data\Plugins\x86_64\lib_burst_generated.dll + 0x164e3ea`。

## 投递与计数接上免费中转写服务（0.9.0 需求 6 的方案）
作者问「上传后为什么要进入队列，GitHub 上没看到数据传过来，直接上传就好了」。客户端不带写凭据（硬约束），公共仓库只读 CDN，所以**直接上传在纯静态数据面上不存在** —— 需要一个有状态的写服务端。方案（已定稿，未部署）：
- **读**（浏览/详情/下载）：保持现在的三个免费 CDN 镜像，零成本、可扩到上万玩家。
- **写**（上传/署名/计数）：一条免费的 serverless 写通道 —— Cloudflare Worker + KV/R2 队列。玩家上传 = 发一个只读快照给 Worker，Worker 把它存进 R2 队列并回「已送达」；后台 cron 定时把队列**批量合并**成一次仓库提交、跑 `build-catalog.mjs` 重建索引，再推回工坊仓库。GitHub API 配额与重建成本因此与玩家数量解耦：一万次上传也只是一次 commit + 一次 rebuild。
- 客户端新增「已送达 / 已排队 / 已发布」三态：送出即反馈，作者合并后才显示「已发布」。
- 代价：需要一个公开写端点 → 必须配配额/限流/封禁与内容审核；端点密钥放服务端，客户端仍只拿只读公钥。
- **部署需要作者提供**：一个免费 Worker 账号 + 一把仓库级 secret token（只放服务端，绝不进客户端）。这一步卡在账号资产上，作者点头再动。
