# NetPress 接续记录（2026-11-06）

## 目标、当前真相与边界

- Goal active/unlimited：连续完成仓库内计划，不等提醒、不定时、不push；npm发布暂缓。week4-editor，G:/Development/Project/NetPress。元素颜色提交183ba683，阴影提交f8453dd1；两批均已通过定向检查。不能结束整个目标。
- 全模块发现已收口，phase=concentrated-repair。权威45-editor-issue-audit.html、editor-discovery-freeze.json、32-progress.html。原45定义/12证据hash、44原核心/42候选/7交叉结论保持不变；不是潜在缺陷穷尽证明。当前94核心，27专用入口；新E017实施完列待统一验，现15组待统一验/30组未完。discoveryCloseout原14/31及31项队列是历史快照，不删除原队列；最新currentRepairProgress明确当前30项。
- 当前inProgress E005/E019/E027/E037/E039。按原依赖顺序共享E027/E037/E039→内容媒体迁移E005/E019/E013/E023/E041→检查器（E017已移待验）→外壳/输入/性能。图片边框/阴影子范围已过检查；继续E039其余共享声明，不重新全模块发现。
- 开发仅必要compile/type/lint/受影响场景；整轮代码冻结后统一全前端、Debug/Release、完整format/analyzers、正式JS/SDK包、真实宿主/CLI/访客/主题/窄屏。旧成功浏览器链、6音频格式、PG十万噪声不重跑；失败按影响复测。全部formal-assets/browser/full-product acceptance仍false。
- 两项用户例外：手机图片链接保可用宽度；删当前导航覆盖层返回原文章并保引用。不得造第三项例外。
- 先读agent.md：root负责SDK/存储/内核/主题/安全/跨系统核心且先Release编译，Terra只读gpt-6.1-terra，Sol独立叶子gpt-6.1-sol/high，fork none、精确单写者、最多返修2轮。中文注释/提交、TimeProvider、模块SDK边界、SDK公开清单、JSON DTO set、一站一集中场景。
- 保护用户dirty docs/plan/33-collaboration.html、未跟踪AGENTS.md/CLAUDE.md、client/npui/icons/wp-icons/__pycache__，不提交/不删；tmp只本轮helper不bulk stage。此前批量artifacts/cache删除自动审查拒绝已报告，不重试绕过。共享WP readonly；外部Git每命令http://127.0.0.1:10886代理，不改global。
- pnpm.cmd cwd client。rg先查真实路径，不传Windows原生目录glob；一次读40–80行，不输出sourcemap/rawDOM/整个partialComponents。MTP --filter-method必须完整namespace.class.method；零测试不算过；--help转发dotnet曾崩，直接测试exe --help。dotnet format只自有文件whitespace，完整analyzers最后统一，日志重定向避免巨大CRLF输出。

## 当前图片效果检查点（已提交，定向检查通过）

- 本子范围产品代码已提交（实际HEAD见git log）；新增SDK BorderControls默认[]（2公开符号），manifest __experimentalBorder四bool、REST投影、前后端canonical元数据。image/featured均color/width/radius+shadow；旧显式border记录兼容。影能力现在7个实际核心（旧5+2），BlockShadowTests严格库存已更新，不再把图片列负例。
- SDK BlockBorder.IsLineStyle与TSsafeBorderRecord加none，原生components.js:33771-33792普通width不写solid，0写none/转出恢复；BorderPanel细分flags，图片默认边框/圆角可见、style不开放，插件color/width/radius-only可用；readonly绑定/重置保扩展。源码source/parse严格保已知effects、尺寸链接图注、CSSOM等价不改作者值，未知/危险CSS/classes拒绝。
- 内部Blocks.Core.ImageEffects.Build集中计算img效果，BlockWrapper对image/featured只放has-custom-border不把效果包在figure；ImageBlock与QueryBlocks featured真实img、前端ImageView/GalleryImageView、schema toDOM/parse均接同目标。gallery factories传definition，宿主override能力不被本地core覆盖。新TShelper schema/image-effects.ts含安全readImageEffects。
- 原生common.css确实有has-border-color/inline width/color的默认border-style:solid与img border-box，已接BlockBaseCss+editor.css的图片目标。不能把components29570可视化fallback错当写入作者值；源artifacts/editor-next-query-source/wp-block-common.css/wp-image-style.css已留。
- Transfer TextBlockTransfer.ImportBorders/ExportBorders改internal共用；ImageTransfer公有style.border/borderColor/shadow与img CSS/classes、figure margin分离，沿Contextual保className/metadata/未知作者字段，MappedAttributes隔离媒体身份映射/源数据。只对实际image非空入口复制公共作者字段，CoverTransfer共享helper传null不能复盖已转换的minHeight/去除的layout。通用WXR回归曾100vh→null，已修此边界并复跑过。
- 新FeaturedImageTransfer将size↔sizeSlug，保isLink/作者样式metadata，HtmlBlockConverter+WxrExporter接native动态自闭合。此前任务假设“既有Contextual已接”不成立，新站公共迁移强断言抓到节点被丢后实际修复；不保存特色图渲染快照。
- 验证6前端文件17唯一：新image-effects1、shadow1、BlockPanel旧border定向3、supports7、styles3、blocks旧装饰/源码2（其它未选不计）。后台4实际场景：新BlockImageEffectsTests1、旧BlockShadow1、CoreBlockRendererHtmlTests.媒体类区块图集视频嵌入与图片1、TransferTests.导出的WXR导回来一字不差再导一份WordPress文件也能转1。新站四种公私×CSS模式均抵达：私有exactJSON，公开图效果/基础字段/图注链接/作者className外距metadata、featured size/isLink/className均过。
- editor type、root9+leaf3=12TS ESLint、editor.css+border.css两CSS Stylelint、19C# whitespace verify、Blocks/Api/Transfer/Theming Release零警告过。Windows pnpm -t含管道的正则筛选在cmd前就失败，改两个单独 -t 实际各1过；stylelint在editor package，通过filter调用。失败/未选不计，资源4825/图标191未改；正式资产/SDK包、浏览器/窄屏/全门禁未做。
- HTML45/32、机器imageEffectsDevelopmentScope/latest与artifact image-effects-development-checkpoint.json已更新；仍15待统一验/30未完，E039/E026/E023只推进子范围不全关。原冻结issues等八段已逐值核与上批HEAD一致。两个Sol叶子已完成，site返修2后过，无活跃写者，root接手所有文件。

## 前批共享阴影（E017及E039子范围）

- SDK BlockShadow.Css/Stored/Defaults，supports.Shadow默认false、manifest true|object、REST显式映射、IThemePalette.Shadows向后兼容默认5预设；7公开符号同步。五种native shadow实值wp-core-theme.json，中文名来自只读zh_CN.mo的Shadow name上下文，面板文案原生JSON；9键已编译4825，WP图标191未变。
- canonical authoring-supports.json只5个实际核心开shadow：button/column/columns/cover/group，元素颜色46条不变。最初误把原生accordion4当94注册交集，严格测试抓到后已删除死元数据；accordion属E005未实现，不是E045。image/featured暂不开，必须后续实现img承载。
- ThemePalette settings.shadow.presets按slug覆盖并接受shadow/value别名；defaultPresets=false仅隐藏默认选项，TokenCss forStyles仍保5变量供旧正文。ReadShadows只在settings.shadow对象存在时处理；CoreTheme已默认开启，独立无shadow的TokenCss输入行为保持。API翻译theme默认名，主题自定义同slug名称优先保留。
- 画布shadow隐含attrs和wrapper安全CSS；store.setPalette只写本画布--np-shadow-*，换主题清旧变量；样式复制走storedShadow并守bindings。helper显式拒分号防多声明，拒资源；精确预设才转WP存储值，带fallback自定义var保原。作者未知/非法值保存但不投影。
- BorderPanel按能力/有效预设显示Shadow或Border & Shadow，shadow默认隐藏（值存在则显示）。ShadowControl原生40px入口/26px预设/4列/弹层清除，Unset=none与Clear=null分开、同项取消、RTL键盘/ownerDocument焦点、绑定/只读变化收层；Reset保扩展字段、可编辑border不被绑定shadow阻断。旧literal等于preset实值可选中且打开不改正文。
- TextBlockTransfer公有style.shadow及WP变量，group whitelist漏shadow已修；私有JSON exact。新1站Fact覆盖默认/主题覆盖/隐藏、真实API/saveGET/preview/visitor、安全值及公私×AllowCustomCss四组合。fixture误读StylesCss已改为TokensCss/访客；StylesCss端点仍实际200。所有产品断言抵达通过。
- 本批6前端文件16唯一：supports7、styles3、既有元素1、i18n1、新shadow1、既有BlockPanel边框定向3（45未选不计）；后台新BlockShadowTests1+旧ThemeStyleTests.分层合并令牌编译与全局样式表三级规则1。editor type、12TS ESLint、新CSS Stylelint、16C# whitespace verify，Blocks/Theming/Api/Transfer Release零警告通过。没有全门禁/正式资产/实际新宿主验收。
- checkpoint artifacts/editor-next-query-source/shadow-development-checkpoint.json，机器shadowDevelopmentScope/latest/currentRepairProgress、HTML45/32已更新。原冻结issues/ledger/inventory/evidenceIndices/servedProductFreeze/approvedExceptions/reconciliation/closeout与183ba683逐值相同。E017是待统一验，不是最终关闭。
- 两施工均完成无活跃写者：shadow_authoring_ui完成，shadow_site_scenario返修2轮后过；root后续修改接手。不存在待用户确认事项。

## 前批索引（不重复读取成功细节）

- 183ba683共享元素颜色：46核心link/heading/button同一JSON，经AddCore保94顺序，嵌套类型避免partial静态初始化NRE；81本地后备保翻译getter，API/主题/插件定义不覆盖。13个API专有后备留E023（不等正常运行缺块）。SDK/manifest/REST/侧栏/作用域CSS/真实样式粘贴已接通，link根a+后代排三button类，button无hover，重置保未知。公有fallback用DOM仅去临时scope类，私有exact；7前端18、后台2检查过。完整细节见context-archive-text-flow-elements-2026-11-06.md。
- 9d0704c1段落四排版、b187c108插件回调隔离、6ead24fa数字控件、cd72ae2c媒体预览均已定向过，正式整轮验收留后。旧媒体/Number/plugin细节见context-archive-number-and-plugin-2026-11-06.md。

## 立即下一项

- 图片效果批次代码、台账、接续已提交；直接继续剩余E039。保护33/AGENTS/CLAUDE/pycache/tmp，不push。无主动压缩工具，不宣称压缩。
- 继续E039其余30行声明，可先同根渲染目标的group/columns/column/cover：原生8排版/渐变/间距/边框已具大部分共享运行时，不盲目开新4文本流或任意原生flag。先读native-shared-supports.json四条与当前94 source snapshot，确认实际wrapper/inner目标，再统一metadata映射/REST/安全渲染/Transfer。这只是下一实施入口，尚未设计完或写代码。
- 注意Group ImportGroup旧白名单默认不保8排版（仅lineHeight），Export也会过它；若开放新排版，必须同批修公私WXR而不是只开UI。cover aspect/layout、新媒体gallery/table专用CSS目标、E026特色图剩余专用设置，以及父子contentOnly/reusable/主题全局effects仍E037/E039/E026。不要把图片子范围当整组完成。
- 冻结30行证据shared-author-supports-evidence-review-039-v2.json；shared-support-repair-reconciliation.json和current-back/front-supports.json是本轮最初的基线快照（比现在少已修元素/阴影/图片能力），不能拿旧快照断言现状仍缺。无需重新全模块采集。E023还有13个API-only离线fallback，不等正常运行缺块。
- 下一轮先读最新Git与此记录，历史排版/元素细节只按需archive，保持用户“发现冻结→集中修复→最后统一验收”，每批自动接续。

## 私有参考环境与按需历史

- 环境manifest artifacts/admin-wp-remaining/editor-full-audit/native-controls-ui-20261106-01/environment.json；URL http://127.0.0.1:49235。前缀np-editor-audit-bdc765fb3f414af99189b5cd03b18bd2；web 7ec410ca20c1ce6e93becd62f5414357423e68be0bdd483c8fc109b8ba2b3364；DB b289b1d9ba9a7df84c54db1a0b340f45f3a0f2cbb6f28e91a7e1e7a463e248a0；network868c72478330aa6f98b3ab18eef36f30aa980184bb07b704f237d83b7fa91be4。代码/config/MU只读；DB/uploads tmpfs、Cron禁，勿重建/重跑setup。
- CUA唯一UI通道，IAB browser2/tab1/admin9。续用先rewriteDocumentation；stale时js_reset后FIRST仅getTab('1',{browser:'2'})并读doc。Windows Firefox URL策略已拒，勿换路绕过。当前本轮只读源，没有新增浏览器验收。
- 原生blob曾about:blank，只私有站把原生生成HTML逐字节同源HTTP交付，控件JS/CSS未改，不证明默认blob成功。刷新后设施做法在archive，当前tab保存并handoff；后续turn需再次markHandoff。草稿9综合样本含新增TagCloud（上轮Shift45→51），投稿者user2自己的17、附件15音频封面均保留。临时口令在native-controls-ui-setup.ps1及html-permission-fixture.json，不输出。共享WP只读；精确owned资源用后再核ID/名称/只读/网络后清理。
- 早期原生HTML/四块/条件控件/音频/MIME/WXR缺口的完整证据索引见archive及机器冻结清单；均适用于当前范围时复用，不重演成功链。更早archives只按具体问题读取。
