# SEO 增强示例

本插件只引用 SDK，通过 `SitemapHooks.IncludeTaxonomies` 和 `RenderHooks.Head` 扩展站点。与内置 `netpress.sitemaps`（站点地图）和 `netpress.seo`（SEO）一起启用即可观察完整效果；没有依赖内置模块程序集，也不会替代内置 Article / WebPage JSON-LD。

## 打包和安装

从仓库根目录执行：

```powershell
dotnet pack samples/SeoEnhancements/NetPress.Samples.SeoEnhancements.csproj -c Release -o artifacts/packages
$package = (Get-ChildItem artifacts/packages/netpress.samples.seoenhancements.*.nupkg | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
dotnet run --project src/NetPress.Cli -c Release -- --data-directory ./data plugin install $package --enable
```

`--data-directory`、数据库和插件目录须与目标宿主一致。也可在后台「插件 → 安装插件」上传生成的包并启用。

## 两个开关

后台「设置 → SEO 增强示例」的设置保存在 `netpress.samples.seoenhancements`，两个布尔字段默认均为 `true`，保存后后续请求即读取新值。

- **包含分类法站点地图**（`includeTaxonomies`）：允许内置地图索引列出公开分类法，分类法子地图也遵循同一设置。关闭后索引不再列出 `/sitemap-tax-category.xml`、`/sitemap-tax-tag.xml`，直接访问这些路径返回 404；文章和页面地图保留。此过滤器只收紧已有判定，其他插件已关闭时不会重新打开。
- **输出面包屑 JSON-LD**（`breadcrumbs`）：在公开且已发布的文章、页面单页追加一个 Schema.org `BreadcrumbList`，包含「站点首页 → 当前内容」两项，名称和绝对 URL 来自站点资料及固定链接路由。跳过密码保护内容、预览、首页、404 和归档；只输出名称与链接，不输出正文、摘要或作者资料。默认 JSON 编码器转义 HTML 敏感字符，避免标题中的 `</script>` 逃逸。

站点「阅读 → 对搜索引擎的可见性」优先：关闭后不输出面包屑，内置站点地图全部返回 404，示例开关不能重新开放。重新开启站点可见性后，仍遵循保存的两个开关。

停用示例插件会移除这两个钩子：内置分类法地图恢复默认，面包屑不再追加；设置保留，重新启用后继续生效。内置 SEO 的 Open Graph、Article / WebPage 等输出由其自身设置管理。
