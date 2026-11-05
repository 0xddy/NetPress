# NetPress 接续记录

## 术语查询完成与下一入口：标签云（2026-11-05，优先于下方历史）

- 最新产品提交 **18a70e49** `补齐术语查询原生模板上下文与作者控件`。分支week4-editor；当前源码**58核心**。docs45/32与freeze修复检查点已同步：**14项已修待统一验／31组未完**；E-045八子项均专用实现，尚无整批完整门禁和真实浏览器验收，不标最终关闭。E-019的term-name/count/description同步完成，与more/nextpage共5/27，**余22项**。历史发现44/42/7/45和8a75107a快照不变。用户doc33与未跟踪AGENTS/CLAUDE仍保留；不push/不publish，npm暂缓。目标仍active，自动下一项，不能停等用户。
- root SDK：TermOrder追加Id/IdDescending/Include保持旧数值；TermQuery新增AncestorId、IncludeEmptyAncestors、Unpaged。TermStore一次轻量树查询计算后代/非空祖先；原直接数量不改。Include先过滤有效ID、按首次选择顺序分页再取实体，0或未知ID空命中；不分页显式忽略Page，普通大页码无整型溢出。旧调用默认行为保持。BlockDefinition/Builder/Manifest/API/TS镜像新增Ancestor，非direct Parent；TermQuery/TermId/Taxonomy/Term快照上下文常量公开API同步。
- root Core TermsQueryBlocks：原生termQuery对象默认{perPage10,taxonomy category,order asc,orderBy name,include[],hideEmpty true,showNested false,inherit false}，容器tagName div/main/section/aside，延迟frame按容器共用查询；模板平铺UL/LI，传termId/taxonomy及快照，不做叶子N+1。独立include强制输入顺序并忽略nested；层级非nested顶级；真实归档inherit忽略配置taxonomy/include，层级取直接或全部后代、扁平全部。0全部，导入正数超SDK页上限亦保范围。无结果不造内容。名称只读p/h、可链接，无target/rel；数量直接0有效，圆/方/花/尖/无括号；描述安全清洗，归档回退autop。原生textAlign类接通；多种查询和动态叶子进入ContainsQuery，祖先缓存不吞查询。
- root TS核心：schema NodeSpec.ancestor、canInsertAt和ancestorPlugin统一守护粘贴/移动，容器中间层合法；旧孤立导入不删除且仍可编辑/删除/历史，纯文字/属性不重扫结构。canvas/query与共享PostTemplateView支持混合文章/术语上下文和结果选择，UL应用实际wrapper样式。原生term-template默认gap1.25em由C#/TS layout计算一致处理，不污染存储。TermsQueryView的实际DOM跟随HTML元素切换，独立undo/redo已实测。
- root Transfer TermsQueryTransfer：五种Gutenberg身份保留，term-template只保存孩子、父保存静态标签+孩子、三叶自闭合；不烘焙实时LI。公共外观复用现有文本/分组投影。公开WXR映射post_tag↔tag，公开/私有_blocks都重映射include，缺失保0避免扩大。新同站场景已覆盖层级/空祖先/顺序分页/0全部/大页码/安全描述、实际分类与标签归档、孤立块空输出、真实文章请求、公开及私有WXR身份和样式/元数据往返。
- Sol terms_query_ui完成，**1轮返修**（菜单显隐及inherit条件），无活跃写者；归还BlockPanel/BlockTools/views/index及3个新组件/新CSS/单条真实画布场景，root已审/补HTML标签切换及API内部tag测试夹具。两starter/name+count flex组、设置菜单显隐/重置/默认恢复、选择顺序、反向hideEmpty/max0、readonly/binding/锁/历史、名称levelOptions和数量括号、三叶只读与空结果/点击链接均接通。现MountContext无templateSlug，TemplateEditorPage是文件编辑器，所以不露无功能inherit入口，保留导入true并隐藏taxonomy/include，SSR真实归档能力已成。未来有实际模板块宿主再接该条件入口。
- 原生证据root与Terra均已view 007/531 terms-query；缓存JS77957–79700、artifacts/terms-query-source的JSON/PHP和class-wp-term-query.php已核。父terms-query.php实际不存在，不代表无块，原生JS保存Tag+InnerBlocks。层级hideEmpty先保有非空后代的空祖先再分页，showNested最终仍平铺。无需重复发现/写共享容器。
- 开发验证：**4个唯一前端文件7检查**（terms-query整场景、祖先场景、既有查询场景、layout4），最新HTML标签变更只复跑新场景通过；Root最终tsc及所改18个TS定向ESLint通过，Sol新CSS Stylelint通过。后端**3个唯一场景**：新TermsQueryTests、CoreBlockDefinitionTests、既有BlockLayoutTests，最后追加外观/实际API ancestor断言仅复跑受影响2项过。Admin/API/Blocks/Transfer/Content.Tests及依赖Release零警告；21个C#格式verify通过，最后2测试文件再次verify过。37键编译至4233条，临时UI artifacts/i18n-terms-query，不覆写正式UI默认文件。未build served JS/CSS/SDK资产、未完整门禁/浏览器集中验收。无活跃exec/宿主/浏览器；agents均completed。
- **下一入口已准备：E-019 core/tag-cloud（标签云）**，直接续核心实施，不再全量巡检。root已view冻结007/456-native-gap-36-tag-cloud-7e55c84a-inserted.png：空态“此处尚没有可显示的内容”，设置分类法、同排最小/最大尺寸8pt/22pt、项目45范围条与数框、显示标签计数、高级；有设置/样式页签。已只读docker cp shared wp-reference-wordpress-1到artifacts/tag-cloud-source：tag-cloud.php、tag-cloud.json、category-template.php，未写共享容器。缓存JS76481–76550元数据、76552–76752控件，CSS4976+；无需重启浏览器。
- 标签云原生契约已核：numberOfTags默认**45**、min1/max100，taxonomy默认post_tag（本站应内部tag、公开往返映射），showTagCounts false，smallestFontSize8pt、largestFontSize22pt；default/outline两样式。supports anchor、align true、margin/padding、lineHeight/family/weight/style/transform/letterSpacing、border；**没有颜色/通用fontSize/TextDecoration能力，不盲拷Typography整包**。可选分类法原生过滤show_cloud（当前SDK/API是否等价要root定契约），选择占位-Select- disabled。字号单位任一改变时另一个保持数字并同步单位；可用主题单位加pt。Settings4项原生ToolsPanel：taxonomy、font size(双输入同项)、number、show count，逐项取消须reset+隐藏，resetAll恢复五默认。父P动态仅渲染链接，不保存实时结果，REST空态文本而访客空输出；单元取smallest字符串后缀，参数值用floatVal。**待root读取category-template.php:716–794(wp_tag_cloud),795(default_topic_count_scale),845起(wp_generate_tag_cloud)**：按数量选top再按名称输出、缩放公式/取整、标题与计数读屏及outline CSS必须复用原生事实，不猜公式。TagCloud源PHP已完整可读；尚无标签云产品修改/代理。
- 没有可调用的主动压缩工具，不声称已经手动压缩；本记录是批次后接续摘要。下一轮按本入口继续，不请求用户提醒或批准。E-019其余22候选完整列表在artifacts/admin-wp-remaining/editor-full-audit/native-entry-evidence-review-035.json，rows[].type；不要只看不存在字段name而输出空对象。冻结问题事实保留在docs45，当前状态看repair-progress和freeze.repairCheckpoint。

## 最新文章完成开发检查（2026-11-05，当前工作区优先）

- 在98acda31/bf3bebc0后完成E045.latest-posts；本检查点提交以git log为准。**13项已修待统一验/32组未完，E045七子项已专用实现，剩terms-query**；当前C#核心53，历史发现44不改。保持整个模块发现冻结E001–E045→集中修复→全部代码冻结后一次完整门禁/宿主验收；开发仅编译/类型/受影响场景。不push，保用户doc33、AGENTS/CLAUDE。
- root新LatestPostsBlock/CoreBlocks/TS登记：独立content-none/widgets，原生所有attrs/default，featuredImageAlign特别**显式Default=null**（Enum工厂缺省会自动left），layout+blockGap true。QueryBlock.Build复用查询，只publish、精确分类category__in不含子类、作者/排序/数量；批量UserQuery.Ids和新增MediaQuery.Ids取作者/特色图，MediaLibrary按ID先过滤再Count/分页（SDK Unshipped同步）。仍沿用ContentQuery总数契约，不虚称native no_found_rows已实现。
- 摘要/全文/密码/标题hook/站点日期/媒体对齐尺寸链接接通。自动摘要访客按本地化WordCountType（en words/zh characters_excluding_spaces，实际wp_trim_words字符也计空格）安全Unicode rune截；手写摘要不强截，访客保格式、预览去标记。**原生Edit39594+先取REST55字摘要再split空格**，预览单独照此处理，保原生与访客不同规则；没文章预览返回Html.Empty供SDK空态。full_post传PostData.ContextFor当前项、不可变ID渲染栈阻循环，不污染外层owner。
- SDK BlockRenderContext新增ContentRenderer/RenderContentAsync，CoreBlockRenderer注入同Run动态正文渲染、合并正文extra上下文用于hook扩展，保当前样式/资源/缓存标签，不嵌无nonce<style>或另开渲染Run。ContainsQuery加categories/latest-posts，父HTML缓存不可跳过动态查询。所有新SDK API同步Unshipped，核心Release已过。
- **纠正准备阶段Terra未找到项**：WxrImporter已经有UsersByWordPressId（MapUsers155–187）及NavigationTerms((raw taxonomy,SourceId)→本地ID)（ImportTerms238–269）；root复核后直接复用，未重复造映射表。HtmlConvertOptions新增MapTermId/MapAuthorId，ImportContents接既有字典。LatestPostsTransfer原生自闭合保作者设置/外观/metadata，不烘焙文章列表；source数字作者/分类跨ID映射；无法映射分类保id0/作者保-1空命中，不扩大为全站或碰巧选本站同数ID；旧postLayout/columns迁当前layout。WxrExporter三动态块共用自闭合分支。
- Sol latest_posts_ui新增6文件（Panel/CSS、View/CSS、Tools、真实scene），root接BlockPanel/createNodeViews/BlockTools；专用list/grid替换generic LayoutToolbar。四组ToolsPanel、单项/分组reset与一次history、条件隐藏保值、真实QueryTermPicker/RefControl、PreviewClient取消/迟到/重试。两次返修已用完，后续root接手：1补原生对齐四图标、25/50/75/100%尺寸预设/默认宽高、移除Full（latest Edit会过滤full）、单维输入不联动；2 CSS改实际NP类而非stub WP类、relative .8125em/featured范围/读屏隐藏、尺寸UI>=1可清空（SDK min0保native缺省0百分比兼容）。root补手机非responsive grid<=600px单列。通用LayoutPanel保留：native block-editor95899+确有inherit/constrained切换，不能误隐藏。
- 原生root已view007/140截图，只读docker cp latest-posts-source/{block.json,latest-posts.php,formatting.php,zh_CN.mo,zh_CN-block-library.json,zh_CN-block-editor.json}；未写共享容器/重启发现。WP core MO核by=作者：、密码句、WordCountType；block-library和block-editor JSON核整个文章/最大字数/分辨率/来源图片help/图片尺寸预设。26键compile4196，临时UI artifacts/i18n-latest-posts，不覆写真UI默认文件。
- 开发检查：4唯一前端文件15项（latest1、categories1、BlockTools10、LayoutPanel3）通过；最终返修后root仅复跑latest1，12:44输出通过，CSS两文件Stylelint通过。typecheck及新6/根接线4文件ESLint均过。**3唯一后端场景**：新真实站点从媒体ID批量筛选、分类/作者/状态精确查询、摘要/密码/图片/全文样式&当前文章/匿名HTTP，到无NP元数据且重编原WP作者/分类ID的公开WXR导入、缺失空命中/预览空态、legacy布局/递归保护；核心镜像；旧BlockLayout完整缓存/修订场景。旧两能力断言（枚举未设默认、全核心仅group支持Layout）按native更新后仅失败项重跑。最终最新scene session82056及12:44 no-build复跑terminal0；旧layout75017 terminal0。Content.Tests及依赖Release零警告，14C#格式/verify通过。
- 末尾补核NP私有正文通路：BodyOf解析_netpress_blocks也必须换作者/分类ID；已让LatestPostsTransfer.RemapFilters复用到公开HTML和原始JSON两通路，不把本站扁平外观再当WP样式重投影。原scene追加带私有JSON且原站ID重编的第二次WXR导入，确认两ID及customFontSize保留。最后该完整场景session56928 terminal0；仍3唯一后端场景，不拆测试或重复全门禁。格式化触发4处嵌套单行语句IDE0011，已加大括号并编译通过。
- 当前无exec运行，无活动叶子，无浏览器/宿主QA。未完整前端/Debug/Release/format全集/Chromium/host+CLI门禁、未served JS重建，绝不以旧freeze包冒充修后验收。**下一入口terms-query**：其下term-template/name/count/description都还未注册，不能用文章query/ContentPage回退；SDK应有独立术语上下文。复用现成ITermStore及新PublishedCountsAsync、terms-list数据、WXR MapTermId；原生两变体名称/名称+数量。先root建契约并编译，再Sol叶子。E019其余25候选及其它32组按依赖继续。没有主动压缩工具，本摘要用于系统压缩接续，不因此等待用户。

## 下一项准备：最新文章（2026-11-05，未开始产品施工）

- 当前HEAD产品检查点 **bf3bebc0**（术语列表），前一 **6e84b471**（阅读更多）。除本接续记录外仍只有用户doc33及未跟踪AGENTS/CLAUDE；没有最新文章产品改动。goal仍active，自动下一项，不要等待用户/搞任务定时；无活跃子代理或exec。当前E045剩latest-posts/terms-query两种，核心52；13项待统一验/32组未修，完整门禁留全部修复冻结后。
- root已view原生007/140-native-gap-12-latest-posts插入截图，侧栏为内容/元信息/特色图片/排序筛选四个ToolsPanel，工具栏列表/网格。root只读docker cp原生PHP和metadata到 **artifacts/latest-posts-source/latest-posts.php、block.json**，未改共享容器。Terra latest_posts_mapping已完，但未独立view截图/审计，不替它宣称已实测；以root视图和已有冻结证据为准。
- 原生缓存block-library.js **38831–38896** metadata：categories对象数组、selectedAuthor未设、postsToShow5、displayPostContent false/radio excerpt/excerptLength55、displayAuthor/Date/FeaturedImage/addLinkToFeaturedImage false；order desc/orderBy date，imageAlign未设、size thumbnail、width/height null。当前metadata**不登记postLayout/columns**，使用layout support；PHP230+兼容旧postLayout=grid/columns，当前layout.type/columnCount/minimumColumnWidth优先。39198–39495四ToolsPanel和条件控件；excerpt range10–100词，隐藏只改开关不抹参数，面板重置才清；39542–39639预览筛分类ID/author/order，工具栏列表/网格，未见crop能力，不能造入口。
- PHP45+ Query只publish/ignoresticky/no_found_rows；特色图先批量prime，图对齐/尺寸max-width/max-height与标题可访问链接。作者“by %s”、站点日期格式；摘要get_the_excerpt，自动截断才添带读屏标题Read more（rel noopener），手写摘要不强截，密码文案This content is password protected。full_post设文章上下文，使用post ID渲染栈保护递归并恢复外层上下文。root已读PHP20–260，尚未落最新作者/渲染/传输契约。
- 可复用QueryBlocks.cs QueryBlock63、PostExcerpt298、Featured332、PostData404+（当前模型缓存/路由、日期FormatDate、受限摘要）。**PostData.Excerpt566+按字符截、手写摘要返回原值，乘length*4的早停会使int.MaxValue溢出，别直接用极值取全文**；最新文章需按原生站点词/字符口径处理截断与more条件，不能照搬默认120。ContentQuery105+支持AuthorId/TermFilters/排序，结果含总数，目前没找到no_found_rows能力，不要虚称已有。UserQuery.Ids可批量取作者；MediaQuery181+暂未见IDs字段，批量特色图需核实/设计，避免不必要N+1。
- WXR入口需root核实并设计：HtmlConvertOptions在HtmlBlockConverter.cs15–27，只有RewriteUrl/MapMediaId/MapContentId；**没有MapTermId/MapAuthorId**。WxrImporter155–182 UsersByLogin=login→新ID、298–338/1189 TermIds=(taxonomy,slug)→新ID、1233AuthorOf(login)，Terra未见原数字ID映射。最新categories对象id、selectedAuthor数字以及后续terms-query.include[]跨站往返必须考虑真实ID映射；不要仅保原ID假称公开往返正确。当前converter/exporter不存在显式latest-posts字符串分支（root rg已核），回退由通用子树/HTML路径，具体须按源码追。动态专用块最终应原生自闭合保存作者设置，不保存预览文章列表。
- 前端复用inspector/query/QueryPanel.tsx570–620分类/作者部件、terms-list.ts共享术语数据；根已泛化QuoteInlineEditor/默认变体能力供后续使用。下一步root先定核心模型/跨站ID映射与renderer并编译，之后按agent.md给Sol清楚叶子UI契约；不要重新巡检模块/重放旧QA或提早跑全门禁。没有主动压缩工具，本记录用于系统压缩后接续。

## 分类/术语列表接续（2026-11-05，当前 Git 工作区优先）

- 在阅读更多提交 **6e84b471** 后补E045.categories，当前检查点提交号以git log为准。保留doc33/AGENTS/CLAUDE用户改动，不push。整体仍13项已修待统一验、32组未完成；E045已有6子项专用实现，剩latest-posts、terms-query。当前C#登记52，发现44快照保持。始终沿用冻结E001–E045，开发只编译/类型/受影响场景，整批代码冻结后统一完整门禁与浏览器宿主验收。
- 新CategoriesBlock/Assets/categories.js：实时列表/下拉、分类法/空项/层级/顶级/计数/可格式化标签、当前term标记及链接。访客CSP脚本只排一次，250ms change等待Escape取消（仅页面交互，不是用户禁止的任务定时）；空集合保标签不造下拉。Native PHP只读docker cp到artifacts/categories-source，包含block.json、categories.php、category-template.php；没有共享容器写入。057-native-gap-06-categories截图root与Terra/Sol均view，缓存JS14344–14677复用，不重启发现。
- SDK新增ITermStore.PublishedCountsAsync(taxonomy,bool includeDescendants=false,ct)，TermStore实现固定两查询：轻量术语树+流式已发布关联；祖先链仅按term预计算，HashSet给父子重复关联去重，不加载正文、不逐术语查。直接计数与原查询路径保持。所有新增SDK API同步Unshipped。BlockVariation.IsDefault与builder.DefaultVariation/API响应/TS目录支持默认变体省略重复入口；**原Variation五参可选重载保留**，避开二进制变动及RS0027。categories提供terms(tag)/categories(category default)两入口。TaxonomyDefinitionResponse新增set ItemLabel并由TypeEndpoints本地化，保持既有构造器。
- 分类画布/侧栏与terms-list数据store由Sol categories_ui新增6文件，已完。按EditorView共享分类法/术语分页缓存，分类法分槽隔离迟到响应、可重试，层级Map避免O(n²)，空父级有非空子项时保留。所有控制默认显示/条件显隐，逐项/全部重置保label和样式、隐藏项保值。标签复用root泛化QuoteInlineEditor(options attribute/label/withoutInteractiveFormatting)、QuoteFormatDetail/Toolbar/Canvas，不复制嵌套PM；原quote/pullquote仍用默认citation。屏蔽链接/脚注及粘贴交互。绑定/只读、live属性、邻DOM均验证。
- CategoriesTransfer原生自闭合保存作者设置、外观、metadata，不保存实时列表。TaxonomyNames.Import/Export把原WxrImporter/Exporter私有映射归一，categories沿用post_tag↔tag等约定。BlockSanitizer标签span保空白。
- 定向验证：5个唯一前端文件19项（categories scene1、pullquote1、read-more1、catalog7、serialize/canvas-content9）通过；最终新增默认入口断言只复跑categories1。typecheck、所改TS ESLint、两CSS Stylelint、访客JS node --check通过。后端2个唯一场景通过：新实际站点从公开API检查ItemLabel/默认变体，到父子重复/草稿/隐藏/层级/顶级/下拉/空集合/CSP资产/真实文章HTTP/去NP元数据公开WXR/取消发布后计数；核心镜像。补SDK兼容重载和空集合后只复跑新场景通过，最终session24415 terminal0。Blocks/Content/API/Transfer及Content.Tests依赖Release零警告，19C#定向格式verify通过。17键compile4170，临时UI artifacts/i18n-categories，不覆写实际UI默认文件。
- 未完整前端/Debug/Release/Chromium/宿主CLI门禁，未served JS重建或修后页面验收；不拿旧freeze资产当修后验收。当前无exec运行中；所有已派叶子完成。**下一入口**E045.latest-posts或terms-query；Terra已有只读映射见本会话消息，term-template/name/count/description原生源码77957/78172/78390/79438，当前src/client无注册；term-link未找到。terms-query原生两变体名称/名称和数量，需专用term上下文，不能用文章query冒充。剩E01925候选与其它32组继续按依赖修复。无主动压缩工具，不宣称手动压缩；按此摘要自动接续。

## 阅读更多接续（2026-11-05，当前 Git 工作区优先）

- 用户再次强调整模块集中发现→记录冻结→逐项修复→最后统一测试；本轮继续使用已冻E001–E045，不重启发现或反复全量门禁。13项已修待统一验/32组未完。E045五子项media-text/pullquote/preformatted/verse/read-more专用实现已落，整体不关闭。当前C#核心51，发现44历史快照不改。
- 本检查点在1817fdd1之后，具体提交号以git log为准。新增ReadMoreBlock/CoreBlocks登记、TS inline content、无href画布锚点、原生设置/样式页签。复用ContentBoundaryPanel的noTeaser/target单控件重置，target非_self视为修改，自定义target仍可重置。原生Enter末尾插段落、内部和Shift换行、IME/绑定/只读/父约束、边界禁止合并；不创建嵌套link/footnote，富粘贴去交互，CtrlK请求及时清掉。没有客户端取文章预览，不写死href。
- 服务端从PostData.CurrentAsync读取真实文章/循环项、打content缓存标签，已有模型免再查；链接独立于摘要。读屏后缀含经过Title hook的标题，空题回退ID；原生空content或字符串0用默认Read more。ReadMoreTransfer安全投影外观及作者content/linkTarget/metadata，WxrExporter原生自闭合保存，没有运行时href/标题。清洗复用span保首尾空白。
- 原生证据已view 007/375-native-gap-30-read-more插入截图；缓存block-library.js68266–68394、block-editor.js73025–73084、style4298+。root只读docker cp原生PHP到artifacts/read-more-source/read-more.php，未修改共享容器。PHP无rel，不自行加；当前作者metadata无justify控件，不臆造。
- 开发检查：5个唯一受影响前端文件73项（read-more/blocks/paste html/content-boundary/BlockTools）通过；最终CtrlK请求补断言后仅复跑新scene+BlockTools11项。类型、所改TS ESLint、新CSS Stylelint通过。后端2项（新真实站点空摘要/双查询项链接/匿名请求/去本站meta公开WXR导入/当前链接；核心镜像）通过，Content.Tests及依赖Release零警告；9个C#定向format与verify通过。6键compile4153，临时UI artifacts/i18n-read-more。未完整门禁/served JS重建/浏览器验收。
- Sol read_more_ui完成5文件并回报，无活跃写者。Terra taxonomy_block_mapping只读提取剩余categories/terms-query实施坐标，复用冻结证据及缓存源码/007截图，不新发现或启动宿主。**下一入口**：E045剩categories/latest-posts/terms-query3种，先分类与术语查询；E019其余25候选及其它32组按依赖继续。保持用户docs33、未跟踪AGENTS/CLAUDE不提交，不push。没有主动压缩工具，不宣称压缩；继续按本记录接续。

## 最高优先约束

- 持续完成总计划仓库内剩余项，自动下一项，不提醒/定时；npm对外发布暂缓。**整个块编辑器发现清单已冻结为45项，进入集中修复阶段**：按docs45及editor-discovery-freeze.json依赖顺序修产品，最后整批代码冻结后统一门禁。开发中只编译/类型与受影响定向验证；已有证据直接复用，避免重复成功保存链/全量测试。
- 台账docs/plan/45-editor-issue-audit.html，实施日志docs32，产品发现基线249f8051，冻结提交8a75107a；branch week4-editor，修复检查点最新提交以git log为准。当前已有实际产品/测试修复，见下方接续。保留用户docs33及未跟踪AGENTS.md/CLAUDE.md，不push；外部Git每命令代理http://127.0.0.1:10886。
- agent.md：root架构/核心；Terra只读gpt-6.1-terra，Sol叶子gpt-6.1-sol/high，fork none显式model；同任务最多两轮返修后root接手。SDK/TimeProvider/DTOset/中文/Release零警告。不要宣称root已切Astra。本轮代理均已completed，状态以list_agents为准。
- 用户例外：手机图片链接保留可用宽度；删当前导航覆盖层返回原文章并保留引用，不复刻WP错误页。
- 没有主动压缩工具，不声称手动压缩；本文件是接续摘要。旧artifacts批量删除auto-review曾拒绝且已告用户，不绕过重试。共享wp-reference-wordpress-1/DB不动；私有QA精确归属清理。

## 预格式和诗接续（2026-11-05，优先于下方历史）

- 前轮c7899032后本轮完成E045.preformatted+verse，最新提交以git log为准。当前13已修待统一验/32组未完不变；源码核心50，历史发现44/42/7/45冻结8a75107a不改。E045已mediaText/pullquote/preformatted/verse四partial，另4（categories/latest-posts/read-more/terms-query）未修；E019更多/分页两入口已修待验、另25候选继续。用户docs33/AGENTS/CLAUDE保持不动，不push/不publish，npm仍暂缓。
- root核心C#：CoreBlocks Names/注册两类content richtext、Inline content；PreformattedBlock用原生pre/专用类，受限富文本保空白，手工HTML输出遇首LF额外补一个（HTML解析吞一个规则）；RichTextSanitizer对新两content及pullquote value/citation复用span包裹清洗，保首尾空白；Theming原生pre-wrap、preformatted背景默认padding/verse继承字体+minWidth1em/wordbreak。Admin列表摘要及PostData.Excerpt读取content，旧text回退保留。没有SDK公开API变化，仅SDK SourceMessages新增8文案。
- root Transfer新增PreformattedTransfer（复用既有Quote/Text外观投影，公开pre原生结构，metadata保留，去wp/np base class混入custom）；HtmlBlockConverter Gutenberg两类及经典专用/混合pre都独立映射，真正纯pre>code才Code。ProjectInline BR→LF保强斜/行内code两侧正文；WxrExporter从可信renderer取pre内容并补首LF输出。新公开WXR去本站meta再导入、首/末空白/Tab/LF/inline code/两类型/外观/metadata/实际文章请求均成。旧E024代码22块场景只将4个已不再回退的类型/content断言改为真实专用契约，其余code样式/公开往返不改且通过。
- root TS镜像为两类inline content，schema whitespace pre而非code，专用toDOM/parseDOM（raw PRE排除真正sole CODE，已知rich pre整体code仍保身份），verse共享文字对齐。serialize/inline.parseInline须检查spec.whitespace===pre显式full，否则实测折叠LF/Tab/空白；已修。schema code mark不再一概拒绝所有pre父，仅真正普通代码壳禁止；否则实测DOM往返丢inline code。canvas/blocks原生pair：pre from code/para/verse只content+anchor、pre to para/code/verse带共同作者attrs；verse↔paragraph携带外观并映射textAlign/align。换入两类将hard_break变LF；pre→code用codeInlineFragment且formattedText，保持实时marks和重开一致（初实现只attrs存伴随格式，真实场景复现丢实时marks已修）。新pair独立history；heading不直接进两类型，pullquote仍只有para/heading对。
- Sol preformatted_editing仅3新文件preformatted.ts/css/test.tsx，root已审并接create.ts nativeSelectionPlugin之后。插件精确Enter/ShiftEnter/第三Enter删末双LF并新paragraph、纯文本粘贴含JSON、同类前后merge双LF且保inline对象，尊重parent allowed/template锁/两块binding；不自造Tab插入，原生Tab是wrapper焦点导航。绑定NodeSelection允许整块删除，拒内部Enter/paste，不能将旧允许删除误判成merge拒绝失效。真实同一canvas挂BlockTools/BlockPanel，完整空白/格式/IME/键位/粘贴/merge/对象/锁/allowed/转换/JSON DOM/普通code段落隔离；1整场景非碎片it。Agent已completed，所有核心返修root负责，未用第二轮。
- root后补HTML剪贴板实证：jsdom直接pre首LF经innerHTML roundtrip同值false。serialize/clipboard新增preservePreHtmlNewlines仅新建输出DOM调用一次；接现有footnotes clipboard serializer与cleanPastedHtml返回之前（清洗parse也会吞一LF，须再次输出补偿），不改画布DOM。paste/html显式只保已知pre/verse class、合法anchor及verse对齐，不放任任意style。原生class整体<code>内容也不再误识普通Code。整场景增真实serializeForClipboard→clean→HTML string再parse，首LF和全code正文两类均保留。
- 同批修补pullquote citation脚注：canvas/footnotes与C# FootnoteDocument把该富文本出处同quote html处理，避免引用编号仍9；新pullquote既有场景末尾增双脚注编号/正文，后端新pre/verse同站末尾增pullquote value/citation两引用保存断言，均成。pre/verse正文按注册richtext自动进入现有脚注扫描。
- 原生证据root已view wordpress-007/351-preformatted、544-verse插入截图；block-library.js61965–62145/80029–80210；两类merge双LF、preserveWhiteSpace、纯粘贴；block-editor.js73025–73084精确第三Enter，46110/46141为Tab焦点导航非插tab；style.css4107+/5242+。Terra preformatted_verse_map只读completed。8键PO/POT/SDK/TS compile4147，临时UI输出artifacts/i18n-preformatted，不覆写UI默认文件。
- 定向证据：最新7前端文件124通过（preformatted/pullquote/blocks/paste html/clipboard/canvas-content/segments），typecheck及所有改TS ESLint、新CSS Stylelint通过。Content.Tests 3唯一场景（新pre/verse首LF/公开WXR/文章HTTP/脚注，旧E024代码22块，核心镜像）通过；脚注补丁后仅复跑新场景再过。Blocks/Transfer/Admin Release均零警告，12改C#定向format已执行，最终verify已通过，计划锚点/50核心/13项及diff-check亦通过。未完整门禁、未build served JS/CSS/SDK资产、未启动浏览器/宿主/私有Docker，禁止用旧freeze哈希假验新产品。format session15370已terminal0（Admin build和format均0）；测试session71965/78678亦terminal0，无active session。
- **下一入口**：E045剩4种先read-more独立动态链接（现post-excerpt是先摘要才带link，不能当原生read-more）；然后categories/latest-posts/terms-query真正专用作者与动态语义。复用native-partial-author-gap-review-045、007截图及本地缓存原生注册/save，不重启发现。按agent.md root核心先实现编译再派叶子，最终整批代码冻结一次完整门禁+集中真实页面验收。当前没有主动压缩工具（已查工具清单），本文件是接续摘要，不声称已压缩。

## 引文专用块接续（2026-11-05，优先于下方历史）

- 前轮46e5070b后本轮完成E045.pullquote专用实现，最新提交以git log为准。13已修待统一验/32组未完不变；当前核心48，发现44/42/7/45快照不改。E045已mediaText+pullquote两partial，另6（categories/latest-posts/preformatted/read-more/terms-query/verse）未修；E019的more/nextpage已成待宿主，其余25候选未完。
- root C# CoreBlocks/PullquoteBlock定义value与citation始终richtext、Inline value，不生成正文paragraph children或citationFormat；支持原生align/背景/颜色/排版/间距/最小高/边框，figure>blockquote>p/cite。Theming基础1.5em/1.6+4em纵padding，旧solid-color外壳/blockquote/p规则保留，未加入旧theme.css上下4px边框。Admin ContentListExcerpt与PostData.Excerpt识别value；现有ContentStore搜索本就只标题/手动摘要，不假称已扩正文索引。
- root Transfer Pullquote helper先识别经典专用figure（早于媒体探测，不把行内img抽出），Gutenberg独立转换；QuoteTransfer加pullquote可选模式并补style.typography.textAlign读取（原quote亦受益）；TextBlockTransfer.Export扩专用figure，不复制新导出器；WxrExporter用可信renderer取内blockquote，保metadata与公开原生注释。新同站场景真实保存/文章请求不改body/新旧quote并存/空cite/BR/格式/外观/metadata/无本站meta再WxrImporter/经典inline-image均成。
- root TS镜像/DOM parse+serialize/views及BlockPanel接线：复用QuoteCitationView和QuoteInlineEditor，不新增第二套cite editor；新pullquote空cite按选区显示、非空常显，内部BR和citation末尾Enter后paragraph单独历史。普通quote仍走原citationFormat/literal模式；hard_break仅放入pullquote的inline文档表达式，避免普通quote旧格式被改。父readonly/binding写入守卫及layout重绘接通。citation选择检测只查选区祖先，不每块findById造成O(n²)。
- 新整场景发现并修两真问题：createCanvas曾仅options.plugins存在才启bindingsPlugin，当前无预览宿主亦保护绑定正文（原生产本来启用）；pullquote写cite不能沿用quote session open meta，否则清空离块不隐藏。原生transforms root补到blocks.ts/BlockTools：单paragraph/heading->pullquote保inline/anchor，多paragraph同级->一个pullquote中间BR；pullquote正文/cite分别转paragraph或heading，空值正确，禁止quote/list/code互转、锁/绑定/父约束。新类型事务独立closeHistory。
- Sol pullquote_ui_scene仅新pullquote.css/test.tsx、quote-citation.ts加CSSimport，root已审；同一真实canvas场景+真正BlockPanel/BlockTools/QuoteFormatToolbar涵盖双编辑区格式/链接/BR、DOM/选区保持、readonly/bindings、出处显隐、Enter/undo、JSON/DOM唯一value、原生单/多选菜单转换及完整undo与锁。一次补充返修用于扩transform断言已成，无未解代码问题。root CSS补legacy solid-color字号token（32px）避免stylelint硬值；最终出处实际主题字号仍待统一宿主。
- 原生证据：Terra pullquote_contract_map只读completed，root已view 007/366-native-gap-28-pullquote-7e55c84a-inserted.png；缓存block-library.js62815–63065：无InnerBlocks，supports/单p+cite、选中或非空显、变换；style.css4116+、theme.css151+、editor.css2070+。不重启发现/不跑旧导入/不改共享Docker。新6中文/英文PO+POT/SDK/TS资源compile4139，临时UI输出artifacts/i18n-pullquote，不改UI默认文件。
- 验证：4前端文件108个唯一case通过（pullquote/blocks/bindings/segments）；后加transforms后仅受影响3文件101检查100先过、旧五种变换期望故障，更新六种并仅复跑该case过，复用未受影响7bindings。最新typecheck+所有改TS ESLint+new CSS stylelint通过；后端3唯一case（新pullquote WXR、旧quote WXR、核心镜像）通过；Admin/Theming Release零警告；10个改C#定向format verify通过。新WXR前期metadata/textAlign缺口真实复现已修，不修改失败预期掩盖数据。无active工具session、无浏览器/QA私有容器，agents均completed；未完整门禁、未build served JS/CSS/SDK资产。
- **下一入口**：E045 preformatted/verse专用作者模型（E024已修兼容code的BR/格式保真，不能重复关闭），先复用native-partial-author-gap-review-045与007截图/本地原生注册和save，root核心模型/渲染/导入先编译再独立UI叶子。仍按45冻结清单集中修，最后整批代码冻结统一完整门禁/实际宿主。无主动压缩工具，本记录是接续摘要，不声称已压缩。

## 更多与分页接续（2026-11-05，优先于下方历史）

- 最新已提交7b805a52（媒体文字链接/设置重置/焦点拖动，99定向检查通过）；此后root与Sol content_boundary_ui完成E043/E019.more+nextpage，最新提交以git log为准。保留用户docs33及untracked AGENTS/CLAUDE，不push/不发布。当前13已修待统一验/32组未完；E019/E045仍施工。源码核心47，发现44/42/7与8a75107a快照不改。
- root核心：新增SDK BlockContentPagination.CountPages/GetPage（已同步PublicAPI），仅顶层分页，忽略开头一个边界并保连续空页；Blocks专用More/NextPage登记与renderer，ContentBodyProjection只在PostContent入口、非preview、实际文章正文处理，归档摘要+customText链接，单篇noTeaser/锚点/分页链接。Theming已有Content模型下传，避免投影重复读库。Routing支持?page=N；ContentQuery单篇Page恒1，RequestContext页数校验404并清内容，避免把文章正文页数当文章查询偏移。Transfer同时保Gutenberg/经典more/noteaser/nextpage，公开WXR带原生注释及attrs，comment文本中--安全分隔。
- root镜像schema/definitions、DOM parse/serialize、view/BlockPanel接线；nextpage进独立content_body组，仅文档根可插、Group拒绝，不把原生core/post-content父名强塞本站不存在的作者父类型。More multiple=false/className=false/visibility=false；nextpage className/visibility=false，既有HTML编辑白名单自然无两者。Sol仅5新叶子文件：ContentBoundaryView+CSS+1整场景、ContentBoundaryPanel+CSS；root已审diff，移除测试NodeView override并改测试真正BlockPanel来验接线。输入/IME/Enter单独历史、相邻DOM、binding/readonly、toggle/两reset均通过；无新增碎片场景。12译文进入中英PO/POT/SDK及TS生成资源，compile4133；临时UI输出在artifacts/i18n-content-boundaries，不覆写既有UI默认文件。
- 原生依据：007真实More/nextpage插入截图（root/agent已view）、缓存block-library.js MoreEdit43946+/nextpage51300+；Terra more_nextpage_mapping只读docker cp三PHP到artifacts/more-nextpage-source，原生post-template317–379及924+、class-wp-query4932+分别核more/noTeaser和分页边界。未重跑发现/原导入夹具、未修改共享容器。
- 定向验证：前端4文件61项/typecheck/所改TS ESLint/两新CSS Stylelint通过；Content.Tests Release及依赖编译零警告。后端4个唯一场景（新WXR+实际站点HTTP单篇/两页/404/数据不变/归档renderer/preview/经典及空页/无本站meta再WxrImporter；旧WXR总场景；旧FrontController；核心镜像）均已过。首次核心镜像因Names顺序/旧“所有块都有class”断言失败，已改正确原生契约并仅复跑该项通过。root最后补404清Content断言后该完整场景再次通过（session8755 terminal exit0）；不重跑其它已成3项。
- 定向format whitespace已对本次13个C#文件执行；末尾小修后的verify-no-changes及diff-check均通过，计划锚点/13项/47登记检查通过。未完整门禁、未build served JS/CSS/SDK、未启动浏览器/宿主QA，绝不拿旧freeze资产假称修后验收。所有agents均已完成，无浏览器/私有容器活跃；最后dotnet test session8755已结束，无运行中session。
- **下一入口**：继续冻结E045其余7partial，建议先pullquote（现quote回退保富文本但缺figure/value/citation专用作者），以及preformatted/verse专用类型；先复用已冻native-partial-author-gap-review-045和007截图及缓存源码，不重启整模块发现。核心契约root先实现编译后再派独立UI叶子。E019其余25候选及其它32组按依赖续修；最终整批代码冻结再统一验收。

## 媒体与文字接续（2026-11-05，当前 Git 工作区优先）

- 当前12项已修待统一验：E003/009/016/018/021/024/028/030/033/034/035/044；其它33项尚未完成，E045仍施工中。新增一个core/media-text使源码核心登记45，原发现44/42/7/45及8a75107a冻结快照不改。不要重启发现矩阵或跑完整门禁；整批修复冻结后统一宿主/CLI/Chromium等。
- root本轮真正实现原生专用块而非临时组合：C# CoreBlocks登记、MediaTextBlock renderer、BlockSchema链接安全、Theming BlockBaseCss；TS definitions/schema/media-text.ts、canvas/media-text.ts命令、allowed-blocks动态限制扩展；root接views/index、BlockPanel、segments。没有SDK公开API改变；SourceMessages.g.cs只加12个译文。
- 全部使用原生属性mediaId/mediaUrl/mediaAlt/mediaType/mediaPosition/mediaWidth/mediaSizeSlug/mediaLink/linkDestination/href/linkTarget/rel/linkClass/isStackedOnMobile/verticalAlignment/imageFill/focalPoint/useFeaturedImage/allowedBlocks。宽度模型0..100保历史，作者UI15..85；左右DOM顺序同原生，移动CSS600px堆叠，video保controls及原生残留imageFill class。特色图读当前post context/featuredMediaId，不把动态src写作者attrs，挂media缓存tag。
- root MediaTextTransfer.Import/Export及HtmlBlockConverter/WxrExporter消除静态figure被default frame.Children Group回退吞掉的根因。可映射媒体ID/重写URL，保alt、视频、唯一正文、布局/链接/焦点/特色图。TextBlockTransfer仅新增可选preserveTypography=true给此块，默认不改现有group语义；保四侧margin和字体外壳。来源为已采原生007截图/055结构夹具和本地缓存WP注册/save函数，未重跑QA。
- Sol media_text_view新增view/css/1整场景：空态上传/库/特色图、异步/绑定中途改变又撤回保护、稳定正文DOM/选区、视频实例保留、临时拖宽一次历史/取消、只读销毁。root第1轮返修修普通stored mediaUrl优先于asset variant，与后端一致；featured用variant/asset。此agentcompleted，未用第二轮。
- Sol media_text_controls新增Panel/Controls/CSS并扩两既有大场景；支持width/stack/fill/focal/alt/resolution、左右/垂直、库/上传/URL/featured/link及allowedBlocks。root审修reset.mediaType=null、选择在途store订阅永久失效（防source/binding变后又撤回）。root将sharedChange改用setBlockAttrs并稳ID/当前选择，保持共享颜色等守卫；AllowedBlocksDialog新增live editable守卫。所有agentcompleted，无活跃工具/宿主。
- root后补网页粘贴集成：mediaTextDOM带媒体引用类；cleanPastedHtml只识别真实media-text外壳+直接figure/content结构，保安全重建的class/grid/focal/mediaId/video，不放行任意style/events。序列化/粘贴同一场景核源图/链接/布局/正文不复制。
- 开发证据：11个受影响前端文件224通过；typecheck和变更TS ESLint通过，新CSS Stylelint在client/editor运行通过（client根没有stylelint，不再误跑）；i18n compile4121/新增12键。Content tests新WXR完整场景和核心登记/缺省值契约共2项通过；Blocks/Transfer/Theming Release零警告；Content项目定向format whitespace通过。新WXR场景含真实存储、媒体上传、动态特色图render/cacheTag、原生公开HTML导出、去本站meta再WxrImporter导入，非浏览器UI验收。未build served JS/CSS/SDK包，不拿旧freeze003哈希宣称修后宿主通过。
- 当前开发检查点已提交（最新以git log为准），只保留用户docs33和untracked AGENTS/CLAUDE；不push、不发布。docs45/32/freeze状态已更新到12/33，E045.mediaText有明确remaining，不声称已完整复刻。摘要是接续文件，没有主动压缩工具。
- 媒体与文字内部控件续修：root新增MediaTextLinkControl替代通用openLink，按本地WP ImageURLInputUI源码保popover及预览、文件/附件目标、edit空草稿/空提交取消、target/REL/class即时修改、unlink保其余设置；复用现有CSS。Sol media_text_panel_fidelity完成菜单/重置与焦点imperative拖动，root已审diff并修恢复/预览整数百分比及fill关闭清空objectPosition。所有默认菜单项保持显示；不是显示/隐藏菜单。单项/全部重置绑定守卫一次事务，拖动不污染正文DOM/历史，取消或来源/绑定/权限变化恢复当前模型。
- 本次受影响segments/BlockPanel/media-text view三文件99通过；editor typecheck、五个TS ESLint及Panel CSS stylelint通过。未build served资产、未启动宿主/浏览器，不重跑全门禁。仍12项已修待验/33未完，E045.mediaText仅待统一宿主验，其它7个partial尚未修。最新提交以git log为准，保留用户33/AGENTS/CLAUDE。
- **下一入口**：E043 more/nextpage真正摘要/分页结构契约，不能只存HTML注释假称修复。Terra more_nextpage_mapping只读定位现有冻结证据/源码，待其回报后root设计核心（本次不重启发现）；其它七种partial E045和33组照冻结台账按依赖推进。

## 输入历史修复检查点（已提交 e93f118d，历史）

- 发现已冻结；不要重启发现矩阵。当前11项已修待验：E003/009/016/018/021/024/028/030/033/034/035，其余34项尚未完成修复。完整门禁与宿主对照留整批修复代码冻结后，不为每项重跑全套。修复状态见docs45#repair-progress；freeze JSON原ledger SHA是提交8a75107a的CRLF检出快照，新增gitBlobSha256明确LF Git对象，statusAtFreeze是历史状态；13份artifact索引（含产品旧冻结）hash重核通过。
- 根因/实现：create.ts最先同步原生Enter/Backspace/Delete文字选区，跳过导航NodeSelection/IME/嵌套编辑器；lists.ts普通单段相邻项用joinTextblockBackward。E018旧定向失败确为正文/-BODY，修后正确整段+空段。嵌套列表仍旧回退，不因此关闭E001。
- navigation-menus.ts在规范化菜单正文未变时保留投影，避免内部首段重建ID令父属性历史映射失效。旧实现定向复现overlay仍never+ID变；修后never/always一次undo/redo/undo全PM恢复，另一画布子项同步及菜单/文章隔离成。
- Canvas.tsx保留真实dialog.np-picker[open]来源工具栏。E030实际路径VideoControls.replace，不是VideoView.pick；旧集成夹具焦点移至宿主picker即卸载工具栏，修后取消/第二媒体ID和URL/说明海报保留/一次历史通过。VideoView守卫未改。
- GalleryLinkControl父设置和子链接两次closeHistory；既有图库场景核完整PM中间态2undo/2redo。BlockFormats/canLink及WpLinkPopover支持折叠文字点链接、建议标题，现有范围链接保字。SearchControl新增clearOnEscape默认true，只有全局InserterLibrary主搜索false；SecondarySidebar返回顶部插入器按钮、其它搜索行为保持。mount场景桌面/390px核取消/回焦/快捷键/一次历史/Escape，无真实浏览器验收。
- E003仅两CS：截图进程Guid+Interlocked序号+CreateNew；quote全流程catch采只读DOM形状/焦点/选区和唯一失败图，诊断及清理不覆盖原异常。Sol Release构建零警告错误和定向whitespace通过，未启动E2E浏览器。
- E016 root新增ungroupBlocks:Command到canvas/blocks.ts：单个Group原位提取，保子ID/顺序、多选/历史，检查父allowed/schema、父和组templateLock、移除锁及直接孩子move/remove锁。Sol已完成BlockTools/ListView两菜单及既有测试、中英两键与POT和两生成文件；真实快速组合→解组测试暴露历史合并，root在解组事务closeHistory修复，不给测试加人工边界。UI两文件28测试成，已审diff。
- E009只给group/overlay-close的专用属性排除列表加elements，不删正文/插件对象属性；没有为两行低影响改变新增碎片测试，现有BlockPanel47项成，宿主原始JSON入口及保存仍待统一验。
- E024 root HtmlBlockConverter.cs为preformatted/verse使用完整pre，不把内嵌code当整段正文；字面BR→LF并保math源码，ProjectInline支持BR→LF。仅有实际标记才写formattedText，避免纯换行冗余属性在保存被清除造成往返不一致。扩原有TransferTests代码WXR大场景4输入到22块，旧实现复现“首行次粗体末行”，修后保LF/strong/em/内嵌code两侧正文、保存/导出/去本站meta再导入通过；引用投影场景亦成。E045专用作者类型仍未修，不把回退保真当原生语义已补。
- 最新开发检查：17个受影响编辑器文件289测试、typecheck和所有变更TS ESLint通过；两个Transfer场景分别通过，Content项目定向format whitespace verify通过；E2E项目Release零警告/错误+定向格式通过。未完整前端/DebugRelease/Chromium/CLI门禁。没有build served editor包，不得拿旧freeze003哈希宣称修后宿主通过。
- 修复开发检查点已提交（最新以git log为准），保留用户33/AGENTS/CLAUDE，不stage这些用户文件。当前无活跃QA宿主或测试会话。无主动压缩工具，不声称手动压缩。
- 下一入口：继续已冻结的内容保留核心E043（more/nextpage边界）/E044（media-text图片），先核SDK及renderer契约由root实施，再独立叶子。其它E004/E006及专用原生能力继续按依赖处理；最后整批freeze后统一门禁。未解决清单不删除、不擅自例外；不重启任何已成的真实导入/成功发现链。
- E044已定点读取未动代码：HtmlBlockConverter.MapFrame default约400在frame.Children非空时只生成Group，丢掉frame.Inner的静态figure图片；可从Inner中.wp-block-media-text__media提取img/video，复用Image/Video的RewriteUrl与MapMediaId。Frame.Children是注释子内容，Inner保留静态wrapper；不能把Inner或outer整段再解析而重复子块。优先结合E045的专用media-text模型一次落契约，避免先做临时组合后再重写；E043也需真实分段/摘要语义，不能只保存HTML注释假称已修。当前两项仍待修复。

## 发现阶段终态与证据入口（历史）

- **所有QA已终态，无活跃宿主**：WP055 session9403、WP05615716、NP04595653、NP04685270均exit0，旧全部terminal不再poll。下一未用NP047/WP057。NP045/046 frozen72稳定，WP055/056 source70稳定/cleanup true；父states6/0/6/0且0父errors，query独立guest亦0errors。0父states是专属guest截图，不是无执行。Docker仅共享wp-reference两容器，不触碰。
- **发现已收口、开始修复**。45台账+新docs/plan/editor-discovery-freeze.json冻结44核心/42候选/7交叉/45问题定义及12索引SHA。产品代码尚未改（git diff249f8051 HEAD --src/client/tests空）。本批4份own计划文件已同批提交，保留用户33/AGENTS/CLAUDE，不push。
- 下一项主会话先定位共享输入/选区/历史：E018尾定位后Enter仍旧PM位置，E028列表Backspace无合并，关联但不假设同根E001受限quote偶发；禁止固定wait/补发键消除失败。查client/editor/src/canvas/commands.ts、block-selection.ts及真实keymap/DOM selection插件接线（先rg --files/rg定位），用已有精确原事件/DOM与model证据推导代码。开发中做定向验证，不运行整套正式门禁，修后标已修待统一验。
- agent.md要求root核心设计/SDK/存储/renderer亲自；核心契约编译过再派Sol叶子。源码静态/业务模块不可无边界delegation；显式model Terra只读/Sol high。当前agents均completed，query两运行返修预算耗尽root接手；其它旧任务耗尽状态保持。

## 当前问题清单（尚未产品修复/全量冻结）

- E001受限quote Enter偶发；E002插入器p95；E003正式E2E固定截图名覆盖；E004偏好；E005六原生专用能力；E006快捷键说明/能力；E007旧作者迁移；E008同步样板；E009内部JSON；E010空overlay；E011裁剪UI；E012table footer/fixed/stripes；E013HTML；E014columns/mobile；E015buttons方向换行；E016ungroup；E017button阴影；E018尾Enter；E019另27原生专用插入/配置入口；E020访客密码空值必填；E021共享导航父属性一次undo；E022导航布局/展开箭头/转换；E023未知块子内容前台；E024pre/verse导入BR/格式；E025模板布局4入口；E026特色图7入口；E027插件局部错误提示；**E028列表一次Backspace无合并；E029Group背景图片入口；E030视频选第二媒体确认后仍旧媒体**。
- E031标题链接target/rel、E032摘要更多链接另行、E033图库原生两步历史、E034折叠Link禁用、E035插入器Escape/回焦、E036查询局部翻页、E037四额外排版、E038低权样板Edit original、E039共享作者样式登记缺口、E040导航触发按钮配置、E041嵌入说明/同源文章预览、E042图库动态来源；E014追加child自身四对齐。H001已原生两次undo/redo完整核，转E033，不再重跑图库。
- H002已转E024。NP035视频第一次没有确认前选中证据，只待核；不能混称E030复现两次。036已足够，不再重放视频。

## 本批新增可复用证据（base artifacts/admin-wp-remaining/editor-full-audit）

- runtime-compatibility-evidence-review-030-039.json：NP030/WP039未知块邻接输入/保存/GET/reload保留unknown attrs/children，两匿名NP不显示已知子内容、WP显示→E023，非数据删除。有效插件编辑module404→preview→保存/reload恢复、event-card预览500/abort→真重试与邻接保存已成；event-card无editor模块，不编造请求。
- native-transfer-input-039.wxr.xml与source review：WP7.1.4 createBlock→serialize→parseValid→相同serialize四合法输入（非UI格式点击）。NP031真实导入一次、映射现有作者无附件；三pre/verse吞BR，两rich丢strong/em，code-rich对照LF/strong正常；只读开编辑器body不变→E024/P1。native-transfer-import-evidence-review-031.json归15阶段报告为1问题，不再导入。
- post-block-controls-evidence-review-030-043.json：23代表动作逐项闭合。NP030/031六项actual；WP039/040/041/043共22actual（含一次undo/redo/undo）；1 use-first-image原生无UI。NP模板grid/list/columns/wide四缺→E025，特色图window/rel/aspect/width/height/scale/overlay七缺→E026，旧作者额外五项归E007不重复。WPwide要求父query constrained；scale要求比例或双尺寸，前置错误非产品bug。默认post-blocks拒绝无PLAN重跑。
- plugin-callback-evidence-review-032-033.json：NP032有效ESM edit marker实际发生，邻接真实PUT/GET/原模块200恢复已离线核；raw pending由隐藏tag/保存URL漏query导致，不改raw。NP033 inspector/toolbar全8步observed。三面无localErrorNotices；native-callback-boundary-evidence-review-043.json：私有MU三面真实marker/valid/各1局部崩溃提示→E027。WP043保存谓词仅/wp-json导致超时，无GET，不能声称原生存储成功/丢失；局部警告已成不重跑。
- language-evidence-review-034-045.json：NP034/WP045真实常规表单英文→回编辑器→恢复中文；设置回读、htmlLang/译表/控件与文章存储保持。NP Common.Save=Save。WP044英文value误用en_US，真实选项value=''，045补成；不再跑语言。
- text-key-evidence-review-035-046.json：NP split / WP split+merge真实动作、saveGET、一次undo/redo/undo、reload已成；NP仅list-item首个派生paragraph内部ID重建，保留作者list/listitem IDs，其余attrs相同；WP仅块顶层clientId/originalContent缓存。NP merge前置focused/collapsed/offset0/PM anchor=head13但Backspace仍A/B/C，WP同样变AB/C→E028/P2，真实EditorState.selection没直接取得，不宣称根因。
- media-background-evidence-review-035-046.json：NP035 image/cover裁剪旋转/正方形新副本、原实体/字节不变、历史/saveGETreload全成。WP046 Group真选图/cover-contain-tile/fixed/no-repeat/save/publish/GET/reopen/匿名成，唯一CSSOM差异50%0→50%0px严格规范恢复；不重跑整背景。
- residual-evidence-review-036-047.json：NP036 empty-exit/Markdown全链；WP047 image/cover/video complete（含新媒体选择、原字节、历史、保存与匿名真实播放暂停）；WP背景focal-only/global入口/实际4px前置/审查取消成。NP036视频确认前唯一第二ID5/count1/true确认，5秒只读仍原ID4/firstURL→E030/P2；后续第二媒体保存访客列修复验收前置，不API强换。源VideoView.pick/setAttrs守卫仅待查非根因。NP Group选图入口真无、TypographyPanel硬限quote→E029。
- binding-schedule-key-evidence-review-037-048.json：NP037图片内部设置页→属性菜单single-hide-reset/all-reset真操作，只解绑目标项/当前image，fields/fallback/其它块保持，历史/saveGETreload成。旧readonly/403/500不重跑。WP048 empty-exit真实FEFF占位已适配，Enter后list/paragraph/list；saveGET/history/reload只有valid paragraph validationIssues缺省vs[]额外元数据，root严格离线恢复，不重跑。
- 同索引WP048原生计划到时：真实browser Date+70s，18次4500ms目标抽样，首次due+7112ms同时publish/匿名正文；原生publish_future_post日志future→publish且post ID吻合、原日期/核心作者字段保留，无手动触发/假钟。NP030独立worker=true真实+70s首次due+34050ms观测；两站是抽样上界，不作精确时间/DB性能比较，不再重跑。
- duotone-evidence-review-036-049.json：NP036真custom色对/history/发布GET；037初始化复用色对补清除/history/saveGETreopen，两匿名active/clear均成，旧author class选错0目标；038只补两独立初始夹具精确PM作者ID的img加载/filter/SVG关联，全成。WP048真实custom色对/history/publishGETreopen/匿名active成，旧设施style.filter误读实际style.color；049仅published初始色对→真Unset(role option)/clear历史/saveGETreopen，author+anonymous都loaded/filter none。raw pending因Boolean('unset')误判active已离线恢复，无产品色调bug。root修active='unset'不生效；style默认拒绝无显式PLAN重复。

## 前批已成范围（不重演，45及下列索引为准）

- navigation-global-evidence-review-028-029-038.json：导航19代表动作全有结论，WP19actual历史；NP12actual+父overlay-never/always一次undo失败E021+布局/展开/转换5缺E022。原生有子项不能转/空子菜单可转均成。
- NP028 global-persistence六阶段全部actual：精确PATCH/GET/版本、两文章存储隔离、reload/第二篇/两匿名四边4px；原先quote selector错不当产品bug。不再跑NP全局。
- shared-actions-evidence-review-022-034.json：NP022/WP034四实体（标题/副标题/菜单/文章）部分保存/剩余保存/草稿保留/匿名/两篇重开成；WP末尾比较只content.rendered动态变化，其它存储/content.raw与无写请求严格一致。末尾冗余entitiesGET未执行不伪造。
- visitor-evidence-review-025-035.json：私密匿名/REST不泄露，密码空错对/解锁reload/新context重保护等。WP空密码required拦截真实气泡/无POST已离线核，不重跑。NP无required发POST后仍保护→E020/P3非泄露。
- drag-evidence-review-024-033 / shared-actions034：NP024/WP034真实拖入A/新空段/C、概览B→A前、完整树/ID/undo成。WP033 rAF/途经目标设施误差已补，不再跑。
- 八组inserter NP020–023/WP028–030已成；NP022尾Enter E018原事件/DOM→PM锚头docEnd36证据，不继续单点quote实验或加wait。原EditorState不可直接取得。WP028部分响应体超时保留网络范围。
- ordinary-clipboard-evidence-review-037.json：真实Chrome跨页菜单/Ctrl+C/V、完整树/未知子树/新ID/重开/样式范围，7源码相对734ec803无diff；只复用普通文章，历史bundle边界保留。
- media-action-tree-review-014、table-evidence-review-012/017、text-evidence-review-013、video-evidence-review-022、structure-video-evidence-review-017-023：按明确scope复用。
- query-visitor-reuse-review-025：旧target1/1/full38/38，相关分页算法/访客段相对6ba61637一致，复用前后页/keep-query/边界/显示限制/空结果，不外推嵌套多查询/省略号/全部原生组合。
- existing-block-evidence-review-020、identity-evidence-review-020：日期、page-list、logo/spacer旧完整真实probe，按各自交互/保存/访客复用。B31专用路径相对0da020a4、B43相对7d06a4ff、B42 identity4源码相对d0e32d4b无diff；通用工具栏/共享保存后改，不宣称当前视觉全验，也不因bundle变化废弃旧证据。
- extension-scope-evidence-review-034/shared-scope034：旧绑定真实编辑/readonly/undo/403/500恢复/保存重开访客；手机390×844为模拟，不是真机。旧E2E全量52/53仅quote失败+target1/1，当前DLL仅list53/0执行，不能说53/53。
- G42：6专用缺E005+27专用入口差E019+8partial源码语义审查+1alias。无专用入口不等于无基础渲染；native-partial-semantic-review-036.json与native-entry035逐行范围，不无限测试不存在入口。

## 设施与启动

- base artifacts/admin-wp-remaining/editor-full-audit（Git忽略）。先rg --files定路径，别猜目录/Windows glob，别扫site/shadow/bin。小输出：先查JSON类型/keys再选primitive；不打印整个DOM/styles/API图。Python用UTF8完整here-string、read_text encoding=utf-8(-sig)。
- 全部采集source snapshots冻结cjs/ps1/md/php，截图严格顺序await，最终wx不可覆盖，progress可更。**QA期间不能改任何受跟踪collector/runner/README/served资产，即使本轮没请求模块**；新独立未跟踪文件另论。确认terminal与source-hashes后才返修。
- NP_AUDIT_PHASE=actions；NP_AUDIT_ACTION_MODULES逗号筛；清NP_AUDIT_PATTERN_ACTIONS。post-blocks/style现在默认拒绝重复，其他模块也只显式残项。来源hash以本轮collector-sources为准，root后改不覆盖raw。
- NP启动：读取artifacts/overlay-lifecycle-freeze-003.json，调用netpress-run.ps1 -WorkName fresh -FreezeFile绝对路径 -ExpectedEditorSha256/-ExpectedEditorCssSha256/-ExpectedHostSha256/-ExpectedCliSha256取freeze对应字段 -SamplePackage绝对artifacts/admin-wp-remaining/bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg -Frozen。不重编产品以保持freeze。scheduled另需-ScheduledWorker，但已成勿重复。
- NP实际执行effective-host-lifecycle.ps1留快照，默认JobsWorker=false，scheduled专用true；Media__UploadsDirectory显式work/site/uploads，environment.json含url/privateUploads/dataDirectory/uploadsDirectory/ownership/effectiveLifecycleSha256，034后已实证。
- WP wordpress-run.ps1 -WorkName fresh -Frozen；媒体必-PrivateUploads（128MiB私有tmpfs，核HostConfig和mountinfo）。独立tmpfsDB/network/randomloopback，代码来自共享RO挂载，精确CID/network归属清理。普通MU目录为空RO。
- WP特殊开关-PluginExceptionReference与-NativeScheduledReference互斥，均只本次work/private-mu-plugins ownfixtureRO；容器内PHP-l/hash/唯一file核。root只读docker cp保存native-cron-source-001/cron.php/wp-cron.php供源码依据。
- Cron047失败仅reference/config.php DISABLE_WP_CRON=true；048已只复制本次work/native-cron-config.php并唯一替换false，快照/容器内SHA/RO proof、manifest nativeCronEnabled=true。MU仅精确同home origin根/wp-cron.php转内部80+保query/Host；日志/tmp/netpress-native-cron-fixture.jsonl浏览器结束导出。已实测成功不重跑，不改共享config/核心/系统时钟。
- 个别控件事实：WP RichTextData浏览器内toHTML/stringify规范，保全部作者attrs和数组序；validity isValid=true且validationIssues存在须[]。WP临时块clientId/cache仅reload忽略；NP只可按已证结构剔listitem派生首段内部ID，不能删所有attrs.id。图片NP内部内容/设置tab影响绑定面板挂载；WP菜单常role option/menuitem，不能按button硬套。
- 各模块资源只有本次私有宿主能创建/发布；外部origin统一abort。父beforeunload与子模块仅一方处理，重开仅owned post可accept。预览popup关闭后bringToFront再settle。
- 本轮agent返修预算：post-blocks、text-key、style-residual、binding-reset均已两轮耗尽，root接手，不第三次派回。media-commit运行返修1已成（root早期canonical审阅不算运行轮），但其已成/产品差异无需再跑。scheduled初交已结束。

## 其它总计划约束

- Hook5filter191.79ns/50与inserterp95214.5/100（WP190.7）未达，不能删指标/放宽目标。SQLite/PG overfetch05ab2f5、冷启动2.794s、五模板等旧完成项按总计划复用；不将Cron采样速度混为DB效率结论。
- 本批只发现并记录到E042，无产品修复，无正式测试/完整门禁。下轮先完成覆盖表旧待办与已有证据逐行对账，再冻结整模块清单。

## 最新发现证据（优先于旧批次入口）

- 最新已提交853bbf18；此后32/45/本记录是own changes待提交，保留用户33/AGENTS/CLAUDE，不push。所有host已精确结束，docker仅共享wp-reference-wordpress-1/db-1；不清共享站，不重试旧bulk artifacts删除。
- native-control-gallery-evidence-review-017-050.json：E031/E032旧实际UI+当前源码已足。WP050真实gallery undo1去子href/undo2父linkTo恢复，redo相反，settled同即时，saveGET/reopen同；NP008一次undo，E033/P3粒度差异未获额外例外，不是丢内容。parent cases假设错误已修、WP051实证继续成功，不重跑gallery。
- focus-permission-native-controls-evidence-review-039-052.json：12焦点case分项成；E034仅折叠点Link，真扩选四字Tab/ShiftTab/Escape回焦两站成；E035 NP两次Escape清搜索/关层回正文，WP一次关层回触发器。媒体两站openerActive false不能仅据此记bug。投稿者8scope已跨NP039/041、WP051/052成：own draft保存/复审、CSS/全局受限、别人稿拒绝，管理员稿修订保持/自身未发布。NP040输入DOM/PM未变及WP051真实RichText/译文/欢迎层均设施问题，修后仅补未成case。
- WP051 inventory：Query高级真实“重新加载全页”启用→E036（不是普通分页缺）；四个排版可选项Line indent/Columns/Orientation/Fit text→E037；日期format/modified binding不是属性异名缺陷。SDK能力在BlockDefinition.cs，TypographyPanel在inspector/typography目录，别猜路径。
- pattern-propagation-permission-evidence-review-040-052.json：NP040/WP051真编辑原文仅写pattern，两篇热匿名old→new/两文章raw-ref-version不变；NP041仅补两精确逻辑ID就绪作者DOM，无loading，不重跑保存/匿名。缺ref真404fixture后邻接saveGET/reopen/匿名保留周围内容。E038 NP低权有入口popup403，WP无入口context403；读取published pattern GET200正常。wp_block REST无author，WP052自身DB只读hook proof wp_block12/author1/publish，contributor2；瞬时canUpdatePattern null不能称false。密码不落盘，库仅自身freshDB。
- native-author-mutation-matrix-001.json原始44行/43WP源/373段/294mutation（229edit、42unknown），全部unreviewed是AST原始态；不能算人工审完。**native-author-semantic-review-003.json**为root44行语义映射，003覆盖001/002：SiteLogo height是拖拽回调（非独立输入），Quote layout.allowEditing=false已排除，Column可编辑布局补入。E039 **30种**共享作者能力声明缺口，逐块表已写45，不是30种完全不能渲染。shared-author-supports-evidence-review-039-v2.json复用16原生actual面板；按钮buttonWidth/buttonGap、文本blockWidth别名排除，E017/E025不重复。
- conditional-author-controls-evidence-review-043-053.json：NP043/WP053五case全只读树/存储/序列化保持。child Column原生top/middle/bottom/stretch四项、NP仅width→追加E014。E040原生Navigation overlay mobile真实预览/Show icon button/handle/menu、NP无；E041原生自有published URL原生oEmbed真实iframe就绪/Add caption后textbox、NP同源只fallback且无caption声明/视图/输出；外部provider全abort，不外推responsive视频开关。E042原生空gallery“使用附加图片”enabled，source core/attached-media/postType guard true；NP无动态来源。WP raw pending仅Source panel empty early-return无，真实启用按钮已足，离线闭合不改raw/不重跑。
- 同索引Group div/section/main原生高级均无ariaLabel输入，源码85805只注入/序列化无Control，因此不立UI差异；NP仅div实际/section选中判据pending保留，不为不存在的原生作者入口再跑。
- **shell-first-input-conflict-evidence-review-044-054.json**：NP5/WP3有限scope闭合：1440/390真空正文占位点击→一次中文insertText→UI保存/GET/reopen，beforeunload dismiss保留local/accept离开且主记录不变。NP独立第二writer真实PUT进version1→UI409→取消保local/remote→重试重载remote；另一fixture真覆盖→PUT200/GET/reopen local且无remote/version2。
- 覆盖raw collection-error仅requestMatchesStoredBody false：请求省略children，SDK BlockTree.cs:40默认[]；root仅递归补这一个blocks/0/children后正文完整相等，未去ID/attrs/数组序。所有其它matches true，响应body/GETbody同、GET/final实体strict同。响应单独计算revisionCount3（PUT query revisionCount=1），GET未请求无该计算字段，边界已留。不重跑覆盖，不当产品丢保存。
- WP053 shell3pending是原始DefaultBlockAppender p[role=button]提示非空被设施过滤；root/agent修后054三scope全observed。NP043 shell5在read的fetch Response.status()方法错误前置均未执行，root修属性后044成。parent0pageerrors不能外推guest；shell guest自有监听亦无错误。semantic库存不主动监听guest，因为使用parent。
- 当前设施返修预算：shell actual返修1 WP占位已成；NPstatus方法root直接修，后续root负责。semantic初交前root指出长ID>64已修为UUID8并递归check；NPgroup选择pending无须修/重跑。其它旧agents耗尽任务仍root接手。不得把setup失败混入产品bug计数。

- 本批收尾：45/32 HTML标签平衡/锚点唯一，44B+42G+7S、E001–042齐，git diff --check过；WP053/054 source66稳定，NP043/044 frozen68稳定；父states35/0/46/0且0父errors（0states是独立guest截图，不能当没执行），shell自有pageErrors[]。Docker仅共享两容器。无正式门禁，三份计划文档本批提交，用户33/AGENTS/CLAUDE保留。

## 当前续轮进行状态（优先于上文）

- 上批提交fb87930a，本批own修改仅45/32/本记录未提交，保留用户33/AGENTS/CLAUDE。**发现阶段仍未冻结，不改产品/不跑正式门禁**。前一goal turn为progress。
- WP055 session9403已terminal exit0，source70全部stable/cleanuptrue，parent0errors；下一WP056，NP045尚未创建/启动。不要再poll9403。NP043/044/WP053/054等旧均terminal。
- 新query-residual-actions.cjs/README（Sol任务query_residual_actions）：3scope previous-label/pagination-ellipsis/two-query-isolation，同私有category22样本、每页2共11页，一份corpus复用；独立作者+匿名context，自身截图/pageErrors。NP参数contentID+blockID+renderPath，WPqueryId11/22，从实际href取页参数保持keep，不强求两站URL字面同。root采前已补WP RichTextData.toHTMLString，原rawTreeJSON与完整serializer保留；termFilters.exclude:false已核QueryPanel接口有效。
- WP055 previous-label finishedtrue/no pending，真实修改/一次undo-redo-undo/再改saveGETreload成，**禁止再跑WP该scope**。另外两个visitorscope仅initialpage时主题页脚额外Query(count2/3vs1/2)而pending，实际数字/Next尚未执行，不是产品失败。Sol同任务运行返修1当前running：给本次queries唯一className并scope rootSelector、默认WP仅2残项/NP仍全3，不改主题不忽略未知root。等其终版再冻结启动WP056 query-residual only。
- semantic-residual默认现仅新增column-width-units（原5scope已成不重放）；root扩seed column-* +只读unit select/当前settings。WP055该case observed/full stored-tree-serialized unchanged，真实单位px/%/em/rem/vw/vh。NP ColumnBlock Width regex只%/px/rem/em→追加E014，column-width-units-evidence-review-055.json写清“原生实际UI+NP源码guard，非NP已经UI写入并发布”。NP045可显式column-width-units补只读textbox。
- 新structural-transfer-actions.cjs/README（Sol structural_transfer_actions已completed）：同导出WP先生成4合法结构factory输入及sourceJSON/WXR/review，NP通过NP_AUDIT_STRUCTURAL_SOURCE_REVIEW绝对路径真实一次UI导入（existing admin map/no attachments）后每case GET/editorreadonly/anonymous article。**WP055四case均valid且serialize相等**：more三块A/more/B(customText)，nextpage三块A/break/B，pullquote富文本value/citation，media-text左右两块各含paragraph。自有内置WordPress PNG真实GET image/*/SHA，source没有创建WP文章。图片引用旧私有origin，NP不下载附件/外源abort，不能称源图加载已验或404为产品bug。
- NP045使用review绝对路径 artifacts/admin-wp-remaining/editor-full-audit/wordpress-055/structural-transfer-source-review-wordpress.json，当前未用/无source-import lock。structural模块有本run+跨run来源双attempt锁，失败也禁止自动重导；若失败先查是否确已submit/已有四slug，不绕过重导。WP没有真实more/nextpage访客对照，不能将工厂合法性当原生访客结果。collector将semanticPending保留。
- root已把query-residual/structural-transfer接入netpress.cjs allowed/internal/export，双runner source snapshots新增4文件；NP是逐项(Join-Path...)不是字符串数组塞单个Join-Path（旧042故障已修）。两PS解析、各node --check过。**QA运行不能改任何tracked collector/runner/README，等terminal/hashstable才修**。
- 等query返修1成，NP045模块顺序 query-residual,semantic-residual,structural-transfer（import最后，避免父glue离开未记录URL）；env phase=actions，semantic PLAN=["column-width-units"]，query PLAN清除(默认NP3)，structural source review绝对路径。WP056仅query-residual、显式PLAN=["pagination-ellipsis","two-query-isolation"]，不再native生成输入/label/width。两站可并发，因为NP只读已结束WP055输入。
- root覆盖边界报告coverage-ledger-reconciliation-045.json将19B旧笼统其余组合待核收口，不伪称全组合已验，B14明确旧layout save-roundtrip实际Buttons不能证明非默认Separator保存；日期源自0da020a4未改/currentWP051库存补，手机每个日历按钮未实点；overlay close两视口modes已成但WP手机样式菜单未采，统一修复后窄屏验收边界保留。
- Terra native_partial_reconcile completed只做8partial源复核：G07categories文章query≠术语目录；G13latest-posts query组合子集；G16media-text columns图文子集≠专用mediaWidth/fill/focal/feature；G28/G42pre/verse真实导入已E024；G29pullquote quote保文本≠figure专用壳；G31readmore excerpt总先摘要≠独立动态link/target；G41termsquery返回术语≠ContentPage。G17more/G18nextpage source converter返回[]还待此次实际导入定性；partial完整E编号对账root待接，不能称全部8已原生内部实测。
- 下一收口：复核当前两visitor/query scopes与NP导入结果、必要设施返修≤2；逐行G的旧等价/内部待核按6E005+27E019+8partial+1alias和实际结构新证据更新，缺入口后的具体内部流程列修复验收前置。清单尚未冻结，不提前实施。

## 发现阶段最终收口（覆盖上文任何旧“仍发现/尚未冻结”入口）

- 本轮前半及设施细节保留供追溯，**不得再按旧入口重跑任何已成发现scope**。docs45进入冻结45项，新增Git管理的editor-discovery-freeze.json含45定义、44/42/7矩阵、12索引SHA、产品freeze、批准例外、未实采边界/修复规则；不是产品验收通过。E001偶发根因仍未定，E002/性能指标未达仍保留。
- query-residual-evidence-review-045-046-055-056.json收齐3scope：WP055previous-label全链；NP045真编辑/undo/redo/undo（两flags true），第二次概览祖先effect race设施pending，NP046仅save-only新fixture真改/saveGET/reopen成。root受限reuse校验5份原始树/未改主body-version/原环境SHA及6份当前产品freeze hash相等；只复用成功历史不重演。NP046无pending，来源72稳定。
- NP045/WP056的11页首中末数字/省略号所有实际中间页向量相同、标题/当前页/前后边界均吻合；两兄弟Query A Next/B保持、B Next/A保持、A Prev回首页/B仍2及keep保持，宿主GET全不变。WP055额外theme footer Query是合法结构，056以唯一own class定位。WP056仅第2跳加cst有raw pending，keep/目标参数/实际URL/数据均正确，cst含义不推断，不立NP问题，不要求内部URL字面同，不重跑WP。
- column-width-units-evidence-review-055.json：WP真实6单位含vw/vh，NP045只读库存成；NP renderer regex仅%/px/rem/em，扩E014。未声称NP已UI写入并发布viewport单位，修复后统一验证。
- structural-transfer-evidence-review-045-055.json：源4输入全树合法、一次真实WXR UI导入、既有admin/no attachments/双锁，**禁止重导**。4个stored原始步骤pending只因采集器错误要求ID必有，SDK BlockTree.Id nullable；完整raw已留，后续editorreadonly/匿名都observed。root离线逐项验A/B/值/cite标记保留、API body进编辑器不变/匿名200，不补ID、不改raw。
- E043/P2：more/nextpage源边界与customText在持久化body消失，仅2paragraph且fields空，A/B都保持；converter332–335返回[]。没有原生访客teaser/noTeaser/分页正证，明确是结构信息丢失，不因单篇无more链接误判；原生归档/分页对照留修复验收。
- E044/P1：media-text源左右2块真实同源PNG（public GET image/*/SHA）+文字，NP存储变两个仅段落Group，无image/URL/alt，匿名article无img，文字都在。converter391–395只保block children；丢失在进编辑器前，非客户端/网络404/没下载附件。旧源PNG host已结束，不称图片加载成功。
- Pullquote真实保strong正文/em citation→core/quote，非富文本丢失；figure/专用身份差异归E045。native-partial-author-gap-review-045.json核8partial的具体对象/专用作者配置：categories/terms-query术语≠文章ContentPage；latestposts query组合子集≠同套设置；media-text dedicated controls缺；pullquote独立figure；readmore独立dynamiclink≠先摘要；pre/verse富文本pre≠code writer。保留已有基础，不叫8种全无，E024/E044不重复算8数据loss。42候选6E005+27E019+8E045+1姓名alias关联E007；旧作者修复必须保持现有姓名/归档输出。
- docs45的19B陈旧泛化待办已按实际范围/源码映射/修复前置/未实采边界整理；所有G行赋明确结论，缺入口后内部值流程列验收前置。全部任意嵌套/主题值全排列、WP手机每个日历/样式按钮、HTML CSS/JS/低权等不伪称已采；按各issue修复验收，真机/IME/全部读屏/第三方远端可用性单列。
- 最后设施：query NP默认previous-label但必须严格save-only/reuse环境，WP无显式PLAN拒绝；所有范围已成，不再调用默认。semantic默认width-only也已成；structural source跨run锁已写，旧输入不能再用。以后只新work跑修复受影响scope，不能用旧frozen 249f源码假测新产品资产。

- 冻结收尾：HTML标签/锚点、45定义、44/42/7矩阵、ledger及12索引SHA均核过；git diff --check通过。4份计划文件同批提交，工作区仅保留用户33/AGENTS/CLAUDE。**自动下一项为共享输入/选区修复，不继续无限发现、不重跑已成采集。**
