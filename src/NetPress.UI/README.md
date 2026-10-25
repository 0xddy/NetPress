# NP/UI（NetPress.UI）

NetPress 后台组件库：Blazor 组件 `Np*` 只输出「后台设计规范 · 石墨 1.0」（`docs/prototype/ui/`，F1–F3 令牌、C1–C14 组件）里的 HTML 结构、类名与 ARIA；样式 `npui.css` 与行为脚本 `npui.js` 由 `client/npui` 构建进 `wwwroot/`（不进 git，CI 先 `pnpm build`）。工程规则见 `docs/plan/36-np-ui.html`。

## 写组件的规则

- **类名完全按规范**：块 `np-x`、修饰 `np-x--y`、子元素 `np-x__y`。组件不发明规范里没有的类；规范缺的先补 `client/npui/src`（过 `pnpm lint`）再写组件。
- **状态写在 ARIA 上**：有对应 ARIA 的状态只输出 ARIA（`aria-current`、`aria-selected`、`aria-pressed`、`aria-checked`、`aria-disabled`、`aria-busy`、`aria-invalid`、`aria-expanded`），规范的 CSS 按它选；`is-*` 只给没有 ARIA 的状态（下拉的键盘高亮 `is-active`、日期范围 `is-in-range`），`data-state` 给上传项之类。
- **不写行内样式**：后台沿用 CSP 随机数，`style=""` 进不了页面；动态尺寸用原生元素或行为脚本经 CSSOM 设。
- **参数名统一**（36 §五）：`Variant`（`NpVariant`）、`Size`（`NpSize`，只对应 F3 四档）、`Tone`（`NpTone`，不接受颜色字符串）、`Disabled` / `ReadOnly` / `Loading`（bool）、`Value` + `ValueChanged`（支持 `@bind-Value`，同时输出原生 `name` 让静态表单能提交）、`Label` / `Help` / `Error`（字段类）、`Icon`（图标名，只认 `NpIcons`）、`ChildContent` 与具名插槽 `Header` / `Footer` / `Actions` / `Empty`；其余属性 `CaptureUnmatchedValues` 透传到根元素，只用于 id、data-*、aria-* 与布局类。
- **渲染方式**：能用原生 HTML 的不用交互式电路——对话框用 `<dialog>`、下拉和气泡用 `popover`、折叠用 `<details>`；行为由 `npui.js` 按 `data-np-*` 属性挂载，无 JS 时退化成可用的样子。只有要来回取数据、拖拽后保存、批量进度的才标 `@rendermode InteractiveServer`。
- **文案**：组件内置的字符串走 `NpText`（可被 `IStringLocalizer` 替换），不写死在标记里；预留英文长 30–50% 的空间。
- **每个组件配 bUnit 快照**（`tests/NetPress.UI.Tests`）：每个变体与状态一张，锁定结构、类名与 ARIA。
- **评审清单**：外观与规范一致、状态齐全、键盘可操作、ARIA 正确、写明渲染方式与无 JS 退化、文案可翻译、窄屏可用、规范页（`/admin/ui`）有条目、快照已更新。

## 查询入口

- `NpIcons`：`Names`（线性，24 网格）、`FilledNames`（自画实心，20 网格）、`DashiconNames`（WordPress Dashicons），`Find` / `FindFilled` / `FindDashicon` 取路径。
- `NpTokens`：语义令牌名 `Names`、令牌文件里的写法 `Find`、`var()` 展开到色板后的值 `Resolve`；两份令牌文件作为嵌入资源随程序集附带。

后台规范页 `/admin/ui` 用它们画图标表与色板；组件的参数表由反射 `[Parameter]` 得来，说明取 XML 注释。

## 版本

组件参数、CSS 类名、语义令牌名是公开契约，与 SDK 同一个主版本；破坏性改动只在主版本，改名的令牌与类保留旧名作别名至少一个主版本，弃用的参数加 `[Obsolete]`。
