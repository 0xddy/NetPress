# 批次接续记录

更新时间：2026-11-04。本文件保留最近状态；实际提交与工作区以 Git 为准。开始工作先读根目录 `agent.md`。

## 持续约束

- 自动按批推进全部仓库内剩余计划，goal保持active。先集中发现一组问题，再统一实施，冻结后完整门禁；返修只复跑失败及受影响检查，纯截图单独补采。
- 每批完成后整理摘要并压缩，再继续。当前没有主动压缩工具，不能宣称已压缩；系统压缩后从这里接续，不等待用户提醒，不建定时任务。
- 对照真实 WordPress UI、交互和内部子按钮。外部npm发布暂缓，真机和生产条件单列。
- 用户最新明确选择：手机图片链接设置保留可用宽度，其余样式交互对齐；不复制原生展开118px、URL输入24px的异常，不必再次询问。
- 分支 `week4-editor`。用户修改 `docs/plan/33-collaboration.html`、未跟踪 `AGENTS.md` 和 `CLAUDE.md` 不得暂存或覆盖。
- 用户授权删除无用artifacts，但此前经过路径核对的删除仍被自动审批策略拒绝；未删除，不重试绕过。
- 核心由主会话实施；独立只读Terra、叶子施工Sol high，显式model、fork none。Git外部每命令代理 `http://127.0.0.1:10886`。不推送或发布。

## 最近完成批次：手机工具栏停靠、输入与跨断点草稿

前一提交 `a28ad28` 已完成图片链接状态。本批提交标题为“对齐手机区块工具栏停靠与输入交互”，实际hash用git log核对。30/32/43已更新，详情见32的 `#mobile-block-toolbar`。

- Canvas断点改为<=781，手机工具栏移到画布前；Header手机不建桌面dock，布局effect等Header提交后查询新dock。保留同一个portal host，跨断点不重建按钮链接草稿。
- BlockTools内部mobile/fixed分离：手机栏46高、普通按钮48、移动箭头并排、停靠不渲染拖动项；桌面header64高、普通按钮32。手机内部toolbar用relative和横向auto滚动。手机与顶部固定、按钮文字输入保持栏；标题焦点隐藏；desktop fixed通过titleFocused区分正文外命令入口与标题，保留从命令面板切换后的显示。
- 用户授权的图片弹层例外实测：390视口popup374、URL280，展开设置完整在视口内；菜单其他样式和此前交互保持。

证据均在 `artifacts/admin-wp-remaining/`：

- `mobile-toolbar-reference/proof.json`有效56条（末尾偏好定位失败，不影响已取样）；`mobile-toolbar-fixed-reference/proof.json`补齐28条；`mobile-toolbar-interaction-reference/proof.json`60条。原生共84布局+60输入焦点。`image-popup-touch-reference/style-proof.json`22条，Pixel7触屏也复现118/24异常。参考fixture均清理，Docker只剩原有WP和MariaDB两容器。
- NP `mobile-toolbar-live/baseline-002-work`160条及CLI通过。baseline-001只因meta按钮中心命中resize handle失败；后续真实点击标签x24/y18，非force。
- 最终 **`mobile-toolbar-live/final-003-work/` complete=true**：3内容、7宽度×2偏好，47阶段、240状态、260项检查全部通过，页面错误0。滚动、抽屉、输入、标题焦点，image390展开设置，最右选项真实横向滚动/点击/关闭/滚回，button两偏好1440→390→781→782→1440保持同一输入节点、草稿/高级选项/焦点并可继续输入；取消不改PM。重载与CLI三条完整正文/来源字段对账通过。frozen-after全部unchanged。
- 主会话已目检最终782固定顶部栏、390最右选项菜单、390按钮高级草稿；之前也看过图片展开设置与手机栏截图。
- **权威资产 `artifacts/mobile-toolbar-scroll-freeze.json`**。之前 `mobile-toolbar-freeze.json`、`mobile-toolbar-final-freeze.json`是历史版本。sample包仍 `bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg`，SHA256 `3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE`。

门禁：

- 前端全量119文件900项通过；最后Canvas焦点返修后相关两文件26项和typecheck通过。workspace类型、sample-blocks、ESLint、Stylelint、指定产品文件Prettier通过。Release全方案零警告。
- Debug/Release初跑各718通过、1项POT源码行号失败、57项环境门控跳过；同步POT后两配置I18n各2/2通过。不能把初跑失败隐去；无需再跑整套。最后日志 `mobile-toolbar-final-i18n-*-tests.log`。
- 全Chromium53初跑51通过2失败。EditorViewMode命令入口修复，旧48高度断言改64并加普通32，定向1/1通过（`mobile-toolbar-final-viewmode-e2e.log`）。EditorMobile改内部scroll容器和实际触点序列，定向1/1通过15秒（`mobile-toolbar-touch-mobile-e2e.log`），最后test项目build零警告。最后CSSrelative补充只影响手机，未宣称最终hash又重跑全套53。
- dotnet format全方案及最后两C#测试文件验证通过，既有工作区加载warning退出0。`mobile-toolbar-touch-format.log`为最后版本。git diff --check通过。
- 本批宿主、浏览器、测试已结束，无活动代理写入；final-003生命周期与CLI终止成功。Docker仅两共享容器。

诊断经验，勿重复跑：

- 连续在边界先反向再正向wheel，会把Chromium同一手势锁到外层scroll chain；从已知scrollLeft0直接向右wheel则正常。临时脚本原先的反向预处理已移除。
- `Input.synthesizeScrollGesture` touch方式在同一静态DOM也不滚动；实际 `Input.dispatchTouchEvent` touchStart/8步touchMove/touchEnd可滚54px。因此不是JS重置或产品无法滚动。临时隔离证据 `artifacts/mobile-toolbar-scroll-isolate.cjs`，不要再追运行时scroll-reset。
- 原生手机栏46、按钮48，上下各裁1px；触屏E2E只对这两个工具栏菜单tap使用0.95可见比例，其余仍完整可见。真实tap不force，不改scrollLeft。
- 截图必须 `caret:'initial'`，默认隐藏光标会改contenteditable样式触发PM重解析。浏览器验收期间不得构建/改变served资产。

## 下一批入口

先集中处理工具栏剩余几何与键盘细节，使用上述84+60原生和最终240本站样本筛选一组差异；不重复已通过的矩阵。

- 原生desktop横排按钮mover在782固定模式为24×32；本站横排旧规则宽36/2=18，高48，尚未修。某些专用按钮未用has-icon（双色、说明）仍38，而原生常规36；替换前内部分隔线当前24高，原生浮动/手机全高，需要统一核对组结构及padding。
- 原生desktop floating滚动后的定位/显隐与本站sticky-clamp需要确认。入口 `toolbar/BlockTools.tsx` measure与`wp-block-tools.css`。
- native `mobile-toolbar-interaction-reference` 的button ArrowLeft之后selected=null/toolbar=null；本站方向键清typing恢复工具栏。必须先确认真实选区与参考脚本，不可直接照null隐藏；paragraph浮动typing后ArrowLeft原生也保持隐藏。此行为没有被本批断言为已对齐。
- `mobile-toolbar-live/{run.ps1,client.cjs,README.md}`可复用新WorkName；run要求Frozen及JS/CSS/Host/CLI四hash，复制driver并验证源/副本/lifecyclehash。最终脚本无诊断事件注入，evaluate仅读DOM/PM。

再处理非px图片尺寸跨管线：原生 `image-batch-units-reference/batch-proof.json` 已验证18种值保存，包括%/em/rem/vw/vh/vmin/vmax/ch/ex、calc/min/clamp/var、零、大小写空白；负值保留但浏览器忽略，不据此放开不安全CSS。

- TS `schema/dimensions.ts` imageDimension仅px/auto，`canvas/image-html.ts`、`schema/schema.ts`、`inspector/ImageDimensionsControls.tsx`；后端 `src/NetPress.Blocks/Core/ImageDimensions.cs`、CoreBlocks/ImageBlock；迁移是 `src/NetPress.Transfer/Html/ImageTransfer.cs`和WxrExporter。
- root先定安全长度契约。非px不可parseFloat或截两字符后写HTML数字属性，SDK BlockCss函数白名单不等于语义长度校验。
- 其他余项继续看30/32/42/43：引用列表Enter偶发全E2E失败根因未确认；统计hook191.79ns对50ns目标、插入器p95约214ms对100ms目标未闭环；真机/生产等单列。页面目录SQLite与DockerPG对照已在05ab2f5完成，勿重新标未做。
