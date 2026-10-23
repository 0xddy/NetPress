# 画板写法（NetPress 后台设计规范与组件板）

工作目录：`G:\Development\Project\NetPress\docs\prototype\ui\_src`

## 必读
- `..\assets\admin.css` —— 设计令牌（--npa-*）与全部组件类（np-*）。**这是唯一的产品样式**，画板只能用它和 board.css 里的类。新组件在第 13a–13f 节（输入补充、复选半选 / 卡片单选 / 开关加载、选择器、日期时间、通知卡片 / 气泡确认 / 箭头 / 未读、时间线 / 图片预览）。
- `..\assets\board.css` —— 说明板版式（sb-*：sb__wrap、sb__head、sb-sec、sb-panel、sb-grid、sb-demo、sb-item、sb-cap、sb-spec、sb-matrix、sb-table、sb-dos/sb-do、sb-stage、sb-swatches、sb-frame、sb-phone）。
- 范例：`pages/C1-Buttons.html`、`pages/C6-DataView.html`、`pages/C8-Overlays.html`（照它们的结构、语气、密度写）。
- 组件变体的要求：`G:\Development\Project\NetPress\docs\plan\36-np-ui.html` 第四节「常用组件的变体全集」（另一会话写的，只读，不要改）。
- `build.mjs` 顶部注释（片段格式）。

## 片段格式
- 文件 `pages/<stem>.html`，第一行：`<!--page {"id":"C10","stem":"C10-Select","title":"选择器","h":2400,"shell":null} -->`（h 先估，主管实测改）。
- 可选紧接一个 `<style>…</style>`，只放画板版式补充，类名用 `sb-` 前缀，颜色只用 `var(--npa-*)`；不要在这里造产品组件。
- 根元素：`<div class="np-scope sb"><div class="sb__wrap"> … </div></div>`（构建会自动套上两栏文档站外壳和左侧导航）。
- 图标：`<np-icon name="posts" size="18"></np-icon>`，**必须放在 flex 容器里**（按钮、np-row、sb-demo、带 display:flex 的 span 等），不要直接夹在文字里；文字里要图标就包 `<span class="np-ico">…</span>`。可用名字：dashboard posts pages media comments appearance plugins users settings tools menus category tag jobs diagnostics audit health roles account home search plus minus edit trash eye eye-off more more-v filter sort check close chevron-down chevron-up chevron-left chevron-right arrow-left arrow-right upload download refresh link external copy grid list reply send power grip undo redo login logout info success warning error ban pending clock bell help lock shield shield-check database server globe mail key user user-plus phone calendar package history inbox chart trend console panel layout monitor code feed sitemap。
- 画板之间的链接写 `href="@C2"`（没有的写 `href="#"`）。

## 页面（P01–P28）怎么写
- 规范：`G:\Development\Project\NetPress\docs\plan\35-admin-pages-spec.html` 里对应 Pxx 一节（字段、控件、接口、状态都以它为准）+ §G 通用部分 + §D 澄清的事实；低保真原型 `G:\Development\Project\NetPress\docs\prototype\admin\<名字>.html`（只当元素清单，布局按本规范重画）。
- 样板：`pages/P02-Dashboard.html`（仪表盘：横幅、页头、统计、np-cols 两栏卡片）、`pages/P04-ContentList.html`（列表页：页头 + 标签页 + np-dataview）、`pages/P05-ContentEdit.html`（编辑页：np-edit 两栏 + np-box 侧栏面板 + 页面专用 `<style>` 用 pg- 前缀）。
- 外壳：页头注释里写 `"shell":{"cur":"posts","sub":0,"notices":3}`，构建自动套顶栏和侧栏，片段只写 `<main>` 里面的内容（不要再写 np-app / np-main）。侧栏 cur 与 sub：dash（0 概览、1 更新）、posts（0 全部文章、1 写文章、2 分类、3 标签）、pages（0 全部页面、1 新建页面）、events、media（0 媒体库、1 上传文件）、comments（无子项，sub 写 -1）、forms、appearance（0 主题、1 主题设置、2 菜单、3 模板、4 区域）、plugins（0 已安装的插件、1 安装插件、2 更新）、users（0 全部用户、1 添加用户、2 角色、3 我的账户）、settings（0 常规、1 SEO、2 订阅源、3 站点地图、4 表单）、tools（0 任务队列、1 诊断、2 审计日志、3 站点健康）。
- 不要外壳的页（登录、安装向导）：`"shell":null`，自己写根元素 `<div class="np-app">…</div>`（居中卡片用 np-main 外再包一层即可）。
- 对话框、抽屉、浮层：写在片段末尾 `<!--overlay-->` 之后，构建会放到外壳最外层（盖住整页）。对话框用 `np-scrim np-scrim--top` 包 `np-dialog`；抽屉用 `np-drawer`（可配一层 `np-scrim` 做遮罩）；顶栏弹出的菜单用绝对定位的 `np-dropdown` / `np-popover`（style 里写 top / right）。
- 一个页面要画两种状态时，另开一张画板，id 加小写字母后缀（如 P06b），stem 也带上（P06b-Conflict）。
- 页面要像真的在用：数据写满一屏、有长有短、有例外状态（一行失败、一个禁用、一项没权限）；不要空页面；只有规范写了「缺」的数据也照常画（按目标状态画），不要在页面上标「缺」。
- 链接：侧栏、面包屑、行内链接指向对应画板（`href="@P07"` 等），没有的写 `href="#"`。
- 页高 h 先估（一屏 900 起），主管实测改。

## 状态写法（已定）
有 ARIA 的状态只写 ARIA：aria-selected、aria-current（日历今天用 ="date"）、aria-disabled、aria-expanded、aria-checked="mixed"、aria-busy、aria-pressed、aria-invalid。is-* 只给没有 ARIA 的：静态演示悬停 is-hover、键盘高亮 is-active、日历 is-outside / is-in-range / is-range-start / is-range-end / is-preview。其余用 data-state（上传 failed / done / canceled，字数 over，日期范围框 open）。浮层箭头：加类 np-arrow 和 data-placement="top|bottom|left|right"（浮层在触发元素的哪一侧），可选 data-align="start|end"。

## 硬规则（构建会校验）
- 每个非空元素都显式闭合（含 svg 的 path/rect/circle），属性一律双引号，不写 `/>` 自闭合。
- 不出现 `{{`；不写 onclick 等内联事件；不用 iframe / object / embed；不用 data: 图片；不用 emoji；行内 style 不写 !important。
- 真控件：`<button type="button">`、`<a href>`、`<input>` + `<label>`；图标按钮带 aria-label；装饰性 svg 带 aria-hidden。
- 全部文案中文（代码 / 令牌名除外），中英文之间留空格，全角标点，省略号用「…」，称呼用「你」。

## 视觉方向（用户已定，不要改）
浅色、克制、耐看，像 WordPress 那类 CMS；石墨黑白主色 #1F2329，中性灰 zinc 系，状态色只有绿 / 琥珀 / 红 / 灰蓝。不要插画、渐变、品牌色块、胶囊按钮、暗色。

## 示例数据（与已有设计稿一致）
站点「山海笔记」https://shanhai.example.com；管理员 周以宁（zhou），作者 林舟、陈晓；评论者 王磊、林间小鹿、张先生。文章：秋日登山装备清单、川西小环线七日行程（定时 10-25 08:00）、徒步鞋的选择与保养（待审）、在 NetPress 里整理旅行照片（草稿）、黄山雨后云海拍摄记录、武功山两天一夜露营攻略。分类：装备（下有 帐篷、背包、鞋）、行程、摄影、安全、随笔；标签：登山、秦岭、川西、露营。插件：活动日历、表单、相关文章（被自动暂停）；内置模块 SEO、订阅源、站点地图。主题 Aurora 1.0。数据库 PostgreSQL 16.4。站点时区 UTC+08:00，今天 2026-10-23 星期五（2026 年 10 月 1 日是星期四）。

## 校验与回报
- 只跑：`node build.mjs --only <你的 id，逗号分隔>`，必须输出「已生成 …」。它会写到 docs/prototype/ui 和 _src/out/canvas，正常。
- 不要改 admin.css、board.css、build.mjs、别人的片段；不要开浏览器；不要提交 git。
- 需要但 admin.css 没有的组件或状态，先用已有类拼，回报里列出来（写清缺什么、你怎么拼的）。
- 回报 ≤ 300 字：写了哪些文件、构建结果、发现的缺口。
