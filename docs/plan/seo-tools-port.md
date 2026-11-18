# 站点 SEO · Yoast SEO 免费版对照

参考版本为 WordPress.org 的 [Yoast SEO 28.9](https://cn.wordpress.org/plugins/wordpress-seo/)。源码按 [28.9 标签](https://github.com/Yoast/wordpress-seo/tree/28.9) 与 [发行包](https://downloads.wordpress.org/plugin/wordpress-seo.28.9.zip) 双重核对。视觉以官方 [设置指南](https://yoast.com/help/configuration-guide-for-yoast-seo/)、[编辑器侧栏](https://yoast.com/help/optimize-your-content-with-yoast-seo-sidebar/) 和 [批量编辑器](https://yoast.com/help/yoast-seo-bulk-editor/) 为参考。现有 WordPress 对照站装有 Redirection，本插件的参考侧使用官方源码与图片。

| 项目 | 源码入口 | NetPress 目标与验收 |
| --- | --- | --- |
| SEO-01 总览、任务、提醒、首次配置 | `src/general/user-interface/general-page-integration.php`、`src/routes/first-time-configuration-route.php` | 现有文章和页面、阅读设置、配置状态产生真实任务和提醒。完成向导后设置可继续修改。 |
| SEO-02 站点设置 | `src/integrations/settings-integration.php`、`settings/routes/templates/` | 功能、站点身份与验证、首页、公开类型、公开分类、归档、面包屑、RSS、llms.txt。测试配置回读与各自的前台效果。 |
| SEO-03 内容编辑 | `components/fills/SidebarFill.js`、`components/modals/editorModals/`、`inc/class-wpseo-meta.php` | 文档 SEO 面板、即时分析、手机及桌面搜索预览、社交字段、Schema、基石内容、高级覆盖。沿用版本检查与编辑权限，测试草稿、发布、刷新、停用和重新启用。 |
| SEO-04 前台输出 | `src/presentations/`、`src/presenters/` | 单份 title、description、canonical、robots、OG/X 与 Schema 图。覆盖首页、文章、页面、分类、归档、搜索、404、保护内容、网站不可见和预览。 |
| SEO-05 索引与公开工具 | `inc/sitemaps/`、`src/integrations/front-end/robots-txt-integration.php`、`src/llms-txt/`、`src/routes/indexables-head-route.php` | 动态 sitemap、robots.txt、llms.txt 和 JSON 元数据。排除受保护及不可索引内容，保留 NetPress 链接兼容。 |
| SEO-06 Schema 与订阅 | `src/generators/schema/`、`src/integrations/blocks/`、`src/integrations/front-end/rss-footer-embed.php` | 链接到 WebSite、WebPage、发布者、Article 和面包屑的同一张图。FAQ、HowTo、可见面包屑，以及 RSS/Atom 前后文。 |
| SEO-07 工具 | `admin/pages/tools.php`、`src/bulk-editor/`、`admin/views/tool-import-export.php` | 可筛选、可回读的批量编辑。设置导入预览和导出。WordPress 文件迁移通过可验证的内容标识来匹配。robots.txt 保存后即时预览。 |

配置通过插件设置存储，逐内容和术语覆盖通过声明字段保存。公开输出直接读取当前状态，省去依赖 WordPress indexables 表和后台重建作业。后台沿用 NetPress 菜单、按钮、表单、卡片和表格。页面结构沿用原版任务流，界面采用 NetPress 自有视觉。

## 源码复核与宿主适配

- 主题通过 `RenderHooks.Metadata` 选定一个 SEO 生成器。内置 SEO 是后备处理器，`RenderHooks.Head` 继续为主题和第三方提供附加标签。单篇链接取固定链接路由器的结果，覆盖查询式链接。保护内容、未发布内容、预览及受限附件省略 canonical、社交及 Schema。
- 逐篇 SEO 数据随内容保存和修订，通过内容权限约束高级字段。停用期间保存正文时，保留此前存储的声明字段，并拒绝创建或更改当前未登记的字段。重新启用即可重新读取数据。
- 面包屑可见输出由区块和 `{% seo_breadcrumbs %}` 主题标签控制。Schema 的 `BreadcrumbList` 独立生成。OG 与 X 独立开关，关闭 OG 后 X 使用搜索元数据。站点不可见时发现文件和索引遵守阅读设置。
- 站点地图保留 `/sitemap.xml`，同时提供 `/sitemap_index.xml` 和分页子地图。`robots.txt` 与 `llms.txt` 使用站点路由生成，站点设置无须改动 Apache 文件。RSS 和 Atom 共用安全模板，保护条目跳过模板变换。
- 导入预览绑定来源内容和目标版本。支持本插件设置 JSON、Yoast INI 已映射键及 WordPress WXR 中可按类型和别名精确匹配的文章元数据。批量和导入写入保留正文、模板、排序和现有权限，逐行报告冲突。

## 保留差异

| 原版能力 | NetPress 对应方式与范围 |
| --- | --- |
| 内置分析、后台评分与编辑器入口 | 文档设置内提供中英文规则提示、搜索预览与社交字段。总览统计焦点词是否同时出现在标题和描述。局部规则与原版多语言词形、评分和可读性总览有差异。文章发布沿用 NetPress 保存流程，插件面板位于文档设置。 |
| SEO 数据优化与提醒 | 直接读已保存数据，首次配置检查站点可见性、代表和社交资料。任务和提醒使用本站状态。Site Kit 排行、账户跟踪和原版任务库依赖外部或商业产品。 |
| JSON API 与插件迁移 | Head API 读公开、免密码内容。WXR 迁入已存在的内容元数据。任意 WordPress 站点路由、WP REST/Abilities、其他插件的实时数据库迁移及 PHP 扩展保留为宿主差异。 |
| 抓取控制 | 提供动态 robots.txt、搜索订阅关闭、分页索引、自定义归档索引与附件页开关。WordPress 专有重写、短链接输出、`.htaccess` 编辑和商业爬虫控制依赖各自宿主或商业产品。 |
| Schema 区块与媒体 | FAQ 与 How-to 支持纯文本条目和专用字段。How-to 的图片与时长、WordPress 专用短代码和 PHP 主题入口存在差异。手选 llms.txt 页面初始列表最多读取 200 个标题。 |
| Premium、独立扩展和外部服务 | AI、重定向管理、关键词跟踪、付费 Schema 聚合、WooCommerce、新闻、视频与本地商家扩展保留各自产品边界。NetPress 已有独立 Redirection 插件。 |

## 浏览器与源码验收 · 2026-11-18

- 简体中文预览站在 [5638](http://127.0.0.1:5638/admin/seo)，英语预览站在 [5639](http://127.0.0.1:5639/admin/seo)。使用 .NET SDK 10.0.402 构建 NetPress 和 SDK，通过 CLI 安装并启用站点 SEO。以同一插件 ID 再次安装时，CLI 确认覆盖及保持启用。
- 后台用真实 Chrome 在中英文 1440、390、320 px 检查九页的 102 个页面状态和六项交互。实际检查下拉文字、按钮、导入预览和批量编辑表格。320 px 的真实数据表可独立横向滚动，页面宽度保持 320 px。编辑器四组检查覆盖实时分析、移动与桌面预览、社交图片、键盘回焦、保存草稿、重开、发布和窄屏更新。匿名页面的标题、描述、canonical、robots、Open Graph 和 X 均与保存值一致。
- 复核发现的修正包括中文资源未随脚本交付、窄屏筛选截字、隐藏社交图片未加载、预览计数占位符、批量写入拒绝初始版本 0、管理页引用未发布的编辑器 SDK API，以及增强导航卸载时删除宿主上下文。最终包另外验证设置导入固定标题翻译、WXR 原文标题和挂载点复用。
- HTTP 回归完成 21 项请求，覆盖设置版本和输入校验、匿名元数据与 Schema、批量写入与冲突、WXR 预览绑定与应用、robots.txt、站点地图和 RSS。SEO 集成场景在 Debug 和 Release 各通过，架构依赖与打包检查 60 项通过，生成的钩子参考与翻译模板定向检查三项通过。编辑器 1134 项测试、类型检查、ESLint 和构建通过。
- 独立副本的插件与整仓 Release、Debug 构建为零警告，`dotnet format --verify-no-changes --no-restore` 返回成功。整仓验证副本补入已有未提交的 Redirection SDK 契约。全量运行在每个配置发现 975 项，Release 通过 886 项、失败 15 项、跳过 74 项，Debug 通过 880 项、失败 21 项、跳过 74 项。生成物差异已修复并单独复验。样例架构目录、站点配置、媒体、主题、文件监视和数据库夹具测试的失败仍待核对。全仓测试门禁尚未闭合。
- 安装包位于 `artifacts/seo-tools-qa/netpress.seo-tools.1.0.0-preview.0.763.nupkg`。SHA-256 为 `058306788d2d506879d38678016b39faaa8f3ce7dc70d9aa0671f55a6b5d51eb`，校验了程序集和全部 14 项网页及语言资源。浏览器与 HTTP 机器结果同放 `artifacts/seo-tools-qa/`。
