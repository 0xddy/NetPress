# 批次接续记录

更新时间：2026-11-04。先读根目录 agent.md；实际分支和进度以 Git 为准。

## 持续约束

- 自动按批推进所有仓库内剩余计划，goal 保持 active，不建定时任务、不等待用户提醒。先集中发现一组有证据的问题，统一实施，冻结后完整门禁；返修只复跑失败和受影响检查。
- 每批收尾更新本摘要再继续。当前没有主动压缩工具，不宣称手动压缩；系统压缩后照摘要接续。
- 对照真实 WordPress 页面、交互、内部按钮。外部 npm 发布暂缓；真机/生产条件单列。
- 用户明确选择：手机图片链接展开面板保留可用宽度，其余样式和交互对齐。本站 390px 下 popup374 / URL280；不复制原生118/24异常，不再询问。
- 分支 week4-editor。用户修改 docs/plan/33-collaboration.html、未跟踪 AGENTS.md、CLAUDE.md 不得暂存或覆盖。
- artifacts 清理已授权，但先前路径核对后的删除被自动审批拒绝；已告知，不重试绕过。
- 核心由主会话实施；只读 Terra、叶子 Sol high，显式 model、fork none，按 agent.md。外部 Git 逐命令代理 http://127.0.0.1:10886，不推送/发布。
- 浏览器和宿主验收期间不构建 served 资产；截图必须 caret:'initial'，默认隐藏光标会改 contenteditable 并触发 PM 重解析。

## 最近完成：工具栏细部几何、滚动与真实输入态

前一提交 2eaa784。本批提交标题“对齐区块工具栏细部几何与真实输入状态”，具体 hash 用 git log 核对。30/32/43 已更新，32锚点 toolbar-detail。

- Canvas 去 desktop button 输入例外；折叠 selectionSet 保持 typing，无 Shift 的方向键/Enter/Backspace 进入；Escape/Tab 或扩选退出。首次鼠标移动记录坐标，第二次不同坐标退出。手机/顶部固定仍显示。
- BlockTools 去滚动贴顶钳制，始终相对选中区块 top-56；保留 scroll/ResizeObserver 以跟随 sticky 区块。
- desktop 水平 movers24×48，顶部固定24×32，手机36×48；图片双色/说明自绘 SVG 按钮 has-icon/showTooltip，宽36；替换独立组，手机全高浅灰线、浮动深色线、顶部24px短线。
- 三个既有前端场景扩展；五个既有E2E文件调整旧输入恢复假设（Rename/Lock/Visibility/Interaction/Blocks），使用两次实际鼠标移动或Escape，业务断言保留。没有新增碎测试文件。

证据全部位于 artifacts/admin-wp-remaining/：

- toolbar-detail-reference/proof.json：complete=true，12组64状态，含真正 editable 输入断言、DOM选区、computed styles及滚动。
- toolbar-typing-reference/proof.json：paragraph前11状态有效；末尾标题中心点击被浮动栏遮挡，不影响已收证据。toolbar-typing-refined-reference/proof.json：button13状态完整。typing-source.txt 摘录原生 useTypingObserver。
- **旧 oracle 纠正**：mobile-toolbar-interaction-reference 对 button 外层 locator.press 会重聚焦不可编辑包装，导致“桌面按钮输入仍显示”的误判，本批已删除例外。不要复用旧按钮键盘结论。typing-button-reference 从文字开头ArrowLeft真实离开button，非普遍规则；refined先End再Arrow补证。
- toolbar-detail-live/freeze-001-work：complete=true，3条内容，390/782/1440×双偏好，23阶段200状态258检查，零页面错误；保存重开完整PM/fields与CLI三条对账通过。手机宽度、最右菜单横滚、两次mousemove、按钮跨断点草稿保持皆通过。截图已目检。
- 权威资产 artifacts/toolbar-detail-freeze.json：JS/CSS/Host/CLI hash；frozen-after全部unchanged，测试项目修复构建后四项再校验未变。sample包 bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg，SHA 3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE。

门禁与终止状态：

- 前端119文件900/900；workspace类型/sample-blocks/ESLint/Stylelint/build通过。Release全方案0警告0错误；POT已同步。dotnet format全方案及最后五个C#文件验证退出0，有既有工作区加载警告。
- Debug/Release全套各719通过、57环境门控跳过、零失败。日志 toolbar-detail-debug-tests.log / release-tests.log。
- 完整Chromium初跑47/53，6项旧测试输入恢复假设失败；更新后6/6定向通过（toolbar-detail-e2e-repair.log），只重建测试项目且0警告。不可写初跑53全绿，也无需再跑已通过的47项。
- 所有本批测试/宿主句柄已终止：41423、99875、43578、53695、17694、61020。无本批活动宿主。Docker仅共享WP/MariaDB两容器。

## 当前下一批：图片非 px 尺寸跨管线

正在由 Sol 子代理 /root/image_units_probe 准备 **只写忽略目录** artifacts/admin-wp-remaining/image-units-interaction-reference/ 原生补证脚本，未启动fixture。等其完成，root检查并运行；不要复用旧证据目录。任务：%/em/calc/var宽度修改另一轴、撤销、改宽度、逐项/全部重置、50%真实拖拽，UI保存/REST/reload；未知行为记录而非假定。用户要求集中证据后统一修复。

既有证据 image-batch-units-reference/batch-proof.json：18值保存/重开已验证，不重复矩阵。%/em/rem/vw/vh/vmin/vmax/ch/ex、calc/min/clamp/var、零、空白大小写均保留；负值原生也保存但浏览器忽略，不据此放开不安全CSS。原生数字控件50%显示50、20em显示20，函数值为空；这一显示不应直接当bug，重点补证编辑另一轴和真实写入后如何处理。

静态核对：

- client/editor/src/schema/dimensions.ts imageDimension 仅非负数字/px/auto；imageDimensionStyle和readImageDimensions控制画布/粘贴。canvas/image-dimensions.ts setImageDimensions同样过滤。
- inspector/ImageDimensionsControls.tsx pixel()非px当null，dimensionPatch编辑另一轴可能覆盖原width；parseFloat只用于数字控件显示，真实输入生成px。须按新原生证据决定保留行为。
- canvas/image-html.ts dimensionSource只给旧整数写HTML数字属性，字符串写样式，不存在无条件parseFloat写HTML；schema/schema.ts图片只写style。
- canvas/views/image-resize.ts从实际DOMrect计算，拖拽提交px/auto，非直接parseFloat。
- src/NetPress.Blocks/Core/ImageDimensions.cs Length仅px/auto，Pixels截最后两字符解析整数；扩展后必须先确认单位px。CoreBlocks.cs width/height pattern共享LengthPattern；ImageBlock.cs有媒体自然尺寸fallback。
- src/NetPress.Transfer/Html/ImageTransfer.cs独立过滤；Import整数px转数值也截最后两字符，扩展时必须限定px。HtmlBlockConverter.cs:845先读取HTML整数，850调用Import；WxrExporter调用ImageTransfer。
- SDK BlockCss.Declarations允许calc/min/max/clamp/var，但仅安全字符/函数白名单和括号平衡，**不是语义长度解析器**。尚未决定跨模块共享契约，不能草率放宽regex或parseFloat投影。核心由root先实现并编译后再派叶子测试。
- 可扩展综合测试：tests/NetPress.Content.Tests/{TransferTests,BlockRenderersTests}.cs、client/editor/src/canvas/image-bindings.test.tsx、相关现有图片面板综合测试；不要新建大量碎测试。

## 其他已知入口与经验

- SQLite/DockerPG页面目录overfetch对照已在05ab2f5闭环，不重复标未做。
- hook191.79ns/50ns目标、inserter p95约214ms/100ms目标仍待；引用列表Enter偶发全E2E失败此前隔离通过根因未确认。本批完整53未出现该项失败，不能据此宣称根因修复。
- mobile-toolbar-live/final-003-work前批240状态260检查，细节看32。触屏scroll用真实CDP touchStart/8moves/touchEnd；synthesizeScrollGesture在静态DOM也无效。不要重开“JS重置scroll”误诊。
- 横向滚动从已知scrollLeft0直接正向；先反向触边再正向可能锁外层滚动链。手机46高裁48按钮各1px，仅工具栏菜单tap可视比例0.95，其余仍1。
