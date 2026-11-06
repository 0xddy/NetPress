# NetPress 当前接续记录（2026-11-06）

## 用户目标与当前阶段

- Goal active/unlimited：自动连续完成仓库内总计划，不等用户提醒；不建定时/提醒，不push，npm正式发布暂缓。分支week4-editor，根G:/Development/Project/NetPress。
- **整模块集中发现记录→冻结→集中修复→最后统一全测**。当前phase=discovery-reconciliation，只补有限发现/采集设施，不扩展产品修复。台账docs/plan/45-editor-issue-audit.html#discovery-reconciliation；机器记录editor-discovery-freeze.json。
- 原始45组定义、44原核心/42候选/7交叉范围及12份证据hash不改。当前产品94核心、E019专用入口27/27接线；14组已修待统一验/31组未完；E005仍余accordion/details/file/shortcode/tabs。新依赖差异记录为现组子项，不把入口接通当功能已全验。
- 两个用户例外：手机图片链接保可用输入宽度；删当前导航覆盖层返回原文章/保引用。不得宣称第三个例外获用户批准。
- 开发仅必要compile/types/lint/受影响场景；整轮代码冻结后再完整前端、Debug/Release全测、format-all、正式JS/SDK包、真实宿主/CLI/访客/主题/窄屏。发现阶段不重复已过成功链和旧PG/SQLite十万性能矩阵。
- 开始读agent.md。root亲自架构/SDK/存储/内核/主题/安全/跨系统核心，核心编译后才派叶子；Terra只读gpt-6.1-terra、Sol实现gpt-6.1-sol high，fork none显式model，单写者，最多两轮返修；当前代理均完成。
- 中文XML；TimeProvider禁UtcNow；模块仅SDK；SDK公开符号同步PublicAPI.Unshipped；源生成JSON属性set；新测试一Site一Fact集中场景。
- 保护用户docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md、client/npui/icons/wp-icons/__pycache__/，不stage/delete。旧artifacts/cache批量删除曾被自动审批拒绝，勿重试或绕过。共享wp-reference-wordpress-1/db-1只读，不改不删。
- Git外网每命令先proxy http://127.0.0.1:10886，不改配置/remote。NuGet曾需单命令清HTTP_PROXY/HTTPS_PROXY/ALL_PROXY及NO_PROXY=*，不禁audit。pnpm.cmd；MTP精确class，0test不算通过。
- 中文commentary≤60秒。rg --files先定位，定点读40–80行，勿猜路径/整读大JS/HTML。没有主动压缩工具，归档+本摘要收拢，不声称手动压缩模型上下文。

## Git与未提交产品工作

- 最新已提交产品5154f156（audio/playlist三块）与91a85193（音频标签封面）；e39ffd1b为原生网址/媒体发现记录，9cd62cc2为发现流程。最新本批文档提交看git log，阶段不以旧对话猜测。
- **媒体预览WIP保留未提交，不回滚、不混进本批文档提交**：client/npui/src/media/{preview,native-player,native-mediaelement}；两个media behavior及测试、picker.css；client ESLint/Prettier vendor忽略；Admin MediaLibrary.razor音视频标记；PO/POT/SourceMessages；Admin MediaLibraryTests。
- WIP已过Admin测试项目Release0警告、两个behavior23检查、NPUI类型/5TS lint/picker CSS；**集中preview.test.ts失败，异步native mock释放后构造器预期1实际0，根因未定**。最后补await import后未复lint/type；Admin场景未执行，media-settings.css布局未补。详见artifacts/editor-next-query-source/media-preview-ui-handoff.md；不改断言求绿。
- WIP使用原生MediaElement4.2.17，仅有jsdom无jQuery构造/移除探针，未真实播放。原生remove会恢复克隆audio，销毁需清host内恢复节点。翻译WIP编译4801资源，已提交audio/playlist基线4793；不当正式资源验收。
- 音频已提交实现/验证与共享waveform原生hash、许可、迁移细节见context-archive-audio-playlist-2026-11-06.md；标签安全预算/封面回滚见context-archive-social-and-audio-media-2026-11-06.md。旧DOM samples完整性与i18n动态提取问题留最终设施批，不能宣称全前端已过。

## 最新集中发现：原生详情/搜索已补证

- **画布采集已恢复**：IAB的blob iframe曾about:blank；读取原生生成HTML，私有站同源HTTP交付，逐字节相同，原生JS/控件/CSS未改。仅临时采集站传输适配，不声称默认blob交付已验，也不修改项目产品。
- 26条观测冻结在artifacts/editor-next-query-source/native-controls-details-search-ui.json，native-controls-evidence-review.json含hash与范围；活动journal是native-controls-concentrated-ui.json，可追加，不覆盖26条冻结快照。两张图在native-controls-http-frame/details-search-{saved,reopened}.png。
- 详情：摘要/内部正文、showContent、name、高级入口、Enter开闭、同名两个详情互斥、单项/全部重置、undo/redo；搜索：标签/占位/按钮文字、4个buttonPosition、显示标签、图标、px/%、手输和25/50/75/100宽度、width+unit重置、全部重置保文案、undo/redo及样式入口。保存重开正文逐字相同，first详情默认true、second false，name均audit-details，正文保留。
- 快速连续宽度预设+重置被原生合并历史，undo回65而非最后100；保留原模型，不插sleep强求每click一历史。26观测不是26产品测试；访客搜索提交/仅按钮开闭焦点Escape后续已补证；全样式/主题/窄屏仍未验。
- B20表格拆分/撤销NP013已成、B23真实响应+DOM NP012及后续有限残项已成，别按旧轮次待办再采。其他命名或未索引的历史证据不能用搜索无命中证明绝对不存在。

## 本批新增发现与直接接续

- **四块真实专有操作已完成有限补证，不重演**：`native-controls-four-blocks-ui.json`冻结54条原生编辑观测，`native-four-blocks-evidence-review.json`有26项离线断言；9条访客、4条仅按钮搜索观测。四块保存重载正文逐字一致，真实下载PDF与上传字节相同。均非产品测试/统一验收。
- Accordion默认一项/父列表-设置-样式三页签；级别继承、加删、默认开、图标/自动关闭、重置历史已采。标题Enter不加项；隐藏图标重置位置right；父reset保headingLevel及孩子。本站局部列表和追加仅core/list，缺Accordion接线，归E005/E039；源码root已抽核，不新开问题组。
- Tabs默认两空标题；标题Enter/工具栏添加，最少一项禁删；标题和面板正文成对移动/撤销；ariaLabel单项重置。切换编辑页只改editorActiveTabIndex(local)，persistent activeTabIndex仍0，保存正文相同。访客左右/End移焦点，Enter/Space激活，末项向右回首项。
- File自有PDF A/B各1659bytes，ReportLab生成、pypdf核文本、Poppler渲染查看；路径tmp/pdfs/netpress-editor-discovery。上传A→自定义名称/下载文字/附件链接/新窗/高度420→替换B，原生**覆盖名称为preview-b、链接为新文件URL**，保下载文字/高度/新窗。开关隐藏保值；分组重置和清空/undo已采。内嵌当前浏览器仍暗色，不能称视觉解码通过。自有下载C:/Users/DING/Downloads/preview-b.pdf字节已比对；不删除用户Downloads目录。
- Shortcode原生纯文本，无预览按钮；未知多行原样保存，识别gallery需显式转换且undo恢复身份。访客未知标签为文字但全局texturize会改引号。原生7内置标签/执行管线及本站SDK缺登记运行、显式导入丢身份见shortcode-native-source/runtime-boundary.json；HTML转换能力不等于简码运行。
- 条件控件32观测+3焦点观测冻结native-conditional-controls-ui.json/native-shortcuts-focus.json，native-conditional-controls-review.json有16项离线断言。ShiftAltN/P切区域、双括号异步文章建议Enter插链接、CtrlShiftSpace NBSP、CtrlG多选成组/单段不组、CtrlAltM打开批注再取消、AltL折全部并展开祖先均实采。其他区域别名未分别按，不外推。
- Escape条件已核：原生代码编辑器将现有Group设templateLock=contentOnly→父编辑样板→设计编辑；工具栏Escape不结束，从画布Escape才结束，父工具栏回编辑样板且正文相同。勿按不精确旧label认定第一次已结束。原生handler61022等、本站未找到专用绑定的定位在conditional-discovery-remainder.json。
- Welcome四页next/previous/页码跳转/完成回选项已采。自定义字段enable+重载→元框separator ArrowUp展开→加键值/改键和值/保存重载持久→折叠/展开→disable+重载恢复偏好。字段**未删除**，私有草稿9仍有np_audit_field_2=集中值二。本站已有声明Fields元框解析读写与高度偏好，不等于任意键值CRUD；未找到对应开关/重载或欢迎实现，归E004/E037/E039。Help href/target/noopener已核，不访问外部帮助文章。
- 证据去重：原生047全局样式入口已成，旧台账428待核过时；双色调036–049、B20/B23直接复用。逐值样式E039及手机菜单E009/E010仍是明确缺口后验收前置；HTML原生CSS/JS/低权仍可采，已明确接续，勿称已运行。所有可检查待核项先核定再冻结队列，不恢复边查边修。
- **经典音频默认描述已实采，不重跑**：复用tone.mp3（2722bytes/hash b3bcc8ff...），FFmpeg stream-copy派生classic-all-tags.mp3仅加date2004/track3/9/genreTest Jazz；2800bytes，hash281563aa47f31e7e9a10e646bb79099db676ef908d3bbf30345bc2990776c627，压缩音频包相同。路径tmp/audio/netpress-editor-discovery。真实经典media-new上传→附件15编辑→reload，默认title音频场景，description《音频场景》，来自 测试艺术家 的 原创测试专辑。 发行于：2004。 音轨 3。 流派：Test Jazz。；caption空、内嵌封面自动关联，艺术家/相册字段有值。native-classic-audio-ui.json及native-classic-audio-evidence-review.json含10离线断言+截图。旧六样本无YEAR/TRACK/GENRE，不能称旧矩阵已覆盖。REST/经典入口映射仍有效，不全局套描述。
- **直接下一项：原生HTML CSS/JS实际执行、隔离预览及低权条件**。这些原生项可操作，不能因NP缺代码弹窗全部后移。Terra已准备html-native-source/inventory.json（属性、权限、UI标签和最小admin/投稿者矩阵，带hash；实现共享bundle，专用目录无index.min.js/render.php）。current content在innerContent，旧content local-only；CSS/JS由__experimentalCanUserUseUnfilteredHTML控制；默认iframe允许scripts不允许same-origin。只读源码不是执行证据。先完成此有限补证，再按覆盖结论固定共享契约→叶子修复队列。
- 文件MIME96扩展规则 vs NP16默认MIME单位不同；Office/ODF包误genericZIP、文本/旧Office及五音频族缺处理已入账；HTML/JS为unfiltered_html条件。WXR FieldsMeta/ThumbnailMeta、附件封面映射/两顺序/复导缺处理已证实，真实往返留集中修复后，别重复文章快照证明附件全成。playlist字符串ID丢失47包+PHP+原生UI已证实，不重演。
- 当前阶段仍discovery-reconciliation，14待统一验/31未完、94核心/27入口不变；本批未改产品、未全门禁。完成最后可采项后固定共享契约→叶子修复队列，整轮代码冻结再统一验收。旧详情/搜索接续细节已归档context-archive-details-search-2026-11-06.md。

## 正在使用的私有采集环境与工具

- 权威environment.json：artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/。根前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2，URL http://127.0.0.1:49235，草稿9（原生缺口块集中发现）、旧网址证据草稿6。
- **web容器已换为7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364**，旧c4bbe2...已按归属检查删除；私有DB/network/端口/凭据和草稿保留，WP代码/config/MU只读，uploads为128MiB mode1777私有tmpfs，Cron禁。新站只读apiFetch已确认草稿9仍可编辑读取。不要按旧容器ID操作。
- 私有fixture账号navprobe；仅本地测试口令在native-controls-ui-setup.ps1，不是用户凭据，不拿去其他站。用后root核全ID/名称/单网络/DB tmpfs/共享只读挂载，再清精确owned资源；共享wp-reference-*不动。当前保留用于自动下一轮，不是定时任务。
- 设施native-controls-http-frame/：prepare-http.py --current为新owned web重加精确静态Alias，refresh-http.py只更新frame-current.html且HTTP逐字节核对。docker cp不能stat该/tmp tmpfs，写自有小文件用docker exec -i tee，内容走stdin不拼shell。
- CUA当前IAB browser2/tab1，nativeTab/nativeCdp/discoveryFiles绑定；画布已在同源HTTP正常显示，post9已保存；现含测试Group(contentOnly)包裹仅按钮搜索和快捷键段落，不能拿当前草稿替代早先冻结的四块保存快照。访客页nativeVisitor为browser2/tab3。活动journal现113条，旧26+四块54+条件32分别冻结，另1条搜索fixture。observeNative已换成可复用observer.mjs，只采集不操作UI；重置后通过file:///G:/Development/Project/NetPress/artifacts/editor-next-query-source/native-controls-http-frame/observer.mjs导入createNativeObserver，传(nativeTab,nativeCdp,discoveryFiles,nodeRepl)，读取活动journal续写，保留冻结26快照。
- 若跨turn旧绑定报browser.user unavailable：js_reset后第一调用仅getTab('1',{browser:'2'})可恢复；读本轮CDP capability docs后再send。别重复select浏览器。Cua所有UI操作，CLI不启动Playwright控制浏览器。
- 若reload或代码/可视化切换重建blob iframe：CDP只读fetch实际iframe.src原文→写frame-current.html；root运行refresh-http.py核同源字节；CDP仅对本私有origin/name=editor-canvas且原src是blob的iframe，将src设同源/np-audit-frame-20261106.html，等新DOM实际出现再操作。此测试传输差异写明，不改原生控件行为；不把空白或dummy音频URL错误算产品缺陷。
- Windows Firefox上轮已启动，但工具以URL策略不支持强制终止，**不再操作或用别的方式绕过该受限路径**。窗口可能仍在，未读用户页面。IAB路径现已正常，无需重试Firefox。

## 按需历史索引

- context-archive-native-url-and-media-2026-11-06.md：上一阶段详细接续（旧web已失效）。
- context-archive-audio-playlist-2026-11-06.md：5154f156音频/播放列表开发、资产hash许可与定向结果。
- context-archive-social-and-audio-media-2026-11-06.md：社交与音频元数据核心、安全预算/封面/回滚/保存队列。
- context-archive-before-social-2026-11-06.md：评论本人待审/孤儿/十万两库、日期/周/数学/图标/RSS。

- context-archive-details-search-2026-11-06.md：60d55阶段完整接续；当前54+32观测以后续本摘要为准。

- 原生经典媒体页classicMediaTab为browser2/tab4，附件15；已markHandoff。当前采集资源保留，未删除音频/封面/测试字段。最新文档提交以git log为准（本批先有fd1ba123，音频证据随后提交）。
