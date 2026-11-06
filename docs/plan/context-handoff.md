# NetPress 接续记录（2026-11-06）

## 当前目标与执行阶段

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。仓库G:/Development/Project/NetPress，branch week4-editor。前批88497386为六类同根；当前图库/表格已过开发检查，最新提交看Git log。整个目标未完成。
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

## 当前图库/表格批（开发检查通过）

- canonical gallery补bg/gradient、padding/margin全4、border4、gap axes、anchor，无typo/textColor/通用layout；默认color=[]，border色/圆角，spacing仅gap。Table补8typo、bg/text/gradient、全4 spacing、border色/宽/线型（无radius）、anchor及5 align；默认typo字号/color bg text/border3，spacing=[]。AddCore增加Align list投影。两类显式customCss属性及fallback同步；核心94/入口27不变。
- 特别注意：原生selectors.root是主题规则目标，不能据此推断作者保存目标。本批初始误判table作者字体在内层，已复核缓存block-library.js:75115-75178的save及edit纠正：作者typo/spacing/identity在figure，color/border/customCss在内table，caption独立。BlockWrapper/schema wrapperAttrs保typo在figure，C#/TS TableAppearance不重复字体。StyleCss.Compile的主题typo仍指.np-block-table>table，主题margin/padding单独给figure；gallery主题selector明确.np-gallery。
- TableBlock渲染figure.np-block-table > table.np-table + figcaption；PM保tableRole/行格模型和tbody content hole，图注经安全inline schema重建，不把raw HTML直接挂画布；parse新figure与旧裸table保表头和图注。结构/单元格/合并拆分原测试仍绿。
- GalleryView传实际宿主definition，wrapper class/style/id同步且保selected class、子ImageView DOM身份和顺序；内grid row/column-gap inherit，默认var(--np-gallery-gap-default,var(--np-style-block-gap,.5em))只CSS。原媒体追加/选择/上传/图注不重做。
- RootAuthoringTransfer扩gallery/table白名单；GalleryTransfer复用标准外壳/外观再保媒体设置和原始子块串；TableTransfer区分作者排版与内表色/边框，公共figure/table/figcaption及WP注释，保rows/跨度/对齐/metadata。纯HTML figure字体为权威，旧裸table字体fallback；comment JSON和classic两路都测。表格public为当前NP自动列宽写hasFixedLayout:false（WP默认true），cell同时class/data-align，不写入NP作者JSON。E015定宽/页脚UI仍未完成，勿将false出口当全定宽支持。
- 缺stripes是实际style registry未登记，已登记stripes并镜像fallback；默认由通用控件隐式提供，原生regular导入归默认空值，避免重复默认菜单/非原生is-style-default；新增Table.Stripes中英PO/POT，经现有CLI i18n compile编译4826条，SDK/TS生成资源各仅1键增量。SDK公开符号0，glyph191未变。
- Native common.css的color/width及各边默认solid以低权重CSS补齐（不写作者attrs，显式none优先）；TableBorderCss生成原生色/宽/型向行格继承及边色规则，必须拼在Base/stripes之后，防同权重条纹默认透明覆盖作者边色；同场景严格验CSS顺序。Base表格默认cell .5em/1px solid，外壳margin0/横向滚动，striping样式；不擅自用npui边框覆盖。图库旧.75rem改原生变量回落。原生CSS从既有私有容器只读cat存native-{table,gallery,common}-style.css，无setup/写参考环境。
- 复用原单站Fact与单画布it，无新测试类/Fact/it。8前端文件51唯一：container集中1、原table36、仅core/table DOM快照1（其余29未选）、supports7、image-effects1、shadow1、i18n1、旧BlockPanel边框3。后端5：扩充BlockContainerAuthoringTests1、原结构文本1、原全WXR1、原CssScope1（namespace NetPress.Content.Tests）、原ThemeStyleTests.分层合并令牌编译与全局样式表三级规则1（namespace NetPress.Contents.Tests）。失败或重跑不累计。
- 后端同站验证REST/存储重开/preview/visitor/冷暖cache、4 private×CSS权限、权限投影后private整JSON exact、public modeled fields逐项/字段集合exact、native注释与无注释HTML、4 gap/5 align、仅width与color+none、不把solid写作者JSON、危险caption/cell及unsupported radius不投影、实际stylesheet selector命中、theme Compile内外隔离。前端实际菜单/默认提示/每边CSS/双轴/anchor/历史/先清后copy-paste/保存重开，CSS无权限paste不恢复，2em只figure一次、caption无直接色边框。沿用先前独立jsdom四边重排证明，原始CSS严验，不把模拟器误差算产品差异。
- editor type、8 TS eslint、1 CSS stylelint、15非生成C# whitespace verify、Transfer/Theming/API Release零警告；SourceMessages.g.cs通过生成器校验不算手动格式文件。原renderer两精确表格HTML更新figure/table/figcaption，前端只改core/table快照，未bulk更新其它样本或掩盖原DOM样本guard缺项。
- 证据gallery-table-authoring-development-checkpoint.json，机器galleryTableDevelopmentScope/latest，HTML45/32同步。8冻结段与本批前HEAD逐值不变；仍15待统一验/30未完；fullProduct/formal JS/SDK/真实host/theme/narrow/native WP import acceptance全false。三份nativeCSS、block-library.js和table/block.json hash在证据里。所有写代理已完成，无待用户问题。

## 下一项与归档

- 本批若未提交：仅精准提交自有产品/计划/归档（保护33/AGENTS/CLAUDE/pycache/tmp），不push；然后继续剩余E039 query/post/navigation家族，不重开全模块发现。
- 已有remaining_media_query_targets Terra完整16行映射（表格具体作者typo由上述原生save复核更正）；docs editor-remaining-shared-targets.md记录。后续优先query/query-pagination/previous/numbers/next/query-no-results/post-template，再post-title/date/excerpt/author及featured-image残spacing、navigation gap/align。不要只开flags：当前这些专用WXR路由有未接；动态配置/模板子树不能固化当前查询结果。
- query/post-template CoreBlocks现未声明layout，泛用schema和工具栏按object layout.type读；未查到旧string消费不代表无旧数据。下一批从当前具体schema/View/renderer/原生block.json查契约，不复扫全repo。Native metadata仅supports不含attrs default，用既有私有readonly源读具体block.json/save确认，避免再次把selector当所有作者DOM目标。
- 下一集中后端场景若有query：防止查询主fixture文章自身（会包含query再递归）；用独立简单page fixture和query postType=page，或明确过滤/排除范围；保缓存、动态预览/visitor和子模板身份。E013/E015专有工具栏/设置及E007/E008其它检查器仍独立队列，不把共享子范围当整组完。
- E023仍13个API-only离线fallback（正常运行不缺块）；父子exposed/contentOnly/reusable与全主题/全局继承仍E037/E039。无第三项批准例外。
- 前六类完整事实见context-archive-root-authoring-2026-11-06.md；四容器见context-archive-container-authoring-2026-11-06.md；图片阴影见context-archive-image-shadow-2026-11-06.md；文本流/元素色见context-archive-text-flow-elements-2026-11-06.md；数字/plugin/media见context-archive-number-and-plugin-2026-11-06.md。每批保存接续，不主动声称已压缩；系统压缩后继续。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
