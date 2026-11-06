# NetPress 接续记录 · 2026-11-07 B4收尾

## 用户约束

- 持续完成仓库内总计划；自动接续，不设定时、不等用户提醒。不 push，npm 正式发布暂缓。
- 整个目标模块一次盘点→问题入账/冻结→批量实施→集中测试→收集全部失败再返修。不要逐按钮重开WP或重跑全套。
- WP页面、内部子按钮、交互和UI均须对齐。两项已授权例外：手机图片URL保持可用宽度；删除当前导航覆盖层返回原文章并保留引用。
- 每批后更新此摘要。没有主动压缩工具，不能声称手动压缩；系统压缩后按本页接续。

## 仓库与目标状态

- 分支 `week4-editor`。本次B4提交标题：`feat(editor): 补齐外壳偏好、私有批注和设计编辑`；实际hash以 `git log -1` 为准。此前B1 `33f609e7`、B2 `bd6d2292`、B3 `b611a475`。
- 冻结45组，当前 **42组已实施待统一验收，3组未闭合**：E002、E037、E039。不是项目整体剩余数，更非45个崩溃。
- B4六组 E001/E004/E006/E020/E027/E038 已核销到待统一验收；E002保留未达/待优先级答复。独立继续B5 E037/E039有明确依据，不等外部回复阻塞其他工作。
- 机器台账 `docs/plan/editor-discovery-freeze.json` 的 repairCheckpoint/currentRepairProgress、executionBatches、b4BatchDevelopment、b5BatchDevelopment 为当前状态；原发现定义/证据不修改。两页32/45顶部已更新42/3。
- 保护用户改动 `docs/plan/33-collaboration.html`，以及未跟踪AGENTS.md、CLAUDE.md、tmp/、client/npui/icons/wp-icons/__pycache__/。本次只暂存186个自有文件，未暂存这些路径。
- 按agent.md：Root负责核心/SDK/存储/查询/安全/主题/迁移。明确独立只读任务用 Terra `gpt-6.1-terra`，独立施工用 Sol `gpt-6.1-sol` high，fork none。核心先编译再发叶子。原代理最多返修2次，notes UI原Sol已用满，之后Root接手。
- 当前无活跃exec/test/施工/探查句柄。旧 query_wxr_import_scene pending_init 不干预。goal保持active，不在总目标未达成时标complete。

## 待答复问题

E002异步问题仍待用户答复：保留WP完整动效时，冻结参考首次可点击p95约191ms、本站215ms；已测sub100ms方案路径漂移277.2px。选项为“保留WP动效，以原生对齐为准”或“严格100ms，允许调整动效”。未回复不等于批准，不偷偷改门槛或动效。
证据/脚本：`artifacts/inserter-first-action/{probe.cjs,analyze.cjs}`，`run-dfd01f9fd5ad488e8e50a2761fdc2765/`。Chromium153/200段/每组21次；20%位移82.5ms但漂移不接受。

## 本次B4交付

- E004：四页偏好/欢迎、原生自定义字段面板及独立CustomFields契约，完整存储/修订/REST/WXR/UI；隐藏块、成功插入频次、主题样式、边界光标、右键菜单、起始样板接真实运行时。偏好按siteURL|userID隔离。
- E006：区域循环/成组/NBSP/[[文章建议/列表折叠；私有批注完整后端与WXR、原生浮动栏+全部批注侧栏、提及/真实头像、富文本/事件/版本/错误状态；内容角色和设计编辑/退出/disabled/Inspector/toolbar/ListView接线。
- CustomFields SDK增7符号；EditorNotes增6；Role/ContentRole增4；UserQuery.PublicNameSearch增2，共19新增符号。源码资源5109。当前实际编译CoreBlockCatalog107项，勿混成原生元数据120/候选44或问题组数。
- 批注同comments表 IsEditorNote 全局EF排除，普通recursive SQL也排除；仅私有store限note绕过滤。mentions先按公开名/slug查询再分页，不暴露邮箱。状态事件保持根正文与原作者；WXR源ID/引用/提及按新文章作用域映射，跳过/歧义/缺根不误连本机ID。
- 双库迁移：CustomFields PG20261106183031/SQLite20261106183034；EditorNotes PG20261106193037/SQLite20261106193044。没有应用开发数据库；真实宿主验收为新建临时SQLite。PG迁移/完整门禁仍留统一验收。
- E020 required密码与空POST保护已实测。E027原三个module slot错误边界；E038实际实体canEdit控制样板编辑入口，补核均通过。

## E001与本轮宿主修复

- 已稳定复现一种同症状缺口：原生DOM光标在受限引用既有列表文字，PM仍是旧NodeSelection；nativeSelectionPlugin原先只同步Text/AllSelection，Enter会操作旧位置。
- create.ts仅当DOM是折叠Text光标时允许从旧NodeSelection同步；真正节点边界、CellSelection/SiblingSelection、输入法、其他编辑器保留原处理。commands原it扩展未增数。
- 修复前失败 `b4-e001-reproduction.log`；修复后commands/navigation/bindings/locks **4文件24项通过** `b4-e001-affected-fixed.log`；editor typecheck及2TS lint通过。
- 原历史那一次失败未记录完整trace，不能声称恢复其确切状态。依据为新的确定性失败/修复及真实原路径，不是只靠后来幸运通过；最终回归保留观察。
- E2E原firstFact可设 `NETPRESS_E2E_EDITOR_SECTION=quote` 只运行既有引用大子场景，独立上传2张真实图片用于替换。默认完整顺序不变；不得把这个scope称为整个outer Fact全部验收。
- 原引用8个helper已统一聚合异常，失败单独截图、重载已保存同篇继续下一子场景；不增加Fact/文件。CheckAllowed原click→End→DOM断言→Enter顺序无新增等待，轻量记录DOM/PM/dispatch到 `artifacts/quote-enter-e2e/<GUID>/events.json`。
- 原路径/保存/访客通过；trace `4088c642264b4119aad9c400364c4c8c/events.json`。集中8流程最初仅quote-elements低对比度入口失败。
- 真根因是新主题样式偏好 `.npe-canvas:not([data-np-theme-styles=false])` 提高了CSS权重，覆盖作者局部浅色链接。EditorStylesPipeline改为 `:where(:not(...))`，不增加权重，BlockThemingTests原断言同步。
- 最终主题 **3/3** `b4-theme-cascade-check.log`；真实引用 **8/8子流程，1/1 Fact** `b4-quote-cascade-closeout-host.log`，含外观、允许列表、背景、元素色、语言、图片、公式和脚注。Host/CLI/E2E Release零警告 `b4-quote-cascade-closeout-build.log`。
- editor/vendor/SDK/revisions/classic为真实宿主构建过一次 `b4-e001-runtime-assets.log`，不是独立包或全轮验收。

## 集中测试证据（均在 artifacts/editor-next-query-source）

- 首轮 `b4-concentrated-editor.log` 16文件145项137过8失败；`b4-concentrated-backend.log`17项13过4失败。请求12类过滤不等于12类都证明覆盖。
- 收集12项及尾部后统一修：Mappers可编辑投影不再依赖IsProtected；useUi layout订阅；WXR跳过已存在正文的普通评论；手机新批注取消解除inert后恢复焦点；上述CSS权重。
- 测试前提修正：锁与绑定只读解耦、未知templatepart不假装已登记、完整标题目录/快速搜索/实际按钮无障碍名、ResizeObserver活跃目标、每次新Response、空密码无cookie、越界评论空页、WXR正确text属性/按源ID、提及等待异步结果。
- 受影响前端 `b4-grouped-editor-repair.log`75项74过，notes尾部 `b4-notes-tail-closeout.log`20/20；后端 `b4-grouped-backend-repair.log`10项9过，WXR尾部+原完整迁移 `b4-transfer-tail-closeout.log`2/2。
- 插槽/样板service `b4-slots-permission-closeout.log`7/7；真实PatternTests `b4-permission-closeout.log`1/1。
- workspace类型 `b4-grouped-workspace-types.log`；115TS lint `b4-grouped-final-ts-lint.log`；5CSS `b4-grouped-final-css-lint.log`。E001额外type/lint上述通过。
- C#56文件format verify0 `b4-grouped-format-verify.log`，新增E2E与最终CSS相关3文件verify0 `b4-e001-cascade-format-verify.log`。format有通用workspace加载警告，相关Release构建确实0警告；不要混淆。
- 所有变更原场景Fact/it数与HEAD一致，git diff --check通过。没有新测试文件/Fact/it，不累计重复跑的数量当新增覆盖。
- 宿主首跑旧restore图漏ATL导致媒体上传500。正常restore已先用10886代理但NU1900在线漏洞索引失败；本次仅命令级 `-p:NuGetAudit=false` 用本机缓存刷新依赖，Host ATL已正确随包，零警告构建。未改repo/global配置；最终正常在线audit未验证，要单列/重试，不能冒充通过。

## 下一批B5的精确入口

- 不重新发现或把旧30行都当未实现。已通过PowerShell .NET10加载实际Host里的Sdk+Blocks，`CoreBlockCatalog.All`导出107实际定义。
- `b5-effective-core-supports.json` 是补6项之前快照；`b5-frozen-support-reconciliation.json` 对冻结30源行219能力，**213已声明、6缺失**；`b5-support-source-manifest.json`记录源/DLL/hash。后续用新after文件，不覆盖before。
- 原冻结源 `artifacts/admin-wp-remaining/editor-full-audit/shared-author-supports-evidence-review-039-v2.json`；原生能力 `artifacts/editor-next-query-source/native-shared-supports.json` 已完整含3块supports/selector，直接复用。
- 仅缺：`core/post-date` BorderControls/Gradients；`core/post-featured-image` Padding/Margin；`core/navigation` BlockGap/Align。它们现有metadata分别只有elementColors、shadow/border、contentRole等。
- 不只开flags。核心 AddCore共同投影 `CoreBlocks.SharedAuthoring.cs`，共享JSON前端后备 `schema/shared-authoring.ts`。CoreBlocks.cs登记日期697、特色图743、navigation795；日期/特色图renderer QueryBlocks.cs340/472都用Wrapper；NavigationBlock.cs77布局class到ul、Wrapper在nav。应同时核作者attrs、画布/访客正确根/内层目标和公开WXR。
- `NavigationTransfer.cs`当前ParentAttributes白名单只ref/aria/overlay/anchor/className/layout，需合入共享RootAuthoring投影而不丢菜单引用；PostDateTransfer只管格式，实际HtmlBlockConverter/WxrExporter另有分支。特色图借FeaturedImageTransfer已有图像效果出口，新增间距作用figure，不改img边框/阴影承载。
- E037段落四flags TextIndent/TextColumns/WritingMode/FitText实际true，SDK/UI/schema/canvas/fit-text与访客/WXR已做。`BlockTypographyTests`原两个Facts（第二“文本流四属性贯穿…”）覆盖正负缩进、旧栏数/安全性、四组合迁移。`TypographyPanel`已有四控件；剩余核主题继承/parent/contentOnly/真实字体等全链证据，不能把源码存在直接当全完成。
- B5批量补完后集中跑原 shared-authoring/typography/styles/各3块原场景及后端相应整站。核心先编译再派独立UI/测试叶子。当前没有派发中的代理。

## 全轮仍未完成

B5两组/E002选择后处理；然后完整Debug/Release/frontend/format、正式资产与独立SDK本地包、CLI/宿主/主题/窄屏/原生导入/保存重开统一验收。旧Localization两条曾失败的记录需按当前源码/正式门禁核实，不凭旧结论改代码；旧日志未找到原失败，不宣称当前仍恰好2项。外部npm发布继续暂缓。
