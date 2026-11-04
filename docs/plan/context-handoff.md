# NetPress 接续记录

## 目标与约束

- 持续完成总计划仓库内工作，自动下一项，不定时不等催促；npm对外发布暂缓。当前整个块编辑器集中发现：44核心、S01–S07、42原生候选。先全范围发现/记录并冻结问题清单，再修产品，最后统一验收。不得回到quote单点实验、提前改产品/正式测试或反复跑全量门禁；只修采集设施，旧证据适用就复用。
- 台账docs/plan/45-editor-issue-audit.html，日志32-progress.html。branch week4-editor，产品最后249f8051；最近已提交2309fc01；本轮E023/E024与NP030–033/WP039–043集中发现更新待提交；提交后以git log为准。产品/tests无修改。保留用户33-collaboration.html和未跟踪AGENTS.md/CLAUDE.md，不push。外部Git每命令代理http://127.0.0.1:10886。
- agent.md root架构/核心；Terra只读gpt-6.1-terra、Sol叶子gpt-6.1-sol/high，fork none显式model。最多两轮返修后root接手。SDK/TimeProvider/DTOset/中文/零警告。不能宣称root已换Astra。
- 用户明确例外：手机图片链接保留可用宽度；删当前导航覆盖层返回原文章并保留引用，不复刻WP错误页。
- 无主动压缩工具，保存本摘要，不宣称手动压缩。曾artifacts批量删除auto-review拒绝，已告用户，不绕过重试；只精确本次QA自有资源清理。共享wp-reference-wordpress-1和DB不动。

## 当前运行与下一入口

- **当前无活跃QA**：WP043 session79230 terminal exit0，runner-result/cleanup true、source-hashes全稳定，PHP-l/hash/只读私有MU证据齐。NP033旧handle已unknown，但result/assertions/frozen-after终态齐，不再poll。下一未用NP034/WP044，启动前核不存在。可修改采集设施。
- **文章子块23动作发现闭合**：NP030/031共6实际操作历史成立；原生039/040/041/043共22实际成立，1use-first-image原生无作者UI。NP模板布局4→E025、特色图7→E026、作者额外5→已有E007，不重复登记。post-block-controls-evidence-review-030-043.json逐步assert；默认两站均拒绝无显式PLAN重复发现。
- **有效插件三面发现闭合**：NP032edit离线核、033inspector/toolbar全8步observed，邻接输入/保存GET/原模块恢复/重开成立，无局部错误提示。原生043三面marker/valid/一个局部警告真实成立，人工核图→E027/P2（不称整个编辑器崩溃/数据丢失）。原生保存谓词仅/wp-json而可能rest_route，等待15s超时，没监听通用网络、没继续GET，不声称保存成功/失败；不重放三面警告。native-callback-boundary-evidence-review-043.json明确边界。
- **活跃叶子**：media_commit_residuals Sol只新增media-commit-actions.cjs/README，B09/10裁剪提交副本、B12替换提交及匿名真播放；text_key_residuals Sol只新增text-key-actions.cjs/README，B04split/merge/empty exit、B07Markdown。均不接线/启动QA/产品；root验静态后接线独立跑，精确响应须兼容WP rest_route。Terra audit_scope_residuals只读S04/S05剩余按钮/原生Apply globally前置。旧agent不在live tree，用当前list_agents为准。
- B31/B43专用路径相对0da020a4/7d06a4ff无diff（DateSettings/post-date/QueryBlocks；PageListPanel/canvasviews/PageListBlock），B42identity4源码相对d0e32d4b无diff；可复用旧真实专用操作，通用segments/toolbar/共享保存有后改，不把旧bundle不同当全证据无效，也不宣称当前视觉全同。Terra已核；待补45具体行。
- 全编辑器剩余有限入口需继续核S04背景/双色/绑定重置权限/原生全局入口、S06语言、S01WP实际Cron、S07具体键盘焦点窄屏和H001gallery原生历史粒度。原生缺专用入口的内部流程列修复验收前置，不无限点击不存在按钮。
- **导航19代表动作发现已闭合，不重跑**：WP036–038全19实际操作/undo/redo/undo；NP028/029共12成功，父overlay-never/always各一次undo未恢复E021，父布局/展开箭头4控件+空子菜单转换1控件缺口E022。navigation-global-evidence-review-028-029-038.json枚举全部19结论，非全部手机/权限/保存组合验收。原生有子项不能转换、空子菜单转换已分别实测。
- Nav原代理返修两轮已尽，root已接手。最终设施已修NP先开设置/区块tab、SDK ToggleControl包裹label而非label[for]；WP方向在样式tab、append无inner-blocks祖先、空submenu独立夹具。NP029两个new-window已成；当前两站默认均拒绝重复发现，统一修复验收再显式PLAN。父history失败是真实保留，不追加undo掩盖。
- **全局样式NP028六阶段全部observed，不重跑global-persistence**：精确PATCH/GET/版本、两文章存储/作者树隔离、重载/第二篇/两匿名页面实际4边4px。NP027 data-block selector0是设施错误，实际quote为blockquote.np-block-quote，返修1已成（源码默认solid，未补造作者样式）。原生文章全局入口、全部类型/绑定/权限仍按各自边界。
- visitor025/035、drag024/034、mixed022/034和八组inserter020–023/028–030均有明确复用索引，不重复。visitor返修1/global返修1/drag返修1均完成；mixed/inserter已耗尽两轮root维护。所有代理当前completed。
- **下一集中发现入口**：先将45剩余笼统“其余组合”收敛为具体未覆盖控件/前置条件。优先B29/33/34文章模板/特色图/旧作者迁移、S06未知块/旧内容/插件异常/语言；B31/42/43日期/Logo/页面列表有完整旧probe须先核兼容不重跑。S04绑定/重置权限按旧真实场景核。G27入口差异E019与8partial语义已有证据，不把无专用入口扩大为全无基础能力；缺功能时内部流程不可测应列修复验收前置而非无限重跑缺入口。
- S01本站实际到时NP030已成：独立worker=true宿主、真实钟表+70秒、每≤5秒观察，due+34050ms首次published及匿名正文；原publishedAt保留，无手动jobrun/publish。不要重跑本站。WP实际Cron仍待核，私有random端口回连可能需专门配置，不伪造时间/手动发布。


## 2026-11-05 本轮补充证据（优先于下方历史状态）

- NP030/WP039：58/63states、作者0errors、41/33冻结稳定；WP清理true。runtime-compatibility-evidence-review-030-039.json。未知块邻接输入/删除/保存/GET/reload保留未知attrs/children；两匿名NP子内容不显示、WP显示→E023/P2（非存储丢失）。模块404/preview500/abort真实恢复已成，不重跑。
- 原生039工厂createBlock→serialize→parseValid→相同serialize四样本，无UI格式操作。native-transfer-input-039.wxr.xml与source索引。NP031真实导入一次、mapped existing user无附件；三pre/verseBR吞换行、rich两份丢strong/em，code-rich正常，编辑器只读前后body不变→E024/P1，native-transfer-import-evidence-review-031.json。不要再导入。
- NP031/WP040：28/134states，0errors、43/35冻结稳；NP4残项全成，WP18中16成。WP041scale条件width/height后成功；wide041误精确name、042误嵌套menu是设施问题。
- NP032有效ESM的edit抛错真实发生，邻接输入/实际PUT200/GET和原模块200reload恢复已离线核。raw pending由隐藏tag和URL没允许revisionCount导致，未覆盖原raw。NP033只inspector/toolbar，两者全部8steps observed、callback marker真实发生、保存/GET/recovery/reopen已成。plugin-callback-evidence-review-032-033.json三面独立assert索引；三面localErrorNotices均空，原生043局部警告参照已成→E027。不要再次跑NP三面。
- NP frozen hostLifecycle有效脚本快照；计划模块单独-ScheduledWorker，默认workerfalse不变。当前无产品/client/src/tests改动；只允许发现采集设施修复，清单未全冻结，不跑全门禁。

## 早期已核（2026-11-05，历史边界仍保留）

- NP024：9状态0页面错误27冻结hash稳定，source snapshots20份逐项核hash。实际拖入A/新空段/C、概览B/A/C及完整树/原ID/undo均成立；初始误报是type漏core_paragraph，drag-evidence-review-024-033.json离线严核，**不重跑NP**。
- WP033：12状态0错误20hash稳定，source snapshots19份。拖入误成row(empty,C)，概览未移动；不是立即判产品差异。原生dragover有200/50ms throttle，BlockDraggable rAF才登记ID；设施修成真实isTrusted dragstart/源码激活/最终插入或list提示门控后drop，超时Escape取消并保留preCancel，无sleep/dispatch/force。
- **WP034：15状态0错误20hash稳定，cleanup complete=true**；两拖动group complete=true，全树/ID/validity/undo及真实事件/最终目标提示已成。source snapshot保留真实执行版本。shared-actions-evidence-review-022-034.json统一索引。
- NP022 mixed四实体（站点标题/副标题/菜单/文章）五阶段complete=true。WP034真实导航父块选择解除overlay后编辑label进入菜单dirty；四项复核、仅菜单+副标题保存/未选草稿保持、余项保存/匿名、两篇重载已成。最后same(secondPost)误报仅content.rendered动态变化；全部其他字段含content.raw严格相同，无secondPost写请求。已离线核定，无需再跑。末尾冗余entities回读在断言后未执行明确保留，余项阶段已有完整回读。不要伪造该读取。
- mixed设施root用samePersistedRecord仅对WP删精确content.rendered作存储比较，所有其余字段和精确请求保留；原始response和失败现场不覆盖。父选择nav后再子点击/真实键盘输入，不能force穿透overlay。
- 插入器NP020–023/原生028–030八代表组分轮证据齐：搜索/清空/无结果/取消、分类、全局/局部插入编辑历史、slash搜索/取消、样板、attached图片。NP0233状态26hash、WP0307状态19hash；WP028有5非目标body超时警告，网络证据不全。WP027收尾卡住精确核Node归属后只停本次树，原始owned-stop.json保留，不再poll旧handle。
- NP019/WP02629/22状态0错误24/17hash：预览新页当前标题正文、WP设备、CSS保存API重载、类名/锚点、边框分边/重置/history、WP阴影已成。NP全局review/cancel/apply仅暂存，未全局保存。
- NP018/WP02531/38状态0错误24/17hash：title/public/private/password/schedule及公开匿名200已成；本次visitor模块只补私密/密码访客；实际到时发布未验。

- **NP025／WP035访客补采**：私密匿名/REST无正文、密码空/错/对、解锁reload、全新context再保护、匿名REST及存储不变全部有证据。NPcomplete=true；WP唯一empty导航等待error是required原生校验，root和代理实际view PNG确认“请填写此字段。”气泡，required=true/无POST/URL未变/不泄露，visitor-evidence-review-025-035.json离线恢复该观测，原raw complete/status不改。NP空值required=false发POST302→GET200仍保护，E020/P3非泄露；不得重跑整访客组。
- 025/035冻结29/22hash稳定，WPcleanup true；parent states0，访客独立PNG/DOM在模块记录。旧未单独监听guest pageerror，不能从父0pageErrors称全部访客0异常。返修future已真实click监听trusted invalid/validity+noPOST，免20s不存在导航；已加每guest pageerror，但未为日志专门重跑。

- NP026/WP036导航10/72状态、31/24冻结稳定、父页错误0。WP link6完整修改/undo/redo/undo与submenu.text已成，不重跑；父6/其余submenu设施未成。NP overlay-never mobile→never后一undo仍never，root逐字段核定E021/P1，原raw/index navigation-items-evidence-review-026-036.json，不先认定设施误报。子菜单首段内部id另变性质未核，不扩充丢内容结论。

- NP027/WP03730/63状态0作者页错误33/26hash稳定、清理完整；原生parent5与submenu URL/window/rel/description4新成，叠036link6/submenu.text。navigation-global-evidence-review-027-037.json统一索引与E022源码链。NP02713侧栏0是设施未打开，不当产品缺陷；global前3步保存成功，呈现选择器误判不当CSS问题。

## 当前问题与边界

- E001受限quoteEnter偶发，E002插入器p95，E003正式E2E固定截图名覆盖，E004偏好，E005六原生专用能力，E006快捷键说明，E007旧作者，E008同步样板，E009内部JSON，E010空overlay，E011裁剪UI，E012tablefooter/fixed/stripes，E013HTML，E014columns/mobile，E015buttons方向换行，E016ungroup，E017button阴影，E018尾Enter，E019另27原生类型专用插入/配置入口，**E020访客密码空值必填交互，E021共享导航父属性一次undo未恢复，E022父导航布局/子菜单展开箭头及转换控件缺口，E023未知块子内容前台不显示，E024导入pre/verse吞BR和行内格式，E025模板布局入口，E026特色图七控件，E027插件局部错误提示**。均未产品修复，全量清单未冻结。
- E018：NP022真实正文聚焦/折叠DOM/DOM→文档mapping anchor=head=documentEnd36后Enter仍拆出-BODY；actual EditorState.selection未直接取得，根因及E001关系未定。enter-position-evidence-review-022.json留完整链。不继续实验/加wait。NP_AUDIT_SLASH_SCAFFOLD=enter保留原序列供之后集中修复验收；默认api-empty仅解耦slash初始夹具。
- E019仅当前内置目录+全部登记变体+固定样板范围，非27功能全缺。native-entry-evidence-review-035.json：NP002与NP02444核心name/title/parent/supports/variations全同，catalog等源码未变；27行明确专用入口差异。6个E005不重复；1别名8部分组合另列。前台评论/搜索/术语/阅读时长已有基础能力，不与可操作区块等价。native-capability-equivalence-review-035.json只有源码搜索索引，逐行人工审查未完成，**不能当最终能力等价结论**。
- H001原生gallery链接一次undo仍linkTo=media待核，不当NPbug。H002已由NP031真实WXR导入核定E024/P1：三份原生合法pre/verse的BR换行吞失，两富文本还丢strong/em；code-rich控制保留LF/strong。不是只静态风险：root已读8partial原生metadata和相关save/edit及本地definition/renderer/converter，写native-partial-semantic-review-036.json；不要使用未完成Terra任务作验收。categories/terms-query的文章过滤非术语查询、read-more必须带摘要等边界已补G行。现有多步history只核真实整树，不强造中间状态。
- S03/S04 shared-scope-evidence-review-034.json：尺寸/排版/颜色/间距/剪贴板历史log独特标记+结束段，支持历史成功；锁无独特标记，interaction综合失败。专用实现734ec803后无直接diff，共用保存/nav/css变化限制复用。root核249f保存/快捷键新分支只对overlayRoot，非覆盖层主路径保留；仍不能用时间证明历史产物版本。
- S05/S06/S07 extension-scope-evidence-review-034.json：绑定真实UI/只读/undo/403/500恢复/保存访客；390px仅可见性。补证首键两延迟通过、asset过滤误报离线核，未重放；源码差异与产物边界保留。Events/手机/语言旧测试存在不等于当前全过。
- root只执行当前DLL --list-tests，53发现/0执行，原文e2e-discovery-manifest-035.txt；完整旧E2E仍52/53唯一quote失败+target1/1，后续bundle重建，不称53/53。

## 可复用索引/剩余入口

- ordinary-clipboard-evidence-review-037.json：root核真实Chrome权限/菜单与Ctrl+C/V，7个相关源码相对734ec803全同；普通文章完整树/未知子树/新ID/重开/样式范围复用，不外推原生/覆盖层/当前产物全验。当前host-lifecycle.ps1 Jobs__Worker=false，实际计划执行需另启worker隔离宿主，不能当前空等；S01台账已注明。

- media-action-tree-review-014、table-evidence-review-012/017、text-evidence-review-013、video-evidence-review-022、structure-video-evidence-review-017-023：按具体scope复用，不重复已成保存链。
- query-visitor-reuse-review-025：旧1/1及38/38，当前地址算法和访客测试段与6ba61637相同，复用前后页/keepquery/边界/显示限制/空；不外推多查询/嵌套/省略号/原生同组合。
- existing-block-evidence-review-020与identity-evidence-review-020：spacer/date/page-list/logo旧完整probe核定；资产有差异不外推当前视觉；站点标识后加菜单同时脏待办此次代表混合组合已补齐。
- B29/33/34文章子块23动作：NP6已成（030 prefix/link-on、031medium/featured links/author off），WP21已成（0394+04016+041scale），wide仅待043，use-first-image原生无作者UI，不编造NP缺口。NP模板布局4/特色图新窗口rel等7/作者额外5按源码缺口，待043后归并E025/E026/E007。B31/42/43旧完整probe需按scope复用。还需绑定/权限、WP实际Cron、语言及具体键盘手机残项；所有状态以45具体行范围为准。
- 32对应inline-objects/image-saved-history/image-history/image-input-boundary/custom-binding-write/binding-text-selection/overlay-lifecycle按scope复用；旧43插件写回/非px图片待办已过时。

## 设施/启动/安全

- base artifacts/admin-wp-remaining/editor-full-audit，Git忽略，rg用--no-ignore。actions支持media,overlay,table,query,text,layout,video-embed,structure,shell,shared-style,inserter,mixed-entity,drag,visitor,navigation-items。global-persistence已接线，仅NP使用。NP_AUDIT_PHASE=actions/NP_AUDIT_ACTION_MODULES筛，清PATTERN_ACTIONS，PLAN仅精确残项。
- runner源码快照collector-sources复制冻结cjs/ps1/md并核hash，排除DLL/nupkg/MP4；NP024已首次真实验证。summary/step最终wx，progress可更新或编号wx。所有截图严格顺序await，不能timeout后遗留后台PNG。读取可bounded且URL/status/warnings不冒充完整网络。
- 父controls跳隐藏/视口外/卸载frame、evaluate5s；响应体8s/drain9s。WP RichTextData browser内JSON stringify/parse，validity独立isValid=true且validationIssues存在须[]；所有作者attrs保留，数组保序。临时DOMid语义可剔除但raw保留。
- WP nav先选父解除has-block-overlay；tagline可能根role=document；NP高级details>summary，checkbox点真实label。父模块边界支持post/secondPost URL；预览popup先关闭再父bringToFront/settle，不能等后台RAF。owned beforeunload只一方让权。
- NP runner -WorkName <新名> -FreezeFile <绝对artifacts/overlay-lifecycle-freeze-003.json> -ExpectedEditorSha256/-ExpectedEditorCssSha256/-ExpectedHostSha256/-ExpectedCliSha256按freeze字段 -SamplePackage <绝对artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg> -Frozen。WP wordpress-run.ps1 -WorkName <新名> -Frozen，只有上传才-PrivateUploads。
- freeze003 JS C18B768B5831649F63401D23EF86FB3F0ED8E36DDBFC93E91F7B4367036B39D3；CSS BBCA6AEB70F7960C182F6B0CA94A45AF9546DF7873F37CACF179206FB33B2E4F；Host D69AEF02C21091FCDBA1A0B82FC24DD9C77A9955DE4A1E4511F5772F4ACD0565；CLI 6D15ABB6D2A2DDDC5C0CE3E79C8EE6FECD7601646DA9F0FDCA1D89F000281933；Events307 SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。
- 小输出/定点读；不要rg大artifacts/site/shadow/bin。先rg --files发现路径，不猜目录/Windows glob。Pythonread_text必须encoding=utf-8(-sig)，输出PYTHONIOENCODING=utf-8和完整here-string。PowerShell对象各自ConvertTo-Json。Windows删除/移动不跨shell。
- 其他保留：Hook5filter191.79ns/50和inserterp95214.5/100（WP190.7）未达，不能删指标。SQLite/PG overfetch05ab2f5/冷启动2.794s/五模板设计已成。物理触屏/软键盘、长期生产与外部发布如实另列。
