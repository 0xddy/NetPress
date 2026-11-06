# 查询家族共享能力与迁移契约（2026-11-06）

接续 E-039/E-013/E-023 的冻结清单。本批为 query、query-pagination、previous/numbers/next、query-no-results、post-template；不重新开启模块发现，不把声明接通当作完整交互验收。

## 已核实的原生结构与当前缺口

| 块 | 原生保存与运行时目标 | 当前需接通的路径 |
| --- | --- | --- |
| query | `save` 保存 tagName 外壳及 InnerBlocks；布局属于查询外壳 | 目前无 Layout 声明；公开导出会渲染当前结果、导入退化为 group，需专用递归迁移。 |
| query-pagination | 保存 InnerBlocks，不保存运行时 nav；固定 flex，不能切换类型/继承 | 排版/渐变/元素色与实际 nav 布局；默认 flex 来自属性默认值，重置不能变成 flow。 |
| previous / numbers / next | 无静态 save，自闭合保存配置；服务端生成链接/数字 | 八项排版、背景/渐变；原生文字色关闭。保父分页上下文和只读绑定。 |
| query-no-results | 只保存 InnerBlocks；运行时按结果条件生成外壳 | 排版/渐变/整块对齐；空/非空结果不能决定导出时是否保留作者子树。 |
| post-template | 只保存模板 InnerBlocks，不保存命中文章的 ul/li | 排版/渐变/边框/四边间距/gap与布局。布局作用于实际 ul；裸 grid 未显式给列数时为 12rem 最小宽度的自适应网格；编辑器切换到网格会显式写入 3 列。gap 默认 1.25em，仅 CSS 默认、不写作者数据。 |

证据：私有参考容器仅执行只读 `cat`，14 类 block.json 已缓存到 `artifacts/editor-next-query-source/query-authoring-native/`；现有 block-library.js 中 post-template/save:60843、query/save:65056、pagination/save:66072、no-results/save:65793。三个分页子块 index 的 settings 未声明 save，不能把编辑器 wrapper 导成静态内容。主题 selectors 与作者保存目标分别核对。

当前 NodeView 的文章模板列表持有真实属性和预览 CSS；编辑器 CSS 的 `:not(.is-grid)` 会覆盖新增 is-layout-grid，需同时处理新模式。访客默认 post-template 目前强制 grid 且子项 margin 清零，需与原生 flow/grid 及实际 gap 一起修正。通用布局读取必须尊重显式属性默认值，且不把默认值写回存储。分页 numbers 的原生 midSize 默认 2，当前后端声明也是 2；不把它误列为现有后端缺陷。

## 核心、接线与迁移边界

1. 共享能力由同一 authoring-supports.json 投影。补齐这七类离线后备定义，保持真实 API/主题/插件定义优先，不把后备当正常运行缺块。分页父使用带默认值的 layout 对象；作者 layout=null/缺省时仍恢复默认 flex。文章模板默认 flow；显式列数 3 时固定三列，裸 grid 沿通用原生规则使用 12rem 最小宽度的自适应网格，不把编辑器 UI 的 columnCount=3 解构默认值冒充访客默认。
2. 作者排版/颜色/边框和 layout 必须到达真实外壳，预览、访客、缓存 CSS 与编辑器一致。文章模板的活动项及额外预览外壳不是公开保存结构。查询仍执行一次并共享 ContentQuery、ContentPage 和分页上下文。
3. 公共迁移必须递归保存查询配置和原始模板子树；不能调用动态查询渲染器把结果固化，也不能因当前空结果删除作者模板。原生 query 对象与本站摊平字段需双向映射；queryId/tagName/布局/metadata、箭头/标签/数字范围及作者外观分别保留。
4. 原生 query 默认包含 perPage=null、inherit=true 等，不能直接套用本站插入器的默认值。已有 NP 文档的实际配置在公开出口显式表达；未建模的原生参数必须保留，并在 E-013/E-041 中核实执行支持，不能以保存了 JSON 冒充筛选执行通过。
5. 作者、术语、内容引用必须沿现有映射回调；未解析引用不得悄悄扩大查询。现有 NP 分页键按 contentId/blockId/renderPath 隔离，不为迁移重写已有站点链接；原生 queryId 保持可导出。继承查询、独立查询、多循环及空结果分别验证。
6. 复用已有集中场景与 QueryIdentityCache/QueryLoopBinding 受影响检查；查询样本使用独立简单 page 数据，避免查询包含自身模板的主文章造成递归。整轮代码冻结后再统一完整门禁、正式资源及真实 WP/NP 页面验收。

实施顺序：核心声明/默认布局/渲染目标 → 前端后备与 View 接线 → 原生递归迁移与引用映射 → 本批集中开发检查。任何一个未完，均不能将本批或 E-039 标为实施完成。

状态：核心能力、默认布局、样式目标及前端后备/View 已实施，正在补充受影响场景；原生递归迁移与引用映射仍待实施，本批尚未完成。
