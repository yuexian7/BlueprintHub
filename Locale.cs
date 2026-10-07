using System;
using System.Collections.Generic;
using BlueprintHub.Bpc;
using Colossal;
using Game.Settings;

namespace BlueprintHub
{
    /// <summary>
    /// 全部玩家可见文案的唯一出处。两条注册路径（键名口径都有机器证据，不是自造的）：
    ///
    ///  ① <see cref="LocaleSource"/> —— 选项页。FACT：Game.Modding.ModSetting 提供
    ///     GetSettingsLocaleID / GetOptionTabLocaleID / GetOptionGroupLocaleID /
    ///     GetOptionLabelLocaleID / GetOptionDescLocaleID（decompiled/Game/Modding/ModSetting.cs:303-328）。
    ///  ② <see cref="PanelLocaleSource"/> —— 面板。键形如
    ///     Options.BLUEPRINT_HUB.&lt;SLUG&gt;[BlueprintHub.BlueprintHub.BlueprintHubMod.Panel.&lt;SLUG&gt;]，
    ///     前端用 cs2/l10n 的 useLocalization / &lt;Localized&gt; 渲染 —— 只有走这条路，
    ///     BridgeTheLanguageGap 才能 Hook Translate 把面板翻成玩家自己的语言（与已上架的 BusLineAutoStops 同一套）。
    ///
    /// 语言范围（本版如实交代）：面板的 12 个官方语言各有一份表 —— zh-HANS / zh-HANT / en-US / de-DE / es-ES /
    /// fr-FR / it-IT / ja-JP / ko-KR / pl-PL / pt-BR / ru-RU 全在本文件里，键集由 tools/check-copy.mjs 钉成与 en-US 一致；
    /// 其中 zh-HANS / zh-HANT / en-US 三份由我逐条对过官方语言包用词，其余九份按各语言的游戏 UI 口径译出。
    /// 官方语言之外的 locale（例如自定义语言包）仍回退 en-US，交给玩家的 BridgeTheLanguageGap 机翻 —— 那条路要求源文本是英文，兜底不许换成别的语言。
    /// 用词对照见 research/official-terms.md（从游戏本地化导出里取的：UI透明度 / 排序方式 / 区块 / 市辖区 / 功能区 / 设施 …）。
    /// </summary>
    internal static class LocaleTable
    {
        private static readonly string[] kLocales =
        {
            "de-DE", "en-US", "es-ES", "fr-FR", "it-IT", "ja-JP",
            "ko-KR", "pl-PL", "pt-BR", "ru-RU", "zh-HANS", "zh-HANT"
        };

        public static string[] Locales { get { return kLocales; } }

        private static string s_Active = "en-US";

        /// <summary>C# 侧运行时取词用（面板不再自己拼文案，但日志与降级提示还要）。禁用全局 activeLocale 的老毛病：这里只由 Mod 入口显式设一次。</summary>
        public static void SetActiveLocale(string locale)
        {
            if (string.IsNullOrEmpty(locale)) return;
            for (int i = 0; i < kLocales.Length; i++)
                if (string.Equals(kLocales[i], locale, StringComparison.OrdinalIgnoreCase))
                {
                    s_Active = kLocales[i];
                    return;
                }
            // 官方语言之外的 locale（例如自定义语言包）：认前缀，zh-* 走繁体/简体的决定交给上面，其余落英文
            if (locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) s_Active = "zh-HANS";
            else s_Active = "en-US";
        }

        public static string ActiveLocale { get { return s_Active; } }

        private static bool IsZh(string locale)
        {
            return !string.IsNullOrEmpty(locale) && locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }

        // ==================== ① 选项页 ====================

        /// <summary>选项页词条（dot-slug）。非中英语言由 BuildEntries 合并英文兜底。</summary>
        private static Dictionary<string, string> Option(string locale)
        {
            if (IsZh(locale)) return locale.IndexOf("HANT", StringComparison.OrdinalIgnoreCase) >= 0 ? ZhTw() : Zh();
            return En();
        }

        private static Dictionary<string, string> Zh() => new Dictionary<string, string>
        {
            { "mod.name", "蓝图工坊" },
            { "tab.mod", "模组" },
            { "tab.about", "关于" },
            { "group.panel", "面板" },
            { "group.keys", "快捷键" },
            { "group.about", "链接" },

            { "opacity.label", "面板透明度" },
            { "opacity.desc", "调整面板背景的透明度。" },
            { "key.label", "打开 / 关闭蓝图工坊" },
            { "key.desc", "也可以点击游戏画面左上角的蓝图工坊按钮。" },

            { "version.label", "模组版本" },
            { "version.desc", "有新版本时会在模组页面更新。" },
            { "author.label", "作者" },
            { "kofi.label", "请我喝杯咖啡" },
            { "kofi.desc", "支持后续开发。" },
            { "forum.label", "论坛页面" },
            { "forum.desc", "反馈问题与建议。" },
            { "rainbow.label", "RAINBOW 官网" },
            { "rainbow.desc", "打开 RAINBOW 系列作品主页。" },
        };

        private static Dictionary<string, string> ZhTw() => new Dictionary<string, string>
        {
            { "mod.name", "藍圖工坊" },
            { "tab.mod", "模組" },
            { "tab.about", "關於" },
            { "group.panel", "面板" },
            { "group.keys", "快捷鍵" },
            { "group.about", "連結" },

            { "opacity.label", "面板透明度" },
            { "opacity.desc", "調整面板背景的透明度。" },
            { "key.label", "開啟 / 關閉藍圖工坊" },
            { "key.desc", "也可以點擊遊戲畫面左上角的藍圖工坊按鈕。" },

            { "version.label", "模組版本" },
            { "version.desc", "有新版本時會在模組頁面更新。" },
            { "author.label", "作者" },
            { "kofi.label", "請我喝杯咖啡" },
            { "kofi.desc", "支持後續開發。" },
            { "forum.label", "論壇頁面" },
            { "forum.desc", "回饋問題與建議。" },
            { "rainbow.label", "RAINBOW 官網" },
            { "rainbow.desc", "開啟 RAINBOW 系列作品首頁。" },
        };

        private static Dictionary<string, string> En() => new Dictionary<string, string>
        {
            { "mod.name", "Blueprint Hub" },
            { "tab.mod", "Mods" },
            { "tab.about", "About" },
            { "group.panel", "Panel" },
            { "group.keys", "Shortcuts" },
            { "group.about", "Links" },

            { "opacity.label", "Panel Transparency" },
            { "opacity.desc", "Adjusts the transparency of the panel background." },
            { "key.label", "Open or close Blueprint Hub" },
            { "key.desc", "The Blueprint Hub button at the top left works too." },

            { "version.label", "Mod Version" },
            { "version.desc", "New versions are listed on the mod page." },
            { "author.label", "Author" },
            { "kofi.label", "Buy me a coffee" },
            { "kofi.desc", "Supports future development." },
            { "forum.label", "Forum Thread" },
            { "forum.desc", "Bug reports and suggestions." },
            { "rainbow.label", "RAINBOW Site" },
            { "rainbow.desc", "Open the RAINBOW series page." },
        };

        /// <summary>
        /// 缺键一律先补英文再交出去：字典里少一个键，框架会走 KeyNotFound（已上架的兄弟模组为此专门做了合并兜底）。
        /// </summary>
        private static Dictionary<string, string> MergeEn(Dictionary<string, string> d)
        {
            Dictionary<string, string> en = En();
            Dictionary<string, string> o = new Dictionary<string, string>(en.Count + d.Count);
            foreach (KeyValuePair<string, string> kv in en) o[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, string> kv in d) o[kv.Key] = kv.Value;
            return o;
        }

        public static Dictionary<string, string> BuildEntries(BlueprintHubSetting setting, string locale)
        {
            Dictionary<string, string> d = MergeEn(Option(locale));
            Dictionary<string, string> o = new Dictionary<string, string>();
            o[setting.GetSettingsLocaleID()] = d["mod.name"];
            o[setting.GetOptionTabLocaleID(BlueprintHubSetting.kTabMod)] = d["tab.mod"];
            o[setting.GetOptionTabLocaleID(BlueprintHubSetting.kTabAbout)] = d["tab.about"];
            o[setting.GetOptionGroupLocaleID(BlueprintHubSetting.kGroupPanel)] = d["group.panel"];
            o[setting.GetOptionGroupLocaleID(BlueprintHubSetting.kGroupKeys)] = d["group.keys"];
            o[setting.GetOptionGroupLocaleID(BlueprintHubSetting.kAboutGroup)] = d["group.about"];

            o[setting.GetOptionLabelLocaleID("PanelOpacitySlider")] = d["opacity.label"];
            o[setting.GetOptionDescLocaleID("PanelOpacitySlider")] = d["opacity.desc"];
            o[setting.GetOptionLabelLocaleID("TogglePanelBinding")] = d["key.label"];
            o[setting.GetOptionDescLocaleID("TogglePanelBinding")] = d["key.desc"];

            o[setting.GetOptionLabelLocaleID("AboutVersion")] = d["version.label"];
            o[setting.GetOptionDescLocaleID("AboutVersion")] = d["version.desc"];
            o[setting.GetOptionLabelLocaleID("AboutAuthor")] = d["author.label"];
            o[setting.GetOptionLabelLocaleID("LinkKofi")] = d["kofi.label"];
            o[setting.GetOptionDescLocaleID("LinkKofi")] = d["kofi.desc"];
            o[setting.GetOptionLabelLocaleID("LinkForum")] = d["forum.label"];
            o[setting.GetOptionDescLocaleID("LinkForum")] = d["forum.desc"];
            o[setting.GetOptionLabelLocaleID("LinkRainbow")] = d["rainbow.label"];
            o[setting.GetOptionDescLocaleID("LinkRainbow")] = d["rainbow.desc"];
            return o;
        }

        // ==================== ② 面板 ====================

        /// <summary>
        /// 面板 slug 表：**12 个官方语言各有一份**（需求 5），zh-HANS / zh-HANT / en-US 与其余九份全在本文件里。
        /// 键集由 tools/check-copy.mjs 钉死成完全一致（十二份都对齐 en-US）；官方语言之外的 locale（自定义语言包）落 en-US，
        /// 交给玩家的 BridgeTheLanguageGap 机翻 —— 那条路要求源文本是英文，所以兜底不许换成别的语言。
        /// </summary>
        private static Dictionary<string, string> Panel(string locale)
        {
            switch (locale)
            {
                case "de-DE": return PanelDe();
                case "es-ES": return PanelEs();
                case "fr-FR": return PanelFr();
                case "it-IT": return PanelIt();
                case "ja-JP": return PanelJa();
                case "ko-KR": return PanelKo();
                case "pl-PL": return PanelPl();
                case "pt-BR": return PanelPtBr();
                case "ru-RU": return PanelRu();
                case "en-US": return PanelEn();
                default:
                    if (IsZh(locale)) return locale.IndexOf("HANT", StringComparison.OrdinalIgnoreCase) >= 0 ? PanelZhTw() : PanelZh();
                    return PanelEn();
            }
        }

        private static Dictionary<string, string> PanelZh() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "蓝图工坊" },
            { "DEV_TAG", "测试数据" },

            // ---- 类型（0.4.0 作者重划：全部 + 7 类；措辞逐字照作者给的定义，别自作主张改「工业区」「教育区」）----
            { "TYPE_TITLE", "类型" },
            { "CAT_all", "全部" },
            { "CAT_residential", "住宅区" },
            { "CAT_commercial", "商业区" },
            { "CAT_industrial", "产业区" },
            { "CAT_park", "公园区" },
            { "CAT_education", "文教区" },
            { "CAT_transit", "交通枢纽区" },
            { "CAT_public_service", "公共服务区" },
            { "DESC_residential", "以居民住宅为主体的社区，可以混合商业/办公等" },
            { "DESC_commercial", "以商业街区、中大型商场或商业/办公高楼等为主体的社区" },
            { "DESC_industrial", "以工业设施、资源设施、科技园区或仓储等为主体的社区" },
            { "DESC_park", "以公园绿化、开放空间或景点地标等为主体的社区" },
            { "DESC_education", "以教育建筑、科研机构、校园设施等为主体的社区" },
            { "DESC_transit", "以客运设施、货运设施、大型立交或复杂路网组成的区域" },
            { "DESC_public_service", "以政府机构、公共服务设施等为主体的社区" },

            // ---- 面积档（0.4.0 起一律按 u：1u = 一个可划分单元格 = 8m×8m）----
            { "AREA_TITLE", "面积" },
            { "AREA_all", "全部" },
            { "AREA_small", "小 · <1000u" },
            { "AREA_medium", "中 · 1000~4000u" },
            { "AREA_large", "大 · >4000u" },
            { "SORT_TITLE", "排序方式" },
            { "SORT_weekly", "最热门" },
            { "SORT_uploadTime", "最近更新" },
            { "SORT_createdDesc", "最晚创建" },
            { "SORT_createdAsc", "最早创建" },
            { "SORT_areaDesc", "面积最大" },
            { "SORT_areaAsc", "面积最小" },
            { "SORT_nameAsc", "名称 A→Z" },
            { "SORT_nameDesc", "名称 Z→A" },

            { "TILE_HINT", "1u = 8m × 8m（单元格面积）　1 地图区块 ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "搜索……" },

            // ---- 顶栏：0.4.0 起右上角是账号按钮，上传改到市辖区面板 ----
            { "UPLOAD_HINT", "分享蓝图请进入市辖区面板上传！" },
            { "ACCOUNT_LOGIN", "登录" },
            { "ACCOUNT_PROFILE_TIP", "个人资料" },
            { "ACCOUNT_LOGIN_TIP", "登录 Paradox 账号后才能上传蓝图" },

            { "DUPLOAD_BTN", "上传蓝图" },
            { "DUPLOAD_TITLE", "上传蓝图" },
            { "DUPLOAD_NAME_LABEL", "蓝图名称" },
            { "DUPLOAD_CAT_LABEL", "社区类型" },
            { "DUPLOAD_DESC_LABEL", "简介（可留空）" },
            { "DUPLOAD_SUBMIT", "生成蓝图" },
            { "DUPLOAD_CANCEL", "取消" },
            { "DUPLOAD_NONE", "先选中一个市辖区再上传。" },
            { "DUPLOAD_BUSY", "正在采集这个市辖区……" },
            { "DUPLOAD_OK", "蓝图已生成，在草稿箱里：{path}" },
            { "DUPLOAD_PARTIAL", "蓝图已生成，但有 {n} 项没采到。" },
            { "DUPLOAD_FAIL", "生成失败：{err}" },
            { "DUPLOAD_TOO_BIG", "这个市辖区内容太多（{n}，单张上限 {max}），请拆成几个小区再上传。" },
            { "DUPLOAD_OUTBOX", "投递方法：把整个文件夹放进工坊仓库的 blueprints/ 再提交。" },
            { "DUPLOAD_COPY", "选中路径" },

            { "BTN_CLOSE", "关闭" },
            { "BTN_BACK", "返回" },
            { "BTN_CLEAR", "清空筛选" },
            { "BTN_RETRY", "重试" },
            { "HOTKEY_TIP", "{key} 打开 / 关闭" },

            // ---- 分页条（需求 6：一排 4 张 × 5 排 = 一页 20 张，两端各加一颗直跳键）----
            { "PAGER_FIRST", "第一页" },
            { "PAGER_LAST", "最后一页" },

            // ---- 个人页（需求 4：已登录时点右上角那颗进这里，不是平台账号页）----
            { "PROFILE_KEY", "用户ID：" },
            { "PROFILE_SIGNED_IN", "已登录 Paradox 账号" },
            { "PROFILE_NOT_SIGNED_IN", "未登录：登录后才能上传蓝图" },
            { "PROFILE_DRAFTS", "草稿箱（{n}）" },
            { "PROFILE_DRAFT_NOTE", "最多留 {max} 张，超了自动删最旧的。" },
            { "PROFILE_DRAFTS_EMPTY", "还没有草稿：选中一个市辖区，在它的面板里点「上传蓝图」。" },
            { "PROFILE_MINE", "我发布的（{n}）" },
            { "PROFILE_MINE_NOTE", "按本机用户ID在工坊目录里匹配；工坊不展示任何账号信息。" },
            { "NICK_EDIT", "改昵称" },
            { "NICK_SAVE", "保存" },
            { "NICK_CANCEL", "取消" },
            { "NICK_SAVED", "昵称已保存：本机立刻生效，并会随下一次蓝图投递发布到工坊。" },
            { "NICK_BAD", "昵称要 4~48 个字符。" },
            { "NICK_IO", "昵称没存上：本机目录写不进去。" },
            { "NICK_SERVER_OK", "工坊上的署名：{name}（与本机一致）" },
            { "NICK_SERVER_WAIT", "工坊上还是「{name}」：新昵称随下一次投递更新。" },
            { "NICK_SERVER_WAIT_NONE", "新昵称还没上工坊：投递下一张草稿时一起发布。" },
            { "NICK_SERVER_NONE", "署名还没上过工坊：投递第一张蓝图时一起发布。" },
            { "PROFILE_MINE_EMPTY", "工坊目录里还没有你发布的蓝图。" },

            // ---- 详情页（需求 7）：只讲这张蓝图由什么组成，句子在这里，数据在 C# ----
            { "DETAIL_LOADING", "正在读取这张蓝图……" },
            { "DETAIL_ERR", "详情没拿到：工坊没有响应，或这个版本已经不在仓库里。" },
            { "DETAIL_NODESC", "作者没有留下简介。" },
            { "DETAIL_FACTS", "构成" },
            { "DETAIL_DISTRICT", "原市辖区" },
            { "DETAIL_SIZE", "面积" },
            { "DETAIL_EXTENT", "外接尺寸" },
            { "DETAIL_BUILDINGS", "建筑" },
            { "DETAIL_PROPS", "道具与树木" },
            { "DETAIL_ZONES", "划分地块" },
            { "DETAIL_ROADS", "路段" },
            { "DETAIL_BYTES", "数据包" },
            { "DETAIL_CREATED", "创建时间" },
            { "DETAIL_UPDATED", "最近更新" },
            { "DETAIL_GAMEBUILD", "游戏版本" },
            { "DETAIL_SECTIONS", "分节（内容寻址）" },
            { "DETAIL_ASSETS", "资产（{n}）" },
            { "SECTION_EMPTY", "（空节）" },
            { "SECTION_terrain", "地形" },
            { "SECTION_nets", "路网" },
            { "SECTION_objects", "物件" },
            { "SECTION_zones", "功能区" },
            { "SECTION_areas", "区界" },

            // ---- 套用（需求 7 的诚实版本：能说什么说什么，不给按下去没反应的按钮）----
            { "APPLY_TITLE", "套用这张蓝图" },
            { "APPLY_NOTE", "本版本还不能把它放进你的城市：往存档里造东西必须先做实机验证，所以这里只如实列出它的构成。" },
            { "APPLY_NEEDS_MOD", "里面有 {n} 项来自模组资产，缺对应模组时套上去不会完整。" },
            { "APPLY_VANILLA", "全部资产都来自游戏本体。" },

            // ---- 上传规格（需求 7：封面与截图的标准拟一份并标在上传界面上）----
            { "SPEC_TITLE", "封面与截图规格" },
            { "SPEC_COVER", "封面 16:9，推荐 640×360，SVG 或 PNG，单张 ≤512 KB（超了面板不显示）。" },
            { "SPEC_SHOTS", "截图同样 16:9、单张 ≤512 KB、最多 3 张；本版本先只收封面那一张。" },
            { "SPEC_LIMIT", "整包上限 24 MB：内容多的区请拆成几个小区分别上传。" },
            { "SPEC_TEXT", "名称 ≤48 字，简介 ≤2000 字；图里别拍到账号信息。" },
            { "TERRAIN_TITLE", "地形晕渲预览" },
            { "TERRAIN_RANGE", "高程 {min} ~ {max} m · 采样 {step} m（取自蓝图自带的地形节）" },
            { "TERRAIN_MISS", "地形预览略过：这一节没读到。" },
            { "TERRAIN_BIG", "地形数据 {kb} KB，超过预览上限，略过。" },

            { "CARD_AREA", "{u}u · {tiles} 区块" },
            { "CARD_AREA_TINY", "不足 1u" },
            { "CARD_LIKE_TIP", "点赞" },
            { "CARD_USE_TIP", "套用次数" },
            { "CARD_LIKED_TIP", "本机已经点过" },
            { "CARD_USED_TIP", "本机已经记过" },
            { "STATS_NOTE", "数字来自工坊的计数文件：你在本机点的那一下立刻显示给自己，等作者把计数发布到工坊才会算进别人看到的数。" },
            { "ANONYMOUS", "匿名玩家" },

            { "AGO_NOW", "刚刚" },
            { "AGO_MIN", "{n} 分钟前" },
            { "AGO_HOUR", "{n} 小时前" },
            { "AGO_DAY", "{n} 天前" },
            { "AGO_MONTH", "{n} 个月前" },
            { "AGO_YEAR", "{n} 年前" },

            { "STATUS_LOADING", "正在加载蓝图……" },
            { "ERR_TITLE", "无法连接工坊" },
            { "EMPTY_TITLE", "工坊还没有蓝图" },
            { "EMPTY_HINT", "有人上传并通过校验后，蓝图就会出现在这里。" },
            { "NORESULT_TITLE", "没有符合条件的蓝图" },
            { "NORESULT_HINT", "换个关键词，或者把面积改回「全部」。" },
            { "PAGER_TOTAL", "共 {total} 张" },
            { "TRUNC_NOTE", "工坊条目较多，仅显示前 {max} 张。" },

            { "VOTE_LIKE_DONE", "已点赞（本机计数）。" },
            { "VOTE_USE_DONE", "已记录一次套用（本机计数）。" },
            { "VOTE_DUP", "同一张蓝图只能加一次。" },
        };

        private static Dictionary<string, string> PanelZhTw() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "藍圖工坊" },
            { "DEV_TAG", "測試資料" },

            { "TYPE_TITLE", "類型" },
            { "CAT_all", "全部" },
            { "CAT_residential", "住宅區" },
            { "CAT_commercial", "商業區" },
            { "CAT_industrial", "產業區" },
            { "CAT_park", "公園區" },
            { "CAT_education", "文教區" },
            { "CAT_transit", "交通樞紐區" },
            { "CAT_public_service", "公共服務區" },
            { "DESC_residential", "以居民住宅為主體的社區，可以混合商業/辦公等" },
            { "DESC_commercial", "以商業街區、中大型商場或商業/辦公高樓等為主體的社區" },
            { "DESC_industrial", "以工業設施、資源設施、科技園區或倉儲等為主體的社區" },
            { "DESC_park", "以公園綠化、開放空間或景點地標等為主體的社區" },
            { "DESC_education", "以教育建築、科研機構、校園設施等為主體的社區" },
            { "DESC_transit", "以客運設施、貨運設施、大型立交或複雜路網組成的區域" },
            { "DESC_public_service", "以政府機構、公共服務設施等為主體的社區" },

            { "AREA_TITLE", "面積" },
            { "AREA_all", "全部" },
            { "AREA_small", "小 · <1000u" },
            { "AREA_medium", "中 · 1000~4000u" },
            { "AREA_large", "大 · >4000u" },
            { "SORT_TITLE", "排序方式" },
            { "SORT_weekly", "最熱門" },
            { "SORT_uploadTime", "最近更新" },
            { "SORT_createdDesc", "最晚建立" },
            { "SORT_createdAsc", "最早建立" },
            { "SORT_areaDesc", "面積最大" },
            { "SORT_areaAsc", "面積最小" },
            { "SORT_nameAsc", "名稱 A→Z" },
            { "SORT_nameDesc", "名稱 Z→A" },

            { "TILE_HINT", "1u = 8m × 8m（單元格面積）　1 地圖區塊 ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "搜尋……" },

            { "UPLOAD_HINT", "分享藍圖請進入市轄區面板上傳！" },
            { "ACCOUNT_LOGIN", "登入" },
            { "ACCOUNT_PROFILE_TIP", "個人資料" },
            { "ACCOUNT_LOGIN_TIP", "登入 Paradox 帳號後才能上傳藍圖" },

            { "DUPLOAD_BTN", "上傳藍圖" },
            { "DUPLOAD_TITLE", "上傳藍圖" },
            { "DUPLOAD_NAME_LABEL", "藍圖名稱" },
            { "DUPLOAD_CAT_LABEL", "社區類型" },
            { "DUPLOAD_DESC_LABEL", "簡介（可留空）" },
            { "DUPLOAD_SUBMIT", "產生藍圖" },
            { "DUPLOAD_CANCEL", "取消" },
            { "DUPLOAD_NONE", "先選取一個市轄區再上傳。" },
            { "DUPLOAD_BUSY", "正在擷取這個市轄區……" },
            { "DUPLOAD_OK", "藍圖已產生，在草稿箱裡：{path}" },
            { "DUPLOAD_PARTIAL", "藍圖已產生，但有 {n} 項沒擷取到。" },
            { "DUPLOAD_FAIL", "產生失敗：{err}" },
            { "DUPLOAD_TOO_BIG", "這個市轄區內容太多（{n}，單張上限 {max}），請拆成幾個小區再上傳。" },
            { "DUPLOAD_OUTBOX", "投遞方法：把整個資料夾放進工坊倉庫的 blueprints/ 再提交。" },
            { "DUPLOAD_COPY", "選取路徑" },

            { "BTN_CLOSE", "關閉" },
            { "BTN_BACK", "返回" },
            { "BTN_CLEAR", "清除篩選" },
            { "BTN_RETRY", "重試" },
            { "HOTKEY_TIP", "{key} 開啟 / 關閉" },

            { "PAGER_FIRST", "第一頁" },
            { "PAGER_LAST", "最後一頁" },

            { "PROFILE_KEY", "用戶ID：" },
            { "PROFILE_SIGNED_IN", "已登入 Paradox 帳號" },
            { "PROFILE_NOT_SIGNED_IN", "未登入：登入後才能上傳藍圖" },
            { "PROFILE_DRAFTS", "草稿箱（{n}）" },
            { "PROFILE_DRAFT_NOTE", "最多留 {max} 張，超過自動刪除最舊的。" },
            { "PROFILE_DRAFTS_EMPTY", "還沒有草稿：選取一個市轄區，在它的面板裡點「上傳藍圖」。" },
            { "PROFILE_MINE", "我發布的（{n}）" },
            { "PROFILE_MINE_NOTE", "依本機用戶ID在工坊目錄裡比對；工坊不展示任何帳號資訊。" },
            { "NICK_EDIT", "改暱稱" },
            { "NICK_SAVE", "儲存" },
            { "NICK_CANCEL", "取消" },
            { "NICK_SAVED", "暱稱已儲存：本機立刻生效，並會隨下一次藍圖投遞發布到工坊。" },
            { "NICK_BAD", "暱稱要 4~48 個字元。" },
            { "NICK_IO", "暱稱沒存上：本機目錄寫不進去。" },
            { "NICK_SERVER_OK", "工坊上的署名：{name}（與本機一致）" },
            { "NICK_SERVER_WAIT", "工坊上還是「{name}」：新暱稱隨下一次投遞更新。" },
            { "NICK_SERVER_WAIT_NONE", "新暱稱還沒上工坊：投遞下一張草稿時一起發布。" },
            { "NICK_SERVER_NONE", "署名還沒上過工坊：投遞第一張藍圖時一起發布。" },
            { "PROFILE_MINE_EMPTY", "工坊目錄裡還沒有你發布的藍圖。" },

            { "DETAIL_LOADING", "正在讀取這張藍圖……" },
            { "DETAIL_ERR", "詳情沒拿到：工坊沒有回應，或這個版本已不在倉庫裡。" },
            { "DETAIL_NODESC", "作者沒有留下簡介。" },
            { "DETAIL_FACTS", "組成" },
            { "DETAIL_DISTRICT", "原市轄區" },
            { "DETAIL_SIZE", "面積" },
            { "DETAIL_EXTENT", "外接尺寸" },
            { "DETAIL_BUILDINGS", "建築" },
            { "DETAIL_PROPS", "物件與樹木" },
            { "DETAIL_ZONES", "劃分地塊" },
            { "DETAIL_ROADS", "路段" },
            { "DETAIL_BYTES", "資料包" },
            { "DETAIL_CREATED", "建立時間" },
            { "DETAIL_UPDATED", "最近更新" },
            { "DETAIL_GAMEBUILD", "遊戲版本" },
            { "DETAIL_SECTIONS", "分節（內容尋址）" },
            { "DETAIL_ASSETS", "資產（{n}）" },
            { "SECTION_EMPTY", "（空節）" },
            { "SECTION_terrain", "地形" },
            { "SECTION_nets", "路網" },
            { "SECTION_objects", "物件" },
            { "SECTION_zones", "功能區" },
            { "SECTION_areas", "區界" },

            { "APPLY_TITLE", "套用這張藍圖" },
            { "APPLY_NOTE", "本版本還不能把它放進你的城市：往存檔裡造東西必須先過實機驗證，所以這裡只如實列出它的組成。" },
            { "APPLY_NEEDS_MOD", "其中有 {n} 項來自模組資產，缺對應模組時套上去不會完整。" },
            { "APPLY_VANILLA", "全部資產都來自遊戲本體。" },

            { "SPEC_TITLE", "封面與截圖規格" },
            { "SPEC_COVER", "封面 16:9，建議 640×360，SVG 或 PNG，單張 ≤512 KB（超過面板不顯示）。" },
            { "SPEC_SHOTS", "截圖同樣 16:9、單張 ≤512 KB、最多 3 張；本版本先只收封面那一張。" },
            { "SPEC_LIMIT", "整包上限 24 MB：內容多的區請拆成幾個小區分別上傳。" },
            { "SPEC_TEXT", "名稱 ≤48 字，簡介 ≤2000 字；圖裡別拍到帳號資訊。" },
            { "TERRAIN_TITLE", "地形暈渲預覽" },
            { "TERRAIN_RANGE", "高程 {min} ~ {max} m · 取樣 {step} m（取自藍圖自帶的地形節）" },
            { "TERRAIN_MISS", "地形預覽略過：這一節沒讀到。" },
            { "TERRAIN_BIG", "地形資料 {kb} KB，超過預覽上限，略過。" },

            { "CARD_AREA", "{u}u · {tiles} 區塊" },
            { "CARD_AREA_TINY", "不足 1u" },
            { "CARD_LIKE_TIP", "點讚" },
            { "CARD_USE_TIP", "套用次數" },
            { "CARD_LIKED_TIP", "本機已經點過" },
            { "CARD_USED_TIP", "本機已經記過" },
            { "STATS_NOTE", "數字來自工坊的計數檔案：你在本機點的那一下立刻顯示給自己，等作者把計數發布到工坊才會算進別人看到的數。" },
            { "ANONYMOUS", "匿名玩家" },

            { "AGO_NOW", "剛剛" },
            { "AGO_MIN", "{n} 分鐘前" },
            { "AGO_HOUR", "{n} 小時前" },
            { "AGO_DAY", "{n} 天前" },
            { "AGO_MONTH", "{n} 個月前" },
            { "AGO_YEAR", "{n} 年前" },

            { "STATUS_LOADING", "正在載入藍圖……" },
            { "ERR_TITLE", "無法連線工坊" },
            { "EMPTY_TITLE", "工坊還沒有藍圖" },
            { "EMPTY_HINT", "有人上傳並通過驗證後，藍圖就會出現在這裡。" },
            { "NORESULT_TITLE", "沒有符合條件的藍圖" },
            { "NORESULT_HINT", "換個關鍵字，或把面積改回「全部」。" },
            { "PAGER_TOTAL", "共 {total} 張" },
            { "TRUNC_NOTE", "工坊項目較多，僅顯示前 {max} 張。" },

            { "VOTE_LIKE_DONE", "已點讚（本機計數）。" },
            { "VOTE_USE_DONE", "已記錄一次套用（本機計數）。" },
            { "VOTE_DUP", "同一張藍圖只能加一次。" },
        };

        private static Dictionary<string, string> PanelEn() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Blueprint Hub" },
            { "DEV_TAG", "Test data" },

            { "TYPE_TITLE", "Type" },
            { "CAT_all", "All" },
            { "CAT_residential", "Residential" },
            { "CAT_commercial", "Commercial" },
            { "CAT_industrial", "Industrial" },
            { "CAT_park", "Park" },
            { "CAT_education", "Education & Research" },
            { "CAT_transit", "Transit Hub" },
            { "CAT_public_service", "Public Services" },
            { "DESC_residential", "Neighborhoods centered on housing, which may mix in shops or offices" },
            { "DESC_commercial", "Neighborhoods centered on retail streets, mid-to-large malls or commercial and office towers" },
            { "DESC_industrial", "Neighborhoods centered on industry, resource facilities, tech parks or warehousing" },
            { "DESC_park", "Neighborhoods centered on parks and greenery, open space or landmark attractions" },
            { "DESC_education", "Neighborhoods centered on schools, research institutions or campus facilities" },
            { "DESC_transit", "Areas built around passenger or freight facilities, major interchanges or complex road networks" },
            { "DESC_public_service", "Neighborhoods centered on government offices and public service facilities" },

            { "AREA_TITLE", "Size" },
            { "AREA_all", "All" },
            { "AREA_small", "Small · <1000u" },
            { "AREA_medium", "Medium · 1000-4000u" },
            { "AREA_large", "Large · >4000u" },
            { "SORT_TITLE", "Sort by" },
            { "SORT_weekly", "Most popular" },
            { "SORT_uploadTime", "Recently updated" },
            { "SORT_createdDesc", "Newest created" },
            { "SORT_createdAsc", "Oldest created" },
            { "SORT_areaDesc", "Largest size" },
            { "SORT_areaAsc", "Smallest size" },
            { "SORT_nameAsc", "Name A→Z" },
            { "SORT_nameDesc", "Name Z→A" },

            { "TILE_HINT", "1u = one zoning cell, 8m × 8m · 1 map tile ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Search…" },

            { "UPLOAD_HINT", "To share a blueprint, upload it from the district panel!" },
            { "ACCOUNT_LOGIN", "Sign in" },
            { "ACCOUNT_PROFILE_TIP", "Profile" },
            { "ACCOUNT_LOGIN_TIP", "Sign in to your Paradox account to upload blueprints" },

            { "DUPLOAD_BTN", "Upload blueprint" },
            { "DUPLOAD_TITLE", "Upload blueprint" },
            { "DUPLOAD_NAME_LABEL", "Blueprint name" },
            { "DUPLOAD_CAT_LABEL", "Community type" },
            { "DUPLOAD_DESC_LABEL", "Description (optional)" },
            { "DUPLOAD_SUBMIT", "Create blueprint" },
            { "DUPLOAD_CANCEL", "Cancel" },
            { "DUPLOAD_NONE", "Select a district first." },
            { "DUPLOAD_BUSY", "Capturing this district…" },
            { "DUPLOAD_OK", "Blueprint created, in your drafts: {path}" },
            { "DUPLOAD_PARTIAL", "Blueprint created, {n} item(s) could not be captured." },
            { "DUPLOAD_FAIL", "Failed to create: {err}" },
            { "DUPLOAD_TOO_BIG", "This district has too much content ({n}, limit {max} per blueprint). Split it into smaller districts." },
            { "DUPLOAD_OUTBOX", "To submit: drop the whole folder into blueprints/ in the workshop repo and commit." },
            { "DUPLOAD_COPY", "Select path" },

            { "BTN_CLOSE", "Close" },
            { "BTN_BACK", "Back" },
            { "BTN_CLEAR", "Clear filters" },
            { "BTN_RETRY", "Retry" },
            { "HOTKEY_TIP", "{key} to open or close" },

            { "PAGER_FIRST", "First page" },
            { "PAGER_LAST", "Last page" },

            { "PROFILE_KEY", "Author ID: " },
            { "PROFILE_SIGNED_IN", "Signed in to Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Not signed in: sign in to upload blueprints" },
            { "PROFILE_DRAFTS", "Drafts ({n})" },
            { "PROFILE_DRAFT_NOTE", "Up to {max} drafts are kept; the oldest go first." },
            { "PROFILE_DRAFTS_EMPTY", "No drafts yet: select a district and use Upload blueprint in its panel." },
            { "PROFILE_MINE", "Yours ({n})" },
            { "PROFILE_MINE_NOTE", "Matched against your local author ID; the workshop never shows account details." },
            { "NICK_EDIT", "Edit nickname" },
            { "NICK_SAVE", "Save" },
            { "NICK_CANCEL", "Cancel" },
            { "NICK_SAVED", "Nickname saved: it applies here at once and goes live with your next blueprint submission." },
            { "NICK_BAD", "The nickname must be 4-48 characters." },
            { "NICK_IO", "Could not save the nickname: the local folder is not writable." },
            { "NICK_SERVER_OK", "Name on the workshop: {name} (matches this device)" },
            { "NICK_SERVER_WAIT", "The workshop still shows {name}: the new name goes live with your next submission." },
            { "NICK_SERVER_WAIT_NONE", "The new name is not on the workshop yet: it publishes with your next draft." },
            { "NICK_SERVER_NONE", "No name on the workshop yet: it publishes with your first blueprint." },
            { "PROFILE_MINE_EMPTY", "Nothing you published is in the workshop yet." },

            { "DETAIL_LOADING", "Reading this blueprint…" },
            { "DETAIL_ERR", "Couldn't load the details: the workshop didn't answer, or this version is no longer in the repo." },
            { "DETAIL_NODESC", "The author left no description." },
            { "DETAIL_FACTS", "Contents" },
            { "DETAIL_DISTRICT", "Source district" },
            { "DETAIL_SIZE", "Area" },
            { "DETAIL_EXTENT", "Bounding size" },
            { "DETAIL_BUILDINGS", "Buildings" },
            { "DETAIL_PROPS", "Props and trees" },
            { "DETAIL_ZONES", "Zoned lots" },
            { "DETAIL_ROADS", "Road segments" },
            { "DETAIL_BYTES", "Data package" },
            { "DETAIL_CREATED", "Created" },
            { "DETAIL_UPDATED", "Last update" },
            { "DETAIL_GAMEBUILD", "Game build" },
            { "DETAIL_SECTIONS", "Sections (content-addressed)" },
            { "DETAIL_ASSETS", "Assets ({n})" },
            { "SECTION_EMPTY", "(empty)" },
            { "SECTION_terrain", "Terrain" },
            { "SECTION_nets", "Road network" },
            { "SECTION_objects", "Objects" },
            { "SECTION_zones", "Zones" },
            { "SECTION_areas", "District borders" },

            { "APPLY_TITLE", "Apply this blueprint" },
            { "APPLY_NOTE", "This version can't place it in your city yet: writing into a save has to pass live testing first, so this page only reports what the blueprint contains." },
            { "APPLY_NEEDS_MOD", "{n} of its assets come from mods; applying without them would be incomplete." },
            { "APPLY_VANILLA", "Every asset comes from the base game." },

            { "SPEC_TITLE", "Cover and screenshot spec" },
            { "SPEC_COVER", "Cover 16:9, 640×360 recommended, SVG or PNG, up to 512 KB (bigger covers are skipped)." },
            { "SPEC_SHOTS", "Screenshots: same 16:9, up to 512 KB each, at most 3. This version only takes the cover." },
            { "SPEC_LIMIT", "Whole package up to 24 MB: split a packed district into several smaller ones." },
            { "SPEC_TEXT", "Name up to 48 characters, description up to 2000. Keep account details out of the images." },
            { "TERRAIN_TITLE", "Terrain relief preview" },
            { "TERRAIN_RANGE", "Heights {min} to {max} m · sample {step} m (from the blueprint’s own terrain section)" },
            { "TERRAIN_MISS", "Terrain preview skipped: this section could not be read." },
            { "TERRAIN_BIG", "Terrain data is {kb} KB, over the preview cap; skipped." },

            { "CARD_AREA", "{u}u · {tiles} tiles" },
            { "CARD_AREA_TINY", "Under 1u" },
            { "CARD_LIKE_TIP", "Like" },
            { "CARD_USE_TIP", "Times applied" },
            { "CARD_LIKED_TIP", "Already liked on this device" },
            { "CARD_USED_TIP", "Already counted on this device" },
            { "STATS_NOTE", "These counts come from the workshop's stats file: your tap shows for you right away, and reaches everyone once the author publishes the counts." },
            { "ANONYMOUS", "Anonymous" },

            { "AGO_NOW", "Just now" },
            { "AGO_MIN", "{n} min ago" },
            { "AGO_HOUR", "{n} h ago" },
            { "AGO_DAY", "{n} d ago" },
            { "AGO_MONTH", "{n} mo ago" },
            { "AGO_YEAR", "{n} y ago" },

            { "STATUS_LOADING", "Loading blueprints…" },
            { "ERR_TITLE", "Can't reach the workshop" },
            { "EMPTY_TITLE", "No blueprints yet" },
            { "EMPTY_HINT", "Blueprints appear here once someone uploads and they pass validation." },
            { "NORESULT_TITLE", "No matching blueprints" },
            { "NORESULT_HINT", "Try another keyword, or set Size to All." },
            { "PAGER_TOTAL", "{total} blueprints" },
            { "TRUNC_NOTE", "Large workshop: showing the first {max} only." },

            { "VOTE_LIKE_DONE", "Liked (counted on this device)." },
            { "VOTE_USE_DONE", "Apply recorded (this device)." },
            { "VOTE_DUP", "Each blueprint can only be counted once." },
        };

        // ---- 其余 9 个官方语言各一份面板表；键集与 PanelEn 完全一致（tools/check-copy.mjs 的 [1] 会钉这一点）----

        private static Dictionary<string, string> PanelDe() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Blaupausen-Werkstatt" },
            { "DEV_TAG", "Testdaten" },

            { "TYPE_TITLE", "Typ" },
            { "CAT_all", "Alle" },
            { "CAT_residential", "Wohngebiet" },
            { "CAT_commercial", "Gewerbegebiet" },
            { "CAT_industrial", "Industriegebiet" },
            { "CAT_park", "Park" },
            { "CAT_education", "Bildung und Forschung" },
            { "CAT_transit", "Verkehrsdrehscheibe" },
            { "CAT_public_service", "Öffentliche Dienste" },
            { "DESC_residential", "Nachbarschaft mit Schwerpunkt Wohnraum, kann Geschäfte oder Büros mischen" },
            { "DESC_commercial", "Nachbarschaft mit Schwerpunkt Geschäftsstraßen, mittelgroßen bis großen Einkaufszentren oder Geschäfts- und Bürotürmen" },
            { "DESC_industrial", "Nachbarschaft mit Schwerpunkt Industrie, Rohstoffanlagen, Technologieparks oder Lagerhaltung" },
            { "DESC_park", "Nachbarschaft mit Schwerpunkt Parks und Grünflächen, offenen Räumen oder Sehenswürdigkeiten" },
            { "DESC_education", "Nachbarschaft mit Schwerpunkt Schulen, Forschungsinstituten oder Campus-Anlagen" },
            { "DESC_transit", "Gebiet rund um Personen- oder Güterverkehrsanlagen, große Knotenpunkte oder komplexe Straßennetze" },
            { "DESC_public_service", "Nachbarschaft mit Schwerpunkt Behörden und öffentlichen Diensteinrichtungen" },

            { "AREA_TITLE", "Größe" },
            { "AREA_all", "Alle" },
            { "AREA_small", "Klein · <1000u" },
            { "AREA_medium", "Mittel · 1000-4000u" },
            { "AREA_large", "Groß · >4000u" },
            { "SORT_TITLE", "Sortierung" },
            { "SORT_weekly", "Beliebteste" },
            { "SORT_uploadTime", "Zuletzt aktualisiert" },
            { "SORT_createdDesc", "Neueste erstellt" },
            { "SORT_createdAsc", "Älteste erstellt" },
            { "SORT_areaDesc", "Größte Fläche" },
            { "SORT_areaAsc", "Kleinste Fläche" },
            { "SORT_nameAsc", "Name A→Z" },
            { "SORT_nameDesc", "Name Z→A" },

            { "TILE_HINT", "1u = ein Zellenfeld, 8m × 8m · 1 Kartenkachel ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Suchen…" },

            { "UPLOAD_HINT", "Um eine Blaupause zu teilen, lade sie im Distrikt-Panel hoch!" },
            { "ACCOUNT_LOGIN", "Anmelden" },
            { "ACCOUNT_PROFILE_TIP", "Profil" },
            { "ACCOUNT_LOGIN_TIP", "Melde dich bei deinem Paradox-Konto an, um Blaupausen hochzuladen" },

            { "DUPLOAD_BTN", "Blaupause hochladen" },
            { "DUPLOAD_TITLE", "Blaupause hochladen" },
            { "DUPLOAD_NAME_LABEL", "Name der Blaupause" },
            { "DUPLOAD_CAT_LABEL", "Nachbarschaftstyp" },
            { "DUPLOAD_DESC_LABEL", "Beschreibung (optional)" },
            { "DUPLOAD_SUBMIT", "Blaupause erstellen" },
            { "DUPLOAD_CANCEL", "Abbrechen" },
            { "DUPLOAD_NONE", "Wähle zuerst einen Distrikt." },
            { "DUPLOAD_BUSY", "Dieser Distrikt wird erfasst…" },
            { "DUPLOAD_OK", "Blaupause erstellt, in deinen Entwürfen: {path}" },
            { "DUPLOAD_PARTIAL", "Blaupause erstellt, {n} Objekt(e) konnten nicht erfasst werden." },
            { "DUPLOAD_FAIL", "Erstellung fehlgeschlagen: {err}" },
            { "DUPLOAD_TOO_BIG", "Dieser Distrikt enthält zu viel ({n}, Grenze {max} pro Blaupause). Teile ihn in kleinere Distrikte." },
            { "DUPLOAD_OUTBOX", "Zum Einreichen: Lege den gesamten Ordner in blueprints/ im Werkstatt-Repo und commite ihn." },
            { "DUPLOAD_COPY", "Pfad auswählen" },

            { "BTN_CLOSE", "Schließen" },
            { "BTN_BACK", "Zurück" },
            { "BTN_CLEAR", "Filter zurücksetzen" },
            { "BTN_RETRY", "Erneut versuchen" },
            { "HOTKEY_TIP", "{key} zum Öffnen oder Schließen" },

            { "PAGER_FIRST", "Erste Seite" },
            { "PAGER_LAST", "Letzte Seite" },

            { "PROFILE_KEY", "Autoren-ID: " },
            { "PROFILE_SIGNED_IN", "Bei Paradox angemeldet" },
            { "PROFILE_NOT_SIGNED_IN", "Nicht angemeldet: Melde dich an, um Blaupausen hochzuladen" },
            { "PROFILE_DRAFTS", "Entwürfe ({n})" },
            { "PROFILE_DRAFT_NOTE", "Bis zu {max} Entwürfe bleiben; die ältesten werden zuerst gelöscht." },
            { "PROFILE_DRAFTS_EMPTY", "Noch keine Entwürfe: Wähle einen Distrikt und nutze „Blaupause hochladen“ in seinem Panel." },
            { "PROFILE_MINE", "Deine ({n})" },
            { "PROFILE_MINE_NOTE", "Abgeglichen mit deinem lokalen Autoren-ID; die Werkstatt zeigt nie Kontodaten." },
            { "NICK_EDIT", "Spitznamen ändern" },
            { "NICK_SAVE", "Speichern" },
            { "NICK_CANCEL", "Abbrechen" },
            { "NICK_SAVED", "Spitzname gespeichert: er gilt sofort lokal und geht mit der nächsten Blueprint-Einreichung online." },
            { "NICK_BAD", "Der Spitzname muss 4-48 Zeichen lang sein." },
            { "NICK_IO", "Spitzname nicht gespeichert: der lokale Ordner ist nicht beschreibbar." },
            { "NICK_SERVER_OK", "Name in der Werkstatt: {name} (stimmt mit diesem Gerät überein)" },
            { "NICK_SERVER_WAIT", "Die Werkstatt zeigt noch {name}: der neue Name geht mit der nächsten Einreichung online." },
            { "NICK_SERVER_WAIT_NONE", "Der neue Name ist noch nicht in der Werkstatt: er wird mit dem nächsten Entwurf veröffentlicht." },
            { "NICK_SERVER_NONE", "Noch kein Name in der Werkstatt: er wird mit dem ersten Blueprint veröffentlicht." },
            { "PROFILE_MINE_EMPTY", "Noch nichts von dir Veröffentlichtes ist in der Werkstatt." },

            { "DETAIL_LOADING", "Blaupause wird gelesen…" },
            { "DETAIL_ERR", "Details konnten nicht geladen werden: Die Werkstatt antwortet nicht, oder diese Version ist nicht mehr im Repo." },
            { "DETAIL_NODESC", "Der Autor hat keine Beschreibung hinterlassen." },
            { "DETAIL_FACTS", "Inhalt" },
            { "DETAIL_DISTRICT", "Quelldistrikt" },
            { "DETAIL_SIZE", "Fläche" },
            { "DETAIL_EXTENT", "Ausdehnung" },
            { "DETAIL_BUILDINGS", "Gebäude" },
            { "DETAIL_PROPS", "Objekte und Bäume" },
            { "DETAIL_ZONES", "Zonierte Flächen" },
            { "DETAIL_ROADS", "Straßenabschnitte" },
            { "DETAIL_BYTES", "Datenpaket" },
            { "DETAIL_CREATED", "Erstellt" },
            { "DETAIL_UPDATED", "Letzte Aktualisierung" },
            { "DETAIL_GAMEBUILD", "Spielversion" },
            { "DETAIL_SECTIONS", "Abschnitte (inhaltsadressiert)" },
            { "DETAIL_ASSETS", "Assets ({n})" },
            { "SECTION_EMPTY", "(leer)" },
            { "SECTION_terrain", "Gelände" },
            { "SECTION_nets", "Straßennetz" },
            { "SECTION_objects", "Objekte" },
            { "SECTION_zones", "Zonen" },
            { "SECTION_areas", "Distriktgrenzen" },

            { "APPLY_TITLE", "Blaupause anwenden" },
            { "APPLY_NOTE", "Diese Version kann sie noch nicht in deine Stadt setzen: Schreiben in einen Spielstand braucht erst echte Tests, daher listet diese Seite nur den Inhalt der Blaupause." },
            { "APPLY_NEEDS_MOD", "{n} seiner Assets stammen aus Mods; ohne sie wäre das Anwenden unvollständig." },
            { "APPLY_VANILLA", "Alle Assets stammen vom Basisspiel." },

            { "SPEC_TITLE", "Vorgaben für Titelbild und Screenshots" },
            { "SPEC_COVER", "Titelbild 16:9, empfohlen 640×360, SVG oder PNG, bis 512 KB (größere Titelbilder werden übersprungen)." },
            { "SPEC_SHOTS", "Screenshots: ebenfalls 16:9, je bis 512 KB, höchstens 3. Diese Version nimmt nur das Titelbild." },
            { "SPEC_LIMIT", "Gesamtpaket bis 24 MB: Teile einen vollen Distrikt in mehrere kleinere." },
            { "SPEC_TEXT", "Name bis 48 Zeichen, Beschreibung bis 2000. Keine Kontodaten in den Bildern." },
            { "TERRAIN_TITLE", "Terrain-Reliefvorschau" },
            { "TERRAIN_RANGE", "Höhen {min} bis {max} m · Raster {step} m (aus dem Terrain-Abschnitt des Blueprints)" },
            { "TERRAIN_MISS", "Terrainvorschau übersprungen: Abschnitt nicht lesbar." },
            { "TERRAIN_BIG", "Terraindaten {kb} KB, über dem Limit für die Vorschau; übersprungen." },

            { "CARD_AREA", "{u}u · {tiles} Kacheln" },
            { "CARD_AREA_TINY", "Unter 1u" },
            { "CARD_LIKE_TIP", "Gefällt mir" },
            { "CARD_USE_TIP", "Angewendet" },
            { "CARD_LIKED_TIP", "Auf diesem Gerät bereits geliked" },
            { "CARD_USED_TIP", "Auf diesem Gerät bereits gezählt" },
            { "STATS_NOTE", "Diese Zahlen stammen aus der Statistikdatei der Werkstatt: Dein Tipp ist sofort für dich sichtbar, für alle anderen nach der nächsten Veröffentlichung." },
            { "ANONYMOUS", "Anonym" },

            { "AGO_NOW", "Gerade eben" },
            { "AGO_MIN", "vor {n} Min" },
            { "AGO_HOUR", "vor {n} Std" },
            { "AGO_DAY", "vor {n} Tagen" },
            { "AGO_MONTH", "vor {n} Monaten" },
            { "AGO_YEAR", "vor {n} Jahren" },

            { "STATUS_LOADING", "Blaupausen werden geladen…" },
            { "ERR_TITLE", "Werkstatt nicht erreichbar" },
            { "EMPTY_TITLE", "Noch keine Blaupausen" },
            { "EMPTY_HINT", "Blaupausen erscheinen hier, sobald jemand eine hochlädt und sie die Prüfung besteht." },
            { "NORESULT_TITLE", "Keine passenden Blaupausen" },
            { "NORESULT_HINT", "Versuche ein anderes Suchwort oder setze die Größe auf „Alle“." },
            { "PAGER_TOTAL", "{total} Blaupausen" },
            { "TRUNC_NOTE", "Große Werkstatt: nur die ersten {max} werden angezeigt." },

            { "VOTE_LIKE_DONE", "Gefällt mir (auf diesem Gerät gezählt)." },
            { "VOTE_USE_DONE", "Anwendung erfasst (dieses Gerät)." },
            { "VOTE_DUP", "Jede Blaupause zählt nur einmal." },
        };

        private static Dictionary<string, string> PanelEs() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Taller de planos" },
            { "DEV_TAG", "Datos de prueba" },

            { "TYPE_TITLE", "Tipo" },
            { "CAT_all", "Todos" },
            { "CAT_residential", "Residencial" },
            { "CAT_commercial", "Comercial" },
            { "CAT_industrial", "Industrial" },
            { "CAT_park", "Parque" },
            { "CAT_education", "Educación e investigación" },
            { "CAT_transit", "Nodo de transporte" },
            { "CAT_public_service", "Servicios públicos" },
            { "DESC_residential", "Vecindarios centrados en viviendas, pueden mezclar tiendas u oficinas" },
            { "DESC_commercial", "Vecindarios centrados en calles comerciales, centros comerciales medianos o grandes, o torres comerciales y de oficinas" },
            { "DESC_industrial", "Vecindarios centrados en industria, instalaciones de recursos, parques tecnológicos o almacenes" },
            { "DESC_park", "Vecindarios centrados en parques y zonas verdes, espacios abiertos o monumentos" },
            { "DESC_education", "Vecindarios centrados en escuelas, institutos de investigación o instalaciones universitarias" },
            { "DESC_transit", "Zonas en torno a instalaciones de pasajeros o carga, grandes intercambiadores o redes viales complejas" },
            { "DESC_public_service", "Vecindarios centrados en oficinas gubernamentales y servicios públicos" },

            { "AREA_TITLE", "Tamaño" },
            { "AREA_all", "Todos" },
            { "AREA_small", "Pequeño · <1000u" },
            { "AREA_medium", "Mediano · 1000-4000u" },
            { "AREA_large", "Grande · >4000u" },
            { "SORT_TITLE", "Ordenar por" },
            { "SORT_weekly", "Más popular" },
            { "SORT_uploadTime", "Actualizado recientemente" },
            { "SORT_createdDesc", "Creado más reciente" },
            { "SORT_createdAsc", "Creado más antiguo" },
            { "SORT_areaDesc", "Tamaño mayor" },
            { "SORT_areaAsc", "Tamaño menor" },
            { "SORT_nameAsc", "Nombre A→Z" },
            { "SORT_nameDesc", "Nombre Z→A" },

            { "TILE_HINT", "1u = una celda de zonificación, 8m × 8m · 1 bloque del mapa ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Buscar…" },

            { "UPLOAD_HINT", "Para compartir un plano, súbelo desde el panel del distrito." },
            { "ACCOUNT_LOGIN", "Iniciar sesión" },
            { "ACCOUNT_PROFILE_TIP", "Perfil" },
            { "ACCOUNT_LOGIN_TIP", "Inicia sesión en tu cuenta de Paradox para subir planos" },

            { "DUPLOAD_BTN", "Subir plano" },
            { "DUPLOAD_TITLE", "Subir plano" },
            { "DUPLOAD_NAME_LABEL", "Nombre del plano" },
            { "DUPLOAD_CAT_LABEL", "Tipo de vecindario" },
            { "DUPLOAD_DESC_LABEL", "Descripción (opcional)" },
            { "DUPLOAD_SUBMIT", "Crear plano" },
            { "DUPLOAD_CANCEL", "Cancelar" },
            { "DUPLOAD_NONE", "Selecciona primero un distrito." },
            { "DUPLOAD_BUSY", "Capturando este distrito…" },
            { "DUPLOAD_OK", "Plano creado, en tus borradores: {path}" },
            { "DUPLOAD_PARTIAL", "Plano creado, no se pudieron capturar {n} elemento(s)." },
            { "DUPLOAD_FAIL", "Error al crear: {err}" },
            { "DUPLOAD_TOO_BIG", "Este distrito tiene demasiado contenido ({n}, límite {max} por plano). Divídelo en distritos más pequeños." },
            { "DUPLOAD_OUTBOX", "Para enviar: suelta la carpeta entera en blueprints/ del repositorio del taller y haz commit." },
            { "DUPLOAD_COPY", "Seleccionar ruta" },

            { "BTN_CLOSE", "Cerrar" },
            { "BTN_BACK", "Atrás" },
            { "BTN_CLEAR", "Quitar filtros" },
            { "BTN_RETRY", "Reintentar" },
            { "HOTKEY_TIP", "{key} para abrir o cerrar" },

            { "PAGER_FIRST", "Primera página" },
            { "PAGER_LAST", "Última página" },

            { "PROFILE_KEY", "ID del autor: " },
            { "PROFILE_SIGNED_IN", "Conectado a Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Sin conexión: inicia sesión para subir planos" },
            { "PROFILE_DRAFTS", "Borradores ({n})" },
            { "PROFILE_DRAFT_NOTE", "Se guardan hasta {max} borradores; los más antiguos se eliminan primero." },
            { "PROFILE_DRAFTS_EMPTY", "Aún no hay borradores: selecciona un distrito y usa Subir plano en su panel." },
            { "PROFILE_MINE", "Los tuyos ({n})" },
            { "PROFILE_MINE_NOTE", "Se compara con tu ID del autor local; el taller nunca muestra datos de la cuenta." },
            { "NICK_EDIT", "Cambiar apodo" },
            { "NICK_SAVE", "Guardar" },
            { "NICK_CANCEL", "Cancelar" },
            { "NICK_SAVED", "Apodo guardado: se aplica aquí al momento y se publica con tu próximo envío de plano." },
            { "NICK_BAD", "El apodo debe tener 4-48 caracteres." },
            { "NICK_IO", "No se pudo guardar: la carpeta local no es escribible." },
            { "NICK_SERVER_OK", "Nombre en el taller: {name} (coincide con este equipo)" },
            { "NICK_SERVER_WAIT", "El taller aún muestra {name}: el nombre nuevo se publica con tu próximo envío." },
            { "NICK_SERVER_WAIT_NONE", "El nombre nuevo aún no está en el taller: se publica con tu próximo borrador." },
            { "NICK_SERVER_NONE", "Aún no hay nombre en el taller: se publica con tu primer plano." },
            { "PROFILE_MINE_EMPTY", "Todavía no hay nada publicado por ti en el taller." },

            { "DETAIL_LOADING", "Leyendo este plano…" },
            { "DETAIL_ERR", "No se pudieron cargar los detalles: el taller no respondió, o esta versión ya no está en el repositorio." },
            { "DETAIL_NODESC", "El autor no dejó descripción." },
            { "DETAIL_FACTS", "Contenido" },
            { "DETAIL_DISTRICT", "Distrito de origen" },
            { "DETAIL_SIZE", "Área" },
            { "DETAIL_EXTENT", "Tamaño total" },
            { "DETAIL_BUILDINGS", "Edificios" },
            { "DETAIL_PROPS", "Decoración y árboles" },
            { "DETAIL_ZONES", "Parcelas zonificadas" },
            { "DETAIL_ROADS", "Tramos de vía" },
            { "DETAIL_BYTES", "Paquete de datos" },
            { "DETAIL_CREATED", "Creado" },
            { "DETAIL_UPDATED", "Última actualización" },
            { "DETAIL_GAMEBUILD", "Versión del juego" },
            { "DETAIL_SECTIONS", "Secciones (dirigidas por contenido)" },
            { "DETAIL_ASSETS", "Recursos ({n})" },
            { "SECTION_EMPTY", "(vacío)" },
            { "SECTION_terrain", "Terreno" },
            { "SECTION_nets", "Red vial" },
            { "SECTION_objects", "Objetos" },
            { "SECTION_zones", "Zonas" },
            { "SECTION_areas", "Fronteras de distrito" },

            { "APPLY_TITLE", "Aplicar este plano" },
            { "APPLY_NOTE", "Esta versión aún no puede colocarlo en tu ciudad: escribir en una partida guardada debe pasar pruebas reales primero, así que esta página solo indica qué contiene el plano." },
            { "APPLY_NEEDS_MOD", "{n} de sus recursos vienen de mods; aplicarlo sin ellos quedaría incompleto." },
            { "APPLY_VANILLA", "Todos los recursos vienen del juego base." },

            { "SPEC_TITLE", "Especificación de portada y capturas" },
            { "SPEC_COVER", "Portada 16:9, 640×360 recomendado, SVG o PNG, hasta 512 KB (las portadas más grandes se omiten)." },
            { "SPEC_SHOTS", "Capturas: mismo 16:9, hasta 512 KB cada una, máximo 3. Esta versión solo toma la portada." },
            { "SPEC_LIMIT", "Paquete completo hasta 24 MB: divide un distrito saturado en varios más pequeños." },
            { "SPEC_TEXT", "Nombre hasta 48 caracteres, descripción hasta 2000. No muestres datos de la cuenta en las imágenes." },
            { "TERRAIN_TITLE", "Vista previa del relieve" },
            { "TERRAIN_RANGE", "Alturas {min} a {max} m · muestra {step} m (de la sección de terreno del plano)" },
            { "TERRAIN_MISS", "Vista previa omitida: no se pudo leer esta sección." },
            { "TERRAIN_BIG", "Datos de terreno de {kb} KB, sobre el límite de vista previa; omitida." },

            { "CARD_AREA", "{u}u · {tiles} bloques" },
            { "CARD_AREA_TINY", "Menos de 1u" },
            { "CARD_LIKE_TIP", "Me gusta" },
            { "CARD_USE_TIP", "Veces aplicado" },
            { "CARD_LIKED_TIP", "Ya marcado en este dispositivo" },
            { "CARD_USED_TIP", "Ya contado en este dispositivo" },
            { "STATS_NOTE", "Estos números vienen del archivo de recuentos del taller: tu voto se ve al instante en tu equipo y en el de todos cuando el autor publique los recuentos." },
            { "ANONYMOUS", "Anónimo" },

            { "AGO_NOW", "Ahora mismo" },
            { "AGO_MIN", "hace {n} min" },
            { "AGO_HOUR", "hace {n} h" },
            { "AGO_DAY", "hace {n} d" },
            { "AGO_MONTH", "hace {n} meses" },
            { "AGO_YEAR", "hace {n} años" },

            { "STATUS_LOADING", "Cargando planos…" },
            { "ERR_TITLE", "No se puede conectar con el taller" },
            { "EMPTY_TITLE", "Aún no hay planos" },
            { "EMPTY_HINT", "Los planos aparecen aquí cuando alguien sube uno y pasa la validación." },
            { "NORESULT_TITLE", "Ningún plano coincide" },
            { "NORESULT_HINT", "Prueba otra palabra clave, o pon Tamaño en Todos." },
            { "PAGER_TOTAL", "{total} planos" },
            { "TRUNC_NOTE", "Taller grande: solo se muestran los primeros {max}." },

            { "VOTE_LIKE_DONE", "Me gusta (contado en este dispositivo)." },
            { "VOTE_USE_DONE", "Aplicación registrada (este dispositivo)." },
            { "VOTE_DUP", "Cada plano solo puede contarse una vez." },
        };

        private static Dictionary<string, string> PanelFr() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Atelier de plans" },
            { "DEV_TAG", "Données de test" },

            { "TYPE_TITLE", "Type" },
            { "CAT_all", "Tous" },
            { "CAT_residential", "Résidentiel" },
            { "CAT_commercial", "Commercial" },
            { "CAT_industrial", "Industriel" },
            { "CAT_park", "Parc" },
            { "CAT_education", "Éducation et recherche" },
            { "CAT_transit", "Pôle de transport" },
            { "CAT_public_service", "Services publics" },
            { "DESC_residential", "Quartiers centrés sur l'habitation, pouvant mélanger commerces et bureaux" },
            { "DESC_commercial", "Quartiers centrés sur des rues commerciales, des centres commerciaux moyens ou grands, ou des tours commerciales et de bureaux" },
            { "DESC_industrial", "Quartiers centrés sur l'industrie, les installations de ressources, les parcs technologiques ou l'entreposage" },
            { "DESC_park", "Quartiers centrés sur les parcs et espaces verts, les espaces ouverts ou les monuments" },
            { "DESC_education", "Quartiers centrés sur les écoles, les instituts de recherche ou les campus" },
            { "DESC_transit", "Zones autour d'installations de voyageurs ou de fret, de grands échangeurs ou de réseaux routiers complexes" },
            { "DESC_public_service", "Quartiers centrés sur les bâtiments administratifs et les services publics" },

            { "AREA_TITLE", "Taille" },
            { "AREA_all", "Toutes" },
            { "AREA_small", "Petite · <1000u" },
            { "AREA_medium", "Moyenne · 1000-4000u" },
            { "AREA_large", "Grande · >4000u" },
            { "SORT_TITLE", "Trier par" },
            { "SORT_weekly", "Le plus populaire" },
            { "SORT_uploadTime", "Mis à jour récemment" },
            { "SORT_createdDesc", "Créé le plus récent" },
            { "SORT_createdAsc", "Créé le plus ancien" },
            { "SORT_areaDesc", "Taille maximale" },
            { "SORT_areaAsc", "Taille minimale" },
            { "SORT_nameAsc", "Nom A→Z" },
            { "SORT_nameDesc", "Nom Z→A" },

            { "TILE_HINT", "1u = une cellule de zonage, 8m × 8m · 1 tuile de carte ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Rechercher…" },

            { "UPLOAD_HINT", "Pour partager un plan, envoyez-le depuis le panneau du quartier !" },
            { "ACCOUNT_LOGIN", "Se connecter" },
            { "ACCOUNT_PROFILE_TIP", "Profil" },
            { "ACCOUNT_LOGIN_TIP", "Connectez-vous à votre compte Paradox pour envoyer des plans" },

            { "DUPLOAD_BTN", "Envoyer un plan" },
            { "DUPLOAD_TITLE", "Envoyer un plan" },
            { "DUPLOAD_NAME_LABEL", "Nom du plan" },
            { "DUPLOAD_CAT_LABEL", "Type de quartier" },
            { "DUPLOAD_DESC_LABEL", "Description (facultatif)" },
            { "DUPLOAD_SUBMIT", "Créer le plan" },
            { "DUPLOAD_CANCEL", "Annuler" },
            { "DUPLOAD_NONE", "Sélectionnez d'abord un quartier." },
            { "DUPLOAD_BUSY", "Capture de ce quartier…" },
            { "DUPLOAD_OK", "Plan créé, dans vos brouillons : {path}" },
            { "DUPLOAD_PARTIAL", "Plan créé, {n} élément(s) n'ont pas pu être capturés." },
            { "DUPLOAD_FAIL", "Échec de la création : {err}" },
            { "DUPLOAD_TOO_BIG", "Ce quartier contient trop d'éléments ({n}, limite {max} par plan). Divisez-le en quartiers plus petits." },
            { "DUPLOAD_OUTBOX", "Pour envoyer : déposez le dossier entier dans blueprints/ du dépôt de l'atelier, puis validez." },
            { "DUPLOAD_COPY", "Sélectionner le chemin" },

            { "BTN_CLOSE", "Fermer" },
            { "BTN_BACK", "Retour" },
            { "BTN_CLEAR", "Effacer les filtres" },
            { "BTN_RETRY", "Réessayer" },
            { "HOTKEY_TIP", "{key} pour ouvrir ou fermer" },

            { "PAGER_FIRST", "Première page" },
            { "PAGER_LAST", "Dernière page" },

            { "PROFILE_KEY", "ID d'auteur : " },
            { "PROFILE_SIGNED_IN", "Connecté à Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Non connecté : connectez-vous pour envoyer des plans" },
            { "PROFILE_DRAFTS", "Brouillons ({n})" },
            { "PROFILE_DRAFT_NOTE", "Jusqu'à {max} brouillons conservés ; les plus anciens partent en premier." },
            { "PROFILE_DRAFTS_EMPTY", "Aucun brouillon : sélectionnez un quartier et utilisez Envoyer un plan dans son panneau." },
            { "PROFILE_MINE", "Les vôtres ({n})" },
            { "PROFILE_MINE_NOTE", "Comparé à votre ID d'auteur locale ; l'atelier n'affiche jamais les infos du compte." },
            { "NICK_EDIT", "Changer de pseudo" },
            { "NICK_SAVE", "Enregistrer" },
            { "NICK_CANCEL", "Annuler" },
            { "NICK_SAVED", "Pseudo enregistré : appliqué ici immédiatement, publié avec votre prochain dépôt de plan." },
            { "NICK_BAD", "Le pseudo doit faire 4 à 48 caractères." },
            { "NICK_IO", "Pseudo non enregistré : le dossier local est en écriture impossible." },
            { "NICK_SERVER_OK", "Nom sur l'atelier : {name} (identique à cet appareil)" },
            { "NICK_SERVER_WAIT", "L'atelier affiche encore {name} : le nouveau nom partira avec votre prochain dépôt." },
            { "NICK_SERVER_WAIT_NONE", "Le nouveau nom n'est pas encore sur l'atelier : il partira avec votre prochain brouillon." },
            { "NICK_SERVER_NONE", "Pas encore de nom sur l'atelier : il partira avec votre premier plan." },
            { "PROFILE_MINE_EMPTY", "Rien de ce que vous avez publié n'est encore dans l'atelier." },

            { "DETAIL_LOADING", "Lecture de ce plan…" },
            { "DETAIL_ERR", "Impossible de charger les détails : l'atelier n'a pas répondu, ou cette version n'est plus dans le dépôt." },
            { "DETAIL_NODESC", "L'auteur n'a laissé aucune description." },
            { "DETAIL_FACTS", "Contenu" },
            { "DETAIL_DISTRICT", "Quartier d'origine" },
            { "DETAIL_SIZE", "Surface" },
            { "DETAIL_EXTENT", "Dimension englobante" },
            { "DETAIL_BUILDINGS", "Bâtiments" },
            { "DETAIL_PROPS", "Décors et arbres" },
            { "DETAIL_ZONES", "Parcelles zonées" },
            { "DETAIL_ROADS", "Tronçons de route" },
            { "DETAIL_BYTES", "Paquet de données" },
            { "DETAIL_CREATED", "Créé" },
            { "DETAIL_UPDATED", "Dernière mise à jour" },
            { "DETAIL_GAMEBUILD", "Version du jeu" },
            { "DETAIL_SECTIONS", "Sections (adressées par contenu)" },
            { "DETAIL_ASSETS", "Ressources ({n})" },
            { "SECTION_EMPTY", "(vide)" },
            { "SECTION_terrain", "Terrain" },
            { "SECTION_nets", "Réseau routier" },
            { "SECTION_objects", "Objets" },
            { "SECTION_zones", "Zones" },
            { "SECTION_areas", "Limites de quartier" },

            { "APPLY_TITLE", "Appliquer ce plan" },
            { "APPLY_NOTE", "Cette version ne peut pas encore le placer dans votre ville : écrire dans une sauvegarde exige d'abord des tests réels, donc cette page n'indique que le contenu du plan." },
            { "APPLY_NEEDS_MOD", "{n} de ses ressources viennent de mods ; l'appliquer sans elles serait incomplet." },
            { "APPLY_VANILLA", "Toutes les ressources viennent du jeu de base." },

            { "SPEC_TITLE", "Spécifications de la couverture et des captures" },
            { "SPEC_COVER", "Couverture 16:9, 640×360 recommandé, SVG ou PNG, jusqu'à 512 Ko (les couvertures plus grosses sont ignorées)." },
            { "SPEC_SHOTS", "Captures : même 16:9, jusqu'à 512 Ko chacune, 3 au maximum. Cette version ne prend que la couverture." },
            { "SPEC_LIMIT", "Paquet entier jusqu'à 24 Mo : divisez un quartier surchargé en plusieurs plus petits." },
            { "SPEC_TEXT", "Nom jusqu'à 48 caractères, description jusqu'à 2000. Ne montrez pas d'infos de compte dans les images." },
            { "TERRAIN_TITLE", "Aperçu du relief" },
            { "TERRAIN_RANGE", "Altitudes {min} à {max} m · pas {step} m (d’après la section terrain du plan)" },
            { "TERRAIN_MISS", "Aperçu ignoré : section illisible." },
            { "TERRAIN_BIG", "Données terrain de {kb} Ko, au-dessus du plafond d’aperçu ; ignoré." },

            { "CARD_AREA", "{u}u · {tiles} tuiles" },
            { "CARD_AREA_TINY", "Moins de 1u" },
            { "CARD_LIKE_TIP", "J'aime" },
            { "CARD_USE_TIP", "Fois appliqué" },
            { "CARD_LIKED_TIP", "Déjà aimé sur cet appareil" },
            { "CARD_USED_TIP", "Déjà compté sur cet appareil" },
            { "STATS_NOTE", "Ces chiffres viennent du fichier de compteurs de l'atelier : votre vote s'affiche immédiatement chez vous, et chez tous après publication par l'auteur." },
            { "ANONYMOUS", "Anonyme" },

            { "AGO_NOW", "À l'instant" },
            { "AGO_MIN", "il y a {n} min" },
            { "AGO_HOUR", "il y a {n} h" },
            { "AGO_DAY", "il y a {n} j" },
            { "AGO_MONTH", "il y a {n} mois" },
            { "AGO_YEAR", "il y a {n} ans" },

            { "STATUS_LOADING", "Chargement des plans…" },
            { "ERR_TITLE", "Impossible de joindre l'atelier" },
            { "EMPTY_TITLE", "Aucun plan pour l'instant" },
            { "EMPTY_HINT", "Les plans apparaissent ici quand quelqu'un en envoie un qui passe la validation." },
            { "NORESULT_TITLE", "Aucun plan correspondant" },
            { "NORESULT_HINT", "Essayez un autre mot-clé, ou mettez Taille sur Toutes." },
            { "PAGER_TOTAL", "{total} plans" },
            { "TRUNC_NOTE", "Atelier volumineux : seuls les {max} premiers sont affichés." },

            { "VOTE_LIKE_DONE", "Ajouté aux favoris (compté sur cet appareil)." },
            { "VOTE_USE_DONE", "Application enregistrée (cet appareil)." },
            { "VOTE_DUP", "Chaque plan ne peut être compté qu'une fois." },
        };

        private static Dictionary<string, string> PanelIt() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Laboratorio progetti" },
            { "DEV_TAG", "Dati di prova" },

            { "TYPE_TITLE", "Tipo" },
            { "CAT_all", "Tutti" },
            { "CAT_residential", "Residenziale" },
            { "CAT_commercial", "Commerciale" },
            { "CAT_industrial", "Industriale" },
            { "CAT_park", "Parco" },
            { "CAT_education", "Istruzione e ricerca" },
            { "CAT_transit", "Hub di trasporto" },
            { "CAT_public_service", "Servizi pubblici" },
            { "DESC_residential", "Quartieri incentrati sulle abitazioni, possono includere negozi o uffici" },
            { "DESC_commercial", "Quartieri incentrati su vie commerciali, centri commerciali medio-grandi o torri commerciali e per uffici" },
            { "DESC_industrial", "Quartieri incentrati su industria, impianti di risorse, parchi tecnologici o magazzini" },
            { "DESC_park", "Quartieri incentrati su parchi e verde, spazi aperti o attrazioni e monumenti" },
            { "DESC_education", "Quartieri incentrati su scuole, istituti di ricerca o strutture universitarie" },
            { "DESC_transit", "Aree attorno a impianti per passeggeri o merci, grandi snodi o reti stradali complesse" },
            { "DESC_public_service", "Quartieri incentrati su edifici governativi e servizi pubblici" },

            { "AREA_TITLE", "Dimensione" },
            { "AREA_all", "Tutte" },
            { "AREA_small", "Piccola · <1000u" },
            { "AREA_medium", "Media · 1000-4000u" },
            { "AREA_large", "Grande · >4000u" },
            { "SORT_TITLE", "Ordina per" },
            { "SORT_weekly", "Più popolare" },
            { "SORT_uploadTime", "Aggiornato di recente" },
            { "SORT_createdDesc", "Creato più recente" },
            { "SORT_createdAsc", "Creato più vecchio" },
            { "SORT_areaDesc", "Dimensione massima" },
            { "SORT_areaAsc", "Dimensione minima" },
            { "SORT_nameAsc", "Nome A→Z" },
            { "SORT_nameDesc", "Nome Z→A" },

            { "TILE_HINT", "1u = una cella di zonizzazione, 8m × 8m · 1 blocco della mappa ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Cerca…" },

            { "UPLOAD_HINT", "Per condividere un progetto, caricalo dal pannello del distretto!" },
            { "ACCOUNT_LOGIN", "Accedi" },
            { "ACCOUNT_PROFILE_TIP", "Profilo" },
            { "ACCOUNT_LOGIN_TIP", "Accedi al tuo account Paradox per caricare progetti" },

            { "DUPLOAD_BTN", "Carica progetto" },
            { "DUPLOAD_TITLE", "Carica progetto" },
            { "DUPLOAD_NAME_LABEL", "Nome del progetto" },
            { "DUPLOAD_CAT_LABEL", "Tipo di quartiere" },
            { "DUPLOAD_DESC_LABEL", "Descrizione (facoltativa)" },
            { "DUPLOAD_SUBMIT", "Crea progetto" },
            { "DUPLOAD_CANCEL", "Annulla" },
            { "DUPLOAD_NONE", "Seleziona prima un distretto." },
            { "DUPLOAD_BUSY", "Acquisizione di questo distretto…" },
            { "DUPLOAD_OK", "Progetto creato, nelle bozze: {path}" },
            { "DUPLOAD_PARTIAL", "Progetto creato, {n} elemento/i non acquisito/i." },
            { "DUPLOAD_FAIL", "Creazione fallita: {err}" },
            { "DUPLOAD_TOO_BIG", "Questo distretto ha troppi contenuti ({n}, limite {max} per progetto). Dividilo in distretti più piccoli." },
            { "DUPLOAD_OUTBOX", "Per inviare: metti l'intera cartella in blueprints/ nel repository del laboratorio e conferma." },
            { "DUPLOAD_COPY", "Seleziona percorso" },

            { "BTN_CLOSE", "Chiudi" },
            { "BTN_BACK", "Indietro" },
            { "BTN_CLEAR", "Cancella filtri" },
            { "BTN_RETRY", "Riprova" },
            { "HOTKEY_TIP", "{key} per aprire o chiudere" },

            { "PAGER_FIRST", "Prima pagina" },
            { "PAGER_LAST", "Ultima pagina" },

            { "PROFILE_KEY", "ID autore: " },
            { "PROFILE_SIGNED_IN", "Accesso effettuato a Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Non connesso: accedi per caricare progetti" },
            { "PROFILE_DRAFTS", "Bozze ({n})" },
            { "PROFILE_DRAFT_NOTE", "Fino a {max} bozze salvate; le più vecchie vengono rimosse per prime." },
            { "PROFILE_DRAFTS_EMPTY", "Ancora nessuna bozza: seleziona un distretto e usa Carica progetto nel suo pannello." },
            { "PROFILE_MINE", "I tuoi ({n})" },
            { "PROFILE_MINE_NOTE", "Confrontato con la tua ID autore locale; il laboratorio non mostra mai i dati dell'account." },
            { "NICK_EDIT", "Modifica soprannome" },
            { "NICK_SAVE", "Salva" },
            { "NICK_CANCEL", "Annulla" },
            { "NICK_SAVED", "Soprannome salvato: vale subito qui e viene pubblicato con il prossimo invio del blueprint." },
            { "NICK_BAD", "Il soprannome deve avere 4-48 caratteri." },
            { "NICK_IO", "Soprannome non salvato: la cartella locale non è scrivibile." },
            { "NICK_SERVER_OK", "Nome sul workshop: {name} (corrisponde a questo dispositivo)" },
            { "NICK_SERVER_WAIT", "Il workshop mostra ancora {name}: il nuovo nome arriva con il prossimo invio." },
            { "NICK_SERVER_WAIT_NONE", "Il nuovo nome non è ancora sul workshop: arriva con la prossima bozza." },
            { "NICK_SERVER_NONE", "Nessun nome sul workshop: arriva con il tuo primo blueprint." },
            { "PROFILE_MINE_EMPTY", "Niente di ciò che hai pubblicato è ancora nel laboratorio." },

            { "DETAIL_LOADING", "Lettura di questo progetto…" },
            { "DETAIL_ERR", "Impossibile caricare i dettagli: il laboratorio non ha risposto, o questa versione non è più nel repository." },
            { "DETAIL_NODESC", "L'autore non ha lasciato descrizione." },
            { "DETAIL_FACTS", "Contenuto" },
            { "DETAIL_DISTRICT", "Distretto di origine" },
            { "DETAIL_SIZE", "Area" },
            { "DETAIL_EXTENT", "Dimensione massima" },
            { "DETAIL_BUILDINGS", "Edifici" },
            { "DETAIL_PROPS", "Oggetti e alberi" },
            { "DETAIL_ZONES", "Lotti zonizzati" },
            { "DETAIL_ROADS", "Tratti stradali" },
            { "DETAIL_BYTES", "Pacchetto dati" },
            { "DETAIL_CREATED", "Creato" },
            { "DETAIL_UPDATED", "Ultimo aggiornamento" },
            { "DETAIL_GAMEBUILD", "Versione del gioco" },
            { "DETAIL_SECTIONS", "Sezioni (indirizzate per contenuto)" },
            { "DETAIL_ASSETS", "Risorse ({n})" },
            { "SECTION_EMPTY", "(vuoto)" },
            { "SECTION_terrain", "Terreno" },
            { "SECTION_nets", "Rete stradale" },
            { "SECTION_objects", "Oggetti" },
            { "SECTION_zones", "Zone" },
            { "SECTION_areas", "Confini del distretto" },

            { "APPLY_TITLE", "Applica questo progetto" },
            { "APPLY_NOTE", "Questa versione non può ancora collocarlo nella tua città: scrivere in un salvataggio deve prima superare test reali, quindi questa pagina indica solo ciò che il progetto contiene." },
            { "APPLY_NEEDS_MOD", "{n} delle sue risorse provengono da mod; applicarlo senza di esse sarebbe incompleto." },
            { "APPLY_VANILLA", "Tutte le risorse provengono dal gioco base." },

            { "SPEC_TITLE", "Specifiche di copertina e screenshot" },
            { "SPEC_COVER", "Copertina 16:9, consigliata 640×360, SVG o PNG, fino a 512 KB (le copertine più grandi vengono ignorate)." },
            { "SPEC_SHOTS", "Screenshot: stesso 16:9, fino a 512 KB ciascuno, al massimo 3. Questa versione prende solo la copertina." },
            { "SPEC_LIMIT", "Pacchetto intero fino a 24 MB: dividi un distretto pieno in più distretti più piccoli." },
            { "SPEC_TEXT", "Nome fino a 48 caratteri, descrizione fino a 2000. Non mostrare dati dell'account nelle immagini." },
            { "TERRAIN_TITLE", "Anteprima del rilievo" },
            { "TERRAIN_RANGE", "Quote da {min} a {max} m · passo {step} m (dalla sezione terreno del blueprint)" },
            { "TERRAIN_MISS", "Anteprima saltata: sezione non leggibile." },
            { "TERRAIN_BIG", "Dati terreno di {kb} KB, oltre il limite dell’anteprima; saltata." },

            { "CARD_AREA", "{u}u · {tiles} blocchi" },
            { "CARD_AREA_TINY", "Meno di 1u" },
            { "CARD_LIKE_TIP", "Mi piace" },
            { "CARD_USE_TIP", "Volte applicato" },
            { "CARD_LIKED_TIP", "Già piaciuto su questo dispositivo" },
            { "CARD_USED_TIP", "Già contato su questo dispositivo" },
            { "STATS_NOTE", "Questi numeri vengono dal file dei conteggi dell'officina: il tuo voto è subito visibile per te, per tutti dopo la pubblicazione dei conteggi." },
            { "ANONYMOUS", "Anonimo" },

            { "AGO_NOW", "Proprio ora" },
            { "AGO_MIN", "{n} min fa" },
            { "AGO_HOUR", "{n} h fa" },
            { "AGO_DAY", "{n} g fa" },
            { "AGO_MONTH", "{n} mesi fa" },
            { "AGO_YEAR", "{n} anni fa" },

            { "STATUS_LOADING", "Caricamento progetti…" },
            { "ERR_TITLE", "Impossibile raggiungere il laboratorio" },
            { "EMPTY_TITLE", "Ancora nessun progetto" },
            { "EMPTY_HINT", "I progetti appaiono qui quando qualcuno ne carica uno che supera la verifica." },
            { "NORESULT_TITLE", "Nessun progetto corrispondente" },
            { "NORESULT_HINT", "Prova un'altra parola, o imposta Dimensione su Tutte." },
            { "PAGER_TOTAL", "{total} progetti" },
            { "TRUNC_NOTE", "Laboratorio grande: mostra solo i primi {max}." },

            { "VOTE_LIKE_DONE", "Piaciuto (contato su questo dispositivo)." },
            { "VOTE_USE_DONE", "Applicazione registrata (questo dispositivo)." },
            { "VOTE_DUP", "Ogni progetto può essere contato solo una volta." },
        };

        private static Dictionary<string, string> PanelJa() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "ブループリント工房" },
            { "DEV_TAG", "テストデータ" },

            { "TYPE_TITLE", "タイプ" },
            { "CAT_all", "すべて" },
            { "CAT_residential", "住宅" },
            { "CAT_commercial", "商業" },
            { "CAT_industrial", "工業" },
            { "CAT_park", "公園" },
            { "CAT_education", "教育・研究" },
            { "CAT_transit", "交通ハブ" },
            { "CAT_public_service", "公共サービス" },
            { "DESC_residential", "住居を中心に据えた地区。商店やオフィスなどを混在可" },
            { "DESC_commercial", "商業街区、中〜大規模な商業施設、商業・オフィスビルを中心に据えた地区" },
            { "DESC_industrial", "工業施設、資源施設、テクノロジーパーク、倉庫などを主体とした地区" },
            { "DESC_park", "公園や緑地、空地、名所やランドマークなどを主体とした地区" },
            { "DESC_education", "学校、研究機関、キャンパス施設などを主体とした地区" },
            { "DESC_transit", "旅客・貨物施設、大規模なインターチェンジ、複雑な道路網で構成されるエリア" },
            { "DESC_public_service", "官公庁、公共サービス施設などを主体とした地区" },

            { "AREA_TITLE", "面積" },
            { "AREA_all", "すべて" },
            { "AREA_small", "小 · <1000u" },
            { "AREA_medium", "中 · 1000-4000u" },
            { "AREA_large", "大 · >4000u" },
            { "SORT_TITLE", "並び替え" },
            { "SORT_weekly", "人気順" },
            { "SORT_uploadTime", "更新順" },
            { "SORT_createdDesc", "新しい作成順" },
            { "SORT_createdAsc", "古い作成順" },
            { "SORT_areaDesc", "面積が大きい順" },
            { "SORT_areaAsc", "面積が小さい順" },
            { "SORT_nameAsc", "名前 A→Z" },
            { "SORT_nameDesc", "名前 Z→A" },

            { "TILE_HINT", "1u = ゾーニングセル1個、8m × 8m · 地図タイル1個 ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "検索…" },

            { "UPLOAD_HINT", "ブループリントを共有するには、地区パネルからアップロード！" },
            { "ACCOUNT_LOGIN", "ログイン" },
            { "ACCOUNT_PROFILE_TIP", "プロフィール" },
            { "ACCOUNT_LOGIN_TIP", "ブループリントをアップロードするには Paradox アカウントにログイン" },

            { "DUPLOAD_BTN", "ブループリントをアップロード" },
            { "DUPLOAD_TITLE", "ブループリントをアップロード" },
            { "DUPLOAD_NAME_LABEL", "ブループリント名" },
            { "DUPLOAD_CAT_LABEL", "地区タイプ" },
            { "DUPLOAD_DESC_LABEL", "説明（任意）" },
            { "DUPLOAD_SUBMIT", "ブループリントを作成" },
            { "DUPLOAD_CANCEL", "キャンセル" },
            { "DUPLOAD_NONE", "まず地区を選択してください。" },
            { "DUPLOAD_BUSY", "この地区を記録中…" },
            { "DUPLOAD_OK", "ブループリントを作成しました。下書きにあります: {path}" },
            { "DUPLOAD_PARTIAL", "ブループリントを作成しましたが、{n} 件を記録できませんでした。" },
            { "DUPLOAD_FAIL", "作成に失敗: {err}" },
            { "DUPLOAD_TOO_BIG", "この地区は内容が多すぎます（{n}、1枚の上限 {max}）。いくつかの小さい地区に分けてください。" },
            { "DUPLOAD_OUTBOX", "投稿方法: フォルダごとワークショップのリポジトリの blueprints/ に置き、コミットしてください。" },
            { "DUPLOAD_COPY", "パスを選択" },

            { "BTN_CLOSE", "閉じる" },
            { "BTN_BACK", "戻る" },
            { "BTN_CLEAR", "フィルターを解除" },
            { "BTN_RETRY", "再試行" },
            { "HOTKEY_TIP", "{key} で開閉" },

            { "PAGER_FIRST", "最初のページ" },
            { "PAGER_LAST", "最後のページ" },

            { "PROFILE_KEY", "作者ID: " },
            { "PROFILE_SIGNED_IN", "Paradox にログイン済み" },
            { "PROFILE_NOT_SIGNED_IN", "未ログイン: ログインするとアップロードできます" },
            { "PROFILE_DRAFTS", "下書き（{n}）" },
            { "PROFILE_DRAFT_NOTE", "下書きは最大 {max} 件。古いものから自動で削除されます。" },
            { "PROFILE_DRAFTS_EMPTY", "下書きはまだありません: 地区を選択し、そのパネルで「ブループリントをアップロード」を使ってください。" },
            { "PROFILE_MINE", "自分の投稿（{n}）" },
            { "PROFILE_MINE_NOTE", "この端末の作者IDで照合。ワークショップにアカウント情報は表示されません。" },
            { "NICK_EDIT", "ニックネームを変更" },
            { "NICK_SAVE", "保存" },
            { "NICK_CANCEL", "キャンセル" },
            { "NICK_SAVED", "ニックネームを保存しました：この端末では即時反映、次のブループリント投稿時に工房へ公開されます。" },
            { "NICK_BAD", "ニックネームは4〜48文字で入力してください。" },
            { "NICK_IO", "保存できませんでした：ローカルフォルダに書き込めません。" },
            { "NICK_SERVER_OK", "工房上の名前：{name}（この端末と一致）" },
            { "NICK_SERVER_WAIT", "工房はまだ「{name}」です：新しい名前は次の投稿時に更新されます。" },
            { "NICK_SERVER_WAIT_NONE", "新しい名前は未公開です：次のドラフト投稿時に一緒に公開されます。" },
            { "NICK_SERVER_NONE", "工房にまだ名前がありません：最初のブループリント投稿時に公開されます。" },
            { "PROFILE_MINE_EMPTY", "あなたの投稿がワークショップにまだありません。" },

            { "DETAIL_LOADING", "このブループリントを読み込み中…" },
            { "DETAIL_ERR", "詳細を取得できません: ワークショップが応答しないか、このバージョンはリポジトリにありません。" },
            { "DETAIL_NODESC", "作者の説明はありません。" },
            { "DETAIL_FACTS", "構成" },
            { "DETAIL_DISTRICT", "元の地区" },
            { "DETAIL_SIZE", "面積" },
            { "DETAIL_EXTENT", "外接サイズ" },
            { "DETAIL_BUILDINGS", "建物" },
            { "DETAIL_PROPS", "プロップと木" },
            { "DETAIL_ZONES", "ゾーニング済み区画" },
            { "DETAIL_ROADS", "道路区間" },
            { "DETAIL_BYTES", "データパッケージ" },
            { "DETAIL_CREATED", "作成日" },
            { "DETAIL_UPDATED", "最終更新" },
            { "DETAIL_GAMEBUILD", "ゲーム版" },
            { "DETAIL_SECTIONS", "セクション（コンテンツアドレス指定）" },
            { "DETAIL_ASSETS", "アセット（{n}）" },
            { "SECTION_EMPTY", "（空）" },
            { "SECTION_terrain", "地形" },
            { "SECTION_nets", "道路網" },
            { "SECTION_objects", "オブジェクト" },
            { "SECTION_zones", "ゾーニング" },
            { "SECTION_areas", "地区境界" },

            { "APPLY_TITLE", "このブループリントを適用" },
            { "APPLY_NOTE", "このバージョンではまだ都市に配置できません: セーブデータへの書き込みは実機検証が必要なため、ここでは内容の紹介のみを行っています。" },
            { "APPLY_NEEDS_MOD", "そのうち {n} 件は MOD のアセットで、対応 MOD がないと適用は不完全になります。" },
            { "APPLY_VANILLA", "すべてのアセットは本ゲーム由来です。" },

            { "SPEC_TITLE", "カバーとスクリーンショットの仕様" },
            { "SPEC_COVER", "カバーは 16:9、推奨 640×360、SVG または PNG、1枚 ≤512 KB（超えるとパネルに表示されません）。" },
            { "SPEC_SHOTS", "スクリーンショットも同じ 16:9、1枚 ≤512 KB、最大3枚。このバージョンはカバーの1枚のみ受け付けます。" },
            { "SPEC_LIMIT", "パッケージ全体の上限は 24 MB: 内容の多い地区はいくつかの小さい地区に分けてアップロードしてください。" },
            { "SPEC_TEXT", "名前は ≤48 文字、説明は ≤2000 文字。画像にアカウント情報を映さないでください。" },
            { "TERRAIN_TITLE", "地形のレリーフプレビュー" },
            { "TERRAIN_RANGE", "高さ {min} 〜 {max} m · サンプリング {step} m（ブループリント自身の地形節から）" },
            { "TERRAIN_MISS", "地形プレビューを省略：この節を読めませんでした。" },
            { "TERRAIN_BIG", "地形データ {kb} KB がプレビュー上限を超えるため省略。" },

            { "CARD_AREA", "{u}u · {tiles} タイル" },
            { "CARD_AREA_TINY", "1u 未満" },
            { "CARD_LIKE_TIP", "いいね" },
            { "CARD_USE_TIP", "適用回数" },
            { "CARD_LIKED_TIP", "この端末で済み" },
            { "CARD_USED_TIP", "この端末で記録済み" },
            { "STATS_NOTE", "数値はワークショップの統計ファイルから取得します。自分の投票はすぐ自分に表示され、作者が統計を公開すると全員に反映されます。" },
            { "ANONYMOUS", "匿名" },

            { "AGO_NOW", "たった今" },
            { "AGO_MIN", "{n} 分前" },
            { "AGO_HOUR", "{n} 時間前" },
            { "AGO_DAY", "{n} 日前" },
            { "AGO_MONTH", "{n} か月前" },
            { "AGO_YEAR", "{n} 年前" },

            { "STATUS_LOADING", "ブループリントを読み込み中…" },
            { "ERR_TITLE", "ワークショップに接続できません" },
            { "EMPTY_TITLE", "ブループリントはまだありません" },
            { "EMPTY_HINT", "誰かがアップロードし検証を通ると、ここに表示されます。" },
            { "NORESULT_TITLE", "条件に合うブループリントはありません" },
            { "NORESULT_HINT", "別のキーワードにするか、面積を「すべて」に戻してください。" },
            { "PAGER_TOTAL", "全 {total} 枚" },
            { "TRUNC_NOTE", "条目が多いため、先頭の {max} 枚のみ表示。" },

            { "VOTE_LIKE_DONE", "いいねしました（この端末でカウント）。" },
            { "VOTE_USE_DONE", "適用を記録しました（この端末）。" },
            { "VOTE_DUP", "同じブループリントは1度のみ追加できます。" },
        };

        private static Dictionary<string, string> PanelKo() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "청사진 창작소" },
            { "DEV_TAG", "테스트 데이터" },

            { "TYPE_TITLE", "유형" },
            { "CAT_all", "전체" },
            { "CAT_residential", "주거" },
            { "CAT_commercial", "상업" },
            { "CAT_industrial", "공업" },
            { "CAT_park", "공원" },
            { "CAT_education", "교육·연구" },
            { "CAT_transit", "교통 허브" },
            { "CAT_public_service", "공공 서비스" },
            { "DESC_residential", "주거 위주의 지역. 상점이나 사무실 등을 섞을 수 있음" },
            { "DESC_commercial", "상업 거리, 중대형 쇼핑몰, 상업·업무 빌딩 위주의 지역" },
            { "DESC_industrial", "공업 시설, 자원 시설, 기술 단지 또는 창고 위주의 지역" },
            { "DESC_park", "공원과 녹지, 개방 공간 또는 명소·랜드마크 위주의 지역" },
            { "DESC_education", "학교, 연구 기관, 캠퍼스 시설 위주의 지역" },
            { "DESC_transit", "여객·화물 시설, 대형 인터체인지 또는 복잡한 도로망으로 구성된 지역" },
            { "DESC_public_service", "관공서, 공공 서비스 시설 위주의 지역" },

            { "AREA_TITLE", "면적" },
            { "AREA_all", "전체" },
            { "AREA_small", "작게 · <1000u" },
            { "AREA_medium", "중간 · 1000-4000u" },
            { "AREA_large", "크게 · >4000u" },
            { "SORT_TITLE", "정렬 기준" },
            { "SORT_weekly", "인기순" },
            { "SORT_uploadTime", "최신 업데이트" },
            { "SORT_createdDesc", "최신 생성순" },
            { "SORT_createdAsc", "오래된 생성순" },
            { "SORT_areaDesc", "면적 큰순" },
            { "SORT_areaAsc", "면적 작은순" },
            { "SORT_nameAsc", "이름 A→Z" },
            { "SORT_nameDesc", "이름 Z→A" },

            { "TILE_HINT", "1u = 구역 셀 1개, 8m × 8m · 지도 타일 1개 ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "검색…" },

            { "UPLOAD_HINT", "청사진을 공유하려면 지구 패널에서 업로드!" },
            { "ACCOUNT_LOGIN", "로그인" },
            { "ACCOUNT_PROFILE_TIP", "프로필" },
            { "ACCOUNT_LOGIN_TIP", "청사진을 업로드하려면 Paradox 계정에 로그인" },

            { "DUPLOAD_BTN", "청사진 업로드" },
            { "DUPLOAD_TITLE", "청사진 업로드" },
            { "DUPLOAD_NAME_LABEL", "청사진 이름" },
            { "DUPLOAD_CAT_LABEL", "지역 유형" },
            { "DUPLOAD_DESC_LABEL", "설명(선택)" },
            { "DUPLOAD_SUBMIT", "청사진 생성" },
            { "DUPLOAD_CANCEL", "취소" },
            { "DUPLOAD_NONE", "먼저 지구를 선택하세요." },
            { "DUPLOAD_BUSY", "이 지구를 저장 중…" },
            { "DUPLOAD_OK", "청사진이 생성되었습니다. 초안에 있습니다: {path}" },
            { "DUPLOAD_PARTIAL", "청사진이 생성되었지만 {n}개를 저장하지 못했습니다." },
            { "DUPLOAD_FAIL", "생성 실패: {err}" },
            { "DUPLOAD_TOO_BIG", "이 지구의 내용이 너무 많습니다({n}, 개당 최대 {max}). 더 작은 지구로 나누세요." },
            { "DUPLOAD_OUTBOX", "등록 방법: 폴더 전체를 창작소 저장소의 blueprints/ 에 넣고 커밋하세요." },
            { "DUPLOAD_COPY", "경로 선택" },

            { "BTN_CLOSE", "닫기" },
            { "BTN_BACK", "뒤로" },
            { "BTN_CLEAR", "필터 해제" },
            { "BTN_RETRY", "재시도" },
            { "HOTKEY_TIP", "{key}(으)로 열기/닫기" },

            { "PAGER_FIRST", "첫 페이지" },
            { "PAGER_LAST", "마지막 페이지" },

            { "PROFILE_KEY", "작성자 ID: " },
            { "PROFILE_SIGNED_IN", "Paradox 계정에 로그인됨" },
            { "PROFILE_NOT_SIGNED_IN", "미로그인: 로그인해야 업로드 가능" },
            { "PROFILE_DRAFTS", "초안({n})" },
            { "PROFILE_DRAFT_NOTE", "초안은 최대 {max}개 보관되며, 오래된 것부터 자동 삭제됩니다." },
            { "PROFILE_DRAFTS_EMPTY", "초안이 없습니다: 지구를 선택하고 그 패널에서 '청사진 업로드'를 사용하세요." },
            { "PROFILE_MINE", "내가 올린 것({n})" },
            { "PROFILE_MINE_NOTE", "이 기기의 작성자 ID로 조. 창작소는 계정 정보를 표시하지 않습니다." },
            { "NICK_EDIT", "별명 수정" },
            { "NICK_SAVE", "저장" },
            { "NICK_CANCEL", "취소" },
            { "NICK_SAVED", "별명을 저장했습니다: 이 기기에는 즉시 적용되고, 다음 블루프린트 제출 때 창작소에 공개됩니다." },
            { "NICK_BAD", "별명은 4~48자여야 합니다." },
            { "NICK_IO", "저장 실패: 로컬 폴더에 쓸 수 없습니다." },
            { "NICK_SERVER_OK", "창작소의 이름: {name} (이 기기와 일치)" },
            { "NICK_SERVER_WAIT", "창작소에는 아직 {name} (으)로 표시됩니다: 새 이름은 다음 제출 때 반영됩니다." },
            { "NICK_SERVER_WAIT_NONE", "새 이름은 아직 미공개: 다음 드래프트 제출 때 함께 공개됩니다." },
            { "NICK_SERVER_NONE", "아직 창작소에 이름이 없습니다: 첫 블루프린트 제출 때 공개됩니다." },
            { "PROFILE_MINE_EMPTY", "당신이 등록한 청사진이 아직 창작소에 없습니다." },

            { "DETAIL_LOADING", "이 청사진을 읽는 중…" },
            { "DETAIL_ERR", "세부 정보를 가져오지 못했습니다: 창작소가 응답하지 않거나 이 버전이 저장소에 없습니다." },
            { "DETAIL_NODESC", "작성자가 설명을 남기지 않았습니다." },
            { "DETAIL_FACTS", "구성" },
            { "DETAIL_DISTRICT", "원래 지구" },
            { "DETAIL_SIZE", "면적" },
            { "DETAIL_EXTENT", "외접 크기" },
            { "DETAIL_BUILDINGS", "건물" },
            { "DETAIL_PROPS", "소품과 나무" },
            { "DETAIL_ZONES", "구역 지정 부지" },
            { "DETAIL_ROADS", "도로 구간" },
            { "DETAIL_BYTES", "데이터 패키지" },
            { "DETAIL_CREATED", "생성일" },
            { "DETAIL_UPDATED", "최신 업데이트" },
            { "DETAIL_GAMEBUILD", "게임 버전" },
            { "DETAIL_SECTIONS", "섹션(콘텐츠 주소 지정)" },
            { "DETAIL_ASSETS", "에셋({n})" },
            { "SECTION_EMPTY", "(비어 있음)" },
            { "SECTION_terrain", "지형" },
            { "SECTION_nets", "도로망" },
            { "SECTION_objects", "오브젝트" },
            { "SECTION_zones", "구역" },
            { "SECTION_areas", "지구 경계" },

            { "APPLY_TITLE", "이 청사진 적용" },
            { "APPLY_NOTE", "이 버전은 아직 도시에 배치할 수 없습니다: 세이브에 쓰려면 실기 검증이 필요하므로, 여기서는 내용만 그대로 표시합니다." },
            { "APPLY_NEEDS_MOD", "그중 {n}개는 모드 에셋으로, 해당 모드가 없으면 적용이 불완전합니다." },
            { "APPLY_VANILLA", "모든 에셋이 게임 본판에서 왔습니다." },

            { "SPEC_TITLE", "커버 및 스크린샷 사양" },
            { "SPEC_COVER", "커버 16:9, 권장 640×360, SVG 또는 PNG, 개당 ≤512 KB(초과 시 패널에 표시되지 않음)." },
            { "SPEC_SHOTS", "스크린샷도 같은 16:9, 개당 ≤512 KB, 최대 3장. 이 버전은 먼저 커버 1장만 받습니다." },
            { "SPEC_LIMIT", "전체 패키지 한도 24 MB: 내용이 많은 지구는 여러 작은 지구로 나누어 업로드하세요." },
            { "SPEC_TEXT", "이름 ≤48자, 설명 ≤2000자. 이미지에 계정 정보가 담기지 않게 하세요." },
            { "TERRAIN_TITLE", "지형 음영 미리보기" },
            { "TERRAIN_RANGE", "높이 {min} ~ {max} m · 샘플 {step} m (블루프린트의 지형 섹션 기준)" },
            { "TERRAIN_MISS", "지형 미리보기 생략: 이 섹션을 읽을 수 없습니다." },
            { "TERRAIN_BIG", "지형 데이터 {kb} KB가 미리보기 한도를 넘어 생략됩니다." },

            { "CARD_AREA", "{u}u · {tiles} 타일" },
            { "CARD_AREA_TINY", "1u 미만" },
            { "CARD_LIKE_TIP", "좋아요" },
            { "CARD_USE_TIP", "적용 횟수" },
            { "CARD_LIKED_TIP", "이 기기에서 이미 눌렀음" },
            { "CARD_USED_TIP", "이 기기에서 이미 기록됨" },
            { "STATS_NOTE", "숫자는 워크숍 통계 파일에서 가져옵니다. 내 추천은 즉시 나에게 표시되고, 제작자가 통계를 게시하면 모두에게 반영됩니다." },
            { "ANONYMOUS", "익명 플레이어" },

            { "AGO_NOW", "방금" },
            { "AGO_MIN", "{n}분 전" },
            { "AGO_HOUR", "{n}시간 전" },
            { "AGO_DAY", "{n}일 전" },
            { "AGO_MONTH", "{n}개월 전" },
            { "AGO_YEAR", "{n}년 전" },

            { "STATUS_LOADING", "청사진을 불러오는 중…" },
            { "ERR_TITLE", "창작소에 연결할 수 없습니다" },
            { "EMPTY_TITLE", "창작소에 아직 청사진이 없습니다" },
            { "EMPTY_HINT", "누군가 업로드하고 검증을 통과하면 여기에 나타납니다." },
            { "NORESULT_TITLE", "조건에 맞는 청사진이 없습니다" },
            { "NORESULT_HINT", "다른 키워드로 바꾸거나 면적을 '전체'로 되돌리세요." },
            { "PAGER_TOTAL", "총 {total}장" },
            { "TRUNC_NOTE", "창작소 항목이 많아 첫 {max}장만 표시합니다." },

            { "VOTE_LIKE_DONE", "좋아요(이 기기에서 계산)." },
            { "VOTE_USE_DONE", "적용을 기록했습니다(이 기기)." },
            { "VOTE_DUP", "같은 청사진은 한 번만 추가할 수 있습니다." },
        };

        private static Dictionary<string, string> PanelPl() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Warsztat Projektów" },
            { "DEV_TAG", "Dane testowe" },

            { "TYPE_TITLE", "Typ" },
            { "CAT_all", "Wszystkie" },
            { "CAT_residential", "Mieszkaniowa" },
            { "CAT_commercial", "Handlowa" },
            { "CAT_industrial", "Przemysłowa" },
            { "CAT_park", "Park" },
            { "CAT_education", "Edukacja i nauka" },
            { "CAT_transit", "Węzeł transportowy" },
            { "CAT_public_service", "Usługi publiczne" },
            { "DESC_residential", "Dzielnice nastawione na mieszkalnictwo, mogą łączyć sklepy lub biura" },
            { "DESC_commercial", "Dzielnice z ulicami handlowymi, średnimi i dużymi centrami handlowymi lub wieżowcami handlowo-biurowymi" },
            { "DESC_industrial", "Dzielnice z przemysłem, obiektami surowcowymi, parkami technologicznymi lub magazynami" },
            { "DESC_park", "Dzielnice z parkami i zielenią, przestrzeniami otwartymi lub atrakcjami i zabytkami" },
            { "DESC_education", "Dzielnice ze szkołami, instytutami badawczymi lub kampusami" },
            { "DESC_transit", "Obszary wokół obiektów pasażerskich lub towarowych, dużych węzłów lub złożonych sieci drogowych" },
            { "DESC_public_service", "Dzielnice z urzędami i obiektami usług publicznych" },

            { "AREA_TITLE", "Rozmiar" },
            { "AREA_all", "Wszystkie" },
            { "AREA_small", "Mały · <1000u" },
            { "AREA_medium", "Średni · 1000-4000u" },
            { "AREA_large", "Duży · >4000u" },
            { "SORT_TITLE", "Sortuj" },
            { "SORT_weekly", "Najpopularniejsze" },
            { "SORT_uploadTime", "Ostatnio aktualizowane" },
            { "SORT_createdDesc", "Najnowsze utworzone" },
            { "SORT_createdAsc", "Najstarsze utworzone" },
            { "SORT_areaDesc", "Największy rozmiar" },
            { "SORT_areaAsc", "Najmniejszy rozmiar" },
            { "SORT_nameAsc", "Nazwa A→Z" },
            { "SORT_nameDesc", "Nazwa Z→A" },

            { "TILE_HINT", "1u = jedno pole strefowania, 8m × 8m · 1 kafelek mapy ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Szukaj…" },

            { "UPLOAD_HINT", "Aby udostępnić projekt, wyślij go z panelu dzielnicy!" },
            { "ACCOUNT_LOGIN", "Zaloguj" },
            { "ACCOUNT_PROFILE_TIP", "Profil" },
            { "ACCOUNT_LOGIN_TIP", "Zaloguj się na konto Paradox, aby wysyłać projekty" },

            { "DUPLOAD_BTN", "Wyślij projekt" },
            { "DUPLOAD_TITLE", "Wyślij projekt" },
            { "DUPLOAD_NAME_LABEL", "Nazwa projektu" },
            { "DUPLOAD_CAT_LABEL", "Typ dzielnicy" },
            { "DUPLOAD_DESC_LABEL", "Opis (opcjonalnie)" },
            { "DUPLOAD_SUBMIT", "Utwórz projekt" },
            { "DUPLOAD_CANCEL", "Anuluj" },
            { "DUPLOAD_NONE", "Najpierw wybierz dzielnicę." },
            { "DUPLOAD_BUSY", "Zapisywanie tej dzielnicy…" },
            { "DUPLOAD_OK", "Projekt utworzony, w szkicach: {path}" },
            { "DUPLOAD_PARTIAL", "Projekt utworzony, nie udało się zapisać {n} elementów." },
            { "DUPLOAD_FAIL", "Nie udało się utworzyć: {err}" },
            { "DUPLOAD_TOO_BIG", "Ta dzielnica ma za dużo treści ({n}, limit {max} na projekt). Podziel ją na mniejsze dzielnice." },
            { "DUPLOAD_OUTBOX", "Aby zgłosić: wrzuć cały folder do blueprints/ w repozytorium warsztatu i zatwierdź." },
            { "DUPLOAD_COPY", "Wybierz ścieżkę" },

            { "BTN_CLOSE", "Zamknij" },
            { "BTN_BACK", "Wróć" },
            { "BTN_CLEAR", "Wyczyść filtry" },
            { "BTN_RETRY", "Ponów" },
            { "HOTKEY_TIP", "{key} otwiera lub zamyka" },

            { "PAGER_FIRST", "Pierwsza strona" },
            { "PAGER_LAST", "Ostatnia strona" },

            { "PROFILE_KEY", "ID autora: " },
            { "PROFILE_SIGNED_IN", "Zalogowano do Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Brak logowania: zaloguj się, aby wysyłać projekty" },
            { "PROFILE_DRAFTS", "Szkice ({n})" },
            { "PROFILE_DRAFT_NOTE", "Przechowywanych do {max} szkiców; najstarsze znikają pierwsze." },
            { "PROFILE_DRAFTS_EMPTY", "Brak szkiców: wybierz dzielnicę i użyj Wyślij projekt w jej panelu." },
            { "PROFILE_MINE", "Twoje ({n})" },
            { "PROFILE_MINE_NOTE", "Dopasowywane do lokalnego klucza autora; warsztat nigdy nie pokazuje danych konta." },
            { "NICK_EDIT", "Zmień nick" },
            { "NICK_SAVE", "Zapisz" },
            { "NICK_CANCEL", "Anuluj" },
            { "NICK_SAVED", "Nick zapisany: działa od razu lokalnie i trafi do warsztatu z następnym przesłaniem blueprintu." },
            { "NICK_BAD", "Nick musi mieć 4-48 znaków." },
            { "NICK_IO", "Nie zapisano: lokalny folder jest tylko do odczytu." },
            { "NICK_SERVER_OK", "Imię w warsztacie: {name} (zgodne z tym urządzeniem)" },
            { "NICK_SERVER_WAIT", "Warsztat wciąż pokazuje {name}: nowe imię trafi tam z następnym przesłaniem." },
            { "NICK_SERVER_WAIT_NONE", "Nowe imię nie jest jeszcze w warsztacie: trafi z następnym szkicem." },
            { "NICK_SERVER_NONE", "Brak imienia w warsztacie: trafi z pierwszym blueprintem." },
            { "PROFILE_MINE_EMPTY", "Nic, co opublikowałeś, nie jest jeszcze w warsztacie." },

            { "DETAIL_LOADING", "Odczytywanie tego projektu…" },
            { "DETAIL_ERR", "Nie udało się wczytać szczegółów: warsztat nie odpowiedział lub ta wersja nie jest już w repozytorium." },
            { "DETAIL_NODESC", "Autor nie zostawił opisu." },
            { "DETAIL_FACTS", "Zawartość" },
            { "DETAIL_DISTRICT", "Dzielnica źródłowa" },
            { "DETAIL_SIZE", "Obszar" },
            { "DETAIL_EXTENT", "Rozmiar obwiedni" },
            { "DETAIL_BUILDINGS", "Budynki" },
            { "DETAIL_PROPS", "Obiekty i drzewa" },
            { "DETAIL_ZONES", "Działki w strefach" },
            { "DETAIL_ROADS", "Odcinki dróg" },
            { "DETAIL_BYTES", "Pakiet danych" },
            { "DETAIL_CREATED", "Utworzono" },
            { "DETAIL_UPDATED", "Ostatnia aktualizacja" },
            { "DETAIL_GAMEBUILD", "Wersja gry" },
            { "DETAIL_SECTIONS", "Sekcje (adresowane treścią)" },
            { "DETAIL_ASSETS", "Zasoby ({n})" },
            { "SECTION_EMPTY", "(pusto)" },
            { "SECTION_terrain", "Teren" },
            { "SECTION_nets", "Sieć dróg" },
            { "SECTION_objects", "Obiekty" },
            { "SECTION_zones", "Strefy" },
            { "SECTION_areas", "Granice dzielnic" },

            { "APPLY_TITLE", "Zastosuj ten projekt" },
            { "APPLY_NOTE", "Ta wersja nie może jeszcze umieścić go w Twoim mieście: zapis do ratunku musi najpierw przejść testy na żywo, więc ta strona tylko podaje, co zawiera projekt." },
            { "APPLY_NEEDS_MOD", "{n} jego zasobów pochodzi z modów; bez nich zastosowanie będzie niekompletne." },
            { "APPLY_VANILLA", "Wszystkie zasoby pochodzą z podstawowej gry." },

            { "SPEC_TITLE", "Wymagania okładki i zrzutów" },
            { "SPEC_COVER", "Okładka 16:9, zalecane 640×360, SVG lub PNG, do 512 KB (większe są pomijane)." },
            { "SPEC_SHOTS", "Zrzuty: też 16:9, do 512 KB każdy, maksymalnie 3. Ta wersja przyjmuje tylko okładkę." },
            { "SPEC_LIMIT", "Cały pakiet do 24 MB: podziel mocno zabudowaną dzielnicę na mniejsze." },
            { "SPEC_TEXT", "Nazwa do 48 znaków, opis do 2000. Nie pokazuj danych konta na obrazach." },
            { "TERRAIN_TITLE", "Podgląd rzeźby terenu" },
            { "TERRAIN_RANGE", "Wysokości {min} do {max} m · krok {step} m (z sekcji terenu blueprintu)" },
            { "TERRAIN_MISS", "Podgląd pominięty: nie udało się odczytać sekcji." },
            { "TERRAIN_BIG", "Dane terenu {kb} KB, ponad limit podglądu; pominięto." },

            { "CARD_AREA", "{u}u · {tiles} kafelków" },
            { "CARD_AREA_TINY", "Mniej niż 1u" },
            { "CARD_LIKE_TIP", "Lubię to" },
            { "CARD_USE_TIP", "Razy zastosowano" },
            { "CARD_LIKED_TIP", "Już polubione na tym urządzeniu" },
            { "CARD_USED_TIP", "Już policzone na tym urządzeniu" },
            { "STATS_NOTE", "Te liczby pochodzą z pliku statystyk warsztatu: Twoje kliknięcie widać od razu u siebie, a u wszystkich po opublikowaniu liczb przez autora." },
            { "ANONYMOUS", "Anonimowy" },

            { "AGO_NOW", "Właśnie teraz" },
            { "AGO_MIN", "{n} min temu" },
            { "AGO_HOUR", "{n} godz. temu" },
            { "AGO_DAY", "{n} dni temu" },
            { "AGO_MONTH", "{n} mies. temu" },
            { "AGO_YEAR", "{n} lat temu" },

            { "STATUS_LOADING", "Ładowanie projektów…" },
            { "ERR_TITLE", "Nie można połączyć z warsztatem" },
            { "EMPTY_TITLE", "Brak projektów" },
            { "EMPTY_HINT", "Projekty pojawią się tutaj, gdy ktoś wyśle projekt, który przejdzie sprawdzenie." },
            { "NORESULT_TITLE", "Brak pasujących projektów" },
            { "NORESULT_HINT", "Spróbuj innego słowa, lub ustaw Rozmiar na Wszystkie." },
            { "PAGER_TOTAL", "{total} projektów" },
            { "TRUNC_NOTE", "Duży warsztat: pokazuje tylko pierwsze {max}." },

            { "VOTE_LIKE_DONE", "Polubiono (policzone na tym urządzeniu)." },
            { "VOTE_USE_DONE", "Zastosowanie zapisane (to urządzenie)." },
            { "VOTE_DUP", "Każdy projekt można policzyć tylko raz." },
        };

        private static Dictionary<string, string> PanelPtBr() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Oficina de Plantas" },
            { "DEV_TAG", "Dados de teste" },

            { "TYPE_TITLE", "Tipo" },
            { "CAT_all", "Todos" },
            { "CAT_residential", "Residencial" },
            { "CAT_commercial", "Comercial" },
            { "CAT_industrial", "Industrial" },
            { "CAT_park", "Parque" },
            { "CAT_education", "Educação e pesquisa" },
            { "CAT_transit", "Nó de transporte" },
            { "CAT_public_service", "Serviços públicos" },
            { "DESC_residential", "Bairros voltados a moradias, podem misturar lojas ou escritórios" },
            { "DESC_commercial", "Bairros voltados a ruas comerciais, shoppings médios ou grandes ou torres comerciais e de escritórios" },
            { "DESC_industrial", "Bairros voltados a indústria, instalações de recursos, parques tecnológicos ou armazenagem" },
            { "DESC_park", "Bairros voltados a parques e áreas verdes, espaços abertos ou atrações e marcos" },
            { "DESC_education", "Bairros voltados a escolas, institutos de pesquisa ou campi" },
            { "DESC_transit", "Áreas em torno de instalações de passageiros ou de carga, grandes conexões ou malhas viárias complexas" },
            { "DESC_public_service", "Bairros voltados a órgãos públicos e instalações de serviços públicos" },

            { "AREA_TITLE", "Tamanho" },
            { "AREA_all", "Todos" },
            { "AREA_small", "Pequeno · <1000u" },
            { "AREA_medium", "Médio · 1000-4000u" },
            { "AREA_large", "Grande · >4000u" },
            { "SORT_TITLE", "Ordenar por" },
            { "SORT_weekly", "Mais popular" },
            { "SORT_uploadTime", "Atualizado recentemente" },
            { "SORT_createdDesc", "Criação mais recente" },
            { "SORT_createdAsc", "Criação mais antiga" },
            { "SORT_areaDesc", "Maior área" },
            { "SORT_areaAsc", "Menor área" },
            { "SORT_nameAsc", "Nome A→Z" },
            { "SORT_nameDesc", "Nome Z→A" },

            { "TILE_HINT", "1u = uma célula de zoneamento, 8m × 8m · 1 bloco do mapa ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Buscar…" },

            { "UPLOAD_HINT", "Para compartilhar uma planta, envie-a pelo painel do distrito!" },
            { "ACCOUNT_LOGIN", "Entrar" },
            { "ACCOUNT_PROFILE_TIP", "Perfil" },
            { "ACCOUNT_LOGIN_TIP", "Entre na sua conta Paradox para enviar plantas" },

            { "DUPLOAD_BTN", "Enviar planta" },
            { "DUPLOAD_TITLE", "Enviar planta" },
            { "DUPLOAD_NAME_LABEL", "Nome da planta" },
            { "DUPLOAD_CAT_LABEL", "Tipo de bairro" },
            { "DUPLOAD_DESC_LABEL", "Descrição (opcional)" },
            { "DUPLOAD_SUBMIT", "Gerar planta" },
            { "DUPLOAD_CANCEL", "Cancelar" },
            { "DUPLOAD_NONE", "Selecione um distrito primeiro." },
            { "DUPLOAD_BUSY", "Capturando este distrito…" },
            { "DUPLOAD_OK", "Planta gerada, nas suas minutas: {path}" },
            { "DUPLOAD_PARTIAL", "Planta gerada, {n} item(ns) não puderam ser capturados." },
            { "DUPLOAD_FAIL", "Falha ao gerar: {err}" },
            { "DUPLOAD_TOO_BIG", "Este distrito tem conteúdo demais ({n}, limite de {max} por planta). Divida-o em bairros menores." },
            { "DUPLOAD_OUTBOX", "Para enviar: coloque a pasta inteira em blueprints/ do repositório da oficina e faça commit." },
            { "DUPLOAD_COPY", "Selecionar caminho" },

            { "BTN_CLOSE", "Fechar" },
            { "BTN_BACK", "Voltar" },
            { "BTN_CLEAR", "Limpar filtros" },
            { "BTN_RETRY", "Tentar de novo" },
            { "HOTKEY_TIP", "{key} para abrir ou fechar" },

            { "PAGER_FIRST", "Primeira página" },
            { "PAGER_LAST", "Última página" },

            { "PROFILE_KEY", "ID do autor: " },
            { "PROFILE_SIGNED_IN", "Conectado à Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Não conectado: entre para enviar plantas" },
            { "PROFILE_DRAFTS", "Minutas ({n})" },
            { "PROFILE_DRAFT_NOTE", "Guarda até {max} minutas; as mais antigas saem primeiro." },
            { "PROFILE_DRAFTS_EMPTY", "Ainda não há minutas: selecione um distrito e use Enviar planta no painel dele." },
            { "PROFILE_MINE", "Suas ({n})" },
            { "PROFILE_MINE_NOTE", "Cruzado com sua chave de autor local; a oficina nunca mostra dados da conta." },
            { "NICK_EDIT", "Editar apelido" },
            { "NICK_SAVE", "Salvar" },
            { "NICK_CANCEL", "Cancelar" },
            { "NICK_SAVED", "Apelido salvo: vale aqui na hora e vai ao workshop com o próximo envio de blueprint." },
            { "NICK_BAD", "O apelido deve ter 4-48 caracteres." },
            { "NICK_IO", "Não foi possível salvar: a pasta local não permite escrita." },
            { "NICK_SERVER_OK", "Nome no workshop: {name} (igual a este dispositivo)" },
            { "NICK_SERVER_WAIT", "O workshop ainda mostra {name}: o nome novo entra com o próximo envio." },
            { "NICK_SERVER_WAIT_NONE", "O nome novo ainda não está no workshop: entra com o próximo rascunho." },
            { "NICK_SERVER_NONE", "Ainda sem nome no workshop: entra com o seu primeiro blueprint." },
            { "PROFILE_MINE_EMPTY", "Nada do que você publicou está na oficina ainda." },

            { "DETAIL_LOADING", "Lendo esta planta…" },
            { "DETAIL_ERR", "Não foi possível carregar os detalhes: a oficina não respondeu, ou esta versão não está mais no repositório." },
            { "DETAIL_NODESC", "O autor não deixou descrição." },
            { "DETAIL_FACTS", "Conteúdo" },
            { "DETAIL_DISTRICT", "Distrito de origem" },
            { "DETAIL_SIZE", "Área" },
            { "DETAIL_EXTENT", "Tamanho total" },
            { "DETAIL_BUILDINGS", "Edifícios" },
            { "DETAIL_PROPS", "Enfeites e árvores" },
            { "DETAIL_ZONES", "Lotes zoneados" },
            { "DETAIL_ROADS", "Trechos de via" },
            { "DETAIL_BYTES", "Pacote de dados" },
            { "DETAIL_CREATED", "Criado" },
            { "DETAIL_UPDATED", "Última atualização" },
            { "DETAIL_GAMEBUILD", "Versão do jogo" },
            { "DETAIL_SECTIONS", "Seções (endereçadas por conteúdo)" },
            { "DETAIL_ASSETS", "Recursos ({n})" },
            { "SECTION_EMPTY", "(vazio)" },
            { "SECTION_terrain", "Terreno" },
            { "SECTION_nets", "Malha viária" },
            { "SECTION_objects", "Objetos" },
            { "SECTION_zones", "Zonas" },
            { "SECTION_areas", "Fronteiras do distrito" },

            { "APPLY_TITLE", "Aplicar esta planta" },
            { "APPLY_NOTE", "Esta versão ainda não pode colocá-la na sua cidade: escrever num save precisa primeiro passar em testes ao vivo, então esta página só informa o que a planta contém." },
            { "APPLY_NEEDS_MOD", "{n} dos seus recursos vêm de mods; aplicá-las sem eles fica incompleto." },
            { "APPLY_VANILLA", "Todos os recursos vêm do jogo base." },

            { "SPEC_TITLE", "Especificações de capa e capturas" },
            { "SPEC_COVER", "Capa 16:9, recomendado 640×360, SVG ou PNG, até 512 KB (capas maiores são ignoradas)." },
            { "SPEC_SHOTS", "Capturas: mesmo 16:9, até 512 KB cada, no máximo 3. Esta versão só aceita a da capa." },
            { "SPEC_LIMIT", "Pacote inteiro até 24 MB: divida um distrito cheio em vários menores." },
            { "SPEC_TEXT", "Nome até 48 caracteres, descrição até 2000. Não mostre dados da conta nas imagens." },
            { "TERRAIN_TITLE", "Prévia do relevo" },
            { "TERRAIN_RANGE", "Alturas de {min} a {max} m · amostra {step} m (da seção de terreno do blueprint)" },
            { "TERRAIN_MISS", "Prévia ignorada: não foi possível ler esta seção." },
            { "TERRAIN_BIG", "Dados de terreno com {kb} KB, acima do teto da prévia; ignorada." },

            { "CARD_AREA", "{u}u · {tiles} blocos" },
            { "CARD_AREA_TINY", "Menos de 1u" },
            { "CARD_LIKE_TIP", "Curtir" },
            { "CARD_USE_TIP", "Vezes aplicado" },
            { "CARD_LIKED_TIP", "Já curtido neste dispositivo" },
            { "CARD_USED_TIP", "Já contado neste dispositivo" },
            { "STATS_NOTE", "Esses números vêm do arquivo de contagens da oficina: seu voto aparece na hora para você e para todos quando o autor publicar as contagens." },
            { "ANONYMOUS", "Anônimo" },

            { "AGO_NOW", "Agora mesmo" },
            { "AGO_MIN", "há {n} min" },
            { "AGO_HOUR", "há {n} h" },
            { "AGO_DAY", "há {n} d" },
            { "AGO_MONTH", "há {n} meses" },
            { "AGO_YEAR", "há {n} anos" },

            { "STATUS_LOADING", "Carregando plantas…" },
            { "ERR_TITLE", "Não é possível conectar à oficina" },
            { "EMPTY_TITLE", "Ainda não há plantas" },
            { "EMPTY_HINT", "As plantas aparecem aqui quando alguém envia uma e ela passa na validação." },
            { "NORESULT_TITLE", "Nenhuma planta correspondente" },
            { "NORESULT_HINT", "Tente outra palavra, ou defina Tamanho como Todos." },
            { "PAGER_TOTAL", "{total} plantas" },
            { "TRUNC_NOTE", "Oficina grande: mostra só as {max} primeiras." },

            { "VOTE_LIKE_DONE", "Curtida (contada neste dispositivo)." },
            { "VOTE_USE_DONE", "Aplicação registrada (este dispositivo)." },
            { "VOTE_DUP", "Cada planta só pode ser contada uma vez." },
        };

        private static Dictionary<string, string> PanelRu() => new Dictionary<string, string>
        {
            { "PANEL_TITLE", "Мастерская чертежей" },
            { "DEV_TAG", "Тестовые данные" },

            { "TYPE_TITLE", "Тип" },
            { "CAT_all", "Все" },
            { "CAT_residential", "Жилые" },
            { "CAT_commercial", "Коммерческие" },
            { "CAT_industrial", "Промышленные" },
            { "CAT_park", "Парки" },
            { "CAT_education", "Образование и наука" },
            { "CAT_transit", "Транспортный узел" },
            { "CAT_public_service", "Государственные службы" },
            { "DESC_residential", "Районы с упором на жильё; можно смешивать магазины и офисы" },
            { "DESC_commercial", "Районы с упором на торговые улицы, средне-крупные ТЦ или деловые и торговые башни" },
            { "DESC_industrial", "Районы с упором на промышленность, ресурсные объекты, технопарки или склады" },
            { "DESC_park", "Районы с упором на парки и зелёные зоны, открытые пространства или достопримечательности" },
            { "DESC_education", "Районы с упором на школы, научно-исследовательские институты или кампусы" },
            { "DESC_transit", "Территории вокруг пассажирских или грузовых объектов, крупных развязок или сложных дорожных сетей" },
            { "DESC_public_service", "Районы с упором на госучреждения и объекты государственных служб" },

            { "AREA_TITLE", "Размер" },
            { "AREA_all", "Все" },
            { "AREA_small", "Малый · <1000u" },
            { "AREA_medium", "Средний · 1000-4000u" },
            { "AREA_large", "Большой · >4000u" },
            { "SORT_TITLE", "Сортировка" },
            { "SORT_weekly", "Самые популярные" },
            { "SORT_uploadTime", "Недавно обновлённые" },
            { "SORT_createdDesc", "Созданные позже всех" },
            { "SORT_createdAsc", "Созданные раньше всех" },
            { "SORT_areaDesc", "Наибольший размер" },
            { "SORT_areaAsc", "Наименьший размер" },
            { "SORT_nameAsc", "Имя A→Z" },
            { "SORT_nameDesc", "Имя Z→A" },

            { "TILE_HINT", "1u = одна клетка зонирования, 8m × 8m · 1 тайл карты ≈ {tileu}u" },
            { "SEARCH_PLACEHOLDER", "Поиск…" },

            { "UPLOAD_HINT", "Чтобы поделиться чертежом, загрузите его из панели района!" },
            { "ACCOUNT_LOGIN", "Войти" },
            { "ACCOUNT_PROFILE_TIP", "Профиль" },
            { "ACCOUNT_LOGIN_TIP", "Войдите в аккаунт Paradox, чтобы загружать чертежи" },

            { "DUPLOAD_BTN", "Загрузить чертёж" },
            { "DUPLOAD_TITLE", "Загрузить чертёж" },
            { "DUPLOAD_NAME_LABEL", "Название чертежа" },
            { "DUPLOAD_CAT_LABEL", "Тип района" },
            { "DUPLOAD_DESC_LABEL", "Описание (необязательно)" },
            { "DUPLOAD_SUBMIT", "Создать чертёж" },
            { "DUPLOAD_CANCEL", "Отмена" },
            { "DUPLOAD_NONE", "Сначала выберите район." },
            { "DUPLOAD_BUSY", "Захват этого района…" },
            { "DUPLOAD_OK", "Чертёж создан, в ваших черновиках: {path}" },
            { "DUPLOAD_PARTIAL", "Чертёж создан, но {n} объект(ов) захватить не удалось." },
            { "DUPLOAD_FAIL", "Не удалось создать: {err}" },
            { "DUPLOAD_TOO_BIG", "В этом районе слишком много содержимого ({n}, предел {max} на чертёж). Разделите его на более мелкие районы." },
            { "DUPLOAD_OUTBOX", "Как отправить: поместите всю папку в blueprints/ в репозитории мастерской и сделайте коммит." },
            { "DUPLOAD_COPY", "Выбрать путь" },

            { "BTN_CLOSE", "Закрыть" },
            { "BTN_BACK", "Назад" },
            { "BTN_CLEAR", "Сбросить фильтры" },
            { "BTN_RETRY", "Повторить" },
            { "HOTKEY_TIP", "{key} — открыть или закрыть" },

            { "PAGER_FIRST", "Первая страница" },
            { "PAGER_LAST", "Последняя страница" },

            { "PROFILE_KEY", "ID автора: " },
            { "PROFILE_SIGNED_IN", "Выполнен вход в Paradox" },
            { "PROFILE_NOT_SIGNED_IN", "Нет входа: войдите, чтобы загружать чертежи" },
            { "PROFILE_DRAFTS", "Черновики ({n})" },
            { "PROFILE_DRAFT_NOTE", "Хранится до {max} черновиков; самые старые удаляются первыми." },
            { "PROFILE_DRAFTS_EMPTY", "Черновиков пока нет: выберите район и используйте «Загрузить чертёж» в его панели." },
            { "PROFILE_MINE", "Ваши ({n})" },
            { "PROFILE_MINE_NOTE", "Сопоставление по локальному ключу автора; мастерская никогда не показывает данные аккаунта." },
            { "NICK_EDIT", "Изменить ник" },
            { "NICK_SAVE", "Сохранить" },
            { "NICK_CANCEL", "Отмена" },
            { "NICK_SAVED", "Ник сохранён: здесь он действует сразу, а в мастерскую попадёт со следующей публикацией чертежа." },
            { "NICK_BAD", "Ник должен быть 4-48 символов." },
            { "NICK_IO", "Не сохранено: локальная папка недоступна для записи." },
            { "NICK_SERVER_OK", "Имя в мастерской: {name} (совпадает с этим устройством)" },
            { "NICK_SERVER_WAIT", "В мастерской всё ещё {name}: новое имя попадёт туда со следующей публикацией." },
            { "NICK_SERVER_WAIT_NONE", "Новое имя ещё не в мастерской: попадёт со следующим черновиком." },
            { "NICK_SERVER_NONE", "Имени в мастерской пока нет: появится с первым чертёжом." },
            { "PROFILE_MINE_EMPTY", "Ваших публикаций в мастерской пока нет." },

            { "DETAIL_LOADING", "Чтение этого чертежа…" },
            { "DETAIL_ERR", "Не удалось загрузить подробности: мастерская не ответила или этой версии уже нет в репозитории." },
            { "DETAIL_NODESC", "Автор не оставил описания." },
            { "DETAIL_FACTS", "Состав" },
            { "DETAIL_DISTRICT", "Исходный район" },
            { "DETAIL_SIZE", "Площадь" },
            { "DETAIL_EXTENT", "Габарит" },
            { "DETAIL_BUILDINGS", "Здания" },
            { "DETAIL_PROPS", "Объекты и деревья" },
            { "DETAIL_ZONES", "Размеченные участки" },
            { "DETAIL_ROADS", "Участки дорог" },
            { "DETAIL_BYTES", "Пакет данных" },
            { "DETAIL_CREATED", "Создано" },
            { "DETAIL_UPDATED", "Обновлено" },
            { "DETAIL_GAMEBUILD", "Версия игры" },
            { "DETAIL_SECTIONS", "Разделы (по содержимому)" },
            { "DETAIL_ASSETS", "Ресурсы ({n})" },
            { "SECTION_EMPTY", "(пусто)" },
            { "SECTION_terrain", "Рельеф" },
            { "SECTION_nets", "Дорожная сеть" },
            { "SECTION_objects", "Объекты" },
            { "SECTION_zones", "Зоны" },
            { "SECTION_areas", "Границы района" },

            { "APPLY_TITLE", "Применить этот чертёж" },
            { "APPLY_NOTE", "Эта версия пока не может разместить его в вашем городе: запись в сохранение требует сначала пройти проверку в игре, поэтому здесь лишь перечислен состав чертежа." },
            { "APPLY_NEEDS_MOD", "{n} его ресурсов из модов; без подходящих модов применение будет неполным." },
            { "APPLY_VANILLA", "Все ресурсы из базовой игры." },

            { "SPEC_TITLE", "Требования к обложке и скриншотам" },
            { "SPEC_COVER", "Обложка 16:9, рекомендуется 640×360, SVG или PNG, до 512 КБ (больше — не показывается)." },
            { "SPEC_SHOTS", "Скриншоты: тоже 16:9, до 512 КБ каждый, не более 3. Эта версия пока принимает только обложку." },
            { "SPEC_LIMIT", "Весь пакет до 24 МБ: разделите переполненный район на несколько поменьше." },
            { "SPEC_TEXT", "Имя до 48 символов, описание до 2000. Не попадайтесь с данными аккаунта на изображениях." },
            { "TERRAIN_TITLE", "Предпросмотр рельефа" },
            { "TERRAIN_RANGE", "Высоты {min}…{max} м · шаг {step} м (по секции terrain самого чертежа)" },
            { "TERRAIN_MISS", "Предпросмотр пропущен: секцию не удалось прочитать." },
            { "TERRAIN_BIG", "Данные рельефа {kb} КБ — выше предела предпросмотра, пропущено." },

            { "CARD_AREA", "{u}u · {tiles} тайл(ов)" },
            { "CARD_AREA_TINY", "Меньше 1u" },
            { "CARD_LIKE_TIP", "Нравится" },
            { "CARD_USE_TIP", "Раз применено" },
            { "CARD_LIKED_TIP", "Уже отмечено на этом устройстве" },
            { "CARD_USED_TIP", "Уже засчитано на этом устройстве" },
            { "STATS_NOTE", "Эти числа берутся из файла статистики мастерской: ваш голос сразу виден у вас и у всех после публикации статистики автором." },
            { "ANONYMOUS", "Аноним" },

            { "AGO_NOW", "Только что" },
            { "AGO_MIN", "{n} мин назад" },
            { "AGO_HOUR", "{n} ч назад" },
            { "AGO_DAY", "{n} дн назад" },
            { "AGO_MONTH", "{n} мес назад" },
            { "AGO_YEAR", "{n} г назад" },

            { "STATUS_LOADING", "Загрузка чертежей…" },
            { "ERR_TITLE", "Не удалось связаться с мастерской" },
            { "EMPTY_TITLE", "Чертежей пока нет" },
            { "EMPTY_HINT", "Чертежи появятся здесь, когда кто-то загрузит их и они пройдут проверку." },
            { "NORESULT_TITLE", "Нет подходящих чертежей" },
            { "NORESULT_HINT", "Замените ключевое слово или верните размер «Все»." },
            { "PAGER_TOTAL", "Всего {total}" },
            { "TRUNC_NOTE", "В мастерской много записей, показаны только первые {max}." },

            { "VOTE_LIKE_DONE", "Понравилось (счёт на этом устройстве)." },
            { "VOTE_USE_DONE", "Применение записано (это устройство)." },
            { "VOTE_DUP", "Один чертёж можно засчитать только один раз." },
        };

        /// <summary>C# 侧取一条面板文案（日志、异常降级用；正常渲染走前端 cs2/l10n）。</summary>
        public static string T(string slug)
        {
            Dictionary<string, string> d = Panel(s_Active);
            string v;
            if (d.TryGetValue(slug, out v) && !string.IsNullOrEmpty(v)) return v;
            return PanelEn().TryGetValue(slug, out v) ? v : slug;
        }

        /// <summary>
        /// 面板词条字典：主键与 Common.ACTION 形态各注册一次（BLG 两条 Hook 路径都认）。
        /// 与选项页同理，缺键先用英文补，避免 KeyNotFound。
        /// </summary>
        public static Dictionary<string, string> BuildPanelMap(string locale)
        {
            Dictionary<string, string> d = Panel(locale);
            Dictionary<string, string> en = PanelEn();
            Dictionary<string, string> map = new Dictionary<string, string>(d.Count * 2 + en.Count * 2);
            foreach (KeyValuePair<string, string> kv in en)
            {
                if (!d.ContainsKey(kv.Key)) d[kv.Key] = kv.Value;
            }
            foreach (KeyValuePair<string, string> kv in d)
            {
                map[PanelKeyKit.Key(kv.Key)] = kv.Value;
                map[PanelKeyKit.ActionKey(kv.Key)] = kv.Value;
            }
            return map;
        }

        /// <summary>面板 slug 清单（T3 用它钉「三份表键集必须一致」）。</summary>
        public static List<string> PanelSlugs(string locale)
        {
            return new List<string>(Panel(locale).Keys);
        }
    }

    /// <summary>喂给 GameManager.instance.localizationManager.AddSource(...) 的那一层：选项页。</summary>
    internal sealed class LocaleSource : IDictionarySource
    {
        private readonly Dictionary<string, string> m_Entries;

        public LocaleSource(BlueprintHubSetting setting, string locale)
        {
            m_Entries = LocaleTable.BuildEntries(setting, locale);
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return m_Entries;
        }

        public void Unload() { }
    }

    /// <summary>同一层第二个源：面板词条。分开注册是因为设置页那一份需要 setting 实例算键名。</summary>
    internal sealed class PanelLocaleSource : IDictionarySource
    {
        private readonly Dictionary<string, string> m_Entries;

        public PanelLocaleSource(string locale)
        {
            m_Entries = LocaleTable.BuildPanelMap(locale);
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return m_Entries;
        }

        public void Unload() { }
    }
}
