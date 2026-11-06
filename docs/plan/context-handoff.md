# NetPress 接续记录 · 2026-11-07 统一验收第一组返修

## 当前入口

- 分支 `week4-editor`；首验冻结产品 `76ced1f0`，其后台账提交 `14ad70b7`。本批产品/测试/资源/计划有大量已核实修改，提交标题拟为 `fix(editor): 归并验收失败并修复翻译与默认布局`，实际HEAD看git。保护用户dirty `docs/plan/33-collaboration.html`，untracked AGENTS.md/CLAUDE.md/tmp/及icons __pycache__不碰。
- **首轮宿主已终止**：session69160 exit2，53项43过10败0跳过，B5排版三个子流程默认聚合通过。不要重启原53全套。下批只修/验10失败与真实受影响范围；列表 `artifacts/editor-unified-acceptance-20261107/host-failure-analysis.json`。
- 第一组返修：原17前端、26.NET失败已按受影响范围核销，整体Release零警告。首个format include漏原12 IMPORTS；全verify明确仅此12，随后以精确相对路径修正并12文件verify退出0（repair-import-order-verified.log）。最终宿主返修后仍需完整verify，不冒称已在修后重跑全范围。所有.NET句柄均已终止。
- 目前没有在跑测试。旧1015/59204/4858/51433/4251等均已终止，不重启。施工三Sol均完成；旧query_wxr_import_scene pending_init不干预（占一代理槽）。
- 权威机器节点 `repairCheckpoint.unifiedAcceptance20261107`，phase=grouped-repair，overall acceptance仍false。冻结45组/44已实施待统一验收/E-002未闭合不变，原issues/inventory/ledger不可改。

## 用户范围

连续完成全部仓库内总计划、自动下一批，不定时、不push；外部npm发布暂缓。整模块发现入账→冻结→整批修复→集中测试→归并失败再修，禁止逐按钮重开WP和反复跑已绿全套。无新Fact/it或测试文件；只扩现有综合场景。原45含功能/UI/交互/迁移差异，非45崩溃。批间维护此摘要，无主动压缩工具不宣称手动压缩。

原生仅两批准例外：手机图片URL保可用宽度；删当前导航覆盖层返回原文章保引用。E-002异步优先级仍未答：原生p95 190.7ms/本站214.5ms；20%动画82.5ms但漂移277.2px被拒。无答复不放宽100ms或改动画。原性能Chromium153，本轮Chrome156，不能冒称同环境复测。

## 本批实际修改

- Root提取器仅从实际共享的core-icons.json(label)和social-icons.json(titleKey)收集141标签，并将真实JSON出处纳入浏览器回退。C#/TS拒绝拼接参数的部分前缀，不再错误生成CommentsBlock.。现有PotExtractorTests扩相同7项，没新Fact。
- Sol按41文件契约改40处来源文件：有限C#键选择用真实I18n.Mark或静态TranslatePlural；TS条件各分支__、定义/配置用惰性函数，保持语言切换。Words/Characters已修复为两分支实际字面量TranslatePlural，不要再退回动态key+Mark丢复数形。
- 289未知键的现用项均恢复来源；确认弃用10键才删除，补Common.Untitled/QueryPanel.Order/OrderBy三个实际UI键。正式CLI提取/编译5102，生成SDK/UI/TS；5参考文档重新生成，65钩子0无说明。POT大diff是正式全量规范化，不手工缩回旧增量表。
- DateWidgets中文月单位取CultureInfo缩写月名并插入原生间隔，四个zh区域实测11月格式；其他语言保持原月名。内部播放器资源边界异常改英文技术诊断，无忽略门禁。
- 前端7测试/5快照及单文件CSS override；scope最近使用、真实PM drop、most-used默认偏好、候选身份、祖先contentOnly、105定义唯一名与完整schema/toDOM、28明确样本等保持实质检查。原生player CSS/JS字节未改。Root评论表单旧“标题无背景”断言按固定WP源码的共享颜色面板校正（block-editor.js:76355左右supportsBackground=name!==caption），不是新增功能。
- 后端12元数据场景按冻结219项完整能力清单核对，不只硬改数量。废弃post-author不插入、shortcode不支持class、footnotes支持class但不插入等精确例外已核。7主题快照：6仅批准阴影token/stylesheet hash，single另是原生评论表单（正文先、显式label/required/邮箱提示/记住评论者），review JSON留存。
- CoreBlockRendererHtmlTests旧长Fact拆为9个独立收集段，失败一段仍收集其他段，最后合并断言；无新测试数。资源去重两段使用真实HTTP RequestServices，避免管线另开scope而错误查外层空队列。
- **文件缺下载文字不是产品bug**：原生file/block.json无默认richtext，save直接RichText.Content，缺失应为空，选择文件时才补本地化标签。已按原生校正测试。不要改FileBlock/默认属性或JSON codec来造默认，现有canvas-content测试要求缺属性原样往返。
- 媒体混合上传旧txt已受支持，失败夹具改未登记扩展notes.np-unrecognized，仍验证部分成功/失败原因/数量。
- **实际产品修复**：BlockLayout.EffectiveLayout与画布一致，先取属性默认；buttons无布局/null/空对象/仅方向均默认flex，不回写作者数据。原布局站点场景加4种真实API检查，通过；HTML场景同时锁flex类与完整子HTML。

## 检查证据（本批目录 artifacts/editor-unified-acceptance-20261107）

- 首验：frontend155文件958(941/17)，NPUI32/245全过；Debug与Release各815(732/26/57)，同26失败，SQLite/PG集成11实际过(含PG5)，正常在线restore带audit通过，40 nupkg与模板消费者通过。57跳过含53宿主，不算宿主过。
- 返修前端原8文件103项分别通过（7文件102 + comments-form1），语言/序列化3文件33过；typecheck/自有lint/CSS过。`repair-frontend-*.log`、`repair-frontend-heading-and-labels.log`、`repair-label-locales-regression.log`。
- 核心提取7过 `repair-core-localization-tests.log`，架构语言2过 `repair-architecture-localization.log`，CLI生成3过 `repair-post-format-generated-checks.log`，管理员媒体1过 `repair-admin-media-upload.log`。
- Content17类28项首轮26/2 (`repair-content-failure-cohort-verified.log`)，尾部7项5/2暴露footnotes错误预期/旧按钮根HTML (`repair-content-tail-collected.log`)，修后两类6项全过 `repair-content-tail-final.log`；其余26成功证据保留，原28范围均核销。四种新buttons布局在tail7的BlockLayout场景已过。
- `repair-content-failure-cohort.log`曾错误只取命名空间(0..2)而0测试exit8，未算通过；已取0..3完整类名17类并实际28测试，别重犯。
- 首次整build因Root删仍使用的IStringLocalizer using失败，已补回；最终全解Release `repair-final-release-build.log`0警告0错误。后续原12 import只排序，最终复验待做。
- 格式fix `repair-format.log`0但漏12；全verify `repair-format-verified.log`2明确仍12；精确名单 `format-import-files.txt`、修正 `repair-import-order.log`，句柄10466已退出0；12文件复验34441已退出0，证据repair-import-order-verified.log。
- 最新正式产物生成 `repair-post-format-{extract,compile,reference}.log`，CLI3检查已再次过。若最终import排序行数改动导致POT refs漂移，再正式extract/compile即可，不改生成表。
- 资源更新后的SDK tarball真实消费者 `repair-sdk-smoke.log`通过，证据 `artifacts/editor-sdk-release/smoke-5af54095a036474a9b8162556cc884d9/`；安装/ESM/类型/Vite共享模块边界全过，未发布。
- 已检查修改测试Fact/Theory/it数量不变，无新test文件。`git diff --check`唯一原生single HTML快照空白行是原始渲染输出，保其字节；不要为消这条去改产品或只strip金样造成Verify不一致。源码其余无空白错误。

## 下一组10宿主失败（尚未改E2E源码或产品回焦）

1. EditorSpike旧 .npe-doc子.npe-handle，当前把手是工具栏.npe-wbt__drag。
2. Rename保存后菜单回焦、Visibility取消回焦。Modal cleanup当前直接opener.focus；尚未确认原因，不猜改预期。Canvas焦点update已有modal guard，不重复加。真实调试可一次收两例focus轨迹后合并修；当前没有临时调试代码。
3. slash候选实际2旧期待1，需按身份；Styles固定menu group nth1被新增批注组改变。
4. HTML编辑表格说明是figure/figcaption，旧table caption断言。
5. Landing表格工具栏定位、合并表格末格Tab追加行、PluginBlocks已插入但切换器没找到，选区/焦点需核。
6. Mobile 782px旧期待footer，实际compact/面包屑/模式等条件；对照固定原生断点。

全清单和坐标在host-failure-analysis.json。修完只跑10失败+语言/布局真实受影响流程，先构建最新前端运行资产（当前仍首验旧editor bundle，SDK/i18n dist被smoke更新）。不重跑53绿流程。Debug/Release最终受影响门禁、正式pack/模板与总计划核销继续；不凭定向通过标全项目complete。

## 执行与外部边界

先读agent.md。Root亲自核心/SDK/存储/查询/认证/主题/迁移；独立只读Terra、独立叶子Sol high，fork none且显式模型。无并发.NET build/test共享产物。pnpm cwd client/filter @netpress/editor；MTP同类多filter OR，不混filter-class/method；先rg --files找真实路径，禁止再把PowerShell通配符传rg路径或猜错文件名。

外部Git先逐命令proxy http://127.0.0.1:10886，不改global/remote；该端口首验未监听，NuGet子进程清代理直连正常audit restore成功。跨主机密钥恢复、生产长期读写压测、外部安全/公测、真机输入属于外部条件。仓库内总计划还要核doc30缓存工人/跨库写重渲染、doc42生态及doc44候选流程，复用可靠证据。

系统Temp模板消费者清理先前被自动审批拒绝blocked by policy，已向用户报告；目录C:/Users/DING/AppData/Local/Temp/netpress-template-981ee67f212c41ceb04e5f88376cba53保留，不绕过重试。
