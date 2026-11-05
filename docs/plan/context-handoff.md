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

- 最新产品 **674bf34f**（35文件）：独立数学入口、安全MathML/原生LaTeX弹层/历史、非持久派生与保存基线。上一产品 **8c262536**（39文件）：归档/日历入口、共享原生周号及存储/路由、真实草稿预览、编辑器面板/画布、WXR和i18n/图标。之前日期层 **dcc7f8a0**，此前搜索9cac2673/182d909f、头像f95b0418、登录8ad34f97、导航标题a0679b56、游标cc0b9fde。
- **73核心/E019接通20/27/余7**：breadcrumbs、comments、icon、latest-comments、playlist、rss、social-links。E005另6 accordion/audio/details/file/shortcode/tabs。**14组修完待统一验/31未完**，E019仍inProgress，全项目/共享问题尚未完，fullProductAcceptance/servedAssetsRebuilt=false。
- docs32/45/freeze已同步；原始44/42/7/45发现库存和hash保留。新批只做定向开发检查，没有正式JS资产/浏览器/全套门禁。
- 当前无活跃代理（icon_registry_contract首轮只读已完，待复制REST/default-filters后定点续核）；无宿主/浏览器，docker ps仅共享WP/MariaDB，PG与Ryuk已自动清理。工作区除保护文件/cache外应干净。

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

## 674bf34f 数学契约与检查

- SDK新增BlockMath.Markup(latex,innerMathML)->安全math display=block或null，2公开符号同步。复用InlineMath的元素/属性/DTD禁用/外部资源拒绝/深度32/节点1024；latex≤4096，ML≤65536。仅块公式内style通过BlockCss.Declarations无资源白名单；旧InlineMath输出保持不变。Root类MathBlock，CoreBlocks登记及镜像content none，只fontsize/color+gradient/border/spacing/anchor，不暴露专门Inspector/工具栏。实际原生源码/artifacts/editor-next-query-source/wp-math/{block.json,style.css}。
- math.tsx选中后Popover下方textarea，Temml displayMode=true/annotate=true/trust=false/throwOnError=true，normalizeBlockMath复用客户端白名单。错误保latex、清ML并显示/播报，空预览零宽字符。**输入必须同步写latex+清ML**，之后async只无历史补ML；不可恢复“等async后才存源码”的丢输入bug。切块/删块/readonly/undo/Escape等永久作废输入旧请求。初始旧公式成功只写派生ML，允许多公式互不作废，readonly只预览。
- root新增canvas/math-projection.ts：严格mathInitialProjection元数据仅允许addToHistory=false + core/math的mathML AttrStep，不emitChange；源码/结构/别块伪用meta不豁免。**app/mount.ts也必须使用同一guard**，不能触发markBodyChanged/autosave；PostStore.applyMathProjection同步savedBody比较基线，只对同ID同latex且原ML空的Math字段投影，不吸收作者字段。属性复制顺序跟当前codec字段顺序，避免anchor/className导致JSON键序假脏；不能退回简单{...attrs,mathML}。RegionStore无基线比较，optional该端口。保存/预览/自动保存始终读取canvas.getTree。
- MathBlockTransfer：native div>math、旧rootmath均可导入，源码comment+MathML HTML分开存；safe CSS/anchor/class/metadata/未知style残余保留，公开/私有WXR能再次编辑；空公式自闭合配置保留。RootSDK/Blocks/Transfer/主题CSS皆root实施，Release零警告。
- 原生转换器 **artifacts/wp-source/wp-includes/js/dist/script-modules/latex-to-mathml/index.js** 与项目同为**Temml0.10.34**，纯本地JSDOM生成repo fixture **tests/NetPress.Content.Tests/Fixtures/wordpress-block-math.json** 10case=9有效ML/1抛错。\unknowncommand原生返回merror不是抛错，错误样本用\frac{。矩阵padding与\color颜色保留，原来inline sanitizer剥style不能直接用于块公式。
- 检查：新MathBlockTests单Site/单Fact覆盖安全攻击/限额、10原生case、访客/真实preview、新旧迁移/公开私有WXR及再编辑；和CoreBlockDefinition合2通过，既有结构文本/inlineMath后端1通过。前端**3文件25项**（math集中1、InlineMath4、app/mount20含新实际应用场景）；实际应用验证多旧公式自动补ML不脏、正文undo回干净、仅改标题保存仍带ML。最后anchor/className键序扩展只重跑该受影响应用1项通过，没重跑其余已过项。工作区typecheck+sample types、11TSeslint、新CSSstylelint、9C#format、相关Release0warning。9翻译键/4438资源/9前端回退、原生math图标单独新增至175。
- 源码hash与日志 **artifacts/editor-next-query-source/math-block-observations.json**；math-frontend-final.log（25）、math-derived-baseline-final.log（最后受影响1）、math-backend-final.log（2）、math-inline-backend-final.log（1）、math-build-final.log、math-format-final.log。Math无新数据查询，没有重跑PG。
- 真实边界：transform/position/math-depth等复杂MathML布局CSS仍被现有白名单剥离；通用contentOnly模式权限未补；未证明每个LaTeX表达式与原生视觉完全相同，源码/解析限额保留；全部主题/窄屏/IME/保存重开统一验收及正式资产未做。E019.math仅implemented-pending-unified-host-acceptance，不关整个E019。

## 下一批：core/icon（只读事实已收拢，尚未施工）

- 本地原生JS **34228–34665 edit、34669 metadata**；root已复制到artifacts/editor-next-query-source：icon.php、wp-icon/{block.json,style.css,editor.css}、icons.php、class-wp-icons-registry.php、class-wp-icon-collections-registry.php、icon-library-manifest.php、**wp-icon-library/88 SVG**；**刚复制 class-wp-rest-{icons,icon-collections}-controller.php 与 default-filters.php**，需复用icon_registry_contract做REST/加载hook定点续核（只读Terra显式model，无需再全巡检）。
- 原生UI从root/iconCollection和root/icon实体按collection加载，再客户端按name/label 300ms搜索；加载/无结果/空占位，选择/替换、水平/垂直翻转、90°旋转、Label重置及content-only工具栏。attrs icon无默认、flipHorizontal/Vertical false、rotation0、ariaLabel；无另造NP图标替代。
- **原生icon library不是@wordpress/icons工具栏集合**：manifest **88条**，路径wp-includes/images/icon-library，注册key **core/slug**。icons.php100–140注册core集合；166–216 wp_get_icon默认size24，缺失/空内容/无svg空串；block调用size=null，由dimensions.width画样式。label有值role=img/aria-label，无label aria-hidden=true、focusable=false。
- registry.php63–196：collection/name，name小写字母数字头尾、中间可_-；集合须预先注册，label字符串，content/file_path恰选一，禁止重复/额外参数。239–265安全白名单仅svg(class xmlns width height viewbox aria-hidden role focusable)、path(fill fill-rule d transform)、polygon(fill fill-rule points transform focusable)，无事件/href/外部资源/title；file_path延迟realpath、只读可读.svg。集合registry50–167仅label/description，注销集合同时注销图标。服务搜索name/label不分大小写。
- icon.php17–131颜色/背景/边框/padding/width样式投到SVG，margin/align留外wrapper，flip类、rotation rotate:Xdeg投到svg。supports anchor、ariaLabel、left/center/right、color无gradient、border、spacing margin+padding、dimensions.width。**SDK尚无图标集合/图标专用注册表**，root需按Shell构建期注册/冻结/模块SDK边界设计契约、安全清洗与目录API，再build通过派UI/场景。
- 下一步确认REST响应完整字段/权限/分页、核心注册hook与插件合法扩展。不要bootstrap参考WP，不从UI工具栏175图标假冒core88库，GPL来源注明沿仓库已有credits规范。
- 全局未结：E041 embed导入丢caption；共享NumberControl拖/Shift/空/小数、E037/E039及其他冻结项未关。不要把E019入口补齐算总项目完成。
