# 批次接续记录

更新时间：2026-11-04。本文件保留最近状态；实际提交与工作区以 Git 为准。开始工作先读根目录 `agent.md`。

## 持续约束

- 自动按批继续仓库内剩余计划；先集中发现一组问题，再统一实施，整批冻结后执行完整门禁。返修只复跑失败与受影响检查，纯截图补采不重跑业务流程。
- 每批完成后先整理本摘要并压缩上下文，再继续。当前没有可主动调用的压缩工具，不能宣称已压缩；系统压缩后从这里接续。
- 对照实际 WordPress UI、子按钮与交互；外部 npm 发布按用户决定暂缓。真机、外部服务和生产环境条件单列，不据仓库测试宣称已完成。
- 分支 `week4-editor`。用户修改 `docs/plan/33-collaboration.html`、未跟踪 `AGENTS.md` 和 `CLAUDE.md` 不得暂存或覆盖。
- 用户授权清理无用 artifacts；已核对路径的删除仍被自动审批策略拒绝，未删除，不重试或绕过拒绝。
- 主会话负责核心；只读探查按规则派 Terra，独立叶子施工派 Sol high，显式模型且 fork none。Git 外部操作先用每命令代理 `http://127.0.0.1:10886`，不推送或发布。

## 最近完成批次：图片链接弹层样式与输入状态

前一提交 `036799d` 已完成侧栏图标、通用链接面板移除、菜单颜色与新建链接内部设置。本批提交标题为“对齐图片链接弹层状态与必填校验”，用 `git log -1` 核对实际提交。

先集中原生与本站取证，再统一修复：

1. 图片链接弹层内容用 2px 圆角与深色单线轮廓，移除原共享浮层阴影；设置分隔线深色。
2. 展开设置箭头与内部按钮 hover 使用强调蓝；网址和应用组成内组，按原生 8px／4px 间距排列。
3. 关闭开关为白轨、#949494 边框与黑点；开启蓝轨白点本来正确，先前截图紫色为过渡帧。标签间距 8px，Tab 焦点环白2px/蓝4px及透明outline。所有规则仅图片链接作用域，新增两个 token 不改其他控件。
4. 空网址 Apply 保持启用与键盘可达，required/reportValidity 处理点击与 Enter，不写正文且不显示自定义错误；不安全协议保留原有拒绝。
5. 跨 781/782 关闭弹层、清草稿及编辑/设置展开态，保留已保存链接/target/rel/class。同断点 resize 保留草稿。收尾补清 bad/active，Escape 重开或断点重开不残留旧错误与 aria 状态。

原生证据目录在 `artifacts/admin-wp-remaining/`：

- `image-popup-style-reference/` 桌面22样本已完成，初次缩屏因原生自动关闭弹层使该脚本顶层 complete=false；完整桌面 case 有证据，不重新重复采集。
- `image-popup-style-mobile-reference/` 手机重开22样本、`image-popup-style-mobile-fresh-reference/` 手机首次加载22样本均 complete=true。
- `image-popup-breakpoint-reference/proof.json` 八组转换：1440→782保留，782→781关闭，781→780、780→600、600→599、599→600、600→781保留，781→782关闭；已保存属性不变。
- WP 7.1.4；四个独立参考环境均已清理，仅原有共享参考 Docker 两容器保留。

本站验证：

- `image-popup-style-live/baseline-001-work/` 未改前68样本、保存/CLI对账通过，确认实际差异。
- `image-popup-style-live/freeze-001-work/` 首次修复90状态样本、840项样式和状态断言、四阶段及完整 PM/字段保存重开与 CLI 对账通过；页面错误零、资产 hash 与响应匹配。已目检桌面 off 与手机 editing-expanded 截图。
- 整批前端119文件898/898；Release零警告；Debug/Release各719通过57跳过；dotnet format通过（工作区警告退出0）；类型/ESLint/Stylelint/指定文件格式/前端构建通过；完整 Chromium 53/53，7分52秒。
- 完整门禁使用首次冻结产物。收尾额外四行 bad/active 清理后，相关前端49/49与类型通过；Debug/Release翻译一致性各2/2；最终重新前端/Release构建通过。
- 最终 `image-popup-style-live/final-focused-001-work/` 仅跑错误草稿、精确断点与持久化两个阶段：6样本86断言通过，真实拒绝 javascript: URL、跨断点/同视口Escape重开清错误，完整 PM/settings保持，CLI对账通过。错误零、最终hash不变。不把首次全套53项说成针对最终hash重跑了全套。
- 日志前缀 `artifacts/image-popup-`，最终冻结文件 **`artifacts/image-popup-final-freeze.json`**；首次冻结 `image-popup-freeze.json` 仅对应90样本及全套门禁。
- `segments.test.tsx` 继续扩展既有图片完整场景，没有新增微测试文件，不要全文件 Prettier。两处产品文件、两token与POT的变更由主会话审查；没有SDK/后端契约变化。

30/32/43 已更新。本批宿主、浏览器、测试进程均终止；所有叶子任务已完成。当前没有主动压缩工具，先保存本摘要供系统压缩后自动接续，不等待用户提醒。

## 下一批入口

集中核对**手机工具栏停靠、弹层锚点及宽度**，先累计相关证据再统一处理，不重跑刚完成的完整门禁。

- 原生手机链接弹层在390px下 collapsed宽230、expanded宽118，URL输入仅24；缩屏与首次手机加载一致。原生 CSS `image-popup-style-reference/block-editor.css:3394`：600px以上输入min-width300，以下取消；仍需弄清完整布局契约，不能仅把118硬编码。本站依然约374宽，尚未宣称手机几何完全对齐。
- 截图对照：原生 `image-popup-style-mobile-fresh-reference/viewport-390-expanded-on.png` / `viewport-390-editing-expanded.png`，本站 `image-popup-style-live/freeze-001-work/plain-390-editing-expanded.png`。原生区块工具栏在顶栏下 y110，本站图中停靠在画布底部约y676，影响链接弹层锚点。
- 本站入口 `client/editor/src/app/canvas/Canvas.tsx:44-64`：phone是max-width599，工具栏portal保留同实例、目的地phoneToolbar；`app/app.css:495` 的 `.npe-phone-tools`；`toolbar/BlockTools.tsx` 与 `wp-block-tools.css`。需集中核对600/781/782、滚动、字段抽屉、固定工具栏偏好及不同行内/父块工具栏，避免只修图片而破坏按钮已有跨断点草稿保留。
- 已有 `docs/plan/43-block-editor-wp.html#mobile-shell` 只证明顶栏/侧栏/发布，不能拿它代表区块工具栏停靠已完成。
- 链接弹层宽度接口为 `PopoverProps.width?: number`，不指定时共享content width:max-content；图片当前显式392，summary367。新布局需局部契约，不能改共享 Popover 破坏其他菜单。
- 现有图片样式验收 `image-popup-style-live/{run.ps1,client.cjs}`，默认完整4阶段，`NP_POPUP_FOCUSED=1`仅断点与持久化。新 WorkName，不覆盖证据；sample package仍 `bound-reset-packages/netpress.samples.events.1.0.0-preview.0.307.nupkg`，SHA256 `3F60F508498C5842A19FA0CEFB613FDD359D03FD34D29C8F85D7802EEF9CFBDE`。

外来非 px 图片尺寸仍须集中处理。`image-batch-units-reference/batch-proof.json` 已验证原生 18 种值保存重开保持，包括 `%/em/rem/vw/vh/vmin/vmax/ch/ex`、`calc/min/clamp/var`、零、大小写与空白。负值原生属性保存但浏览器不应用；不要据此放开不安全 CSS。

- 当前本站仅接受 px/auto；主会话先明确安全长度契约和数字 HTML 尺寸与 CSS 长度的区别，再覆盖 TS schema/render/paste、服务端 BlockSchema/ImageDimensions/ImageBlock、HTML/WXR 往返。
- `client/editor/src/schema/dimensions.ts`、`canvas/image-html.ts`、`schema/schema.ts`、`inspector/ImageDimensionsControls.tsx`；后端 `src/NetPress.Blocks/Core/ImageDimensions.cs`、`CoreBlocks.cs`、`Core/ImageBlock.cs`；迁移在 **`src/NetPress.Transfer/Html/ImageTransfer.cs`** 及 `Wxr/WxrExporter.cs`，不是 Blocks/Transfer。
- 不可只扩正则：Pixels 现按 px 后缀提取，非 px 不能误写 HTML 像素属性。SDK BlockCss 有函数白名单但不是语义长度校验器。

此前引用内列表 Enter 偶发 E2E（全套失败、独立复跑通过，根因未确认）继续记录。性能余项及真机／生产化事项仍以 30/32/42/43 计划为准；SQLite 与 Docker PostgreSQL 的页面树过量读取已在 `05ab2f5` 修复并完成 A/B，不能重复标记未做。统计钩子约 191.79ns 对 50ns 目标、插入器 p95 约 214ms 对 100ms 目标仍未闭环。
