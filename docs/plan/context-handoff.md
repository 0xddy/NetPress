# NetPress 接续记录（2026-11-06）

## 当前目标与执行阶段

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。仓库G:/Development/Project/NetPress，branch week4-editor。f23fd7fe为查询七类核心准备；当前动态公开出口基础已过开发检查，但导入/引用/完整筛选仍待做，最新提交看Git log。整个目标未完成。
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

## 当前查询公开出口基础（开发检查通过，导入/引用未完）

- 上一轮goal有实质进展f23fd7fe；本轮root亲自实现src/NetPress.Transfer/Html/QueryTransfer.cs、WxrExporter专用递归，Transfer Release0警告后才派Sol扩原TransferTests第一Fact。不要再重开全模块发现。phase仍concentrated-repair，15/30及原八冻结段不变，E039和整个迁移都没完成。
- 七查询类型专用保存：query真实作者壳+原children；posttemplate/pagination/noresults只原children；3分页leaf和空children-only容器selfclosing。native blocks.js3719 getCommentDelimitedContent确认空content自闭合。post-title/excerpt/author新增Contextual动态声明，post-date已有PostDateTransfer.ExportFormat及专用Wxr分支必须复用（不可generic遮蔽）；post4完整原生属性别名/作者能力仍后续范围，不把原生形状17之类fixture当NP length别名已映射。
- QuerySaveIds在正文根预扫描所有query、递归共用；已有唯一非负ID保留，缺省/重复取空闲0起。源树不变。QueryTransfer.Appearance仅投影各块真正支持的字段，父query不带排版色，分页leaf无textColor/spacing，posttemplate全4spacing/border/gap；metadata/bindings经现有SavedAttributes。普通query默认显式10/inheritfalse，raw query未知成员继续保留。
- 原生只读新证据：运行中旧私有容器cat wp-includes/blocks.php→query-authoring-native/blocks.php。2820–3047确认taxQuery新结构include/exclude→taxonomy→IDs，旧taxonomy-key/categoryIds/tagIds兼容，**include_children固定false**；author正整数/逗号字符串/数组，parents多ID，format是格式分类法OR条件。此事实比旧猜测优先；post-template.php和layout.php及cached JS复用。
- ExportTaxonomiesAsync解析本站旧slug/termFilters，按taxonomy一次unpaged读所有terms，包含后代显式展开IDs（原生无后代开关）；metadata.netpressQuery={version:1,attributes:原平铺配置,nativeQuery:公开投影快照}保存NP扩展语义，供下一阶段校验恢复。排除AND等价并集；包含的重复/包含关系用小集合；非包含的独立include AND当前抛ContentException明确不能原生投影，**该限制还未结案，不得称全互操作完成/第三批准UI例外**。ids:[0]包含条件不能当未配置丢弃，公开保0空命中。
- 同时复核全部WxrExporter renderer调用：cover/media-text抽保存壳原会先渲染query children，已用SavedShell克隆原attrs/身份但不含children/绑定，再递归原树。旧SavedLeaf只在有bindings时克隆，不能拿它代替SavedShell。其它已知core容器递归保持同一QuerySaveIds；未知插件的专属迁移不能据此宣称全覆盖。
- 唯一开发检查：原TransferTests.最新文章保留动态筛选全文样式和公开WXR的原站身份映射，仍一site一Fact，在原业务结尾另建page并Content=page出口。5query同级/跨group嵌套/cover/媒体文字，缺ID/7/重复7，inherit/独立/emptysearch、7query+4postleaf、5align、四边样式、CSS、bindings/metadata、原JSON不变、术语后代/排除并集/ID0/空3容器均通过。QueryExportRendererGuard完整委托SDK4个render入口、递归遇core/query就失败；真实cover/media-text图片和原子树保留，证明不把query送runtime。正例直接store.Save须AllowCustomCss=true；已用persist断言确认原先被既有sanitizer剥离，未改安全规则。
- 精确MTP真实1成功0失败0跳过（不是全TransferTests类），受影响Release编译0warning；3owned C# whitespace通过，仅通用workspace加载提示。没有前端改动/新Fact/SDK公开/译键，无正式资源/包/完整门禁/浏览器或原生WP导入验收。证据query-public-save-development-checkpoint.json，machine queryTransferExportPreparation/latest，HTML45/32同步。所有子代理已完成，无待用户问题。

### 直接下一步：root实现导入与引用，不再长篇推测

1. QueryTransfer.Import(type,source,options) + HtmlBlockConverter七块专用分支，保原children/7类型。Post-date已有converter专用路径；另3post leaf需要专用属性对应，尤其NP excerpt length与native excerptLength，别用测试直接给native键冒充转换完成。作者attrs基于现有Appearance/ImportGroup按支持过滤。
2. **恢复NP扩展前先在源身份下比较**source.query与metadata.netpressQuery.nativeQuery（version1）；相同才恢复attributes，原生用户改query就以新原生配置为准。比较必须早于ID映射，否则旧ID快照必不相等。原配置恢复后只映射一次，不能以旧metadata覆盖用户新条件。metadata自身原文可留，下一出口覆盖新快照。
3. 原生query默认perPage=null/inherit=true，不直接套NP插入默认10/false。转换平铺时显式保null/false/[]及default值；client serialize/json.ts315-342当前会丢null/schema默认，**raw query存在时，对查询平铺字段需保这些清空/默认值**，否则重开/导出复活旧raw条件。导入必须先物化全部平铺字段，未知query留EXTRA_ATTRS，不暴露无功能JSON入口。只扩既有canvas集中场景。
4. term native include/exclude/legacy→QueryTermFilter.IncludeChildren=false，按原WP taxonomy名调用MapTermId，再转NPtaxonomy（post_tag→tag）。私有JSON路径不能用旧raw query重建覆盖作者后来改的平铺author/termFilters；分别映射实际平铺值与raw副本，别二次map已换本站ID。缺失包含0空命中；缺失排除/作者/parent不能扩大查询（QueryBlock.Build现author<=0忽略，不能照抄latest-posts author=-1却不改runtime）。
5. 内容exclude/parents涉及前向引用：WxrImporter.BodyOf早于当前/后续item保存登记，ContentIds通常尚无对应。public路径由converter映射、private由BodyOf显式映射，两分支互斥。可新增HtmlConvertOptions内部DeferQueryContentReferences给WXR用，普通converter仍用MapContentId；WXR另存origin+源IDs+期待当前值的pending标记，末尾内容全登记后只对未被作者改过且本次origin匹配的槽回填。不要信任导出站旧pending标记；先剥离再生成。RegisterExisting重导也需识别本次原有合法未解标记。不能把未解析引用换成本地同号ID。
6. ImportState.ContentIds本身不排除重复源ID，_ambiguousIds只在FieldTargets门禁处理；query内容映射须另排歧义。不能直接套CanMapFieldTarget，因为其还依赖tracksReferences（普通WP文档可false）。现PendingNavigation收集/回填可参照，但不要破坏导航；新队列或共用都要精确防二次映射。
7. Native多author/多parent/format的执行仍E013。SDK ContentQuery目前单AuthorId/ParentId，有ExcludeIds/TermFilters；要真正支持时由root扩SDK+存储表达式+缓存键+公开清单再编译后派叶子，不把JSON保存/永久空结果当最终原生功能。post_format→PostFormats.Taxonomy已有TaxonomyNames映射；单default native perPage还需按站点设置契约核实，不能猜。现NP query-page key contentId/blockId/renderPath隔离保留，native queryId迁移保存，不擅改站点现有链接。
8. 根核心编译后继续扩**同一个**TransferTests第一Fact做public/private真实往返、来源ID冲突/缺失/后引用、元数据更改及CSS权限；QueryLoopBinding同Fact查真实筛选/缓存/preview/visitor，canvas同it查默认清空及保存重开。开发仅必要affected checks，整轮冻结再正式包/全门禁/真实WP导入与宿主统一验收。用户禁止每发现一项就重跑整套。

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
