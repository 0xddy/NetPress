# NetPress 接续摘要

2026-11-04 20:43 CST。goal保持active，继续完整仓库内总计划；上轮bea10a37已完成，本轮保存边界修复全部验收通过，准备提交后自动继续。上一目标轮属于已提交产品修复的实际进展，本轮又完成两项修复和完整验收，无阻塞。

## 用户与仓库约束

- 集中取证若干相关问题→统一修改→冻结后完整门禁/宿主验收；返修仅失败及受影响范围。批后更新计划、提交、保存接续摘要、自动下一批，不创建定时任务。
- 手机图片链接明确保留可用宽度：390视口popup374 / URL280，不复制WP7.1.4异常118/24，不再询问。npm发布暂缓，真机/生产条件单列。
- 分支week4-editor。用户修改docs/plan/33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md不得暂存或覆盖。context-handoff由root维护。
- artifacts旧清理已授权但自动审批曾拒绝，已告知，不重试绕过。仅清理各QA脚本本次创建且ID/name/network核验一致的资源；别碰其他会话容器（曾见juicity-pr27-validation）。
- agent.md：主会话核心；探查Terra，施工Sol high，显式model、fork none。外部Git逐命令代理http://127.0.0.1:10886，不推送/发布。
- 浏览器验收期间不构建served资产；截图caret:'initial'，隐藏caret会污染contenteditable。无主动压缩工具，不宣称已主动压缩，保存此摘要后继续。

## 刚完成：保存不刷新与后续编辑

- 8组同等初始UI保存/reload/clean后真实键盘：save再width、negative归零save再width、undo新输入、redo新输入、caption、alt、双图交替、save再reset。原生undo/redo为2,2,1,2,3,3,3,2；本站修前五组非保存一致，三个保存组都是1。
- 原生image-saved-history-reference首轮7组有效，negative因脚本固定0%断言中止；image-saved-history-reference-002只补该组，实际从50%逐字-20变-20px→Tab0px→保存→5px，两步undo完整恢复。46350、85194已结束并清理私有WP/DB/net。不要因失败首轮就否定其7组有效证据。
- 本站image-saved-history-live/baseline-001：五组非保存及CLI有效；三保存case因API补children:[]的格式对账中止。新版image-saved-history-live-002只递归规范缺省children，真实PUT/REST其它全文严格对账，save-baseline-001过滤三个case全部完成并确认历史差异。8892结束1，23829结束0，旧证据保留。NP_CASE_IDS可筛选，summary/CLI数量据expectedCaseIds，不能把filtered写成full8。
- root只读复制WP源码到artifacts/admin-wp-remaining/image-saved-history-source-{editor,core-data}.js；editor.js:789xx确认成功非autosave调用__unstableMarkLastChangeAsPersistent，不猜底层classic/Yjs引擎。

产品：

- client/editor/src/app/mount.ts：正式save保留flushBlockHtml门禁，await持久化，成功且view存活才dispatch closeHistory(emptytr)；失败/自动保存不切组，不清空历史。并发编辑仍依原savedBody/dirty逻辑保留。
- ImageDimensionsControls.tsx：不再忽略badInput。单个负号导致空数值时先清轴，后续按默认px；一次性有效-20输入仍保留原单位，旧fill场景没有改语义。
- Sol image_saved_history_tests已结束，仅既有mount.test.tsx增加一个综合it（成功/失败/自动保存、完整树/PM/dirty、在途编辑、卸载后响应）；BlockPanel.test.tsx既有综合场景补badInput过渡，使用明确mock而不假称jsdom可产生真实负号中间值。64/64、typecheck通过。root审过diff。
- POT重提4101条，仅源码坐标变化。没有SDK/API/数据库改动。

验收全过：

- 完整前端119文件903/903，78443结束0；workspace类型/sampleblocks、ESLint、Stylelint、client build通过。
- Debug/Release各719通过57专项门控跳过；12174结束0，Release全方案0警告。format13302结束0，有既有workspace加载警告。
- 完整Chromium53/53、6m50s，92580结束0。日志artifacts/image-saved-history-e2e.log；全套门禁日志前缀image-saved-history-。
- 最终宿主image-saved-history-live-003/fixed-001：8内容24阶段199状态，complete/allCasesFinished/browserClosed=true、errors0、exportPhase passed、8条CLI全等、10hash unchanged，79496结束0。root比较每次undo/redo的所有图片width/height/aspectRatio/scale/alt/caption全等原生（artifacts/image-saved-history-compare.cjs及final-comparison.json）。已目检negative-save-input-final.png。
- 权威冻结artifacts/image-saved-history-freeze.json：JS CD54089455C149C80A820397395EDF5A75FA0B07FD2A875B0D168F37B71E82A2；CSS CECBBF51A5C73CDC49E5D217580B052CD7DD59FB96BA0C550BD340D12DD607C6；Host C8E97BDE129EB73AFBB1CC7BFA2911ABA90AC747C2600B297DBBE22385826A0B；CLI 748E56EEC56D285168AA5A640B18A9D1645FC03A0DD7B805E038A163331216FF。
- Events307仍artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg，SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。
- 30/32/43已更新，32锚点image-saved-history。32旧模板“两设计依赖待补”改为指向已完成site-identity-blocks/spacer-overlay/site-logo-overlay；旧冷启动3.955说明是历史轮次，本节后续2.794秒已达标。

## 下一批入口：导航覆盖层模板生命周期

- Terra remaining_plan_audit已结束；首报误把旧日志当当前缺口，root核对后要求返修，已撤回模板两设计、冷启动、十万查询旧待办。当前真缺证：32 #navigation-overlay-template段落，永久删除当前模板后WordPress返回位置尚未实点；本站回原文章。
- 结合相邻流程集中核对：删除取消/确认、返回位置与焦点、原文章模板引用和重开/访客fallback、独立模板保存后的继续编辑与undo/redo。先真实参考站取证，不预设产品要改。
- 源码入口client/editor/src/app/navigation-overlays.ts:110-151：独立manager.save更新record/savedBody，没有closeHistory；remove保留原文章引用，active=null，微任务销毁canvas。TemplatePartTab.tsx:19-65承载rename/duplicate/delete对话框。模板app复用root服务但独立store，不能简单假设新mount.save覆盖该路径。
- 可复用只读旧证据artifacts/admin-wp-remaining/binding-navigation-reference/（overlay-create.cjs、controls.cjs、close-controls.cjs、template-shell-probe.json等）和navigation-template-live/{client.cjs,native.cjs,run.ps1,evidence.json}，新建独立目录，不改旧文件/不运行共享站写操作。下一批尚未派发。
- 仍未达标的仓库指标：hook默认统计191.79ns/50ns（五对timestamp约164ns）；inserter正常动画首次命中p95 214.5ms/100ms，WP190.7ms，临时短路径82.5ms但动效相差277px。不要盲重复旧基准或削减诊断/改变用户要求UI迎合数字。SQLite/PG目录overfetch05ab2f5已完成。引用列表Enter曾偶发根因未确认，最近全53通过不等于已定位修复。
- goal不完成不暂停，npm/真机/生产条件保持单列。

## 工具经验

- pnpm根client；MTP dotnet test --solution；定向--project ... -- --filter-method '*中文方法*'。
- Windows rg不展开路径glob，先rg --files或rg目录-g模式。大JSON只提小字段，不输出嵌套state；长HTML按anchor定点截取。
- dirtySibling：真实点击段落，等p.npe-selected和DOM选区，End/type!/Backspace恢复。根NodeViewDesc没有view，不取d.pmViewDesc.view。
- 零图等attached+naturalWidth，用列表blockId选择；toggle后等rowvisible，关闭后panelhidden；多图不能假设唯一img。
- WP --tmpfs可能只在HostConfig.Tmpfs，Mounts会为空；同时拒绝该目录volume/bind。原生fixture共享WP卷只读，所有测试写操作只在私有tmpfs DB。
