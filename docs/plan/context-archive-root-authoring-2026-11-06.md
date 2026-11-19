# NetPress 接续记录（2026-11-06）

## 当前目标与执行阶段

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。仓库G:/Development/Project/NetPress，branch week4-editor。产品前批e7e883f2为四容器；本批六类同根修复及台账已过开发检查，最新提交看Git log。整个目标未完成。
- 用户要求整模块先发现并记录、冻结、集中修复、最后统一验收。当前phase=concentrated-repair，不重启全模块巡检。权威45-editor-issue-audit.html、editor-discovery-freeze.json、32-progress.html；六类实施映射editor-shared-root-repair.md。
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

## 本批六类同根修复（开发检查通过）

- list-item/buttons/video/embed/site-title/site-tagline共用canonical authoring-supports.json，后端AddCore和前端fallback投影同源，不覆盖真实API/theme/plugin定义。六类anchor真；list/buttons/site八typo、gradient/bg与border4，buttons text false且维持既有flex/buttonGap，无重复generic Layout/BlockGap；video仅四边margin/padding，embed仅margin；site额外writingMode。
- defaultControls按原生语义：list/site border=[]，buttons四项；list/video/site spacing=[]，embed margin，buttons padding/margin/blockGap。WP spacing未列键回落true，前四容器padding/margin/blockGap提示已校正（column无margin能力所以不显示）；不把spacing规则套到border/color/typo。Manifest gap支持数组/对象/旧bool shim、竖排实验别名且plain优先；未新增SDK符号。
- RootAuthoringTransfer新内部helper按支持白名单复用文本安全编码，出原生li/div/figure+WP注释；li行内富文本从可信renderer提取，已序列化子列表直接串接不经DOM重写，保嵌套身份和顺序；视频保tracks/poster/caption/flags，controls true公共可按默认省略，false显式，private JSON exact。embed公共仅URL/provider并且导出不调用远端resolver，不固化远程HTML；classic/comment两入口保样式/metadata/align并剥生成外壳类。站点文案沿动态自闭合SiteIdentityTransfer，竖排已走原Text规则。
- Video/Embed View根class/style/id经wrapperAttrs且factory传实际宿主definition，直接旧构造默认CORE仅保兼容；不盲用CORE覆盖API。Embed外观paint拆出render，在所有update（含applying分支）同步，不重建表单/焦点/重新解析。根与内层SiteIdentity旧重复相对字号已修：作者值只在wrapper计算，内层已作者化属性inherit覆盖h1默认，textAlign专用仍保。
- 原集中container-authoring.test.tsx和BlockContainerAuthoringTests.cs扩充，无新测试类/it/Fact。5前端文件38唯一：扩充集中1、supports7、原blocks-dom站点共享/输入法/历史只选1、原video+embed29；后端3：扩充单站集中1、原全WXR1、原结构文本1。真实REST/保存重开/preview/visitor、四private×CSS权限、li嵌套、video controls真假、动态站点自闭合均有断言；前端真实菜单内部操作/8typo/gradient/border/各边spacing/buttonGap/anchor/undo/清空后copy-paste/save重开。
- jsdom cssstyle独立最小复现：padding-top11,bottom12,left13,right14被错误合并为padding:11 12 13 14，CSSOM得到bottom13/right12。测试原始spacingAttrs CSS和每边作者值严格核，reference元素只隔离模拟器CSSOM重排，不当真实四边几何验收。不要为模拟器改产品CSS。
- editor type、5 TS lint、7 C# whitespace verify、Transfer/API Release零警告；0CSS变更无需stylelint；资源4825/图标191不变。CA1861固定数组修为static readonly，不suppress。源构建/完整包/真实浏览器尚未做。
- 证据root-authoring-development-checkpoint.json，机器rootAuthoringDevelopmentScope/latestDevelopmentScope，HTML45/32均同步。冻结8段与本批前HEAD逐值核对未变。所有产品/测试叶子已完成，无活跃写者、无待用户问题。

## 下一项与归档

- 本批自有产品/台账/接续如未提交先精准提交，不stage用户33/AGENTS/CLAUDE/pycache/tmp，不push。之后直接推进剩余E039现有冻结矩阵，核gallery/table及query/post家族专用样式目标后集中接通，勿只开flags。父子exposed/contentOnly/reusable和主题全局/继承仍E037/E039；Cover overlay E007/Columns E008专有交互独立，不把已成同根能力当专有侧栏完成。
- E023仍13 API-only离线fallback（正常运行不缺块）；E019虽27接线仍有具体迁移/设置等残项。下一入口以冻结30项依赖队列为准，不重开全量发现。
- 前四容器完整事实和旧private环境记录见context-archive-container-authoring-2026-11-06.md；图片/阴影见context-archive-image-shadow-2026-11-06.md；文本流/元素色见context-archive-text-flow-elements-2026-11-06.md；Number/plugin/media见context-archive-number-and-plugin-2026-11-06.md。只按所需范围读，不重复加载已成细节。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
