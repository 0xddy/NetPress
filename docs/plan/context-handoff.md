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

- 最新产品 **dcc7f8a0**：日期桶/跨平台IANA日期规则，22文件。前9cac2673搜索主提交、182d909f显式类边界；f95b0418头像、8ad34f97登录、a0679b56导航标题、cc0b9fde游标。搜索细节按需查这些提交/docs45，不重载全文。
- **70核心/E019入口17of27/余10**不变：archives、breadcrumbs、calendar、comments、icon、latest-comments、math、playlist、rss、social-links。E005另6项；整个总计划/共享问题也未完。**14组修完待统一验/31未完**，E019 inProgress；fullProductAcceptance/servedAssetsRebuilt=false。docs32/45/freeze已同步日期层检查，原始44/42/7/45库存/hash不改。归档/日历**只有共享日期前置完成，两个入口和周路由尚未写**，不要计新增入口。
- 新单Fact **ContentDateStoreTests** 分别在SQLite与PG各100000行通过；6时区×3粒度，每库18组桶数一致；完整年/月/日过滤、7种非法日期、极值、nullable发布时间、状态/作者/术语/Expression/身份缓存/NoCache/保存失效都测。参考容器纯PHP24case（8.3.36/TZ2026.1）独立核clock/offset/缩写/DST/PHP格式/ISO/Unix；没有WordPress bootstrap或DB写。
- 另 **33项** 原有受影响回归绿：DateArchiveAttachmentTests 1、QueryLoopBindingTests 1、PermalinkRouterTests30、ThemingTests.首页搜索404分页沙箱与核心兜底1。14个人工C#格式（最后仅test重排）、相关Release 0warning；SDK新增20符号在Unshipped。无本批JS/i18n/icon变更或正式SDK包/资产重建，不复用旧SDK包验收冒充新API验证。
- 两库串行单次读观测SQLite **83.75–194.69ms** / PG **35.50–104.37ms**，包含scope/物化及首条冷EF，独立oracle计算前停表；fixture正文很小，没有并发/p95，不是SQLite极限或正式性能门禁。证据artifacts/editor-next-query-source/date-{sqlite,postgres}-100k-final.log、date-regression-final.log、date-aggregation-observations.json（桶数/日志与源码hash）。矩阵后仅dotnet format whitespace改test，manifest单独记录前后hash，其余源hash严格核过。
- PG/ryuk已自动清理，docker ps只剩共享WP+MariaDB。全部子代理completed、exec结束，无宿主/浏览器。产品提交后仅用户doc33、AGENTS/CLAUDE/被拒删cache应脏，本handoff另提交。Goal active，无阻塞；本turn是实际核心实施与双库证据进展。

## 已落共享日期契约与踩坑

- SDK **ContentDateCounts.cs**：可选IContentDateStore : IContentStore，QueryDateCountsAsync(ContentQuery, ContentDateUnit.Year/Month/Day,ct)→IReadOnlyList<ContentDateCount(DateOnly Date,int Count)>，降序稀疏桶；年/月日期为桶首日。复用所有过滤/身份/Expression/NoCache，忽略sort/offset/page。通过IContentStore cast发现能力（沿IContentOutlineStore既有模式，不是新DI独立服务）。不得用QueryAsync分页读正文替代。
- **ContentStore.Dates.cs**复用CachedQueryAsync/BuildRows；SQL把本地YYYYMMDD除10000/100/1后GroupBy，单查询仅返回key/count。PublishedAt??CreatedAt。prefix含粒度/规范时区/时区数据版本，现QueryAsync/Outline的Year过滤缓存也加zone/version，防改时区复用旧结果。
- **Data/ContentDateFunctions.cs** EF函数np_local_date；SQLite **Data.Sqlite/SqliteContentDates.cs**在CommandInitialized每连接一次CreateFunction（ConditionalWeakTable），覆盖已打开外部连接；两个Provider.Configure都装拦截器。PG直接timezone→greatest/least边界→to_char YYYYMMDD→int，不安装DB函数/不迁移。upper是9999-12-31午夜，别改成带7位ticks的MaxValue（PG微秒可能进位）。
- **Data/SiteTime.cs** 用NodaTime **3.3.7 / TZDB2026f / CLDR49**，只Data加依赖/中央PackageVersion，SDK不暴露第三方类型。ZoneId接IANA/Windows名，未知UTC；LocalClock用IANA精确offset并钳制.NET范围；StartUtc用AtStartOfDay，重复午夜取早、gap取首有效时刻、整天跳过取下一有效日。ContentStore Year范围若Start==DateOnly.Min开放到UTCmin，9999年末开放上界；过滤直接PublishedAt范围OR发布时间null时CreatedAt范围，保持日期桶一致/不以coalesce包主索引列。
- 真实发现：Windows TimeZoneInfo把Nepal1985年末按现代+05:45处理，PG IANA按+05:30分属前一年。不能把TimeZoneInfo期望当跨库权威、删历史样本或放宽断言；改用随应用的IANA。新test独立TZDB oracle+纯PHP fixtureguard，覆盖Kathmandu1899秒跨年/1986跳时、Havana重复午夜、NY DST、Apia2011整日跳过。raw DateTime min/max也覆盖，两库通过。
- 同步核心：PermalinkRouter.Local用SiteTime.LocalClock；Blocks/PostData格式/机器值、WordPressDateFormat、ThemeRuntime日期值改用一致规则。PHP formatter精确offset/缩写/DST，移除手工zone缩写表；机器日期通过PHP c格式而不是DateTimeOffset构造，能输出Manila1844超过14小时/秒级历史偏移；U始终原始instant。
- **保留边界，不冒充全部历史格式完备**：SiteTime.DisplayTime是.NET显示桥，保本地clock，offset按.NET分钟/±14h限制归一；不要拿它做时刻运算，Unix应取原始输入。Liquid无offset字符串/time_zone过滤仍有Fluid/BCL路径，历史Unix精度待共享日期/主题集中核；DateArchive.End在最大可表示日仍不能构造下一DateOnly（查询路径已绕过，别再直接调用最大范围End）。目标PG/PHP与应用TZDB版本另有差别，当前只证明所列6时区/fixture，不扩成所有未来规则都实测。
- **恢复网络**：NuGet按命令代理127.0.0.1:10886实际拒绝连接；确认后命令级HTTP_PROXY/HTTPS_PROXY/ALL_PROXY清空、NO_PROXY=*，restore成功（api.nuget.org跳Azure中国镜像），没改global。Git依旧遵用户先每命令proxy再根据失败处理。不要用关NuGetAudit绕过网络。
- C#源码/fixture路径见上；新test一个Fact/一个Site，env NETPRESS_CONTENT_DATES_POSTGRES=1用Testcontainers postgres:17-alpine（**只root执行**），NETPRESS_CONTENT_DATES_ROWS默认2000可100000。代理content_date_scene返修2轮已完，后续根源问题由root接手。

## 下一批：真正接通归档/日历与周路由

- 已集中发现/记录，不重新做浏览器巡检。Native cached JS **artifacts/wp-source/wp-includes/js/dist/block-library.js** archives5534–5730/calendar14073–14195；root已copied **artifacts/editor-next-query-source/archives.php/json、calendar.php/json、general-template.php、functions.php**。默认可读既有冻结截图。Core Renderer/SDK/路由必须root做并**build Blocks通过**，再派独立Sol UI/场景；不要以日期层绿就直接下放未设计周契约。
- archives：displayAsDropdown=false、showLabel=true、showPostCounts=false、type='monthly'，UI四种yearly/monthly/weekly/daily，无专门toolbar，支持anchor/align/边框/间距/排版/颜色。label=Archives，隐藏screen-reader-text；dropdown占位Select Year/Month/Week/Day；空列表No archives to show，下拉即使空仍保占位。计数NBSP+(N)，wrapper list/dropdown两种。
- **周不能用ISO周/日URL冒充**。functions.php **7181 _wp_mysql_week**：WeekStart Monday→MySQL WEEK(date,1)（0..53、首周4天），Sunday→WEEK(date,0)（首Sunday周1、此前0），Tue..Sat→WEEK(DATE_SUB(date,INTERVAL start DAY),0)。general-template.php **2393–2428**按该week+**原日期YEAR**分组，用get_weekstartend(**functions.php587**)与GeneralSettings.WeekStart 0..6画范围；href **/?m=year&w=week**。平移跨年可能同(year,week)非连续，不要凭ISO猜；week0必须保留。现DateArchive/RouteValues/ContentQuery仅Y/M/D，无Week；下一步root设计周过滤/分页/标题/日期上下文，核WP_Query对w=0与is_year/date标志（可root复制class-wp-query.php只读，禁止bootstrap）。新的日期Day桶可一次读后按原生键合计；路由过滤可同年多个UTC半开范围，不能每一天SQL。
- calendar：attrs month/year无默认，无专门inspector/toolbar；color/typography/align/anchor，无spacing/border。calendar.php25–42只有month+year同时给且固定链接结构含%year%/%monthnum%才使用；Editor JS取**外层正在编辑的post的date**临时覆盖SSR attrs，page类型不取，不能拿query item日期或写回month/year。PHP本身还用当前日期归档上下文，否则现在；空站visitor无输出，已登录提示隐藏，editor placeholder No published posts found。
- general-template.php **2505 get_calendar**：caption月年，表头scope=col/aria-label，今天td id=today；有文章日链接aria-label=Posts published on 日期，无title。前/后导航到最近有post的月份，不是简单±1月。可共享月桶一次判断是否有文章/邻月，再当前月Day桶一次；不一日一查，也不查正文/标题。时间取TimeProvider与SiteTime。
- 公开WXR动态块self-close仅配置，unknown/native style残余/metadata保留；记得导出**外层名单+switch**都接，CoreRenderer.ContainsQuery也加避免父静态cache。Native icon确认现有集合是否有archive/calendar，改icon才生成。入口接好后再增加核心/17of27计数；SDK日期前置不计入口。

## 搜索接续要点（已落，按需查提交）

- GET /search?q=；默认全公开类型含page，post_type单公开类型/any、分页保留，未知内部404。query复杂对象/数组仅保数据，任意过滤与跨站实体ID映射未宣称实现。4位置/文本/placeholder/icon/px/%/reset/语义search；only-button first-open then-submit、Escape/focusout、多表单CSP脚本；Native无位置/icon toolbar，手柄alignright左其余右，不依据RTL。
- Contextual.Import regularAlign由Search/Avatar共用，普通对齐不生textAlign/blockWidth。生成样式只精准搬color/border，has-margin-*留outer，customCss后续同名声明留outer。NP显式同名class可渲染保留；公开WXR的同名生成/作者类仍归一，留共享迁移修复，不临时加影子协议。Search本批旧证据2前端场景+33后端、21键/4404资源、173图标，具体见9cac2673/182d909f与docs45。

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
