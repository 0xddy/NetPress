# Twenty Twenty-Five for NetPress

NetPress 的默认主题，主题 ID 为 `twentytwentyfive`，移植基线是 WordPress Twenty Twenty-Five 1.5。页面由 Liquid 框架和 NetPress 原生区块树渲染，复用现有主题设置、区域编辑器、样板与模板覆盖功能。此移植不提供 WordPress 整站编辑器（FSE），也不运行原主题的 PHP。

## 启用与旧站升级

新安装使用此主题。升级程序不会自动替已安装站点改主题，也不会把 Aurora 的设置、模板覆盖或区域内容改写成新主题的数据。

旧站先备份数据库、站点数据目录和自定义主题文件，保留旧子主题副本。部署新版后，使用与宿主相同的数据库配置和数据目录显式切换。以下命令从仓库根目录执行，`./data` 应换成本站实际目录：

```sh
dotnet run --project src/NetPress.Cli -- --data-directory ./data theme list
dotnet run --project src/NetPress.Cli -- --data-directory ./data theme use twentytwentyfive
```

已安装命令行工具时，对应命令是 `netpress --data-directory ./data theme use twentytwentyfive`。也可在后台「外观 → 主题」启用。切换会先校验主题要求并构建候选运行时，成功后保存站点描述；旧主题定制需要按新主题结构另行调整。

## 布局与区域

在 `/admin/themes/twentytwentyfive/settings` 调整主题选项：

| 选项 | 可选值 | 默认值 |
| --- | --- | --- |
| `blogLayout` 博客布局 | `default`、`text`、`photo`、`news`、`news-grid`、`news-sidebar`、`vertical` | `default` |
| `articleLayout` 文章布局 | `default`、`left`、`offset` | `default` |
| `headerStyle` 页眉样式 | `header`、`header-large-title`、`vertical-header` | `header` |
| `footerStyle` 页脚样式 | `footer`、`footer-columns`、`footer-newsletter` | `footer` |
| `showSidebar` 默认文章显示侧栏 | `true`、`false` | `false` |

默认页面框架 `layouts/base.liquid` 调用页眉和页脚 Liquid 片段，再由片段引用同名原生区域。后台「外观 → 区域」可编辑 `header`、`header-large-title`、`vertical-header`、`footer`、`footer-columns`、`footer-newsletter`、`sidebar` 共七个区域；只有页面实际引用的区域会显示。保存内容存入本站数据库，恢复默认后重新使用主题提供的区块树。

完整博客设计使用 `layouts/document.liquid`，其页眉、正文与页脚已展开在对应设计的独立区块树中。它们不引用默认框架的共享页眉页脚区域，因此更改 `headerStyle`、`footerStyle` 或共享区域不会同步修改这些设计。`articleLayout` 的 `left`、`offset` 优先于博客布局选择单篇设计；`default` 则随博客布局选择。页面自定义模板还提供无标题页面、摄影博客页面与纵向页眉页面。

菜单位置为 `primary` 和 `footer`。完整设计中的导航区块也可能自带演示链接，使用前应检查并改成本站内容。

```sh
dotnet run --project src/NetPress.Cli -- theme option set --theme twentytwentyfive --name blogLayout --value photo
dotnet run --project src/NetPress.Cli -- theme region set --theme twentytwentyfive --region footer --text "欢迎光临"
dotnet run --project src/NetPress.Cli -- theme region reset --theme twentytwentyfive --region footer
```

区域命令修改的是共享区域；上例中的摄影博客设计仍使用自己的展开副本。需要默认框架的共享页眉页脚时，将 `blogLayout`、`articleLayout` 设为 `default`，页面使用默认模板。原设计中的英语标题、段落、按钮和导航是可编辑示例内容，不会随后台语言自动翻译。

## 风格与样板

`styles/` 提供 23 个可选风格：8 个整体风格、8 个配色风格、7 个字体风格。现有主题设置一次保存一个变体 ID；选择另一项会替换之前的选择，不支持把任意整体、配色和字体变体叠加组合。用户全局样式仍是独立的覆盖层。

```sh
dotnet run --project src/NetPress.Cli -- theme variation list --theme twentytwentyfive
dotnet run --project src/NetPress.Cli -- theme variation use --theme twentytwentyfive --id global-08-midnight
# 不带 --id，恢复默认风格
dotnet run --project src/NetPress.Cli -- theme variation use --theme twentytwentyfive
```

原版 98 个图案转换为 `patterns/` 下的区块树，另外保留 7 个部件与 8 个模板的设计树。允许插入的图案出现在区块编辑器的样板列表中，例如 `Hero, full width image`。插入后成为当前内容的区块副本，后续修改主题源图案不会同步改写已保存的正文。

原版 `functions.php` 声明的九种文章形式使用现有 `postFormats` 清单登记；对勾列表使用现有区块样式和 CSS。原版 PHP 不在服务器执行。通过 CLI 修改风格或布局后，运行中的宿主需要重新加载才能读取该进程外的修改；需要即时预览时可在后台主题设置中保存。

需要隔离演示数据时，在仓库根目录运行 `eng/theme-port/demo.ps1 -DataDirectory <尚不存在的目录> -AdminPassword <演示管理员密码>`，再将宿主的 `DataDirectory` 指向该目录；默认地址为 `http://127.0.0.1:5097`，管理员为 `demo`。脚本创建三篇中文文章、特色图片、关于页面与图案展示页，不修改已有站点。

`binding-format` 依赖原版 PHP 注册的格式绑定数据源，本移植保留其文件和 `upstream` 溯源信息，但将其从插入器隐藏；不把空绑定当成可用功能。其他原本隐藏的图案也保留各自的插入器设置。

## 文件、素材与子主题

- `theme.json`：清单、设置、令牌、区块样式、区域默认内容和页面模板声明。
- `templates/`、`layouts/`、`parts/`：Liquid 页面选择与框架。
- `patterns/`：原生区块设计；`styles/`：可选风格。
- `assets/fonts/`：9 个字体族、44 份字体文件；`assets/images/`：36 张原版图片。
- [UPSTREAM.txt](UPSTREAM.txt)、[upstream-manifest.json](upstream-manifest.json)：原版说明、素材出处与文件哈希。

插入正文的图案素材使用稳定地址，例如 `/_themes/twentytwentyfive/current/images/northern-buttercups-flowers.webp`。`current` 解析该主题现有的有效版本，不固定安装包哈希；仅切换到别的主题后，只要此主题文件仍在，原素材仍可访问。它不是媒体库副本，卸载或移除主题后不保证素材可用；需要独立保留的素材应上传到媒体库并替换正文引用。主题 CSS、脚本仍使用运行时生成的版本化资源地址。

个性化文件覆盖可参考 [TwentyTwentyFiveChild](../../samples/TwentyTwentyFiveChild/README.md)。主题没有程序集；原版 PHP 只作为移植输入，部署时不执行。

## 许可证

主题沿用 GPLv2 或更新版本，许可证正文见 [COPYING](COPYING)。字体使用各自的 SIL Open Font License 1.1，图片保留原版注明的 CC0／公有领域来源；逐项署名与许可说明见 [UPSTREAM.txt](UPSTREAM.txt)。再分发时一并保留这些说明。
