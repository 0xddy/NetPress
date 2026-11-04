# 批次接续记录

更新时间：2026-11-04。本文件保留最近状态；实际提交与工作区以 Git 为准。开始工作先读根目录 `agent.md`。

## 持续约束

- 自动按批继续仓库内剩余计划；先集中发现一组问题，再统一实施，整批冻结后执行完整门禁。返修只复跑失败与受影响检查，纯截图补采不重跑业务流程。
- 每批完成后先整理本摘要并压缩上下文，再继续。当前没有可主动调用的压缩工具，不能宣称已压缩；系统压缩后从这里接续。
- 对照实际 WordPress UI、子按钮与交互；外部 npm 发布按用户决定暂缓。真机、外部服务和生产环境条件单列，不据仓库测试宣称已完成。
- 分支 `week4-editor`。用户修改 `docs/plan/33-collaboration.html`、未跟踪 `AGENTS.md` 和 `CLAUDE.md` 不得暂存或覆盖。
- 用户授权清理无用 artifacts；已核对路径的删除仍被自动审批策略拒绝，未删除，不重试或绕过拒绝。

## 最近完成批次：图片检查器与响应式手柄

前一提交 `c57c1c7` 完成图库与父布局尺寸；本批提交标题为“对齐图片检查器页签与响应式缩放并记录批次接续”，用 `git log -1` 核对实际提交。

集中核对后修复四项：

1. 内容／设置／样式三个页签，正确归属媒体、分辨率、绑定、高级与尺寸；键盘循环、RTL、面板关联及换图回到内容页。
2. 图片媒体、设置、尺寸菜单桌面宽 240px，位于侧栏左侧；手机在按钮下约 13px，宽 240px。设置菜单补原生组标题。
3. 手柄以 782px 为断点；缩屏取消未提交拖动，恢复视口后可继续编辑。
4. 图片构造时 DOM 尚未挂载，方向从编辑器读取；挂载后按继承方向校正，防止 RTL 首次手柄错误。

原生证据：`artifacts/admin-wp-remaining/image-batch-audit-reference/` 的菜单、断点与八种方向拖动；`image-tab-switch-reference-002/` 确认换图和返回原图均回内容；`direction-initialization.json` 确认断连 DOM 方向为空。所有独立 WordPress 测试容器均已清理，共用参考站未修改。

已完成检查：

- Release 构建零警告；Debug、Release 常规测试各 719 成功、57 跳过；`dotnet format --verify-no-changes --no-restore` 通过（加载工作区警告，退出 0）。
- 前端完整 119 文件：897 通过、1 旧绑定测试未切设置页失败；适配真实 UI 后，相关四文件 84 项全部通过。另新增 RTL/响应式单站场景，图片视图 11 项通过。
- 前端构建、类型检查、指定文件 ESLint/Stylelint 通过。手机菜单间距细化后，已完成最后前端构建及相关四文件 84/84 复跑；冻结 hash 在 `artifacts/image-inspector-freeze.json`。
- 日志前缀 `artifacts/image-inspector-`。全套 Chromium 首轮 52/53：装饰图旧流程未切设置页查链接。适配后完整落地页场景 1/1 复跑通过（`image-inspector-e2e-recheck.log`），保留链接清除、撤销、媒体替换、保存重开和访客断言。本轮未复现上批列表 Enter 偶发失败，仍不能宣称根因修复。
- `image-inspector-batch-live/freeze-002-work/` 十条普通／绑定 LTR/RTL 内容、16 个适用阶段、12 个菜单几何检查、42 个方向快照、十条 CLI 正文与字段对账全部通过，页面错误为零，冻结资产 hash 前后一致。已查看桌面设置菜单与手机绑定尺寸菜单截图。
- 宿主首轮脚本把 API 省略默认 align 与 PM 的 `none` 直接比较而失败，改为规范化比较，完整 PM 保存前后比较仍保留；这是 fixture 修正，未改产品数据。旧证据保留。

30/32/43 计划已更新。所有本批宿主和浏览器进程已结束；Docker 仅留下原有两个共享参考容器。当前没有主动压缩工具；本摘要用于系统压缩后的自动接续，不能把保存摘要说成已经执行了压缩。

## 下一批入口

先集中核对图片侧栏剩余三个相关差异，不要重做刚完成的完整验收：

1. 设置页签当前使用 SDK `settings`（滑杆），原生是 `cog`（齿轮）；SDK 已有 `cog`，需对照 `image-inspector-tabs-media-reference/layout-proof.json` 中 SVG 后局部替换。
2. 本站设置页有通用“图片／链接”面板，原生没有。先集中核对链接工具栏、编辑与解除、装饰/绑定/撤销/保存的功能覆盖，再移除多余面板；现有装饰图 E2E 本批刚适配到设置页，需要同步转成真实原生入口，不能只删断言。
3. 本站禁用“重置全部”为灰色，原生截图为浅蓝；采齐 enabled/disabled 与单项重置，再统一改样式，避免影响其他区块菜单。

截图入口：`image-batch-audit-reference/menu-1440-设置.png` 对照 `image-inspector-batch-live/freeze-002-work/ltr-plain-none-1440-设置-menu.png`。这些是本批末尾截图复核积累的新问题，尚未开始修改。按用户规则本批摘要先落盘，再继续下一批。

外来非 px 图片尺寸集中处理。`image-batch-units-reference/batch-proof.json` 已验证原生 18 种值保存重开保持，包括 `%/em/rem/vw/vh/vmin/vmax/ch/ex`、`calc/min/clamp/var`、零、大小写与空白。负值原生属性保存但浏览器不应用；不要据此放开不安全 CSS。

当前本站仅接受 px/auto，需由主会话先明确统一安全契约和数字 HTML 尺寸与 CSS 长度的区别，再覆盖 TS schema/render/paste、服务端 BlockSchema/ImageDimensions/ImageBlock、`src/NetPress.Transfer/Html/ImageTransfer.cs` 与 WXR 往返。不要只放宽前端或把非 px `parseFloat` 值误写成 HTML 像素。

另保留上批引用内列表 Enter 偶发 E2E 失败（全套失败、独立复跑通过，根因未确认）。性能余项及真机／生产化事项仍以 30/32/42/43 计划为准；SQLite 与 Docker PostgreSQL 的页面树查询过量读取已在 `05ab2f5` 修复并完成 A/B，不能重复标记未做。
