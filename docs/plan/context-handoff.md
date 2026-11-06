# NetPress 接续记录（2026-11-06）

## 当前目标与执行阶段

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。仓库G:/Development/Project/NetPress，branch week4-editor。f23fd7fe为查询七类核心准备；当前公开出口、原生导入和复数筛选执行已过针对性开发检查；引用生命周期已补验，剩余语义和最终验收仍待做，最新提交看Git log。整个目标未完成。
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

## 下一步明确入口

1. 进入post-title/excerpt/author的原生属性、渲染/预览/作者面板/迁移。Terra post_leaf_native_contract_loci已只读查：cached query-authoring-native post-title/excerpt/author.json是真实定义；title level2/levelOptions/isLinkfalse/rel/linkTarget_self/placeholder；excerpt moreText/showMoreOnNewLine true/excerptLength55；author textAlign/avatarSize48/showAvatartrue/showBio/byline/isLinkfalse/linkTarget_self、inserterfalse、duotone目标avatar img。
2. NP差距定位CoreBlocks.cs646–654/672–679/702–708和QueryBlocks.cs278–300/356–381/434–459：title缺rel/target；excerpt旧length120字符不是原生excerptLength别名；author仅prefix/isLink。前端尚无对应专用面板；只有PostDate/TimeToRead/Terms及LatestPosts可参照。converter333–335和Exporter619–633目前只动态声明，非完整属性迁移。
3. 原生excerpt本地PHP块文件未缓存；已有artifacts/latest-posts-source/formatting.php4029 wp_trim_excerpt（空摘要从正文、去shortcodes/blocks/footnotes），4120 wp_trim_words按wp_get_word_count_type+UTF8决定字符或空白词，不能把NP length直接alias。JS block-library.js59008–59073已有编辑预览。Docker LinuxEngine在本轮docker ps实测离线（named pipe不存在）；后续按需要恢复本地Docker只读取现有私有参考容器PHP，不动共享WP、不新建/重装站点，也不把缓存JS当服务器完整证明。该外部状态不影响本轮独立场景成功。
4. 公开迁移仍有独立同taxonomy include AND无法直接投影（当前明确抛错）、未解析引用公开投影；parents/formats等E013面板及E023/E041功能仍待；不以空结果/静默OR替代全部功能，不造第三UI例外。单篇继承已补针对性证明不重做。
5. 最终整轮冻结才完整前端/Debug+Release/analyzers/正式包/真实WP导入与宿主主题窄屏验收。当前未完成大目标，不标goalcomplete。接续前查gitstatus/log，保护33/AGENTS/CLAUDE/tmp/cache。

## 上一查询家族核心准备

能力、默认布局、七个后备定义与17前端/2后端检查详见[查询作者能力归档](context-archive-query-authoring-2026-11-06.md)，提交f23fd7fe；不重做成功链。

## 上一图库/表格批

详细实现、原生目标纠正和验证证据见[图库/表格归档](context-archive-gallery-table-2026-11-06.md)，提交63a2989d。仅开发检查，最终统一验收仍未执行。

## 下一项与归档

- 当前查询公开出口基础若未提交：仅精准提交自有产品/计划/归档（保护33/AGENTS/CLAUDE/pycache/tmp），不push；然后直接继续上述导入/引用映射，不重开全模块发现。图库/表格已提交63a2989d。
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
