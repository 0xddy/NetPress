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

- 最新产品 **d89c1486** 接通评论表单；前产品 **23f5d51d** 评论计数/链接，**b272dc2e** 阅读时长。源码 **65核心**，E019已有 **12/27入口接通、15个无入口**；整组inProgress，表单仍部分实现；**14组已修待统一验/31组未完**。冻结历史44/42/7/45不改。fullProductAcceptance=false、servedAssetsRebuilt=false。
- 当前工作区仅用户doc33、AGENTS/CLAUDE、被拒删cache未提交。各叶子均完成，无运行宿主/浏览器/exec。handoff提交后按git接续。
- 评论表单：SDK ICommentFormRenderer（Comments）由Theming/CommentFormRenderer实现，新core/parts/post-comments-form.liquid可主题覆盖；复用IFormRegistry/IAntiforgery/已有comments/form端点。访客类型/开关/共享自动关闭/密码门、登录要求、匿名字段、cpage允许回复/取消，带token no-store。公开WXR自闭合不存实时表单，修了HtmlBlockConverter独立case漏接。
- 编辑：私有post-discussion.ts端口由mount提供；FieldEdit target discussion与正文同undo栈，不进正文JSON。post.ts归一commentsOpen回record基线，撤销恢复干净。NodeView readonly textarea/aria-disabled submit/阻止提交；BoundBlockView也阻止submit。无设置tabs/源码入口，通用排版但fontFamily/textDecoration false，elements仅文本字段（保h1–h6、link hover）。本地root加np-post-comments-form复用BlockBaseCss条件继承，不无条件覆盖标题字号。
- Query form预览C#临时标记data-np-comment-owner/type/comments-open/comments-supported；UI queryPreviewBlock/queryContextItems取各owner，不使用outer port，closed/unsupported仅正确只读警告。错误queryFailed持久化，换选区或discussion事件不丢retry，取消/迟到/index切换已验。
- 本批唯一前端 **10文件129项**：form/comments/bindings/image-bindings/site-identity/mount/pullquote/BlockTools/BlockPanel/post-format；新增form单Fact中用真实PostStore验证enable/undo干净及正常save payload保原正文。tsc、15个改TS lint及新CSS通过。后端 **5整站场景**：Form（含API双owner markers）、CommentsBlocks、CoreDefinitions、2旧CommentRules。11 C# whitespace verify绿；Blocks/Theming/Content.Tests依赖Release0warnings。7键编译**4289资源**、WP图标**168**。没有完整门禁或正式JS/SDK包/浏览器新验收。

## 下一批：继续表单已记录残项，不重启发现

- **访客辅助功能**：Native comment-template.php默认有logged-in identity/profile/logout、匿名email notes/required markers、cookies opt-in及记住姓名/邮箱/网站。现新表单尚未实现这些；docs45 G23及freeze.partialComponents.E019.post-comments-form.remaining明确保留。先root核现账户路由/讨论设置/SDK服务边界，补功能后再补UI，不造无效勾选或链接。建议沿现提交endpoint与IFormRegistry做cookie opt-in；匿名字段必须安全回填、不同访客隔离，关闭opt-in与取消勾选清除/不记。原主题parts/comments.liquid也应共用记住结果，避免两个表单承诺不一致。
- **查询文章启用**：现仅正确只读状态。须先设计related-entity草稿、权限/版本冲突、undo/discard、统一保存契约再显示启用按钮；不能即时API保存或误改outer。可只读探查app/global styles/navigation实体既有待保存/取消模式。当前文章端口已可用，不重做。
- 原生证据 artifacts/admin-wp-remaining/editor-full-audit/wordpress-007/305-native-gap-22-post-comments-form-7e55c84a-inserted.png、312-...sidebar-initial.png；root和Sol已view。只读源 **artifacts/post-comments-source/**：form.php/json/css、comment-template.php（2495 comment_form，2576cookies、2628身份/notes）、count/link PHP/JSON/REST controller。JS **artifacts/wp-source/wp-includes/js/dist/block-library.js:16548–16648、57675–57694**。共享wp-reference-wordpress-1只读，docker cp由root执行，不bootstrap写DB。

## 已完成核心的易错边界

- 评论计数/链接复用现ICommentStore.CountsAsync，无需新批量SDK；同Run memo、query页一次approved聚合、不取body。count裸数字、关闭仍显示；link Preview忽略open且无文伪链接，Visitor遵循type/open/autoClose并安全title hook+读屏span/N0复数。SDK CommentRules strict deadline/decimal ticks防大天数溢出，投稿/主题/块共用；HTTP审核1→2/删除2→1缓存刷新已实证，数据库generation兜底。原生互转只迁移目标支持白名单（textAlign/bg/fontSize/class/metadata），一undo；link无textColor/gradient。
- 阅读时长slug post-time-to-read，time/words两变体，range默认true/rate189；NativeWordCount区分JS/PHP数字/FEFF/NEL/entity/blank差异，22组*3*2=132独立native fixture在tests/NetPress.Content.Tests/Fixtures/wordpress-wordcount.json。按作者保存markup投影，不执行dynamic/bindings，不用PublishedBlocks过滤；PostReadingScope按Content对象引用隔离同ID draft与stored query。Visitor遵循bodypage/more/noTeaser/password，分页导航不计。
- post-terms只读取已保存关系，不造Draft.Terms；contentVersion客户端刷新不送server。绑定值仅Preview显式Bindable并按owner，previewKey绑定保rootID。批量terms/authors接口已有，不重复新增。作者简介draft.authorId null/omitted沿saved（新文本人），非null换他人需EditOthers；不能恢复HasAuthorId清空语义。
- E041 embed importer目前丢figcaption，影响reading count，已记录不要宣称导入caption支持。共享NumberControl拖动/Shift/required空值/分数提交仍待集中修；E037/E039共享typography/supports仍未关。
- 启动配置.claude/launch.json。先rg --files定位再读，别猜文件路径；忽略artifacts需--no-ignore。PowerShell cwd变化需对应相对路径；Pythonread/write显式UTF8，stdout PYTHONIOENCODING=utf-8。原生bundle只精确范围/限列，避免几百KB输出。format日志写artifact再tail，所改C#先LF。API build不包含Blocks，明确build Blocks。
