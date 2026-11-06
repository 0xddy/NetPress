# NetPress 接续记录（2026-11-06）

## 目标、阶段、边界

- Goal active/unlimited：连续完成仓库内全部总计划，不等提醒，不建定时任务，不push；npm发布暂缓。G:/Development/Project/NetPress，week4-editor。
- **整模块发现并入账→冻结→集中修复→最后统一测试**。本轮有限发现已收口，phase=concentrated-repair；台账docs/plan/45-editor-issue-audit.html#discovery-reconciliation，机器editor-discovery-freeze.json/discoveryCloseout。44原核心/42候选/7交叉行均有结论，结构核对不是UI执行；原45定义及12证据hash不改。94当前核心/27专用入口、14已修待统一验/31未完不变，不把入口接通当全验。
- 四组固定队列覆盖全部31项各一次：共享E027/E037/E039；内容媒体运行迁移E005/E019/E013/E023/E041；检查器布局E007/E008/E010/E011/E012/E014/E015/E017/E022/E025/E026/E029/E031/E032/E036/E038/E040/E042；外壳输入性能E001/E002/E004/E006/E020。可靠性诊断及无新增SDK依赖的媒体WIP可独立推进，核心契约编译后才派依赖叶子。
- 只保两项用户例外：手机图片链接可用输入宽度；删当前导航覆盖层返回原文章并保引用。不能称第三例外已批准。HTML服务器规范化延迟只是原生事实，兼容处理待设计。
- 开发只必要compile/types/lint/受影响场景；全前端、Debug/Release、format、正式JS/SDK包、真实宿主/CLI/访客/主题/窄屏留整轮代码冻结后统一。失败按影响范围复测；不重跑旧六音频格式、PG/SQLite十万性能或已过浏览器成功链。
- 先读agent.md。root架构/SDK/存储/内核/主题/安全/跨系统；Terra只读gpt-6.1-terra，Sol实现gpt-6.1-sol high，fork none显式模型，单写者，最多两轮返修。中文XML；TimeProvider禁UtcNow；模块仅SDK；SDK API同步PublicAPI.Unshipped；JSON DTO属性set；新测试一Site一集中Fact。
- 保护用户docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md、client/npui/icons/wp-icons/__pycache__/，不stage/delete。旧artifacts/cache批删被自动审批拒绝，不重试或绕过。共享wp-reference-wordpress-1/db-1只读。Git外网每命令先proxy http://127.0.0.1:10886，不改配置。
- pnpm.cmd；MTP精确class且0test非通过。commentary中文≤60秒；先rg --files再定点读40–80行，不猜路径/整读大JS。无主动压缩工具，归档+摘要，不声称手动压缩。

## Git、保留WIP与直接下一项

- 最新产品5154f156(audio/playlist)及91a85193(标签封面)。最新文档看git log：前有fd1ba123、5f80646f，本批HTML发现收口随后提交；不按旧聊天猜分支状态。
- **直接先诊断E005媒体预览WIP**：client/npui/src/media/{preview.ts,preview.test.ts,native-player.ts,native-mediaelement/*}；两个media behavior及测试、picker.css；Admin MediaLibrary.razor标记；client ESLint/Prettier vendor忽略；PO/POT/SourceMessages；Admin MediaLibraryTests。这些为既有自有改动，别回滚或误当用户改动，提交时单独审阅。
- 集中preview.test.ts仍失败：release异步native mock后create预期1实际0，await import也未解决，根因未知；不得弱化断言求绿。独立叶子修复不需新增SDK契约，可与root共享能力设计并行；只给叶子preview.ts/preview.test.ts写权限，其它WIP保留。
- WIP既有Admin测试项目Release0警告、两个behavior23检查、NPUI类型/5TS lint/pickerCSS通过；最后await import改动未复lint/type，Admin场景未执行，media-settings.css布局未补。MediaElement4.2.17只跑过jsdom构造/remove，未真实播放；remove恢复克隆audio，销毁要清host恢复节点。WIP翻译4801，已提交基线4793。详artifacts/editor-next-query-source/media-preview-ui-handoff.md。
- 下一门禁：client下pnpm.cmd --filter @netpress/npui exec vitest run src/media/preview.test.ts；修后仅三相关文件场景、NPUI types和改动TS lint。正式资产、完整验收留末轮。root还需落实SDK/共享NumberControl数字提交/拖动、作者能力/绑定/只读及错误边界契约，不边发现一项就全测。

## 最新原生证据，直接复用

- artifacts/editor-next-query-source/ 下native-html-evidence-review.json：12管理员+8投稿者观测、26离线断言，全为发现证据非产品测试。CSS rgb12,34,56/padding11px/border4px实际生效；脚本标记ran；编辑隔离iframe allow-scripts不含allow-same-origin，读parent.document被阻止；访客脚本正常执行且parent=self。
- 原生CSS→JS→HTML保存，立即访问后续节点报空；DOMContentLoaded样本正常。三页签重开精确保留，更新一次历史、undo/redo、取消无改动、管理员保存/reload逐字相同。原生content属性旧local-only，当前innerContent。
- 投稿者实际cap false，只编辑自身17：HTML页签+警告，既有管理员CSS/JS仍在弹窗预览执行；取消保原文，更新移除两段，undo恢复/redo移除。服务器再过滤output标签；save后本地仍保output，reload才取规范化raw。低权访客无对应CSS/JS，p data-js=not-run。管理员9原文未变，会话恢复navprobe。native-html-{admin,low}-ui.json、各preview/server/visitor文件及两截图已冻结。
- html-native-source/permission-reconcile.json：原生REST wp:action-unfiltered-html来自current_user_can；禁用常量/多站点非超级管理员拒绝，不能按角色名推权限。本站已有Raw HTML渲染、html:unfiltered保存/服务预览清洗、转换/导出路径；只是缺代码弹窗和专有UI。root已抽核TextBlocks.cs/RichTextSanitizer.cs/SiteEndpoints.cs，别误记能力全无。本站实际UI、公开/私有WXR留修复验收。
- 四块54观测冻结native-controls-four-blocks-ui.json，26离线断言；9访客、4仅按钮搜索观测。Accordion初始1项、父默认局部列表、headingLevel继承/默认开/图标/自动关闭/加删历史已核，NP局部树仅core/list，缺Accordion接线→E005/E039。Tabs默认2空标题、Enter新增、最少1项、成对移动正文、local编辑选择不入保存；访客方向键只移焦点，Enter/Space激活。File替换覆盖名称/链接，保下载文字/高度/新窗；PDF下载逐字一致，内嵌仍暗色不称视觉通过。Shortcode多行原样、显式gallery转换/undo。
- 条件32观测+3焦点/16离线断言：区域ShiftAltN/P、双括号异步文章建议、NBSP、多选CtrlG、CtrlAltM及AltL语义；contentOnly从画布Escape才结束设计编辑，工具栏Escape不结束；welcome4页全控制、自定义字段加改/保存重载/开关重载已核，普通声明Fields不等任意键值CRUD。搜索提交、仅按钮展开聚焦/Escape清空并回焦已成。详情/搜索旧26冻结直接复用。见native-conditional-controls-review.json、native-four-blocks-evidence-review.json、native-controls-evidence-review.json。
- 经典音频1上传/1重载/10离线断言：原创tone.mp3只派生标签(date2004/track3/9/genreTest Jazz)，2800bytes/hash281563aa47f31e7e9a10e646bb79099db676ef908d3bbf30345bc2990776c627，音频包不变。默认标签标题+六类资料描述(音轨3)、自动封面重载保持。旧六样本无后三标签；native-classic-audio-evidence-review.json，不重演。REST显式filename title和经典UI默认Description分开，不能统一套所有SDK请求。
- 文件MIME96扩展规则vs NP16默认MIME不同口径；Office/ODF误genericZIP、文本/旧Office/五音频族缺处理；HTML/JS权限条件。WXR附件FieldsMeta/ThumbnailMeta/显式封面及两顺序/复导缺处理已入账，勿用文章快照代验附件。playlist字符串ID丢失47包+PHP+原生UI已成，兼容策略待集中实现。全局样式047、双色调036–049、B20/B23、旧覆盖层/查询成功链直接复用。

## 私有环境与浏览器

- environment.json：artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01。URL http://127.0.0.1:49235；前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2。
- web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读，DB tmpfs /var/lib/mysql选项空字符串也有效；uploads128MiB mode1777；Cron禁。旧web c4bbe2...已替换，勿操作旧ID。
- CUA唯一UI通道，不CLI Playwright。IAB browser2/tab1 nativeTab/nativeCdp/discoveryFiles当前管理员9已存并markHandoff；投稿者临时tab5/6已关闭。若transport closed/browser.user unavailable：js_reset后FIRST仅getTab('1',{browser:'2'})；读docs/CDP capability再操作。Windows Firefox工具URL策略已终止，不重试/换路绕过。
- blob iframe曾about:blank；仅私有采集站把原生生成HTML逐字节同源HTTP交付，JS/CSS/控件未改，**不证明默认blob加载成功**。刷新后CDP只读fetch实际iframe.src→frame-current.html→root运行native-controls-http-frame/refresh-http.py核字节→guard私有origin/name/src是blob后改为/np-audit-frame-20261106.html。CLI只修设施，不控制UI。当前admin frame46298bytes/hashf1849a52...，低权46299bytes/hash97614d4a...，分别冻结html-native-source/{admin,low}-canvas-original.html。
- 私有账号navprobe临时口令在artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-setup.ps1；非用户凭据。新增测试投稿者user2、仅自身draft17，登录资料在html-permission-fixture.json，不输出口令。草稿9为管理员综合样本、6旧URL；附件15为经典音频/自动封面；draft9保np_audit_field_2=集中值二、Group(contentOnly)+快捷键段落/仅按钮搜索。都未删/未发布。
- 用后root核全ID/名称/单网络/tmpfs/共享只读再清精确owned资源；共享wp-reference不改不删。当前保留供集中修复最终对照，不是定时任务。

## 按需历史

- context-archive-four-controls-html-prep-2026-11-06.md：进入HTML实采前完整接续；此前详情/搜索在context-archive-details-search-2026-11-06.md。
- context-archive-native-url-and-media-2026-11-06.md；context-archive-audio-playlist-2026-11-06.md；context-archive-social-and-audio-media-2026-11-06.md；context-archive-before-social-2026-11-06.md。只有需要具体历史才读，不重载整轮。
