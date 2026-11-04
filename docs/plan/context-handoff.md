# NetPress 接续记录

## 最高优先级：用户最新工作方式

- 继续自动推进所有仓库内剩余工作，goal active，无定时、无需提醒；npm对外发布暂缓。
- **先集中发现整个块编辑器的问题并记录台账，再冻结清单逐项修复，最后统一完整测试。当前仍在发现阶段，禁止边发现边修产品或继续单点quote反复试验。** agent.md已同步这一新要求。
- 参照实际WP的页面、交互、内部按钮。两项例外已授权：390px图片链接保留可用宽度；删除导航覆盖层返回原文章且保留引用，不复制WP错误页。
- 核心由主会话；独立只读Terra、叶子Sol high，按agent.md显式模型。每批维护本摘要，环境无主动压缩工具，不宣称已手动压缩。
- 保留用户docs/plan/33-collaboration.html、未跟踪AGENTS.md和CLAUDE.md。外部git每命令代理http://127.0.0.1:10886，不推送。
- 批量artifacts删除曾被自动审查拒绝，已告知，不绕过。只清理本次明确自有QA资源。共享wp-reference-wordpress-1/db不动。

## Git和本轮结果

- G:/Development/Project/NetPress，PowerShell7，week4-editor。先读agent.md。
- 249f8051完成导航覆盖层；17965e96建立全量巡检台账。
- 本轮提交内容：agent.md新流程、32进展、45台账、此摘要；提交号以最新git log为准。用户33不纳入。
- **产品代码和tests未修改，没有执行完整门禁。全部本次宿主/浏览器/私有容器已结束，无活动QA进程。**
- 最新台账docs/plan/45-editor-issue-audit.html：B01–B44当前核心块、S-01至S-07共享面、G01–G42原生候选；每行已按最新证据更新，不以截图量当完成率。
- 当前普通上下文入口覆盖：NP41、WP对应40；差一项是NP扩展Markdown。脚注、同步样板引用、覆盖层关闭按钮仍需专用上下文/核定旧证据。**入口采集不等于内部业务完成，尚不能冻结修复清单。**

## 已登记问题/差异

- E-001 引用列表Enter偶发实际失败，根因未定。E-002 插入器正常动效首次命中p95超100ms。E-003 原失败证据固定名覆盖/缺诊断。
- E-004 已确认缺独立偏好入口及常规/外观/无障碍/区块4子页。原生桌面/手机各4页已采，7次代表开关切换恢复、区块搜索恢复、关闭焦点；其他效果持久化仍待核。
- E-005 原生可插入70类型与NP44比较，42无同名。007真实插入36项；结合源码确认audio/file/details/accordion/tabs/shortcode六个专用块能力缺口。**不能把42全当缺陷**：行内公式已有；NP core/post-author部分对应新post-author-name；pattern-ref对应WP core/block。
- E-006 已确认快捷键说明缺项：功能区域导航、多块成组、结束设计、新批注、[[文章链接、nbsp、列表折叠其他；实际命令是否实现还须核。
- E-007 同名旧post-author能力不齐：WP已弃用，头像/尺寸/简介/链接/重新创建；NP只有前缀/归档链接。源QueryBlocks.cs:375–399、NP003/448与WP006/155真实截图；新作者三块/迁移/旧内容兼容待核。WP头像因禁止外部请求未加载不是产品bug。
- 旧43里插件来源文本写回、非px图片尺寸待办已过时；32 #custom-binding-write/#image-input-boundary/#image-saved-history已有后续实现，不重开。

## 采集目录与运行方式

全部artifacts/admin-wp-remaining/editor-full-audit/（Git忽略，不强制加大量产物）。
- netpress.cjs共享collector，wordpress.cjs入口；netpress-run.ps1、wordpress-run.ps1私有生命周期；README。
- block-inspectors.cjs/README：auditBlockInspectors；NP_AUDIT_BLOCK_TYPES逗号筛选44核心；summary明确requested/excluded。每类型独立草稿，私有3篇published查询seed，无结果offset999。NP稳定ID祖先；WP只读model确定clientId后真实列表链接选择，freeform唯一类型+模型路径回退；不dispatch选区。
- preferences-audit.cjs/README：auditPreferences，内部双视口，父只调用一次。
- native-gaps.cjs/README：auditNativeGaps；从registration-comparison.json.enabledPostInserterOnlyWordPress动态读42候选；真实搜索/option点击/只读核对类型。NP_AUDIT_GAP_TYPES可筛选；progress可覆盖但不是最终证据，summary wx；只读5s超时，隐藏/预览frame跳过并记录。
- NP_AUDIT_PHASE=shell默认/deep/preferences/blocks/gaps，gaps只WP。新WorkName，不覆盖旧目录。
- NP命令：读取artifacts/overlay-lifecycle-freeze-003.json的4hash，netpress-run.ps1 -WorkName netpress-005等新名字 -FreezeFile该文件 -ExpectedEditorSha256/-ExpectedEditorCssSha256/-ExpectedHostSha256/-ExpectedCliSha256对应值 -SamplePackage artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg -Frozen。
- WP：wordpress-run.ps1 -WorkName wordpress-008等新名 -Frozen。tmpfs私有DB+readonly共享WP代码/空MU插件，random loopback端口；finally精确ID/名称/network核对后仅清理自己资源。
- QA运行中不得改served JS/CSS/Host/CLI或采集脚本。截图caret:initial，默认hide可能改变contenteditable。JSON只提小字段，长HTML勿全行输出。

## 已运行证据（全部资源清理完成）

- 001初轮：WP115登记20状态；NP46登记26状态但脚本basename混入pages/editor.css误报hash；不是产品异常。部分动画截图不作静态几何依据。
- 002：NP29状态46登记(44core+2Events)，11hash不变；WP32状态115登记。pageerrors0。registration-comparison.json含3源hash，WP当前文章117含变体条目/70类型/42候选。
- 003：NP553状态，40/44目标侧栏，13hash；WP1160状态，24/44目标侧栏，pageerrors0。所有菜单只开入口未点击子项。NPquery动态nth错误，WP容器点中子块/多实例等仅设施待补。旧WP tab遍历误含外层文章/区块，相关无关快照不作块差异。
- 004：NP只补query，13状态成功/13hash；WP只补16缺项，142状态，补7项，余9因展开span判断错误。
- 006：WP只补上述9项，170状态全部选中和侧栏成功，pageerrors0。**合并权威block-entry-comparison-006.json含5来源hash及NP41/WP40成功行。** 003版comparison和sidebar-control-inventory仅初筛，别把控件文字差集算bug（主题/折叠/选区影响）。
- 005候选：到audio inserted后>180s无新证据；主会话精确匹配run路径停止Node69804树，runner退出1且cleanup.json true、4源hash不变。无summary，仅29部分截图，archives插入和初始侧栏已采，不能称整轮完成。
- 007候选：排除archives复用005，41请求/41记录/36真实插入类型核对；556状态，pageerrors0、4源hash不变、cleanup成功。native-gaps-summary-wordpress.json为权威。
- 007未插入5类型：comments两个同名option；post-navigation-link实际上一篇/下一篇；post-terms分类目录/标签；post-time-to-read阅读时间/字数；query-title归档标题/搜索结果标题/文章类型标签。**须逐变体，不按generic候选标题猜。** 源wordpress-002/post-inserter-items.json已明确id。
- 007六项已插入但后续侧栏中断：audio/avatar/details/more/pullquote/search，关闭插入器正常卸载预览iframe触发frameElement detached。不是产品错误，未重跑41项。

## 采集设施最新修正及下一步

- WP展开span CSS恒visibility:hidden，子svg单独visible（artifacts/wp-source/wp-includes/css/dist/block-editor/style.css:3101–3118）；真实点svg冒泡展开，祖先/链接连续150ms几何稳定、10s失败边界，不force。block agent已返修2轮，后续root接手。
- 公共settle已从无限等Animation.finished改为可见frame字体3s/几何5s有界，6连续帧+120ms稳定，捕获JS spring；排除隐藏/屏外iframe。006实际验证有效。
- **007结束后root又修：settle/controls只忽略确认已分离的子frame（主画布错误仍抛）；几何监测加npe-wbt-wrap/block-editor-block-toolbar。仅node --check通过，尚未浏览器运行这个最后版本。** 下一次内部业务顺带补上述6项，勿重跑整个41。
- 下一入口：集中核实5个原生同名/变体入口、特殊上下文3项、已加载媒体和44块所有内部子按钮/设置/样式事务/保存重开/撤销与共享S01–S07。复用适用旧证据，逐项记录实际差异后才冻结修复；不要回到quote单点实验。
- 先核原生+本站，再按共同实现归并问题；发现阶段仍可修采集设施，但不实施E004/E005/E006/E007产品改动。

## 既有冻结与可复用业务证据

artifacts/overlay-lifecycle-freeze-003.json（与quote-enter-diagnostic-freeze-002相同）：
JS C18B768B5831649F63401D23EF86FB3F0ED8E36DDBFC93E91F7B4367036B39D3；CSS BBCA6AEB70F7960C182F6B0CA94A45AF9546DF7873F37CACF179206FB33B2E4F；Host D69AEF02C21091FCDBA1A0B82FC24DD9C77A9955DE4A1E4511F5772F4ACD0565；CLI 6D15ABB6D2A2DDDC5C0CE3E79C8EE6FECD7601646DA9F0FDCA1D89F000281933。
Events307包SHA3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。

- 覆盖层249f8051：WP reference004/005及history006；NP live-final/fixed002两种history各2undo2redo、37状态、6条CLI、11hash/errors0；visual-final/fixed001补警告箭头。32 #overlay-lifecycle，不重跑范围。
- 上次完整门禁：前端906、Debug/Release719pass57skip、Release零warning、format0；完整Chromium52/53(quote失败)+定向1/1，不能称53/53。
- 32 #inline-objects脚注/行内图片/公式已有保存重开、跳转、删除撤销；图片#image-saved-history/#image-history/#image-input-boundary；绑定#custom-binding-write/#binding-text-selection按对应场景复用，不把整块全标完。
- quote诊断已暂停：简化40/40、原综合6次带事件全过，根因未知。临时产品hook/测试依赖撤回、E2E Release --no-dependencies重建回HEAD；probe-light.js仅准备未跑。

## 其他未决/命令

- Hook5filter默认191.79ns/50目标，diagOff10.58、5timestamp对约164ns、原子17–37ns；不删统计/换目标宣称达标。
- 插入器正常动画p95 214.5/100，WP190.7；20%路径82.5但277px轨迹偏差不采用。
- SQLite/PG overfetch05ab2f5、冷启动2.794s、模板5设计已完成。npm/真机/生产长期运行单列外部条件。
- pnpm根client；MTP dotnet test --solution，定向--project ... -- --filter-method '*中文*'。rg不接Windows展开glob路径，先rg --files。PowerShell Python输出设置PYTHONIOENCODING=utf-8避免GBK报错。
