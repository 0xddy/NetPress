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

- 最新产品 **47d4bded** 评论表单访客辅助/记住资料；前产品 **d89c1486** 表单入口，**23f5d51d** 评论计数/链接，**b272dc2e** 阅读时长。源码 **65核心**；E019 **12/27入口接通，15个无入口**；14组已修待统一验/31组未完。表单还缺查询关联文章启用，整组inProgress。冻结历史44/42/7/45不变，fullProductAcceptance/servedAssetsRebuilt均false。
- 工作区仅用户doc33、AGENTS/CLAUDE、被拒删cache未提交；各叶子completed，无正在运行的exec/宿主/浏览器。此handoff另提交后接下一项，不等用户。
- **47d4bded验证**：4唯一Content整站场景（新Form、旧CommentsBlocks、2 CommentRules），2唯一Admin SiteOptions场景通过；17个C# whitespace verify绿，Routing/API/Theming/Admin/两测试依赖Release0warnings、editor tsc通过。8键编译至**4297资源**，WP图标仍168。没有新增Fact、没有前端行为变动，未重跑全前端/完整门禁/浏览器/正式资产。旧必填rawHTML属性排列断言改AngleSharp DOM语义，意图未变。
- SDK **ICommenterCookies / CommenterDetails**，Routing/CommenterCookies：站点URLpurpose和path、保护串、HttpOnly/SameSiteLax/Secure随HTTPS、365天TimeProvider服务端有效期；仅回填，不做认证/审核。内部JSON用UnsafeRelaxedJsonEscaping仅进入保护串，压缩合法中文资料字节不超过浏览器Cookie上限；输出仍普通字符串安全编码。损坏/过期/null字段忽略。API评论表单只有匿名approved/pending成功后按checkbox rememberCommenter=yes+Discussion.ShowCommentCookiesOptIn记住，否则清除现Cookie；invalid/veto/spam不记。
- **ShowCommentCookiesOptIn默认true**已贯通SDK/PublicAPI、Data/SiteOptionsStore读写/DiscussionJson、Admin parser/Razor、API Discussion请求/响应set/映射。最初漏Data/API被整站场景抓到已修。REST GET/PUT开关、省略沿原值与后台开关保存全验。
- Theming/CommentFormIdentity共用真实GetUserAsync显示名、资料/admin/account、注册logout POST+csrf、notes/required及cookie字段；独立表单、Core旧comments和**Aurora覆盖**均用3个comment-form-*片段。最初漏Aurora被真实默认主题场景抓到已修。DOM无嵌套form；真实无token退出400、带token302；names/email/url仅匿名回填，登录带旧访客Cookie也不出匿名字段。body最大20000沿现服务约束，未擅自改为Native65525。
- **d89c1486已验**：10前端文件129项、5后端场景、11 C#格式、tsc/lint/CSS通过。SDK ICommentFormRenderer由Theming实现，注册表单/CSRF/已有comments/form，不造第二提交链路。当前文章私有post-discussion端口+FieldEdit target discussion可enable/undo/redo；post.ts归一commentsOpen回record基线，撤销干净，正常save保原body。Preview readonly/aria-disabled/submit阻止，BoundBlockView同样拦submit；ElementsPanel textOnly仅裁heading background/gradient，保h1–h6/link hover；RootCSS条件继承，不强制标题字体。
- Query preview HTML临时标记data-np-comment-owner/type/comments-open/comments-supported；NodeView queryPreviewBlock/queryContextItems分离owner、closed/unsupported只读警告，不用outer port。queryFailed持久化，取消/迟到/index切换/失败选区与retry已验，运行时不存正文。

## 下一批：查询其他文章的评论启用与统一保存（E019表单唯一功能残项）

- **尚未实现**相关文章draft/undo/discard/save，不显示无效启用按钮，不可即时PUT或误改outer。Root先落核心契约+Blocks build+tsc，再派UI/场景叶子。整个模块发现冻结不重启，只修已记录残项。
- Terra related_article_drafts_mapping已completed：**无通用多内容draft store**。实际复用模式：app/sidebar/SiteChangesPanel.tsx24–63/178–182聚合菜单、identity、globals、overlay、post；save顺序菜单→identity→globals→overlay→post，有排除checkbox。app/actions.ts59–61 dirty/review；block-global.ts368–384/638/779专用pending/undo/save；navigation-overlays.ts33–49/112 session/pending/save。API ContentEndpoints.cs284–316/481–501已有Edit鉴权、可选Version与CommentsOpen部分更新；ApiModels.cs154 Version。继续核实际签名，别猜文件名。
- Root拟定方向（设计待核，不当已存在接口）：私有RelatedDiscussionStore，按type+id保存baseline version/open/title/editable及staged open，订阅、pending、选定save、discard；同版本只播种、较旧preview不回退已保存基线，保存期间新改动保留；PUT只commentsOpen+version，失败保待存并走现API冲突/能力反馈，不覆盖正文。接CanvasOptions/Canvas/ViewContext，可由SiteChangesPanel取，不必给所有AppServices mock强加required属性。
- FieldEdit可新增target relatedDiscussion，key是预播种ref，before/after open/closed；write在Canvas accepted transaction后，沿现isFieldEditOnly不标正文dirty。取消/丢弃与旧history冲突须保守compare-before。Root当前文章端口可增加contentId供query owner同一文章时沿原端口而非另开草稿。
- C# Preview marker还需经每owner IContentAuthorizer.CanAsync(Edit)给editable、version、title安全临时元数据；仅标记不进正文。NodeView query据owner读取staged覆盖并在可编辑时enable，单undo、多query引用同步；不支持/无权限/readonly/bindings禁写。现only-open/support marker仍实际版。
- SiteChangesPanel增加related文章选择/丢弃/保存+失败反馈；actions dirty/review/离开提示含related。遵循现统一审阅，不能在post.save偷偷保存未勾选entity。保存成功更新version/baseline，保留undo参考；失败不能丢draft，已成功entity不重复写。需实际场景含双owner、同ID outer隔离、版本冲突/权限、部分失败重试、勾选保存/取消、撤销/丢弃/保存期间再改。
- 原生form截图 **artifacts/admin-wp-remaining/editor-full-audit/wordpress-007/305-native-gap-22-post-comments-form-7e55c84a-inserted.png**、312-...sidebar-initial.png，root/Sol已view。只读源 **artifacts/post-comments-source/**（form/count/link PHP/JSON/CSS、comment-template.php2495/2576/2628）；JS **artifacts/wp-source/wp-includes/js/dist/block-library.js16548–16648、57675–57694**。共享wp-reference-wordpress-1只读，root docker cp，不bootstrap写DB。

## 已完成核心的易错边界

- 评论计数/链接复用现ICommentStore.CountsAsync，无需新批量SDK；同Run memo、query页一次approved聚合、不取body。count裸数字、关闭仍显示；link Preview忽略open且无文伪链接，Visitor遵循type/open/autoClose并安全title hook+读屏span/N0复数。SDK CommentRules strict deadline/decimal ticks防大天数溢出，投稿/主题/块共用；HTTP审核1→2/删除2→1缓存刷新已实证，数据库generation兜底。原生互转只迁移目标支持白名单（textAlign/bg/fontSize/class/metadata），一undo；link无textColor/gradient。
- 阅读时长slug post-time-to-read，time/words两变体，range默认true/rate189；NativeWordCount区分JS/PHP数字/FEFF/NEL/entity/blank差异，22组*3*2=132独立native fixture在tests/NetPress.Content.Tests/Fixtures/wordpress-wordcount.json。按作者保存markup投影，不执行dynamic/bindings，不用PublishedBlocks过滤；PostReadingScope按Content对象引用隔离同ID draft与stored query。Visitor遵循bodypage/more/noTeaser/password，分页导航不计。
- post-terms只读取已保存关系，不造Draft.Terms；contentVersion客户端刷新不送server。绑定值仅Preview显式Bindable并按owner，previewKey绑定保rootID。批量terms/authors接口已有，不重复新增。作者简介draft.authorId null/omitted沿saved（新文本人），非null换他人需EditOthers；不能恢复HasAuthorId清空语义。
- E041 embed importer目前丢figcaption，影响reading count，已记录不要宣称导入caption支持。共享NumberControl拖动/Shift/required空值/分数提交仍待集中修；E037/E039共享typography/supports仍未关。
- 启动配置.claude/launch.json。先rg --files定位再读，别猜文件路径；忽略artifacts需--no-ignore。PowerShell cwd变化需对应相对路径；Pythonread/write显式UTF8，stdout PYTHONIOENCODING=utf-8。原生bundle只精确范围/限列，避免几百KB输出。format日志写artifact再tail，所改C#先LF。API build不包含Blocks，明确build Blocks。
