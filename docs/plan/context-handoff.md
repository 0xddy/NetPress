# NetPress 当前接续记录（2026-11-06）

## 用户与执行约束

- Goal active/unlimited：连续完成所有仓库内总计划，自动下一项；无定时、不等提醒，npm暂缓、不push。分支week4-editor，G:/Development/Project/NetPress。
- **整个模块集中发现记录→冻结→集中修复→最后统一全测**。编辑器E001–E045发现已冻结，docs/plan/45-editor-issue-audit.html及editor-discovery-freeze.json为准，不重新整巡检。开发只编译/类型/lint/受影响场景；全部修复冻结后才全前端、Debug/Release、format-all、正式JS/SDK资产、真实Chromium/宿主CLI/访客/窄屏统一验收。
- agent.md：root架构/SDK/存储/内核/主题/安全/跨模块核心，核心build通过后派叶子。Terra只读gpt-6.1-terra；Sol实现gpt-6.1-sol high；fork none、显式model、文件单写者、最多两轮返修。外部调用/提交/删除仅root。中文XML、TimeProvider、模块仅SDK、PublicAPI Unshipped同步、JSON DTO set、一Site一场景Fact。
- **保护用户docs/plan/33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md，不stage**。Git外网先每命令proxy http://127.0.0.1:10886，不改全局；代理拒绝连接时允许据实处理。NuGet曾按命令清HTTP_PROXY/HTTPS_PROXY/ALL_PROXY、NO_PROXY=*成功，不禁用audit。
- 共享wp-reference-wordpress-1 / wp-reference-db-1只读。root docker cp出及无WP bootstrap的纯PHP计算、MariaDB纯字面量SELECT可用；不改站点/容器数据。已批准例外：手机图片链接保可用输入宽度；删当前导航覆盖层返回原文章并保引用。
- artifacts批量删除和client/npui/icons/wp-icons/__pycache__/删除曾被自动审批拒绝且已告知，**不重试/绕过**；cache不提交。导入extract.py先sys.dont_write_bytecode=True。
- 无主动压缩工具，不宣称已压缩；本记录收拢后自动下一批，系统压缩后从此继续。中文commentary≤60秒；源码每次约80行，小量精准HTML片段；rg --files先定位，不猜文件名，PS rg目录+glob不用含*路径。pnpm.cmd多个文件需显式参数，避免数组被合成一个glob。

## 最新实际状态

- 最新产品 **8c262536**（39文件）：归档/日历入口、共享原生周号及存储/路由、真实草稿预览、编辑器面板/画布、WXR和i18n/图标。之前日期层 **dcc7f8a0**，此前搜索9cac2673/182d909f、头像f95b0418、登录8ad34f97、导航标题a0679b56、游标cc0b9fde。
- **72核心/E019接通19/27/余8**：breadcrumbs、comments、icon、latest-comments、math、playlist、rss、social-links。E005另6 accordion/audio/details/file/shortcode/tabs。**14组修完待统一验/31未完**，E019仍inProgress，全项目/共享问题尚未完，fullProductAcceptance/servedAssetsRebuilt=false。
- docs32/45/freeze已同步；原始44/42/7/45发现库存和hash保留。新批只做定向开发检查，没有正式JS资产/浏览器/全套门禁。
- 当前无活跃代理（最后icon_math_frozen_contract只读已完）；无宿主/浏览器，docker ps仅共享WP/MariaDB，PG与Ryuk已自动清理。工作区除保护文件/cache外应干净。

## 8c262536 契约与证据

- SDK DateArchive.WeekNumberFor(DateOnly,DayOfWeek)->int?，WeekDays(year,week,start)->IReadOnlyList<DateOnly>。Monday用MySQL WEEK(date,1)，Sunday WEEK(date,0)，Tue..Sat用WEEK(date-start,0)，结果0..53及最小日期平移null；日历年不是ISO周年，同年同周号可能两段。
- ContentQuery.Week/WeekStart nullable。必须Year；start空由IGeneralSettings解析；WeekPredicate合并连续本地日为最多两段UTC范围，直接PublishedAt或null时CreatedAt。复用EF/权限/缓存，key含resolvedstart。DateArchive query route仅m/year + w 0..53；WeekArchiveFor与PageFor保留m/w及分页。**原生w=0按全年**：Route.Week=0保留URL，FromRoute.Week=null；直接SDK Week=0仍真筛周0。
- 日期层来自dcc7f8a0：可选IContentDateStore cast、Year/Month/Day SQL一次GROUP BY，SQLite连接函数/PG原生表达式。Data用NodaTime3.3.7/TZDB2026f/CLDR49统一IANA，Windows名称映射；SiteTime.LocalClock/StartUtc精确历史及午夜gap/重复/Apia跳日。**不能用TimeZoneInfo作历史oracle**（尼泊尔1985曾真实不同）；DisplayTime只显示桥，不能做精确instant运算。DateArchive.End最大日期仍无下一日，查询已绕过。Liquid无offset字符串/time_zone及历史Unix精度待后续。
- ArchivesBlock属性displayAsDropdown=false、showLabel=true、showPostCounts=false、type monthly。支持yearly/monthly/weekly/daily，空列表div、下拉仍占位、NBSP计数、原生支持/重置/五种align。周标签取分组最早日稳定显示；原生SQL代表日不确定，此差异明列边界。
- CalendarBlock属性month/year无默认，只有permalink含%year%和%monthnum%才使用；编辑只读**Options.Context外层post**快照未保存PublishedAt，page不覆盖，query item不替换外层，不落盘属性。当前年月/日期路由、周推月份、WeekStart、today、有效日aria、最近有文章的邻月。空访客无输出、登录提示、preview原生图标标题占位。颜色移至table/th，排版在外层；无专用设置/工具栏。归档→日历单向转换重置配置，保NP身份、锁与allowed限制。
- CoreBlockRenderer.ContainsQuery、公开WXR名单+switch、HtmlBlockConverter普通align已接；动态只导配置。CategoriesAssets既有CSP访客脚本扩展np-archives-select，未建重复脚本。archive原生图标单独提取，174图标；25翻译键/4429资源/16前端回退。
- 单新Fact **ArchiveCalendarTests**：SQLite与PG17各1/1通过；161纯MariaDB独立周参考含5null，两时区×七WeekStart真实EF、w0/1分页、四粒度列表/下拉/数量/空态、日历导航/颜色、**真实preview API**未存post日期/page/query外层隔离/无写回/token门槛、十块五align公开/私有迁移。PG仅root执行env NETPRESS_ARCHIVE_CALENDAR_POSTGRES=1。
- 另33回归（CoreBlockDefinition/PermalinkRouter/DateArchiveAttachment/QueryLoopBinding）通过。前端date-widgets.test.tsx单集中场景1/1，含readonly/重置/预览/转换undo/remove锁/父allowed。typecheck、7TSeslint、新CSSstylelint、JSsyntax、16C#格式、相关Release0warning通过。
- 日志/最终源码hash **artifacts/editor-next-query-source/archive-calendar-observations.json**，同目录 archive-calendar-{sqlite,postgres,regression,build,format}-final.log。运行后仅test whitespace和生成文案/refs改动，已最终build/format核对，manifest明列。此前日期十万行日志与date-aggregation-observations.json仍在：SQLite83.75–194.69ms/PG35.50–104.37ms，6zone18组/库；小正文无并发单次含首冷，**非p95/SQLite极限**。
- 原生缓存：artifacts/wp-source/wp-includes/js/dist/block-library.js（archives5534–5730/calendar14073–14220），artifacts/editor-next-query-source/{archives,calendar}.{php,json}, general-template.php/functions.php/class-wp-query.php/class-wp-date-query.php/calendar.css。zh_CN.mo及block-library-zh-CN.json只读复制，翻译用gettext上下文。原生周helper functions7181，get_weekstartend587；WPquery946–967/2135–2145。
- 剩余边界：任意queryvar如w-only跨年查询未映射，**不能误断言原生404**；非UI alpha/postbypost和原生query-filter hooks未实现；公开WXR共享normalizer合并同名authored/generated样式类边界；实际主题/窄屏/访客导航/历史/保存重开仍统一验。

## 下一批入口（已只读收拢，尚未施工）

- 优先 **core/math** 或icon（root定核心后build再叶子）；依已冻结E019不重新整巡检。Terra icon_math_frozen_contract已完，仅事实定位无代码改动。
- WP本地 block-library.js **34228–34665 icon edit**、34669 metadata：icon从core-data root/iconCollection与root/icon实体按collection查询，并非NP内置图标。搜索name/label、300ms防抖、加载/空结果；选择/替换、水平/垂直翻转、90°旋转、Label可重置、content-only工具栏同设；未解析/空图标占位。attrs icon无默认、flip两项false、rotation0；anchor/左右中对齐/颜色/边框/间距/宽度。服务端PHP/安全/图标注册集合来源尚未核；不得把NP图标当原生实体等价。需要root只读copy WP icon.php/json/css/图标注册源码（尚未做），无bootstrap。
- WP **40637–40820 math**：latex无默认、mathML从math内HTML提取。选中textarea实时转换**displayMode=true**；错误清MathML保latex并提示；空预览零宽字符；latex空保存null，否则div>math display=block。anchor/边框/颜色/间距/字号。**原生不是行内公式**，不能直接声称现有已等价。
- 本站已知复用：client/editor/src/schema/inline-math.ts、InlineMath.tsx（实际路径先rg --files定位）temml **displayMode=false、throwOnError=true、trust=false**；src/NetPress.Sdk/Blocks/InlineMath.cs 安全MathML；Transfer/Html/HtmlBlockConverter.cs约1123处理行内。下一步root抽样读安全契约/原生保存HTML，再设计block注册、MathML清洗/迁移、独立textarea UI。冻结docs45 G11/G15仅缺专用入口确认，内部行为细节仍留统一验收。
- 全局未结：E041 embed导入丢caption；共享NumberControl拖/Shift/空/小数、E037/E039及其他冻结项未关。不要把E019入口补齐算项目完成。
