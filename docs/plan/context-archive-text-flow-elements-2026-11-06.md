# 段落排版与元素颜色历史检查点

已提交：9d0704c1、183ba683。这里的阶段计数和下一步表述是历史，当前状态见context-handoff.md。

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

## 当前共享元素颜色检查点（E039子范围）

- 46核心声明统一src/NetPress.Blocks/Core/authoring-supports.json，经AddCore保94注册/顺序；嵌套SharedAuthoringData避免partial静态Default初始化顺序NRE。前端81后备经sharedAuthoring保getter，绝不覆盖API/主题/插件。13个API专有后备缺项留E023，非正常运行缺块。
- SDK ElementColors默认[]、manifest Color Link/Heading/Button、API显式映射，2个新公开符号同步；隐含能力无elements attr插件可编辑/渲染/复制样式。link Default/Hover文字，heading+h1..h6与button基础文字/背景/渐变；无button hover。普通链接排除三button类并含根a。旧quote/form attr兼容。
- 面板按声明targets；重置只清已建模颜色/hover，未知属性/目标保留；只读绑定及权限变化关闭旧弹层，reset一次历史。canvas/styles.ts显式attr OR flag修复真实样式粘贴，不只测整块剪贴板。
- 公有WXR fallback用AngleSharp仅移除BlockCss.IsScopeClass的临时类，作者类/正文保留，私有JSON原样；未知插件公开完整语义仍E023。新整站场景已覆盖manifest/API/saveGET/preview/访客、四种公私×安全模式导入、缓存冷暖和深层样式去重。原旧引用元素场景更新选择器通过。
- 7前端文件18唯一检查、后台2实际场景通过；editor type、12TS lint、既有ElementsPanel.css stylelint、18C# whitespace verify通过，Blocks/Api/Transfer Release零警告。1新键Elements.Button编译4816，图标191不改。i18n旧测试用数组0误认paragraph，改语义查找并保持同对象getter切换断言。两次零测试筛选不计，--filter-method必须完整namespace.class.method；转发--help触发dotnet CLI错误，直接exe --help查明格式。
- 证据elements-development-checkpoint.json、机器elementsDevelopmentScope/latestDevelopmentScope；HTML45/32已更新仍14/31。原45定义、冻结hash和全部acceptance=false保留。正式资产/SDK包和全门禁/实际宿主/窄屏未做，不外推像素一致。
- 当前只有root写者；elements_authoring_ui和shared_elements_site_scenario已完成（各返修1/2）；下一地图shadow_contract_inventory Terra只读进行中。不要重新全模块发现。
