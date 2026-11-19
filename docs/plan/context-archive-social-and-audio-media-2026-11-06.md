# 社交链接与音频媒体基础接续归档（2026-11-06）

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
