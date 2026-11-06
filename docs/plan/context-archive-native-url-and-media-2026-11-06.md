# 原生网址与媒体依赖阶段接续归档（2026-11-06）

历史检查点，当前环境与阶段以context-handoff.md及实际Git/docker状态为准。旧web容器c4bbe2...已由本批有私有上传目录的容器替换。

# NetPress 当前接续记录（2026-11-06）

## 最新用户要求与当前阶段（优先于下方历史接续）

- 用户再次明确：**整模块集中发现并写入文档→冻结→集中逐项修复→最后统一测试**。现在先做发现边界核对，不继续扩展产品施工。主台账 docs/plan/45-editor-issue-audit.html#discovery-reconciliation；JSON phase=discovery-reconciliation。
- 原45组发现定义及44核心/42候选/7交叉范围快照不改；12份冻结证据文件存在且SHA256全部相符。94核心/27入口接线是开发状态，不是新交互全量实测。14组待统一验/31组未完不变。
- 本轮集中补证已有新结论：真实原生playlist网址轨道模型/保存更新丢字符串ID；管理员MIME清单缺五类本站支持；音频经典描述与REST区别；WXR媒体手改字段、显式封面和顺序去重路径欠缺。详情/搜索及原缺入口后的控件待采，条件控件漏采与缺功能验收前置继续分开。有效证据复用，不重启整轮巡检。
- **工作区有未提交媒体预览产品改动，保留不回滚，不混入本次文档提交**：root写NPUI media/{preview,native-player,native-mediaelement}、Razor音视频标记、翻译与Admin测试；Sol写两个媒体behavior/测试、picker.css、preview.test.ts。详见 artifacts/editor-next-query-source/media-preview-ui-handoff.md；不能按下方旧“工作区仅用户脏文件”假设处理。
- 已执行结果只记录，不新跑全量：后台测试项目Release构建0警告（media-preview-admin-build.log，旧session13338已结束）；两个behavior23检查通过、NPUI类型/5TS lint/picker CSS通过；**preview集中场景失败，构造器预期1实际0，根因未定**。最后补await import后未重跑lint/type；后台测试尚未执行。媒体settings CSS尚未补，真实浏览器/正式资源未验。
- 原生MediaElement4.2.17仍只有jsdom无jQuery构造/移除探针，未实际播放。playlist网址已升级证据：full-runtime.cjs加载47完整原生包并registerCoreBlocks，实际create→serialize→parse→serialize；原缓存parser有一处空白正则不同，复制当前容器原文件到自有current-reference后重放，47/47 hash匹配，不改旧冻结缓存。verify-reference.py无WP bootstrap在共享容器读hash及调用原生渲染器（仅add_action空替身），解析后缺ID轨道输出空。
- 真实浏览器证据 playlist-url-replay/live-ui.json：新独立原生站用代码编辑器输入URL字符串id+数字42→可视化解析（CDP只读wp.data真实store）URL丢id；代码模式raw仍保原串；文档概览真实“创建副本”触发序列化→保存草稿→reload→代码模式与真实store确认URL id永久消失/42保留。没有网址插入弹窗或音频播放；不是整个产品已验。截图 native-reopened-code.png，清单evidence-manifest.json；JSON freeze已保留原输入/重开结果/哈希。
- 本轮三个Terra只读均完成；初回报未做完的两任务已原代理续查一次完成JSON。root已核B20表格拆分/撤销由NP013完成、B23刷新DOM由NP012及后续残项完成，不重采。details-search-discovery.json：后续summary/review按类型检索未确认G09/G33子按钮实操，不排除其他命名证据。
- audio-dependency-discovery.json已root补证：原生functions.php从共享只读docker cp到audio-native-source，私有WP实际get_allowed_mime_types管理员输出10组audio规则；本站缺RealAudio/MIDI/WMA/WAX/MKA五类默认魔数与允许类型。M4A audio/mp4对audio/mpeg只是别名，不按字符串不同误判缺失。已有六样本+损坏/预算场景1/1日志实际存在，四源码与91a85193无diff，直接复用。
- WXR源码新确证：Exporter357–411有效媒体只写AttachedFile/Alt，跳过FieldsMeta/ThumbnailMeta；Importer409–458附件只传基本资料，普通内容循环464–470排除attachment，516特色图映射只在普通内容；Backfill1088只回填AttachedTo。故手改Artist/Album与显式媒体封面关系无往返处理；自动图哈希复用不等于独立WXR图片importKey去重。真实下载两顺序/复导尚未执行，先记录再统一修，不编造已复现数量。

## 当前原生补采环境与直接下一入口

- **独立私有WP仍保留供自动下一轮补采**，非共享容器：environment.json在 artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/。networkName=np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2，network=868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4；wp=c4bbe2fe9cc14a78cfc08ab7a2466963635344c50816410076789901745580c4；db=b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0。下一轮先docker inspect确认仍活，不能仅凭本文件当等待凭据。
- URL http://127.0.0.1:49235；私有草稿6。仅测试账号navprobe，公开无价值本地fixture密码在native-controls-ui-setup.ps1（不要拿去任何别处）。环境从旧wordpress-run.ps1仅提取setup部分，停止在旧Playwright runner之前，未启动旧CLI浏览器；DB全tmpfs、共享WP代码/配置/MU只读、插件为空、Cron禁。没有写共享8080站。
- CUA内置浏览器tab1/background、变量nativeTab/nativeCdp仍可用（重置后重新getTab并读docs）。**IAB默认blob iframe实际about:blank、body/head空**：DOMsrc blob但Page.getFrameTree URL空；原生详情Inspector因BlockEdit未挂载只显示标题。CDP Page.navigate不支持，未改页面；不要凭空白判WP或NP产品坏。URL保存链利用画布外代码编辑器/文档概览真实完成，不必重跑。
- 下一批仍只集中发现：先解决可渲染原生画布的采集路径，集中补G09详情/G33搜索，并将E005剩accordion/file/shortcode/tabs与条件控件确切待采项合并，避免再逐个开启宿主。当前可用原生Firefox（CUA inventory app id308046B0AF4A39CB，未运行），IAB没有Chrome/Edge扩展。使用Windows前本轮已读computer-use SKILL、guidance、confirmations；下一轮按对应工具文档/窗口选择操作，不走CLI Playwright。不要自动改用户浏览器默认设置。
- 私有资源用后由root按environment.json核全ID/名称/单网络/DB tmpfs/共享只读挂载，再删精确owned容器和网络；共享wp-reference-wordpress-1/db-1不可删。当前保留不是定时任务或自动化配置。

## 持续目标与不可丢的约束

- Goal active/unlimited：自动接续所有仓库内总计划，不等用户提醒，不搞定时；npm暂缓，不push。当前分支week4-editor，G:/Development/Project/NetPress。
- **整模块集中发现记录→冻结→集中修复→最后统一全测**。编辑器E001–E045原始定义已冻结，当前先核对待核实边界。开发只compile/types/lint/受影响场景；全量前端、Debug/Release、format-all、正式JS/SDK资产、真实Chromium/宿主CLI/访客/窄屏留整轮修复冻结后。
- 开始先读agent.md。root亲自架构/SDK/存储/内核/主题/安全/跨系统核心，核心编译后才派叶子；Terra只读gpt-6.1-terra，Sol实现gpt-6.1-sol high，fork none、显式model、文件单写者、最多两轮返修。子代理当前均完成。
- 中文XML；TimeProvider，禁UtcNow；模块仅SDK；SDK公开符号同步PublicAPI.Unshipped；JSON DTO set；新测试一Site一Fact，尽量累计独立Check后集中断言。
- **保护用户docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md及client/npui/icons/wp-icons/__pycache__/，不stage/delete**。artifacts批量删除与该cache删除曾被自动审批拒绝并告知，不重试/绕过。
- Git外网每命令先proxy http://127.0.0.1:10886，不改全局/remote；NuGet早前曾需单命令清HTTP_PROXY/HTTPS_PROXY/ALL_PROXY并NO_PROXY=*，不禁audit。
- 共享wp-reference-wordpress-1 / wp-reference-db-1只读。root可docker cp出、纯PHP无WP bootstrap、字面量SELECT；不写共享站。原生007等冻结页面证据复用，不重新整巡检。
- 用户批准两例：手机图片链接保可用输入宽度；删除当前导航覆盖层返回原文章/保引用。其他不确定原生行为先核实，不凭源码猜测当已测。
- 无主动压缩工具，不宣称手动压缩成功。本摘要已收拢，旧详细记录见下方归档；后续更新当前摘要，勿反复全量复制/加载历史。
- 工具：中文commentary≤60秒；rg --files先定位，不猜文件名；PS rg目录+glob，不用含*路径。pnpm.cmd多文件显式参数。MTP精确class筛选，0tests不算通过。bounded读取约80行，避免多段HTML/巨SVG把输出截断。外部Git/发布/删除仅root。

## 当前实际状态

- **最新产品5154f156（53文件）**：audio/playlist/playlist-track三个专用块、编辑器、共享原生波形播放器和公私迁移；本批接续摘要提交随后。前产品91a85193音频元数据，3556c2e5摘要；d47abed0社交、2e87402c摘要；ed857ff6 RSS。前后权威为当前Git工作区。
- **94核心、E019专用入口27/27已接线；14组待统一验/31组未完不变**。E019仍inProgress：网址轨道原生字符串id与number schema真实保存尚待核实，当前不造无支撑URL轨道入口。E005 audio专用入口已接线，另五accordion/details/file/shortcode/tabs待做，E005已标inProgress。
- docs32/45/freeze已同步，原始inventory/issues与HEAD旧版逐项比对相同，不修改冻结发现定义。fullProductAcceptance/servedAssetsRebuilt=false；未做本站正式JS/SDK打包或全量门禁。原生补证浏览器按上方记录，npm继续暂缓，不push。
- 5154f156提交后曾只剩用户文件脏；当前另有媒体预览WIP及私有原生补采环境，以上方最新状态为准。不要重复旧评论PG/SQLite大性能矩阵或已过场景。
- 检查设施仍欠：旧blocks-dom SAMPLES完整性、全量i18n extract丢动态键/CommentsBlock.前缀；最终统一阶段集中修。当前增量POT+66译键compile4793，不声称完整前端或真实浏览器全过。

## 已提交音频/播放列表实现索引（5154f156）

- core/audio、playlist、playlist-track已接线；内部附件引用media，PM id仍UUID；playlist图注画布helper不入JSON children。轨道文字/封面保存快照，不回写附件。
- 原生waveform JS/CSS前后台共用，hash与许可及转换/上传/公私WXR证据见 [音频播放列表开发归档](context-archive-audio-playlist-2026-11-06.md)。真实WebAudio/主题/窄屏及正式资产留统一验收。
- 本批已过后端一站Fact1/1、前端8文件105检查、Release/types/lint/定向格式；新增66键编译4793。最新预览WIP翻译4801不算该产品验收；完整门禁未执行。

## 原修复队列（发现核对结束后再恢复）

- 原生URL轨道丢ID已由完整原生包、PHP和真实私有页面保存重开证实，不重跑成功链；E019继续进行中，集中修复时设计兼容策略，不擅自新增第三项用户例外。当前先把全部待采范围集中补证，再恢复此队列。
- 音频媒体依赖还欠普通媒体库/选择器真实音频预览、经典上传默认描述（admin-media.php313–345实际上写post_content即Description，不是Caption），完整native格式/标签边界、WXR自动提封面与独立附件导入顺序/去重。不要因一站false下载WXR过就说实际下载封面无重复。
- 原生目录wp-final-entries有audio/playlist/track metadata/CSS/PHP。block-library.js audio6700–7044，playlist55152–55896、track55991–56225。原生多audio→playlist只保轨id/src/blob/文件名标题，单轨反向复制父通用属性但style仅spacing。track文本编辑不PATCH附件。
- 之后E005余accordion/details/file/shortcode/tabs，沿已冻结原生证据一次性修；shared E037/E039和DOM/i18n设施欠项统一批处理，最后才正式前端/SDK包与全部Debug/Release/CLI/宿主/主题/窄屏验收。

## 历史按需索引

- [社交与音频媒体基础完整接续归档](context-archive-social-and-audio-media-2026-11-06.md)：社交49图形/48变体/logos历史/追加器、SDK默认段落；ATL7.19.0安全输入预算/6真实音频/独立封面、回滚跟踪修复、媒体串行写队列及全部日志。
- [此前归档](context-archive-before-social-2026-11-06.md)：评论本人待审/孤儿/两库10万矩阵、日期/周/数学/图标/RSS；只按需rg标题再读小段。
