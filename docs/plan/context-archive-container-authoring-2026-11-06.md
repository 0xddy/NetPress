# NetPress 接续记录（2026-11-06）

## 目标、当前真相与边界

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。week4-editor，G:/Development/Project/NetPress。前批产品b65a7705为图片效果；当前四容器共享能力已过开发检查，最新产品提交以Git log为准。不能结束整个目标。
- 全模块发现已收口，phase=concentrated-repair。权威45-editor-issue-audit.html、editor-discovery-freeze.json、32-progress.html。原45定义/12证据hash、44原核心/42候选/7交叉结论保持不变；不是潜在缺陷穷尽证明。当前94核心，27专用入口；新E017实施完列待统一验，现15组待统一验/30组未完。discoveryCloseout原14/31及31项队列是历史快照，不删除原队列；最新currentRepairProgress明确当前30项。
- 当前inProgress E005/E019/E027/E037/E039。按原依赖顺序共享E027/E037/E039→内容媒体迁移E005/E019/E013/E023/E041→检查器（E017已移待验）→外壳/输入/性能。四容器共享能力已过检查；继续E039其余共享声明，不重新全模块发现。
- 开发仅必要compile/type/lint/受影响场景；整轮代码冻结后统一全前端、Debug/Release、完整format/analyzers、正式JS/SDK包、真实宿主/CLI/访客/主题/窄屏。旧成功浏览器链、6音频格式、PG十万噪声不重跑；失败按影响复测。全部formal-assets/browser/full-product acceptance仍false。
- 两项用户例外：手机图片链接保可用宽度；删当前导航覆盖层返回原文章并保引用。不得造第三项例外。
- 先读agent.md：root负责SDK/存储/内核/主题/安全/跨系统核心且先Release编译，Terra只读gpt-6.1-terra，Sol独立叶子gpt-6.1-sol/high，fork none、精确单写者、最多返修2轮。中文注释/提交、TimeProvider、模块SDK边界、SDK公开清单、JSON DTO set、一站一集中场景。
- 保护用户dirty docs/plan/33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md、client/npui/icons/wp-icons/__pycache__，不提交/不删；tmp只本轮helper不bulk stage。此前批量artifacts/cache删除自动审查拒绝已报告，不重试绕过。共享WP readonly；外部Git每命令http://127.0.0.1:10886代理，不改global。
- pnpm.cmd cwd client。rg先查真实路径，不传Windows原生目录glob；一次读40–80行，不输出sourcemap/rawDOM/整个partialComponents。MTP --filter-method必须完整namespace.class.method；零测试不算过；--help转发dotnet曾崩，直接测试exe --help。dotnet format只自有文件whitespace，完整analyzers最后统一，日志重定向避免巨大CRLF输出。

## 当前四容器共享能力检查点（已通过开发检查）

- group/columns/column/cover元数据统一8常规typo、padding、border4、gap；前三类gradient/background/text，cover仅text；column/group/cover layout真，columns固定flex无布局作者入口且双轴gap。cover aspectRatio真、layoutJustification假。Root字体流4新能力未盲开其它块。仍94核心、E01927接通；global陈旧nativeEntryWiringCount26已校准27，不当最终验收。
- SDK加Gradients/AspectRatio/BlockGapAxes/LayoutJustification/DefaultControls共10个公开符号；DefaultControls按category→list，缺类别旧逻辑、[]明确收起。Gradients独立background支持gradient-only。manifest有6个WP实验排版别名、默认提示、ratio、gap object sides；旧C# BlockGap bool属性经BlockGapValue原始传输保源代码兼容。plain flags优先别名。
- BlockLayout.GapAxes与TShelpers读top/left，长度或var:preset|spacing|slug，旧scalar两轴兼容；默认2em仅CSS不写attrs。column默认flow，宽度改ContainerBlockRenderer.ExtraStyle合并避免重复style；不依赖core名字硬编码，可信渲染器扩展仍能合并样式。
- cover布局class移inner，root/overlay/media不进layout；缓存父树按旧CSS收集器收深层样式。BlockDimensions ratio有效时aspect-ratio+min-height:unset;height:unset，保底层原height；auto/清ratio恢复高度，height输入经coverPatch清ratio，全高按钮处理保存height100vh+ratio场景。font自定义/可用预设不叠原NP2em回退。所有CSS/数据在编辑/schema/访客同步。
- UI defaultHints覆盖typography/border/spacing与原颜色结构；新比例项（含仅比例插件入口）、双轴行、禁justify与子面板只读均接通；显示空白height不清保存值；只读绑定、扩展字段/reset/undo、真实copy styles、save/reopen/inner隔离有1集中场景。E010颜色分组不在本批重做。
- TextBlockTransfer.ImportGroup默认保8排版、gradient、metadata、gap record；CoverTransfer保layout/gap/text/ratio，overlay gradient留E007。ColumnsTransfer新原生columns/column comment+shell递归，保子身份/空栏/width/alignment/样式/metadata；导入剥3类生成外壳/垂直对齐类污染，一次聚合两public模式全字段修复。非CSS原作者JSON可存comment；HTML style/资源/标准WP style槽不允许非法投影，不用全markup禁字符串误删作者数据。
- 检查：9前端文件22唯一（container1、旧border3、shadow1、image-effects1、supports7、layout4、styles3、i18n1、旧CoverSegment1）；后端新BlockContainerAuthoringTests1+旧CoreBlockRendererHtmlTests.结构与文本类区块表格按钮分组对齐原始HTML栏宽与多列1+旧TransferTests.导出的WXR导回来一字不差再导一份WordPress文件也能转1，共3。真实API/preview/visitor/外链CSS/cache冷暖/ratio auto/reset/字体覆盖/4种公私×CSS permission全部抵达过。bool shim再复核新类过；未选和复跑不重复累计。
- editor type、root11+UI8=19TS ESLint、editor.css stylelint、21C# whitespace verify、Blocks/Api/Transfer/Theming Release零警告。旧column精确快照增加合法flow类、cover高度精确快照增加原生aspect-ratio:unset；未弱化断言。Windows Python默认newline把C# raw string夹具转CRLF导致旧general WXR误报，全部仅自有文件还原LF后实际过；以后Path.write_text必须newline='\n'，不要动用户33。资源4825/图标191未变。
- 证据container-authoring-development-checkpoint.json；机器containerAuthoringDevelopmentScope/latest、HTML45/32已更新，仍15组待统一验/30未完；原冻结8段已与上批HEAD逐值核对保持不变。正式资产/SDK包、全门禁与实际宿主/主题/窄屏尚未做，所有acceptance=false。Root旧snapshot和测试夹具修正如上；两Sol均完成，无活跃写者，无待用户问题。

## 前批索引（不重复读取成功细节）

- 183ba683共享元素颜色：46核心link/heading/button同一JSON，经AddCore保94顺序，嵌套类型避免partial静态初始化NRE；81本地后备保翻译getter，API/主题/插件定义不覆盖。13个API专有后备留E023（不等正常运行缺块）。SDK/manifest/REST/侧栏/作用域CSS/真实样式粘贴已接通，link根a+后代排三button类，button无hover，重置保未知。公有fallback用DOM仅去临时scope类，私有exact；7前端18、后台2检查过。完整细节见context-archive-text-flow-elements-2026-11-06.md。
- 9d0704c1段落四排版、b187c108插件回调隔离、6ead24fa数字控件、cd72ae2c媒体预览均已定向过，正式整轮验收留后。旧媒体/Number/plugin细节见context-archive-number-and-plugin-2026-11-06.md。

- b65a7705图片、f8453dd1阴影细节已收拢context-archive-image-shadow-2026-11-06.md，当前img/figure目标、7个影能力、21C#本批和旧19/16数字勿混累计。

## 立即下一项

- 先核git，本四容器代码/台账/接续如尚未提交先只提交自有tracked与3新文件：ColumnsTransfer.cs、container-authoring.test.tsx、BlockContainerAuthoringTests.cs及新archive；保护33/AGENTS/CLAUDE/pycache/tmp，不push。然后直接连续推进剩余E039，不等提醒。
- 下一集中组可取list-item/buttons/video/embed/site-title/site-tagline等同根目标，先对照现有native-shared-supports.json及当前CoreBlocks/前端fallback；复用本批8typo/gradient/border/defaultHints映射与安全渲染/Transfer。核具体合法控件与作用目标再开，不把原生全集当94注册，不只启flag。此为下一入口，尚未写其新代码/定契约。
- gallery/table和query/post family仍有专用样式/子树/布局目标，先核target，不盲套RootHelpers；Cover overlay E007、Columns专有E008及其它检视器仍独立队列。父子exposed controls/contentOnly/reusable、主题全局/继承样式（含ratio/字体状态fallback）仍E037/E039；不把四类共享范围当整组完成。
- frozen30行：shared-author-supports-evidence-review-039-v2.json；shared-support-repair-reconciliation/current-back/current-front-supports是旧基线，不能断言已修能力仍缺。无需重开全模块巡检。E023还13个API-only离线fallback，其它公共未知attrs/style边界继续，非正常运行缺块。
- 每批保存接续/归档；无主动压缩工具，不宣称已压缩。等待系统压缩后从此记录继续，不因此停止工作。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
