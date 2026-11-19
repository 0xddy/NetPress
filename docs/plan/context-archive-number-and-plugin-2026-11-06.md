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

## Git、最新开发检查与直接下一项

- 最新数字控件产品6ead24fa；媒体预览cd72ae2c，发现收口8c071340。插件异常产品b187c108，源码与文档统一提交，不碰用户33/AGENTS/CLAUDE/pycache。
- **媒体预览原WIP已收敛，勿当仍失败或重跑**：库/选择器共用npui/src/media/{preview,native-player,native-mediaelement}；HTML5按需增强/浏览器controls回退、相同附件保节点、关闭/切换/增强导航释放、详情迟到隔离。原生remove在旧player容器前恢复clone，需保构造host与当前host；before/after节点差分只清原始+新增clone，保兄弟媒体。media.isConnected判断同文档移动，移除旧wrapper不误毁。
- 原spy预期1实际0根因为Vitest5.0.5并发动态import绕过挂起async mock；保延迟gate，先关闭→release/settle零构造，再正常挂载。单集中场景仍覆盖迟到、移动、克隆和共享父隔离，不弱化断言。artifact media-preview-lifecycle-repair.json，Sol返修2已完成，代理当前均完成。
- 已核三文件24前端检查、MediaLibrary整类3整站场景；首次方法过滤0test不算通过，改类过滤3/3；NPUI类型、7TS定向ESLint、3自有CSS、SDK Release零警告，10新键编译4803。原生实际中文时间轴/全屏/帮助/直播文案已对齐；三固定vendor资产只规范空白和本机行尾后与只读源相同，许可在THIRD-PARTY-NOTICES。vendor JS/CSS仅精确排除格式/语义色板lint，己有资产hash替代。CSS新增媒体宽度/高度和invalid-border语义token，RGB保持原red450。记录media-preview-development-checkpoint.json。
- **本批共享NumberControl已实施**：SDK controls/NumberControl.tsx/types.ts统一required、step any、Shift/drag方向/RTL、10px阈值后增量拖动、IME、blur/Enter规范化及停止/disable/unmount释放；attributes.tsx泛型number显式any，防误舍小数。父拒草稿仍修显示不重复callback。既有NumberControl.test.tsx新增一个集中场景，全部5/5；SDK类型/build、editor类型、4TS lint/Prettier通过。记录number-control-development-checkpoint.json；正式资产和本站浏览器未验，状态14/31不变。
- **原生Range子数字框语义已定点实测**：required=true只传slider，不传NumberControl；TagCloud页数child required=false/min1/max100/step1，清空→blur仍空且model45；1.4→blur1；45 ShiftUp→51。不要给TagCloud/Comments因min或Range.required强制required，也不关闭默认拖动。native-number-control-ui.json/png。旧冻结发现“tag-cloud required commit”只是宽泛记录，此处明确纠正而不重写原证据。
- **E-027三处模块回调已接线开发验证**：内部plugins/ModuleSlot.tsx+module-errors.ts按support/id/module实例共用瞬态故障，hooks独立归属，只有画布显示一次原生“此区块遇到了一个错误，不能被预览。”；保自动设置/公共工具栏和其他同模块块。plugin.tsx销毁render(null)后及id变化清故障。保持失败直到重开/模块实例改变，不随attrs重试。sourceCSS13px/1.4、16padding、2radius，隐藏占位边框/标签；中英1键编译4804。
- 既有plugins/slots.test.tsx新增一个集中场景：三callback实际异常/hooks/子组件、精确警告无exception原文、重复选择不重跑、健康三面可改、相邻编辑/序列化留坏块、同host重开/新editor恢复；与canvas/views/plugin.test.tsx共9唯一项通过。root加强label断言复跑slots6项不重复计数。editor types、6TS ESLint、新CSS、SDK Release零警告通过；ModuleSlot/module-errors/pluginview/slots及CSS格式通过，BlockPanel/segments HEAD既有Prettier失败，未整文件改371行。证据plugin-callback-development-checkpoint.json。机器inProgress补E027/E037/E039，14/31及全验false不变。当前子代理施工完成，不再改这些文件。
- **直接下一项：E-037四项排版核心契约，再E-039共享supports/作者能力**。台账45:239四项为Line indent/Columns/Orientation/Fit text，不能当columns布局块或语言ltr/rtl。原生051菜单已有冻结证据，不重演。现TypographyPanel:443支持列表；schema/typography.ts作者样式；BlockWrapper.cs:73→BlockTypography.Build访客；Transfer/Html/TextBlockTransfer.cs:64/545/783和ContextualBlockTransfer.cs:98为公有迁移样式，私有路径须核。SDK BlockDefinition.cs:382 BlockSupports、CoreBlocks.cs:32 Typography/:112段落登记。本地artifacts/wp-source仅js，**没有wp-includes/blocks目录**，勿反复读错误路径；原生metadata可只读docker exec当前私有web cat /var/www/html/wp-includes/blocks/paragraph/block.json。Terra映射已完成且root抽核，当前代理均完成。缓存wp-paragraph-block.json、wp-typography.php、wp-fit-text-frontend.js；完整事实与hash在机器typographyContractPreparation及typography-contract-source-inventory.json。三个style.typography字段textIndent(长度、控件min0、px/em/rem/ch/%/vw/vh)、textColumns(1..6)、writingMode(horizontal-tb/vertical-rl，RTL垂直vertical-lr，可再次取消)；reset均删除。fitText是顶层bool无default，开清字号、关/reset删除，has-fit-text；访客PHP306排module与context/init/style指令，0..2400整数二分Range/scroll/client及flex父宽度，观察自己/父并disconnect。注意Indent-all开关仅global styles（JS77250），段落metadata相邻selector是全局选择器，PHP231局部仍inline text-indent，别盲目限制第一段。root尚未设计/实现四控件，私有迁移路径未核。此后root先做SDK/安全清洗/渲染/迁移核心并编译，再派叶子面板；公开C# API同步PublicAPI.Unshipped。
- 本批正式JS/SDK包未重建，真实宿主播放器播放/键盘/窄屏尚未验；全产品验收false，14/31与94核心/27入口不变。普通音频默认Description/格式/标签/封面WXR仍在E005/E019后续，不能把播放器接线当全问题关闭。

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
