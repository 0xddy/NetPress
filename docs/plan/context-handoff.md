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
- 快速连续宽度预设+重置被原生合并历史，undo回65而非最后100；保留原模型，不插sleep强求每click一历史。26观测不是26产品测试；访客搜索提交/仅按钮开闭焦点Escape、全样式/主题/窄屏仍未验。
- B20表格拆分/撤销NP013已成、B23真实响应+DOM NP012及后续有限残项已成，别按旧轮次待办再采。其他命名或未索引的历史证据不能用搜索无命中证明绝对不存在。

## 直接下一批：同一私有草稿补其余四入口，再收口发现

- 先补**accordion/tabs/file/shortcode**实际专有按钮/内部操作/有限保存与迁移边界，不再重复详情/搜索成功链。原生12块85份小资源一次复制到artifacts/editor-next-query-source/wp-finite-blocks/；source-manifest.json。accordion/tabs脚本模块另核与当前共享参考hash相同，frontend-current-hashes.json。
- 下一批一次合并：Accordion级别/加项/默认开/自动关闭/图标显隐位置/重置及标题Enter；Tabs标签与面板/添加删除最少一项/键盘与激活历史；File实际PDF上传替换/文件名与链接/下载/预览及高度；Shortcode原文编辑/转换/未知标签与执行边界。记录全部新事实后统一保存，不逐字段跑全门禁。
- 源码库存accordion-tabs-inventory.json、details-file-shortcode-inventory.json已有控件/模型/前台/保存骨架，仍如实列未决，不算UI已验。两个Terra各续查一次完成库存，跨SDK/WXR设计由root接手，不再让代理只定位即结束。
- Accordion父只容item；item锁heading+panel。父headingLevel默认3/autoclose=false/showIcon=true/iconPosition=right；item openByDefault。Tabs父锁tab-list+tab-panels；panels只容tab-panel；activeTabIndex持久默认0，editorActiveTabIndex是local。选择面板/同步标签的非持久改动不应污染撤销。Tabs前台Left/Right只移动焦点不激活，Home/End端点，hash初始化；vertical/RTL尚未在该模块找到，别捏造控件。
- File原生id:number要映射本站media，PM节点id是UUID；另有fileId字符串、href、fileName富文本、textLinkHref/Target、showDownloadButton=true、downloadButtonText、displayPreview、previewHeight=600。PDF实际上传/替换/下载/内嵌/尺寸待采，私有上传目录现已正确就绪。
- 简码块只有PlainText和RawHTML保存，源码未见预览按钮。当前原生7标签wp_caption/caption/gallery/playlist/audio/video/embed；全局the_content先do_blocks(9)，后do_shortcode(11)，块回调仅wpautop。SDK未找到登记/运行契约；现HTML转换caption/audio/gallery/embed并非运行时能力，显式core/shortcode调用ConvertClassic还丢块身份。参考shortcode-native-source/runtime-boundary.json，先真实能力后UI，不加空按钮。
- 文件依赖新增file-mime-discovery.json：原生96条扩展规则、本站16个默认MIME，口径不同；Office/ODF ZIP包现识别为通用ZIP，文本/旧Office等缺处理。HTML/JS为原生unfiltered_html条件项；上传、元数据、预览/解码分别列有限矩阵，不能无授权统一放行。
- 音频入口映射已核：原生编辑器media-utils REST；本站editor/media/service.ts显式filename title已匹配，NPUI库/选择器不传title匹配经典tag title；默认Description差异限定经典UI，不全局套给SDK/REST。年份/曲目/流派未提取，RealAudio/MIDI/WMA/WAX/MKA五类缺支持；六既有真实样本及损坏/预算证据源码与91a85193一致，复用1/1，不全测重演。
- WXR代码缺口已列：有效media导出走AttachedFile/Alt，跳过FieldsMeta/ThumbnailMeta；附件导入不进普通内容特色图映射。手改Artist/Album、显式封面关系、自动封面与独立附件两顺序/复导未实现/未验。相关audio-dependency-discovery.json已root补，先记录再统一修。
- playlist URL原生丢字符串ID已由47完整包+PHP+真实私有页面代码输入→可视化→原生创建副本→save/reload证实，42数字对照保留；原代码raw可暂保ID但模型已丢，别重演。playlist-url-replay/下full-runtime/reference-verification/live-ui/evidence-manifest；本站兼容策略待集中修复核定，未测URL插入弹窗/播放。
- 条件控件/共享E037/E039、全部修复与最终门禁仍在原队列。不能因两个原生块补证完成就恢复边查边修；可检查的有限项核齐，受阻项有具体原因后统一施工。

## 正在使用的私有采集环境与工具

- 权威environment.json：artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/。根前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2，URL http://127.0.0.1:49235，草稿9（原生缺口块集中发现）、旧网址证据草稿6。
- **web容器已换为7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364**，旧c4bbe2...已按归属检查删除；私有DB/network/端口/凭据和草稿保留，WP代码/config/MU只读，uploads为128MiB mode1777私有tmpfs，Cron禁。新站只读apiFetch已确认草稿9仍可编辑读取。不要按旧容器ID操作。
- 私有fixture账号navprobe；仅本地测试口令在native-controls-ui-setup.ps1，不是用户凭据，不拿去其他站。用后root核全ID/名称/单网络/DB tmpfs/共享只读挂载，再清精确owned资源；共享wp-reference-*不动。当前保留用于自动下一轮，不是定时任务。
- 设施native-controls-http-frame/：prepare-http.py --current为新owned web重加精确静态Alias，refresh-http.py只更新frame-current.html且HTTP逐字节核对。docker cp不能stat该/tmp tmpfs，写自有小文件用docker exec -i tee，内容走stdin不拼shell。
- CUA当前IAB browser2/tab1，nativeTab/nativeCdp/discoveryFiles绑定；画布已在同源HTTP正常显示，post9已保存。observeNative已换成可复用observer.mjs，只采集不操作UI；重置后通过file:///G:/Development/Project/NetPress/artifacts/editor-next-query-source/native-controls-http-frame/observer.mjs导入createNativeObserver，传(nativeTab,nativeCdp,discoveryFiles,nodeRepl)，读取活动journal续写，保留冻结26快照。
- 若跨turn旧绑定报browser.user unavailable：已知一次js_reset→仅cua.getState()→getTab('1',{browser:'2'})可恢复；读本轮CDP capability docs后再send。别重复select浏览器。Cua所有UI操作，CLI不启动Playwright控制浏览器。
- 若reload或代码/可视化切换重建blob iframe：CDP只读fetch实际iframe.src原文→写frame-current.html；root运行refresh-http.py核同源字节；CDP仅对本私有origin/name=editor-canvas且原src是blob的iframe，将src设同源/np-audit-frame-20261106.html，等新DOM实际出现再操作。此测试传输差异写明，不改原生控件行为；不把空白或dummy音频URL错误算产品缺陷。
- Windows Firefox上轮已启动，但工具以URL策略不支持强制终止，**不再操作或用别的方式绕过该受限路径**。窗口可能仍在，未读用户页面。IAB路径现已正常，无需重试Firefox。

## 按需历史索引

- context-archive-native-url-and-media-2026-11-06.md：上一阶段详细接续（旧web已失效）。
- context-archive-audio-playlist-2026-11-06.md：5154f156音频/播放列表开发、资产hash许可与定向结果。
- context-archive-social-and-audio-media-2026-11-06.md：社交与音频元数据核心、安全预算/封面/回滚/保存队列。
- context-archive-before-social-2026-11-06.md：评论本人待审/孤儿/十万两库、日期/周/数学/图标/RSS。
