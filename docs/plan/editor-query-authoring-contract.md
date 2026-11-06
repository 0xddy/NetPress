# 查询家族共享能力与迁移契约（2026-11-06）

接续 E-039/E-013/E-023 的冻结清单。本批为 query、query-pagination、previous/numbers/next、query-no-results、post-template；不重新开启模块发现，不把声明接通当作完整交互验收。

## 已核实的原生结构与当前缺口

| 块 | 原生保存与运行时目标 | 当前需接通的路径 |
| --- | --- | --- |
| query | `save` 保存 tagName 外壳及 InnerBlocks；布局属于查询外壳 | 发现时缺 Layout 声明，已在 f23fd7fe 接通；原公开出口固化结果，原导入退化为 group，需专用递归迁移。 |
| query-pagination | 保存 InnerBlocks，不保存运行时 nav；固定 flex，不能切换类型/继承 | 排版/渐变/元素色与实际 nav 布局；默认 flex 来自属性默认值，重置不能变成 flow。 |
| previous / numbers / next | 无静态 save，自闭合保存配置；服务端生成链接/数字 | 八项排版、背景/渐变；原生文字色关闭。保父分页上下文和只读绑定。 |
| query-no-results | 只保存 InnerBlocks；运行时按结果条件生成外壳 | 排版/渐变/整块对齐；空/非空结果不能决定导出时是否保留作者子树。 |
| post-template | 只保存模板 InnerBlocks，不保存命中文章的 ul/li | 排版/渐变/边框/四边间距/gap与布局。布局作用于实际 ul；裸 grid 未显式给列数时为 12rem 最小宽度的自适应网格；编辑器切换到网格会显式写入 3 列。gap 默认 1.25em，仅 CSS 默认、不写作者数据。 |

证据：私有参考容器仅执行只读 `cat`，14 类 block.json 已缓存到 `artifacts/editor-next-query-source/query-authoring-native/`；现有 block-library.js 中 post-template/save:60843、query/save:65056、pagination/save:66072、no-results/save:65793。三个分页子块 index 的 settings 未声明 save，不能把编辑器 wrapper 导成静态内容。主题 selectors 与作者保存目标分别核对。

发现时 NodeView 的文章模板列表持有真实属性和预览 CSS，但编辑器 CSS 的 `:not(.is-grid)` 会覆盖新增 is-layout-grid；访客默认 post-template 强制 grid 且子项 margin 清零。上述布局与样式目标已在 f23fd7fe 修正，并通过受影响场景检查。通用布局读取尊重显式属性默认值，不把默认值写回存储。分页 numbers 的原生 midSize 默认 2，当前后端声明也是 2；不把它误列为现有后端缺陷。

## 核心、接线与迁移边界

1. 共享能力由同一 authoring-supports.json 投影。补齐这七类离线后备定义，保持真实 API/主题/插件定义优先，不把后备当正常运行缺块。分页父使用带默认值的 layout 对象；作者 layout=null/缺省时仍恢复默认 flex。文章模板默认 flow；显式列数 3 时固定三列，裸 grid 沿通用原生规则使用 12rem 最小宽度的自适应网格，不把编辑器 UI 的 columnCount=3 解构默认值冒充访客默认。
2. 作者排版/颜色/边框和 layout 必须到达真实外壳，预览、访客、缓存 CSS 与编辑器一致。文章模板的活动项及额外预览外壳不是公开保存结构。查询仍执行一次并共享 ContentQuery、ContentPage 和分页上下文。
3. 公共迁移必须递归保存查询配置和原始模板子树；不能调用动态查询渲染器把结果固化，也不能因当前空结果删除作者模板。原生 query 对象与本站摊平字段需双向映射；queryId/tagName/布局/metadata、箭头/标签/数字范围及作者外观分别保留。
4. 原生 query 默认包含 perPage=null、inherit=true 等，不能直接套用本站插入器的默认值。已有 NP 文档的实际配置在公开出口显式表达；未建模的原生参数必须保留，并在 E-013/E-041 中核实执行支持，不能以保存了 JSON 冒充筛选执行通过。
5. 作者、术语、内容引用必须沿现有映射回调；未解析引用不得悄悄扩大查询。现有 NP 分页键按 contentId/blockId/renderPath 隔离，不为迁移重写已有站点链接；原生 queryId 保持可导出。继承查询、独立查询、多循环及空结果分别验证。
6. 复用已有集中场景与 QueryIdentityCache/QueryLoopBinding 受影响检查；查询样本使用独立简单 page 数据，避免查询包含自身模板的主文章造成递归。整轮代码冻结后再统一完整门禁、正式资源及真实 WP/NP 页面验收。

实施顺序：核心声明/默认布局/渲染目标 → 前端后备与 View 接线 → 原生递归迁移与引用映射 → 本批集中开发检查。任何一个未完，均不能将本批或 E-039 标为实施完成。

## 原生查询配置与公开出口子阶段

- 原生 7.1.4 的 `query.taxQuery` 为 `{include:{taxonomy:[ids]},exclude:{taxonomy:[ids]}}`；仍识别旧 `{taxonomy:[ids]}` 及 categoryIds/tagIds。私有参考容器只读取得的 `blocks.php:2820–3047` 确认这些术语条件固定 `include_children=false`，不能沿用本站 `QueryTermFilter.IncludeChildren=true` 默认。作者允许正整数、逗号分隔字符串或数组；parents 为多个内容 ID，format 另组成格式分类法条件。未执行支持项不能以保留 JSON 冒充查询等价。
- 当前 root 已实现公开出口基础：七块专用递归保存，query 只有作者外壳，另三容器只有原子树，三个分页叶为自闭合；post-title/excerpt/author 先接动态声明保存（post-date 复用既有 PHP 日期格式专用出口），避免原模板中的上下文叶被空渲染删除。四类叶的完整原生属性别名与其余作者能力仍属于后续 post 家族范围。
- 每篇正文预分配 queryId，递归容器共用；保留已有唯一非负 ID，重复或缺省时分配空闲 ID，作者树保持不变。JSON 中显式表达当前 NP 查询默认值，已有 raw query 的未知成员继续保留。
- 旧 slug 和单组术语筛选在公开出口解析为 IDs；本站包含后代的条件显式展开当前后代，因为原生 query 本身不包含后代。标准 `metadata.netpressQuery` 保存 version=1、原平铺配置及 nativeQuery 投影快照。下一阶段导入需先在源身份下比较投影是否已被原生编辑，只有未更改时恢复本站扩展，随后只映射一次 ID；不能在映射后直接与旧 ID 快照比较，也不能覆盖原生编辑后的条件。
- 同一 taxonomy/操作的多个独立 AND 条件不能直接并成 OR。排除条件已等价合并为并集，重复/包含关系的包含条件收拢为较小集合，显式 ids:[0] 的空命中条件保持投影；非包含关系的独立包含条件当前明确报不能投影，不能静默扩大筛选。继续处理不具备原生表达能力的剩余条件；该互操作限制尚未结案，不属于新的已批准 UI 例外。
- 接下来的导入与编辑器接线必须保留显式 null、false、空数组及与本站 schema 默认值相同的平铺值；否则 raw query 或 metadata 的旧值可能在清空/重置后复活。先完成此契约，再做查询公共往返与跨站验收。

状态：f23fd7fe 的核心准备开发检查已通过；公开出口基础已编译通过，正在扩既有单站场景。导入、扩展元数据校验、跨站作者/术语/内容引用及前向回填、原生属性完整对应与集中往返尚未完成，本批及 E-039 均不能标为完成。
