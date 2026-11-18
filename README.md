# NetPress

用 .NET 做一个 WordPress 式的高自由度 CMS：装主题换外观、装插件加功能，插件通过类型化钩子改变核心行为，内容类型、字段、分类、区块都能扩展，后台开箱可用。

完整技术方案见 [docs/index.html](docs/index.html)（在浏览器中打开）。当前进度见 [docs/plan/32-progress.html](docs/plan/32-progress.html)。

## 状态

阶段 2「核心骨架」完成：钩子表、核心 DbContext 与迁移、Shell 构建与原子切换、插件加载、内容存储（文章与页面）、固定链接路由与前端控制器、模板层级与 Liquid 渲染、默认主题 Aurora、命令行。阶段 3「内容系统」进行中：第 1 周做了内容类型的字段定义、字段类型注册表、保存时校验与索引、按字段查询、富文本白名单清洗、状态注册表；第 2 周做了分类法与术语（分类、标签、术语归档页）、修订与自动保存、旧 slug 跳转；第 3 周做了用户、角色、能力与内容资源授权（ASP.NET Core Identity）、作者归档；第 4 周做了评论、菜单与媒体（上传、本地存储、特色图）；第 5 周做了任务队列最小版（租约、重试、Cron 周期任务、宿主工作者；定时发布、回收站清理、字段索引回填）、查询缓存与标签失效、表达式层查询钩子 `Query.Expression`、10 万条查询基准；第 6 周做了 REST API v1（全部核心资源、Problem Details、分页头与 ETag、每个站点一份的 OpenAPI 文档与 Scalar 页、插件端点）、cookie 登录与防伪、个人访问令牌、前台登录页面、评论表单——阶段 3「内容系统」收尾。阶段 4「主题系统」进行中：第 1 周做了模板的用户覆盖层（五层查找补齐）、区域、`{% query %}` / `{% blocks %}` / `{% form %}` 标签、过滤器与翻译表、页面快照测试；第 2 周做了 `theme.json` 五层合并与全局样式表、风格变体、主题选项与设置存储；第 3 周做了资源排队（`shell.Assets.Style / Script / Module`、`Assets.Enqueue` 钩子与 `{% asset %}`、import map、CSP 随机数）；第 4 周做了主题程序集（`Theme` / `IThemeBuilder`、`theme.json` 的 `assembly`）、`shell.Liquid` 过滤器与标签、区块样式注册表、主题预览（临时 Shell + 签名 cookie）；收尾周填实了 SEO / Feeds / Sitemaps 三个内置模块（`/feed`、`/sitemap.xml`、`/robots.txt`、Open Graph 与 JSON-LD）并打磨了 Aurora 的无障碍。阶段 4「主题系统」到此收尾。阶段 5「插件系统完整」已完成：第 1 周 SDK 1.0 预览冻结公开 API（PublicApiAnalyzers）、NetPress.Testing 完整站点、模板测试项目与示例插件；第 2 周插件包安装（上传 / 插件源）、NuGet 签名与哈希、依赖审计；第 3 周加载隔离、导出程序集（`exports` / `PluginReference`）、插件间依赖；第 4 周生命周期回调（持久化激活状态）、插件迁移（`PluginDbContext`、分布式锁）、文档存储；第 5 周熔断与自动暂停、诊断 API、多实例包同步、更新检查 / 更新 / 回滚 / 自动更新、不可变部署。阶段 6「管理后台」进行中（计划见 [docs/plan/37-admin-phase6.html](docs/plan/37-admin-phase6.html)）：第 1 周做了后台组件库 NP/UI（独立模块 `src/NetPress.UI`，样式与行为脚本由 `client/npui` 构建）、Blazor 接进 Shell、菜单 / 命令面板 / 通知注册表与钩子、登录页、仪表盘、404 / 403、插件 Razor 页面路由、`GET /api/v1/types`；第 2 周做了列表声明 `shell.Admin.Lists`（列 / 计算列 / 筛选 / 批量操作 / 默认排序，示例插件 Events 不写 Razor 就多出列与筛选）、内容列表 P04、术语 P07、评论审核 P08、用户列表 P12（静态页：筛选是 GET 表单，写操作走隐藏 POST 表单 + 动作端点 + 闪存 cookie）、按状态计数 `GET /api/v1/content/{type}/counts`；第 3 周做了内容编辑页 P05 / P06（Blazor 命名表单、字段编辑器注册表 `shell.Admin.FieldEditors`、区块编辑器、发布 / 分类 / 特色图 / 修订侧栏、冲突对话框、自动保存）、媒体库 P10 与媒体选择器 P11、自动保存 API 与草稿预览 `/_np/preview/{id}`；第 4 周做了声明式设置页 P23（`shell.Admin.Settings`、`GET / PUT /api/v1/settings/{key}`，SEO 模块作为第一页）、站点设置 P22、用户编辑 P13（含解锁 / 重置密码端点）、角色与能力 P14（含角色与能力 API）、我的账户 P15、菜单 P09（含位置端点）；第 5 周做了插件列表 / 添加 / 详情 P19–P21（含清单全文端点）、主题 / 主题设置 / 模板覆盖编辑器 P16–P18（含截图地址与模板文件清单端点）、Shell 重建的长操作（内核 `ShellChanges` + 前端 `data-np-long`）；第 6 周做了任务队列 P24、诊断 P25、审计日志 P26（SDK `IAuditLog` + 内置模块从钩子消费 + REST）、安装向导 P27（`/setup` + `/api/v1/setup`，与命令行共用安装服务）、Playwright 主流程与 axe（`tests/NetPress.E2E.Tests`）、1 万条内容的列表基准——阶段 6「管理后台」收尾。阶段 7「区块编辑器」进行中（计划见 [docs/plan/38-block-editor-phase7.html](docs/plan/38-block-editor-phase7.html)）：第 1 周定了编辑内核（自研外壳 + ProseMirror 直用，一棵 ProseMirror 文档就是一棵区块树）并在仓库里做了技术验证（`client/editor`：定义 → schema、区块树往返、嵌套、拖放、撤销、输入法；200 个区块输入延迟 p95 14.8 ms），后台加了 import map、CSP 随机数与 JS 应用页（`shell.Admin.Pages.Module`），画了编辑器设计板 E1–E4；第 2 周把区块定义进了 SDK 与注册表（`shell.Blocks`、`BlockDefinition`、属性 schema 的校验 / 缺省值 / 迁移、`block.json` 读取与扫描），核心 18 个区块定义化、渲染器拆成每块一个，`GET /api/v1/blocks` 给编辑器全量定义，画了 E5–E9；第 3 周做了渲染管线（七步与 `Blocks.Attributes` / `Takeover` / `Rendered` / `Unknown` 钩子、supports 包装、区块级缓存与标签、Liquid 区块模板与主题 `blocks/*.liquid` 覆盖）、单块预览 / 调色板 / 嵌入端点、图集 / 视频 / 嵌入 / 表格 / 按钮的渲染器、Events 示例的 C# 区块；第 4 周把编辑器内核接进了内容编辑页（正文插槽成为 JS 应用页挂载点，第 3 周的过渡编辑器拆掉），补了键盘行为、输入法守卫、粘贴转换（HTML 清理、Markdown → 区块）、占位与选中态、工具条；第 5 周做了画布交互——区块工具栏（变换 / 移动 / 对齐 / 更多）、行内格式工具栏与链接、插入器面板 / 区块之间的「+」/ 斜杠菜单、列表视图、顶层多选、快捷键面板，按设计板 E1–E4 / E7 现稿；第 6 周做了检查器（区块 / 文档标签，按属性 schema 与 supports 自动出控件：文字 / 数字 / 开关 / 选择 / 调色板颜色 / 媒体 / 引用 / JSON、样式变体、对齐、间距、锚点、自定义类）与画布套主题样式（`/_np/editor/styles.css` 把当前主题的令牌与全局样式表改写到画布之下，所见即所得），按 E5 现稿；第 7 周做了核心区块体验（图片 / 图集 / 视频 / 嵌入的空态、上传中、找不到态与就地编辑的说明，拖入 / 粘贴上传，表格的行列与键盘，多列预设与栏宽，按钮链接，列表缩进，代码语言，前台的核心区块基础样式），按 E1–E3 现稿与补画的状态；第 8 周做了插件区块与 SDK（`@netpress/editor-sdk` 成为运行时模块：defineBlockEditor 的 edit / inspector / toolbar 三个插槽、服务端预览、检查器面板与控件库、图标；没有编辑模块的插件区块在画布里是服务端预览，有的按需动态 import；Events 示例多了带编辑模块的「近期活动」，插件模板带「提示框」区块与 editor 工程，指南「怎么写一个区块」；变体进插入器）；第 9 周做了自动保存、修订与预览（自动保存改由编辑器发、只带标题 / 摘要 / 区块树；冲突对话框直接给「对比两个版本」；修订对比页 `/admin/content/{type}/{id}/revisions` 在前端按区块 id 算 diff、文本区块里字级 diff，可恢复；「预览」先存后看）；第 10 周做了性能、无障碍与收尾（真编辑页 200 区块输入延迟基准与旧内容往返 E2E、axe 扩到编辑器各打开状态与修订页、屏幕阅读器播报补全、减少动效、38 §七验收逐条对照、18 / 19 实现状态总览）——阶段 7「区块编辑器」收尾，缓冲周（粘贴 Word 清洗、表格进阶、Markdown 区块、手机布局）与 E1–E9 的意见待定。后台照 WordPress 7.1 复刻之后进入核心功能补齐（计划见 [docs/plan/41-core-gaps.html](docs/plan/41-core-gaps.html)）：第 1 周做了邮件子系统（`NetPress.Mail`：SMTP / 投递目录两种传输、发件走任务队列重试、`mail.sending` 等钩子）、找回密码（`/account/lost-password`、`/account/reset-password` 与后台的两页、核心模板）、新用户通知与密码已更改通知、评论等待审核 / 有新评论的通知、常规设置的「管理员电子邮箱」、站点健康的邮件检查；第 2 周做了密码保护与置顶（内容的 `Password` / `Sticky`，前台锁着的正文换成密码表单、cookie 记十天，首页置顶排最前，经典「发布」框的可见性与快速 / 批量编辑的置顶）、前台注册（`/account/register`，随「成员资格」开关）、常规设置补齐（成员资格、新用户默认角色、日期 / 时间格式、一周开始于，`GET / PUT /api/v1/settings/general`）；第 3 周做了阅读 / 讨论 / 媒体 / 隐私四页设置并让它们生效（静态首页与文章页路由、每页篇数、搜索引擎可见性；评论规则进管线与前台评论、内容的「允许评论」；派生尺寸（SkiaSharp）与上传目录；隐私政策页与页脚链接；`GET / PUT /api/v1/settings/{reading|discussion|media|privacy}`）；第 4 周做了媒体进阶（编辑图片并可还原、「上传至」附加 / 分离与孤立筛选、按月筛选、附件显示设置；`/api/v1/media` 的 `months` / `defaults` / `{id}/edit` / `{id}/restore`）；第 5 周做了主题包（与插件共用内核的包管线：上传 zip / nupkg 或从主题源装、已存在时对比后替换、更新、删除，装到数据目录 `themes/`，启用时核对 `requires`；后台「添加主题」页与主题页的删除 / 更新，`/api/v1/admin/themes/*` 与 `theme install / update / delete / pack`）、评论审核补齐（关键词也匹配正文与 UA、作者不受规则、垃圾 / 回收站恢复回原状态、IP 归一、嵌套层级、审核邮件的确认页）、菜单进阶（菜单项的 title 属性 / 新标签页 / CSS 类 / XFN / 描述，「管理位置」页签与 `PUT /api/v1/menus/locations`，`{% menu %}` 输出 WordPress 的类名）；第 6 周做了 WXR 导出 / 导入（新子系统 `NetPress.Transfer`：导出照 export.php 写 WXR 1.2、区块树原样放在 `_netpress_blocks` 字段，导入照 wordpress-importer——作者分配、术语、附件下载并换地址、Gutenberg 注释块与经典 HTML 转区块树、评论连时间与层级；后台「工具 → 导入 / 导出」、`GET /api/v1/admin/export`、`POST /api/v1/admin/import/wxr`、CLI `export` / `import wxr`）、日期归档（`/2026`、`/2026/10`、`/2026/10/26`，按站点时区，模板 `date`，`request.date`）、附件页（`/attachment/{slug}`，模板 `attachment`，`content.attachment`，媒体响应的 `link`）。阶段 8「生态与开放」进行中（计划见 [docs/plan/42-ecosystem-phase8.html](docs/plan/42-ecosystem-phase8.html)）：第 1 周做了钩子目录与开发者参考（内核 `HookCatalog` 扫描全部钩子与 XML 注释；`netpress docs reference` 生成 [docs/reference/](docs/reference/hooks.html) 下的 `hooks.json` 与钩子 / 注册表 / Liquid / 区块参考，测试保证与代码一致；诊断页「钩子目录」与 `GET /api/v1/admin/diagnostics/hook-catalog`）；第 2 周做了从地址安装插件与主题包（不做插件市场：上传或给包的静态文件地址，缺省拒绝内网地址）与样板 / 同步样板（`shell.Patterns`、主题 `patterns/*.json`、用户样板与 `core/pattern-ref`、插入器「样板」页签与「创建样板 / 脱离同步」、「外观 → 样板」、`GET /api/v1/patterns`、WXR 的 `wp_block` 往返）；第 3 周做了区块上下文、查询循环与绑定（`core/query` / `core/post-template` 与文章标题 / 日期 / 摘要 / 特色图 / 作者区块，`shell.Bindings` 与 `core/field` / `core/content` / `core/site` 数据源；编辑器以后照 WordPress 重做，这几周编辑器侧只做最小改动）；第 4 周做了区块钩子（`blockHooks`、`ignoredHookedBlocks`、过滤 `blocks.hooked`）、区域缺省内容（`regionDefaults`）与「外观 → 区域」（区域用区块编辑器改），并按 [docs/plan/43-block-editor-wp.html](docs/plan/43-block-editor-wp.html) 把区块编辑器照 WordPress 7.1 重做（区块编辑页成为前端应用：顶栏、插入器与文档概览、画布与区块工具、设置侧栏与发布面板，文章走 REST 不刷新页面）。开发方式见 [docs/plan/33-collaboration.html](docs/plan/33-collaboration.html)。

## 默认主题

当前默认主题为 [Twenty Twenty-Five for NetPress](themes/twentytwentyfive/README.md)，以 Liquid 框架、原生区块与可编辑区域承接原版设计；布局、23 个单选风格、素材许可及编辑范围见主题说明。它不提供 WordPress 整站编辑器。

升级程序不会自动切换已安装站点。旧站先备份数据库、站点数据目录与自定义主题文件，再使用原站点的配置和数据目录执行 `netpress theme use twentytwentyfive`；Aurora 的区域、选项和模板定制需另行调整。

## 快速开始

需要 .NET SDK 10.0.4xx（见 `global.json`）、Node 22+ 与 pnpm（前端），以及用于数据库集成测试和构建容器镜像的 Docker。

```bash
dotnet build
```

```bash
dotnet test
```

安装站点并写一篇文章（命令行与宿主共用 `data/` 目录与 `themes/`，在仓库根目录执行）：

```bash
dotnet run --project src/NetPress.Cli -- install --name "我的站点" --url http://localhost:5080 --admin-user admin --admin-email admin@example.com --admin-password "换成你的密码"
```

`install` 会建好五个核心角色（管理员、编辑、作者、投稿者、订阅者），给了 `--admin-*` 就顺带创建管理员；之后用 `user create`、`user roles`、`user list` 管理用户。

```bash
dotnet run --project src/NetPress.Cli -- content create --title "Hello World" --status published --body "你好，世界"
```

内容类型声明了字段时用 `--field name=value` 传值（可重复，值按 JSON 解析），校验不通过会列出全部问题。术语先建再挂：

```bash
dotnet run --project src/NetPress.Cli -- term create --taxonomy category --name 技术 --slug tech
```

```bash
dotnet run --project src/NetPress.Cli -- content create --title "第一篇" --status published --term category=tech
```

之后 <http://localhost:5080/category/tech> 就是这个分类的归档页。菜单、媒体与评论也有命令：

```bash
dotnet run --project src/NetPress.Cli -- menu create --name 主导航 --location primary
```

```bash
dotnet run --project src/NetPress.Cli -- media upload ./cover.jpg --alt "封面"
```

宿主里有任务工作者（定时发布、回收站清理等，配置节 `Jobs`）；命令行不跑工作者，`job run` 手动跑一轮，`job list` 看队列：

```bash
dotnet run --project src/NetPress.Cli -- job run
```

主题的模板可以不改文件就覆盖（存库，立即生效），区域里可以放区块：

```bash
dotnet run --project src/NetPress.Cli -- theme template set --theme twentytwentyfive --path templates/single.liquid --file ./my-single.liquid
```

```bash
dotnet run --project src/NetPress.Cli -- theme region set --theme twentytwentyfive --region footer --text "欢迎光临"
```

主题的选项与风格变体也从命令行改（或 `/api/v1/admin/themes/{id}/options`）：

```bash
dotnet run --project src/NetPress.Cli -- theme variation use --theme twentytwentyfive --id global-08-midnight
```

主题也能像插件一样装包（WordPress 式 zip：所有文件在唯一一层 `{id}/` 目录下；或 nupkg），装到数据目录的 `themes/`，随部署的 `themes/` 不动；后台是「外观 → 主题 → 添加主题」：

```bash
dotnet run --project src/NetPress.Cli -- theme pack ./my-theme -o my-theme.zip
dotnet run --project src/NetPress.Cli -- theme install my-theme.zip --activate
```

从 WordPress 搬家：在那边「工具 → 导出」拿到 WXR 文件，这边「工具 → 导入」上传（或命令行），文章、页面、分类目录 / 标签、评论、附件都过来；NetPress 自己也能导出同样格式的文件：

```bash
dotnet run --project src/NetPress.Cli -- import wxr ./old-site.WordPress.2026-10-26.xml --fetch-attachments --author wpadmin=admin
```

```bash
dotnet run --project src/NetPress.Cli -- export --output ./site.xml
```

开发者参考（钩子、注册表、Liquid、区块）从代码生成，改了 SDK 的钩子或注释之后重新生成并提交：

```bash
dotnet run --project src/NetPress.Cli -- docs reference
```

界面文案的源语言是简体中文（代码里的原文），译文是 PO 文件。改了后台、核心模板或内置模块的文案之后重新提取原文清单，并给 `src/NetPress.Localization/Languages/netpress-en-US.po` 补上英文（测试会查漏）：

```bash
dotnet run --project src/NetPress.Cli -- i18n extract --output src/NetPress.Localization/Languages/netpress.pot
```

插件的翻译表放插件目录的 `languages/{插件 ID}-{语言}.po`，站点自己的放数据目录的 `languages/`（盖过自带的）。

REST API 在 `/api/v1`（文档 <http://localhost:5080/api/docs>，OpenAPI 文档 `/api/openapi/v1.json`）。脚本与 CI 用个人访问令牌：

```bash
dotnet run --project src/NetPress.Cli -- token create --user admin --name ci
```

```bash
curl -H "Authorization: Bearer np_..." http://localhost:5080/api/v1/content/post
```

浏览器登录走 <http://localhost:5080/account/login>（或 `POST /api/v1/account/login`）；cookie 登录的写请求要带 `X-CSRF-Token` 头（`GET /api/v1/account/csrf` 取）。

```bash
dotnet run --project src/NetPress.Host
```

Windows 上也可以用启动器一键编译、启动、重启（`dotnet publish tools/NetPress.Launcher -c Release -o artifacts/launcher` 得到 `NetPress.Launcher.exe`，带 `--start` 打开即启动）。

然后打开 <http://localhost:5080/hello-world>（默认主题 Twenty Twenty-Five 渲染），<http://localhost:5080/admin> 是管理后台（用 `install --admin-*` 建的管理员登录；后台的样式与脚本来自前端工作区的构建产物，先跑一次下面的 `pnpm build`），<http://localhost:5080/_np/hello> 是宿主状态页。插件启停不重启宿主：

```bash
dotnet run --project src/NetPress.Cli -- plugin disable netpress.seo
```

完整本地环境（PostgreSQL、Redis、Mailpit 与 Aspire 仪表盘）：

```bash
dotnet run --project src/NetPress.AppHost
```

AppHost 也接受 `Database__Provider=mysql` 和 `ConnectionStrings__netpress`，连接已运行的 MySQL 容器；设为 `sqlite` 时使用站点数据目录中的 SQLite。MySQL 容器可按下方示例使用专用数据卷。

前端工作区（后台组件库 `client/npui` 构建到 `src/NetPress.UI/wwwroot`，编辑器构建到 `src/NetPress.Admin/wwwroot/editor`；产物不进 git）：

```bash
cd client && pnpm install && pnpm build
```

验证 `dotnet new netpress-plugin` 模板能生成可编译、可测试的插件（打包整个解决方案到本地源，再生成、构建、跑测试）：

```bash
pwsh eng/verify-template.ps1
```

## 数据库

默认使用 SQLite，也可选择 PostgreSQL 或 MySQL。MySQL 要求服务端 8.4 或更新版本，由 `NetPress.Data.MySql` 通过官方 Connector/NET 的 `MySql.EntityFrameworkCore` 10.0.12（传递依赖 `MySql.Data`）接入 .NET 10 / EF Core 10。MariaDB 尚未验证。

将以下配置合并到宿主的 `appsettings.json`，或由部署环境注入 `Database__Provider` 和 `ConnectionStrings__netpress`。生产连接的 `SslMode=VerifyFull` 要求客户端信任服务器证书，且证书与 `Server` 的主机名匹配。用真实地址、用户名和密钥替换示例占位值。

```json
{
  "Database": { "Provider": "mysql" },
  "ConnectionStrings": {
    "netpress": "Server=db.example.com;Database=netpress;User=netpress;Password=<由部署环境注入>;SslMode=VerifyFull"
  }
}
```

CLI 读取同样的配置键，也可用 `--database mysql` 选择提供者。配置连接后，从 `/setup` 或通过 `netpress install` 安装新站。MySQL 迁移独立维护，使用 InnoDB 和原生 JSON；初始迁移将专用站点库的默认字符集和排序规则设置为 `utf8mb4` / `utf8mb4_0900_bin`，后续插件表也会继承。配置更换提供者只切换数据库连接，已有数据的跨库迁移需另行安排。

安装和执行迁移的账号需要目标库上的 `CREATE`、`ALTER`、`INDEX`、`TRIGGER` 等权限，具体还取决于迁移操作。宿主默认在启动时执行核心迁移，Shell 构建时执行已启用插件的自建表迁移。日常查询和写入需要站点表的 DML 权限，日期查询也会按需写入应用 TZDB 的区间元数据。

更改核心模型后，从仓库根目录运行 `pwsh eng/add-migration.ps1 -Name <迁移名>`，为 PostgreSQL、SQLite 和 MySQL 各生成一套迁移文件。

## 测试

测试保持独立站点和业务场景，公共运行步骤集中维护：CLI 使用 `CliTestSite`，编辑器浏览器流程使用 `E2EFlow`。收拢辅助代码时保留场景、断言和原有等待条件，不以减少测试条数代替去重。

默认构建统一写入 `artifacts/`；临时日志、截图和验收输出放在 `artifacts/<任务>/`，不要再在仓库根创建 `artifacts-xxx`。2026-11-02 清理的旧目录中，截图与日志已归档到 `artifacts/archive/20261102/`（按原目录名分组），目录清单见其中的 `cleanup-manifest.json`。

```bash
dotnet test
```

跑全部架构、单元、快照与集成测试。两类重的测试默认跳过，靠环境变量打开。

CI 为 MySQL 测试启动独立的 `mysql:8.4` 服务，测试数据随临时运行环境清理。本地可设置 `NETPRESS_TEST_MYSQL` 使用专用测试服务器，账号须能创建和删除测试库。夹具会创建独立的 `np_test_…` 和 `np_content_…` 库并在结束时删除。MySQL 内容查询场景需要配置此变量。集成测试在未设置该变量且 Docker 可用时，会通过 Testcontainers 启动 `mysql:8.4`。

使用 [Docker 开发环境](eng/dev/README.md) 时，在同一网络运行 MySQL 并使用 Docker 本地命名卷；开发期间复用容器。构建产物和测试报告仍放外置工作目录。从宿主的仓库根目录执行首次创建：

```bash
bash eng/dev/reuse.sh start
docker volume create netpress-mysql-tests-data
docker run -d --name netpress-mysql-tests --network netpress-tt5_default \
  --mount type=volume,source=netpress-mysql-tests-data,target=/var/lib/mysql \
  -e MYSQL_ROOT_PASSWORD=local-test -e 'MYSQL_ROOT_HOST=%' \
  -e MYSQL_INITDB_SKIP_TZINFO=1 mysql:8.4
```

数据库就绪后，进入 `bash eng/dev/reuse.sh shell`，在同步后的 `/lab/work` 运行测试。下例在本地 Docker 网络上使用 `SslMode=Disabled`。

```bash
mkdir -p /tmp/netpress-tests
TMPDIR=/tmp/netpress-tests NETPRESS_TEST_MYSQL='Server=netpress-mysql-tests;User=root;Password=local-test;SslMode=Disabled' \
  dotnet test --report-trx --results-directory artifacts/test-results
```

上例将 SQLite 临时测试库放在容器本地目录，构建产物与测试报告仍留在外置工作目录。PostgreSQL 集成测试也接受 `NETPRESS_TEST_POSTGRES` 外部连接并创建独立测试库。开发期间已有容器用 `docker start netpress-mysql-tests` 复用。开发结束、确认此测试数据不再需要时，执行 `docker rm -f netpress-mysql-tests`，再执行 `docker volume rm netpress-mysql-tests-data`，同时清理容器及其专用卷。

**端到端（`tests/NetPress.E2E.Tests`）**：用命令行装一个临时站点、真起一个宿主进程，再用 Playwright（Chromium 无头）跑后台主流程——登录、发文（区块编辑器）、审核评论、上传媒体、换主题、装插件包，并用 axe 扫仪表盘、内容列表、编辑页、媒体库、站点设置、主题设置（critical / serious 违例必须为 0）。跑之前要有两样东西：前端产物（区块编辑器与 toast 是脚本做的，先 `cd client && pnpm install && pnpm build`）和 Chromium：

```bash
pwsh artifacts/bin/NetPress.E2E.Tests/debug/playwright.ps1 install chromium
```

没有 PowerShell 7（`pwsh`）就用包里自带的 node 驱动，等效：

```bash
artifacts/bin/NetPress.E2E.Tests/debug/.playwright/node/win32_x64/node.exe artifacts/bin/NetPress.E2E.Tests/debug/.playwright/package/cli.js install chromium
```

```bash
NETPRESS_E2E=1 dotnet test tests/NetPress.E2E.Tests -- --report-trx --report-trx-filename e2e.trx
```

PowerShell 里是 `$env:NETPRESS_E2E = "1"`。测试工程会把宿主、命令行与示例插件一起构建出来，站点数据写在系统临时目录（跑完删掉，不进仓库），端口每次随机挑一个空闲的。不设 `NETPRESS_E2E` 时这些用例全部跳过。

**10 万条内容的查询基准（`tests/NetPress.Content.Tests`）**：`NETPRESS_BENCHMARK=1`。

测试输出不走控制台，要看明细就加 TRX 报告（落在仓库根 `TestResults/`）：

```bash
dotnet test tests/NetPress.Admin.Tests -- --report-trx --report-trx-filename admin.trx
```

## 写插件

从 WordPress 移植插件时，按[插件复刻与移植手册](docs/guide/wordpress-plugin-porting.md)勘察原版、确定范围并逐项验收。手册附有可复制的功能对照台账。

SDK 从 `1.0.0-preview.1` 起冻结公开 API（`src/NetPress.Sdk/PublicAPI.Shipped.txt`，改动即构建失败），插件只引用 `NetPress.Sdk`，用 `NetPress.Plugin.Sdk` 构建，用 `NetPress.Testing` 一行起站测试：

```bash
dotnet new netpress-plugin -n Acme.Events
dotnet test Acme.Events/tests/Acme.Events.Tests
```

示例插件在 `samples/`（钩子、带字段与 API 的内容类型、Liquid 过滤器与头部输出），都只依赖 SDK。

[Forms 联系表单示例](samples/Forms/README.md) 演示匿名防伪、字段校验、插件文档存储和固定管理员邮件通知，附打包安装与主题模板嵌入方式。

[Membership 会员示例](samples/Membership/README.md) 演示独立私有内容类型、只读会员角色和受限阅读入口，复用现有后台分配角色与编辑内容。

[SEO 增强示例](samples/SeoEnhancements/README.md) 允许管理员控制分类法站点地图，并给公开文章和页面添加面包屑结构化数据。三个示例的包各取一个版本放进同一目录，可以用 `pwsh -File eng/smoke-ecosystem-samples.ps1 -PackagesDirectory <包目录>` 在新站点验证从地址安装、启用及实际访问。

在 `client/` 执行 `pnpm check:sample-blocks` 可检查仓库手写的 `samples/*/wwwroot/admin/*-block.js` 区块编辑模块。`pnpm typecheck` 也包含这一步，按宿主的模块映射读取 SDK 类型。

主题继承示例见 [TwentyTwentyFiveChild](samples/TwentyTwentyFiveChild/README.md)：覆盖默认 Liquid 框架的页脚片段，其余模板与资源继承 Twenty Twenty-Five；附 ZIP 打包、上传与地址安装命令，并说明独立博客设计的覆盖范围。当前阶段状态和剩余计划见 [阶段 8 状态核对](docs/plan/42-ecosystem-phase8.html#status-20261102)。

装一个插件包（`dotnet pack` 出来的 nupkg，或配置了 `Plugins:Sources` 后按包 ID 从插件源取）：

```bash
dotnet run --project src/NetPress.Cli -- plugin install ./NetPress.Samples.HelloHooks.1.0.0.nupkg --enable
```

安装做哈希、NuGet 签名（`Plugins:RequireSignedPackages`、`Plugins:TrustedSigners`）与依赖审计（宿主版本、依赖、冲突、共享程序集副本、漏洞库），解包到数据目录的 `plugins/{id}/{version}/`；`Plugins:AllowRuntimeInstall=false` 是不可变部署模式。

插件扩展插件：被依赖方把契约放在单独的程序集里并在 `plugin.json` 的 `exports` 里列出；依赖方在 csproj 里写 `<PluginReference Include="netpress.samples.events" Version="1.0.0" />`（编译期只拿契约，不复制），在清单的 `dependencies` 里声明它，运行期契约类型来自被依赖插件的加载上下文。插件包的 ID 就是插件 ID。示例：`samples/Events`（导出 `NetPress.Samples.Events.Contracts`）与 `samples/EventReminders`。

插件可用 `ISiteSettings<T>` 存设置，用内容类型与字段存站点内容，或用 `AddDocumentStore<T>` 存 JSON 文档。使用 `AddPluginDbContext<TContext>` 自建表时，`PluginDbContext` 自动添加表前缀并使用独立迁移历史表。Shell 构建时在分布式锁内通过 `IPluginDatabase.MigrateAsync` 执行迁移，MySQL 会同步安装自建表的缓存失效触发器。跨库迁移可用 `PluginColumnTypes` 的 `Json()`、`Text()`、`Timestamp()` 和 `AddIdentity()`，在 PostgreSQL、SQLite、MySQL 上验证。

生命周期回调 `OnActivatedAsync`（首次带 `IsFirstActivation`）、`OnUpgradedAsync(from, to)`、`OnDeactivatingAsync`、`OnUninstallingAsync(deleteData)` 都会真的被调；`plugin disable` 遇到有插件依赖它会拒绝（`--with-dependents` 一并停用），`plugin uninstall --delete-data` 连文档、设置、激活状态一起删。

运维：`plugin updates --check` 查插件源上的新版本，`plugin update <id> [--version]` 装新包并切换（构建失败则站点不变），`plugin rollback <id>` 切回上一版本，`plugin auto-update <id> --on` 让定时检查（`Plugins:UpdateCheckInterval`）自动更新；反复出错的插件会被熔断停用（`Plugins:AutoSuspend`，更新后观察期内改为自动回滚），`plugin resume <id>` 恢复；`diagnostics` 与 `GET /api/v1/admin/diagnostics` 给出 Shell、钩子、注册表归属、加载器、故障与更新的全貌。多实例部署时安装的包存一份在数据库，其他节点自动同步；`Plugins:AllowRuntimeInstall=false` 是不可变部署，安装 / 卸载 / 更新 / 同步全部关闭。

## 仓库结构

| 目录 | 内容 |
| --- | --- |
| `src/NetPress.Sdk*` | 插件 SDK：钩子键、注册表接口、清单模型、源生成器与分析器。插件只引用这里 |
| `src/NetPress.Kernel`、`src/NetPress.Data*` | 宿主核心（Shell、钩子调度、插件加载）与数据层（EF Core，PostgreSQL / SQLite / MySQL） |
| `src/NetPress.{Content,Routing,Theming,Blocks,Identity,Media,Jobs,Api,Admin}` | 子系统，只通过 SDK 里的接口互相交流 |
| `src/NetPress.Host`、`src/NetPress.Cli` | 组合根：Web 宿主与命令行 |
| `src/NetPress.Testing` | 插件测试夹具（`ShellFixture.CreateSiteAsync(new TestSiteOptions(), plugins: [...])` 起完整站点），随 SDK 发布 |
| `modules/` | 内置模块，和第三方插件用同一套 SDK |
| `themes/` | 默认主题 Twenty Twenty-Five 与主题开发模板 |
| `build/NetPress.Plugin.Sdk` | 插件用的 MSBuild SDK |
| `templates/` | `dotnet new` 模板：`netpress-plugin`、`netpress-theme` |
| `samples/` | 示例插件：HelloHooks（文档存储）、Events（导出契约、自建表与迁移、生命周期回调）、EventReminders（依赖 Events）、ReadingTime、Forms（联系表单与邮件通知）、Membership（角色与私有内容）、SeoEnhancements（站点地图与面包屑）；示例子主题 TwentyTwentyFiveChild |
| `client/` | 前端工作区（区块编辑器、编辑器 SDK、后台脚本） |
| `tests/` | 架构、单元、快照、集成测试 |
| `docs/` | 技术方案与实施日志 |

依赖方向由 `tests/NetPress.Architecture.Tests` 锁住：插件和内置模块只能引用 `NetPress.Sdk`（和 `NetPress.Sdk.Data`）。

## 许可证

[Apache-2.0](LICENSE)。
