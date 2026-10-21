import io

p = 'tools/dev-preview.mjs'
s = io.open(p, encoding='utf-8').read()

# ---- ① session 状态：单个 category → 数组 categories（与 C# 的 Query.Categories 同构） ----
old = '''  writeOn: false, likedFlag: false, serverLikeRaw: "", appliedTo: "",'''
new = '''  // v0.13.0 需求 1：左栏类型是**多选**（C# 侧 `Query.Categories` 是数组，空 = 全部）。
  // 台子原来只有一个 `category` 字符串 —— 于是「多选筛选」这件事在预览台里根本不存在，
  // 任何钉它的 DOM 断言都是假绿。这里是那一处必须镜像的地方。
  categories: [],
  writeOn: false, likedFlag: false, serverLikeRaw: "", appliedTo: "",""'
assert old in s
s = s.replace(old, new, 1)

# ---- ② 命令：点已选中的取消、点 all 清空、其余 toggle（与 CatalogService.SetCategory 逐条同义） ----
old = '''  if (kind === "cat") { session.category = session.category === arg ? "" : arg; session.page = 1; }'''
new = '''  if (kind === "cat") {
    // 与 C# `CatalogService.SetCategory` 逐条同义：
    //  · "all" 或空串 = **清空整组选择**（「全部」不属于集合，它是单选语义）；
    //  · 已知类型 = toggle（点已选中的取消它）；未知类型 = 忽略。
    if (!arg || arg === "all") session.categories = [];
    else if (CAT_IDS.includes(arg)) {
      session.categories = session.categories.includes(arg)
        ? session.categories.filter((c) => c !== arg)
        : session.categories.concat([arg]);
    }
    session.page = 1;
  }'''
assert old in s
s = s.replace(old, new, 1)

# ---- ③ 筛选：任一命中即出现（并集），与 BrowseKit.CategoryMatches(ListItem, string[]) 同义 ----
old = '''  if (session.category) pool = pool.filter((x) => (x.categories || []).includes(session.category));'''
new = '''  // v0.13.0 需求 1：多选取**并集**（任一命中即出现）—— 与 C# `BrowseKit.CategoryMatches(it, string[])` 同义。
  if (session.categories.length) {
    pool = pool.filter((x) => {
      const cats = x.categories || [];
      return session.categories.some((c) => cats.includes(c));
    });
  }'''
assert old in s
s = s.replace(old, new, 1)

# ---- ④ 左栏：选中态与「全部」= 集合为空；定义说明只在恰好选中一类时显示 ----
old = '''      {
        id: "all", slug: "CAT_all", descSlug: "", label: "all",
        count: src.items.length,
        selected: !session.category || session.category === "all",
      },
      ...CAT_IDS.map((id) => ({
        id, slug: "CAT_" + id, descSlug: "DESC_" + id, label: id,
        count: src.items.filter((x) => (x.categories || []).includes(id)).length,
        selected: session.category === id,
      })),
    ],
    catSlug: "CAT_" + (session.category || "all"),
    catDescSlug: !session.category || session.category === "all" ? "" : "DESC_" + session.category,'''
new = '''      {
        id: "all", slug: "CAT_all", descSlug: "", label: "all",
        count: src.items.length,
        selected: session.categories.length === 0,
      },
      ...CAT_IDS.map((id) => ({
        id, slug: "CAT_" + id, descSlug: "DESC_" + id, label: id,
        count: src.items.filter((x) => (x.categories || []).includes(id)).length,
        selected: session.categories.includes(id),
      })),
    ],
    // 定义说明只在**恰好选中一类**时给（与 C# 同一条：两类同时选中时写哪句都不对）
    catSlug: "CAT_" + (session.categories.length === 1 ? session.categories[0] : "all"),
    catDescSlug: session.categories.length === 1 ? "DESC_" + session.categories[0] : "",'''
assert old in s
s = s.replace(old, new, 1)

# ---- ⑤ URL 参数：?cat=a,b 支持多值（单值仍然照旧） ----
old = '''    session.category = ["", ...CAT_IDS].includes(g("cat", "")) ? g("cat", "") : "";   // "all" 归零 = 全部（与 C# 同义）'''
new = '''    // v0.13.0 需求 1：`?cat=park,transit` = 多选；单值照旧；"all"/空 = 全清（与 C# 同义）
    session.categories = String(g("cat", "")).split(",")
      .map((x) => x.trim())
      .filter((x) => CAT_IDS.includes(x));'''
assert old in s
s = s.replace(old, new, 1)

io.open(p, 'w', encoding='utf-8').write(s)
print('dev-preview 改成多选')
