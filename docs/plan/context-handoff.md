# NetPress 接续记录

## 最高优先约束

- 持续完成总计划仓库内剩余项，自动下一项，不提醒/定时；npm对外发布暂缓。**仍是整个块编辑器发现阶段**：完成全范围发现/记录，再冻结问题清单、逐项修产品，最后统一门禁。不能发现几项即提前修产品；只修采集设施，已有适用证据直接复用，避免重复完整保存链/全量测试。
- 台账 docs/plan/45-editor-issue-audit.html：44核心、42原生候选、S01–S07。日志32-progress.html。产品基线249f8051；branch week4-editor，最新提交以git log为准（本批提交前fb56a30f）。本批只有三份计划文档待提交；**产品/client/src/tests无改动**。保留用户33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md，不push。外部Git每命令代理http://127.0.0.1:10886。
- agent.md：root架构/核心；Terra只读gpt-6.1-terra，Sol叶子gpt-6.1-sol/high，fork none显式model；同任务最多两轮返修后root接手。SDK/TimeProvider/DTOset/中文/Release零警告。不要宣称root已切Astra。当前agents全completed，按list_agents重核。
- 用户例外：手机图片链接保留可用宽度；删当前导航覆盖层返回原文章并保留引用，不复刻WP错误页。
- 没有主动压缩工具，不声称手动压缩；本文件是接续摘要。旧artifacts批量删除auto-review曾拒绝且已告用户，不绕过重试。共享wp-reference-wordpress-1/DB不动；私有QA精确归属清理。

## 当前终态与下一入口

- **没有活跃QA**。NP038 session19541、WP049 session9944及之前NP03766525/WP0487610、NP03645880/WP04715565、NP03587917/WP0468729、NP03466028/WP04468854/WP04532528均terminal exit0，不再poll。下一未用 **NP039/WP050**，用前核目录不存在。所有已执行轮次source snapshots留实际源码，frozen-after/source-hashes稳定；WPcleanup true。
- 本批NP036/037/038为79/58/8states，0作者errors、54冻结文件；WP047/048/049为57/49/16states，0作者errors、52/53/52冻结文件。parent complete只代表采集结束，**不代表产品验收或所有模块complete**；部分raw pending已严格离线恢复，不能覆盖raw。
- 下一发现仅补具体剩余：**H001原生图库历史粒度、S07代表焦点返回/Escape/Tab/390px遮挡、明确角色权限/样板引用边界**。先核45每行具体残项，清掉笼统“全部组合”。缺专用入口后的内部流程列修复验收前置，不能无限点击不存在按钮。真机/软键盘单列外部条件。
- S07建议代表入口：插入器、链接浮层、媒体modal、偏好、区块侧栏在桌面/390px的焦点返回和Escape/Tab；按实际源码/旧证据去重后定有限动作，别扩成44×所有组合。B44编辑原文/缺引用与权限需先核E008覆盖/源码，不先造新功能。

## 当前问题清单（尚未产品修复/全量冻结）

- E001受限quote Enter偶发；E002插入器p95；E003正式E2E固定截图名覆盖；E004偏好；E005六原生专用能力；E006快捷键说明/能力；E007旧作者迁移；E008同步样板；E009内部JSON；E010空overlay；E011裁剪UI；E012table footer/fixed/stripes；E013HTML；E014columns/mobile；E015buttons方向换行；E016ungroup；E017button阴影；E018尾Enter；E019另27原生专用插入/配置入口；E020访客密码空值必填；E021共享导航父属性一次undo；E022导航布局/展开箭头/转换；E023未知块子内容前台；E024pre/verse导入BR/格式；E025模板布局4入口；E026特色图7入口；E027插件局部错误提示；**E028列表一次Backspace无合并；E029Group背景图片入口；E030视频选第二媒体确认后仍旧媒体**。
- H001：WP013gallery link-to-media一次undo仍media、NP008恢复；仅原生粒度待核，不先判NPbug。后续只补两个撤销/重做及完整中间树/保存，不重复图库其它成功操作。
- H002已转E024。NP035视频第一次没有确认前选中证据，只待核；不能混称E030复现两次。036已足够，不再重放视频。

## 本批新增可复用证据（base artifacts/admin-wp-remaining/editor-full-audit）

- runtime-compatibility-evidence-review-030-039.json：NP030/WP039未知块邻接输入/保存/GET/reload保留unknown attrs/children，两匿名NP不显示已知子内容、WP显示→E023，非数据删除。有效插件编辑module404→preview→保存/reload恢复、event-card预览500/abort→真重试与邻接保存已成；event-card无editor模块，不编造请求。
- native-transfer-input-039.wxr.xml与source review：WP7.1.4 createBlock→serialize→parseValid→相同serialize四合法输入（非UI格式点击）。NP031真实导入一次、映射现有作者无附件；三pre/verse吞BR，两rich丢strong/em，code-rich对照LF/strong正常；只读开编辑器body不变→E024/P1。native-transfer-import-evidence-review-031.json归15阶段报告为1问题，不再导入。
- post-block-controls-evidence-review-030-043.json：23代表动作逐项闭合。NP030/031六项actual；WP039/040/041/043共22actual（含一次undo/redo/undo）；1 use-first-image原生无UI。NP模板grid/list/columns/wide四缺→E025，特色图window/rel/aspect/width/height/scale/overlay七缺→E026，旧作者额外五项归E007不重复。WPwide要求父query constrained；scale要求比例或双尺寸，前置错误非产品bug。默认post-blocks拒绝无PLAN重跑。
- plugin-callback-evidence-review-032-033.json：NP032有效ESM edit marker实际发生，邻接真实PUT/GET/原模块200恢复已离线核；raw pending由隐藏tag/保存URL漏query导致，不改raw。NP033 inspector/toolbar全8步observed。三面无localErrorNotices；native-callback-boundary-evidence-review-043.json：私有MU三面真实marker/valid/各1局部崩溃提示→E027。WP043保存谓词仅/wp-json导致超时，无GET，不能声称原生存储成功/丢失；局部警告已成不重跑。
- language-evidence-review-034-045.json：NP034/WP045真实常规表单英文→回编辑器→恢复中文；设置回读、htmlLang/译表/控件与文章存储保持。NP Common.Save=Save。WP044英文value误用en_US，真实选项value=''，045补成；不再跑语言。
- text-key-evidence-review-035-046.json：NP split / WP split+merge真实动作、saveGET、一次undo/redo/undo、reload已成；NP仅list-item首个派生paragraph内部ID重建，保留作者list/listitem IDs，其余attrs相同；WP仅块顶层clientId/originalContent缓存。NP merge前置focused/collapsed/offset0/PM anchor=head13但Backspace仍A/B/C，WP同样变AB/C→E028/P2，真实EditorState.selection没直接取得，不宣称根因。
- media-background-evidence-review-035-046.json：NP035 image/cover裁剪旋转/正方形新副本、原实体/字节不变、历史/saveGETreload全成。WP046 Group真选图/cover-contain-tile/fixed/no-repeat/save/publish/GET/reopen/匿名成，唯一CSSOM差异50%0→50%0px严格规范恢复；不重跑整背景。
- residual-evidence-review-036-047.json：NP036 empty-exit/Markdown全链；WP047 image/cover/video complete（含新媒体选择、原字节、历史、保存与匿名真实播放暂停）；WP背景focal-only/global入口/实际4px前置/审查取消成。NP036视频确认前唯一第二ID5/count1/true确认，5秒只读仍原ID4/firstURL→E030/P2；后续第二媒体保存访客列修复验收前置，不API强换。源VideoView.pick/setAttrs守卫仅待查非根因。NP Group选图入口真无、TypographyPanel硬限quote→E029。
- binding-schedule-key-evidence-review-037-048.json：NP037图片内部设置页→属性菜单single-hide-reset/all-reset真操作，只解绑目标项/当前image，fields/fallback/其它块保持，历史/saveGETreload成。旧readonly/403/500不重跑。WP048 empty-exit真实FEFF占位已适配，Enter后list/paragraph/list；saveGET/history/reload只有valid paragraph validationIssues缺省vs[]额外元数据，root严格离线恢复，不重跑。
- 同索引WP048原生计划到时：真实browser Date+70s，18次4500ms目标抽样，首次due+7112ms同时publish/匿名正文；原生publish_future_post日志future→publish且post ID吻合、原日期/核心作者字段保留，无手动触发/假钟。NP030独立worker=true真实+70s首次due+34050ms观测；两站是抽样上界，不作精确时间/DB性能比较，不再重跑。
- duotone-evidence-review-036-049.json：NP036真custom色对/history/发布GET；037初始化复用色对补清除/history/saveGETreopen，两匿名active/clear均成，旧author class选错0目标；038只补两独立初始夹具精确PM作者ID的img加载/filter/SVG关联，全成。WP048真实custom色对/history/publishGETreopen/匿名active成，旧设施style.filter误读实际style.color；049仅published初始色对→真Unset(role option)/clear历史/saveGETreopen，author+anonymous都loaded/filter none。raw pending因Boolean('unset')误判active已离线恢复，无产品色调bug。root修active='unset'不生效；style默认拒绝无显式PLAN重复。

## 前批已成范围（不重演，45及下列索引为准）

- navigation-global-evidence-review-028-029-038.json：导航19代表动作全有结论，WP19actual历史；NP12actual+父overlay-never/always一次undo失败E021+布局/展开/转换5缺E022。原生有子项不能转/空子菜单可转均成。
- NP028 global-persistence六阶段全部actual：精确PATCH/GET/版本、两文章存储隔离、reload/第二篇/两匿名四边4px；原先quote selector错不当产品bug。不再跑NP全局。
- shared-actions-evidence-review-022-034.json：NP022/WP034四实体（标题/副标题/菜单/文章）部分保存/剩余保存/草稿保留/匿名/两篇重开成；WP末尾比较只content.rendered动态变化，其它存储/content.raw与无写请求严格一致。末尾冗余entitiesGET未执行不伪造。
- visitor-evidence-review-025-035.json：私密匿名/REST不泄露，密码空错对/解锁reload/新context重保护等。WP空密码required拦截真实气泡/无POST已离线核，不重跑。NP无required发POST后仍保护→E020/P3非泄露。
- drag-evidence-review-024-033 / shared-actions034：NP024/WP034真实拖入A/新空段/C、概览B→A前、完整树/ID/undo成。WP033 rAF/途经目标设施误差已补，不再跑。
- 八组inserter NP020–023/WP028–030已成；NP022尾Enter E018原事件/DOM→PM锚头docEnd36证据，不继续单点quote实验或加wait。原EditorState不可直接取得。WP028部分响应体超时保留网络范围。
- ordinary-clipboard-evidence-review-037.json：真实Chrome跨页菜单/Ctrl+C/V、完整树/未知子树/新ID/重开/样式范围，7源码相对734ec803无diff；只复用普通文章，历史bundle边界保留。
- media-action-tree-review-014、table-evidence-review-012/017、text-evidence-review-013、video-evidence-review-022、structure-video-evidence-review-017-023：按明确scope复用。
- query-visitor-reuse-review-025：旧target1/1/full38/38，相关分页算法/访客段相对6ba61637一致，复用前后页/keep-query/边界/显示限制/空结果，不外推嵌套多查询/省略号/全部原生组合。
- existing-block-evidence-review-020、identity-evidence-review-020：日期、page-list、logo/spacer旧完整真实probe，按各自交互/保存/访客复用。B31专用路径相对0da020a4、B43相对7d06a4ff、B42 identity4源码相对d0e32d4b无diff；通用工具栏/共享保存后改，不宣称当前视觉全验，也不因bundle变化废弃旧证据。
- extension-scope-evidence-review-034/shared-scope034：旧绑定真实编辑/readonly/undo/403/500恢复/保存重开访客；手机390×844为模拟，不是真机。旧E2E全量52/53仅quote失败+target1/1，当前DLL仅list53/0执行，不能说53/53。
- G42：6专用缺E005+27专用入口差E019+8partial源码语义审查+1alias。无专用入口不等于无基础渲染；native-partial-semantic-review-036.json与native-entry035逐行范围，不无限测试不存在入口。

## 设施与启动

- base artifacts/admin-wp-remaining/editor-full-audit（Git忽略）。先rg --files定路径，别猜目录/Windows glob，别扫site/shadow/bin。小输出：先查JSON类型/keys再选primitive；不打印整个DOM/styles/API图。Python用UTF8完整here-string、read_text encoding=utf-8(-sig)。
- 全部采集source snapshots冻结cjs/ps1/md/php，截图严格顺序await，最终wx不可覆盖，progress可更。**QA期间不能改任何受跟踪collector/runner/README/served资产，即使本轮没请求模块**；新独立未跟踪文件另论。确认terminal与source-hashes后才返修。
- NP_AUDIT_PHASE=actions；NP_AUDIT_ACTION_MODULES逗号筛；清NP_AUDIT_PATTERN_ACTIONS。post-blocks/style现在默认拒绝重复，其他模块也只显式残项。来源hash以本轮collector-sources为准，root后改不覆盖raw。
- NP启动：读取artifacts/overlay-lifecycle-freeze-003.json，调用netpress-run.ps1 -WorkName fresh -FreezeFile绝对路径 -ExpectedEditorSha256/-ExpectedEditorCssSha256/-ExpectedHostSha256/-ExpectedCliSha256取freeze对应字段 -SamplePackage绝对artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg -Frozen。不重编产品以保持freeze。scheduled另需-ScheduledWorker，但已成勿重复。
- NP实际执行effective-host-lifecycle.ps1留快照，默认JobsWorker=false，scheduled专用true；Media__UploadsDirectory显式work/site/uploads，environment.json含url/privateUploads/dataDirectory/uploadsDirectory/ownership/effectiveLifecycleSha256，034后已实证。
- WP wordpress-run.ps1 -WorkName fresh -Frozen；媒体必-PrivateUploads（128MiB私有tmpfs，核HostConfig和mountinfo）。独立tmpfsDB/network/randomloopback，代码来自共享RO挂载，精确CID/network归属清理。普通MU目录为空RO。
- WP特殊开关-PluginExceptionReference与-NativeScheduledReference互斥，均只本次work/private-mu-plugins ownfixtureRO；容器内PHP-l/hash/唯一file核。root只读docker cp保存native-cron-source-001/cron.php/wp-cron.php供源码依据。
- Cron047失败仅reference/config.php DISABLE_WP_CRON=true；048已只复制本次work/native-cron-config.php并唯一替换false，快照/容器内SHA/RO proof、manifest nativeCronEnabled=true。MU仅精确同home origin根/wp-cron.php转内部80+保query/Host；日志/tmp/netpress-native-cron-fixture.jsonl浏览器结束导出。已实测成功不重跑，不改共享config/核心/系统时钟。
- 个别控件事实：WP RichTextData浏览器内toHTML/stringify规范，保全部作者attrs和数组序；validity isValid=true且validationIssues存在须[]。WP临时块clientId/cache仅reload忽略；NP只可按已证结构剔listitem派生首段内部ID，不能删所有attrs.id。图片NP内部内容/设置tab影响绑定面板挂载；WP菜单常role option/menuitem，不能按button硬套。
- 各模块资源只有本次私有宿主能创建/发布；外部origin统一abort。父beforeunload与子模块仅一方处理，重开仅owned post可accept。预览popup关闭后bringToFront再settle。
- 本轮agent返修预算：post-blocks、text-key、style-residual、binding-reset均已两轮耗尽，root接手，不第三次派回。media-commit运行返修1已成（root早期canonical审阅不算运行轮），但其已成/产品差异无需再跑。scheduled初交已结束。

## 其它总计划约束

- Hook5filter191.79ns/50与inserterp95214.5/100（WP190.7）未达，不能删指标/放宽目标。SQLite/PG overfetch05ab2f5、冷启动2.794s、五模板等旧完成项按总计划复用；不将Cron采样速度混为DB效率结论。
- 本批只发现并记录到E030，无产品修复，无正式测试/完整门禁。下轮先完成上述剩余有限发现并逐行核45，再冻结整模块清单。
