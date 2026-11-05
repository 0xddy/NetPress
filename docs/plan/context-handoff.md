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

- **最新产品d47abed0（46文件）**：社交父子/48服务/49品牌、原生操作、WXR、真实追加器、logos颜色历史及默认段落修复；接续摘要提交随后。前一产品ed857ff6（34文件）RSS；e182fb4c摘要。更早评论c6de7d97/0a15aa84/a3bd7da3、本人待审6d5b8a82、13评论块42737551。
- **91核心登记，E019入口26/27，余playlist一个**。E005另六accordion/audio/details/file/shortcode/tabs，playlist转换依赖audio。**14组已修待统一验/31组未完**，E019仍inProgress；fullProductAcceptance/servedAssetsRebuilt=false。总项目未完成。
- docs32/45/freeze已同步；发现inventory及hash不改。无正式JS资产、新host/browser或完整门禁；本批SDK新TS export未重新打包，留最终统一验收。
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

## 直接下一项：playlist/audio的真实媒体依赖（已定位，未设计或实施）

- 所有编辑器问题已冻结，下一项不是再做发现巡检；沿G19播放列表与E005 audio依赖完成核心。**先root设计SDK/媒体提取/查询/DTO并编译，再Sol叶子UI/集中场景**。不得添加无功能媒体/URL/转换入口。
- 原生缓存artifacts/editor-next-query-source/wp-final-entries/有playlist/audio/playlist-track等metadata/CSS/JS与存在的PHP。总JS artifacts/wp-source/wp-includes/js/dist/block-library.js：playlist55152上下文、55160媒体映射、55393标题排序、55542添加、55572六toggle（tracklist/images/artists/numbers/length true，play-button-on-cover false）、55718波形颜色/shape bars/reset、55765视图、55823保存figure/ol/caption无player、55860 transforms。
- playlist-track元数据55921/编辑56007–56244，无save（56247）；parent只track，track动态PHP缺numeric id空。媒体映射id/src/title/artist/album/length/image；无艺术家/专辑/标题有本地化fallback。playlist/view.js1625–1774同轨play/pause/切换/ended下一首，含waveform-player+Audio API，不要服务器伪造波形。
- **播放本身不依赖audio块；多audio合并/单track反向转换依赖E005 audio**。Native map id=media.id||media.url（55176–55185）但track number schema/PHP必须id，URL轨道真实行为尚未独立证明；不能宣称已可用或已证明WP bug。最后统一验收才做host/browser，必要纯JS/PHP只读原生helper先核实际归一化。
- Terra playlist_media_scan已完成只读定位，以下关键契约root下一步抽样核，不把“未找到”当已证实产品漏洞：
  - SDK src/NetPress.Sdk/Media/Media.cs:57–124 MediaItem无artist/album/duration/art/waveform，也无任意Fields；29–45仅MediaContentType.WithDescription/Map。媒体底层仍是Content.Fields，可扩展但路线**未定**。
  - src/NetPress.Media/MediaLibrary.cs:91–111非seekable逐块缓冲整个文件，超MediaOptions.MaxSize拒绝（MediaOptions.cs:16默认20MiB），再sniff；140/214上传hooks，851–876图像派生。没有既有音频tag提取依赖/ffprobe/ffmpeg。
  - MediaLibrary.cs:244批量内容读，314–350/386/388/634/674详情/删除/编辑路径；title/description经Content.Save、alt/caption直接DB。Edited hook仅图像编辑/还原找到。缓存标签失效尚需root追ContentStore/全局revision/订阅链，**不能直接宣称媒体失效缺失**。
  - src/NetPress.Api/Endpoints/MediaEndpoints.cs:25/52–57 MIME前缀query；164–195 description专用更新有If-Match/version，普通更新/写ETag尚未找到；198–212图像编辑。src/NetPress.Api/Models/ApiModels.cs:220 MediaResponse无Fields，2239 Json source-gen；Models/Mappers.cs:58–68显式拷贝。
  - SDK Media.cs:184/430服务端Ids/ForIdsAsync可批量；384/399 ImageCopyMetadata只有title/alt/caption/description。client/editor-sdk/src/host.ts:47–53 picker可audio MIME但无Ids；client/editor/src/media/service.ts:95/122/176/190/239–249/325–334单ID GET缓存/选择与响应显式复制，客户端批量GET或新增字段保存没找到。
- 下一步先查真实依赖与安全提取方案，若选解析包需官方/NuGet主源核版本/许可/API；尚未添加任何TagLib/ATL依赖，也未决定DTO/字段名。避免凭旧设想直接造SDK。优先复用现有上传大小/图像处理安全边界，保持查询批量与真实媒体能力。

## 历史按需索引

- [此前完整接续归档](context-archive-before-social-2026-11-06.md)：评论线程/本人待审/原生孤儿/PG500、日期/周归档/数学/内容图标、RSS详细契约及全部证据路径。优先rg该文件标题再小段读取，不全加载。
- RSS ed857ff6：internal RssFeedReader安全HTTP/缓存12h/2MiB/10s/5redirect/XML64层32768节点/100快照、RssBlock/编辑态/SSR/公私WXR，前后各1聚合；资源当时4650、当前4723。权威rss-block-observations.json与产品代码。
- 评论c6de7d97等：两库100k/4096链/500定位已过；PG通过target_owners MATERIALIZED修真实timeout，原指标不是p95/极限。SDK默认root/orphans/ownpending策略不要互混。模板4102行仍受10万步预算，失败边界已记录，不当成功。最终回归再查归档与tests，不重跑整套替代新工作。
- 原始全量发现/45项定义与基线hash留在45台账/freeze；14/31状态需代码+证据证明才变，不能因入口接线而关闭共享问题或整个goal。
