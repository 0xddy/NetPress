# NetPress 接续记录（2026-11-06）

## 当前目标与执行边界

- Goal active/unlimited：连续完成仓库内总计划，不等提醒、不定时、不push；npm发布暂缓。week4-editor，G:/Development/Project/NetPress。上一轮属progress，当前已实现四项排版核心/面板/运行时/迁移并通过定向检查，不能标整个目标完成。
- 整模块发现已收口：phase=concentrated-repair。权威45-editor-issue-audit.html、editor-discovery-freeze.json、32-progress.html。原45问题定义/12证据hash、44原核心/42候选/7交叉的冻结结论不改；发现完整不保证潜在缺陷穷尽。现94核心、27专用入口；14组已修待统一验/31组未完不变，接通入口不当全验。
- 固定31项队列：共享E027/E037/E039；内容媒体运行迁移E005/E019/E013/E023/E041；检查器E007/E008/E010/E011/E012/E014/E015/E017/E022/E025/E026/E029/E031/E032/E036/E038/E040/E042；外壳输入性能E001/E002/E004/E006/E020。当前inProgress含E005/E019/E027/E037/E039，开发子范围完成不等全组最终验收。
- 只保两项用户例外：手机图片链接可用宽度；删当前导航覆盖层返回原文章并保引用。不得称第三例外已批准。
- 开发只必要compile/type/lint/受影响场景；整轮代码冻结后再全前端、Debug/Release、完整format、正式资产/SDK包、真实宿主/CLI/访客/主题/窄屏统一验。旧成功链/6格式/PG十万噪声不重复；失败按实际影响复测。
- 先读agent.md。root做SDK/存储/内核/主题/安全/跨系统核心且先编译；Terra只读gpt-6.1-terra，Sol独立叶子gpt-6.1-sol high，fork none，单写者，最多两轮返修。中文XML/提交；TimeProvider禁UtcNow；模块仅SDK；C# API同步PublicAPI.Unshipped；JSON DTO用set；新测试一站一集中场景。
- 保护用户dirty docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md、client/npui/icons/wp-icons/__pycache__/。tmp/为临时施工脚本，不整体stage/delete。旧artifacts/cache批删被自动审批拒绝，不重试/绕过；共享wp-reference-wordpress-1/db-1只读。外部Git每命令先proxy http://127.0.0.1:10886，不改全局配置。
- pnpm.cmd须在client工作目录；MTP精确--filter-class且0测试不是通过。rg --files先找路径；PowerShell不对原生工具传src/foo/*这种目录通配（用-g）；避免大JS sourcemap/rawDOM巨行，定点40–80行。commentary中文≤60秒；无主动压缩工具，保存摘要后续做，不声称已手动压缩。

## 本轮四项排版已做及证据

- 早先产品6ead24fa数字控件、b187c108三处插件局部异常、cd72ae2c媒体预览；50d87025保存排版原生契约。本轮提交见git log；只提交自有源码/测试/文档，用户文件未碰。此前细节在context-archive-number-and-plugin-2026-11-06.md，不重跑5/9/24+3旧通过链。
- E037四项默认关闭的SDK/manifest/REST字段TextIndent/TextColumns/WritingMode/FitText，仅段落开启。flat attrs textIndent、textColumns、writingMode、fitText。新BlockTextFlow公共安全校验；12个新SDK符号已同步（4flag×get/init+class/3方法）。API DTO和BlockMappers显式新字段已补，初始真实场景抓到漏投影并修复。
- 面板TextIndentControl复用SDK NumberControl：px步1，em/rem/ch .01，%/vw/vh .1；slider px0–100、relative0–10步.1；空切单位本地保留，旧负缩进仍正确显示并blur按min0提交。栏目min1 max6自定义上下按钮；方向horizontal-tb/vertical-rl、RTL vertical-lr，再点取消。只有已确认段落支持，不盲目开放全部核心块。
- fit开清预设/自定义字号，关/reset为null，显式字号同patch退出fit；绑定/只读含重置菜单。fittedFontSize仅给小于12px警告，单次出现播一次，恢复后再次变小可再播。11键全来自原生中文包，4815资源；两glyph text-horizontal/text-vertical，191总数，原189项逐值未改。
- 共享src/NetPress.Blocks/Core/fit-text.js通过Symbol.for("netpress.fit-text")注册内部measure供编辑器，访客观察器排除.ProseMirror。算法ownerDocument Range宽度/scroll/client/flex父容器、padding和已有可滚高度，整数二分0..2400；resize/content/class/move/remove重算，取消时恢复原font-size/priority并断开RO。源非正式打包资产，不把实测px写attrs。
- canvas/fit-text.ts插件把像素放metadata Decoration，测量期间临时style结束恢复，装饰用原生important优先级；doc变化保上次map直到重测，避免先清样式造成重建/闪动。当前节点与父RO随doc变化刷新，close取消帧并disconnect；跨owner document测量可用共享主window算法。root集中场景mock几何验证，不能外推真实字体/竖排视觉/窄屏。
- FitTextAssets按请求扫描一次节点引用并去重，缓存父树也可发现fit后代；CoreBlockRenderer.Rendered入口覆盖冷/暖/接管，预览不排。公共WXR前三style.typography、fitText顶层及has-fit-text，丢弃测量字号；私有JSON原样，公私×AllowCustomCss两值四组合实际往返。旧安全负缩进/正整数9栏仍可呈现（1–6是UI范围）。
- 验证：5前端文件66唯一项（typography2、fit-text1、supports7、blocks/colors合56）；后台BlockTypographyTests精确类2整站Fact；新增前端2、后台1集中场景。editor type、11TS ESLint、新CSS、14个C#定向whitespace verify、Transfer/Blocks/Api相关Release零警告通过。初次format发现CRLF/空格，已仅格式化自有14文件后verify过；完整format analyzer gate仍留末轮。已有supports.test最小高度库存遗漏pullquote/verse已对照原声明补齐，不改其产品能力。
- 检查点artifacts/editor-next-query-source/text-flow-development-checkpoint.json，机器typographyDevelopmentScope/latestDevelopmentScope；源hash含wp-paragraph-block.json、wp-typography.php、wp-fit-text-frontend.js、typography-native-zh-labels.json。原生field/单位/重置源码事实在typography-contract-source-inventory.json及机器typographyContractPreparation；旧prep未冒充实现。正式JS/SDK包、实际NP宿主/访客/保存重开/历史/绑定/只读/主题/真实尺寸/窄屏未统一验，所有acceptance=false。

## 直接下一项

- E039共享能力30块声明/父子作者能力。先读取台账shared-author-supports-gap及artifacts/admin-wp-remaining/editor-full-audit/shared-author-supports-evidence-review-039-v2.json、native-author-semantic-review-003.json；对照当前94块的CoreBlocks.cs及各partial与client/schema/definitions.ts，排除后续专用块已实现部分，不重新开全模块巡检。
- 既有flags/属性分别守TypographyPanel、ElementsPanel、BorderPanel、DimensionsPanel；不能只加入口而不核wrapper/特定img/容器实际样式承载。根契约先：C#注册/前端镜像/安全渲染与Transfer同步、必要Release编译，再派独立声明/面板叶子。四个新排版能力不要据Typography共用对象盲开所有块；需按原生实际metadata与已冻面板条件映射。
- 原生代码本地仅部分js，wp-includes/blocks目录不存在；读取本轮三个缓存，其他block.json可只读docker exec精确私有web cat /var/www/html/wp-includes/blocks/<name>/block.json。不因找不到本地目录反复重搜，不bootstrap共享WP。当前所有子代理已完成，无其他写者。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
