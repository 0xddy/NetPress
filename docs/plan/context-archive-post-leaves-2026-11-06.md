# 文章动态叶集中修复接续（2026-11-06）

## 后续：动态正文核心与迁移

- 3abd69e3之后补core/post-content backend与动态公开WXR（ContextualBlockTransfer特殊保原生align）。PostContentBlock动态读取快照，Run.ContentRenderer内部为其执行正文锚点/BodyProjection/根钩子、动态子树gridSpan样式及现有资源/tags，公开SDK签名未改。不可变祖先ID集合防同ID/跨query循环，根正文入口预标当前ID；兄弟显示保留。真实HTTP目标CanEdit才能Preview密码原稿，query data-editable=false；访客admin/author也走密码cookie门，无HTTP默认不放行。Body钩子前处理]]>，空正文可填，Preview保根身份，tag白名单。
- 已有QueryLoopBinding集中Fact和Transfer首Fact各实际1pass，Release零警告。API草稿/身份/兄弟/嵌套/循环、真实子树grid样式、根BlockHook和BodyFilter、原始渲染器的]]>、缓存A-B-A、真实访客/作者/管理员/错误与正确密码cookie、single/首页more/nextpage均有定向证据。迁移首次发现wide被引用通用投影剥掉，Root限定post-content为regularAlign+export保align，原完整外观/unknown断言复测过，未放宽。
- 10个C#whitespace、editor type过；7键actualextract/POT/zh/en/compile4854（前端出处待UI接线），准确原生post-content glyph191→192且旧191项逐项相同。PHP/style.css只读cp既有stopped私有WP；整合editor.css仅内存读取并存451字节选择器摘录，没有复制完整大CSS。实际原生style是display:flow-root，已同步基础样式。无新Fact/SDK公开API，无正式资产/包/浏览器/全量。
- 96核心/92后备、原27固定入口及15待统一验/30未完保持；此为核心准备，专用NodeView、设置、模板预览归属、真实实体正文编辑与多实体版本化保存仍待。Terra证明现无对应port/provider，模板页目前Liquid文件编辑器、区域store缺文章上下文，不能以HTML编辑或children副本冒充。下一批先Root真实归属/保存契约，UI前补原生对应页面证据；保护33/AGENTS/CLAUDE/tmp/cache、8冻结段，无主动压缩工具，接续已保存。

## 后续：post-title过滤与状态装饰

- 70c4caa5之后接post-title DisplayTitle：原生get_the_title118–174先密码/私密再the_title，直接复用SDK ContentHooks.Title和ContentRef，字符串标题按原约定安全转义。原生中文l10n实际为“密码保护：%s”“私密：%s”，产品后端格式用.NET{0}。当前草稿port仍读原始值，预览保空根身份；仅访客在过滤后空/字符串0时不输出。PHP密码0不加保护前缀的显示规则保留，访问密码门未改。
- 3个C#（QueryBlocks/CoreBlockRenderer/QueryLoopBindingTests）变更，post-title加入动态父缓存名单。既有集中Fact新增helper，不新增Fact：双语/状态优先/0/过滤空↔非空/转义/草稿隔离/缓存A-B-A均过，Release实际1pass零警告，3文件whitespace通过；2键extract+POT/zh/en/compile4847。更新历史分类的受保护标题预期，没有去前缀削弱断言。
- 详见editor-post-title-display-contract.md与checkpoint postTitleDisplayDevelopment；95核心/92后备/15待统一验30未完不变。原生私密/保护格式专用钩子、其他标题读者、post-content、多实体、语言旧失败及最终全套/正式资产/页面主题窄屏仍待，不能以本项宣布全部完成。核心原生源码及377612字节中文l10n只读复制；无浏览器验收。

## 后续：独立作者名称

- 6fb9801e之后补core/post-author-name，原生PHP/CSS两文件只读取得，已有wordpress-007/276页面复用，不重开模块巡检。后端动态来源/批读缓存/安全姓名与链接/归档及缺作者/不支持类型；动态公开自闭合配置不固化姓名，无组合作者legacy桥接。95核心/92后备定义，原27入口/15待统一验30未完不变。
- 专用NodeView复用PostLeafView只读正文，两项原生链接设置+独立文字对齐，旧组合作者单向变名称或简介，绑定/父类型/只读/删除锁与历史守卫。Root补authorId/自动摘要body/绑定fields预览key，含无ID名称预览；名称动态父缓存绕过和主题实际selector。
- Sol前端精确4文件，Root核心7个TS lint/type通过；同一canvas原it1pass（含Root自动摘要body刷新追加）、QueryLoopBinding与Transfer首Fact各1pass，Release零警告，10个C#whitespace。3键extract/POT/zh/en/2前端回退，compile4845。实际测试发现本批%s未被.NET替换，Root改{0}后双语具体类型断言复测通过。无新Fact/it。
- 见editor-author-name-contract.md和checkpoint postAuthorNameDevelopment。post-content/标题过滤与保护前缀、其他非query多实体、全站样式套用/完整语言旧失败及全部最终门禁仍未完；正式资产/SDK包/浏览器false。8冻结段不改，保护33/AGENTS/CLAUDE/tmp/cache；接续保存，无主动压缩工具。

## 后续：当前文章实体文字接线

- 181cb91f之后的当前文章编辑契约见editor-post-entity-contract.md；checkpoint postEntityTextDevelopment。原生JS59012/61632确认queryId有限时正文不可编辑，因此没有新增循环内跨文章PUT。其他非query提供者与模板多实体保存仍E041。
- 私有PostTextPort接PostStore草稿、FieldEdit post目标与父历史，不改SDK公开API、不把title/excerpt塞区块属性。新建到首次ID保持scope；主标题/侧栏/多个叶同步，500ms输入组和正文/焦点/选区边界；undo归基线clean。原先版本化保存/冲突/在途修改对账和自动保存路径保持。
- Preview才输出data-np-post-id/type及摘要source，实际身份匹配才开放已有实例；source经密码保护后按本地词/码点封顶101。纯文本槽禁格式/图片/数学；摘要HTML按字面转义，undo保原始HTML。回包保选区/焦点，IME中延期应用，销毁/绑定/外部身份拒写。
- Sol两叶各只写约定文件；既有mount集中it1pass/19skip、post-terms1pass、pullquote1pass，QueryLoopBinding Release1Fact通过零警告；type、13TS lint、CSS、2C#whitespace通过，无新增it/Fact。2新键真实extract+POT/zh/en齐备，compile4842。Root额外修摘要尖括号/ampersand并复跑post-terms通过；未重复整套。
- 94核心/91后备/27固定入口及15待统一验/30未完不变。完整语言旧失败仍在；正式资产/包/全量/真实WP导入/宿主主题窄屏false。8个冻结段原样保留；保护33/AGENTS/CLAUDE/tmp/pycache，无手动压缩工具，接续已更新。

本批范围、语义与门禁见editor-post-authoring-contract.md和机器checkpoint postLeafAuthoringDevelopment；最新提交以git log为准。整个goal及E013/E039/E041未完成。

## 已落实现

- Root：CoreBlocks新title链接/级别属性；excerptLength/showMoreOnNewLine；author头像/byline/bio/target。canonical支持typo8、渐变/link色、border4/spacing4，SharedAuthoring补TextColumns投影。TextAppearance本身提供customCss，初次运行暴露重复声明已修，不把仅编译当注册表成功。
- Version2迁移：excerpt缺新字段设null（保旧length120字符），author旧缺showAvatar设false；新节点schema55/true。codec读旧v1时保null/false，存新节点时明确写默认值，v2缺字段取原生默认；原生导入显式物化55/true避免误当旧模式。
- PostExcerptBlock原生按locale切分ASCII空白词或Unicode码点，手写和自动均截断，0/空/ellipsis与moreText='0'沿PHP语义；更多文字RichText存储与安全行内渲染，可同段或独立段。旧length路径保留。PostTitleBlock补level0、rel/target/textAlign。组合作者补头像、byline/bio与作者归档仅无postId回退；用户/媒体/讨论设置共用现有batch scope，头像双色调不污染根。
- PostLeafTransfer动态3类声明/外观/未知metadata，title wide不再被generic丢；avatar映射style.color.duotone。metadata.netpressPost按规范化nativeState对比保旧length/prefix；用户采用native设置后每次出口重建/清除旧桥接，改回55默认也不复活旧模式。旧字符模式公开WP投影55只能保NP往返，不能称WP渲染等价。
- 编辑器3fallback（实际运行CORE_BLOCKS.length=91且unique91）、PostLeafSettingsPanel/NodeView/toolbar/duotone。excerpt native滑块10–100；author根据source为24/48/96与已保存值Select；ToolsPanel隐藏/重置有作用。moreText非交互marks、byline安全inline使用QuoteInlineEditor，undo/readOnly/失焦与循环上下文隔离。title/摘要正文跨实体编辑未实现，不伪写attrs。
- BlockBaseCss对照cp来的3个native CSS接真实root/子目标，去author旧.875em/opacity.8，avatar右margin1em与编辑器body flex避免双gap；title链接继承排版、excerpt段落margin和more独立行一致。attributes.tsx隐藏已有elementColors专用UI的elements原始JSON，未声明能力的插件自定义对象保留。
- 14新PostLeafSettings稳定键：PO/POT与i18n compile生成SDK/TS；不要手改生成文件。新调用条件表达式改成各自literal __以保证extractor可见。

## 本批证据与未过门禁

- 前端json31+canvas/post-terms1+BlockPanel48=80独立检查；moreText改RichText后再复核前两文件32通过，不叠加为112。typecheck和post-leaf CSS lint过。
- Backend QueryLoopBinding原Fact1pass、Transfer首方法1pass，最终RichText/快照清理后Transfer仍1pass0fail零警告。Query真实两locale手写/自动0/2/4/100/Unicode、空/0更多、作者归档失效ID、讨论开关及组合+独立avatar4posts共享User.ForIds1/Get0、Media.ForIds1/Get0、Discussion1。
- WXR同Fact真实公开三叶完整外观/native默认/legacy桥接改后失效；后续native55重新出口无旧netpressPost，原前缀不复活。10自有C#whitespace过，受影响Blocks/Transfer/Theming/Content.Tests编译0warnings。新Fact/it=0。
- Architecture.Localization两检查仍失败，不能报全绿：动态CommentsBlock.部分键、旧资源未知键以及未动的AudioPlaylistAssets.cs16内部异常和DateWidgets.cs229月份字串。仅14新键实际extract后与POT/zh/en集合一致单独证明，i18n compile4840成功；完整语言catalog/extractor清理待集中处理。
- Docker Desktop已恢复。原私有WP/DB仍Exited，仅读docker cp六源（PHP/CSS <12KB），未start/setup/recreate。共享WP/DB随原restart策略Up，未在其中执行命令/写入。无浏览器/正式包/全门禁；八冻结段和15/30不动。

## 前三轮查询接续历史

## 当前查询导入与执行开发检查（尚非整组完成）

- 25d3022e后SDK新增AuthorIds/ParentIds与TermFilter.MatchUnassigned，六个PublicAPI accessor；EF/cache keys/tags同步，无迁移。QueryAttrs新增set列表，authors/parents/exclude/formats实际执行；层级能力限制parents，standard无关联与其他格式OR，excludeCurrent合并，raw perPage=null读取站点设置。原NP缺省10不变。
- QueryTransfer新增七类递归Import；保raw未知成员和appearance。先比较source.query与metadata.netpressQuery.nativeQuery，没改才恢复flat扩展；再映射作者/术语。private FillMissingNativeFields只补缺少flat，显式null/[]/false优先。post-date专用分支保持，post-title/excerpt/author完整别名仍后续。
- WXR public DeferQueryContentReferences；private先补flat、映射filters；RemapQueryContents保存wpPendingQueryTargets={origin,source,expected}四槽（flat/native parents/exclude）；ImportState单独QueryContentId排歧义，parent匹配类型。末尾只在expected未编辑时回填；缺失-1不使用本地同号。PendingQueries新建和既有同origin标记登记。生命周期后续证据见下节。
- WXR真实往返发现page-only出口漏查询分类依赖；WxrExporter现收查询作者、QueryTransfer.ReferencedTermsAsync的术语IDs并补父链。该helper复用ExportTaxonomiesAsync（仍有独立include AND不能投影的明确错误）。Query保存shell不执行query的完整委托guard保留。
- 前端作者复用QueryTermPicker内部ReferencePicker令牌UI，选名来自/users/authors（name），selected /users/id（displayName），非UsersList受限列表；支持多作者可见/增删/隐藏重置/全重置。离线数字+Enter仍可用。codec raw query存在时保显式flat null/false/[]及schema默认；raw老值不复活。测试offline store clone补动态state getter，旧spread会截住state导致多步测试失真，非产品改动。
- 开发证据：既有QueryIdentityCacheTests真实1pass、QueryLoopBindingTests真实1pass、TransferTests首方法真实1pass；DependencyDirectionTests48pass；前端json/QueryPanel/QueryTermPicker3文件33独立测试pass（作者在线API形状补验后单panel再次pass）、typecheck pass；Transfer/依赖编译Release0warnings。自有C#whitespace格式通过。新Fact/it=0，未跑全套/正式包/浏览器。freeze8段/15待统一验30未完保持；机器新checkpoint queryNativeImportExecutionDevelopment。
- 原TransferTests首Fact新增：实际public页面导入5query与7家族树，CSS/未知raw/元数据扩展；converter不同source作者术语IDs+原生query修改拒stale；public/private raw-only两page先宿主后target，authors并列/perPage null/parents0+target/exclude在末尾改成localID，resolved marker移除。private/public fixture新增admin引用时需channel真实author声明（复用同站原post export），不可把缺source记录当成功。

## 查询引用生命周期后续（b29a263b之后）

- 上一goal轮是实质进展b29a263b；本轮既有TransferTests首Fact扩生命周期：来源目标ID故意等于本站queryPage.Id但文件缺该目标，两个filter均-1且实际renderer不输出模板项；随后同源加迟到target并重导，未编辑页面回填新localID，清空parents/exclude的不复活、marker移除；foreign origin保持未解；duplicate源ID两个独立title/slug，均不任选。
- 实测改postType=post后旧exclude仍回填为local23，证明guard漏了语义上下文；root修WxrImporter.QueryPostType + expected.postType。显式flatnull/blank按QueryBlock.Build默认post，不回退旧raw page。新增type-edited/type-null均不回填旧过滤并移除旧marker，负条件保留且报未解析；原字段守卫/同源回填不破坏。
- 真实首方法1pass0fail0skip，Release依赖编译零警告；自有Importer/TransferTests两C# whitespace通过。机器checkpoint queryReferenceLifecycleDevelopment；冻结8段和15/30不变。没有新增Fact/it、全门禁或浏览器验收。

## 当前主查询继承批（de12afbf之后）

- 上一轮是实质进展de12afbf。本轮QueryBlock按request.IsResolved继承，不再排除单篇；原生证据缓存post-template.php55–77为直接global query，嵌套克隆rewind。SDK IRequestContext.IsResolved默认接口get=Route.Kind!=NotFound，兼容既有custom类；真实RequestContext初始化false/SetMain后true，404亦true。FromRoute单篇查询已有ID/slug/type,size1；分页结果仍用request.Contents，不混入正文页码。
- 真实404与API未初始化区分：继承true的HTTP404空查询不退独立全站数据，有no-results；blocks/render API初始化false，仍独立预览及#链接。新增SDK公开get1，同步PublicAPI；Routing/Blocks/Sdk Release0警告。
- Sol仅写原QueryLoopBindingTests单Fact，在VerifyPaginationAsync复用13post样本加nextpage简单page：普通single与静态首页都继承主page；独立兄弟分页；独立父loop里inherit读mainpage后返回父标题；末尾main标题不串。修改reading用finally恢复，专属single-page-slug模板不留front-page污染。真实body采用{{ content.body }}，core/post-content当前未登记，此边界沿E041/post-family，不伪造已实现。
- 新场景复现静态首页?page=2仍第一页。root修FrontController.ApplyReadingAsync接收IQueryCollection，仅FrontPage被reading改写成Singular时恢复正整数query[page]，非法沿route.Page，不改列表首页。代理曾临时把静态期望降为第一页，root已拒绝并恢复原断言；最终实际1pass0fail零warn证明两种正文第二页，临时成功不是最终证据。
- 5自有C#（SDKcontext/RequestContext/FrontController/QueryBlocks/QueryLoopTests）whitespace通过；没有全门禁/正式包/浏览器。机器checkpoint queryMainInheritanceDevelopment，八冻结段和15/30不变，整个目标未完成。

## 正文专用画布与实体会话基础（8a9ad9dc之后）

- 原生实证修正假设：独立模板及“编辑模板”无文章上下文；文章“显示模板”嵌入实际可编辑正文；文章改动跨模式撤销/重做不丢，两个实体勾选保存后文章4与single模板分别落库，文章5未改。原生tagName选择不改变编辑画布固定div，影响保存/访客。证据及同字节交付限制见契约与新manifest，旧私有站未重建。
- Root Canvas.createMirror共享唯一EditorState，输入/实体文字/保存/历史同步；独立事件总线及主题palette，防旧正文事务/readonly/卸载写入。现有mount首场景扩充实际两个镜像，未加it。Sol专用PostContentView与离线定义、共享设置，现有post-terms唯一it扩集中helper；Root审查保留被动SVG/Math及安全CSS背景/局部filter URL，禁止整类移除。固定div直接子结构保布局，背景UI与minHeight/后端tagName Enum补齐。
- Root新增SDK TrySaveAsync可空期望版本及EF实现：null=无覆盖、已有0是合法版本；默认接口不做无版本退化。初版0混淆由Admin真实集中场景发现，改正后新建/旧创建/旧替换/校验拒绝/负版本与前台缓存失效全断言通过。兼容无版本接口原成功链仍在同一Fact。未接多实体前端入口，正式SDK包待最终验收。
- 本批开发检查：前端既有集中场景2实际通过；Admin模板与Transfer首Fact各1通过，Release依赖编译零警告，4个自有C#whitespace、types/9TS lint/CSS通过，compile4854；未新增Fact/it。历史全Localization两失败仍在，正式包、完整门禁与本站浏览器验收false。机器新checkpoint与currentCoreBlocks=96/current93后备已更新，原八冻结段和15/30不变。
- E041仍完整模板实体UI/跨文档历史/保存队列；Liquid来源不能假解析成BlockTree。共享query父预览cloneNode无被动过滤已记录，按共享预览批处理，不宣称专用正文过滤涵盖父行；E019背景附件映射不插队。无主动压缩工具，已整理接续，继续下一项。

## JSON 页面区块模板执行（e60fc314之后）

- Root新增templates/*.json完整BlockTree表示，不假解析Liquid。TemplateResolver候选优先/来源层/同层JSON，ContentTemplates与目录/后台路径同步，严格v1/blocks/节点形状验证且合法空树可用。ThemeRuntime.BlockTemplates先实际IBlockRenderer/Page BlockContexts，后core/internal/block-document系统外壳，保head/footer/CSP/bodyclass/主题资源与动态head样式。
- 同一失效逻辑中Root替换LayeredFileProvider、TemplateResolver及JSON树缓存字典快照，避免在途GetOrAdd晚到污染Clear后的缓存。Sol原Theming纯Fact用TCS/有界等待固定阶段证明两个race；没用sleep、没新增Fact。
- Sol扩ContentTemplates原站验证子Liquid遮父JSON/同层JSON优先/具体候选优先、真实标题正文、密码表单与递归、head/footer/bodyclass/613px动态head样式、Liquid文本字面保留、版本覆盖缓存失效、严格非法树与合法空树。Admin既有Fact走真实防伪表单+Ajax新建JSON/目录/更新/非法拒绝不写/还原到原Liquid。原测试断言保留，Content2+cache1+Admin1共4既有Fact通过。
- Root Release核心与Content.Tests零警告，代理Admin零警告；13自有C#whitespace最终通过（最初5处Root单行if格式已修），compile4854中英既有路径帮助同步，无新增SDK符号。曾并行同项目编译产生apphost MSB3026，等结束后串行0warn；后续同项目测试串行。原八冻结段和96/93、15待验30未完不变；完整语言旧失败/正式包/全门禁/浏览器false。
- 下一项有效模板API+前端实体会话，必须处理活动/父覆盖与实际选路，不从只读原文件接口猜当前模板。文章/模板共用全局撤销，不复制旧overlay独立历史；JSON新格式不等于任意Liquid可编辑，WXR/模板组件/主题适配及正式验收继续。无主动压缩工具，已保存接续，目标active继续。
