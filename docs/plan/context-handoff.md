# NetPress 当前接续记录（2026-11-06）

## 最新用户要求与当前阶段（优先于下方历史接续）

- 用户再次明确：**整模块集中发现并写入文档→冻结→集中逐项修复→最后统一测试**。现在先做发现边界核对，不继续扩展产品施工。主台账 docs/plan/45-editor-issue-audit.html#discovery-reconciliation；JSON phase=discovery-reconciliation。
- 原45组发现定义及44核心/42候选/7交叉范围快照不改；12份冻结证据文件存在且SHA256全部相符。94核心/27入口接线是开发状态，不是新交互全量实测。14组待统一验/31组未完不变。
- 先一次列清待核实：完整原生playlist网址轨道保存语义；音频默认描述/格式标签边界与封面迁移预期；条件控件的漏采与缺功能验收前置。有效证据复用，不重启整轮巡检，不将可补证项悄悄移到修复后。
- **工作区有未提交媒体预览产品改动，保留不回滚，不混入本次文档提交**：root写NPUI media/{preview,native-player,native-mediaelement}、Razor音视频标记、翻译与Admin测试；Sol写两个媒体behavior/测试、picker.css、preview.test.ts。详见 artifacts/editor-next-query-source/media-preview-ui-handoff.md；不能按下方旧“工作区仅用户脏文件”假设处理。
- 已执行结果只记录，不新跑全量：后台测试项目Release构建0警告（media-preview-admin-build.log，旧session13338已结束）；两个behavior23检查通过、NPUI类型/5TS lint/picker CSS通过；**preview集中场景失败，构造器预期1实际0，根因未定**。最后补await import后未重跑lint/type；后台测试尚未执行。媒体settings CSS尚未补，真实浏览器/正式资源未验。
- 原生MediaElement4.2.17只完成jsdom无jQuery构造/移除探针，不冒充真实播放；原始source在 artifacts/editor-next-query-source/media-preview-research/。playlist-url-replay/replay.cjs仅局部原生函数+替身+JSON往返，不是完整wp.blocks序列化解析/过滤器实测。
- 已通知媒体预览Sol收束，已完成；覆盖核对Terra已完成；回报混入旧历史待办，root已核B20表格拆分/撤销由NP013完成、B23刷新DOM由NP012及后续残项完成，不能重采。G09详情/G33搜索原生iframe中断的旧行仍需先找后续证据，确实缺再补。无新施工、宿主或容器。下一步完成可检查待核实项的集中记录，覆盖结论齐全再恢复统一修复。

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
- docs32/45/freeze已同步，原始inventory/issues与HEAD旧版逐项比对相同，不修改冻结发现定义。fullProductAcceptance/servedAssetsRebuilt=false；无新host/browser、正式JS/SDK打包或全量门禁。npm继续暂缓，不push。
- 本批完成后工作区应仅用户33-collaboration、AGENTS/CLAUDE与旧pycache脏；没有新容器/宿主。不要为状态复核重复旧评论PG/SQLite大性能矩阵或已过场景。
- 检查设施仍欠：旧blocks-dom SAMPLES完整性、全量i18n extract丢动态键/CommentsBlock.前缀；最终统一阶段集中修。当前增量POT+66译键compile4793，不声称完整前端或真实浏览器全过。

## 本批audio/playlist：已落地契约、证据与注意点

- CoreBlocks.AudioPlaylist.cs注册core/audio、playlist、playlist-track；内部媒体引用叫media（long），**不能叫id，PM id是UUID**。Audio content none但canvas caption展开inline；playlist children只track，末PLAYLIST_CAPTION是独立画布辅助行，codec转回attrs.caption，不入JSON children。
- AudioBlock保存src优先；只有media时从库audio取URL，controls常有，autoplay/loop按true，preload仅明确none/metadata/auto时出；空或不安全源不出。Audio/Playlist渲染caption经SanitizeBlockInline，保安全行内富文本/图片。Audio支持原生五项对齐；None只在toolbar显示并清null，不能扩schema为none（独立native契约测试拦住过）。
- PlaylistBlock/TrackBlock用保存的title/artist/album/src/image/imageAlt/length快照，不在SSR查媒体标签，也不回写媒体。media缺失/0的track不出，全部空不出；showImages context按bool或JsonElement.False识别，showArtists/length/list/numbers按原生ol class。独立每容器runtime data经安全JSON/HTML编码，六shape和waveform色/梯度在data传给原生helper。
- 新media/native-waveform/{player.js,player.css,player.d.ts,extract.py,README.md,THIRD-PARTY-NOTICES.txt}。从参考playlist/view.js第4–1623行(按marker)提colord/ArrayPress WaveformPlayer/WordPress utils，去WP interactivity与window.WaveformPlayer赋值，导出initWaveformPlayer。编辑器import ESM；C#AudioPlaylistAssets嵌同文件，仅换末export并在私有IIFE接Core/playlist.js，按请求一次CSS/JS，preview不排。原生JS/CSS分别SHA256 89d22c5483834034d886afa9dd0d80776f6af8f64da8375c7d5a2b58b83d3478 / 7381ded6525cac9aa42bae9a93df55aa6fff95c0bac6fa1edd618862819fe3f5，复生不变。目录共约122KB，不依赖artifacts构建。
- 原生播放器实际fetch音频/Web Audio解码；失败沿原生placeholder，不拿它冒充分析结果。访客adapter切轨销毁旧player，ended含代次/连接守卫，尾轨回首；MutationObserver插入初始化，移动保留，删除销毁，多实例隔离。**适配器DOM测试用可控原生窄handle，不是实际浏览器/Web Audio已验**；重复脚本注入/客户端导航及更完整seek读屏语义留最终真实宿主核对。
- 原生库/colord两MIT原文通过官方GitHub API取出，WordPress GPL从只读容器license.txt复制，归属和完整许可随THIRD-PARTY-NOTICES嵌程序集/打包。只读API非Git；本批无外部Git。ESLint/Prettier只排除原样vendor player.js/css，根自有TS和两自有CSS仍lint。
- audio叶子audio.ts/AudioUrlButton/AudioControls/AudioSettingsPanel/css；playlist叶子父子view/PlaylistTools/PlaylistPanel/media/playlist helpers。已真实默认createCanvas+BlockTools+BlockPanel测；入口索引、segments、dedicated attrs、支持面板和toolbar媒体对齐由root接线。六toggle/六shape/色渐变/排序/说明/快照文字、本地历史、锁/绑定/readonly、删除/选区变化迟到均覆盖。父控件暴露给子/contentOnly/reusable继续E037/E039，不宣称全共享模式已等价。
- root files.ts扩单audio上传caption(保绑定/选区)、多audio原生drop自动playlist/track，media/audio.ts统一Unknown与duration/artwork快照并清audio.svg占位。上传完成按UUID/type/旧preview/media/绑定/readonly/destroy守卫，旧响应不改后来换的资源。blocks.ts单/多audio→playlist按序与首caption；单track反向仅common/spacing，不漏父color/font/border；多track不能反向。真实toolbar转换、对齐wide/full→None、SiblingSelection、drop上传乱序、保存重开均过。
- AudioPlaylistTransfer + HtmlBlockConverter接原生audio HTML、[audio] shortcode、playlist figure/ol与动态selfclosing tracks；除运行态blob，不输出playerdata。Contextual样式+id/media、URL映射保unknown/future与wide/full和authored class。WxrExporter RenderAsync media-only audio先批量ForIds，递归传同map，不逐audio查询；只导post时音频与封面合计2次media_files SQL。私有WXR既有RemapMediaIds处理media可复用。
- **最终本批检查**：AudioPlaylistTests一个Site/Fact精确1/1（6.149s整体，不是DB延迟）；前端8文件105唯一检查=audio/playlist/visitor三集中3+文件/schema/codec52+旧转换50；workspace含samples types0、23TS ESLint0、后补对齐两TS lint0、2自有CSS0；相关Release0warning、10C#定向format verify0。原始未保存失败有caption直渲染、shortcode CA1861及测试request-scope队列设施，修后过；schema误增none的失败原log保存audio-playlist-alignment-contract-failure.log。
- 证据artifacts/editor-next-query-source/audio-playlist-observations.json；最终audio-playlist-{core-build,transfer-build,scene-build,scene-test,editor-final,shared-regression,transform-regression,workspace-types,eslint,alignment-lint,i18n,root-format-verify}.log；叶子audio-block-editor-*/playlist-editor-*/playlist-runtime-*。最新公共/私有WXR新增wide/full/custom class往返仍1/1过。

## 原修复队列（发现核对结束后再恢复）

- 不重复全模块发现。E001–E045已冻结；只沿已记录问题和依赖修复。**先核原生URL轨道**：JS55162–55185 id=media.id||media.url，但track schema number、PHP需非空id。可以在加载原生wp.blocks的只读页面内存中调用createBlock→serialize→parse验证，不添加到编辑器、不触发共享WP autosave写入；不能只源码猜成WP bug。无浏览器/内存重放证据前保E019进行中。
- 音频媒体依赖还欠普通媒体库/选择器真实音频预览、经典上传默认描述（admin-media.php313–345实际上写post_content即Description，不是Caption），完整native格式/标签边界、WXR自动提封面与独立附件导入顺序/去重。不要因一站false下载WXR过就说实际下载封面无重复。
- 原生目录wp-final-entries有audio/playlist/track metadata/CSS/PHP。block-library.js audio6700–7044，playlist55152–55896、track55991–56225。原生多audio→playlist只保轨id/src/blob/文件名标题，单轨反向复制父通用属性但style仅spacing。track文本编辑不PATCH附件。
- 之后E005余accordion/details/file/shortcode/tabs，沿已冻结原生证据一次性修；shared E037/E039和DOM/i18n设施欠项统一批处理，最后才正式前端/SDK包与全部Debug/Release/CLI/宿主/主题/窄屏验收。

## 历史按需索引

- [社交与音频媒体基础完整接续归档](context-archive-social-and-audio-media-2026-11-06.md)：社交49图形/48变体/logos历史/追加器、SDK默认段落；ATL7.19.0安全输入预算/6真实音频/独立封面、回滚跟踪修复、媒体串行写队列及全部日志。
- [此前归档](context-archive-before-social-2026-11-06.md)：评论本人待审/孤儿/两库10万矩阵、日期/周/数学/图标/RSS；只按需rg标题再读小段。
