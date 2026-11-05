# NetPress 当前接续记录（2026-11-06）

## 持续目标与不可丢的约束

- Goal active/unlimited：自动接续所有仓库内总计划，不等用户提醒，不搞定时；npm暂缓，不push。当前分支week4-editor，G:/Development/Project/NetPress。
- **整模块集中发现记录→冻结→集中修复→最后统一全测**。编辑器E001–E045已冻结：docs/plan/45-editor-issue-audit.html与editor-discovery-freeze.json。开发只compile/types/lint/受影响场景；全量前端、Debug/Release、format-all、正式JS/SDK资产、真实Chromium/宿主CLI/访客/窄屏留整轮修复冻结后。
- 开始先读agent.md。root亲自架构/SDK/存储/内核/主题/安全/跨系统核心，核心编译后才派叶子；Terra只读gpt-6.1-terra，Sol实现gpt-6.1-sol high，fork none、显式model、文件单写者、最多两轮返修。子代理当前均完成。
- 中文XML；TimeProvider，禁UtcNow；模块仅SDK；SDK公开符号同步PublicAPI.Unshipped；JSON DTO set；新测试一Site一Fact，尽量累计独立Check后集中断言。
- **保护用户docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md及client/npui/icons/wp-icons/__pycache__/，不stage/delete**。artifacts批量删除与该cache删除曾被自动审批拒绝并告知，不重试/绕过。
- Git外网每命令先proxy http://127.0.0.1:10886，不改全局/remote；NuGet早前曾需单命令清HTTP_PROXY/HTTPS_PROXY/ALL_PROXY并NO_PROXY=*，不禁audit。
- 共享wp-reference-wordpress-1 / wp-reference-db-1只读。root可docker cp出、纯PHP无WP bootstrap、字面量SELECT；不写共享站。原生007等冻结页面证据复用，不重新整巡检。
- 用户批准两例：手机图片链接保可用输入宽度；删除当前导航覆盖层返回原文章/保引用。其他不确定原生行为先核实，不凭源码猜测当已测。
- 无主动压缩工具，不宣称手动压缩成功。本摘要已收拢，旧详细记录见下方归档；后续更新当前摘要，勿反复全量复制/加载历史。
- 工具：中文commentary≤60秒；rg --files先定位，不猜文件名；PS rg目录+glob，不用含*路径。pnpm.cmd多文件显式参数。MTP精确class筛选，0tests不算通过。bounded读取约80行，避免多段HTML/巨SVG把输出截断。外部Git/发布/删除仅root。

## 当前实际状态

- **最新产品91a85193（48文件）**：音频标签/亚秒时长/独立封面、批量读取、SDK/API/媒体UI/普通表单、自动保存串行化与回滚后连续上传修复。后端4场景、前端22检查、types/lint及15C#定向format通过；接续摘要提交随后。前一产品d47abed0（46文件）社交父子与默认段落；2e87402c摘要。更早ed857ff6 RSS、评论c6de7d97/0a15aa84/a3bd7da3、本人待审6d5b8a82、13评论块42737551。
- **91核心登记，E019入口26/27，余playlist一个**。E005另六accordion/audio/details/file/shortcode/tabs，playlist转换依赖audio。**14组已修待统一验/31组未完**，E019仍inProgress；fullProductAcceptance/servedAssetsRebuilt=false。总项目未完成。
- docs32/45/freeze已同步，逐项核对发现inventory/issues与HEAD旧版相同。无正式JS资产、新host/browser或完整门禁；SDK新增C#公开符号35条及TS MediaArtwork/Choice，未重新打包，留最终统一验收。当前4727译项。
- 当前工作区应仅保护files/cache脏，产品已提交；没有本轮新数据库容器或宿主进程。不要为了状态复核重复全测/重跑旧评论性能矩阵。
- **检查设施残项**：旧blocks-dom.test.ts SAMPLES完整性曾失败，RSS阶段28样本vs74参与定义（历史计数，本批未重跑该旧检查）；全量i18n extract漏旧动态键并产生CommentsBlock.前缀。两批均保HEAD原POT+静态新增增量后compile成功。最终统一验收前集中修，不能说整个前端全过。

## d47abed0 社交链接：完成的专用范围与证据

- CoreBlocks.Social.cs注册parent/child；parent只social-link且可空，example三图标不是默认树；6context、三style、字号/label/newtab/rel/颜色/布局/重置。child默认variation wordpress，未知编辑器Chain/前台Share，切记两种回退不同。source PHP有49资源，JS有48variation（share仅fallback，google仍可选）。
- 单源client/npui/icons/social-icons/{social-icons.json,social-links.css,extract.py,README.md}；脚本只读缓存生成SDK ui/social-icons.g.ts，C#嵌入同JSON后IconSvg投影。49图形全path、Telegram viewBox128/TikTok32、其他24；Tumblr原生多余闭合标签只规范标签，不改path。三输出重新生成hash不变；GPL沿既有WP资源说明。
- SDK export SOCIAL_LINK_SERVICES（name/title/titleKey/icon），WpIcon/hasWpIcon支持social:前缀49资源。**品牌库与189工具栏glyph分开**，后者本批未增；不能把49加到189当同类计数。C#无新SDK公开符号，无新包/数据库迁移。
- 真实父追加器由socialLinksAppenderPlugin→create.ts，使用GROUP_APPEND_EVENT/GroupAppender/QuickInserter。groupInsertAt允许group与social-links且重新校验id/readonly/lock。QuickInserter按当前父content.allowed构建局部目录，global buildCatalog仍隐藏child；完整InserterLibrary原本已有同模式。
- 普通主toolbar只保原生位置：parent flex controls；child服务接通用类型切换菜单service属性+activeBlockVariation，48项，无多余父AddIcon或childEditLink按钮；点击glyph编辑URL。旧BlockToolbar兼容child service菜单。contentOnly专用Text/父控件对子暴露/reusable继续归E037/E039，没宣称共享能力完成。
- **size原生值是完整has-small/normal/large/huge-icon-size，不是short**；C#/Transfer/UI一致，showLabels有has-visible-labels。颜色允许safe hex/preset/named/rgb/hsl/var，单色白名单拒绝复合声明/外部资源，preset var可带fallback。URL/email/#//、原生allowed_protocols、危险href空化和label/rel转义；原始空/0无li，空白原串仍li href空，贴PHP truthiness。
- **logos真实状态流**：canvas/social-colors.ts插件进入logos暂存3背景字段并清空、离开恢复；appendTransaction并入同次history，支持undo/redo，快照不落盘；初始导入规范有editable/destroy guard。保存logos后重开背景null，不能凭空恢复旧背景。不要退成仅CSS隐藏背景（会与访客不一致）。
- SocialLinksTransfer/WxrExporter父保存ul、child动态自闭合；Contextual配置出口会丢仅来自className的变体，root已从静态保存attrs回填className，使header与HTML一致。导入可规范化is-style-logos-only为internal style，测试检查有效样式及其他作者class，不要求别名原始字节重复，防stale class挡住后续切样式。
- 共用schema blocks *白名单含social-links，删除/导入空父不填假子。另发现**按镜像定义顺序空Doc会先生成core/math**；buildSchema现将paragraph登记优先，保证空正文/默认子内容优先段落。旧群组测试保原布局断言，仅改为实际搜索段落，不假定有限常用槽必含它。
- 后端新SocialLinksTests一Site一Fact，49互异图形/4独立原生path hash、48variation、6上下文/样式、API preview/visitor、URL/攻击、安全颜色、无本地正文SQL、cached父、public/private WXR。最终rootRelease0，exe精确class实跑1过1，4.706s是整场景非数据库性能。
- 前端**7文件47唯一checks**：新social集中1，navigation-query-title+post-time-to-read两项，共用群组追加器1，schema/canvas+serialize/json+canvas-content共43（含social时四文件44）。Root追加器与通用48类型菜单、旧input迟到/readonly/删除后undo、logos三字段/历史/保存重开均实际断言。
- 工作区types通过；19TS ESLint，后补schema/群组test两file lint与editor types0；1CSS stylelint；11C# slnx targetedformatverify0，相关Release0warning。原生73键（含49服务）编译4723资源。无额外PG矩阵，没改SQL。
- **证据artifacts/editor-next-query-source/social-links-observations.json**含产品/native源SHA。最终social-scene-{build,test}.log、social-editor-test.log、social-{toolbar,schema,group-appender}-regression.log、social-editor-{workspace-typecheck,typecheck-followup,eslint-final,eslint-followup,stylelint,i18n}.log、social-root-format-verify.log。
- 初始WXR/空Doc失败日志被最终重跑覆盖；manifest的initialObservations是终端事实重建，不冒充完整原始失败日志。新增tests不依赖artifacts输入。

## 本批音频媒体基础：已实施，块本身尚待接线

- root选定并还原ATL `z440.atl.core`7.19.0（MIT），source tag7.19 commit295c539feefea758450d861807ccfc2f11dca249，传递Ude.NetStandard1.2.0；官方NuGet/GitHub源码已核。Git代理10886本轮拒绝连接，先尝试后direct ls-remote成功；raw域名DNS失败，api.github.com blob -NoProxy可用。研究源码缓存audio-parser-research，不能把第三方全局Settings当请求配置改写。
- SDK MediaContentType新增ArtistField/AlbumField/DurationField；MediaItem新增Artist/Album/DurationSeconds/MediaArtwork；ImageCopyMetadata新增Artist/Album init，仍保四项构造与Deconstruct。PublicAPI新增35符号。无数据迁移，标量存已注册Content.Fields，封面用既有FeaturedMediaId，媒体类型启用FeaturedImage。
- AudioMetadataReader仅从上传内存读ATL，不开路径/网络，不启动ffmpeg。关键修复：Track.Duration为四舍五入int秒，必须用DurationMs/1000d。ID3/RIFF/FLAC/Ogg/Vorbis图片/MP4先检查长度、计数和嵌套；4MiB元数据/封面、读量max(1MiB,32倍文件)、25万操作、TimeProvider 3秒预算。不是进程沙箱；复杂APE/ID3章节/压缩加密/MP4章节等保留原件但不解析资料，不声称支持全部原生格式。
- 上传默认标签标题，显式Title优先。新增WAV/FLAC/ADTS/M4A识别/白名单，完整MP4实际hdlr音轨区分音视频（isom也能识别音频）。封面按魔数/尺寸/实际Skia像素探针校验，≤4MiB/16M像素，经过媒体hooks，先写文件再短事务；SHA256复用独立图片，无AttachedTo父关系。可选封面失败/否决继续音频；音频否决回滚新封面/音频全部记录文件。
- **回滚连续上传实测修复**：ContentStore保留跟踪实体，SQLite回滚后可复用ID，导致后续上传冲突。MediaLibrary Upload保存本次前ContentRecord跟踪快照，失败时只分离本次新跟踪内容；不Clear全DbContext。keepFiles仍在Commit前置true，保留提交应答不确定时不误删可能已提交原件的旧策略。
- ForIdsAsync内容批量后只加一次封面join查询，无逐轨Get；6音频集中场景媒体表SQL单个/多个均2。封面删除读取null，删除音频保留可复用封面；缓存不能凭无media:id定向移除就断言漏洞，现有全局DB generation覆盖PublicPageCache/MemoryObjectCache。
- API响应Artist/Album/DurationSeconds/Artwork新DTO用set；PATCH artist/album省略null不改，空串清除，非音频422。SDK TS MediaArtwork/MediaChoice、editor MediaInfo/service、npui Item/Choice所有复制/上传/缓存路径接通。媒体选择器及Razor详情标题后artist/album，仅音频显示，时长只读。Admin普通POST同次Content.Save保存title/description/tags并保授权，支持无description提交的旧表单。
- 前端picker/library共用按附件ID串行metadata队列（含description），防服务器写入乱序；版本/会话/活动项/DOM连接/删除代次隔离，取消未发请求，失败可继续。同ID串行，不同ID不互阻。Math.round秒+h:mm:ss，与Razor一致。
- **最终证据** artifacts/editor-next-query-source/audio-media-observations.json；AudioMediaTests一个Site/Fact，6真实格式/中文/亚秒/封面字节去重/SDK API更新/固定SQL/坏ID3与4容器/封面失败否决/音频否决完整回滚及后续上传/取消/isom。场景1/1（5.433s整个场景，不是DB延迟）；既有Admin MediaLibraryTests扩表单断言3/3（8.234s）。前端picker/library21+service1=22，workspace含samples typecheck/改TS lint通过。4译键compile4727。Release相关零警告；15C#定向format verify退出0（工作区载入通用warning，定向格式通过）。未正式资产/host/browser/全门禁。
- 测试夹具tests/NetPress.Content.Tests/Fixtures/audio：10个原创真实文件+README共56,835字节；由本机FFmpeg一次生成，运行时/测试不依赖FFmpeg。README有生成命令。初始失败日志分别保留audio-scene-test-1.log(整数秒)、audio-scene-rollback-tracking-failure.log(实体跟踪)、audio-admin-scene-initial.log(旧transitive资产未restore)。**新增依赖后顶层项目必须restore**，AdminTests初次--no-restore编译成功但运行缺ATL；已带audit还原该项目再构建3/3过。
- 下一批不要重跑以上全部检查；沿冻结E005 audio/E019 playlist继续核心注册/SSR/转移/播放器和编辑叶子，核心编译后才派Sol。新问题只追加该模块已冻结差异的修复细节，不重复全编辑器发现。

## 直接下一项：audio块、playlist/playlist-track及播放器

- 仍91核心、E019入口26/27；E005六块未因媒体基础关闭。下一步root实现audio和playlist/playlist-track服务端契约与transfer，编译后Sol编辑叶子；音频metadata依赖已完成，不再重新挑库/读整份旧媒体探查。普通媒体真实预览、经典音频默认描述、完整原生音频格式边界仍需接线核对，不把基础完成等同整块完成。
- 原生缓存artifacts/editor-next-query-source/wp-final-entries含audio/playlist/playlist-track metadata/CSS/JS/PHP；总JS artifacts/wp-source/wp-includes/js/dist/block-library.js：55152上下文、55160媒体映射、55393标题排序、55542添加、55572六toggle(tracklist/images/artists/numbers/length true，play-button-on-cover false)、55718波形颜色/shape bars/reset、55765视图、55823保存figure/ol/caption无player、55860 transforms。playlist/view.js1625–1774播放/暂停/切换/ended下一首，波形需真实Web Audio，不伪造数据。
- audio JS6700–6912/6990–7013：上传/库/URL(可升级embed)、选中替换/重置，autoplay/loop默认false、preload默认浏览器，reset到undefined；原生controls、未选中inert、caption。save figure/audio controls+非空figcaption。audio block.json无显式默认；anchor/align/spacing/clientNavigation。单audio文件/shortcode→audio，多audio→playlist，单track playlist→audio。
- playlist不依赖audio块即可播放，但合并/反向转换依赖audio。track标题/artist/album编辑仅改块attrs，不能写媒体资料。原生媒体map id=media.id||media.url，但track number schema/PHP必须id；未知URL真实行为未独立证明，不宣称已可用或WP bug，不造无支撑入口。统一browser phase之前如必要只读纯JS/PHP重放归一化。
- 新SDK读字段root已核字段验证需注册。公开WXR常规_netpress_fields保留已声明字段、特色图片映射已有；仍要对audio/playlist的公私转移和封面导入顺序实际测，避免自动提封面与WXR附件造成重复。不要先宣称已验证迁移。
## 历史按需索引

- [此前完整接续归档](context-archive-before-social-2026-11-06.md)：评论线程/本人待审/原生孤儿/PG500、日期/周归档/数学/内容图标、RSS详细契约及全部证据路径。优先rg该文件标题再小段读取，不全加载。
- RSS ed857ff6：internal RssFeedReader安全HTTP/缓存12h/2MiB/10s/5redirect/XML64层32768节点/100快照、RssBlock/编辑态/SSR/公私WXR，前后各1聚合；资源当时4650、当前4723。权威rss-block-observations.json与产品代码。
- 评论c6de7d97等：两库100k/4096链/500定位已过；PG通过target_owners MATERIALIZED修真实timeout，原指标不是p95/极限。SDK默认root/orphans/ownpending策略不要互混。模板4102行仍受10万步预算，失败边界已记录，不当成功。最终回归再查归档与tests，不重跑整套替代新工作。
- 原始全量发现/45项定义与基线hash留在45台账/freeze；14/31状态需代码+证据证明才变，不能因入口接线而关闭共享问题或整个goal。
