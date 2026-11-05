# NetPress 当前接续记录（2026-11-05）

## 固定约束

- Goal active/unlimited：自动继续全部仓库内总计划，无定时、不等提醒；npm暂缓、不push、不主动complete/pause/blocked。G:/Development/Project/NetPress，week4-editor。
- 用户要求：**整个模块集中发现记录→冻结问题清单→集中修复→最后统一全测**。编辑器E001–E045发现已冻结，docs/plan/45-editor-issue-audit.html与editor-discovery-freeze.json为准，不重新做整轮发现。开发只编译/类型/lint/受影响场景；整个修复冻结后才全前端、Debug+Release、format-all、正式JS/SDK资产、真实Chromium/宿主CLI/访客/窄屏集中验收。
- agent.md：root负责架构/SDK/存储/内核/主题/跨模块核心，build通过后才派叶子。Terra只读gpt-6.1-terra；Sol gpt-6.1-sol high；fork none、显式model、文件单写者，返修最多2轮。提交/删除/外部调用仅root。中文XML、TimeProvider、模块仅SDK、PublicAPI同步Unshipped、JSON DTO set、一个Site一条完整Fact，少建碎测试。
- 保护用户docs/plan/33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md，不能stage。外部Git先用每命令代理http://127.0.0.1:10886，不改global。
- 共享WP容器wp-reference-wordpress-1只读；root docker cp出与纯PHP无bootstrap/DB计算可用，不能改容器/站点。复用冻结截图和源码，不重复已成功发现。两例外：手机图片链接保持可用输入宽度；删除当前导航覆盖层返回原文章并保引用。
- artifacts批量删除及client/npui/icons/wp-icons/__pycache__/删除曾被自动审批拒绝（blocked by policy）且已告知，不重试/绕过；cache不提交。导入extract.py前sys.dont_write_bytecode=True。
- 无手动压缩工具，不声称已主动压缩。本文件收拢本批坐标，系统压缩后自然继续。

## 最新事实

- 产品主提交 **9cac2673**（搜索块+真实搜索，35文件），补充 **182d909f**（显式作者类及公开迁移边界）。前f95b0418头像/用户引用，8ad34f97登录/安全作者查询，a0679b56导航/查询标题，cc0b9fde游标。旧头像细节需要时读f95b0418与docs45，不反复装载全文。
- 当前 **70核心，E019入口17/27接通、余10**：archives、breadcrumbs、calendar、comments、icon、latest-comments、math、playlist、rss、social-links。E005另6个accordion/audio/details/file/shortcode/tabs未混入此数；整个总计划与共享问题也未完成。**14组修完待统一验/31组未完**不变，E019 inProgress。docs32/45/freeze已同步，原始44/42/7/45发现库存/hash不改。fullProductAcceptance/servedAssetsRebuilt=false。
- 本批前端 **search.test.tsx一个文件2场景**（编辑与实际访客JS的DOM行为），tsc、8个所改TS ESLint、新CSS stylelint、JS语法通过。后端 **33个唯一检查**：Search一个Fact/一个Site、Avatar受共用helper影响1个、CoreDefinition1个、PermalinkRouter30项。后续搜索追加PHP标量/显式类边界仅重跑Search；最后1/1通过6.03s。16个人工C#格式核验，相关Blocks/Transfer/Routing及Content.Tests依赖Release零警告。
- 21新翻译键→4404资源，19个前端回退键，图标173不变（search本来存在）。PO/POT出处已扫描实际文件；UI生成定向artifacts/i18n-search，未覆盖正式UI表。未本批浏览器/PG/正式资产/完整门禁，不能冒充全部WP等价。
- 代理search_ui/search_scene/archive_calendar_mapping均completed，全部exec结束，无宿主/浏览器。交接提交后应只有用户doc33/AGENTS/CLAUDE/被拒删cache，勿提交。Goal保持active，无外部阻塞；本turn有实际产品进展。

## 搜索已落契约

- Core/SearchBlock.cs、SearchAssets.cs、search.js：widgets/search登记，label/buttonText无默认（缺失本地化Search，空按钮不回填；空/0标签访客screenreader默认），query={}，四位置、图标、width/widthUnit、tagName原样未知保留。外壳只有margin/align/customCSS；颜色到button或no-button的input，typography三控件（input不装饰），inside边框在内wrapper且圆角+4px，input/button仅radius；outside双控件边框。搬移仅删除一次生成声明，不吞作者customCss后续同名覆盖，显式NP作者class保外层。
- 访客GET /search?q=（本站既有路由，别生成会落首页的/?s=），唯一input/label，required，query标量安全hidden且q/s不能劫持；bool true→1、false/null→空由纯PHP独立核实，复杂对象/数组只保配置不输出。仅按钮初始collapsed/typebutton/aria，首次展开聚焦、之后真实submit、Escape/focusout收拢，多表单独立/脚本去重/CSP nonce。DOM测试实际读取本地search.js并用node:vm执行，带prevented submit监听；测试cwd必须client/editor。
- PermalinkRouter原来仅_frontTypes导致页面漏搜，改_publicTypes；支持单一公开post_type/any，未知内部类型404，空公开类型404避免空Types放宽查询；仍Published状态。SDK PageFor复用route.Type为单候选搜索追加post_type，无新公开符号；分页不丢该限定，通用query其它过滤不宣称实现。
- Front views/search.ts/SearchPanel/resize：QuoteInlineEditor禁交互格式/math/footnote；placeholder输入写属性；未选button-only隐藏输入，无resize；其它仅选中可拖，一次父历史/取消销毁清理，**align===right左柄，其余右柄（不要改回依据RTL）**。宽px/%、清空auto、默认切单位%=50/px=350、快捷百分比及逐项/全部reset。Native无专门位置/icon toolbar，所以只保通用align；不要再凭需求添加这两个toolbar按钮。空label Add label…提示，无覆盖原空值。
- 画布生成样式类仅colorAttrs与borderDeclarations搬移，不能取所有has-*，否则会搬走has-margin-top等外层间距。图标使用Native左下柄path及wp-element-button；customCss单独重投root，作者custom class保留。
- Transfer：搜索加入HtmlBlockConverter与WxrExporter**外层动态名单+内部switch都要加**（最初只接switch被完整场景查出不可达，现已修）。公开selfclose只配置，无运行HTML；带/去私有树均重开。ContextualBlockTransfer.Import新增regularAlign，Search和Avatar复用，避免普通align生textAlign/blockWidth；导出搜索保普通align/未知值。
- **剩余真实边界已记录，不隐瞒**：任意Native query过滤与跨站query实体ID映射未接；公开WXR共用正常化器会归一与生成样式类完全同名的作者class（不能把NP attrs直接渲染的保类测试当作此迁移已验）。留共享样式迁移修复，不在搜索块临时扩私有影子协议。真实主题外观/窄屏/跨历史/保存重开、E037/E039待整批统一验收。
- 证据：artifacts/editor-next-query-source/search.php/json/css/search-view.js；JS原生artifacts/wp-source/wp-includes/js/dist/block-library.js68803–69434；冻结截图wordpress-007/410-native-gap-32-search-7e55c84a-inserted.png已view。日志search-content-final.log（旧3项）、search-routing-final.log（31项）、search-final.log（最新单Fact）。只读源码/DOM不是新浏览器验收。

## 下一批：归档/日历，集中补聚合与日期能力

- readonly Terra已定位（未施工/未实测）：Native JS **archives5534–5730**，attrs dropdown=false、label=true、counts=false、type=monthly；yearly/monthly/weekly/daily，label仅dropdown。支持anchor/align/边框/间距/排版/颜色；无专门toolbar。calendar **14073–14195**，month/year整数无默认，anchor/align/颜色/排版，无专门inspector/toolbar。需要root抽样核对，不把摘要当结论；PHP/JSON按需root docker cp出，复用冻结截图。
- SDK实际路径是 **src/NetPress.Sdk/Content/**（不是Contents）：IContentStore.QueryAsync/CountByStatusAsync，ContentQuery.PublishedBefore与站点时区Year/Month/Day；ContentOutline.QueryOutlineAsync有Total但投影无日期。**没有日期批量聚合接口**。下一步root先设计/实现/编译共享聚合与日期契约，再派叶子，禁止逐年月查count或整页取正文拼统计。
- 已有IPermalinkRouter.DateArchiveFor(DateArchive,int)，DateArchive目前只有年/月/日；weekly路由/起周/时区边界需root决策。不能用按日路径冒充周归档。尚未核copied PHP、DST/站点周起始、已发布未来状态及cache/大量数据SQL效率。两个块作为同一族集中查清，记录后批量施工，开发只受影响场景。

## 重要旧契约（按需展开）

- Avatar f95b0418：commentId/Comment快照优先→显式userId→文章/查询作者→无文章时作者归档；自定义媒体实际variant，else SHA256 Gravatar+2x。哈希先PHP原值truthiness再ASCII trim/lower（不是.NET Trim/ToLowerInvariant）；10条独立PHP fixture。user/media页bulk与perRun memo，图像border/duotone在img。WXR头像纯引用用户也写标准author声明，公开/私有userId都MapAuthorId，缺映射-1。pending实际comment父模板/媒体更新缓存/全部坏媒体/外部Gravatar/浏览器。Contextual只保未映射style残余，导出递归merge未知；清样式不能由旧rawstyle/类/别名复活。
- Loginout 8ad34f97：ILoginOutRenderer主题partial共享真账号/CSRF POST；编辑只读logout示意，visitor多表单唯一ID/no-store；inline登录始终回当前URL。/api/v1/users/authors仅id/name安全作者候选，300ms abort/迟到隔离，不能改用会泄漏email/login的管理/users列表。
- cc0b9fde游标已做：ContentCursor日期+ID、Before/AfterCursor、PrivateAuthorId，发布/计划直接PublishedAt索引，其余CreatedAt fallback，旧Before仍<=。不要再加简单After或另一套邻接API。ItemLabel复用独立PostSingular/PageSingular，不能用带“内容单项”context的裸键。
- RelatedDiscussions以type:id/version/editable，partial只清成功、409保选择、save中undo保新值、当前文章跨普通/overlay共享；SDK apiFetch body传object，不JSON.stringify。测试HTTP后直接写要新EF scope/version。Form无Bindable不套BoundBlockView，插件显式Bindable正常路径。
- Cookie匿名approved/pending成功+明确记住，站点保护/365dTimeProvider/HttpOnly/Lax/HTTPS，不认证。ShowCommentCookiesOptIn贯通DataJSON/Admin/API；Core/Aurora复用字段/账号/profile/CSRF logout。PostTerms只保存关系、approved counts bulk/memo、关闭期限strict/decimal；阅读时长只authored markup不SSR，按Content引用memo隔离draft。
- E041 embed导入仍丢caption；共享NumberControl拖/Shift/空/小数、E037/E039及其他冻结问题未关，不把E019清入口当整个项目完成。

## 工具速记

- 先rg --files真路径；PS rg目录+--glob，别把路径*当glob。ignored artifacts加--no-ignore。单次源读取≤80行；长HTML只Python提取小片段，不直接tail巨型行。Python显式UTF8且stdout设PYTHONIOENCODING=utf-8。
- client/editor cwd，pnpm exec tsc -p tsconfig.json --noEmit、ESLint显式路径（.cmd接数组可能合并glob）、vitest受影响文件。dotnet Release --no-restore --filter指定，日志artifact再tail且保存LASTEXITCODE；format仅include改动，禁反复全仓写；SourceMessages仅真正CRLF才考虑归一，防映射锁。
- i18n CLI编译 --root G:/Development/Project/NetPress --ui-output artifacts/i18n-批次/NpTextDefaults.g.cs；en/zh/POT真实出处/context一致、zh plural双form，entry不空行、EOF一个LF。图标改动才提取并node client/editor/scripts/icons.mjs。启动见.claude/launch.json。
