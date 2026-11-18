# Total Cache

NetPress 的匿名页面缓存插件。这个开发版本使用进程内存储，支持首页和已发布内容详情。首次安装后页面缓存默认关闭。

在后台的「性能 → 常规设置」启用页面缓存，可设置 1 至 86400 秒的有效期，默认为 3600 秒。「性能仪表盘」提供当前状态和本站页面缓存清理。设置和清理分别使用 `total-cache:manage` 和 `total-cache:purge` 能力。

内容变更和手动清理会使旧输出失效。登录、带 Cookie 或查询串的访问继续走正常渲染。停用插件会移除其策略、后台入口及管理 API，重新启用会读取此前保存的设置。

插件依赖含 `IPublicPageCachePolicy` 和公开页面版本跟踪的宿主。SQLite、PostgreSQL 和 MySQL 站点应先完成宿主迁移。首批实现和 W3 Total Cache 2.11.0 的逐项对照见仓库中的 `docs/plan/total-cache-reference.html`。
