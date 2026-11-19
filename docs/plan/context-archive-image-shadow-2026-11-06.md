# 图片与阴影历史检查点

产品提交b65a7705（图片）、f8453dd1（阴影）；这里的阶段计数和下一步为历史，当前以context-handoff.md/Git为准。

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
