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

- 最新产品 **6f0b415e**（49文件）：88原生SVG内容图标库、SDK/Kernel注册目录与安全SVG、授权API、画布/全屏选择器/工具栏/label/宽度及迁移。上一产品 **674bf34f**（35文件）：独立数学入口、安全MathML/原生LaTeX弹层/历史、非持久派生与保存基线。上一产品 **8c262536**（39文件）：归档/日历入口、共享原生周号及存储/路由、真实草稿预览、编辑器面板/画布、WXR和i18n/图标。之前日期层 **dcc7f8a0**，此前搜索9cac2673/182d909f、头像f95b0418、登录8ad34f97、导航标题a0679b56、游标cc0b9fde。
- **74核心/E019接通21/27/余6**：breadcrumbs、comments、latest-comments、playlist、rss、social-links。E005另6 accordion/audio/details/file/shortcode/tabs。**14组修完待统一验/31未完**，E019仍inProgress，全项目/共享问题尚未完，fullProductAcceptance/servedAssetsRebuilt=false。
- docs32/45/freeze已同步；原始44/42/7/45发现库存和hash保留。新批只做定向开发检查，没有正式JS资产/浏览器/全套门禁。
- 当前无活跃代理（icon_editor_leaf两轮返修、icon_content_scene、breadcrumbs_frozen_contract两次只读均已完）；无宿主/浏览器，docker ps仅共享WP/MariaDB，PG与Ryuk已自动清理。工作区除保护文件/cache外应干净。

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

## 6f0b415e 图标契约与检查

- 新SDK **NetPress.Icons.IIconRegistry / IconCollectionDefinition / IconDefinition / IconSvg**，IShellBuilder.Icons，49新符号Unshipped。Name=collection/slug，两段1..100、小写字母数字头尾内部_-；core保留核心。Collection与Definition带PluginId，reg覆盖来者伪值。先集合后图标、重复/未知/无效拒绝、删集合级联，Shell冻结后只读。RootBlocks.Icons.IconRegistry实现IPluginScopedRegistry，CoreIcons.Contributor在插件Configure前登记；不可暴露运行file_path。
- CoreIcons内嵌**Icons/core-icons.json 88项**，与工具栏**179 glyph**是两套。coreLabel=WordPress。原始manifest/icons在artifacts/editor-next-query-source/{icon-library-manifest.php,wp-icon-library/}。可重生成：`python -I src/NetPress.Blocks/Icons/extract.py <manifest> <svg-dir>`；已hash相同，读文件不执行PHP/不连参考站。GPL来源/版权见同目录README；wp-icons/extract.py新增block-library自有icon glyph解析，另flip-horizontal/flip-vertical/rotate-right，单独提取没全库重排。
- IconSvg只svg/path/polygon（g剥组保路径）、SVG/空namespace、受限attrs，DTD/外部资源/事件/href拒绝；输入65536、源元素1024/深度32（**未知节点也预检**）。原生会剥svg.fill与path.clip-rule，按同规则；路径fill额外无资源CSS验证。RootSVGlabels从wp_get_icon约定：非空非'0' role=img/aria-label，移hidden/focusable；否则hidden=true/focusable=false移role/label。
- API /api/v1/icons rawarray，?collection或/icons/{collection}，?search按name/本地化label不分大小写；/icons/{collection}/{icon}单项；/icon-collections及/{slug}。登录且任一登记type.EffectiveCapabilityType.Edit才可；401/403/404。DTO只有name/label/content/collection及slug/label/description，无分页切片/totalheaders。新JsonSerializable属性**必须放既有ApiModels.cs的ApiJsonContext声明**，不能在另一partial声明再附属性（System.Text.Json generator报重复hintName ApiJsonContext.Boolean.g.cs）。
- RootIconBlock把colors/border/padding/width/rotate/flip投SVG，outer只margin/align/id/customCss。只移除supports第一次同值声明，不能把作者customCss后续同值也删；前后端已一致。width内部可选CSS字符串，迁移映射style.dimensions.width。无/missing访客和preview空，UI自己占位；ContainsQuery加入icon防父静态缓存跨目录。
- **默认variation core/info**，属性icon本身无默认。JS34766 default；example48px非默认宽度。CoreBlocks与mirror同DefaultVariation，已测真实插入。空/缺失60×60占位对角path M60 60 0 0，有placeholder类/blur100px/height:auto，非三角形。
- client icon-library.ts每View懒取选中项并共享inflight；名字含_且逐段encode，不可退回无_正则。打开全屏库才取集合/列表，客户端300ms搜索、初20项渐进、当前项滚动定位。Toolbar flips/rotate/choose/replace；正常Label帮助/重置；DimensionsPanel只core/icon增加Width、不加SDK通用Width、无slider、支持高级CSS/清除。两轮返修已过：first-match CSS、aria双向、legacy bindings实际disabled、tabs roving/id/aria/方向/Home/End；root后补placeholder。通用contentOnly模式未新增，边界保留。
- IconBlockTransfer动态selfclose只配置，width映射及清除不复活，**无效style.dimensions.width必须保为未知残余**（RemoveWidth仅剥有效映射）。顶层已知非法width不保证保留。公开/私有迁移换图标仍可编辑。customCss保存/导入要显式AllowCustomCss，别把权限清洗误判丢值bug。
- 新IconBlockTests一个Site/Fact（含纯SDK/standalone reg阶段）：安全/限额/88库/伪PluginId/core保留/移除冻结/只读、作者与subscriber权限、全目录/集合/搜索/单项、真实visitor/preview/零SQL、WXR与再编辑、width清除及残余。连CoreBlockDefinition/BlockRegistry共**3通过**。UI **4文件57唯一检查**；首轮catalog旧标题搜索漏已存在query-title3变体，断言改精确key后仅重跑7；placeholder补完仅重跑icon1，其余通过复用。typecheck、11TSeslint、2CSS、19C#format、相关Release0warning。
- 107新翻译键（88图标label+集合/元数据/UI/API），4545资源、15前端回退；工具栏179。证据 **artifacts/editor-next-query-source/icon-block-observations.json**；icon-{build,backend,format}-final.log，icon-frontend-final.log原首轮56pass1stale-fail，icon-catalog-final.log7pass、icon-canvas-final.log最后1pass。别误称首轮全绿/重复跑全suite。尚无新浏览器、正式bundle/全门禁，no PG needed（纯目录，无新存储）。E019.icon只是pending-unified-host-acceptance。

## 下一批：core/breadcrumbs（冻结G05，已收拢只读事实，尚未施工）

- **不是G03**，docs45:298 G05，E019缺入口既已冻结。不重浏览器整巡检。root已copy **artifacts/editor-next-query-source/breadcrumbs.php** 与 **wp-breadcrumbs/{block.json,style.css,...}**；JS block-library.js **7130–7483**。Terra breadcrumbs_frozen_contract两次只读已完，无代码写入。
- attrs默认prefersTaxonomy=false、separator='/'、showHomeItem/showCurrentItem=true、showOnHomePage=false。context postId/postType/templateSlug；动态无save。Inspector前三项+逐项/全部reset，advanced另两项；全reset只前三项，空separator失焦恢复/。无专用toolbar。Editor占位Home、Page或Category或Ancestor/Parent、Current按上下文/层级/术语，SSR 400ms后旧内容淡化，loading/error状态。详情抽样读JS7210–7475，不凭摘要写。
- **PHP路由优先** render19–154：先全局front/home/search/404/archive，只有else单篇支读block.context postId/postType；Query item内也被外层route优先控制。首页默认空；静态首页分页才加页码；posts page可加page_for_posts标题；search截10词；404 Page not found。
- PHP82–148：缺context/文章即空；非层级有parent时用parent建路径，current标题仍原文章；无parent非层级选分类，否则无分类选祖先，剩余prefersTaxonomy决定。可加post-type archive；正文/评论分页优先cpage。
- PHP221–315：is_paged/create_page_number_item/create_item/get_post_title/get_hierarchical_post_type_breadcrumbs；分页current链第一页并附页码；get_post_ancestors反序各permalink；标题fallback286–291。330–484 term祖先+archive：日期年/月/日，m参数回退，paged附页码；taxonomy/type/author取queried object，paged current链第一页。
- PHP500–595：仅publicly_queryable且show_in_rest分类，遍历get_the_terms直到首有项、首term为默认；filters可指定tax/term，祖先逐个读。未见批量/极值上限，不把原生N+1抄成本项目新增负担；root核SDK已有能力再定共享投影/批量祖先设计。
- PHP154–211输出：showCurrentItem=false直接pop末项，空不输出；nav aria-label Breadcrumbs > ol > li > a或span aria-current=page。allow_html标题wp_kses_post，其余esc_html、URL esc_url；separator反斜杠/双引号转义为CSS变量，::after content var(--separator,'/')，flex-wrap；无SVG。特殊控制字符与CSS安全尚需root核，不直接照搬潜在CSS注入。
- 现SDK坐标：Content/ContentOutline.cs:9–26含Id/ParentId/Type/Slug/Title和IContentOutlineStore；IContentStore.cs:14、Taxonomies/Term.cs:299、Menus/Menu.cs:261。先rg现有Ancestors/parent projection/term bulk，避免每层正文+术语查询或无授权全站读。SDK/查询/路由/主题核心必须root实施并build通过后派UI/场景。
- 必接CoreBlocks/Names、CoreBlockRenderer.ContainsQuery、HtmlBlockConverter与WxrExporter动态白名单+switch、CSS/本地mirror/控制台和canvas/i18n。Preview REST外层route与postId上下文如何按Native工作待核；不能随意用当前query item替代外层route。
- 全局未结：E005另外6项；E041 embed导入丢caption；NumberControl拖/Shift/空/小数、E037/E039与其他冻结问题未关。仅清E019入口不等于总项目完成。
