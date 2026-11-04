# NetPress 接续记录

## 用户约束与工作方式

- 分支 week4-editor，仓库 G:/Development/Project/NetPress。持续自动推进仓库内剩余事项，不设定时，不等待用户提醒；goal 保持 active。暂缓 npm 对外发布。
- 集中发现相关差异再统一修复；冻结后完整门禁和真实宿主验收，小修只复跑受影响检查。每批更新计划、提交、整理本摘要后继续。没有主动压缩工具，不宣称已手动压缩。
- WordPress 页面、内部按钮、文案和交互实际对照。两项用户明确例外：手机图片链接保留可用宽度（390px 下 popup374/URL280）；删除覆盖层模板后返回原文章并保留引用，不复制 WP7.1.4 错误页。
- 先读 agent.md。主会话负责核心；独立只读 Terra，独立叶子 Sol high，显式模型和 fork_turns=none，施工最多返修两轮。不要新增碎片测试。
- 保留用户修改 docs/plan/33-collaboration.html、未跟踪 AGENTS.md/CLAUDE.md。外部 git 使用每命令代理 http://127.0.0.1:10886，无推送。
- 批量 artifacts 删除曾被自动审批拒绝，已告知用户，不重试绕过。只清理本批明确自有 QA 进程/容器。共享 wp-reference-wordpress-1/db-1 不动。
- 活跃浏览器期间不得重构建 served JS/CSS/Host/CLI。截图 caret:initial，默认隐藏光标会改 contenteditable。

## 上批：导航覆盖层生命周期（249f8051）

覆盖层批次已提交249f8051；用户文件仍未纳入提交。当前推进引用列表Enter诊断。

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

当前诊断临时改动：create.ts将view赋给dom.__npProbeView，仅供真实事件取证，必须撤除后重新构建再提交。Sol quote_enter_probe_fixture仅准备artifacts/admin-wp-remaining/quote-enter-diagnostic隔离脚本，不运行服务。现有失败无专属trace，artifacts/quote-allowed截图被后续定向运行覆盖，不能当作失败截图。

诊断hook已在运行前撤除：QuoteCitationView的desc.spec.view可直接只读取到实际EditorView；产物重新构建后冻结到quote-enter-diagnostic-freeze-002.json，旧freeze仅临时编译证据不可使用。

### 引用列表诊断追加

- 产品临时hook完全撤除，create.ts无diff；JS/CSS重新构建后与overlay freeze003完全相同，权威quote-enter-diagnostic-freeze-002.json。所有产品资源冻结，不在QA期间构建。
- Sol quote_enter_probe_fixture完成 artifacts/admin-wp-remaining/quote-enter-diagnostic 三文件。root修登录后无script[data-np-ctx]改csrf API，以及导航前等待资源body哈希读取。baseline001/002为脚本失败，未进入受测动作；003连续40轮全过、11hash不变、浏览器cleanup成功，9282退出0。每轮原始状态约1.2MB，仅诊断不算产品验收。
- 原有EditorInteractionTests.cs在CheckAllowedBlocksAsync末尾有**临时**诊断：从artifact client.cjs提取installProbe函数，page.evaluate安装，同一个原DOM断言顺便保存before快照；finally将events.json写唯一Guid目录artifacts/quote-enter-e2e，失败保存caret:initial截图。不得把这份artifact依赖直接提交；后续撤除或整理为自足失败诊断。
- dotnet build E2E Release --no-dependencies通过。原综合场景诊断001通过1/1，1m07s，54343退出0；事件证据3a948130426240c78d0302e239a892a6，DOM与PM都在列表末尾(anchor63)，Enter plugin$3成功，filter均true。
- 当前运行session65256：原综合场景诊断002至006（最多五次独立运行，遇失败即停），每次单独日志quote-enter-e2e-diagnostic-NNN.log/唯一事件目录。不要把重复通过当作根因定位，不能放宽断言或添加固定等待。
- 新Terra quote_selection_static_audit只读审QuoteInlineEditor父级刷新副作用；旧quote_enter_evidence已完成，本次无失败专属截图/trace，固定截图已被后续覆盖。

## 用户最新转向（优先于上文旧下一批）

用户要求：一次性发现块编辑器所有问题，集中记文档，再逐一修复，最后统一测试，避免反复加载上下文/耗时。已响应并暂停单点quote试修。不要继续65256后的light实验。

- 65256已退出0：原综合诊断002–006全通过，加001共6次。baseline003简化40次也过，均不代表根因修复。
- tests/EditorInteractionTests.cs临时探针依赖已完整恢复到HEAD（git diff无内容），Release测试程序集--no-dependencies恢复构建成功；create.ts也无diff。所有QA都已结束。probe-light.js仅准备未运行。
- 新 docs/plan/45-editor-issue-audit.html：44个实际server核心区块逐行覆盖，S01–07外壳共享面，E001偶发Enter未定/E002inserter预算/E003失败证据覆盖，2用户例外与外部条件。当前仅范围与历史问题汇总，真实全量巡检尚未完成。docs/assets/site.js已加45导航，30/43加入口，32有editor-full-audit记录；链接锚点核查与nodecheck过。
- 实际server44；client镜像31不是完整数。PatternContent.RefBlock=core/pattern-ref（不是core/block）。core/audio/file未登记，计划只有媒体库和媒体tab提及，不凭此断言明确承诺缺陷。
- 三Terra inventory已完成；初报混入旧待办，root要求核正：custom-binding-write已完成插件来源文字写回，image-input-boundary/image-saved-history已完成非px和历史；不得当未修。已有证据复用不全量重跑。
- Sol high editor_full_audit_fixture正在准备 artifacts/admin-wp-remaining/editor-full-audit 下NP/WP独立脚本，只写artifacts不运行。任务：私有隔离站点一次启动，实际注册和外壳入口清单；可先可靠完成注册+初始页面，其他缺项明确。主会话审阅运行，不改产品。必须使用WP私有tmpfs/只读共享代码/精准清理；NP freeze003（与quote-diagnostic-freeze002相同）和Events307。待收到脚本后进入广度巡检，集中写45台账，清单未冻结前不修复产品。
