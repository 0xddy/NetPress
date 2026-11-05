# NetPress 当前接续记录（2026-11-05）

## 固定约束

- Goal active/unlimited：自动继续所有仓库内总计划，无定时、不等提醒；npm暂缓，不push，不主动complete/pause/blocked。仓库G:/Development/Project/NetPress，分支week4-editor。
- 用户反复要求：**整个模块集中发现并记录→冻结清单→集中修复→最后统一全测**。编辑器E001–E045已冻结，docs/plan/45-editor-issue-audit.html及editor-discovery-freeze.json为准。不重启模块巡检；开发只编译/类型/lint/受影响场景。整批冻结后才完整前端/Debug+Release/format-all/正式JS与SDK资产/Chromium/宿主CLI访客集中验收，不逐块重跑全套。
- 先读agent.md。Root架构/SDK/存储/内核/主题/跨系统核心亲自做，明确build Blocks后派叶子。Terra只读gpt-6.1-terra，Sol gpt-6.1-sol high，fork none/显式model；独立文件单写者，返修≤2轮。提交/删除/外部调用只root。中文XML，TimeProvider，模块仅SDK，PublicAPI同步Unshipped，JSON DTO set，一个站点一条完整场景，不碎测。
- 保护用户docs/plan/33-collaboration.html和未跟踪AGENTS.md/CLAUDE.md，不能stage。外部Git per-command代理http://127.0.0.1:10886，不改global。
- WP容器wp-reference-wordpress-1共享只读；root docker cp可，不bootstrap/写DB。已有冻结截图/源码复用，不反复采成功流程。批准两例外：手机图片链接可用输入宽度；删除当前导航覆盖层回原文且保引用。
- artifacts批量删除和client/npui/icons/wp-icons/__pycache__/删除曾被自动审批拒绝（blocked by policy），已告诉用户；不要重试或换工具绕过。缓存仍未跟踪、不能提交；import extract.py前sys.dont_write_bytecode=True。
- 无主动压缩工具，不声称已手动压缩；本文件收拢当前坐标，系统压缩后继续，不等用户。

## 当前事实

- **最新产品f95b0418：头像区块、上下文样式与用户引用迁移，36文件**。前8ad34f97登录/安全作者查询，a0679b56导航/查询标题，cc0b9fde游标，f586d3f4讨论草稿。当前**69核心/E019入口16of27/余11无入口**；14组已修待统一验/31组未完不变，E019仍inProgress。docs45/32/freeze已同步，历史44/42/7/45不改；fullProductAcceptance/servedAssetsRebuilt=false。
- f95b0418后git仅用户doc33/AGENTS/CLAUDE/被拒删cache；本handoff另提交，无未提交产品。代理全部completed，exec terminal，无宿主/浏览器。goal保持active，无阻塞；前一goal turn和本turn均实际产品进展，不是状态空转。
- 本批前端 **Avatar+preview+site-logo+loginout 4唯一文件14项**，Avatar场景后续retry/精准border类返修单独重跑绿；tsc、8所改TS ESLint、新CSS stylelint。后端**AvatarBlockTests一个Fact一个站点**+Nav/QueryTitle及LoginOut两个受共用helper影响的旧Fact联合3/3绿；CoreBlockDefinitionTests1/1，合计4唯一场景。再补Avatar用户ID远端映射后仅该Fact1/1绿（6.84s）。14所改C#whitespace verify通过；相关Blocks/Transfer/Content.Tests依赖Release0。未新浏览器/PG/全门禁/正式资产，不能冒充完整等价。
- **12新键/4383资源/WP icons173**（comment-author-avatar精确Native），9个前端回退键，POT真实出处已重扫；9键在client/i18n/src/source.ts。不要只给C#出处而漏前端资源；正式UI输出仍artifact，不覆盖src/NetPress.UI默认表。

## 头像已实现契约与本批证据

- **Core/AvatarBlock.cs**：主体优先commentId（Comment快照id匹配则无Get）→显式userId→当前文章/draft/query快照作者→仅缺文章ID时作者归档。缺owner visitor全空；显式失效ID默认图且不误指别人。有效owner即使ShowAvatarsfalse仍div（isLink可空a）；Preview仍默认示意。User自定义媒体优先，按足够分辨率variant；否则secure.gravatar.com/avatar/SHA256?s=size&d=mm&r=g，visitor src+2x srcset，preview直接2xsrc。不在头像HTML暴露邮箱；alt/target/新窗口说明转义，评论网址只http(s)，与WebsiteUrl入库限制一致。
- SDK **BlockContextKeys.CommentId=commentId / Comment=netpress.comment** 两常量，PublicAPI已同步。评论快照和显式userId冲突时评论优先；comment alt/网站来自评论记录，登录评论可用该用户email/媒体。Image边框/圆角及ImageDuotone只落img，outer只spacing/align；源码/画布精准移动生成border类，作者自定义custom-border-color留wrapper。选中img带avatar-N类。
- QueryBlocks.PostTemplate播种AvatarReadScope和共享PostAuthorReadScope；后者新ContainsPageAuthor/ReadPageAsync复用同一ForIds结果，头像媒体页批量，单项/评论/设置perRun memo。Run初始也有AvatarReadScope，ContainsQuery含avatar防静态父缓存，tags含settings/user/media/content。查询/已有快照下不额外读正文。真实600px PNG证明48→150px、96→150px/192retina→300px派生图；用户+媒体bulk计数、HTTP用户/讨论设置刷新已核。
- **WordPressAvatarHash**原始email先PHPtruthiness（null/空/'0'不hash），再ASCII trim（不去NBSP/换页符）和仅ASCII大小写+UTF8 SHA256。空白非空原串trim空后仍hash空串，' 0 'hash0。root用共享WP容器纯PHP CLI独立执行、无bootstrap/DB/容器写；10条Fixture在tests/NetPress.Content.Tests/Fixtures/wordpress-avatar-hash.json，csproj复制输出，同Fact对比。不要用.NET Trim/ToLowerInvariant替代这套语义。
- **前端**：views/avatar.ts包装pluginView及默认本地SVG示意，SSR marker data-np-avatar-kind/name/user仅preview；observer隔离自写、SSR换img重接尺寸/边框/duotone、palette更新、销毁清监听。avatar-resize.ts正方形24..240、右(或RTL左)+下手柄、鼠标/触屏仅本地预览、结束一次历史，取消/undo/destroy已测，额外键盘slider支持。AvatarPanel Settings/Styles、Range+Number/链接/新标签、用户Combo和逐项/全reset，comment marker或core_comment_template祖先时隐藏用户选择；userId清空序列化为缺省，不写0。API /users/authors 300ms防抖/abort/迟到隔离，未知ID可用SSR名；retry用显式计数，不能false+microtask(true)依赖批处理。
- Transfer AvatarTransfer薄封装Contextual+ImageTransfer.Import/ExportDuotone，avatar普通align不能套引用textAlign/blockWidth；动态WXR selfclose只配置，无头像runtime/preview/user邮箱。标准作者声明不等于区块实时资料。
- **用户引用映射**：WxrExporter除post作者外也收Body.Flatten中AvatarTransfer.UserId()>0的纯引用用户（现SiteExport默认AdminOnly已抽核）；AvatarTransfer.Import(source,options)/RemapUser及WxrImporter私有树分支都用MapAuthorId，缺失→-1，不保源ID/不回文章作者。Fixture同站纯头像引用Subscriber无post也有作者声明，源author_id及两配置路径改900123、Authors显式归secondId，带私有树/去私有树均正确重映射；真正走private分支有probe证明。自定义用户资料本身不是WXR区块配置，不声称跨站备份全部Profile。
- **共用样式修复**：ContextualBlockTransfer.Import把已识别Native style映射到编辑attrs，仅保未识别style残余；不把生成className、borderColor、wide原生别名重复当当前作者字段。Export兼容旧raw style，剥掉映射字段再投影，recursive merge保unknown；Avatar.Import单独移除已识别duotone残余，避免clear后复活。Avatar已去重复Merge。Avatar+导航+query-title+loginout同站反向WXR：删border/radius/padding/bg/font/wide/duotone后已知样式不回，unknown color/spacing/style分支及custom类保留。不要回退成整style覆盖或无条件深合并旧已识别值。
- 尚待集中验收：媒体自身更新缓存/所有失效媒体引用，实际comment父模板组合（独立comments入口未完）、外部Gravatar联网资源、真实浏览器窄屏/重开/交叉历史、共享E037/E039；不把URL/DOM及fake context当这些已经实测。

## 下一批：core/search

- 继续冻结E019搜索专用块；先复用冻结007/008截图与cached block-library.js/PHP/JSON核label/button/toolbar/颜色/宽度/按钮位置/图标/placeholder/query对象及重置；root已未开始该块产品，勿计完成。先rg定位源段和截图，不重演完整发现。
- 复用现有搜索路由/主题（先核IPermalinkRouter/SearchFor及真实GET query参数），不要无据新建查询API或把静态假输入当完成。搜索编辑画布防真实submit/navigation，访客GET需真搜索及保存配置/公开WXR；SDK/核心root先落并明确build Blocks后派Sol。
- E019余11：archives/breadcrumbs/calendar/comments/icon/latest-comments/math/playlist/rss/search/social-links；E005 accordion/audio/details/file/shortcode/tabs另仍待。整组E019、E037/39及其它冻结问题继续，不能只补完入口就结束goal。

## 前批仍需记住的接口

- 8ad34f97 ILoginOutRenderer.RenderAsync(bool form,bool redirect,wrapper,ct)，Theming/LoginOutRenderer+parts/loginout.liquid。Preview永远logged-in只读注销伪链接，visitor注册账号端点/CSRF POST；内嵌登录**无论redirect开关都返当前URL**，多表单ID独立、no-store、注销button normal/hover颜色经安全CSS变量。Block attrs false/true及elements/TEXT_APPEARANCE，无align。源码41502–41575，截图007/164已view。
- **/api/v1/users/authors**：仅id/name，已认证且UsersList或任一Author类型create/edit；候选admin或有写作能力角色，含自定义。SDK UserQuery.DisplayNameSearch/Roles已SQL下推，Role+Roles交集，Ids/ExcludeIds先分页；不匹配私人email/username。旧Search仍搜这些字段。LOWER窄#pragma CA1304/CA1311有SQL翻译原因，不换EF无法翻译culture/Invariant重载。不要让Avatar Combo改用/users管理列表（含邮箱），别重复实现这层。
- a0679b56 ItemLabel默认空→Label，PostsPlugin用独立PostSingular/PageSingular；旧BlockEditorPage.Post/Page裸键有msgctxt“内容单项”不能乱复用。导航date+ID/直接term/IncludeChildrenfalse/public-ownprivate-readprivate/query快照优先，纯slug outline+memo；PHP arrow丢外label但editor仍显示，保区别。query-title archive/search/post-type，missing与unknown类型PHP/JS区别、level0p/三inserter变体/归档格式等已开发。日期路由配置/空标题/特殊URL保集中验收。
- cc0b9fde ContentCursor(date,id)/Before-AfterCursor/PrivateAuthorId仅限制private，full/outline/cachekey贯通。pub/scheduled直接PublishedAt保索引，其余PublishedAt??CreatedAt；旧Before仍<=、scheduler不改，别重复加简单After/邻接SDK。
- RelatedDiscussions type:id/version/editable、partial只清成功/409保选择/save中undo保新值；SDK apiFetch body object不要二次JSON.stringify。当前文章跨普通/overlay共享，其他query走related，未勾选不偷偷保存；preview markers不WXR。HTTP后测试直写需新EF scope/version。
- Form无Bindable跳BoundBlockView保Native只读，plugin显式Bindable沿管线。Cookie只匿名approved/pending成功+明确记住，站点保护/365dTimeProvider/HttpOnly/Lax/HTTPS Secure，不认证；ShowCommentCookiesOptIn贯通DataJSON/Admin/API，Core/Aurora共用字段/账号/profile/CSRF logout，正文仍20000。PostTerms只已存关系，无Draft.Terms，authorIdnull不清原；approved计数bulk/memo，期限strict/decimal防溢出。阅读时间保存markup不SSR，按Content对象引用隔离draft。E041 embed导入仍丢caption；共享NumberControl拖动/Shift/空值/分数、E037/E039未关。

## 源码与命令

- Native Avatar cached artifacts/wp-source/wp-includes/js/dist/block-library.js5741–6192（hooks5827/user5902/edit5958）；root已view wordpress-007/017-native-gap-03-avatar-7e55c84a-inserted.png。artifacts/editor-next-query-source有avatar.php/json/css/editor.css/pluggable.php、hash/本批日志；hash get_avatar_data/link-template.php4546+；以上只读证据不是产品文件。
- 先rg --files真路径；PS rg目录+--glob，别把路径*当glob；ignored artifacts加--no-ignore；单次≤80代码行，Native bundle精确段。Python显式UTF8，stdout中文PYTHONIOENCODING=utf-8。
- client/editor cwd，pnpm tsc --noEmit，ESLint显式参数（数组经.cmd会合并pattern），vitest只affected。dotnet Release --no-restore --filter FullyQualifiedName~…日志artifact再tail；format --include所改，禁止全仓反复写文件；SourceMessages只有实际CRLF才归一，避免映射锁。
- i18n compile root G:/Development/Project/NetPress，--ui-output artifacts/i18n-<batch>/NpTextDefaults.g.cs；en/zh/POT+真实出处/context一致，zh plural双form，entry不空行。icon import前sys.dont_write_bytecode=True，保JSON顺序indent1，node client/editor/scripts/icons.mjs。启动.claude/launch.json。
