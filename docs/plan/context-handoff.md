# NetPress 接续记录（2026-11-06）

## 当前目标与执行阶段

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。仓库G:/Development/Project/NetPress，branch week4-editor。63a2989d为图库/表格，当前查询七类核心准备已过开发检查，但专用递归迁移仍待做，最新提交看Git log。整个目标未完成。
- 用户要求整模块先发现并记录、冻结、集中修复、最后统一验收。当前phase=concentrated-repair，不重启全模块巡检。权威45-editor-issue-audit.html、editor-discovery-freeze.json、32-progress.html；前六类映射editor-shared-root-repair.md，当前剩余16类映射editor-remaining-shared-targets.md。
- 当前94核心、27/27专用入口；15组实施待统一验/30组未完，E005/E019/E027/E037/E039进行中。原45问题/44原核心/42候选/7交叉结论、原12证据hash和8个冻结段不改。discoveryCloseout原14/31及原31队列是历史；当前currentRepairProgress为15/30。不能把部分共享块或入口接线当整组完成。
- 顺序仍共享E027/E037/E039→E005/E019/E013/E023/E041→其余检查器→E001/E002/E004/E006/E020。每批仅必要compile/type/lint/受影响场景；整轮代码冻结后统一全前端、Debug/Release、完整format/analyzers、正式JS/SDK包、真实宿主/CLI/访客/主题/窄屏。旧成功链与音频格式/PG十万噪声不重跑；全部formal/browser/full-product acceptance=false。
- 两项用户例外仅手机图片链接可用宽度、删当前导航覆盖层返回原文章并保引用；不得造第三项例外。

## 协作与操作约束

- 先读agent.md。Root负责SDK/安全/存储/内核/主题/迁移/跨系统核心且先Release编译。Terra只读gpt-6.1-terra；Sol独立叶子gpt-6.1-sol/high；fork none、精确单写者、最多返修2轮。中文注释/提交，TimeProvider，SDK模块边界/公开清单，DTO JSON set，一站一集中场景；复用现有测试而非堆小文件。
- 保护用户dirty docs/plan/33-collaboration.html，未跟踪AGENTS.md/CLAUDE.md、client/npui/icons/wp-icons/__pycache__，不提交/不删；tmp不bulk stage。此前批量artifacts/cache删除自动审查拒绝已报告，不重试绕过。共享WP readonly。外部Git每命令代理http://127.0.0.1:10886，不改global/remote。
- pnpm.cmd cwd client；stylelint用--filter @netpress/editor exec，根无依赖。Windows原生命令不接受目录glob，rg目录配-g。缓存JS sourcemap或JSON单行极长，rg --max-columns180或Python解析选字段，不直接打印整个文件。
- Python Path.read_text用encoding='utf-8'；write_text必须encoding='utf-8',newline='\n'。上一批默认Windows CRLF改C# raw fixture曾导致误报，仅自有文件归LF解决，不动用户33。
- MTP dotnet test --project ... -c Release -- --filter-class FULL.CLASS；--filter-method必须完整namespace.class.method；零测试不算过；dotnet转发--help曾崩，直接测试EXE --help可用。dotnet format仅自有文件whitespace且日志重定向，最终统一analyzers；pnpm -t参数避免Windows pipe引号丢失。
- 无手动压缩工具，每批更新此接续与归档，等系统压缩后照记录继续；不宣称手动压缩已执行。

## 当前查询家族核心准备（开发检查通过，迁移未完）

- 用户再次强调整模块先集中发现、文档记录、冻结，再集中修复、最后统一测试。沿既有集中修复阶段，不重启全量巡检。新文档editor-query-authoring-contract.md先记录七块原生保存/现有缺口/迁移边界；此检查点只是core preparation，不能算本批或E-039完成，也不减15/30计数。
- canonical七块支持：query布局/anchor/wide-full，无排版色；pagination八排版/bg/text/gradient/link及固定默认flex，pagination/no-results的原生align=true均投影5值；三个分页子块八排版/bg/gradient/anchor，无textColor；posttemplate八排版/bg/text/gradient/link、四边间距、border4/gap/layout及wide-full；noresults无layout。每块显式customCss。新增query-definitions.ts七个fallback，实际API/主题/插件优先，后备81→88，核心94/入口27不变。
- BlockLayout/server及effectiveLayout/client读取显式属性默认值，缺省或null只呈现default，不回写作者树；Manifest supports.layout.default只在没有显式layout属性时投影成Record默认。LayoutPanel给子面板只读替身节点、toolbar读同一个effectiveLayout。分页缺省/null仍flex；posttemplate默认flow，gap1.25em只CSS。**裸grid无columnCount时PHP规则是12rem自适应，native JS UI解构columnCount=3不代表访客默认**；显式3才固定3。旧is-grid补display:grid保兼容。
- QueryView补style.cssText，QueryBlockView外np-query接真实style/id，layout类在contentDOM使starter/chrome不参与；empty content显式display:none防布局CSS复活。分页previous/next由span→无href的a，使父链接色实际作用但不跳转；富文label/子身份保持。query.css排除is-layout-grid/flex，访客posttemplate不再强制默认grid/1.5rem，flow li间距规则匹配真实ul；StyleCss明确七块主题selector。
- 复用原单canvas/it、QueryLoopBindingTests单站/Fact及BlockLayoutTests单站/Fact，新增测试类/Fact/it均0。6前端文件17唯一通过：container集中1、layout4、LayoutPanel3、views/query1、views/query-pagination1、supports7；后端2。type通过，10TS ESLint、1CSS stylelint、8C# owned whitespace通过，相关Release编译0警告。Blocks/Theming核心先编译后下放叶子。SDK公开/i18n新增0，未重建正式资源/SDK，无浏览器/原生导入验收。
- 同canvas检查实际默认控件/8排版/gradient+link/anchor/class、posttemplate全4间距/border4、显式grid3/defaultgap、pagination null-flex/toolbar/bindings、query empty starter隔离、undo/copy-paste/保存重开。同站验证API正负及align矩阵、作者树exact重开、真实正文访客CSS/预览、互不污染及四种布局缺省/null/grid/grid3。BlockLayout增加manifest默认优先级+missing/null在预览真实呈现，不写作者JSON。复核消费者还发现默认grid的跨度样式直接读取原始父layout会异常；CoreBlockRenderer及canvas/layout均改用effective值，同canvas/site补180px默认grid+span2证明，定向复跑通过。
- 修正测试设施而非改安全契约：原LayoutPanel测试尝试点击绑定后已关且禁用的菜单，改断言disabled/无menu/no-write；旧BlockLayout核心白名单未包含已做容器/图库/social，明确补全并加块/flag诊断；旧查询ul精确class加入flow。新后台fixture最初用Liquid字符串导致customCss被既有SanitizeContext(false)剥离，改用管理员已保存正文；preview按既有契约固定第1页/#/无previous，访客第7页检查全部目标。不能把这些fixture失败算新产品问题。
- 证据artifacts/editor-next-query-source/query-authoring-core-development-checkpoint.json；machine queryAuthoringPreparation/latest，HTML45/32同步；八冻结段与63a逐值相同，15/30不变。原生14个block.json及post-template.php/css/layout.php、两份cached JS SHA保在证据，只读旧私有参考容器，无setup/写入/重建/新浏览器验收。所有叶子已完成，无待用户问题。
- **下一步root核心迁移**：HtmlBlockConverter当前七块落default（有children→group）；WxrExporter当前调用动态renderer固化结果并可能删空模板。必须新增QueryTransfer专用递归路由：query保存tagName壳+原children；pagination/no-results/posttemplate保存children-only；3分页leaf selfclosing。原生query对象与NP平铺字段双向映射，保queryId/tagName/layout/metadata/labels/arrow/showLabel/midSize。已有backend numbers midSize原本2，不误报已修。
- 引用边界：HtmlConvertOptions已有MapTermId/MapAuthorId/MapContentId。WxrImporter私有JSON动态筛选目前仅latest-posts/terms-query/avatar，需要接query。query现单AuthorId/单ParentId等，不支持的native条件先保留并明确E013/E041执行待补，**不能悄悄扩大查询**；不要照抄latestposts author=-1，因为QueryBlock.Build会忽略非正author。内容forwardrefs需要检查既有pending remap，不可同数字匹配外站ID。现NP分页key contentId/blockId/renderPath隔离保持；native queryId只需迁移保存，勿随意改现URL。
- 相关入口：CoreBlocks.cs547-638；QueryBlocks.cs QueryAttrs/Build/Render；QueryPaginationBlocks.cs（state在同一文件，不是QueryPaginationState.cs）；TermsQueryTransfer可参考children-only动态保存；WxrImporter BodyOf685附近、WxrExporter terms-query路由510附近、HtmlBlockConverter354附近。EXTRA_ATTRS已保未知属性，后备不必为每个原生未建模值露出JSON设置。不要再长时间推测未核实字段，按实际路径集中实施。

## 上一图库/表格批

详细实现、原生目标纠正和验证证据见[图库/表格归档](context-archive-gallery-table-2026-11-06.md)，提交63a2989d。仅开发检查，最终统一验收仍未执行。

## 下一项与归档

- 查询核心准备若未提交：仅精准提交自有产品/计划/归档（保护33/AGENTS/CLAUDE/pycache/tmp），不push；然后直接继续上述查询迁移，不重开全模块发现。图库/表格已提交63a2989d。
- 已有remaining_media_query_targets Terra完整16行映射（表格具体作者typo由上述原生save复核更正）；docs editor-remaining-shared-targets.md记录。后续优先query/query-pagination/previous/numbers/next/query-no-results/post-template，再post-title/date/excerpt/author及featured-image残spacing、navigation gap/align。不要只开flags：当前这些专用WXR路由有未接；动态配置/模板子树不能固化当前查询结果。
- query/post-template已补layout；默认读取尊重属性default，旧string不产生新CSS。继续从具体迁移/renderer/原生save契约实施，不复扫全repo；保持作者和主题selector目标区别，不再次仅凭主题selector推断作者保存结构。
- 下一集中后端场景若有query：防止查询主fixture文章自身（会包含query再递归）；用独立简单page fixture和query postType=page，或明确过滤/排除范围；保缓存、动态预览/visitor和子模板身份。E013/E015专有工具栏/设置及E007/E008其它检查器仍独立队列，不把共享子范围当整组完。
- E023仍6个API-only离线fallback（七个查询fallback已补；正常运行不缺块）；父子exposed/contentOnly/reusable与全主题/全局继承仍E037/E039。无第三项批准例外。
- 前六类完整事实见context-archive-root-authoring-2026-11-06.md；四容器见context-archive-container-authoring-2026-11-06.md；图片阴影见context-archive-image-shadow-2026-11-06.md；文本流/元素色见context-archive-text-flow-elements-2026-11-06.md；数字/plugin/media见context-archive-number-and-plugin-2026-11-06.md。每批保存接续，不主动声称已压缩；系统压缩后继续。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
