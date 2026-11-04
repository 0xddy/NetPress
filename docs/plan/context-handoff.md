# NetPress 接续摘要

更新时间：2026-11-04 20:15 CST。当前目标保持 active，连续完成总计划中仓库内工作，不等用户逐批提醒，不创建定时任务。当前宽高连续操作批次全部门禁通过，准备提交后继续下一批。

## 约束

- 先集中取证若干相关问题，统一修改，冻结后完整门禁与集中宿主验收；返修只重跑失败/受影响范围。批后更新计划、提交、整理摘要，再自动继续。
- 用户已明确：手机图片链接保留可用宽度，390px 视口 popup374 / URL280；不复制 WP7.1.4 的118/24异常，不再询问。
- 分支 week4-editor。用户修改 docs/plan/33-collaboration.html、未跟踪 AGENTS.md / CLAUDE.md 不暂存不覆盖。HEAD f5418dd9，前一批 d97304f9。
- npm 外部发布暂缓。真机软键盘、生产/跨机器条件单列。已授权 artifacts 清理曾被自动审批拒绝，已告知；不重试绕过。
- agent.md 约束：主会话核心；独立探查 Terra、施工 Sol high，显式 model、fork none。外部 Git 逐命令代理 http://127.0.0.1:10886，不推送。
- 宿主/浏览器验收期间不构建 served 资产；截图 caret:'initial'，默认隐藏光标会污染 contenteditable。没有主动压缩工具，不宣称已主动压缩。

## 本批：宽高连续操作的撤销与重做

原生 image-history-reference-002/proof.json 八组均 UI 保存/REST/reload/clean 后再测。0px→8→reset width短/750；20PX+auto→height120→750→widthArrowUp；50%→-20→blur短/750；20em→1.25→reset-all；240/150→180→真实聚焦兄弟段落→列表重选→reset width；仅reset width对照。undo/redo次数1,1,1,1,1,2,1,1；完整原生attrs、REST/reload全等，errors0。计时段仅只读内存采证，无截图/固定650ms等待，实际performance.now间隔保留。独立临时WP/DB/net已清理（38029退出0）。

本站修前 image-history-live-002/baseline-001：8条/CLI都过，但undo次数2,2,2,1,2,2,2,1。基线comparison见 artifacts/image-history-baseline-comparison.json。

核心已由root修改、typecheck通过：

- canvas/image-dimensions.ts 增加 PluginKey 状态和 prepareImageDimensionHistory，只对恰好width,height,aspectRatio,scale四键且separate=false的补丁标记；同图+绑定身份用公开tr.setTime延续本组，其余编辑前closeHistory。普通文字仍500ms。undo/redo/其他docChanged清除身份，纯选择不清。
- canvas/create.ts 接入plugin，正常事务及BEFORE_BODY_HISTORY字段事务在apply前prepare，保留原子拒绝流程。
- ImageDimensionsControls 去掉宽高单项重置的强制独立边界；全部重置、其他属性及resize既有显式边界不变。
- dimensions.test.ts 扩展一个综合场景：完整树/未知属性、caption/link、不同图片、alt、正文、字段、closeHistory、undo后新编辑、redo后新编辑、setTree、普通文字500ms。
- Sol image_history_tests 已结束，仅BlockPanel.test.tsx：一个八组综合场景，setup可选包装真实生产dispatch并保留notify；修旧单项重置独立预期。47/47过。总计新增两个综合it，无新测试文件。
- Terra image_history_review 已结束，无确认问题；未标记追加docChanged会保守断开尺寸组，但无已证实触发场景。不为猜测扩改。
- POT仅重提源码行号，4101原文不变。

验证现状：

- 核心3文件45/45，BlockPanel47/47；完整前端119文件902/902，session72757退出0。
- workspace类型/sampleblocks、ESLint、Stylelint、client build通过，日志 artifacts/image-history-*.log。
- Debug/Release完整各719通过57门控跳过，Release build零警告；93961退出0。全方案format85295退出0，有既有工作区加载警告。
- 修后宿主 image-history-live-002/fixed-001：8内容24阶段139状态，complete/allCasesFinished/browserClosed true、errors0、CLI八条全等exportPhase passed、10hash unchanged；56896退出0。root额外比较原生/本站各步数及最终width/height完全相同，image-history-final-comparison.json。已目检uppercase-height-step-750-final.png。
- 完整Chromium 53/53 通过，7m19s：session5745已退出0，artifacts/image-history-e2e.log；命令 NETPRESS_E2E=1 dotnet test --project tests/NetPress.E2E.Tests/NetPress.E2E.Tests.csproj -c Release --no-build。最终冻结资产已验收，不重跑已过门禁。
- 最终冻结 artifacts/image-history-freeze.json：JS EB88AFCCF34A072C250703810252E37186DAE6DC5CFFC8A11D05FBCD9EB968AA；CSS CECBBF51A5C73CDC49E5D217580B052CD7DD59FB96BA0C550BD340D12DD607C6；Host472102564C5305DD6E58C95E88AB4A8F833105A507C8D7BE2160A13C9FA3A6A0；CLI4EE5CDF6205B46C2B9CA149BF4983DBFB1B779692A497FDDE53D5BE55EDBF585。
- Events307包仍 artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg，SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。
- QA首轮失败保留：reference初版把tmpfs只查Mounts，实际HostConfig.Tmpfs；live初版错误读取d.pmViewDesc.view导致dirtySibling超时。第二版修复真实DOM selection+p.npe-selected守卫，明确PM Selection对象不可取得；补width reset有显式height时为auto的断言。没有放宽正文/历史检查。
- 原生源码材料 image-history-source-001.txt：withPersistentBlockChange同clientIds+同属性键集决定持久化。不能声称实际激活classic或Yjs：公开getUndoManager未取得，仅hasSyncConfig=true。

## 收尾与下一入口

1. 完整Chromium及所有门禁已通过；30/32/43已写本批证据，32 #image-history 已更新53/53最终结果。
2. 检查diff，明确只暂存本批5个TS/TSX文件、POT、30/32/43和本摘要，不碰33/AGENTS/CLAUDE。提交中文信息，更新本摘要提交号。
3. 下一批集中核对“保存但不刷新”与撤销/重做后的再次输入：图片宽高/负数blur/单项reset、图片说明或其他属性编辑、另一图片输入的真实UI边界。当前8组覆盖初始保存重开，不足以推断保存不刷新时的行为。先两站同起点取证，不预设要改产品；尚未派发该批。
4. 其他剩余：hook默认统计191.79ns/50ns（五对时钟本身约164ns）；inserter首项p95 214.5ms/100ms，WP190.7ms，短路径82.5ms但偏离动效277px。旧证据齐全，不盲测或破坏UI/诊断迎合数字。SQLite/PG目录overfetch已05ab2f5完成；引用列表Enter曾偶发失败根因未确认。

## 工具经验

- pnpm根client；MTP用dotnet test --solution，定向--project ... -- --filter-method '*中文方法*'。
- Windows rg不展开路径glob：先rg --files或rg具体目录 -g模式。大JSON/长HTML行只提需要字段，不全量回传。
- dirtySibling：真实点p，等p.npe-selected+DOM selection，End/type!/Backspace恢复；根NodeViewDesc没有view属性，不假造PM Selection。
- 0尺寸图等attached+naturalWidth，通过真实列表选择，toggle后等row visible、关闭后panel hidden。快照caret initial。
- 原生Docker共享WP卷只读+私有tmpfsDB；ID/name/net逐项核验，只清本次拥有资源。不要删合法Testcontainers。
