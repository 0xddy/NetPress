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

- **最新产品8ad34f97：登录/注销入口+安全作者候选查询，34文件**。前产品a0679b56导航/查询标题；cc0b9fde游标，f586d3f4相关文章讨论草稿，47d4bded访客辅助/cookie，d89c1486表单，23f5d51d评论数/链接，b272dc2e阅读时间。最新产品后工作区仅用户doc33/AGENTS/CLAUDE/被拒删cache；本handoff另提交。代理全部completed，exec terminal，无运行宿主/浏览器。
- 当前**68核心/E019入口15of27/余12无入口**，14组已修待统一验/31组未完不变，E019仍inProgress。docs45/32/freeze已同步；发现44/42/7/45及冻结hash为历史，不改。fullProductAcceptance/servedAssetsRebuilt=false；无本轮完整门禁/正式资产/新浏览器与窄屏验收，不冒充完整等价。
- 本批前端loginout.test.tsx 1项+plugins/preview.test.tsx 7项，**2文件8项**；tsc/6所改TS ESLint。后端LoginOutBlockTests **1Fact/1站**通过（6.376s）+CoreBlockDefinitionTests 1项，共2唯一场景；真实login/logout、无/错CSRF、remember、返回外链过滤、多表单ID、预览、link/hover变量、主题覆盖、公开WXR、作者API权限/投影/搜索与SQL组合。16所改C# whitespace verify通过（UserEndpoints两个initializer换行修后单文件复验），API/Identity/Theming/Blocks/Transfer/Content.Tests依赖Release0。未浏览器、未PG、未全门禁。
- 5新键编译**4371资源/WP icons172**，精确login icon。POT必须真实TS/TSX出处，RenderScript按出处筛选；5键均进入client/i18n/src/source.ts。正式UI生成仍用artifact输出，不覆盖src/NetPress.UI默认表。

## 本批契约及必要边界

- SDK **Themes/ILoginOutRenderer.RenderAsync(bool displayLoginAsForm,bool redirectToCurrent,BlockWrapperAttributes wrapper,ct)**，Theming/LoginOutRenderer及core/parts/loginout.liquid实现，注册Theming。Core/LoginOutBlock：Preview永远logged-in+只读Log out伪链接#login-pseudo-link，不因访客/两个toggle渲染账号表单；Visitor交SDK主题契约，无HTTP为空。
- Visitor匿名链接redirectToCurrent控制登录链接returnUrl，匿名inline form**无论开关都返回当前URL**（NativePHP真实行为）；登录者始终POST防伪logout，外观为link按钮，没有新增确认流程。字段userName/password/remember/returnUrl走现/account/login、/logout；字段ID每请求序号、多表单不冲突。可覆盖parts/loginout；no-store且ContainsQuery含loginout避免静态父缓存。保通用样式，注销button normal/hover link色经BlockElements.TextColor安全解析成wrapper CSS变量，不扩大通用link选择器；submit复用np-button。
- attrs displayLoginAsForm false/redirectToCurrent true、elements/TEXT_APPEARANCE，Typography TextColorfalse/anchortrue，有bg/gradient/link/spacing/border，无align/textAlign/heading。Settings/Styles、逐项/全部reset、undo/锁/绑定/readonly保留；画布从不提交表单。Native截图007/164已view。JS41502–41575 edit，41576metadata，PHP/JSON/CSS在artifacts/editor-next-query-source。
- Transfer原PostNavigationTransfer已**root重命名ContextualBlockTransfer**（复用导航/查询标题/登录）；clone未知attrs/metadata/bindings+appearance，Import(false)给非导航；WxrExporter/HtmlBlockConverter接loginout自闭合，只存配置不存令牌/HTML。
- **头像作者数据前置已完成，头像入口未实现**：GET /api/v1/users/authors?search=&page=1&pageSize=100，PageResponse items:[{id,name}]；认证并有UsersList或任一Author类型create/edit，匿名401/subscriber403。候选管理员或有任一Author类型create/edit能力的角色（含自定义），先SQL角色过滤后分页；绝不直接开放/users管理列表（含邮箱）。RoleDirectory.AllAsync反映角色能力。
- SDK **UserQuery.DisplayNameSearch/Roles** +Identity/UserDirectory.QueryAsync：仅显示名case-insensitive LIKE，转义%/_，不命中邮箱/登录名；Roles是任一角色，和旧Role是交集；旧Search仍搜登录名/显示名/邮箱，Ids/ExcludeIds照旧。SQL LOWER需无参ToLower，窄pragma CA1304/CA1311有中文翻译原因；不要换不能EF翻译的Invariant或culture重载。SDK6公开符号已同步（renderer2+query4）；API AuthorOptionResponse DTO set/sourcegen。真实SQL/API已测，PG未测。

## 下一批：core/avatar 完整实现

- 继续冻结E019头像，作者API已就绪，不重新派高层mapping。尚无Avatar注册/Renderer/UI/Transfer，别计完成。余12无入口：archives/avatar/breadcrumbs/calendar/comments/icon/latest-comments/math/playlist/rss/search/social-links。E005 accordion/audio/details/file/shortcode/tabs另仍待。
- Root已复制**avatar.php/json**至artifacts/editor-next-query-source，已view冻结**wordpress-007/017-native-gap-03-avatar-7e55c84a-inserted.png**；不是008。Native JS cached artifacts/wp-source/wp-includes/js/dist/block-library.js **5741–6192**，hooks5827/user-control5902/edit5958；PHP需继续精读borderhelper/关闭头像，不要只猜。
- attrs userId:number可缺、size:number96、isLink false、linkTarget_self；usespostType/postId/commentId。align普通left/center/right，不wide；spacing、border落**img**skipSerialization、duotone落img；无text/bg/typography。尺寸Range min来自头像尺寸首项（默认24）、max末项*2.5（默认240）；Combo作者view/per_page100/name搜索300ms、空跟文章作者；reset size96/linkfalse/target_self/userIdundefined。Native还有resize/链接/作者选择详细JS需继续按范围读。
- PHP commentId优先于显式userId；非comment显式userId→post作者→author query，空authorID全空。用户链接作者归档，评论链接comment.AuthorUrl，blank分别读屏说明。get_avatar/关闭头像具体empty wrapper语义待核，不擅自用作者覆盖评论。SDK ICommentStore.GetAsync和Comment.UserId/AuthorEmail/AuthorName/AuthorUrl已有。
- 现User.AvatarMediaId，IUserDirectory.GetAsync/ForIdsAsync；IMediaLibrary.GetAsync/ForIdsAsync/UrlFor；PostAuthorReadScope（PostAuthorBiographyBlock.cs44+）给query页作者批量；QueryBlocks.cs206–213播种。ContentViewFactory.cs177–202旧评论头像批量媒体优先thumbnail，无自定义返回null交主题默认。**未找到Gravatar/DefaultAvatar/AvatarRating服务或设置；仅DiscussionSettings.ShowAvatars默认true**。Native link-template.php4546+实证email.Trim().lower后SHA256、secure.gravatar.com/avatar/hash，默认图/参数还需核。保留本站自定义头像，原生fallback不能虚报已实现。
- Draft作者ctx已核BlockPreviewContext.cs75–85：非null换作者需EditOthers，null/省略保原（新文self）；编辑器mount把draft.authorId传preview。不要新造Draft.Author清空语义。UserAPI /users管理受UsersList限制，Avatar combobox用已补/authors最小DTO；直接GetUsers/id会返回其他账号字段，避免新控制绕回管理列表。
- Avatar批量计划待root具体实施：复用PostAuthorReadScope；图片媒体应按query页批量或perRun memo，避免每Avatar都读用户/媒体/正文。边框从wrapper移到img，duotone复用ImageBlock/CoreBlockRenderer现有支持（先rg定位）；不要把border/duotone仅画在外div。角色/账号表单核心已编译，下一步Avatar核心明确build Blocks后再派Sol UI/单场景。

## 前批必要坐标（详见提交，不重跑已过流程）

- a067导航/querytitle已完整开发：67核心14of27（历史）。SDK ItemLabel默认空回Label，PostsPlugin独立PostSingular/PageSingular；旧BlockEditorPage.Post/Page有msgctxt“内容单项”，裸键会英文返回键名，不复用。前后导航date+ID严格排序、same directterm/IncludeChildrenfalse、public/own private/read_private，query当前快照优先；纯slug outline零正文、复杂URL/%date实体，同run memo与type/term/neighbor tags。PHP箭头丢外置label但Editor仍显示，保两端差异；箭头1ch/RTL。query-title三type只inserter、未知type PHP分支与Editorwarning区别、level0p、归档9格式/日期/siteLocale等。日期固定链接配置/空标题/特殊URL及真实浏览器留统一受影响验收。
- cc0b9fde ContentCursor(date,id)、Before/AfterCursor、PrivateAuthorId仅限制private，full/outline/cachekey贯通。pub/scheduled范围直接PublishedAt保索引，其余PublishedAt??CreatedAt；旧PublishedBefore仍<=，scheduler不改，别重复加简单After/邻接SDK。
- RelatedDiscussions私有store按type:id/version/editable，partial只清成功项、409重读保选择、save中undo保新值；SDK apiFetch body传object，不二次JSON.stringify。当前文跨普通/overlay共享讨论，其他query owner走related，FieldEdit only不标正文dirty；未勾选不偷偷保存。preview owner markers临时不WXR。HTTP后测试直写需新EF scope/version。
- Form无Bindable跳通用BoundBlockView保只读，plugin显式Bindable沿绑定。Cookie只匿名成功approved/pending且明确记住，站点保护/365dTimeProvider/HttpOnly/Lax/HTTPS Secure，不认证；ShowCommentCookiesOptIn贯通Data私有JSON/Admin/API。Core/Aurora共用字段/真实账号/profile/CSRF logout，正文仍20000。
- PostTerms已保存关系，无Draft.Terms；authorIdnull不清原作者。评论approved批量memo不取body，关闭strictdeadline/decimal防溢出。阅读时间作者保存markup/正文分页，不SSR，按Content对象引用隔离同ID draft。E041 embed importer仍丢caption；共享E037/E039及NumberControl拖动/Shift/空值/分数未关。

## 命令与输出纪律

- 先rg --files定位真路径；PowerShell rg目录+--glob，别把路径*当glob；ignored artifacts加--no-ignore。单次只读≤80代码行；Nativebundle精确范围。Python显式UTF8，stdout中文PYTHONIOENCODING=utf-8。
- pnpm cwd client/editor，tsc -p tsconfig.json --noEmit；ESLint显式参数（数组经.cmd曾合成单glob），vitest只affected。dotnet tests -c Release --no-restore --filter FullyQualifiedName~…，日志artifact再tail。format --include所改，不全仓；SourceMessages只实际CRLF才归一，别反复写被编译器映射文件。
- i18n compile：dotnet artifacts/bin/NetPress.Cli/release/netpress.dll i18n compile --root G:/Development/Project/NetPress --ui-output artifacts/i18n-<batch>/NpTextDefaults.g.cs；en/zh/POT同步真实出处、稳定键、context一致，zh plural双form、entry内部不空行。Icon parse_block import前禁pycache，保JSON顺序indent1，node client/editor/scripts/icons.mjs。启动.claude/launch.json。
