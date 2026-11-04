# 批次接续记录

更新时间：2026-11-04。本文件保留最近状态；实际提交与工作区以 Git 为准。开始工作先读根目录 `agent.md`。

## 持续约束

- 自动按批继续仓库内剩余计划；先集中发现一组问题，再统一实施，整批冻结后执行完整门禁。返修只复跑失败与受影响检查，纯截图补采不重跑业务流程。
- 每批完成后先整理本摘要并压缩上下文，再继续。当前没有可主动调用的压缩工具，不能宣称已压缩；系统压缩后从这里接续。
- 对照实际 WordPress UI、子按钮与交互；外部 npm 发布按用户决定暂缓。真机、外部服务和生产环境条件单列，不据仓库测试宣称已完成。
- 分支 `week4-editor`。用户修改 `docs/plan/33-collaboration.html`、未跟踪 `AGENTS.md` 和 `CLAUDE.md` 不得暂存或覆盖。
- 用户授权清理无用 artifacts；已核对路径的删除仍被自动审批策略拒绝，未删除，不重试或绕过拒绝。
- 主会话负责核心；只读探查按规则派 Terra，独立叶子施工派 Sol high，显式模型且 fork none。Git 外部操作先用每命令代理 `http://127.0.0.1:10886`，不推送或发布。

## 最近完成批次：图片侧栏细节与链接内部设置

前一提交 `63128bb` 已完成三页签、菜单位置、手机手柄、RTL 初始化及接续规则。本批提交标题为“对齐图片侧栏细节与链接内部设置”，用 `git log -1` 核对实际提交。

集中核对并修复四项：

1. 三页签 SVG 逐 path 与原生比较，设置由滑杆换为 SDK `cog` 齿轮。
2. 仅在 sidebar 隐藏通用图片 link 面板；旧 inspector 与插件自定义属性仍可编辑。真实工具栏继续承担网址规范化、绑定保护与原子撤销。
3. 图片菜单禁用 ResetAll 为 #2145e6、opacity .3；启用状态 #3858e9，hover #183ad6 与 4% 背景；单项重置字样 #2145e6/600，包括 hover。作用域仅图片菜单。
4. 新建／编辑网址可以展开链接设置，新窗口、rel、linkClass 即时保存，Escape 保留，应用和移除链接保留设置。展开时隐藏内置目标列表，复用现有绑定保护。内部文案用“网址”“移除链接”。

原生证据：`artifacts/admin-wp-remaining/image-inspector-detail-reference/`、`image-inspector-detail-interactions/`、`image-link-settings-reference/`。WordPress 7.1.4，三组 proof complete；独立参考容器已清理，共用参考站未修改。

已完成检查：

- Release 构建零警告；Debug、Release 常规测试各 719 成功、57 跳过；`dotnet format --verify-no-changes --no-restore` 通过（加载工作区警告，退出 0）。
- 前端 119 文件、898/898 通过，类型、前端构建与指定文件 ESLint/Stylelint 通过。扩展既有场景，未增加大量独立微测试；`segments.test.tsx` 历史紧凑格式保留，不要全文件 Prettier。
- 完整 Chromium 53/53 通过，7 分 52 秒。装饰图片旧场景已改用实际工具栏，保留清除链接、媒体替换、撤销、保存重开、访客与转换检查。本批没有复现此前列表 Enter 偶发失败，仍不能宣称其根因已修复。
- 日志前缀 `artifacts/image-details-`；冻结文件 `artifacts/image-details-freeze.json`（不要使用上一批 image-inspector-freeze）。
- 最终宿主 `image-inspector-details-live/freeze-003-work/`：4 条内容（普通、可写 src/alt 绑定、link 绑定、装饰），12 个适用阶段，24 组桌面／390px 菜单，4 条 CLI 完整正文与字段对账通过。页面错误零，所有冻结 hash 与实际服务 JS/CSS 匹配。
- 普通及来源绑定图完整验收新链接设置即时写入、Escape 取消网址、应用／编辑／移除及独立撤销、保存重开、API／访客 href/target/rel/class。链接绑定工具栏禁用、装饰隐藏入口及访客 role=none/无说明。绑定 link 守卫沿用现有保护，不表示新增可写链接来源能力。
- 已查看 `plain-new-link-settings.png`、`plain-default-1440-设置-menu.png`、`bound-default-390-样式-menu.png`，并与原生链接设置截图比较。
- 宿主首轮 fixture 使用未声明字段 binding_link，被 422 拒绝，改用已有 binding_url；第二轮 API/PM linkDestination 默认值比较失败，SDK Enum 默认首值 none，修正规范化。link/src 默认空串、align 默认 none 也按 schema 比较；完整 PM 前后严格比较保留。失败 work001/002 均保留，产品代码和冻结产物未变。

30/32/43 计划已更新，批次完成后先保存本摘要再继续。所有本批验收进程已结束；Docker 仅留原有两个共享参考容器。脚本在 artifacts 中，不进 Git；保留实际 driver、freeze、summary、CLI export-checks 与截图，勿无差别重跑完整门禁。

## 下一批入口

本批末尾截图积累了同组视觉待核实项：图片链接弹层边框／阴影、展开箭头颜色、开关开启颜色。当前只有截图观察，不能宣称已确认根因。先一次采齐原生及本站 default/hover/focus/disabled、普通与编辑网址、桌面及手机的计算样式和按钮状态，再确定局部修复边界；不要逐个看到即改。

- 原生截图：`image-link-settings-reference/link-none.png`；本站：`image-inspector-details-live/freeze-003-work/plain-new-link-settings.png`。
- 入口：`client/editor/src/toolbar/ImageLinkControl.tsx` 与 `.css`、`app/components/Popover`、`app/components/Button`、`app/sidebar/controls/controls`。共享基础控件影响范围先核实，优先局部复刻实际差异，不能只凭截图修改全站。
- 当前四条宿主脚本为 `artifacts/admin-wp-remaining/image-inspector-details-live/{run.ps1,client.cjs}`。冻结后用全新 WorkName，sample package 为 `bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg`，SHA256 `3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE`。不要覆盖旧证据。

外来非 px 图片尺寸仍须集中处理。`image-batch-units-reference/batch-proof.json` 已验证原生 18 种值保存重开保持，包括 `%/em/rem/vw/vh/vmin/vmax/ch/ex`、`calc/min/clamp/var`、零、大小写与空白。负值原生属性保存但浏览器不应用；不要据此放开不安全 CSS。

- 当前本站仅接受 px/auto；主会话先明确安全长度契约和数字 HTML 尺寸与 CSS 长度的区别，再覆盖 TS schema/render/paste、服务端 BlockSchema/ImageDimensions/ImageBlock、HTML/WXR 往返。
- `client/editor/src/schema/dimensions.ts`、`canvas/image-html.ts`、`schema/schema.ts`、`inspector/ImageDimensionsControls.tsx`；后端 `src/NetPress.Blocks/Core/ImageDimensions.cs`、`CoreBlocks.cs`、`Core/ImageBlock.cs`；迁移在 **`src/NetPress.Transfer/Html/ImageTransfer.cs`** 及 `Wxr/WxrExporter.cs`，不是 Blocks/Transfer。
- 不可只扩正则：Pixels 现按 px 后缀提取，非 px 不能误写 HTML 像素属性。SDK BlockCss 有函数白名单但不是语义长度校验器。

此前引用内列表 Enter 偶发 E2E（全套失败、独立复跑通过，根因未确认）继续记录。性能余项及真机／生产化事项仍以 30/32/42/43 计划为准；SQLite 与 Docker PostgreSQL 的页面树过量读取已在 `05ab2f5` 修复并完成 A/B，不能重复标记未做。统计钩子约 191.79ns 对 50ns 目标、插入器 p95 约 214ms 对 100ms 目标仍未闭环。
