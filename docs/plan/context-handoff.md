# NetPress 接续记录

## 用户约束与工作方式

- 分支 week4-editor，仓库 G:/Development/Project/NetPress。持续自动推进仓库内剩余事项，不设定时，不等待用户提醒；goal 保持 active。暂缓 npm 对外发布。
- 集中发现相关差异再统一修复；冻结后完整门禁和真实宿主验收，小修只复跑受影响检查。每批更新计划、提交、整理本摘要后继续。没有主动压缩工具，不宣称已手动压缩。
- WordPress 页面、内部按钮、文案和交互实际对照。两项用户明确例外：手机图片链接保留可用宽度（390px 下 popup374/URL280）；删除覆盖层模板后返回原文章并保留引用，不复制 WP7.1.4 错误页。
- 先读 agent.md。主会话负责核心；独立只读 Terra，独立叶子 Sol high，显式模型和 fork_turns=none，施工最多返修两轮。不要新增碎片测试。
- 保留用户修改 docs/plan/33-collaboration.html、未跟踪 AGENTS.md/CLAUDE.md。外部 git 使用每命令代理 http://127.0.0.1:10886，无推送。
- 批量 artifacts 删除曾被自动审批拒绝，已告知用户，不重试绕过。只清理本批明确自有 QA 进程/容器。共享 wp-reference-wordpress-1/db-1 不动。
- 活跃浏览器期间不得重构建 served JS/CSS/Host/CLI。截图 caret:initial，默认隐藏光标会改 contenteditable。

## 本批：导航覆盖层生命周期（待本次提交）

上次提交 734ec803。本批源代码、测试、双语 PO/生成文件及计划 30/32/43 已完成，提交前复查工作区；完成后用 git log 确认新提交。

- NavigationOverlayControl：空列表仅创建；缺失引用但存在相邻模板时保留“缺失”选项，隐藏编辑，警告提供真实默认重置/新建。选择默认清引用；标题加号、按钮可访问名、警告整句翻译、箭头和原生颜色几何已对齐。
- actions/navigation-overlays/PublishButton/useShortcuts：只有当前模板脏时直接保存，其他文章/菜单/identity/globals/模板脏时复核；按钮和 Ctrl+S 同入口。成功保存 closeHistory，失败不切组；保留在途编辑/标题与销毁后响应保护。
- 三个综合场景扩展既有 navigation-overlays.test.tsx（现10项），没有新增碎测试文件。i18n 4107键。

### 有效证据和测试

- 原生生命周期 overlay-lifecycle-reference-004 与005：最后模板删除、相邻模板保留、取消/确认/焦点/原引用/正文访客菜单/默认重置。003 guest取到页眉，不作正文证据。原生模板历史 overlay-history-reference-006：input/reset各2undo2redo，完整树/REST/重载/原引用一致；001–005为脚本调试失败，不算产品缺陷。均在 artifacts/admin-wp-remaining 下，私有tmpfs容器已精准清理。
- 修前 input完整证据 overlay-lifecycle-live-004/baseline-001，reset为live-002/baseline-001：各1undo1redo；filtered补测不得称全批。
- 最终全专项 overlay-lifecycle-live-final/fixed-002：complete/fullBatchComplete，2历史各2undo2redo、37状态、4条历史文章/模板CLI +2生命周期文章CLI，errors0/browserClosed、11hash unchanged，9465退出0。
- 最后纯视觉补验 overlay-lifecycle-visual-final/fixed-001：两生命周期，不重跑图片；runMode=lifecycle-visual/fullBatchComplete=false，complete=true，2CLI、11hash、errors0/browserClosed，55829退出0。警告border1/radius8/bg#fff7e1/text#2e1900/padding14x12/font13/line20，箭头24px，文案“为导航选择一个覆盖层。”；已目检 A-neighbor-missing-template-controls.png。
- 完整前端119文件906/906；workspace type/sampleblocks、ESLint、Stylelint、client build通过。Debug/Release各719通过57门控跳过，Release0警告0错误；format退出0，既有workspace加载警告。日志 artifacts/overlay-lifecycle-*。
- 完整Chromium **52/53**（15666退出1）：引用列表Enter偶发失败又出现；定向复核 **1/1**（20580退出0），不能说全53通过或根因已修。优先下一批排查。
- 创建按钮可访问名首轮失败已修（显式aria-label、h3代替label），全专项fixed002重跑过。最终视觉微调后10项、类型、局部lint、client build、Release全构建0warning及LocalizationTests2/2通过（82082完成）。不重复无关完整门禁。
- 最终冻结 artifacts/overlay-lifecycle-freeze-003.json：JS C18B768B5831649F63401D23EF86FB3F0ED8E36DDBFC93E91F7B4367036B39D3；CSS BBCA6AEB70F7960C182F6B0CA94A45AF9546DF7873F37CACF179206FB33B2E4F；Host D69AEF02C21091FCDBA1A0B82FC24DD9C77A9955DE4A1E4511F5772F4ACD0565；CLI 6D15ABB6D2A2DDDC5C0CE3E79C8EE6FECD7601646DA9F0FDCA1D89F000281933。
- Events307包 artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg，SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。
- 无活跃 QA 宿主/浏览器。原生源码本地 overlay-lifecycle-source-block-library.js:45455-45695、source-editor.css:1722-1795、source-components.css:2529-2566；不重复外部检索。

## 下一批：引用列表 Enter 偶发失败

- tests/NetPress.E2E.Tests/EditorInteractionTests.cs:911-916：reload、li p.Click、End、仅检查DOM active/anchor在p，Enter后li期待2实际1。日志 overlay-lifecycle-e2e.log 与e2e-quote-recheck.log。
- 先取真实事件证据，不能用任意wait或弱化断言当修复。观测 Enter前DOM anchor/offset/active、PM selection type/anchor/head/ancestors、slash/navigation状态、command returns/tr/filter。
- create.ts:260 Enter chain exitNavigationMode/exitCaption/splitListItem/splitHeading；396-414 slash/navigation/table先于buildKeymap/baseKeymap。allowed-blocks.ts permitsAllowedBlocks按quote直接子节点身份/类型，新列表孙节点理论不触发新直接子节点约束，实际未定。
- Terra quote_enter_audit已回报上述事实。新 Terra quote_enter_evidence 正在只读查失败截图/trace路径和最小诊断入口，不运行服务不改文件，收其报告后继续。其余旧代理均已完成。

## 其余真实待办（不要重开已完成项）

- hook五同步filter默认191.79ns/50ns目标；关闭统计10.58ns，五timestamp对约164ns，原子17–37ns。HookTable.cs188-215/227-304逐处理器时间含异常处理/await，HookEntries.cs13-22 invocation increment先于结束timestamp。共享端点会改变逐处理器归因，暂无无损达标方案；不要删统计或改目标声称完成。Terra hook_next_batch_audit已完成。
- inserter正常WP动画首次命中p95 214.5ms/100ms，原生190.7；20%短路径82.5ms但277px路径偏差，不默改用户要求动效。
- SQLite/PG目录overfetch05ab2f5、冷启动2.794s、模板五设计等已经完成；旧日志待办不能当新缺口。
- npm外部发布、真机和生产长跑条件单列，未验证不声称完成。

## 工具经验

- pnpm目录client。MTP dotnet test --solution NetPress.slnx；定向 --project ... -- --filter-method '*中文*'。
- Windows rg不展开路径glob；HTML单行可能极长，只提取定点短段。JSON只输出小字段。
- 原生fixture共享WP文件只读，私有tmpfs DB；验证HostConfig.Tmpfs并拒绝volume/bind，精确ID清理。
- 根NodeViewDesc不直接有view，勿猜d.pmViewDesc.view。真实恢复工具栏需两个不同mouse move。图片attached+naturalWidth，按blockId定位。
