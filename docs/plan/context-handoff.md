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

- 最新前置提交 **cc0b9fde**（在f586d3f4之后）：SDK ContentCursor(DateTimeOffset PublishedAt,long Id)与ContentQuery.PublishedBeforeCursor/PublishedAfterCursor/PrivateAuthorId已实现，20个PublicAPI符号同步；ContentStore.BuildRows下推条件、QueryKey含两个tuple及private author，full/outline共用。仅pub/scheduled且applyStatuses才直接发布时间列，其余用PublishedAt??CreatedAt；游标不改Order，旧PublishedBefore仍<=，PrivateAuthor只限private不排其他状态。**ContentStoreTests原查询Fact+79行、1/1 Release0警告**，覆盖同刻ID/跨日/边界/不含anchor/排序/CreatedAt回退/真实用户private与public/outline/缓存交叉回读；3个C#whitespace verify与Content、Blocks Release0警告通过。无新Fact、无frontend或区块入口改动；docs45/32/freeze新latestDevelopmentScope明确blockEntryImplemented=false，仍65核心/12of27/15缺入口。不是导航/标题区块完成。

- 最新产品 **f586d3f4** 查询文章讨论草稿与逐项统一保存；前产品47d4bded访客辅助、d89c1486表单入口、23f5d51d评论计数/链接、b272dc2e阅读时长。源码 **65核心**，E019 **12/27入口已接通、15个无入口**；14组已修待统一验/31组未完。表单记录内功能残项已接通，partialComponents状态改implemented-pending-unified-host-acceptance，整组E019仍inProgress。历史44/42/7/45不改。fullProductAcceptance/servedAssetsRebuilt=false，未完整门禁/正式资产/浏览器新验收。
- 工作区仅用户doc33、AGENTS/CLAUDE、被拒删cache；无其他未提交产品改动。子代理completed，全部exec已terminal，无运行宿主/浏览器。handoff另提交后直接下一批，goal active，不等用户。
- **本批验证**：7唯一前端文件76项（app/related-discussions新单场景、旧form/mount/navigation-overlays/bindings/image-bindings/site-identity）；最终tsc、16所改TS ESLint通过；3 C# whitespace verify通过、Blocks及Content.Tests依赖Release0warnings，后端同一个Form整站场景1/1。7键编译**4304资源**。不把前批129项/其他整站场景当本次重跑。一个旧后端场景扩验证，不堆新Fact。
- **RelatedDiscussions**私有store：按type:id播种鉴权owner快照(id/type/title/version/open/editable)，pending/read/write/discard/selected save/reload/subscribe/dispose。较旧preview不回退已保存基线，dirty保原并发version；PUT只有{commentsOpen,version}，SDK apiFetch自动JSON编码，**不能再JSON.stringify body**。部分成功只清成功项，失败保草稿；冲突重读最新version且保本地选择；保存中undo保新待存值；权限/能力false可丢弃和撤回基线，禁止新增写与save网络请求。
- **跨画布当前文章**：PostDiscussionEditor新增optional contentId和changes EventTarget。主mount提供当前post端口；Canvas暴露discussion，overlay仅向queryDiscussion传root端口，普通无query表单不误用外层。FieldEdit target discussion写discussion??queryDiscussion；target relatedDiscussion写RelatedDiscussions，isFieldEditOnly不标正文dirty。query same id/type走原post而非另开related；changes双向同步，防一篇文章两个version草稿。
- **统一保存**：Related hook useLayoutEffect订阅；Header/快捷键/发布动作/离开警告纳入related。SiteChangesPanel按ref默认勾选、可排除/丢弃，冲突显示保选择重读；先相关entity再当前post，overlays.busy协调既有保存；未选related不偷偷保存，取消review不丢。overlay共享root.related，Root销毁才dispose。新真实挂载场景已验partial/retry/409/排除/取消/保存中undo/current-owner跨Canvas/无权限/绑定/离开提醒与无runtime正文。
- C#Preview临时markers **data-np-comment-owner/type/version/title/editable/comments-open/comments-supported**；editable经每owner IContentAuthorizer.CanAsync(Edit)，id0/unsupported false。后台实证admin和author自己的/他人editable、标题属性转义、真实bool-only PUT保body/title/author/terms/format、新version、403、409/412、WXR不含markers。HTTP修改后测试直写必须新scope，勿用旧EF跟踪种子版本；这是fixture scope，不改生产。
- **绑定路由修复**：Core form无任何Bindable属性，index第二轮在form且无真实bindable时跳通用BoundBlockView，保Native NodeView的只读示意与讨论警告；未知导入bindings保留/禁写并加npe-bound-block状态class，不注入任意SSR HTML。插件若显式加Bindable仍用原绑定管线。普通BoundBlockView此前已拦submit。
- 前批访客功能保持：ICommenterCookies/CommenterDetails、Routing受保护cookie（HttpOnly/Lax/HTTPS Secure/URL purpose+path/365天TimeProvider服务端过期）；仅匿名approved/pending成功+明确选择才记住，不做认证/审核；损坏/过期忽略。ShowCommentCookiesOptIn默认true贯通SDK/DataJSON/Admin/API，省略保留。Core/Aurora与独立块共用3个comment-form-*片段；真实账号显示名、资料、CSRF POST退出、notes/required、安全回填全有整站证据。SDK正文限制仍20000，未擅改Native65525。
- 一次PowerShell无差别WriteAllText归一SourceMessages.g.cs遇暂时mapped-file锁，文件未变且已LF，随后format/verify和Release测试全绿；以后仅检测到CRLF才写，勿反复重写被编译器映射的生成文件。pnpm PowerShell对数组参数可能合并成单pattern，ESLint请传显式逐文件参数或正确native splat，别把工具参数失败当产品失败。

## 下一批：E019 core/post-navigation-link + core/query-title

- **接续首先按cc0b9fde已落SDK查询继续，不再重设计/重复增加简单PublishedAfter**。尚无两块登记/Renderer/编辑/Transfer。Root本轮先继续PHP/JS规则→核心Renderer/defs/mirror→明确Blocks build→Sol叶子。
- 追加只读源 **artifacts/editor-next-query-source/link-template.php**、**post-template.php**，两项关键事实纠正此前未核实点：**link-template.php1967**明确`(post_date <或> anchor OR (post_date=anchor AND ID <或> anchorId))`，2012按date+ID排序LIMIT1（6.9新增fallback）；1925起登录者可含自己private或有read_private权限的所有private，匿名仅publish。**post-template.php约103**每项`$query->the_post()`切换globalpost，故singular请求里的手动query子nav要按当前item而非外层；非singular请求nav整块空。
- PostNav PHP确认：合法方向且singular时即使无邻居也返回空div；taxonomy非空只按当前文章直接共有term IDs，**IncludeChildren=false**，无term则无邻居。title/linkLabel自定义label放内外；arrow重写format会丢外置label（原生PHP事实，编辑JS仍显示label，按两端区别核）；arrow span在a外、无邻居不能留下箭头。get_adjacent_post_link实际在link-template.php2344起，还需读title hook/空标题与rel/href。可复用原TermReadScope批量，而非每块查body。ISlugPermalinkRouter可在能纯slug路由时结合IContentOutlineStore避免读邻居正文，具体PermalinkFor重载未读，不猜签名。
- Native JS PostNav **60290–60330**已读：RichText tagName=a、identifier label、placeholder Next/Previous或showTitle带冒号空格、withoutInteractiveFormatting=true，**不根据linkLabel改编辑外观**；showTitle时另一个a href=#post-navigation-pseudo-link显示An example title并preventDefault。previous箭头span没有aria-hidden（next有）；高级taxonomy Select publicQueryable过滤，不造数据源。ToolsPanel resetAll仅showTitle=false/linkLabel=false/arrow=none，**不清taxonomy/label**。variations60334+尚需读完，已见name post-previous。
- QueryTitle还有两个冻结变体截图152/173未view。Native JS **66558–66658**读取templateSlug猜category/tag/customtax/author，具体term/user取label；没有模板上下文的普通文章显示generic ArchiveType/Name。post-type label来自context.query.postType或当前编辑器postType；**type post-type不可漏**。不要误复用FluidPageRenderer.DocumentTitle（603+会带站点名）。Native get_the_archive_title精确prefix/HTML/date规则尚未复制general-template.php，继续root只读cp并核。
- 注意命令输出控制：每次至多约80代码行，长bundle精确行范围，避免一调用拼200+行被工具截断；rg --files匹配文件名时不要被目录NetPress.Content.Tests中的Content误中。读路径先rg确认，Python显式UTF8。归一LF只在含CRLF时写，避免映射文件锁。

- 尚无这两块产品改动。root已view冻结原生008 **024-native-gap-02-post-navigation-link-dd77e506-inserted.png**、**131-native-gap-08-query-title-dd77e506-inserted.png**。同目录152/173为query-title其它变体，先view再做对应UI。原生postNav截图：上一篇/下一篇切换、Settings/Styles tabs、显示标题toggle、箭头none/arrow/chevron，画布灰色上一步/下一步只读外壳可编辑label需读JS；QueryTitle截图：ArchiveType:Name H1，工具栏H级/宽度/文字对齐，showPrefix设置，tabs。
- Root只读docker cp **artifacts/editor-next-query-source/{post-navigation-link.php,json,query-title.php,json}**。JS cached block-library.js **60024–60470** postNav，**66468–67030** queryTitle；需要精读edit/variations/native label行为，别凭PHP当编辑预览。
- postNav metadata：type string默认**next**、label string rolecontent、showTitle false、linkLabel false、arrow none、taxonomy空；usespostType。支持anchor/htmlfalse/reusablefalse/color link；字体含writingMode、无spacing/border metadata。PHP仅singular/合法next|previous输出；label kses，showTitle/linkLabel决定prefix在链接内外，arrow none/→←/»«；需读完整PHP开头与结尾和get_adjacent_post helper再定SQL。注意箭头重写format可能与label外置组合有Native两端差异，未实证，不猜。
- queryTitle metadata：type无默认、level number1、levelOptions数组、showPrefix true、showSearchTerm true、usesquery；anchor/宽幅全幅/通用color gradient/spacing/字体/border，无link元素。PHP支持 **archive/search/post-type**（不可漏第三变体）；空type或对应请求不符空，type post-type用query.postType或currentposttype的singular label，showPrefix决定Post Type:标签。Archive来自get_the_archive_title（去prefix可选）、Search显示Search results或包含安全查询词；level0 p，否则hN，legacytextAlign；type未知及不合法level边界要按实际JS/PHP可达模型核，别无意丢公开配置。
- Terra navigation_title_mapping已completed：**SDK ContentQuery.cs原有PublishedBefore、TermFilters、ExcludeIds、排序/分页max200；现在已补两个时间/ID游标和PrivateAuthorId（cc0b9fde），仍无邻接专用API；IContentStore.cs29–42仅Get/Query。先核原生相同日期行为再决定是否新增SDK对称After/邻接契约，别把任意tie-id当Native。
- **IRequestContext.cs12–48**提供Route/Term/Author/Date/IsSearch等，QueryBlocks.cs76–100/411–467有请求继承和PostData（后者会按ID GetAsync）；RenderHooks.cs25–34 Title是完整请求标题（可能带站点名），未见archive专用hook。不能误复用完整DocumentTitle充当区块标题。旧Transfer没有这两块具名处理。归档preview模型与标题formatter未核实，root继续定位，不把Terra未找到当不存在。SDK核心root先落并明确build Blocks后再派Sol UI/后端叶子。
- 原生共享wp-reference-wordpress-1只读，root可docker cp，不在容器bootstrap写DB。本批新增ignored artifact仅4个PHP/JSON小源，无大图新采集。原form源仍artifacts/post-comments-source（PHP/JSON/CSS/comment-template），需要时不重拷。

## 已完成核心的易错边界

- 评论计数/链接复用现ICommentStore.CountsAsync，无需新批量SDK；同Run memo、query页一次approved聚合、不取body。count裸数字、关闭仍显示；link Preview忽略open且无文伪链接，Visitor遵循type/open/autoClose并安全title hook+读屏span/N0复数。SDK CommentRules strict deadline/decimal ticks防大天数溢出，投稿/主题/块共用；HTTP审核1→2/删除2→1缓存刷新已实证，数据库generation兜底。原生互转只迁移目标支持白名单（textAlign/bg/fontSize/class/metadata），一undo；link无textColor/gradient。
- 阅读时长slug post-time-to-read，time/words两变体，range默认true/rate189；NativeWordCount区分JS/PHP数字/FEFF/NEL/entity/blank差异，22组*3*2=132独立native fixture在tests/NetPress.Content.Tests/Fixtures/wordpress-wordcount.json。按作者保存markup投影，不执行dynamic/bindings，不用PublishedBlocks过滤；PostReadingScope按Content对象引用隔离同ID draft与stored query。Visitor遵循bodypage/more/noTeaser/password，分页导航不计。
- post-terms只读取已保存关系，不造Draft.Terms；contentVersion客户端刷新不送server。绑定值仅Preview显式Bindable并按owner，previewKey绑定保rootID。批量terms/authors接口已有，不重复新增。作者简介draft.authorId null/omitted沿saved（新文本人），非null换他人需EditOthers；不能恢复HasAuthorId清空语义。
- E041 embed importer目前丢figcaption，影响reading count，已记录不要宣称导入caption支持。共享NumberControl拖动/Shift/required空值/分数提交仍待集中修；E037/E039共享typography/supports仍未关。
- 启动配置.claude/launch.json。先rg --files定位再读，别猜文件路径；忽略artifacts需--no-ignore。PowerShell cwd变化需对应相对路径；Pythonread/write显式UTF8，stdout PYTHONIOENCODING=utf-8。原生bundle只精确范围/限列，避免几百KB输出。format日志写artifact再tail，所改C#先LF。API build不包含Blocks，明确build Blocks。
