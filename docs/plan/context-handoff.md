# NetPress 当前接续记录（2026-11-05）

## 用户约束与执行方式

- Goal active：连续完成仓库内总计划，自动接下一项，不定时、不等用户提醒；npm暂缓，不push。主工作区G:/Development/Project/NetPress，week4-editor，以当前git为准。
- 用户要求整个模块集中发现并冻结文档→集中修复→最后统一完整测试。块编辑器已冻结E001–E045，docs/plan/45-editor-issue-audit.html与editor-discovery-freeze.json为准。开发仅编译/类型/受影响定向场景；整批冻结才全前端、Debug/Release、format-all、正式资产重建及Chromium/宿主CLI访客验收，不每修一个块重跑整套。
- 先读agent.md：主会话架构/SDK/存储/主题/跨模块核心实施，核心明确build Blocks后派叶子；Terra gpt-6.1-terra只读；Sol gpt-6.1-sol high独立文件，最多返修2轮。子代理fork none、显式model。主会话独占提交/删除/外部调用。中文XML、TimeProvider、模块仅SDK、公开API同步Unshipped、JSON DTO set、一个站点一条场景。
- 保留用户docs/plan/33-collaboration.html和未跟踪AGENTS.md/CLAUDE.md，禁止stage。外部Git先per-command HTTP代理http://127.0.0.1:10886，不动global config。
- 两项批准WP例外：手机图片链接保可用输入宽度；删除当前导航覆盖层后返回原文章并保留引用。
- artifacts批量删除及client/npui/icons/wp-icons/__pycache__/删除曾被自动审批拒绝（blocked by policy），已告知用户。缓存仍未跟踪，不能用其它工具绕过拒绝，不重试。未来import extract.py设sys.dont_write_bytecode=True。
- 无主动压缩工具，不声称已手动压缩；此记录已收拢为当前坐标，历史细节可按git查看，系统压缩后继续。

## 当前产品与验收

- 最新产品 **a0679b56**（37文件）：文章导航与查询标题两个专用块已完成实现并通过局部场景。前置cc0b9fde游标，前产品f586d3f4讨论草稿。当前**67核心/E019接通14of27/剩13无入口**，14组已修待统一验/31组未完不变；E019仍inProgress。docs45/32/freeze已更新，live首段旧59已改67；历史发现44/42/7/45不改。fullProductAcceptance/servedAssetsRebuilt=false，不把入口接通当最终等价。
- 产品提交后仅用户doc33、AGENTS/CLAUDE和被拒删cache；无未提交产品。此handoff另提交；代理completed、exec terminal，无宿主/浏览器。goal保持active自动下一批，无阻塞。
- 本批前端navigation-query-title+post-time-to-read **2唯一文件2项**；root修正Native previous先/next default后后复跑新场景1/1。tsc、10个所改TS ESLint通过。后端新PostNavigationQueryTitleTests **一个Fact一个站点**+既有CoreBlockDefinitionTests，共2唯一场景；root最后新Fact1/1（6.9s）通过。覆盖真实HTTP/同日ID/首尾/directterm/private/outline零正文/%date/同树memo/当前query快照优先、三标题/格式归档/中英ItemLabel回退与4块WXR。14个C# whitespace verify、相关Release0警告。全前端/Debug/Release全门禁/正式资产/新浏览器保存重开与窄屏统一验收未跑，仍按整批冻结后执行。
- **62新键编译4366资源/WP图标171**（next/previous/title精确原生）。POT必须带真实TS/TSX出处，RenderScript按出处筛选！本批已修正62出处，client/i18n/src/source.ts新增38前端键；只写CoreBlocks.cs会漏页面中文回退。正式UI生成仍输出artifact，不覆盖src/NetPress.UI旧表。

## 本批核心契约与踩坑

- SDK ContentTypeDefinition.ItemLabel默认空→Label回退、Builder.ItemLabel、PublicAPI3符号；PostsPlugin新PostsPlugin.PostSingular/PageSingular，REST类型响应itemLabel翻译。不要复用BlockEditorPage.Post/Page裸键：旧键有msgctxt“内容单项”，已实测英文返回键名并修复。
- PostNavigationLinkBlock/ReadScope：只有singular且type next|previous，默认next，无邻居仍空div。当前Content快照优先外层request，query项正确；严格date+ID排序，匿名publish、登录本人private、有read_private/system全部private；taxonomy只直接共有IDs、IncludeChildren=false、无term无neighbor，复用PostTermsReadScope批量关系。attachment previous有parent则取parent。
- 纯slug且不需日期走IContentOutlineStore零正文，日期/复杂路由走完整实体；title插入%date时罕见补Get。perRun按ID/type/date/parent/direction/tax/attachment/dateNeed memo，重复同nav一次outline；cache tags含type/terms/neighbor，ContainsQuery含两块。label sanitize、titlehook按纯文本转义、%title/%date、rel prev/next、空标题fallback。NativePHP箭头覆盖format会丢外置customlabel，Editor仍显示label，保两端区别。
- NodeView标签RichText a禁交互格式/脚注/math；showTitle prefix尾space+只读示例标题伪链接，linkLabel不改编辑DOM。Settings/Styles、showTitle/linkLabel、none/arrow/chevron、逐项/全reset保label/taxonomy，高级taxonomy只当前type关联isPublic（/types已有，不额外fetch /taxonomies）。变体previous先/next default后；箭头np-block-post-navigation-link__arrow-* is-arrow-*，无DOM额外space、CSS1ch逻辑margin、RTL非chevron翻转。
- QueryTitleBlock archive/search/post-type三变体仅inserter，type无default；level1/0p、levelOptions、宽度/文字对齐，标题只读，对应toggle及reset true。Preview归档/搜索为Native示意，posttype用当前query/type单数名。Visitor missingtype/已知type请求不符空；未知非空type沿NativePHP在archive/search有标题、singular空heading，Editor warning，不擅改未知全部空。归档category/tag/customtaxonomy singular/author/date/siteLocale/type plural/九种post-format无prefix；实体/search安全编码。两块textAlign需手工加has-text-align-*，Wrapper不会自动做。
- Transfer PostNavigationTransfer及Converter/WxrExporter dynamic分支保未知attrs/metadata/bindings/通用外观，只存配置不存runtime；taxonomy tag↔post_tag/post-format↔post_format可逆映射。
- 尚待集中受影响验收：真实日期固定链接配置回退、空邻居标题、特殊字符URL、真实query嵌套浏览器、共享E037/E039排版/写字方向。已实现不等于这些边界都已浏览器实测。

## 下一批入口

- 沿冻结E019继续 **core/avatar + core/loginout** 身份相关块；先复用冻结008截图/cached JS/PHP核精确规则与现SDK用户/头像/认证表单能力，root核心→明确build Blocks→Sol叶子。这是冻结修复前置，不重跑整个模块发现。
- 剩余13无入口：archives/avatar/breadcrumbs/calendar/comments/icon/latest-comments/loginout/math/playlist/rss/search/social-links。E005 accordion/audio/details/file/shortcode/tabs另外仍待，不漏。
- 本批只读源/日志 **artifacts/editor-next-query-source/**：post-navigation-link.php/json/css、query-title.php/json、link-template.php、post-template.php、general-template.php。cached block-library.js postnav60024–60470、querytitle66468–66996。link-template.php1967/2012明确date+ID，2344+ helper；post-template.php逐项the_post切globalpost。冻结008 root已view024导航/131archive/152search/173posttype。后续截图先rg定位，不重采。
- 下一批已开始只读前置：root复制avatar.php/json与loginout.php/json至artifacts/editor-next-query-source，已view冻结 **wordpress-007/017-native-gap-03-avatar-7e55c84a-inserted.png** 与 **164-native-gap-13-loginout-7e55c84a-inserted.png**（不是008）。尚无这两块产品改动。Terra identity_blocks_sdk_mapping completed。
- 原生Avatar JS5741–6192，metadata5750，hooks5827，user-control5902，edit5958。attrs userId:number可缺、size:number96、isLink false、linkTarget_self；usespostType/postId/commentId；align普通left/center/right、不wide；spacing，border落**img**（skipSerialization），duotone落img，无text/bg/typography。Range min来自avatar尺寸首项（默认24），max末项*2.5（默认240）；用户Combobox作者query view/per_page100/name搜索300ms，空userId跟文章作者；reset size96/linkfalse/target_self/userIdundefined。PHP commentId优先，即使显式userId也取评论；非comment显式userId→post作者→author query，空authorID全空；author链接到作者归档，comment链接到作者网址，blank带不同读屏说明；visitor失配/关闭头像具体get_avatar行为还需核。
- 原生Loginout JS41493–41642，edit41502，metadata41576。attrs displayLoginAsForm=false、redirectToCurrent=true；Settings/Styles，两toggle及reset。**编辑画布始终logged-in+只读Log out伪链接#login-pseudo-link，即使表单开关true也不预览登录表单**。Visitor已登录显示登出，匿名可登录链接或wp_login_form；PHP内嵌表单wp_login_form默认当前URL，不使用redirectToCurrent开关，而链接按开关传currentURL或空。metadata background/gradient/link颜色、无text色，字体/spacing/border；不要误给align。
- 现能力坐标：SDK IUserDirectory.GetAsync/ForIdsAsync（Users/User.cs301+）、User.AvatarMediaId36、IMediaLibrary.GetAsync（Media.cs412+），PostAuthorReadScope（PostAuthorBiographyBlock.cs44+）及ContentViewFactory178+批量media头像。**Terra未找到Gravatar、默认/强制默认头像提供器或内嵌登录Renderer**，不是不经核对就断言不存在。SDK IFormRegistry在Themes/Themes.cs179+，Theming/ServiceCollectionExtensions.cs149登记login/account/login与logout/account/logout；CommentFormIdentity.cs35–41取当前用户、logout action/method，core/parts/comment-form-notes.liquid4真实CSRF POST logout；CommentFormRenderer.cs84登录returnUrl编码。Root已抽核这些事实。后续先确定是否需要SDK账号表单renderer/头像投影，不在Blocks引用Theming，也不把POST登出变不安全GET。
- Cursor cc0b9fde已完：ContentCursor(date,id)、Before/AfterCursor、PrivateAuthorId仅限制private，BuildRows/QueryKey/full+outline共用；pub/scheduled时直接PublishedAt保索引，其余PublishedAt??CreatedAt。旧Before仍<=、scheduler不变，原查询Fact+79行已通过，不重复设计简单After/邻接新SDK。
- 实用：先rg --files找路径，PowerShell给rg目录+--glob，不把路径*当glob；ignored artifacts加--no-ignore；单次≤80代码行。ESLint显式参数，pnpm数组经.cmd曾合成单glob；cwd client/editor不再带client/editor前缀。SourceMessages只检测有CRLF才归一，避免映射锁。format --include所改，不format全仓。i18n compile加--ui-output artifacts/i18n-<batch>/NpTextDefaults.g.cs。Python显式UTF8，stdout中文设PYTHONIOENCODING=utf-8；icon import前sys.dont_write_bytecode=True、保JSON顺序indent1，node client/editor/scripts/icons.mjs。

## 前批已完功能必要坐标

- **RelatedDiscussions**私有store：按type:id播种鉴权owner快照(id/type/title/version/open/editable)，pending/read/write/discard/selected save/reload/subscribe/dispose。较旧preview不回退已保存基线，dirty保原并发version；PUT只有{commentsOpen,version}，SDK apiFetch自动JSON编码，**不能再JSON.stringify body**。部分成功只清成功项，失败保草稿；冲突重读最新version且保本地选择；保存中undo保新待存值；权限/能力false可丢弃和撤回基线，禁止新增写与save网络请求。
- **跨画布当前文章**：PostDiscussionEditor新增optional contentId和changes EventTarget。主mount提供当前post端口；Canvas暴露discussion，overlay仅向queryDiscussion传root端口，普通无query表单不误用外层。FieldEdit target discussion写discussion??queryDiscussion；target relatedDiscussion写RelatedDiscussions，isFieldEditOnly不标正文dirty。query same id/type走原post而非另开related；changes双向同步，防一篇文章两个version草稿。
- **统一保存**：Related hook useLayoutEffect订阅；Header/快捷键/发布动作/离开警告纳入related。SiteChangesPanel按ref默认勾选、可排除/丢弃，冲突显示保选择重读；先相关entity再当前post，overlays.busy协调既有保存；未选related不偷偷保存，取消review不丢。overlay共享root.related，Root销毁才dispose。新真实挂载场景已验partial/retry/409/排除/取消/保存中undo/current-owner跨Canvas/无权限/绑定/离开提醒与无runtime正文。
- C#Preview临时markers **data-np-comment-owner/type/version/title/editable/comments-open/comments-supported**；editable经每owner IContentAuthorizer.CanAsync(Edit)，id0/unsupported false。后台实证admin和author自己的/他人editable、标题属性转义、真实bool-only PUT保body/title/author/terms/format、新version、403、409/412、WXR不含markers。HTTP修改后测试直写必须新scope，勿用旧EF跟踪种子版本；这是fixture scope，不改生产。
- **绑定路由修复**：Core form无任何Bindable属性，index第二轮在form且无真实bindable时跳通用BoundBlockView，保Native NodeView的只读示意与讨论警告；未知导入bindings保留/禁写并加npe-bound-block状态class，不注入任意SSR HTML。插件若显式加Bindable仍用原绑定管线。普通BoundBlockView此前已拦submit。
- 前批访客功能保持：ICommenterCookies/CommenterDetails、Routing受保护cookie（HttpOnly/Lax/HTTPS Secure/URL purpose+path/365天TimeProvider服务端过期）；仅匿名approved/pending成功+明确选择才记住，不做认证/审核；损坏/过期忽略。ShowCommentCookiesOptIn默认true贯通SDK/DataJSON/Admin/API，省略保留。Core/Aurora与独立块共用3个comment-form-*片段；真实账号显示名、资料、CSRF POST退出、notes/required、安全回填全有整站证据。SDK正文限制仍20000，未擅改Native65525。
- 一次PowerShell无差别WriteAllText归一SourceMessages.g.cs遇暂时mapped-file锁，文件未变且已LF，随后format/verify和Release测试全绿；以后仅检测到CRLF才写，勿反复重写被编译器映射的生成文件。pnpm PowerShell对数组参数可能合并成单pattern，ESLint请传显式逐文件参数或正确native splat，别把工具参数失败当产品失败。

## 已完成核心的易错边界

- 评论计数/链接复用现ICommentStore.CountsAsync，无需新批量SDK；同Run memo、query页一次approved聚合、不取body。count裸数字、关闭仍显示；link Preview忽略open且无文伪链接，Visitor遵循type/open/autoClose并安全title hook+读屏span/N0复数。SDK CommentRules strict deadline/decimal ticks防大天数溢出，投稿/主题/块共用；HTTP审核1→2/删除2→1缓存刷新已实证，数据库generation兜底。原生互转只迁移目标支持白名单（textAlign/bg/fontSize/class/metadata），一undo；link无textColor/gradient。
- 阅读时长slug post-time-to-read，time/words两变体，range默认true/rate189；NativeWordCount区分JS/PHP数字/FEFF/NEL/entity/blank差异，22组*3*2=132独立native fixture在tests/NetPress.Content.Tests/Fixtures/wordpress-wordcount.json。按作者保存markup投影，不执行dynamic/bindings，不用PublishedBlocks过滤；PostReadingScope按Content对象引用隔离同ID draft与stored query。Visitor遵循bodypage/more/noTeaser/password，分页导航不计。
- post-terms只读取已保存关系，不造Draft.Terms；contentVersion客户端刷新不送server。绑定值仅Preview显式Bindable并按owner，previewKey绑定保rootID。批量terms/authors接口已有，不重复新增。作者简介draft.authorId null/omitted沿saved（新文本人），非null换他人需EditOthers；不能恢复HasAuthorId清空语义。
- E041 embed importer目前丢figcaption，影响reading count，已记录不要宣称导入caption支持。共享NumberControl拖动/Shift/required空值/分数提交仍待集中修；E037/E039共享typography/supports仍未关。
- 启动配置.claude/launch.json。先rg --files定位再读，别猜文件路径；忽略artifacts需--no-ignore。PowerShell cwd变化需对应相对路径；Pythonread/write显式UTF8，stdout PYTHONIOENCODING=utf-8。原生bundle只精确范围/限列，避免几百KB输出。format日志写artifact再tail，所改C#先LF。API build不包含Blocks，明确build Blocks。
