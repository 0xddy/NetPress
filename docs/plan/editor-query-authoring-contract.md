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

## 导入与执行契约（25d3022e 后接续）

- 核心先补 `ContentQuery.AuthorIds`、`ParentIds`（`IReadOnlyList<long>`，空不限制，与旧单值条件叠加），以及 `TermFilter.MatchUnassigned`（默认 false，匹配该分类法无关联的内容，与既有术语命中做 OR，再按 Exclude 决定取反）。ParentIds 中 0 表示无父内容，负数不匹配实际目标；不删改原单值公开契约，不需要表结构迁移。EF 表达式、作者缓存标签、手写查询缓存键与 PublicAPI 同步。
- 原生 standard 格式是没有 post-format 关联，其他格式是 post-format-{slug} 术语。MatchUnassigned 用于正确执行 standard 与其他格式并列的 OR，不以只查询某一格式或返回空结果替代。内容层级由 `ContentFeature.Hierarchy` 判断；不是没有相应类型能力。
- 查询内部平铺补 authors、parents、exclude、formats 列表；旧 author 单值优先于 authors，便于旧调用方和现有检查器修改。公共出口反投影为原生 author、parents、exclude、format。原生 perPage=null 在查询运行时读取 `ISiteOptions.ReadingAsync().PostsPerPage`；不改旧 NP 缺省每页10的语义。
- 导入先比较原始 query 与 metadata.netpressQuery.nativeQuery，确认未被原生改动才恢复 NP 平铺扩展；恢复后映射源 ID，不能先映射再比较。public/private 路径分别映射一次，内容前向引用另按源身份留标记并在所有目标登记后回填；歧义和缺失不使用本站同号记录。编辑器在含 raw query 的节点中保存显式 null、false、空数组和默认值，避免旧条件复活。
- 编译通过后才扩既有单站查询/缓存/WXR和单canvas场景；完整门禁、正式资产与真实页面验收仍留整轮冻结后。此处是待实施的具体契约，不是完成声明。


## 导入与执行开发检查记录

以上契约已接入并通过针对性检查：既有缓存、查询运行、WXR各一条场景；前端3文件33用例；SDK依赖方向48项；类型和Release编译零警告。没有新增Fact/it。WXR验证实际公开五查询导入、未改元数据恢复/原生修改拒绝旧快照、不同作者/术语ID映射，以及public/private原生多作者和内容前向引用回填。受限页面出口缺少查询术语依赖已修复，作者/术语/父术语随包输出。编辑器作者沿原生令牌多选，并使用现有受权限约束的authors候选接口；无宿主保留数字引用输入。

本记录仅为集中修复开发检查：缺失/歧义内容引用和编辑后重导守卫尚需场景证据；独立非包含术语AND、未解析引用公开投影、单篇继承和post家族完整原生对应继续。整个迁移、E-039、正式资产和真实WP/NP统一验收均未完成。


## 引用生命周期补验

b29a263b之后，既有WXR单站单Fact已证明缺失来源不误连本地同号、重复源ID保留未解、同源迟到目标仅回填未编辑条件、清空不复活、异源标记不回填。重导场景复现内容类型改变后仍恢复旧条件，现将有效postType加入expected；显式flat null/空白按运行时默认post，不读旧raw类型。改类型或重置后移除旧回填标记，保留作者当前条件及尚未解析的负值，诊断如实列出。真实1测试通过、零警告、2自有C#空白检查通过；不代表整个迁移或浏览器验收完成。


## 单篇主查询继承契约（de12afbf后）

缓存的原生post-template.php:55–77直接按query.inherit选择全局主查询，不排除单篇请求；在循环内部会克隆并rewind全局查询，不能改继承对象为外层独立查询。本站RequestContext.Contents已有真实主查询结果，FromRoute的单篇查询具有类型/slug/ID、PageSize=1。修复QueryBlock拒绝IsSingular的条件，继承单篇、静态首页及嵌套循环中的主查询，忽略独立筛选和循环页码；不修改请求全局结果，不把正文分页混成查询分页。独立兄弟查询继续自身翻页；无已解析请求的编辑预览仍沿既有独立预览路径。404全局查询识别与未初始化请求的区分仍需后续明确，不以该子范围证明全部继承语义完成。

验收扩现有QueryLoopBinding单站单Fact：真实单篇模板、静态首页、嵌套独立循环中的继承及返回外层、单篇含分页分隔时无查询分页、独立兄弟查询仍可翻页。开发检查仅针对性场景与编译，正式UI/完整门禁留最后统一验收。


请求状态补充：SDK `IRequestContext.IsResolved` 默认接口实现为 `Route.Kind != NotFound`，兼容既有自定义实现；真实RequestContext初始化false，SetMain（包括404/单篇未命中）后true。QueryBlock改以IsResolved决定是否继承：真实404沿空主查询，不能退成独立全站查询；尚未初始化的API预览仍独立。扩现有真实404模板检查与API预览断言，不新增Fact。


同批真实场景暴露静态首页正文?page=2丢失：PermalinkRouter在未读取阅读设置时按FrontPage列表仅取路径分页，后续改成单篇未恢复查询串页码。FrontController只在阅读设置把根路径改成静态单篇时恢复有效正整数page；列表首页不改变，非法值仍沿原路由页码。普通单篇和静态首页必须均显示正文第二页，同时继承查询依然只有主内容、没有查询分页。


开发检查：最终既有QueryLoopBinding单站单Fact真实1通过/0失败、Release依赖编译零警告，5自有C#空白检查通过。普通单篇与静态首页均实际读到正文第二页，独立兄弟查询同时翻页；主查询不受独立筛选或循环页码影响，嵌套返回外层标题不串。真实404空查询与inherit=true API独立预览均验证。core/post-content尚未登记，正文用已有Liquid入口；不以此冒充原生post-content已实现。整组和正式页面统一验收仍未完成。
