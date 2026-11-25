# 多域名默认跟随请求 Host、设置弹窗修复与工程参数整理 · 2026-11-25

- **核心改动**：
  - **多域名模式默认跟随请求 Host**（基线 `c77e5a9` + 本批收尾）：`GeneralSettings.UrlFromRequest` 默认 `true`，新增 `ISiteInfo.Current.ForPublic()` / `PublicUrl` / `PublicAbsolute(path)`，覆盖主题 `site.url`、站点标题/Logo 主页相对链接 `/`、SEO（`canonical` / `og:url`）、站点地图、Feed、公开站点 API 及页面/TurboCache 缓存键；同步将多域名与缓存键契约写入 [AGENTS.md](../../AGENTS.md) 与 [15-plugins.html](../design/15-plugins.html)。
  - **后台「常规选项」多域名 `?` 弹窗与开关简化**：在 `client/npui/src/behaviors/anchor.ts` 为 `[popover][data-np-anchor][data-np-hover]` 增加通用悬浮打开与点击固定行为，修正弹窗 ID 碰撞（`np-site-url-mode-help`）；按方案 A 彻底移除冗余的 `NetPress:Site:UrlFromRequest` 启动配置覆盖、`UrlFromRequestLocked` 与 `SiteOptions`，仅保留后台开关与精简后的反代安全提示（含 Docker HTTPS 反代的 `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` 提示）。
  - **测试、编译与 CI 参数整理**：在 `Directory.Packages.props` 清理 15 个未引用的 `PackageVersion` 条目；在 `tests/NetPress.Content.Tests/ContentQueryDatabase.cs` 统一 `CreateForEngineAsync` / `CreateOptionalPostgreSqlAsync` 夹具接口；在 `.github/workflows/ci.yml` 补充 `concurrency`、`frontend → dotnet` 构建产物复用（修正 `build` 先于 `typecheck`）、PostgreSQL 服务容器、`--max-parallel-test-modules 1` 与容器冒烟 `Host__ExposeStatusPage=true`；精简重写 [README.md](../../README.md)。
- **5518 预览站**：已使用 `-p:MinVerVersionOverride=1.0.0-preview.0.822.33` 更新 `/opt/netpress-runtimes/turbocache-work/` 宿主、CLI 与 `netpress.turbo-cache 1.0.0-preview.0.822.33`（保留 `ObjectCache:Provider = core.redis`），`/health` 返回 `Healthy`。
- **完整门禁结果**：`pnpm --dir client lint && pnpm --dir client build && pnpm --dir client typecheck`、`dotnet restore && dotnet format --verify-no-changes --no-restore && dotnet build -c Release --no-restore`、`db-exec` 三库全量 `dotnet test -c Release --no-build --max-parallel-test-modules 1 --report-trx` 与整库 `dotnet pack -c Release --no-restore`（47 个包）均零警告零错误通过；已在 `main` 分支提交。

# NetPress Pre-Shell 极速引擎与原生 TurboCache 插件重构 · 2026-11-25

- **源码与部署状态**：基于 `main`（基线提交 `67c3a395a8`，本批已完成验收并准备提交至 `main`，未推送）；`5518` 实站（`/lab/sites/tt5`）已升级并运行 `/opt/netpress-runtimes/turbocache-work/` 宿主、CLI 与主题（保留部署前数据库备份于 `/lab/sites/tt5/backups/before-turbocache-*`），已停用并卸载旧移植插件 `netpress.total-cache`，安装并启用原生重构包 `netpress.turbo-cache`（`1.0.0-preview.0.822.28`，重打包 SHA-256 `c9f7b35601ce443871ef81df1e6284351d07dbe28f3e2e3c47816f80ac314e5d`）。
- **核心改动**：
  - **基座 Pre-Shell L0 与写入感知**（`Sdk` / `Kernel` / `Data` / `Theming` / `Host`）：新增 `IFastPageCache` / `IPublicOutputRevision` / `IPublicPageWarmer` 与 `EarlyHints` 契约并在 `PublicAPI.Unshipped.txt` 登记；`ShellMiddleware` 在 `shell.CreateScope()` 之前通过 L0 预压缩零拷贝与 Single-Flight 闸门直出；`NetPressDbContext` 与 `PluginDatabase` 接入本地库写感知拦截器；`DiskPageOutputCacheStore` 引入 `_tagIndex` 实现 $O(1)$ 标签淘汰；`FluidPageRenderer` / `PublicPageCache` 桥接 L0 与 `Link` Early Hints（静态模板预览跳过自动聚焦与 404 控制台噪音）；Kestrel 关闭 `Server` 响应头。
  - **弃用 TotalCache，重构原生 `plugins/TurboCache`**：移除 `plugins/TotalCache`、`TotalCacheScenarioTests.cs` 及不再使用的云存储/FTP 包引用；新建 `TurboCache`（`Safe` / `Balanced` 默认开启 / `Extreme` 三档预设，L0 Brotli/Gzip 预压缩直出与 304 ETag、Single-Flight 并发合并、真实 SWR 异步局部预热、Editorial SWR 退避、Speculation Rules 与 Auto-LCP、`CSS/JS/HTML` 压缩、WebP/AVIF 协商、轻量 CDN 改写，以及 3 标签持久化面板管理台 `/admin/turbo-cache`；已移除冗余技术宣传副标题并同步重打包）。
  - **后台 UI 巡检与交互体验修复**：
    - 修复媒体选择器「特色图片」弹窗切换「上传文件 / 媒体库」标签时盒模型高度与边框变化引起的抖动、重排与 `125%` 缩放偏移，改用 `.is-hidden` + `inert` + `contain: layout style paint` 保持面板布局并保留滚动位置（`client/npui/src/components/picker.css`、`client/npui/src/behaviors/media-picker.ts`）；
    - 完成全管理后台 ~40 页黑盒点击巡检并批量修复 `QA-01` ~ `QA-05`：固定区块编辑器偏好设置弹窗桌面端高度（`preferences.css`）、`/admin/users/new` 自动生成密码不再误触 `data-np-dirty` 离开确认（`password-field.ts`）、模板目录预览沙盒清零 `autofocus`/404 控制台报错（`FluidPageRenderer.cs`）、TurboCache 切换标签改为持久化 `tabpanel` + 方向键键盘导航并保留未保存表单（`turbo-cache.js` / `turbo-cache.css`）、全后台标签页控件统一添加 `user-select: none`；同步重新提取 `netpress.pot`。
- **验证证据**：
  - **前端门禁**：`pnpm --dir client lint && pnpm --dir client build && pnpm --dir client typecheck` 零错误通过；
  - **格式与编译**：`dotnet format --verify-no-changes --no-restore` 与 `dotnet build -c Release --no-restore` 零警告零错误通过；
  - **后端、三库与 E2E 测试**：最终改动后 `db-exec` 执行 `dotnet test -c Release --no-build --max-parallel-test-modules 1` 全套 7 个项目共 `404` 项（`393` 通过、`0` 失败、`11` 门控 E2E 跳过），`NETPRESS_E2E=1` Playwright 套件 `11 / 11` 通过（包含 `TurboCacheScenarioTests` 与 `I18nExtractTests`）；
  - **Playwright UI 与视觉巡检修复**：在 `5518` 前台及隔离站点完成多轮 Chromium 实机验证（媒体选择器 `0px` 偏移 / `clickMs 0–0.1 ms`、`QA-01`~`QA-05` 零控制台与 HTTP `>=400` 报错，含 13 张 TurboCache 全页截图 [turbocache-visual-e2e](../../artifacts/turbocache-visual-e2e/)），重新发布 5518 宿主并确认 `/health` = `200 Healthy`；
  - **实站压测与响应验证**（`netpress-tt5-dev-1` 内测，`Accept-Encoding: br, gzip`）：5518 首页 `c=16, n=400` 由重构前 `692.2 RPS`（p50 `12.60 ms`）提升至 `6,033.6 RPS`（p50 `0.66 ms`），`c=32, n=2000` 达 `14,660.2 RPS`（p50 `0.62 ms`），`304 Not Modified` 达 `30,483.7 RPS`（p50 `0.36 ms`），对比同容器 `WordPress 7.1.3`（`c=8, n=80`：`315.1 RPS`，p50 `22.68 ms`）；5518 首页稳定返回 `X-Turbo-Cache: HIT-L0; br`、`Cache-Status: NetPress; hit` 及 `Link` Early Hints。

# 全模块审查整改与 E2E UI 对照巡检 · 2026-11-25

- **源码提交与部署基线**：代码提交 `67c3a395a8`（`main` 分支，未推送）；`5518` 实站已升级并启动 `1.0.0-preview.0.822.27` 宿主、CLI 与主题至容器目录 `/opt/netpress-runtimes/e2e-audit-67c3a395a8/`（保留原 `ObjectCache:Provider = core.redis` 开发配置），同步升级实站已安装的 `netpress.query-monitor`、`netpress.redirection` 与 `netpress.total-cache` 插件包至 `1.0.0-preview.0.822.27`。部署前数据库备份位于容器 `/lab/sites/tt5/backups/before-e2e-audit-67c3a395a8/`。
- **完成内容**：
  - 完成内核基座、主题与插件三轮结构性审查、过度防御代码清理及 `starter` 主题 `base.liquid` 错误标签修复。
  - 搭建隔离 Playwright 双端（`1440×900` 桌面 + `390×844` 手机）全模块 UI 巡检，并启动 `WordPress 7.1.3 / Twenty Twenty-Five 1.5`（`8096`）实机对照：明确排除 5 项 WP 原生一致行为，集中修复并验收全部 14 组确认问题（评论/媒体/插件/个人令牌表格手机折叠与三角按钮防重叠、编辑用户与安装插件上传窄屏溢出、个人访问令牌明文框截断、站点编辑器筛选浮层隐藏与右对齐、样板分页条遮挡、沙盒预览 `iframe` 脚本拦截噪音清零、`CustomRequest` 404 正文类、双主题前台 `/account/login` 与 `/account/register` 样式、手机端顶栏 8 图标排布与命令面板聚焦样式、仪表盘逗号空格/页脚叠词/「登录状态」错别字、应用列表标题与 ClientId 列宽、编辑评论行内「编辑」间距、`netpress content create --author` 以及 Query Monitor 手机前台悬浮按钮紧凑化）。
- **验证证据**：
  - 前端门禁（`/lab/work`）：`pnpm --dir client lint && pnpm --dir client build && pnpm --dir client typecheck` 零错误通过；
  - 后端与集成测试：`dotnet format --verify-no-changes --no-restore` 与 `dotnet build -c Release --no-restore` 零警告零错误通过；`db-exec` 三库全量测试 `405` 项（`394` 通过、`0` 失败、`11` 门控 E2E 跳过），`NETPRESS_E2E=1` 套件 `11 / 11` 通过；
  - 隔离双端 UI 复验（Batch 1/2/4/5/6）零脚本报错、零文档级横向溢出、沙盒预览控制台拦截报错由 `66+34` 降至 `0`；完整台账存于会话归档 `e2e-ui-audit-ledger.md` 与 `artifacts/e2e-ui-audit/batch-{1..6}/report.json`。

# 后台写入与公开缓存失效 · 2026-11-23

- 5518 已部署 NetPress 和 Redirection `1.0.0-preview.0.837`，源码提交为 `0843f34`。页面缓存、公开 REST 缓存和共享对象缓存均使用 Redis。部署前数据库备份保存在开发容器的 `/operational-cache-5518-20261123/pre-deploy.*` 下，原 Redirection 包可通过 CLI 回滚。
- 登录失败计数、认证凭据、审计快照、经典编辑器访问记录和 Redirection 的私有 RSS 令牌及 URL 快照已从相关公开缓存版本跟踪中排除。重定向任务重放时跳过未变化的托管规则和快照。普通插件文档、作者公开资料及真实路由改动继续参与缓存失效。
- 实站复验登录审计、登录失败计数、令牌创建与使用及吊销、无到期内容的定时任务和重定向任务重放。首页和公开 REST 列表在写入后的首次访问均命中。发布、改链接、改标题和永久删除后首次访问取得新结果，重复访问命中。经典编辑器访问、RSS 令牌初始化和 URL 快照重建在隔离副本验证。全程未手动清缓存，临时文章和规则已清理。
- 主管负责版本触发器、集成验证和部署。独立探查分别核对认证及任务写入、插件及设置写入。插件任务交付 Redirection 幂等修改和重放场景。Debug 和 Release 各通过 969 项并按条件跳过 105 项，新缓存用例在 SQLite、MySQL 和 PostgreSQL 均通过。记录位于 `artifacts/operational-cache-5518-20261123/`。

# 插件列表默认隐藏内置模块 · 2026-11-20

- 「全部」「已启用」「已停用」及其他日常筛选按随附、已安装及开发目录中的插件计算行数和计数。内置模块集中在现有「内置」筛选，搜索只查当前筛选中的条目。随附的 Redis、Memcached 仍在「全部」中。[插件列表规格](35-admin-pages-spec.html)
- NetPress `1.0.0-preview.0.822` 已更新到 5518。隔离站和实站均看到 5 个插件和 12 个内置模块，实站在 1440、390 像素视口切换成功。菜单、评论和文章与页面模块仍处于启用状态。实站记录在 `/Volumes/NetPress-TotalCache/plugin-list-822/deployment/verification.json`。
- 主管负责服务端筛选、经典编辑器测试夹具、最终发布和实站验证。独立任务分别交付后台与浏览器回归、构建与完整门禁。
- Debug 和 Release 整库构建均为零警告。两种配置各有 997 项通过，57 项条件跳过，0 项失败，包含各 6 项 Chromium 实测。改动文件格式检查通过，整库仍报告 `SeoLinkOrderTests.cs` 首行既有的导入排序问题。报告在 `/Volumes/NetPress-TotalCache/plugin-list-822/test-results/verification.json`。

# Total Cache 菜单与缓存连接标签 · 2026-11-20

- 独立安装的 Total Cache 插件以自己的名称显示在后台一级菜单。提交 `2168310` 对应插件包 `1.0.0-preview.0.820`。5518 已启用该包，桌面和手机菜单均为单行。
- 5518 的基座及随附缓存适配器已更新至 `1.0.0-preview.0.821`。「设置 → 缓存连接」以标签展示已安装的适配器。Redis 表单读到已保存的端口 `26379`。Memcached 标签显示启用提示。第三方插件可通过清单声明停用时显示的标签。[设置分组契约](../design/19-admin-api.html#shared-settings-groups)
- 主管负责通用清单、权限与路由、菜单、实站和发布。独立任务分别交付双语资源与文档、HTTP 权限场景、整库构建与回归。隔离站在同一版本验证了两种适配器的全部四种启停组合。5518 在 1440 和 390 像素视口验证了标签来回切换，停用标签没有挂载插件模块或请求其 API。实站记录在 `/Volumes/NetPress-TotalCache/cache-tabs-821/deployment/verification.json`。
- Debug 和 Release 整库构建均为零警告。每种配置在默认套件及四项浏览器实测中合计 995 项通过，59 项条件跳过，0 项失败。改动文件的格式检查通过，整库仍报告 `SeoLinkOrderTests.cs` 首行既有的导入排序问题。测试汇总在 `/Volumes/NetPress-TotalCache/cache-tabs-821/test-results/verification.json`。

# 缓存连接设置与可选 Memcached 适配器 · 2026-11-20

- 本批从 `9ea316b` 接续，在当前共享工作区完成。后台「设置 → 缓存连接」由启用插件登记生成。只有一个有权访问的连接时直接显示表单，多个连接按标签展示。旧 Redis 书签以及插件列表和详情页的设置链接会进入对应表单。[后台扩展契约](../design/19-admin-api.html#shared-settings-groups)
- 基座提供具名对象缓存和输出存储。Redis、Memcached 插件独立维护连接、权限和读写测试。「启用」让当前连接供已选用它的缓存功能使用。缓存对象的选择、页面策略、失效和预热由业务插件决定。Memcached 作为可选随附插件分发，保留 `core.memcached`、`memcached` 及原部署连接配置；启用该适配器后可在后台覆盖部署配置。[对象缓存扩展](../design/21-object-cache.html) · [Memcached 配置](../../plugins/MemcachedCache/README.md)
- 主管负责 SDK 分组、菜单与路由、站点标识、集成回归及发布。三个独立任务分别负责插件表单、Memcached 存储及打包、双节点与浏览器验收。预览站沿用 5518 和现有 Redis `host.docker.internal:26379`。Redis 和 Total Cache 均升级为 `1.0.0-preview.0.819`，Memcached 在预览站默认停用。现有对象缓存选用 `core.redis`，页面缓存保持关闭。
- 正式安装包在隔离的两台宿主、同一 PostgreSQL 站点、真实 Redis 与 Memcached 1.6.45 上通过 132 次 HTTP 操作。已验证无提供方、单表单、双标签、权限筛选、候选测试隔离、分别保存与删除、跨节点对象和页面命中、清理、断线回源及恢复。Memcached 断线时清理返回 503，Redis 仍可服务。桌面和 390 像素宽的中文界面截图、请求记录及清理证明位于 `/Volumes/NetPress-TotalCache/cache-connections/acceptance/run.cbrTaNxh/`。

- 在站点副本升级成功后更新现有容器。最终宿主与 CLI 目录为 `/opt/netpress-runtimes/cache-connections-819-2fcd250b1613/`。实站 Chromium 确认单入口、单 Redis 表单、只请求一次 Redis 设置，旧书签重定向到 Redis 标签。实际连接测试成功，临时令牌已撤销。部署前备份位于容器 `/lab/sites/tt5/backups/before-cache-connections-819.hx9Wtem2/`，宿主归档、47 个安装包和验收记录位于外置目录 `/Volumes/NetPress-TotalCache/cache-connections/`。
- Release 和 Debug 构建均为零警告。按配置汇总后各 1,049 项通过、4 项条件跳过、0 失败，其中 Chromium 各 59 项全部通过。三个性能基准和独立 S3 验收按原条件跳过。Release 的后台回焦、拖拽及重定向场景在相同产物上串行复验通过。CLI 重新生成原文清单后复验通过，另用程序集内的源文件校验和核对了两个配置的改动源码，重编受旧增量缓存影响的测试产物并复跑。改动文件格式检查通过，整库格式检查仍报告既有的 `SeoLinkOrderTests.cs` 导入排序。最终报告在 `cache-connections/test-results/verification.json` 和 `cache-connections/browser-accounting.json`。本批以本地标签 `v1.0.0-preview.0.819` 对应源码。

# 可选 Redis 对象缓存与页面缓存 · 2026-11-20

- 直接在当前共享工作区开发，基座起点为 `2e7ef39`。主管负责通用提供方登记、缓存路由、Redis 适配器、Total Cache 接线与部署。独立任务分别负责随附插件的发现和打包、双语管理页和凭据设置、双节点及浏览器验收。Redis ACL 与 TLS 在单独的临时站点复验。
- 官方插件 `netpress.redis-cache` 随宿主和 CLI 分发，站点可以独立启停或用安装包升级。主题与插件沿用 `IGroupedObjectCache`，第三方提供方可登记具名的 `IDistributedCache` 或 `IOutputCacheStore`。Total Cache 负责选用存储、组策略与清理。Redis 的服务器、ACL 和 TLS 在「设置 → Redis 缓存」管理。[SDK 设计](../design/21-object-cache.html) · [插件配置和多节点条件](../../plugins/RedisCache/README.md)
- 冻结版本 `1.0.0-preview.0.818` 在两个宿主、共享 PostgreSQL 和真实 Redis 上完成 151 次 HTTP 请求。对象回源次数依次为 1、0、1、0，页面依次为 MISS、HIT、MISS、HIT。断开缓存网络后两节点继续回源，清理返回 503。恢复后清理返回 204，宿主进程无需重启。未保存的候选配置独立于正在服务的连接。另用命名 ACL、匹配的 TLS 证书、错误密码、错误主机名与不受信任的 CA 验证连接测试。外置证据目录为 `redis-provider/acceptance/run.103Frszt` 和 `redis-provider/acl-tls`。
- Debug 和 Release 整库构建零警告，打包 46 个。两种配置各 1,044 项通过、5 项条件跳过、0 失败，包含各 59 个浏览器场景。浏览器夹具补齐静态资源与 Chrome 路径，并对超时及剪贴板场景串行复验。真实数据库复用 MySQL 和 PostgreSQL。改动文件格式检查通过，整库检查报告原有 `SeoLinkOrderTests.cs` 的导入排序。按项目与配置汇总的结果在 `redis-provider/test-results/verification.json`。
- 现有 5518 站点先用数据库副本演练，再备份并升级宿主、CLI 和 Total Cache，启用随附的 Redis Cache。通过站点管理 API 测试并保存已选的本机开发 Redis，容器内为 `host.docker.internal:26379`。对象缓存为 `core.redis / available`，页面缓存保留原有的关闭设置。两个正式插件包的 SHA-256 在 `redis-provider/packages.sha256`，站点验证在 `redis-provider/deployment/live.log`。
- 交付时合入共享基座后台导航提交 `3758a91`。同版宿主重新发布，70 条后台静态资源端点通过校验，两个插件包的 SHA-256 一致。9 项导航测试通过，Chromium 在 Total Cache 和 Redis 设置间三次切换均能操作新页面、测试连接并重新读取设置。5518 重启后再次核对公开响应、实际 JS、Redis 读写测试与缓存状态。最终证据在 `redis-provider/deployment/final-rollout.log` 和 `redis-provider/latest-ui/enhanced-navigation/result.json`。

# 基座具名媒体存储 · 2026-11-20

- 在当前共享工作区开发。Shell 按名称注册 `IFileStore`，`IFileStoreResolver` 提供默认实例与按名解析。`Media:Storage` 选择后续写入的默认项。原件、派生图、动画伴生文件、音频封面与新上传的字体按各自文件记录路由。沿用现有媒体存储字段与通用钩子。[注册与部署](../design/20-crosscutting.html#media-storage-extension)
- 主管负责 SDK、注册校验、媒体和字体集成、打包及回归。独立任务负责路由与 Shell 勘察、单站点场景测试、文档和安装包实测。候选 Shell 无法解析默认存储或包含重名时保持原 Shell。安全模式可进入恢复界面，涉及缺失存储的写入会报错。
- `1.0.0-preview.0.817` Host、CLI 和 SDK 用独立包 `fixture.media` `0.1.0` 实测，插件包 SHA-256 `71c15b12ad33da2eeba399cea227ff8817e47436039a3d89e2539eca188e34bb`。固定容器的隔离站口 5525 三次启动，默认项 `local → fixture.media → local`。上传否决返回 422，成功上传返回 201 并触发钩子。核对原件、150×150 缩略图及后端实际字节。切回后编辑、还原及删除具名附件，当前文件、未编辑附件与各自派生对象按记录移除，历史编辑 URL 可继续读取。隔离文件和进程已清理，5518 健康。证据 `/Volumes/NetPress-TotalCache/named-media-storage/acceptance/http.log`。
- 同版插件在原件写入异常时返回 500。核对媒体列表、成功回调、插件临时文件和本地目录，均无该次上传产生的记录或文件。清除故障后在同站继续上传及读取。证据 `/Volumes/NetPress-TotalCache/named-media-storage/acceptance-write-failure/http.log`。
- 整库 Debug 和 Release 构建均零警告。复用 MySQL 和 PostgreSQL 实例，测试的 SQLite 与临时文件放在容器临时目录。两套回归各 975 项通过、64 项条件跳过、0 失败。Release PostgreSQL 集成首次并行运行出现版本计数断言失败，串行重跑 24 项通过。后台装站用例使用 `TZ=Asia/Shanghai` 重跑通过。CLI 在刷新本批改动对应的翻译清单源码引用后通过。
- 新增具名存储场景和固定开发容器中的 Chromium 媒体后台回归通过。改动文件格式检查通过，整库格式检查报告基座已有的 `SeoLinkOrderTests.cs` 导入排序。最终测试记录 `/Volumes/NetPress-TotalCache/named-media-storage/logs/completed-gates.tsv`。

# Total Cache CDN 供应商与整站分发 · 2026-11-20

- 本批沿用 W3 Total Cache 2.11.0 台账。13 项静态配置覆盖原版 12 项并加入 Cloudflare，另提供 Cloudflare、CloudFront、Bunny、TransparentCDN 的整站选项。部署负责编排分发和凭证。推送完成后用共享发布清单改写链接，后台作业处理媒体变化、定期同步和边缘重试。[原版与实现对照](total-cache-reference.html#cdn-provider-delivery) · [部署文档](../../plugins/TotalCache/README.md)
- 主管负责站点配置、发布和清理作业、匿名 HTML 交付策略、AWS 与 FTP 接口、打包和整合。独立任务负责其他供应商协议、双语后台及协议和双节点验收。沿用通用请求、内容、评论和媒体钩子。基座与插件构建 SDK 修复独立 `System.*` NuGet 组件的私有打包和加载，插件依赖清单随包分发。
- `1.0.0-preview.0.815` 安装包 SHA-256 `939efb8606621e90581d26bc3fb40440b33c324e73ed2970327653c52b90e3f0`。同版 Host 和 CLI 双节点运行 88 次宿主 HTTP 及 12 次对象读回。Twenty Twenty-Five CSS、字体和媒体实际发布到 SeaweedFS S3，跨节点更新链接，删除后原件和编辑副本均返回 404。Varnish 7.7 匿名 MISS → HIT，Cookie 和查询请求 BYPASS。模拟 Cloudflare 清理先返回 503，作业重试后触发真实 BAN，边缘随后 MISS / 404。启用数据库写入版本跟踪后，两个节点在撤回后 0、1、5、15 秒返回私有 404。
- FTP 实服完成上传、覆盖读回和重复删除。AWS 签名及 CloudFront 清理、Azure Blob 与托管身份、Rackspace、Drive、Bunny、Cloudflare 和 TransparentCDN 的云控制面使用环回测试。商业云账号与实际边缘传播仍需对应账户联调。证据位于 `/Volumes/NetPress-TotalCache/cdn-providers/verification/`。
- 整库 Release 构建零警告并生成 44 个包，格式检查、插件模板、Release 内核与架构测试通过。共享磁盘负载下浏览器导航出现超时，完整 Debug 与浏览器回归仍待确认。构建和测试日志位于 `/Volumes/NetPress-TotalCache/cdn-providers/logs/`。
- 单独记录了按稳定名称注册第三方媒体存储的基座设计。按新建数据验证注册、写入、派生文件和删除。[具名媒体存储扩展设计](../design/20-crosscutting.html#media-storage-extension)

# Total Cache 本地图片交付、懒加载与 CDN · 2026-11-19

- 开发与提交在当前共享工作区完成。产品源码 `cb65220e`，正式宿主、插件、SDK 和 CLI 为 `1.0.0-preview.0.811`。原版独立 WordPress 7.1.3 / W3 Total Cache 2.11.0 Free 已核对云 WebP 转换、撤回、图片和背景延迟加载、Generic Mirror 实际命中及原版 Varnish 清理请求。结束后恢复参考站。[原版与实现对照](total-cache-reference.html#media-delivery-and-cdn)
- 主管负责公共图片交付契约、宿主和插件接线、HTML 改写、边缘适配与发布。独立任务负责原版勘察、宿主 NetVips 编码器和协议回归、两页双语后台与 API，以及真实双节点和 Varnish 的安装包验收。插件复用公开 HTML 变换、输出存储、媒体钩子和 Jobs。编码器、标记处理、配置和边缘控制面各有独立职责。
- 本地 JPEG 和静态 PNG 可按需交付 WebP/AVIF，按 Accept 质量协商，保留原件和强制原图入口。输入超过 20 MiB 或 2400 万像素、动画 PNG 和无法编码的原件沿用来源。源码内容和设置参与缓存键。浏览器原生懒加载与可选内联背景观察器可独立启用。静态 Pull CDN 按类别映射，通过认证 Varnish BAN 清理精确路径或本站静态对象。[部署与配置](../../plugins/TotalCache/README.md)
- 正式包共 166 次 HTTP 请求，使用真正的 Twenty Twenty-Five、PostgreSQL、双宿主和 Varnish 7.7.3。示例原图 332,461 字节，AVIF 146,614，WebP 88,350。第二节点共享命中。截断 JPEG 返回来源字节且边缘连续 MISS，二帧 APNG 保留。桌面、手机及禁用脚本均查到正确图片和背景。精确清理覆盖四种变体，更新后新主题资源回源，清理后旧 URL 404。媒体旋转和删除各运行一次清理作业。
- Debug 和 Release 编译零警告。全部 8 个测试项目在每种配置的合并结果均为 1,024 项通过、6 项条件跳过。首次运行各有生成钩子参考和 Vimeo 页面加载两项失败。用正式 CLI 更新两份参考，在同一构建上复验文档；在独立 Chromium 中隔离 Vimeo 域名后复验编辑器。原始和复验 TRX 均保留。45 个包、模板验证、23 项宿主兼容约束及宿主档案校验完成。
- 合入 Query Monitor 的共享提交 `e2671904` 用 `.812` 宿主加载同一 `.811` 包，通过 83 次请求的额外双节点复验。证据根目录为 `/Volumes/NetPress-TotalCache/total-cache-media-cdn/`。原版在 `reference/README.md`，正式双语在 `live/run.ua6kKZ/` 与 `live/run.sqrfR6/`，合入复验在 `live/run.WALdzD/`。发布统计、编码和接口回退、NetVips 许可与 AngleSharp 随附许可均可从 `delivery/` 或 `codec/` 追溯。

# 站点 SEO 八轮内链排序、经典主术语和 WXR 映射 · 2026-11-19

- 用户优先要求入链和出链跨页排序、关闭时隐藏列、经典编辑器主术语、WordPress 导入映射。四项具备常用入口和中英文实站验证。Yoast AI 按要求排除。[八轮移植台账](seo-tools-port.md#八轮内链排序经典主术语和-wxr-映射)
- 主管确定数据库排序、列生命周期、经典宿主挂载和导入的版本与权限边界，实施核心契约、映射并合并验收。复用原版勘察代理合并采集源码、原版经典编辑器、计数开关和真实导出。两个 Sol 中档代理按共享契约分别交付三库排序回归和经典下拉交互。视觉修正、全量复验、打包及提交由主管负责。
- 最初以 `f024044` 验证 `.810`。媒体及数据库诊断改动合入后，将 `e267190` 与本轮改动冻结为 `.812`，合并公共 API 清单、钩子参考和翻译模板。CLI 覆盖安装中文 5687 和英文 5688，两站各有一个有效版本。20 张截图、包校验和源码坐标见 `artifacts/seo-sorted-mapped/README.md`。
- 缺 WXR 术语定义、定义冲突、源或目标缺少术语关联时，导入预览逐项解释并保留本地设置。主术语使用 NetPress 原生下拉。回填过程中显示已知入链数，未知值排末尾。纯文本术语描述和依赖实时查询、第三方重定向的链接分析仍受现有数据与失效契约限制。
- 最终 Debug、Release 开启 E2E 的全量各 1,035 项，1,031 通过、4 条件跳过、0 失败，各跑完 59 个 Chromium 用例。三库排序及导入回归均通过。原型产物、Vimeo 本地测试响应和热替换文件时间戳在初跑后补齐，两个完整复验均使用冻结 `.812`。中英文预览站保留运行。[全量结果](../../artifacts/seo-sorted-mapped/verified-gates.json)

# 站点 SEO 七轮内链、主术语与作者身份 · 2026-11-19

- 用户优先要求内链计数、主术语选择、按平台的作者社交资料及作者绑定站点代表。四项在同批完成，Yoast AI 按要求排除。原版行为、实现和遗留原因见[七轮移植台账](seo-tools-port.md#七轮内链主术语与作者身份)。
- 主管负责索引事务和迁移、首选术语路由、授权及账号存储、Schema、语言资源、整合和最终门禁。复用原版代理合并采集四项证据。Sol 中档分别交付正文提取和完整场景、主术语界面、账号与代表界面。后两项在核心契约编译后施工，沿用集中勘查结果。宿主列表的视觉返修和回归由主管合并完成。
- 冻结产品基座为 `ecf4d03`，`62fafb3` 仅补充并行批次的验收文档。本轮新 `PermalinkHooks.PrimaryTerm` 需要 `.809` SDK，配套插件清单最低宿主同版。CLI 安装覆盖两个 `.807` 站点副本，中文 5683、英文 5684 各启用一个 `.809`。源码、原版、38 张实拍、迁移回填和包校验见 `artifacts/seo-link-identity/`。
- macOS ARM64 的最终 Debug 和 Release 都开启 E2E，各 1,029 项，1,025 通过、4 条件跳过、0 失败，59 个 Chromium 场景全部通过。两套真实数据库夹具按配置隔离。试跑的数据库连接和计算列兼容问题已解决，两份全量重跑采用同一冻结产品源码。构建零警告及格式检查通过，实站保留运行。

# Total Cache 资源精简、浏览器缓存和压缩 · 2026-11-19

- 本批在当前共享工作区开发和提交，源码为 `ecf4d037`，统一版本 `1.0.0-preview.0.808`，Total Cache 最低宿主为同版。精简、浏览器缓存和 gzip/Brotli 均可免费启用。按模板组合和其他资源交付项保留在[移植台账](total-cache-reference.html#asset-delivery)。
- 独立 WordPress 7.1.3 / W3 Total Cache 2.11.0 Free 先核对后台保存、Auto 与 Manual 产物、HTML 和内联、排除、清理及版本标记，再比较 Caddy 下的 PHP 产物和加载原版规则的 Apache 静态夹具。参考站已恢复。主管承担资产变换、主题接线、整页失效、发布和门禁；独立任务负责原版和媒体/XML 接线、通用 HTTP 交付与 Kestrel 回归、双语后台及双节点实测。
- 复用资产队列、具名输出存储和 ASP.NET Core 的验证器、范围及压缩流。自动选择已登记的本地 CSS 与经典 JS，手动按句柄选择。来源、配置和变换器参与版本，旧链接在源站作废。ES 模块保留原地址。浏览器期限独立于共享整页的期限。各保护条件在既有请求和输出边界判断。协议配置由插件维护。[宿主契约](../design/20-crosscutting.html#public-response-delivery)
- 正式包在共享 PostgreSQL 和 Redis 的两节点上分中英文完成 162 次 HTTP 请求与 12 张 Chromium 截图。CSS 36,743 → 33,573 字节，经典 JS 118 → 38，实际导航内联脚本 10,285 → 7,418。桌面与窄屏菜单、脚本顺序、动态导入、相对字体和图片通过。B 首次直接复用 A 的派生结果；同包更新后旧链接 404，旧 ETag 对新资源返回 200。清理和配置变更后另一节点首读回源。还验证空 304、br HEAD、identity Range、无可接受编码的空 406、公开 XML 以及私密响应。
- 干净检出构建与打包使用同一冻结源码。Release、Debug 均零编译警告，各 1,022 项通过、6 项条件跳过、0 失败。核验 45 个包及 23 个插件宿主约束。外置卷 `/Volumes/NetPress-TotalCache/total-cache-assets/` 保存 `reference/README.md`、`delivery/acceptance.json`、`delivery/verification.json`、安装包及配套宿主。正式浏览器和 HTTP 原始记录为 `live/run.yJQ5JY/` 与 `live/run.fRHomT/`。

# 站点 SEO 六轮账号偏好、作者 SEO 与页面目录 · 2026-11-19

- 用户优先要求修复英文桌面发布确认露边，以及跨设备分析偏好、作者 SEO 和站点编辑器页面批量入口。四项均已落地，Yoast AI 按本轮要求排除。功能和差异逐项记录在[移植台账](seo-tools-port.md#六轮账号偏好作者-seo-和站点编辑器批量入口)。
- 主管负责发布工具栏、账号授权与并发存储、前台 Schema 和作者地图、接线、双语资源、部署及最终门禁。沿用原版勘察代理核对 WordPress 7.1.3 和 Yoast 28.9 Free，Sol 中档探查账号契约后承担后台表单，另一 Sol 中档接入站点编辑器和其定向测试。后台表单在版本及权限契约编译后施工，沿用探查证据。账号文档、用户删除、编辑器面板和批量动作使用现有 SDK。
- 基座为 `5359ffe`。配套宿主、SDK、CLI、安装包为 `1.0.0-preview.0.807`，兼容宿主最低 `1.0.0-preview.0.799`。旧数据副本覆盖安装到 5681 中文和 5682 英文，各加载一个版本。源码核对、35 张截图、两份全量 TRX 和补验位于 `artifacts/seo-account-workflow/`。
- 两种配置的最终结果各 1,027 项、1,023 通过、4 条件跳过、0 失败，共同覆盖 59 个 Chromium 场景。Release 全量通过。Debug 启用 E2E 的全量中两个失败已定向复验。归档断言确定主题主区并以旧文章覆盖内层 main。PostgreSQL 独立实例串行复验，保留原断言。POT 与发布前的中文入口均已校正和复验。产品源码和安装包在两组测试调整期间保持同一版本。

# Total Cache 页面再生与读副本 · 2026-11-19

- 用户要求在共享工作区完成 Always Cached 与读副本，页面再生及副本读路由作为免费能力提供。参考站为独立 WordPress 7.1.3／W3 Total Cache 2.11.0。当前参考证据有后台三种身份、CLI、原版免费缓存保存和 2.11.0 源码。Pro 队列和集群实际运行没有原站授权，分别列为源码结论。详见[本批对照](total-cache-reference.html#regeneration-and-read-replica)。
- 主会话完成公开输出与读路由契约、内容读取接线和整体门禁。独立任务分别负责参考站和 SQLite 站点回归、三种数据库版本迁移、插件后台和作业、真实 PostgreSQL 物理复制夹具及双宿主实测。产品在当前检出施工。独立源码只用于验证和打包。
- 再生复用已提交公开版本、匿名缓存策略、内容及请求钩子和 Jobs。默认分区支持编辑后延迟再生。撤回、私密、密码和路由变化随提交失效。读副本使用强类型可重放查询和只读重复读快照。主库采样晚于副本、事务、同作用域写入和副本故障时使用主库。
- 独立双节点预验收共 133 个 HTTP 请求。普通编辑后两端继续命中旧 HTML，单一作业只发一条强制再生请求，两端首读命中新版。暂停回放、追平、断开和恢复均保留正确来源。同作用域写后副本已同步的对照仍走主库。现场证据位于外置卷 `/Volumes/NetPress-TotalCache/total-cache-regeneration/`，原版在 `reference/`，数据库版本和 SQLite 回归在 `editorial/`，后台在 `ui/`，双节点在 `live/`。
- 正式源码提交 `0439ff07`，统一标签 `v1.0.0-preview.0.804`。干净检出生成 45 个包。Release 和 Debug 各 962 项通过，各 63 项条件跳过，均零失败、零编译警告。正式包实测 153 个 HTTP 请求，另完成真实 Chromium 的保存、提前运行和清队列。MySQL 会话取消后可安全回池已实测。同一插件包也在合入后台改动的宿主 `94b93bdb` 复验。汇总在证据目录的 `delivery/acceptance.json`，全库门禁在 `delivery/verification.json`。


# 站点 SEO 五轮发布前建议、术语与 Schema · 2026-11-19

- 用户优先要求发布前建议、术语 SEO、站点级 Schema 索引，并排除 Yoast AI。另补首次配置的站内媒体选择与批量工作台引导。原版基准为 WordPress 7.1.3 和 Yoast SEO 免费版 28.9。功能、宿主差异和余项见[移植台账](seo-tools-port.md)。
- 主管负责 SDK 与宿主、发布前功能、接线、视觉修复和最终门禁。Sol 高推理施工各负责术语与 Schema。沿用原版勘察代理完成隔离参考站的源码、桌面、窄屏及匿名输出。SEO 评估规则、字段和 Schema 业务均留在插件，宿主只提供只读发布确认面板、术语原生面板和分页后的计算列。
- 预览宿主、CLI、SDK 与插件包为 `1.0.0-preview.0.803`，冻结基座含 `3f97a69`。插件最低宿主为 `1.0.0-preview.0.799`。中文站 5677、英文站 5678 使用旧站副本各覆盖安装一个有效版本，Schema 聚合在两站启用供查看。临时编译在内盘 APFS 副本，制品和记录在 `artifacts/seo-free-parity/`。
- 项目验收在 macOS ARM64 完成。开启 E2E 的 Debug、Release 全量各 1,024 项，1,020 通过、4 条件跳过、0 失败。各跑完 59 个浏览器场景。首轮两个术语用例的字面 HTML 断言因窄屏列标签失效，更新相关断言后两套完整复验。复用 MySQL、PostgreSQL、Memcached 测试资源，两配置零警告构建、格式与 CLI 冒烟通过。38 张中英版式截图和另行移动端焦点复核均存档。
- 英文桌面原生发布工具栏仍有底层保存字样露边，与关闭本次建议模块时的覆盖层几何相同。个人分析偏好、站点编辑器独立列表入口、作者公开资料、内部链接索引等差异逐项保留在台账。

# Total Cache 公开读取与 Memcached · 2026-11-19

- 在当前共享检出完成本批开发。五项后台与运行行为先在独立 WordPress 7.1.3／W3 Total Cache 2.11.0 站点复核。免费站能测 Memcached、数据库缓存和分组；公开 REST Cache 与模板片段的 Pro 路径取固定源码依据。对照见[五项移植清单](total-cache-reference.html#public-read-batch)。
- 主管收口公开读取契约、查询缓存、站点设置、权限和失效接线。独立任务分别承担 Memcached、REST 与 HTTP 协议、参考站／请求规则／Liquid 片段、双进程与浏览器验收。复用具名 IDistributedCache、IOutputCacheStore、站点已有公开版本和分布式锁。开发与提交均在共享工作区完成，独立检出仅用于验证和打包。
- 两个独立宿主的 134 个 HTTP 预验收请求确认冷查询执行 2 条内容 SQL，另一个节点首读为 0 条；REST 列表、详情和 HEAD 均可跨节点命中，条件请求保留协议；只清片段组保留同页其他组。预验收发现的 Kestrel 响应头和跨节点路由旧数据回填已修复。实站另验证中英文后台、登录与预览隔离、停用后端与恢复。
- 五项的设置、配置示例和使用约束见[插件说明](../../plugins/TotalCache/README.md)。参考站快照、按请求记录的实站结果、测试和生成的发布包保存在外置卷 `/Volumes/NetPress-TotalCache/total-cache-next/`。同站两个进程使用同一公开 Host 和数据库，独立站使用自己的数据库。安装包最低宿主使用本批的统一预览标签。
- 正式源码提交 `3f97a697`，统一标签 `v1.0.0-preview.0.803`，插件与配套宿主同版。干净检出产出 45 个包，宿主接受全部 23 个插件的版本约束。Release 959 项通过、63 项条件跳过，Debug 959 项通过、63 项条件跳过，两者均零失败、零编译警告。正式宿主执行 156 个 HTTP 请求：Memcached 与内存切换、两端断连回源、按组清理的 503／204、ETag、HEAD 和片段 TTL 均通过。中英文 Chromium 在 1440 和 390 像素留有保存、刷新及截图记录。详见外置证据目录中的 `delivery/acceptance.json` 和 `delivery/verification.json`。


# macOS Chromium 全量复验 · 2026-11-19

- 本轮在 macOS ARM64 原生运行。纯框架与上轮候选分别为 `05e0ebb` 和 `d0ff9c7`。最终输入为 `ab81da6` 加本轮变更，构建版本为 `1.0.0-preview.0.802`。验收期间共享分支合并至 `ff6c18d`，与冻结基准的源码树一致。外置 APFS 卷空间有限，使用内盘隔离编译副本和专用临时站点。
- 两版无障碍用例均卡在主题设置页。Deque axe 4.14.0 等待沙箱 iframe 的脚本计时器。该页改为扫描后台主文档和 iframe 元素，每次扫描设 30 秒期限并输出页面名称。两种配置各完成 18 个扫描状态，严重与致命违规为 0。
- 旧日志的 20 个失败已逐项对照，17 个同首断言复现，另外 3 个在相同独立站点条件下两版表现一致。修复 macOS 修饰键、访问键、焦点与控件断言，并清理场景留下的置顶数据。媒体替换撤销的测试等待原图地址恢复，在当前 DOM 取图片坐标并通过选区容器点击。
- 修订画布改用已保存的当前标题，排版固定重置项的可访问名称改由菜单文字生成。两处均以纯框架浏览器复现，并保留原操作与无障碍门禁。主管负责根因判定、两处产品代码、集成与最终门禁。基线代理复用原有配置负责运行归因，Sol 中档代理负责平台和排版断言，Sol 高档代理负责状态和交互场景。
- `NETPRESS_E2E=1` 的 Debug、Release 全量各 1,014 项，其中 1,010 通过、4 条件跳过、0 失败。两配置用例名单和结果一致。各跑完 59 个浏览器用例，0 跳过。4 项条件跳过为三项性能基准和 S3 专项。两种构建零警告，C# 格式、编辑器类型检查、定向 ESLint 和 1,141 项编辑器测试通过。CLI 安装及宿主启动由真实站点 E2E 覆盖。
- 证据位于 `artifacts/macos-chromium-e2e/`。逐项对照见 `baseline/matrix.md`，最终全量日志与 TRX 在 `final-debug/` 和 `final-release/`，配置汇总见 `final-results.json`。

# Total Cache 对象缓存定时清理 · 2026-11-19

- 宿主与插件的下一份统一预览使用本地标签 `v1.0.0-preview.0.794`。此前 Total Cache 已交付 `.790`，站点 SEO 已交付 `.793`。从带标签的同一提交直接构建与打包，MinVer 为宿主、CLI、SDK 和插件生成同一版本。插件清单的最低宿主要求分别沿用 Total Cache 的 `.790` 和站点 SEO 的 `.793`。制品和隔离站验收记录位于 `/Volumes/NetPress-TotalCache/total-cache-latest-evidence/`。

- 直接在共享工作区现有的 `codex/redirection` 整合。提交 `499de6ef` 接入此前验收过的缓存基座，`19f8ebdc` 提供可重试的站点对象失效，`ed8b8d4e` 接入定时作业、设置页和场景测试。`818df0ba` 包含并行会话已提交的 Query Monitor 更新、两版后台 SDK 的防伪反馈兼容和当前翻译模板位置，是本批打包及实测采用的提交。
- 先在独立 WordPress 7.1.3 站复核 W3 Total Cache 2.11.0。默认关闭、站点时间 00:00、每日一次。首次清理可选 48 个半小时时刻，支持 1、12、24、168 小时间隔。同值保存保留原事件。关闭对象缓存取消事件，重开后恢复原偏好。普通匿名请求到期触发原版执行，普通对象失效，数据库 transient 保留。详见[定时清理对照](total-cache-reference.html#object-scheduled-purge)。
- 插件用已有作业队列、分布式锁和设置批处理维护排期。每个计划和到期时刻共用一个作业唯一键。宿主的 `ISharedObjectCacheControl.InvalidateIfOlderAsync` 将已经覆盖的清理请求合并，手工清理仍立即推进版本。后台显示站点时区和下次清理时间。延迟、Redis 写入前断线，以及版本写入后应答丢失的重试均有回归覆盖。
- 真实发布宿主 A、B 同连 PostgreSQL 与 Redis，两台 worker 共用可推进的测试时钟。实际发现作业 `#4` 和两个预热批次 `#5`、`#6` 成功确认 3 页命中。B 首访两篇预热文章都命中。06:30 UTC 的对象作业 `#3` 只成功一次，Redis 本站对象版本只写一次。B 随后两次读对象的回源次数为 1、0，两篇文章在清理后的首个匿名 GET 均命中。改期、关闭后的旧轮写入次数均为 0。中英文分别在 1440 和 390 像素验证保存、刷新、恢复及停用保留偏好。实测结束后释放独立站点端口并清理专用库。
- 61 个项目从共享提交的干净导出执行完整门禁，打包 45 个组件。Release 测试 938 项通过、62 项条件跳过。Debug 测试 938 项通过、62 项条件跳过。两种配置均无失败。前端构建、类型检查、代码检查、全库格式检查和 CLI 模板安装验证均通过。 插件 SHA-256 为 `a92587a52afc0bbf078864399150f9a598af8d3b448024ff341046accb3927dc`。本批宿主与插件以 `MinVerVersionOverride=1.0.0-preview.0.790` 打包。该提交无标签时默认推导为 `.778`，交付物附配套的 `.790` 宿主。源码输入另有逐文件哈希。
- 主管负责共享基座整合、SDK 定义、调度实现及统一验收。独立任务分别复核 W3 后台与实际事件、后台界面与双版 SDK、数据库场景回归、双进程与站点地图实证。独立干净构建额外证明产品提交可单独构建打包。并行开发中的覆盖层单独留有集成结果，见 `verified-final/integration-notes.json`。
- 共享工作区随后合入站点 SEO 的 `d0ff9c75`。在该提交的干净宿主以零警告完成 Release 构建，并用同一插件包 SHA 重新经过站点地图预热、双节点定时清理和中英文后台。对象缓存、媒体及区块相关的 8 项定向回归也通过。该宿主的可安装发布归档位于 `current-base/`，实站结果位于 `live/run.iIZj56/`。
- 证据根目录为 `/Volumes/NetPress-TotalCache/total-cache-object-cron-evidence`。原版在 `reference/README.md`，正式包、配套宿主和门禁结果在 `release-verified/`，最终双节点和浏览器证据在 `live/run.f7ZYcu/`。后续按[移植清单](total-cache-port.html#milestones)推进其余独立功能。

# 站点 SEO 三轮评分与替代文本 · 2026-11-19

- 目标为共享 SEO、可读性评分及五项替代文本检查。用户明确取消本轮 Yoast AI。对照版本为 WordPress 7.1.3 和 Yoast SEO 免费版 28.9。分类与实际余项见 [站点 SEO 台账](seo-tools-port.md)。
- 主管负责持久化、内容版本保护、SDK 文档索引和后台分组契约、权限、整合、真实视觉及全量门禁。GPT-6.2 Sol 中档完成原版评分核对、纯 alt 规则及前端独立消费施工。高档代理核对 AI 的授权条件后按用户要求止于只读证据。复用上轮源码坐标和 WordPress 实拍。
- 使用已有保存、删除与插件生命周期钩子。草稿与保存共用分析器，评分保存在插件文档中。旧版本只修复索引，内容及修改时间不变。内容列表和批量工作台在数据库分页前组合三组筛选。扩展通用 SDK 查询属性和后台筛选分组，同步 API 基线、翻译模板。动态绑定、特色图和附件回退由渲染层提供最终 alt，继续登记差异。
- .786 本地预览使用此前两站的独立复制，中文 5661、英文 5662。每站保留一个启用版本，旧内容回填共 9 篇。Chrome 核对中英三入口、三宽度和窄屏行展开及评分表滚动，证据在 `artifacts/seo-scoring/visual`。安装包、CLI 覆盖记录和 SHA-256 同目录。
- Debug、Release 各 1,005 项中 942 通过、63 条件跳过、0 失败，两个配置用例名单一致。三库 SEO 场景均通过，构建零警告，格式和 CLI 生成检查通过。复验基线为 `a334640` 及冻结的当前框架输入。挂载的外置 APFS 卷空间有限，使用内盘临时编译副本和既有 SDK，证据及包留在外置目录。本轮 MySQL 和 PostgreSQL 容器与专用卷已清理。

# 站点 SEO 二轮差异与测试归因 · 2026-11-18

- 用户要求继续对照 Yoast 免费版逐项核销，修复可移植功能并复验全量门禁。在隔离的 WordPress 7.1.3 / Yoast SEO 28.9 实拍 14 张，阶段与保留原因见 [站点 SEO 对照台账](seo-tools-port.md)。
- 主会话负责 SDK、索引与公开输出、批量筛选、存储权限、整合和门禁。使用 GPT-6.2 Sol 中档分别处理后台对照、实施和真实视觉，高档处理公开输出对照、How-to 与读时指标，以及失败因果核对。沿用前批源码与截图，两个修改状态的 QA 各使用单独站点。
- 补齐普通列表选中项跳转、条件钻取、提醒、分页手选 llms.txt、验证、抓取开关、归档与规范地址、术语权限、How-to 与英文阅读易度。保留原生样式。新增提交入口的定位见 `AdminBulkResult.RedirectPath`、`FeedHooks.Discovery`、`TermHooks.AdminFields`，同步 SDK JSON 与 HTML 参考。
- 中英文预览 `127.0.0.1:5651`、`127.0.0.1:5652`。后台 Chrome 14 项、53 张截图，英文 1440 / 390 编辑器、公开 How-to 及术语生命周期复验。最终 CLI 包版本 `1.0.0-preview.0.767` 覆盖 .765，两个站点各一项有效插件；14 个资源文件与完整视觉检查的版本逐项一致。包和证据在 `artifacts/seo-followup/`。
- 归因使用 `4113231`、`d94d222` 与 `5fd5fee` 对照，并冻结后者和所需工作区内容。生成参考和翻译模板已刷新并通过 CLI 检查。样例登记、HTTP 补丁、时区、路径及数据库夹具的证据留在 `gate-provenance.md`。Debug、Release 各 998 项中 935 通过、63 条件跳过、0 失败，各 50 项数据库内容及集成场景通过。文件监视在并发时出现历史超时，两套 Kernel 串行复验各 167 项通过。`verified-767-gates.json` 对应最终包。
- 最终包清单最低宿主为 `.767`。以实际上传确认 `.765` 会报最低版本，两个 `.767` 预览的 CLI 同版本覆盖、目录和站点描述均核对。外置卷 I/O 延迟时用内盘冻结副本，构建零警告，日志、包、截图和测试报告继续写到外置目录。原版、MySQL 与 PostgreSQL 的本批专用容器和独占数据库卷已清理。

# 站点 SEO 插件 · Yoast SEO 免费版 28.9 · 2026-11-18

- 用户要求对照 Yoast SEO 免费版的业务、操作与界面，沿用 NetPress 标准组件，完成视觉和源码复核。范围、源码入口、跳过原因与验收详见 [站点 SEO 对照台账](seo-tools-port.md)。
- 主会话 GPT-6 Astra 负责架构、SDK 契约、C# 实施、合并与最终实站验收。以 GPT-6 Sol 中档推理派发独立的 Yoast 源码和视觉探查、后台页面、编辑器侧栏及其回归。公共证据集中到同一清单。后台和编辑器共享的写状态测试先后使用同一对隔离站。分工作品分别在 `plugins/SeoTools`、`client/editor/src/app/sidebar` 和外部验收证据目录。
- 新插件 ID `netpress.seo-tools`。后台九页、中英文编辑器面板、前台元数据、站点地图、robots、llms、订阅、结构化区块、批量编辑和导入预览已接通。通过 SDK 文档面板、元数据接管、附件页和订阅条目钩子适配宿主。生成参考同步 `docs/reference/hooks.{html,json}`。
- 本地预览端口 5638 简体中文、5639 英语。最终包和机器结果在 `artifacts/seo-tools-qa`，视觉截图在 `/Volumes/NetPress-Mac/docker-tt5/yoast-evidence`。Chrome 102 个后台状态和编辑器四组通过，HTTP 21 项，Debug 和 Release SEO 场景各通过，架构定向 60 项，生成物三项，前端 1134 项。修复后台脚本依赖与增强导航复用、中文缺项、窄屏裁切、版本 0 批量保存等。
- 共享卷 I/O 超时后用内盘独立副本完成 .NET 10.0.402 标准构建、打包、建站、CLI 覆盖和浏览器验证。基准 `4113231`，本批提交按 SEO 路径和补丁投影保留并行变更。整仓 Release/Debug 构建零警告。整仓测试有样例目录、主题和数据库夹具等待闭合项，生成参考与本批测试已单独确认。

# Redirection 导入控件与插件覆盖安装 · 2026-11-18

- 本批完成导入控件、插件列表与安装语义三项。导入页使用 NetPress 的拖放区、文件选择按钮和焦点样式。中英各验 1440、390、320 像素。Playwright 10 项通过，文件选择器和预览用真实浏览器及 HTTP。取消、拖放、剪贴板和读取失败用模拟输入。
- 插件列表按 ID 计数。上传、源、地址和 CLI 的安装共用内核覆盖流程。已启用时构建候选 Shell 并执行迁移，成功切换后清理旧包。候选失败会恢复原目录。设置与业务数据保留。检查更新的入口继续保留回滚包，可在详情的版本表查看。
- WordPress 的更新完成与覆盖事件已按官方文档核实。插件可在 `plugins_loaded` 按库版本执行 `dbDelta`。NetPress 沿用 `AddPluginDbContext` 自动迁移和发布后的 `OnUpgradedAsync`。隔离站从 .759 的旧表结构上传 .762 后，新增迁移回填成功，规则不变，原重定向仍返回 302。
- 试用站仍使用 [5518 导入页](http://127.0.0.1:5518/admin/redirection/import)，`netpress.redirection` 当前为 `1.0.0-preview.0.762`。后台和安装目录各核对一条，设置快捷入口可达。CLI 直接覆盖并保持启用。升级前后 15 张业务与配置表一致，统计字段排除。继续使用原 SQLite 数据和上传目录。
- Release 全解决方案构建零警告。Debug、Release 各 928 通过、62 条按条件跳过、0 失败，作用域格式检查通过。首轮 MySQL 并行回归遇到 EF 全局迁移锁，处理本批测试连接后以关闭测试连接池的配置重跑受影响套件。Release 汇总保留首轮正常通过的六个项目和重跑的两个项目。
- 主会话负责覆盖契约、框架实现、接线、门禁和部署。独立导入控件与浏览器验收由 GPT-6.2 Sol 中档子代理完成，WordPress 生命周期核对由同模型低档子代理完成。一起验收时沿用同一个隔离站和已有 NetPress 上传控件。
- 证据和当前宿主位于外置目录 `redirection-evidence/import-and-list`，入口分别为 `ui/results.json`、`overwrite-results.json`、`live-site-results.json`、`test-summary.json`。5518 使用 `release-runtime` 下的宿主，PID 见 `/lab/accept-host.pid`，站点备份在 `backup-5518`。5520 和临时库已清理。部署使用当前框架工作区，仅提交本批增量。

---

# Redirection 剩余差异补齐与验收 · 2026-11-18

- 用户要求：列清与 WordPress 原版 Redirection 的剩余功能/UI 差异和跳过原因，继续补齐可实现项。对照本地 WordPress 7.1.3 / Redirection 5.10.1，先完成九页、引导/生命周期、运行时/文件传输集中审计及 22 组纯函数差分，再冻结 R-22—R-29；现均已验收。完整台账 [redirection-port.html](redirection-port.html)，其中 19 类保留差异单列，不宣称一比一。
- 核心：补 exactorder、绝对源域约束、PHP 共同语法的正则替换、缺失/空 Cookie、普通/404 两阶段、307 缓存、数字内容目标和主题错误正文；旧结构迁移只处理有效 404 并校验日期/作者/分类；回收站监测改为停用 301 待编辑。保留原生身份/权限、路径边界和可信代理，无新增 SDK 钩子。
- 设置/传输：默认 regex、有序 IP 来源、手填/轮换 RSS 令牌、规则活动和两类事件订阅；响应头原版 JSON 映射与覆盖顺序；部分配置按实际字段合并、原版 URL+regex 与完整条件判重、最多20条样本、分项数量、模块/组范围、显示列导出。修正部分设置导入时组 ID 撞号误改监测分组。
- 交互：404 使用完整规则表单，可原子清理本次选中/筛选范围日志；删除权限独立。新增明确触发的 UA 解析、IP 查询、连续新增保留组、类型化响应头编辑、预期结果比较、GET/POST/迁移/IP诊断。真实 HTTP 检查匿名 GET/HEAD、逐跳公网目标限制、20秒/8跳；第8跳闭环与超限区分；损坏配置仍可显示只读故障。
- 视觉/语言：九页中英 × 1440/390，加展开和弹窗共120张，定向补拍14张；134张全部实际查看。修复响应头展开后的桌面垂直居中、手机空agent标签覆盖、导入下拉高低错位3项。零页面脚本错误/整体横向溢出；表内滚动保留。两份 PO 各921条，新增217条；703个JS键、182个服务端详情、110组动态消息通过，旧译文保留。
- 门禁：Release全解决方案0警告/0错误；Debug/Release各927通过、62环境条件跳过、0失败；Redirection18项全过，SQLite/MySQL/PostgreSQL实跑。18个作用域C#格式、8个JS语法、CSS、包内11份资源和2个程序集哈希均通过。浏览器设置49项、列表6组、导入导出9组、真实HTTP10项通过。UA服务用模拟响应，不宣称第三方可用性已验证。
- 5518试用站：已更新 netpress.redirection 1.0.0-preview.0.761，入口 http://127.0.0.1:5518/admin/redirection；audit 原凭据及zh-CN保持，原演示 /redirection-demo → / 302与九页、设置快捷入口通过。升级前后15张业务/配置表哈希一致（排除自然增长的规则命中/访问统计），上传目录保留。数据仍 /tmp/netpress-w234-editor-optimization，PID /lab/accept-host.pid。
- 运行/部署：Docker netpress-tt5-dev-1 中 /lab/redirection-evidence/remaining-audit/runtime-after/NetPress.Host.dll；发布副本必须使用自身目录作为 --contentRoot，不能沿用源项目路径，否则公共JS/CSS会404。更新先备份、停宿主、CLI停用旧插件、安装明确新包 --enable --no-audit，再启动；不能只重复 install --enable 就认为已切换。备份 remaining-audit/backup-5518，日志 host-5518.log，精确包哈希见 package-verification.json。
- Git/协作：基线8accd531、codex/redirection；本批只提交Redirection、相关测试与文档，context-handoff仅暂存本节前缀。其余70个已有框架文件改动逐字比对未变，不得整体暂存。子代理按用户最新要求继承主会话模型；核心由主会话实施。
- 证据：/Volumes/NetPress-Mac/docker-tt5/redirection-evidence/remaining-audit，freeze.json、verification.json、gates/TRX、各acceptance、visual-final/discovery.md及screenshots/index.json。隔离5520已停止并清理，最终数据库存 review-final.db（0600）；5518及共享数据库容器/卷保留。凭据、备份、截图、临时脚本和 ._* 不入仓库。后续若新增兼容要求，以19类差异台账为入口，不重跑已闭合整轮探查。

---

# Redirection 九页交互与视觉复核闭合 · 2026-11-18

- 用户要求继续对照 WordPress Redirection，检查其余页面、入口、交互及组件错位。本轮先集中复核九页，再按冻结清单实施；[复刻台账](redirection-port.html) R-15—R-21 全部完成，无本批待实施项。
- 功能：补齐规则/分组/日志筛选及域名、来源；批量与导出保持筛选范围；分组精确下钻包含空键，导出键与计数；IP/UA 条件建规则及 IP 阻断；补入口、URL/前进后退恢复、列预设和草稿保留。JSON 默认保留文件组和模块，清除/重选来源及异步竞态修复；补原生监测组、站点预览、IP 诊断与帮助。业务、迁移均在插件内，本轮未增加 SDK 或框架钩子。
- 数据：QueryDetails 升级回填旧规则 match/action 并新增日志 domain/redirectBy/IP 精度；SQLite/MySQL/PostgreSQL 实跑。匿名 IPv4/IPv6 条件明确覆盖 /24 或 /64 网段；旧记录精度未知时不自动猜测，须手动核对。
- 视觉：NetPress 标准 np-* 组件，九页 en-US/zh-CN、1440/390 像素，89 张全量＋20 张定向截图逐张查看，316＋50 条布局检查通过。修复搜索等高、源目标对齐等宽、筛选按钮、移动主列展开/编辑、标签换行、响应头和检查结果纵排。零页面错误和遗留错位。两份 PO 各 704 条，新增 86 条，原翻译保留。
- 验证：Release 全方案构建 0 警告/0 错误；Debug 与 Release 全套各 920 通过、62 条件跳过、0 失败。作用域格式、8 个 JS 语法、CSS 规则与包资源检查通过；真实浏览器列表/日志 7 组、导入/设置 13 项通过。首次后退触发宿主重复挂载，已复用现有 np:app-popstate 修复，最终包验证刷新、前进后退及跨页返回。
- 5518 试用站：最终包 netpress.redirection 1.0.0-preview.0.760；http://127.0.0.1:5518/admin/redirection。最新框架与 SDK 的独立 Release 宿主为容器 /lab/redirection-evidence/followup-audit/runtime-after/NetPress.Host.dll，数据仍为 /tmp/netpress-w234-editor-optimization；audit 原凭据、zh-CN 保持。九页、插件设置入口、演示 /redirection-demo → / 的 302 均通过；原用户/内容/修订/分类/媒体/分组/规则数量及上传目录保留。PID /lab/accept-host.pid，日志 followup-audit/host-5518.log。
- 部署注意：plugin install --enable 对已启用插件不会切换绑定版本；本轮先停宿主、备份，再 plugin disable 和明确新包 install --enable，最后启动并核对真实 HTTP 资源与源码一致。备份位于 followup-audit/backup-5518；勿把“安装成功”当成新版本已加载。
- Git：接续 codex/redirection 的 ff360578，只提交本轮 Redirection、场景测试与文档；context-handoff 仅暂存本节增量，其他任务已验收的框架工作区改动仍作为构建基线保留，不得整体暂存。
- 证据：/Volumes/NetPress-Mac/docker-tt5/redirection-evidence/followup-audit；含冻结/基线、构建与 TRX、tables-accept、settings-*-results、visual-after/conclusion.md、包及 local-site-results.json、data-preservation.json。认证文件、SQLite 备份、临时脚本、截图和 ._* 元数据不进仓库。临时 5520 已停止，测试数据清理前存为权限 600 的 review-final.db；共享 MySQL/PostgreSQL 容器和卷继续保留。

---

# 插件列表设置快捷入口与本地试用站 · 2026-11-18

- 用户补充：对照 WordPress，第三方插件应在启停操作旁提供「设置」快捷入口。实测 Redirection 的顺序是 Settings | Deactivate，设置直达选项页，而非默认规则页。R-14 已在 [复刻台账](redirection-port.html) 关闭。
- 实现：SDK 模块页新增 AdminModulePage.IsPluginSettings。插件列表优先使用首个有访问权限的标记页，未声明时保留声明式设置表单；两种入口均校验目标能力，停用后隐藏。Redirection 标记 /admin/redirection/options，沿用 NetPress 标准行内操作与中英文翻译。
- 本地站：按用户此前明确要求，已使用当前框架、SDK 和重新打包的 netpress.redirection 1.0.0-preview.0.759 更新并启动 http://127.0.0.1:5518。入口 /admin/plugins，设置页 /admin/redirection/options；管理员 audit 沿用原凭据，界面语言恢复 zh-CN。现有数据库、用户、内容和上传文件保留；演示 /redirection-demo → / 返回 302，插件保持启用。
- 运行位置：netpress-tt5-dev-1 容器中的 /lab/redirection-evidence/settings-link/runtime-after/NetPress.Host.dll，数据目录 /tmp/netpress-w234-editor-optimization。在用程序集与构建目录分离；PID 同步 /lab/accept-host.pid，日志 settings-link/runtime-after.log。继续复用 MySQL/PostgreSQL 容器及数据卷。
- 验证：Release 全解决方案构建零警告、零错误；全套 917 通过、62 条件跳过。Debug 全套 916 通过、62 条件跳过，唯一失败为 POT 源码行号；更新引用后相关 2 项复验通过，合计 917。后台专项 6 项、作用域格式校验及 CLI 安装通过。真实浏览器核对中英文、点击目标、停用隐藏、启用恢复，零脚本异常；权限及声明式回退由自动场景覆盖。
- Git：本批接续 codex/redirection 的 ada41a6f；仅提交设置入口、Redirection 接入、场景测试与对应文档。PublicAPI、POT 和本文件仅暂存本任务增量，保留已有框架工作区改动；它们仍是运行和门禁基线的一部分。
- 证据：/Volumes/NetPress-Mac/docker-tt5/redirection-evidence/settings-link 内含 WordPress/NetPress 截图、browser-results.json、安装日志、构建/测试报告、基线备份与验证清单。认证文件、临时脚本、二进制和 AppleDouble 元数据不进入提交。

---

# Redirection 插件复刻完成 · 2026-11-18

- 用户目标：按 WordPress Redirection 5.10.1 复刻功能和界面，支持多语言，使用 NetPress 标准后台样式。先等待 MySQL、架构与异常处理三个任务验收完成；全程在隔离副本构建，未停止共享 5518 宿主或数据库容器。
- 已完成：台账 R-01—R-13 全部闭合。独立 nupkg、三步设置、规则与分组、12 类匹配条件/5 类动作、动态目标、查询和正则、站点迁移/规范化/响应头、日志/404/RSS、内容 URL 与关联路径监测、导入导出与备份、支持诊断；九页中英文各 618 条 PO，沿用 np-* 样式。说明见 [插件 README](../../plugins/Redirection/README.md) 和 [复刻台账](redirection-port.html)。
- 框架改动：SDK 增加 RequestHooks.Starting 与 IPublicRequestDispatcher，内部重写保留身份、最多八层且只收尾一次；既有解析后拦截优先于旧链接跳转。客户端翻译识别普通 JS，后台模块使用当前请求界面语言；向 Shell 转发已有 IDistributedLock。业务与数据仍在插件，插件仅引用 SDK/SDK.Data/自己的 Contracts。
- 验证：Release 全解决方案构建零警告；Release 全套 916 通过、62 条件跳过。Debug 全套 915 通过、62 条件跳过，唯一钩子文档快照失败在生成参考文档后单项复验通过（合计 916）。插件及公开重写 11 项专项全部通过，SQLite/MySQL/PostgreSQL 实跑；作用域内格式校验通过，客户端生产构建通过。
- 真实宿主/CLI：36 个中英文宽窄屏页面零脚本异常、零页面横向溢出；新建 301、导入 308、409 保留输入、批量启停、选中行下载、完整备份、设置/RSS 轮换和 503 键盘重试通过。停用/启用、卸载保留/恢复、明确删除五张表/迁移历史/任务、重新安装均通过。公网 HTTPS 透传 200、回环拒绝 502；当前网络 Fake-IP 域名解析被公共地址限制拒绝，已记录。
- 平台差异：不执行 PHP，不直接写 Apache/Nginx 配置；数据库没有的其他 WordPress 插件导入入口不显示。PCRE 不兼容表达式及文本格式表达不了的条件明确反馈；自定义回调用强类型钩子，自动化用 CLI/REST/队列。规则只作用于公开前台；启用回收站监测时生成有效 410。
- Git：分支 codex/redirection，提交插件及接线改动；原本未跟踪的 ProjectCatalogTests.cs 随 plugins/ 目录覆盖扩展一并纳入，其余重叠文件只提交本任务改动。基线为 922b8525 加其他任务已验收的未提交工作区，完整门禁针对这个组合运行；本插件使用其中的异常映射 SDK，后续整合时须一并保留该框架批次。既有框架改动和暂存区以当前 Git 为准，不把插件提交当作框架批次的替代。
- 证据/产物：外置目录 /Volumes/NetPress-Mac/docker-tt5/redirection-evidence，包含构建/测试/格式日志、TRX、browser 图片及 JSON、生命周期结果和 package/netpress.redirection.1.0.0-preview.0.758.nupkg。基线备份在 redirection-baseline；构建副本在 redirection-work。认证文件、参考 PHP、临时脚本、._* 和二进制不进入提交。临时验收站在容器 /tmp/netpress-redirection-accept，独立端口 5520；共享资源保持原状。

---

# 架构改动复查 · 2026-11-18

- 范围：复查架构提交 `f97d9713`，保持底层精干，问题先用场景复现再修复。
- 主题升级：描述冲突后按当前 Shell 实际使用的主题目录判断是否生效，仍使用旧目录就走既有文件与共享包回滚。覆盖回读失败、成功收敛，以及并发胜者在换包前构建、换包后发布的交错。
- 精简主题路径：沿用 `ThemeExtensionRegistry` 保存构建时的主题链，主题配置、延迟创建的运行时和静态资源共用该快照，目录解析由四处减为一处；预览与安全模式来源不变。
- Shell 失败结果：在等待重建锁并完成构建后读取仍在服务的版本，避免并发切换时返回过期版本号。
- 小幅精简：内容提交参与者与保存后钩子共用同一 `ContentSaved`；CLI 删除冲突后容易误导的“站点描述未改动”重复提示。
- 并行衔接：另发现暂停原因可能覆盖重新启用状态；当前主工作区的另一批修改已加入 `TrySuspendAsync` 条件写入。本轮保留该实现，撤销替代的锁内回调和专用测试，避免叠加机制；其余并行后台服务、API、前端改动未纳入本轮运行时验证。
- 验证：本批隔离副本 Debug 全套与 Release 全套加最终 Kernel 复验均为 896 通过、61 条件跳过（含浏览器 E2E 57 项）；两种配置构建均零警告、零错误；作用域内 `dotnet format` 校验通过、改写 0 文件；CLI 安装/插件启停/主题切换与宿主健康/安装向导/首页/404 冒烟通过。
- Git：本批独立提交在 `codex/architecture-lean`，接续 `f97d9713`；9 个源码/测试文件及本接续记录，生产代码净减少 26 行，没有新增 SDK 接口。补丁单独同步回主工作区，保留其他任务改动和暂存区。当前分支与并行任务完成情况以 Git 为准。
- 证据：`/Volumes/NetPress-Mac/docker-tt5/architecture-lean/review/` 保存红绿测试、构建/格式/冒烟日志、TRX、补丁与验证清单；产物继续在外置盘，复用数据库容器与命名卷。

---

# 当前批次已完成：MySQL 8.4（2026-11-18）

`codex/mysql-84` 已实现官方 MySQL 驱动、三库查询兼容层、独立迁移及宿主/CLI 接线，保留 SQLite/PostgreSQL。三库共用测试覆盖插件钩子顺序、提交可见性、否决回滚、并发冲突、插件自建表和整数主键外键。Debug/Release 构建零警告；两轮全测各 885 成功、61 条件跳过，末次插件修复另有 Release 三库复验，格式、模型一致性、真实 CLI/宿主冒烟通过。详细范围与证据见 [MySQL 实施记录](mysql-support.md)。

用户存储约束已写入 `agent.md`：构建测试用 Docker，产物及报告在外置盘；数据库用 Docker 本地专用卷并持续复用，删除容器时同时删专用卷。MySQL/PG 测试容器继续保留。已有 `docs/plan/33-collaboration.html` 及并行架构任务同步回来的工作区改动未包含在本批提交中；当前分支和提交状态以 Git 为准。下方旧编辑器记录供后续任务使用。

---

# 架构精简改进 · 2026-11-18

- 用户约束：底层高效、短小精干，业务规则留在所属模块；本轮优先修正真实一致性问题。
- Shell：候选构建成功后先持久化描述，再发布运行时；保存失败释放候选并保留旧 Shell；刷新只接收更新版本。CLI、安装向导、插件熔断及恢复均走同一路径，删除原先失败后补偿状态的逻辑。
- 内容：删除、术语计数和待投递任务共用事务；批量删除通知等到整组提交；回滚清除 EF 跟踪状态，支持同一作用域继续写入。普通同步钩子保留原取消与异常策略。
- Webhook：SDK 只新增两方法的 IContentCommitParticipant；内容发布/删除的任务经现有 IJobQueue 在内容事务内入队，沿用 jobs 表和投递重试。事件选择、设置和 HTTP 逻辑仍留在 Webhooks 模块；评论钩子语义未扩展。
- 架构门禁：补齐 Forms、Membership、SeoEnhancements，并比对解决方案与实际插件项目，防止新增插件漏检。
- 保留边界：发布入口的业务动作、编辑器 schema/codec 格式语义继续由各自模块负责。数据库方言由并行 MySQL 任务维护，不纳入本批独立提交。验证副本同步了该任务的最新搜索 SQL 修复。
- 验证：Debug 全套和 Release 全套加相关项目复验均为 895 通过、61 条件跳过（其中浏览器 E2E 57 项）；两种配置全量构建均零警告、零错误；本批格式与分析器检查、CLI 安装/启停插件/主题切换、宿主安装向导/首页/404 冒烟通过。
- Git 与证据：本批使用 codex/architecture-lean 独立提交；主仓 codex/mysql-84 的并行 MySQL 暂存及未提交修改保持，架构补丁单独同步回工作区；本批生产代码净增 71 行。日志、TRX、独立补丁与验证清单在 /Volumes/NetPress-Mac/docker-tt5/architecture-lean/，正式构建产物仍在外置盘，临时测试库使用容器专用目录。

---

# NetPress 接续记录 · 2026-11-17 主题复刻、编辑器复核与优化

## 当前入口

- 当前目标扩大到 Twenty Twenty-Five 的主要访客页面、主题面板和可视化编辑流程。对照现有 WordPress 参考站核销已有证据，补齐实际差异，仅保留有明确产品或架构依据的差异。W233–W237 已对照验收主题已冻结的主要流程。W237 完成四个取色入口、精确透明度和跨面板草稿色板，访客首页、空搜索及 404 完成两站两宽冒烟。
- 十二个访客状态、六个设计入口、跨页草稿、按项发布、移动触摸预设中的模板返回回焦和桌面拖放均有实站证据。块编辑器专项后，已按用户指定的 GPT-6 Astra `xhigh` 审查落实两项优化。实体手机 Safari 的软键盘、原生触摸拖放及辅助功能仍待真机验证。
- Mac 主仓库：`/Volumes/TOSHIBA/Projects/NetPress`，分支 `codex/twentytwentyfive-default`。历史记录里的「G 盘 `artifacts/...`」均从这个仓库根目录解析。APFS 镜像是 TOSHIBA 上的 `artifacts/.mac/netpress.sparsebundle`，挂载点 `/Volumes/NetPress-Mac`；本地浏览器工具可执行 `source artifacts/.mac/use.sh` 恢复。
- 后续开发复用同一个 `netpress-tt5` Compose 项目。日常执行 `bash eng/dev/reuse.sh start`、`bash eng/dev/reuse.sh sync` 及 `bash eng/dev/reuse.sh shell`。Ubuntu 工具、依赖缓存、构建副本集中在 `/Volumes/NetPress-Mac/docker-tt5`，WordPress 参考站为 8096，本站验收端口为 5518。用 `stop` 结束本轮并保留容器与数据库。只有镜像里的系统依赖需要更新时才运行 `rebuild-dev`。证据落在 TOSHIBA 的 `artifacts/w235-t/`、`artifacts/w236-t/` 等对应批次目录，一次性夹具和较大的构建副本集中清理；工具链和缓存供后续复用。详见[开发环境说明](../../eng/dev/README.md)。

### 代码优化审查

- 基准 `18d6c7b5`。GPT-6 Astra `xhigh` 确认站点取色器首次打开会加载整套块编辑器资源，并发现 RGB／HSL 通道拖动会在松手前多次写历史。站点取色器现在按需加载自身资源，继续共用原来的 Preact、SDK、取色组件及提示样式。普通块编辑、经典编辑、修订和旧取色导出均从后台 import map 成功解析。
- 1440px Chromium 与 390px WebKit 的首次打开均从 16 个请求、4,277,485 字节降至 6 个请求、402,165 字节。两宽均按 Resource Timing 中编辑器目录资源的解码体积统计，减少 90.6%。桌面滑条和数字拖动的四个采样均保留原草稿，释放后一次撤销还原精确原值。WebKit 触摸点按滑条也能一次撤销。键盘步进、直接数字输入和精确透明度正常。
- 两宽复验四个全局取色入口、草稿色板、Escape 回焦、审阅保存及匿名回读。普通块检查器的透明文本颜色即时生效，列表、表格保存重开和自动保存回归通过。Debug／Release 构建零警告，测试各 865 项通过、67 项按条件跳过。前端构建、lint、类型检查、编辑器 1134 项、NP/UI 265 项、格式检查及 CLI／宿主冒烟通过。脚本、截图、两端测量和门禁日志见 `artifacts/editor-optimization-mac/verification.json`。

### 块编辑器专项

- 基准 `1058f608`。按旧 45 项关闭条件复用截图与回归。审查块编辑器外壳、画布、侧栏、列表、保存及异步预览源码，结合实站两宽集中确认 ED-MAC-A–F。发布前后接管并归还焦点，窄屏 Tab 围住面板，Esc 沿用本站保存面板行为。复制拒绝会选择地址。无效 JSON 保留当前缓冲，统一阻止用旧正文退出、预览或保存，同时保留无修改源码往返的撤销记录。
- 预览测高将含 vh 的基准与缩放结果分开。起始样板从实测循环收敛到稳定状态。快速文本输入后的工具栏移动、列表菜单移动和列表拖放可单独撤销。绑定按钮回归关闭时销毁画布，防止测试退出后的预览回调。实测发布后匿名回读、桌面拖放和手机面板、表格三行与保存重开，以及 10 秒后的自动保存请求。
- 冻结、截图、浏览器结果及门禁在 `artifacts/editor-audit-mac/verification.json`，编号见[编辑器审查台账](45-editor-issue-audit.html#mac-editor-followup)。三个既有 Compose 容器继续复用。
- 门禁通过。Debug／Release 构建零警告，测试各 865 项通过、67 项按条件跳过。编辑器 1134 项、NP/UI 265 项。格式检查、前端构建、lint、类型检查及 CLI／宿主冒烟已完成。

### TT5-W237

- 基准 `7d77400b`。对照 Docker WordPress 7.1.3／Twenty Twenty-Five 1.5，确认自定义调色板、元素及区块颜色、边框颜色的四个原生选择器差异。四处及 W235 的阴影统一使用编辑器取色器和焦点管理。自定义调色板新增黑色后进入详情，从色样直接编辑。分边、预设、背景渐变和样式仍可使用。实时色板保留既有站点导入的颜色。额外保留高级字段以接受 NetPress 已有的颜色令牌引用。
- 1440px Chromium 和 390px WebKit 触摸视口都通过四个入口的打开、无效输入、精确透明度、Esc 回焦，以及草稿自定义色在区块颜色与边框中的即时引用。发布后重新打开边框可读到已保存的值。两宽验收新增、改名、删除和撤销及现有渐变。#88336688 逐字节保留。桌面拖动透明度只产生一次撤销。发布前访客保持旧值，统一审阅保存后才读到新的段落、链接、边框颜色和线型。两宽发布均为 200。正式宿主复验 W235 阴影回焦及颜色选项换行。
- 首页、空搜索及 404 两站两宽 12 次请求和截图通过。继续复用 W170／W171 访客矩阵和 W208／W209 回退模板，W233／W234 设计及合并草稿，W236 指针拖放、列表插入及历史。实体手机 Safari 的输入法、原生拖放与辅助功能仍待。证据见 `artifacts/w237-t/verification.json` 及[主题台账](47-twentytwentyfive.html#style-color-pickers)。
- 门禁：Debug／Release 零警告，各 865 项通过、67 项按条件跳过、0 失败。编辑器 1128 项，NP/UI 265 项，构建、lint、类型检查、格式检查及 CLI／宿主冒烟通过。编辑器首轮有一次测试夹具卸载后的异步预览异常，完整复跑通过，编辑器专项继续核对预览销毁。

### TT5-W235／W236

- W235 基准 `a2332f1c`，WordPress 7.1.3／Twenty Twenty-Five 1.5 继续使用原有 Compose 容器。通过 W235-A、B、C。阴影层复用编辑器取色器，支持色彩平面、色相、透明度、格式切换和精确输入。层的四个尺寸各自可选 px、em、rem、vw、vh。已有网页可渲染的阴影及原始 CSS 继续回读。参考站的通用选择器还列出百分比，浏览器不接受百分比 `box-shadow`，本站提供可渲染量纲。
- 1440px Chromium 与 390px WebKit 触摸预设实测两个 Esc 回焦、无效输入不写草稿、选中的阴影经审阅发布及刷新回读。桌面拖动透明度只产生一次撤销并保留原 RGB。匿名首页在发布前读到旧阴影，发布 200 后读到带透明度的混合单位。区块空白自定义字号以 `rem` 打开，分别保存并重开显式 `24px` 和 `1.25rem`。源和截图见 `artifacts/w235-t/verification.json`。
- W236 复核原版和本站的 390px 列表插入。原版保留与视口等宽的列表层，焦点进入覆盖层下的画布。本站的全宽列表将画布设为 inert，触摸菜单插入后收起列表，让新区块可见并能立即输入。键盘插入保留列表焦点，可连续操作。另验 1440px 列表指针拖动及撤销、重做。封面特色图取色、媒体与文本转换、列表 HTML／文本粘贴分别复用 W114、W110 和 ListView 回归。实体手机的原生拖放、软键盘与辅助功能仍待真机。详见 `artifacts/w236-t/` 及[主题范围台账](47-twentytwentyfive.html#current-parity-scope)。
- 门禁通过。Debug／Release 零警告，各 865 项通过、67 项按条件跳过。样式 HTTP 专项 8 项，编辑器 1128 项，NP/UI 264 项通过。还原、前端构建、lint、类型检查、格式检查及 CLI／宿主冒烟通过。格式命令在加载工作区时打印既有警告，退出码为 0。保留容器与工具缓存，复用外置盘 APFS 构建区。

### TT5-W234

- 基准 `0b13df4a`。对照 Docker 内的 WordPress 7.1.3／Twenty Twenty-Five 1.5，复用 W233 的六个入口与断点证据。原版桌面 Identity 和 Styles 画布均读到未发布的标题及 Evening；原版手机 390px 两个面板均不自动显示画布。本站保留手机 Styles 的预览按钮，Identity 不增加独立的手机画布。
- W234-A：在同一站点编辑会话、同一个活动主题内，两种画布共享样式与站点标识草稿。预览不写站点或浏览器历史。1440px Chromium 实测 Identity 和 Styles 都显示草稿标题与深色 Evening，390px WebKit 触摸预设的 Styles 预览也显示两者。WebKit 从 Templates 返回时焦点回到 Templates。另验两个宽度分别发布标题、样式，均返回 200；访客首页发布前保持一致，发布标题后背景仍白，发布样式后才变深；访客标语始终是发布值，站点标识里的未选标语可继续编辑。原版热身后的持久化指纹一致。
- W234-B：主仓的 Aspire SDK 与 Hosting 包统一到 13.6.5，使默认安全审计可通过。全仓 ESLint 和 Stylelint 的旧报错已处理。Compose 的三项服务停止、再次启动前后的容器 ID 一致，Ubuntu 缓存复用了 278 个前端依赖。截图、实际发布请求和测试日志按 `artifacts/w234-t/verification.json` 索引；台账见[草稿合并预览](47-twentytwentyfive.html#combined-site-draft-preview)。
- 门禁：Debug／Release 构建均零警告，全量各 865 项通过、67 项按条件跳过、0 失败。另验 8 项样式预览 HTTP 回归、两宽 Chromium 设计 E2E、CLI 建站和宿主 `200／200／404`。带安全审计的还原、格式检查、前端构建、全仓 lint 与类型检查通过。按钮卸载时的提示定时器已修复，编辑器在外置 APFS 上用 Mac 的离线缓存、默认测试方式通过 1128 项；NP/UI 在 Ubuntu 通过 264 项。原始输出见 `artifacts/w234-t/checks.tar.gz`。
- 390px 证据来自 Chromium 触屏和 WebKit 的 iPhone 13 设备预设。实体 iPhone 的 Safari、软键盘和系统级辅助功能仍属真机条件。此处关闭设计侧栏、回焦、站点标识与样式的本阶段清单；其他编辑器批次按其冻结台账独立跟进。

### TT5-W233（`0b13df4a`）
- TT5-W233 基准 `403d1b36`，分支 `codex/twentytwentyfive-default`。独立样式仓库在 `artifacts/twentytwentyfive/wp-parity/worktree-site-styles-d3a6d84a`，游离 HEAD `3832d587`。两处迁移时均无暂存。交叉核对 `SiteEditorPage.razor`、`ThemeDesignSettings.razor` 和 `site-editor.css`，独立仓是早期样式壳，主仓已包含后续样卡、预览和历史行为；采用主仓实现。原始差异见 `artifacts/w233-t/mac/migration/`。
- A：两站 1440／390px 的 Design 六行均为 40px，均有前置图标，四个目录带箭头；桌面 Identity 与 Styles 标记当前项。B：本站两宽确认六入口同文档、浏览器前进后退和回焦；手机 Templates 的独立返回按钮一次回 Design 并聚焦 Templates，Author 仍可进入原目录筛选。760／761／781／782px 显示手机布局，783px 恢复桌面且没有横向溢出。另验桌面键盘焦点框与减少动效。参考 WordPress 7.1.3／Twenty Twenty-Five 1.5 的三份源码指纹与冻结记录一致。
- C：两宽实测 Styles、标题、标语与 Logo 在 Styles／Identity 往返时留在同一页面会话，无离开确认，Logo 缩略图可恢复。审阅分别从 Identity、Pages、Templates 发布标题、样式、标语，各返回 200；前两项不改标语，后续仍可编辑标语再发布，未勾选的 Logo 保持草稿。无登录的首页在发布前完全一致，样式发布后背景由白变为 Evening 的 `rgb(27, 27, 27)`。桌面模板画布在同一文档读到未发布的站点标题；手机另验 Author 目录往返及有草稿时的模板回焦。参考站持久化指纹一致。结果汇总为 `artifacts/w233-t/mac/verification.json`，详细 JSON、截图及复跑脚本在同一目录。
- 门禁：Debug／Release 构建零警告；两配置全量各 869 通过、61 条件跳过及 1 条安装向导默认时区断言失败。仅对测试进程设置 `TZ=Asia/Shanghai` 后，双配置的 5 条安装向导用例均通过。另验新增两宽 E2E、`dotnet format`、CLI 建站、宿主状态／首页／404、前端构建和类型检查；编辑器 1128 项、NP/UI 264 项、本批 lint 通过。全仓 lint 仍有本批未改文件的 10 处错误。原始还原受 Aspire 13.6.2 安全审计阻断；全量门禁只在隔离副本验证 Aspire 13.6.5，主仓未更改依赖版本。输出见 `artifacts/w233-t/mac/checks.tar.gz`。
- 当时的待办：Aspire 审计、全仓 lint、WebKit 手机视口与叠加两种草稿的画布交给 W234。提交范围不含 `docs/plan/33-collaboration.html` 或迁移的独立样式仓库。

### 早期批次

- TT5-W232 基准 `14a1ab66`，Docker 原版 8096，本站隔离 5513。核读原版 ScreenRoot、样卡和站点级样式手册入口，直接对照两宽全部七个总览入口、样卡与画布。合批拆开样卡和浏览入口，补图标分组及区块说明，样卡随实时调色板、背景渐变及侧栏宽度更新。本站两宽通过往返焦点、预设回显、渐变撤销重做和手册历史。桌面发布 200，预览旧修订后返回当前草稿，匿名手机读到发布值。G 盘 `artifacts/w232-t/verification.json`，台账 `#styles-overview-sample-and-navigation`。接续复用 W15、W160 的共享外壳和 W232 的真实截图，集中核对设计主页与横跨样式、标识、页面、导航、样板和模板的侧栏入口。先读安装版路由、导航项及移动返回源码，两宽验证图标、当前项、入口尺寸、焦点和往返深链接，再冻结尚未验收或发生回归的差异。临时目录继续用 G 盘。

- TT5-W231 基准 `b53060d5`，Docker 原版 8096，本站隔离 5512。先核读安装版风格选择、属性层级、键盘及动效源码和主题 JSON，再以两站两宽验证整页。合批完成三类卡片、各自默认、组合预设、跨入口回显和发布。本站两宽通过画布、撤销、焦点及减少动效，桌面审阅发布 200，重开与两宽访客读到 Noon、Fira Code 和 Vollkorn。HTTP 覆盖样式手册主题双色、独立默认及旧单变体。Debug／Release 各 870 通过、59 跳过，NP/UI 263 通过。G 盘 `artifacts/w231-t/verification.json`，台账 `#style-variation-cards-and-combinations`。接续核对「样式」总览的缩略图、访客画布及与浏览样式和手册的往返，复用 S02、W168、W212 和 W231。每个页面均核读 Docker 安装版相应组件、状态变更和保存路径，再集中记录并修复差异。测试临时目录继续用 G 盘。

- TT5-W230 基准 `8113288a`，Docker 原版 8096，本站隔离 5511。核读安装版全局 CSS 页、区块 Advanced、WP CSS 封装及 REST。两站两宽操作后合批修复合法比较符、两类错误、区块实时输入以及变体／设备／伪状态范围，并保留主题生成的区段样式。本站两宽通过输入、键盘、预览、清除与撤销，手机实际提交非法内容返回 422 且文本留在编辑器。桌面发布和全局清除均 200，匿名 1440／640／390 实测有效范围，平板 Outline 悬停独立。两配置全量各 868 通过、59 跳过，各一项现有主题安装测试失败。两配置独立复跑主题安装 5 项均通过。NP/UI 263 通过，原版持久化指纹一致，夹具已清理。G 盘 `artifacts/w230-t/verification.json`，台账 `#additional-css-global-and-block-scopes`。接续核对「浏览样式」及其风格组合、配色和排版入口。先复用 S02 与样式手册已有证据，核读实际 `screen-style-variations`、预设来源及切换源码，对照两宽下当前缺证据的卡片、详情、预览、返回和发布流程，冻结整页差异。临时目录继续用 G 盘。

- TT5-W229 基准 `80d4ebff`，Docker 原版 8096，本站隔离 5510。核读安装版 `ScreenLayout`、DimensionsPanel、原版 PHP 根布局和 TT5 主题设置。两站 1440／390 对照整页后，合批实现正文和宽幅单位输入、分轴／四边内边距、区块间距、逐项与全部重置，将主题布局选项移入同页折叠区。本站两宽通过鼠标与触控、撤销、回焦、双向转场及减少动效。桌面发布 200，重开与匿名访客页读回。非对称 5%／34px 在两宽的全宽块仍贴齐视口，原有作者的独立留白保持，另验手机草稿预览和区块尺寸隔离。双配置各 868 通过、59 跳过，NP/UI 263 通过。原版已发布样式指纹一致，隔离夹具已清理。G 盘 `artifacts/w229-t/verification.json`，台账 `#global-layout-dimensions-and-root-spacing`。下一页核对「样式 → 自定义 CSS」及区块详情里的独立 CSS 入口。复用 S05 保存链证据，补读安装版编辑器、本地样式作用域与校验源码，两宽核对输入行为、错误反馈、实时预览、交叉保存、恢复及访客渲染，再冻结整页问题批量实施。临时目录继续用 G 盘。

- TT5-W228 基准 `468c4b99`，Docker 原版 8096，本站隔离 5509。先核读区块排版、尺寸、边框与组合控件的安装版源码，在两站两宽实际操作按钮、段落、图片和组合后冻结。合批修复字体与字形、字号预设和自定义、两轴与四边尺寸、边框锚定弹层与圆角拆分，以及旧格式读取和当前范围替换。本站两宽通过样例、重置、撤销重做、键盘和触摸，桌面审阅保存 200，重开与匿名样式表读回。HTTP 回归覆盖旧平板简写。双配置各 867 通过、59 跳过，NP/UI 263 通过。本站字号自定义默认 px，原版默认 rem。原版样式指纹一致，隔离夹具已清理。G 盘 `artifacts/w228-t/verification.json`，台账 `#global-block-style-typography-dimensions-and-border`。接续核对「样式 → 布局」整页，复用 TT5-S01～S06 的画布与发布证据，核读安装版 `editor.js` 的 `ScreenLayout` 和本站布局设置入口，在两宽对照内容宽度、宽幅、站点留白、区块间距和重置，记录完整差异后再批量处理。临时目录继续用 G 盘。

- TT5-W227 基准 `b2fd2ec5`，Docker 原版 8096，本站隔离 5508。核读安装版区块全局样式的目录、变体、样例、状态和草稿路径。两宽复查 98 项目录与六种代表区块。完成单列目录、变体内页、独立真实样例、设备与伪状态、紧凑选择器和分组重置。本站两宽验证平板悬停、与手机隔离、组重置和一次撤销、键盘、减少动效和样式手册往返。桌面审阅保存 200，重开与匿名 CSS 均读到预期状态值。原版持久化指纹一致。G 盘 `artifacts/w227-t/verification.json`，台账 `#global-block-style-screens-and-scopes`。接续复用本批和 S09D 的整页证据，集中处理同一详情里仍可见的字体和字号双重输入、Appearance 绑定、分轴尺寸和边框编辑；使用实际安装版各组面板源码、覆盖矩阵和桌面／手机操作冻结余项。临时资料继续用 G 盘。

- TT5-W226 基准 `b7d4e933`，Docker 8096，本站隔离 5507。核读安装版阴影预设和层编辑器，合批完成分组列表、预设详情路由、默认编辑重置、编号新增、确认移除与单层锚定编辑。本站两宽实测触控、键盘、层方向、透明度、回退、减少动效和撤销。桌面两次审阅保存 200，按钮样例、匿名 CSS、重开、旧主题设置页及旧双层预设 HTTP 回归通过。本站使用系统选色控件和数字透明度，原版在弹层内另开色板。Debug／Release 各 865 通过、59 跳过，NP/UI 263 通过。原版样式指纹一致，本站临时运行时和测试数据已清理。G 盘 `artifacts/w226-t/verification.json`，台账 `#global-shadow-presets-and-layers`。后续以「样式 → 区块」为页面单位，先用真实两站核对区块目录、变体详情、可用工具与样式手册交叉入口，并读安装版对应导航、工具与保存源码。复用本批按钮阴影证据，记录仍使用展开表单的交互后统一冻结。临时目录继续用 G 盘。

- TT5-W225 基准 `15eee431`，Docker 8096，本站隔离 5506。核读背景 ToolsPanel、拾色器和原版样式引擎。图片／颜色／渐变改为三行共享弹层，支持逐项、全部重置和一次撤销。三项可叠加，旧格式按旧样式渲染，编辑后采用新格式。本站两宽验收三层、重做、回焦及 W224 图片焦点，桌面旧主题设置页回归通过。三次审阅保存均 200，匿名端组合／单项重置／全重置读回正确，原版样式指纹一致，夹具已清理。Debug／Release 各 864 通过、59 跳过，NP/UI 263 通过。G 盘 `artifacts/w225-t/verification.json`，台账 `#global-background-tools-and-layers`。下一批复用 S07D 的阴影历史证据，先核读 Docker 原版阴影预设和层编辑器，再在真实两站检查「样式→阴影」卡片、层编辑、重置、选择、预览和发布。临时目录继续用 G 盘。

- TT5-W224 基准 `8f523fb4`，Docker 8096，本站隔离 5505。核读安装版背景和焦点源码，使用同两张主题 WebP。合批完成背景图选项弹层、实时焦点拖动和回焦、覆盖／包含／平铺、单位、重复与固定、替换和清除。本站两宽验收触屏、鼠标、键盘、取消、撤销重做，桌面发布及清除均返回 200，重开和访客 CSS 读回，清除重新显示原渐变并保留媒体。原版样式指纹一致，两边运行夹具已清理。Debug 863 通过，Release 首轮插件包同步一项断言，独立复验该类两项通过，NP/UI 263 通过。G 盘 `artifacts/w224-t/verification.json`，台账 `#global-background-image-controls`。下一批复用 W223／W224，集中核对同一内页的背景色、渐变行及增减选项菜单，先实测原版 Background options 管理与颜色、渐变的组合，再查本站草稿和控件复用。临时目录继续用 G 盘。

- TT5-W223 基准 `0b5c1627`，Docker 8096，本站隔离 5504。核读原版调色板编辑、角度控件与色标弹层源码，在两宽集中修复锚定编辑、嵌套选色回焦、角度手势和预设详情／逐项及批量移除。本站两宽通过调色板、按钮、背景及 W222 色标回归。桌面审阅保存 200，重开和匿名 CSS 同值，已发布预设改名可撤销。Debug 863 通过，Release 首轮插件安装锁一项，独立复验该类五项通过，NP/UI 260 通过。两站夹具数据已清理或未持久化。G 盘 `artifacts/w223-t/verification.json`，台账 `#palette-popovers-and-angle`。后续集中核对「样式→背景」的选图、焦点拖动、大小、重复、替换与清除，先比对安装版相关背景组件和 `ThemeDesignBackground.razor` 数值入口，交叉查 TT5-S07C 已有证据及 W115 的封面焦点可复用实现。临时目录继续用 G 盘。

- TT5-W222 基准 `9adb0a93`，Docker 8096，本站隔离 5503。核读原版渐变轨道移动、选色、键盘和旧解析器，以及本站调色板、元素和背景三个调用方。修复扫过邻居、Esc 和失焦取消、取消后松手误加点。本站 1440／390px 通过三个入口、硬边、焦点、触屏、撤销重做，桌面审阅保存、重开和匿名 CSS 读回通过。原版数据库指纹不变，请求夹具和本站隔离运行时已清理。Debug／Release 各 863 通过、59 跳过，NP/UI 256 项通过。G 盘 `artifacts/w222-t/verification.json`，台账 `#gradient-stop-gesture-cancellation`。W08 排版动效已由 W10 核销。后续集中查看调色板内页的新增／编辑／选色弹层、角度转盘、键盘和焦点。复用本批两宽截图和安装版 `components.js:36444–37199`，核对 `ThemeDesignElementColors.razor` 和背景选择器的共享范围，再冻结页面差异。临时目录继续用 G 盘。

- TT5-W221 基准 `c15389f3`，Docker 8096，本站隔离 5502。核读原版样式手册各来源、初始配置与作者草稿。两宽对照并合批修复颜色及渐变分组、总览、Midnight 双色、默认预设与透明度。本站两宽实际添加、撤销重做和回退，桌面走审阅保存，重开与匿名 CSS 已核实。Release 全量一项大主题包上传 422，独立目录复验该类 3 项通过，Debug 全量 863 通过，最终样式手册双配置定向通过。原版请求夹具和本站测试数据库已清理。G 盘 `artifacts/w221-t/verification.json`，台账 `#style-book-palette-origins`。后续查 W7 记录的全局样式渐变多色标拖放是否已被后续批次核销，以原版站点编辑器和本站 `theme-gradient-track.ts` 的实际操作、键盘、触摸和保存证据为准。临时文件继续用 G 盘。

- TT5-W220 基准 `25217bb2`，Docker 8096，本站隔离 5501。核读原版样式手册分类、样例与选择以及相关区块示例源码。两宽对照总览、颜色、排版和区块，完成分组、三个缺失样例、空站音视频和文章术语预览，以及排版样卡修复。本站四组空站和发布内容通过，另在最终宿主验证桌面键盘和手机触摸回退、Logo、视频封面和真实动效。双配置各 863 通过、59 条件跳过，最终定向复验通过，NP/UI 254 通过。G 盘 `artifacts/w220-t/verification.json`，台账 `#style-book-catalog-and-specimens`。默认色板对照结束，后续按 `editor.js:79652–79696,80367–80418` 从实际作者草稿核对样式手册的主题、自定义颜色和渐变，以及不同样式变体中的预览。继续使用 G 盘临时目录。

- TT5-W219 基准 `2a4e65d0`，Docker 8096，本站隔离 5500。核读安装版登录、重置令牌、密码控件及登录样式。合批修复公开找回与设置新密码的回跳、过期及重放保护、设密页尺寸、显隐、生成和强度。两站 1440／390px 四组，加本站 390px 后台，共五组实际邮件重置与重新登录。原版过期由调整隔离用户的凭据时间验证并立即恢复，本站在隔离测试中验证过期与替代。Release 863 通过、59 条件跳过。Debug 首轮的旧模板断言更新后定向两项通过。隔离邮件和数据库已清理。G 盘 `artifacts/w219-t/verification.json`，台账 `#public-account-password-recovery`。继续用实际 Twenty Twenty-Five 模板与编辑器入口和冻结矩阵交叉核对，选尚缺真实操作与源码证据的具名页面或编辑流程，集中记录差异后成批修复。测试临时目录继续用 G 盘。

- TT5-W218 基准 `4db27598`，Docker 8096，本站 5498。核读原版实体审阅和条件输入，完成站点模板与部件的查询字段输入、按目标文章勾选保存和版本冲突处理。两站 1440／390px 四对实测，本站八次条件写入 200，另验两宽访客三阶段读回与普通正文语义。双配置各 861 通过、59 跳过，编辑器 1128 通过。G 盘 `artifacts/w218-t/verification.json`，台账 `#site-editor-query-field-review`。下一批可补 W212 的真实找回与重置。预查原版无效令牌回找回页，本站 GET 仍渲染设密表单，证据为 `artifacts/w218-t/w219-account-preflight.json`。核读原版登录状态机和本站具名模板、令牌、回跳及邮件投递路径，用隔离的本机邮件仿真夹具联测有效和无效状态。临时文件继续在 G 盘。

- TT5-W217 基准 `43645fd3`，Docker 8096，本站 5498。核读安装版查询活动行、元字段与实体保存，修复普通内容编辑器的查询绑定段落／标题输入、权限与实体草稿隔离。两站 390／1440px 四组通过，包含目标字段撤销重做、再次选中、只存宿主、重开及访客读取。双配置各 861 通过、59 跳过，编辑器 1127 通过。G 盘 `artifacts/w217-t/w217-accepted-both.json`，台账 `#query-field-drafts-in-content-editor`。下一批优先做站点编辑器的查询字段集中保存。原版真实具名模板已经确认审核面板列出目标文章、独立写入 200 且重开可见。本站对应具名模板仍只读，两站证据分别为 `reference-site-editor.json` 和 `netpress-site-editor.json`。复用相关文章讨论的审阅、版本冲突、选择与重试，保持普通正文的会话草稿语义。临时目录继续写 G 盘。

- TT5-W216 基准 `b3ca0159`，Docker 8096，本站 5498。W119 已覆盖 W117 的年月日档案缺口。本批核读原版导航选取、内容绑定和输出源码，补 N01b 原版正文与站点编辑器的真实 Edit／Back，合批修复内容别名更新、工具栏换目标和编辑后刷新回焦。21 组浏览器操作通过，两站夹具及原版临时固定链接设置已清理。编辑器 1127 项通过。G 盘 `artifacts/w216-t/accepted.json`，台账 `#navigation-content-link-permalinks`。接续可用实际安装的八张模板、七个部件，配合 W119、W170 的访客矩阵及 W210、W212 的站点入口，优先定位无实站证据的具名模板、具体交互和已发生回归。测试临时目录继续用 G 盘。

- TT5-W215 基准 `e0cf6588`，Docker 8096，本站 5498。W76 的扩宽差异已经由 W80／W81 补齐。本批实站确认 1920px 拖动过程中变到 782px，原版取消而本站曾在松手后误进编辑。集中修复尺寸变化、Esc 和指针结束回滚，回到原宽度可重新打开并返回。10 个常规状态、4 个中断、4 个动效状态，双配置各 860 项通过、59 项条件跳过。G 盘 `artifacts/w215-t/verification.json`，台账 `#site-canvas-resize-cancellation`。W214 的经典合成当前版本链接已核读，普通保存和发布通常产生匹配快照，缺匹配的历史数据需另找真实入口。下一批先把最近访客路由矩阵、当前主题目录入口及其按操作的证据拼在一起，避免把已由紧接下一章节关闭的早期差异列作当前工作。临时目录仍在 G 盘。

- TT5-W214 基准 `0404f661`，Docker 原版 8096、本站 5498。W166 已关闭 W165 的窄屏正文边距。本批对照实际修订 PHP、JS 与 CSS，修复经典比较作者和恢复区的两宽排布及触摸拖动。八组配对恢复和匿名读回、十组断点、本站可视历史和回焦通过。G 盘 `artifacts/w214-t/verification.json`，台账 `#classic-revisions-touch-and-layout`。触摸模拟用 45ms 间隔，极快注入的诊断记录另存。双配置各 860 通过、59 条件跳过，编辑器 1126 通过。接续先比对主题端页面与操作总索引，复用 W165–W168 修订和 W170 访客入口，优先查尚未有实站证据的操作或可复现回归。经典比较选择没有正式快照的当前正文时的链接是一个源码待核项，需要先验证是否存在正常业务入口。测试临时目录在 G 盘。

- TT5-W213 基准 `e4fac850`，Docker 8096，本站 5498。W13 已完成普通草稿、定时、私密地址，本批补 W14 的评论审核角色。核读原版 REST、能力映射、后台行及单篇模板，修复后台不当的文章编辑链接和缺失私密评论锚点，限制仅审核角色读密码文章的单篇评论树。20 组会话、412 个状态以及实际解锁和快速编辑通过，夹具已回收。G 盘 `artifacts/w213-t/verification.json`，台账 `#comment-review-content-links`。双配置构建零警告，首轮全量的翻译位置和访客夹具问题已定向验收。下一批继续以原版工作区与既有两宽证据为基础，核对后续台账是否覆盖 W165 记录的窄屏修订正文边距；确认差异后按独立页面整批安排。

- TT5-W212 基准 `628cbf06`，Docker 原版 8096，本站 5498。核读安装版样式手册、全局样式与登录源码，恢复样式手册及账户具名模板，批量修复手机前进后退的面板和焦点、旧预览迟到导致加载提示消失。样式手册原版与最终本站各 22 项通过，另验 390×540／390×900 历史、桌面交错加载、两宽登录与三种账户表单。桌面正常动效 300／70ms，减少动效无对应动画。G 盘 `artifacts/w212-t/verification.json`，台账 `#style-book-mobile-history-and-named-templates`。工作区已有 `docs/plan/33-collaboration.html` 改动和未跟踪 `AGENTS.md`、`CLAUDE.md`、`tmp/`、图标缓存，保留。接续核销实际模板与站点编辑器入口，复用 W212 手册结果及 W209 阅读路由、W210 模板往返和 W211 查询面板证据。W12 曾记录登录角色访问未发布普通地址的区别，继续前先核对后续台账有无覆盖该路径。

- TT5-W207 基准 `8640af29`，Docker WP 8096，本站 5498。核读列表快捷键、模板部件实体和集中保存源码。补齐从一个模板的正文对已展开但未激活部件触发插入，操作后激活部件并把列表焦点交给新行，保留根文档与选区。1440／390px 两站验证部件撤销重做、页脚菜单、三区域分开写入、重开、匿名分类页。G 盘 `w207-freeze.json`、`w207-accepted-{wp,np}.json`，台账 `#inline-template-part-adjacent-insertion`。跨实体拖放与重复引用复用 W67／W124。后续以安装版的 8 个模板文件、7 个部件与实际站点模板变体为起点，对照 W46、W117、W170、W189–W192 等已有访客和编辑器证据，继续核对尚未被真实页面覆盖的入口和交互。

- TT5-W206 基准 `e73c5368`，原版 8096，本站 5497。核读实际安装版的相邻插入、列表键盘和拖放源码，统一画布与列表的同级默认块。修复窄屏菜单插入后输入落不到新块、列表快捷键缺失、嵌套列表项与分栏入口。普通编辑器、站点编辑器和独立模板部件两宽六对实测，12 次保存 200 与重开，四对访客顺序，夹具已回收。G 盘 `w206-freeze.json`、`w206-full-{wp,np}.json`、`w206-accepted-{wp,np}.json`，台账 `#side-insertion-and-list-drop`。接续核对同一模板树内的页眉页脚引用、未激活部件的快捷键和跨部件插入／落点，复用 W67、W124、W142 的隔离夹具与按实体保存证据。普通同级拖放与独立模板部件已本批验收。

- TT5-W205 基准 `fb7386f3`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站复验 5496。核读原版仅列表右键、目标行和选区源码，批量修复菜单不提前选块、Esc 回原控件、复制与删除后列表焦点和未操作选区、分组与批注、移除锁隐藏删除。普通和站点编辑器在两宽通过，本站菜单仍有上移／下移。G 盘证据 `w205-freeze.json`、`w205-full-{wp,np}.json`、`w205-accepted-{wp,np}.json`，台账 `#block-list-context-menu`。接续复用 W107、W142、W172 的选区与插入证据，集中核对列表「在之前／之后添加」、画布转焦、嵌套可插入目标及拖放落点。区分列表与正文入口、普通文档和模板部件，验证保存及重开后位置。

- TT5-W204 基准 `99a98ff3`。安装版 WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5494。核读转换资格、原件引用和弹窗退出源码，合批修复创建样板取消回原菜单、成功关闭菜单与窄屏回到新引用。两端两入口两宽通过，真实无效图片块不能混合转换；原版窄屏列表保持可见，本站成功收起覆盖层。Debug／Release 各 856 项通过、59 条条件跳过，编辑器 1122、NP/UI 253。G 盘证据 `w204-freeze.json` 与四份 `w204-accepted-*.json`，台账 `#pattern-conversion-focus`。复用本批和 W91、W172 的选区证据，接续核对画布及列表右键菜单与混合选区，特别是键盘打开、Esc 回焦及进入其他区块弹窗的管辖范围。Docker 参考容器的数据库使用 tmpfs，重新启动后用 `w73-wp.cjs` 在该隔离容器初始化；临时产物仍写 G 盘。

- TT5-W203 基准 `0db012ca`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5493。核读安装版转换和选区源码，合批对齐分离后最后一块选中、创建条件及非同步单块来源标记。移除锁只允许创建非同步副本。两站两宽验收内层引用、覆盖值、撤销重做、保存重开、匿名页读回和内层更新，本站另验贡献者授权及集中保存回归。G 盘 `w203-freeze.json`、`w203-accepted-{wp,np}.json`、`w203-role-np.json`，台账 `#pattern-conversion`。继续核对原版同步转换完成后的编辑模式、混合多选及取消回焦，复用 `patterns.js:1519–1613` 与站点编辑器证据。临时文件写 G 盘，C 盘旧 Codex 索引已清理。

- TT5-W202 基准 `19190f2c`。原版 8096，本站 5493。集中保存支持同一原件跨引用路径复用、页面和嵌套样板勾选、独立写入、失败重试与版本冲突。两站两宽和两入口实测，本站补草稿、离开提醒、模板返回及增强导航。G 盘 `w202-freeze.json`、`w202-baseline-wp-*.json`、`w202-accepted-np-*.json`、`w202-conflict-np-site.json`，台账 `#pattern-entity-save`。接续核对分离外层样板时嵌套引用保留、相邻区块选择与锁，以及从区块创建样板的有效性和父级条件。

- TT5-W201 基准 `20b3b26c`。真实原版 8096，本站 5493。核读样板菜单、原件导航、嵌套返回及动效，完成选项菜单分离、同页原件画布、两宽返回、草稿与选区恢复及内层单独保存。G 盘 `w201-freeze.json`、`w201-reference-wp*.json`、`w201-accepted-np*.json`，台账 `#pattern-source-editor`。接续从 `w201-save-panel-{wp,np}-site.json` 出发，原版集中保存列出三个独立实体，本站工作区只登记页面。核对跨实体勾选、部分失败和重试，以及同一原件从多条路径进入时的唯一待保存项。

- TT5-W200 基准 `59802a08`。真实原版 8096，本站 5493。核读原件授权、引用锁和实例物化源码。合批验收分离确认与回焦、实例覆盖和绑定清理、空样板、草稿、锁、撤销重做、保存重开与匿名回读。真实贡献者可读公开原件，编辑上下文 403。G 盘 `w200-freeze.json`、`w200-accepted-{wp,np}.json`、`w200-role-accepted-np.json`，台账 `#synced-pattern-detach`。接续核对区块选项菜单中的分离入口、编辑原件在当前编辑器内的往返、嵌套引用和转换条件，沿用 W16、W31、W199 的证据。

- TT5-W199 基准 `a6d635eb`。真实原版 8096，本站最终 5492。核读复制、同步状态、删除和引用解析。两宽验收复制、改名、删除反馈、只读状态、打开画布实时更新及访客回读。原版打开的画布需重开才更新。G 盘 `w199-freeze.json`、`w199-sidebar-wp.json`、`w199-accepted-np.json`，台账 `#user-pattern-lifecycle`。接续优先用 W16、W31 的样板实例与权限证据核对 E-008 的剩余边界和 W161 的目录动作，再沿真实区块画布及匿名页验证。

- TT5-W198 基准 `e28e00cb`。真实原版 8096，本站 5491。核读主筛选标签和同步状态字段，改用常驻即时筛选，补齐重置、空态、分类切换首词与块编辑往返。两宽 8 对检查，本站另有来源与导出选择两宽、分类首词三种时序、翻页与既有目录四宽。Debug／Release 各 856 项通过、59 项按条件跳过。G 盘 `w198-freeze.json`、`w198-accepted-{wp,np}.json`、`w198-category-race-accepted.json`，台账 `#pattern-directory-filters`。接续复用 W161 分类操作、W48 详情、W16 覆盖和 W31 权限的证据，集中对照自建样板同步、复制、删除及其在页面画布与访客端的效果。

- TT5-W197 基准 `6fa6cebf`。真实原版 8096，本站 5491。核读安装版样板分类、字段、视图与编辑路由。合批处理 230px 网格和预览拖动、标题及同步状态表头、窄屏表格和偏好复位。G 盘 `w197-freeze.json`、`w197-verified-{wp,np}.json`、`w197-neighbor.json`，台账 `#pattern-directory-view-controls`。接续核对原版主筛选标签的操作、同步状态和来源的组合、空态及用户样板相关操作，复用 W161 的真实分类与批量夹具。旧临时产物迁移记录为 `c-temp-recovery-w197/move-report.json`。

- TT5-W196 基准 `e067e897`。真实原版 8096，本站 5490。核读 legacy DataViews 作者字段、无类型操作符、筛选状态、锁定侧栏、偏好和重置。两宽 24 个 WordPress 状态确认当前模板作者单选「是／不是」。补齐两入口、候选搜索、持久化、清除、锁定覆盖、移动侧栏及编辑返回。本站重开时展示筛选标签，原版初始折叠。G 盘 `w196-freeze.json`、`w196-wp.json`、`w196-verification.json`，台账 `#template-author-filter`。下一批以模板目录全流程回查及可见入口为基准，转到样板目录的作者、分类和视图属性与实际内页对照，参见既有 W06、W47–W52 的实现与证据。

- TT5-W195 基准 `975b8906`。真实参考站 8096，NetPress 5489。核读实际 legacy 模板目录、DataViews 列、排序、属性与选择。集中修复表头菜单、作者筛选及隐藏、合并主列、选择回显和窄屏网格／表格；390px 网格 332px，横向滚动时操作列固定。两宽验收编辑返回及持久化。台账 `#template-table-controls`，G 盘 `w195-freeze.json`、`w195-verification.json`、`w195-regression-accepted-np.json`。接续核对模板目录的作者筛选操作符、多选和标签清理、原版列菜单边界，与侧栏导航及搜索历史组合。参考 `edit-site.js:22761–23012,32800–32900,59709–59855` 与 `editor.js:27128–27153`。

- TT5-W194 基准 `2b0fa2f0`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5488。核读模板预览颜色、DataViews 网格断点、布局切换、偏好保存、表格和列表样式。集中修复默认／Midnight 卡片颜色、网格 230px 默认、移动可选尺寸、布局切换状态和紧凑缩略图。两宽 26 对目录状态、22 对预览、12 对滑块、两对访客，本站 5 个额外尺寸样本、两个拖动与编辑往返和 6 个近邻回归。台账 `#template-directory-style-and-size`，G 盘 `w194-freeze.json`、`w194-verification.json`。手机网格仍沿用本站目录边距。接续集中核对模板目录工具栏及表格列的切换、可用属性、排序、选择与移动布局，再核对与筛选和编辑返回的组合。参考安装版 `edit-site.js:34016–34219,58227–58355` 与本站 `TemplateWorkspacePage.razor`。

- TT5-W193 基准 `79d32bba`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5487。核读模板目录、BlockPreview、说明与作者字段、复位动作。集中对齐空模板、按说明搜索、1200px 缩略图及复位提示，保留列表选中和回焦。两宽 6 对预览、6 对作者、2 对说明搜索，一对复位、本站 6 项边界和 2 次样板回归。G 盘 `w193-freeze.json`、`w193-verification.json`，台账 `#template-directory-empty-and-reset`。原版空预览背景随主题全局颜色，本站空模板卡片是白色。接续集中核对模板目录的全局样式投影与默认／显式预览尺寸，涵盖网格、表格、列表及暗色变体，同时复验预览与编辑相互切换。源码入口 `block-editor.js:48479–48539`、`edit-site.js:57918–57938` 和本站 `EditorStylesPipeline.cs`、`TemplateWorkspacePreviewPipeline.cs`。

- TT5-W192 基准 `9c39376c`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5486。核读原版选择器、REST、Query Loop、归档标题与模板层级。补齐公开自定义分类法通用与指定术语创建、即时搜索、样例目录及 ID 层级。两宽 6 对画布、6 对匿名请求、6 次目录预览、两站 6 次创建、3 次即时搜索和 6 项边界。原版连字符分类法的画布标题为通用示例，本站保留实际术语名。证据 `w192-freeze.json`、`w192-verification.json`，台账 `#custom-taxonomy-template-archives`。接续核对模板目录的预览、说明、来源及复位，覆盖空模板、自建模板和修改后的主题模板。读安装版 `edit-site.js:57917–58025` 的预览及字段、`editor.js:27828–28009` 的复位行为，再对照本站 `TemplateWorkspacePage.razor` 与 `TemplateWorkspacePreviewPipeline.cs`。

- TT5-W191 基准 `af7a3c36`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5485。核读原版新旧创建菜单、实际排除已用目标的旧版选择器与单篇层级。先冻结文章、页面、活动的缺口，再补齐作用范围、即时查找、模板画布和访客选取。两宽 12 对画布、24 对匿名访问、12 次目录预览、两站 12 次真实创建、本站 4 次即时搜索与 7 项边界。NetPress 在画布保存时创建，原版在选择器提交时创建。临时插件、内容、模板已回收。证据 `w191-freeze.json`、`w191-verification.json`，台账 `#single-template-creation-and-routing`。接续可从安装版 `edit-site.js:56935–57060,58677–58798`、`template.php` 的 taxonomy 层级及本站 `TemplateDraftService.cs` 核对公开自定义分类法的通用／具体术语模板，复用 Events 与活动分类法。先取真实选择、编辑、访客和无目标回退基线。

- TT5-W190 基准 `147de358`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5484。核读安装版创建菜单、Query/PostTemplate、Query Title、REST 文章形式和模板层级。先冻结活动、图库、音频三个归档的创建、画布、目录和访客差异，再集中修复。两宽 6 对画布、6 对匿名访问、6 次目录预览、4 次朴素链接检查和 4 次创建后重开。兼容文章形式的原版下划线模板名，原版该分类法未公开 REST 新建菜单。临时插件、文章、模板已回收。G 盘 `w190-freeze.json`、`w190-verification.json`，台账 `#typed-and-format-template-archives`。接续可从原版 `edit-site.js:56803–56933` 和本站 `TemplateDraftService.cs` 核对单篇模板按内容类型及单个实体创建，复用 W41、W173 的单篇画布上下文，先对照真实创建、保存、匿名模板回退及目录。

- TT5-W189 基准 `c2ecbc6d`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5483。核读安装版 QueryContent、PostTemplateEdit 和 REST 分类过滤。修复默认查询的阅读条数、指定分类和标签画布的直接术语匹配，访客继续走主查询。首页、搜索、作者、日期、指定分类与标签两宽共 12 对画布、12 对匿名请求，分类／标签两站 16 次切换保存 200 并重开，夹具已回收。原版查询总数画布是固定示例，本站显示实际计数。G 盘 `w189-freeze.json`、`w189-verification.json`，台账 `#inherited-query-template-canvas`。相邻入口可核对自定义内容类型归档和文章形式归档的编辑器上下文、模板选取与主查询。读 `block-library.js:60727–60747`、`TemplateWorkspaceService.cs` 和 `QueryBlocks.cs` 后先采集真实对照。

- TT5-W188 基准 `04a6a941`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5482。核读安装版的动态标题、摘要、文章元字段与普通保存，真实输入证明普通查询标题与摘要只读。原版查询绑定段落会暂存他文元数据，普通宿主草稿保存不提交该数据。本站保留只读投影。批量修复空「阅读更多」可直接编辑、预览回包保留焦点与查询切换快约 300ms。390／1440px 两端四次保存 200，重开、撤销、匿名读回与夹具回收通过。证据 `w188-freeze.json`、`w188-verification.json`，台账 `#query-excerpt-field-ownership-and-inline-link`。接续以站点模板为入口，集中核对继承查询、不同请求实体的画布和前台对应。复用 W60、W62、W89、W90、W121 的证据，特别是 W121 已验的五套搜索设计、搜索词开关、角色和分页。普通文章编辑器的他文元数据暂存不外推至站点编辑器多实体保存。

- TT5-W187 基准 `7df8751f`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5481。先核读装机的文章、术语、评论模板，再集中修复按实体 ID 保留结果选择、临时筛掉时仅显示预览、恢复以及外层切换时重置子查询。两宽 28 对状态验证，本站草稿保存 200 并重开，两端临时数据已回收。证据 `w187-freeze.json`、`w187-verification.json`，台账 `#query-result-entity-selection`。相邻待核项包括查询结果中的授权字段编辑差异和 E-039／E-045 未测的模板级查询入口。下一批先从实际模板与访客路径核对现有资料，避免重新跑本批已验证的同一矩阵。

- TT5-W186 基准 `3eedd42f`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5479、验收 5480。核读原版绑定文字拆分、空列表项、查询数据读取与预览源码，批量修复正文四块的中间 Enter、空列表退出和嵌套提级、历史回焦与查询筛选时的旧结果。390／1440px 共 20 对键盘场景、两对查询流程，本站 20 次保存 200 并经重开和匿名页验收。原版允许切换到其他记录的可编辑块，本站的查询绑定只读。两站测试内容和临时来源已回收。Debug／Release 各 856 通过、59 条件跳过，编辑器 1120 通过、最后定向 6 项。G 盘 `w186-freeze.json`、`w186-verification.json`，台账 `#bound-richtext-enter-and-query-switch`。下一批集中对照查询画布的其他选中路径，优先核读原版文章模板和术语模板的结果选择实现，以及本站 `canvas/query.ts`、`views/query.ts`、`views/comment-template.ts`，以原版浏览器和源码一起查不同上下文的选中与重新筛选。

- TT5-W185 基准 `bd4b035a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5477／5478。集中核读原版段落、标题、列表项、按钮的富文本和查询写入。复用绑定图注编辑器，使四块的已声明富文本字段就地编辑。两站两宽 16 次区块输入与格式、四次保存重开及匿名读回，本站另验段落链接、按钮撤销重做、八次 Enter 插入与撤销、按钮标签排除嵌套链接。原版查询样本接受真实键入并更新暂存元数据，本站保持只读。原版实际按钮序列未单独撤销粗体。证据 `w185-freeze.json`、`w185-verification.json`，台账 `#bound-text-blocks-richtext`。接续先核对原版绑定文字中间按 Enter、空列表项退出和查询切换，结合 `block-library.js:41105–41165`、`block-editor.js` 的拆分条件及本站父级权限。若验证结果涉及多个入口，整批冻结并统一验收。

- TT5-W184 基准 `1cf14afc`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5475／5476。核读原版 RichText、绑定元数据、撤销与 PHP 安全输出，复用本站行内编辑器给 `core/field` 富文本图注添加格式工具栏和字段历史。两宽八对视图、32 对图片、八次保存 200 和四次匿名链接跳转。通过粗斜体、链接、锁定投影、清空、遗漏回退、纯文本字面及危险标记过滤。原版链接标签在强调标记内，本站链接在最外。测试文章和原版 mu 插件均已回收，独立富文本夹具在 `artifacts/w184-t`。证据 `w184-freeze.json`、`w184-verification.json`，台账 `#bound-image-caption-richtext`。相邻入口从 `client/editor/src/bindings/control.ts` 与 `client/editor/src/canvas/views/bindings.ts` 核对原版支持绑定的段落、标题和按钮富文本编辑，以及查询隔离。先集中验证字段声明与各块的现有作者入口，再按缺口选择下批范围。

- TT5-W183 基准 `ecc0b2b7`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5473／5474。核读安装版图注、来源读写与布局，修复绑定图注焦点、可恢复空态、只读投影与 2em 浮动侧距。两宽八对视图、72 对图片、32 对浮动测量。两端八次保存 200，明确空值和恢复后均重开及匿名验收，作者回退保留。双配置各 856 过、59 条件跳过，编辑器 1119 项，最终定向 47 项。G 盘 `w183-freeze.json`、`w183-verification.json`，台账 `#bound-image-caption-and-float-spacing`。两站临时内容与原版 mu 插件已回收。后续先从 `client/editor/src/bindings/control.ts`、`client/editor/src/canvas/quote-inline.ts` 和 `src/NetPress.Blocks/Bindings/BlockBindingRegistry.cs:188` 核对可明确提供富文本的来源、格式工具栏、权限及安全输出。原版实测粗体写入 `core/post-meta`，本站本批的示例来源是纯文本。原版重开后空图注未因选中重新挂载，本站可重新就地输入。

- TT5-W182 基准 `e5544303`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5471／5472。核读安装版图片绑定字段、来源权限、链接和前台计算后冻结并修复 W182-A～C。两宽六对状态、36 对图片，手机实际点击、两端四次替代文本／图注／插 URL 保存重开和匿名读回。浮动外框 180px，两个空态 230×120、138×90px。明确空串抑制访客旧图，缺少来源保留回退。本站 24px 默认浮动右留白及已绑定说明的可写条件仍需核对。双配置各 856 过、59 条件跳过，编辑器 1118 过及最终 54 项。G 盘 `w182-freeze.json`、`w182-verification.json`，台账 `#bound-image-canvas-and-visitor`。后续以 `client/editor/src/canvas/views/bindings.ts`、`client/editor/src/bindings/control.ts` 和原版 `block-library.js:36983–37048` 为入口，优先核对可写图片说明及其他可写来源的现场输入、空串、撤销和访客。本站验收隔离 5472 装有 Events 现成夹具，WordPress 临时 mu 插件已回收，源文件留在 `artifacts/w182-t`，只在需复现时短时启用。

- TT5-W181 基准 `5348fdde`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5469／5470。核读原版图片编辑、样式、链接、保存及访客灯箱。集中修复 W181-A～D 的作者外框、设备间距、对齐、禁用链接预览及访客全幅部件。18 对状态／144 对图片宽高一致，两站拖动 210→230px 及历史、六次保存重开、九个原生 WXR 有效。99 对匿名路由最大差 0.13px。普通灯箱 400ms，两端分别 3／2 个动画实例，减少动态均为零。双配置各 856 过、59 条件跳过，编辑器 1118 过及图片图库 27 项最终复验。G 盘 `w181-freeze.json`、`w181-verification.json`，台账 `#image-author-wrapper-and-layout`。接续核对 `client/editor/src/canvas/views/bindings.ts` 的绑定图片占位、服务端预览 figure 及动态样式，从原版支持的图片绑定字段、绑定来源和锁定交互一起查，复用本站既有绑定场景与本批 WXR、尺寸、访客证据。

- TT5-W180 基准 `9d43caba`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5467／5468。核读安装版编辑器根布局、受控部件及主题约束组后，修复独立部件、父模板原位和访客全幅投影 W180-A～C。三宽 42 对核心状态，489 项横向差 ≤0.016px，桌面两端实拖 1392→1112→1392px，六次部件保存重开。真实 PDF 的 390／1392／1112px 及 18 对匿名路由复验通过。768px 本站设置栏仍按窄屏规则覆盖画布。Debug／Release 各 856 过、59 条件跳过，编辑器 1118 过。证据 `w180-freeze.json`、`w180-verification.json`，台账 `#site-template-part-root-layout`。接续从 `client/editor/src/canvas/views/image.ts` 的 `ImageView.render` 对照原版图片编辑外框、注册的类名及间距支持。W180 在同一真实图片上发现本站画布缺少作者的自定义类，访客仍有。先核对同页可编辑、投影和保存重开，再集中修复。

- TT5-W179 基准 `d0709fd0`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5465／5466，主题 1.0.33。核读原版 File 编辑、底边手柄、PHP 与浏览器能力模块，修复 W179-A～C。文章、页面、页脚部件两宽 42 对，18 次桌面拖动、两次 390px 触摸、四次保存 200、十二项匿名状态及两次实际下载。旧 2150px 在画布限为 2000px，按原版拖动差量保留作者值及历史，预览节点稳定。禁脚本或不支持 PDF 时保留文件与下载。实际 WXR 经原版解析七个文件块有效。仅内容组尺寸继续按本站锁定规则。双配置各 856 过、59 条件跳过及迁移定向复验，编辑器 1118 过。证据 `w179-freeze.json`、`w179-verification.json`，台账 `#file-pdf-preview-and-resize`。接续核对独立自建部件根布局。原版无约束 PDF 宽在 390px 为 390px、1440px 为 1112–1392px，本站为 330／645px。先对齐侧栏状态并核对不同顶层区块、显式约束组与内联部件，源码入口 `client/editor/src/app/app.css:819,850,890–911` 和 `app/canvas/Canvas.tsx:80`。

- TT5-W178 基准 `ea6a79e5`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5463／5464，主题 1.0.33。核读原版站点标志尺寸、裁剪、权限、共享实体、链接点击和访客源码，集中修复 W178-A～E。文章、页面、页脚部件 38 对，30 次桌面拖动、两次 782px 实触、桌面与手机直接选块、四次保存 200 和 24 项匿名读回。画布和侧栏同取比例边界，圆角与 100ms／0ms 悬停实测对齐。47 个既有裁剪词条补齐浏览器引用，原版和本站均实开及取消英文裁剪。两配置各 856 过、59 条件跳过，补语言资源后各 6 项定向通过。编辑器 160 文件／1118 项。G 盘 `w178-freeze.json`、`w178-verification.json`，台账 `#site-logo-resize-and-crop`。接续从 45 台账和冻结证据核对剩余媒体作者交互，复用本批图片点击、视口边界及本地化验证。

- TT5-W177 基准 `9042f13a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5461／5462，主题 1.0.33。核读原版 Cover 区块元数据、空态、底边手柄、比例、全高和视口单位源码，集中修复 W177-A／B。文章与页面两宽 28 对，24 次实际拖动、两站四次保存 200、十二项匿名尺寸读回。独立模板和文章「显示模板」确认只读外壳与可编辑正文边界。两宽画布全高对齐为 791／764px，访客保留 100vh。390px 空态相差 8px，本站手柄在底边内侧。双配置各 856 过、59 条件跳过，编辑器 1117 过及一项输入法断言定向复验通过。G 盘 `w177-freeze.json`、`w177-verification.json`，台账 `#cover-canvas-height-and-resize`。接续从 45 台账与 `editor-discovery-freeze.json` 查找其余实际作者交互差异，并沿用先看安装版源码与整页实测、集中修复和统一验收的流程。

- TT5-W176 基准 `cb331238`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5459／5460，主题 1.0.33。核读原版导航覆盖层选择、块预览、实体跳转、工具栏浮层和访客脚本。四对站点部件／文章模板画布补齐只读缩略图、切换及迟到响应隔离，站点移动模式进入手机画布。修复首块工具栏被顶栏挡住，两端各一次实际替换页眉、各一次单独保存覆盖层，均为 200。两端十个匿名状态核销内联、默认／自定义关闭、Escape、回焦、100ms／0ms。G 盘 `w176-verification.json`，台账 `#navigation-overlay-author-preview-and-part-replacement`。接续读取 `docs/plan/editor-discovery-freeze.json` 与 45 台账，核对其他区块作者入口中仍用通用表单或缺少直操的部分，复用本批首块工具栏与预览证据。

- TT5-W175 基准 `9c1c48e4`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5457／5458，主题 1.0.33。核读原版特色图、模板部件及导航源码。自定义模板修复真实空图框中的媒体按钮居中、200px 最小高、全幅主区窄屏留白、顶部及嵌套部件样式、三种导航模式和只读主区悬停框。30 对自定义画布的部件与特色图宽高一致，9 对默认模板回归。12 次匿名菜单与两次 390px 真实选图、保存 200、匿名读回通过。双配置各 856 过、59 条件跳过，编辑器首轮 1117 过、超时项与相关文件 29 项复跑通过。G 盘 `w175-verification.json`，台账 `#show-template-custom-parts-and-dimensions`。接续复用 W151／W155 已有的覆盖层、回焦和动效证据，核对自定义覆盖层模板在部件替换、内容模板上下文和站点编辑画布之间的实际联动。

- TT5-W174 基准 `04c3091a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5455／5456，主题 1.0.32。核读原版页眉／页脚样板、导航／站点标志／副标题／特色图区块与占位动画源码。修复「显示模板」部件全幅、换行撑高和手机菜单、标志、副标题占位。空特色图用焦点控制居中媒体入口，100ms 淡入及减少动态效果，避免只读选区残留。文章、页面、无标题页三宽 9 对，页眉页脚高度一致，正文 207 组最大差 0.03px。两端六次正文保存 200，两篇文章实际设置特色图并匿名读回。G 盘 `w174-verification.json`，台账 `#show-template-parts-and-featured-media`。接续在同一原版与本站检查自定义部件、导航覆盖配置及特色图作者固定尺寸，集中记录并冻结后施工。

- TT5-W173 基准 `4c01ffef`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5453／5454，主题 1.0.31。核读原版「显示模板」挂载、根留白及特色图占位。修复嵌入正文双重留白与限宽、全幅嵌套和特色图尺寸、标题间距。文章、页面、无标题页三宽 9 对，207 组横向最大差 0.03px，首段相对主区域纵向差 ≤0.01px。两站六次保存 200，实际编辑焦点、草稿切换、重开和匿名读回，四次撤销重做，两站空图媒体库打开取消。Release 856 过、59 条件跳过，Debug 翻译索引同步后 2 项定向通过，编辑器首轮 1116 过、受影响 30 项复跑通过。G 盘 `w173-verification.json`，台账 `#show-template-embedded-content-layout`。接续用同一模板模式配对页眉、页脚的投影与空特色图外观，390px 文章主区域相对画布起点 112.59／275.16px。先读 `client/editor/src/canvas/views/index.ts:240–245` 和 `plugin.tsx` 的模板部件预览，并复用 W173 的手机截图。

- TT5-W172 基准 `c518a555`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5451／5452，主题 1.0.30。核读安装版编辑器画布根、布局、设备覆盖和本站作用域。独立文章、页面、无标题页面全幅宽度修复，390px 从 330 到 390，平板／手机预览 781／479px。15 对 345 项横向测量，309 项差值 ≤0.02px，另 36 项为本站画布实际显示作者设备外边距。三次指针拖放保存 200，撤销重做、子树保留、重开及匿名顺序通过。两站触摸长按模拟均未触发列表拖动。两类手机「显示模板」往返恢复 390px 独立画布，本站模板内样本为 270px。访客 9 对复验、双配置各 856 过及 59 条件跳过，最终 Release 零警告、定向 5 项。G 盘 `w172-verification.json`，台账 `#standalone-editor-full-width`。接续对照原版同一「显示模板」模式的全幅与嵌套宽度、真实焦点及保存，并复用 W131 的模板切换证据。

- TT5-W171 基准 `0f05e695`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5449／5450，主题 1.0.29。核读根留白、约束布局、设备 CSS 和三份内页模板。访客实际内边距修复零或不对称外边距错位，无标题页全幅分组 330→390px。三模板三宽 207 组位置宽度中 201 组差值 ≤0.02px。另六组保留实际设备内边距补偿，原版手机夹具横溢 9px，本站 0。桌面文章手机作用域、手机无标题页基础间距两次真实改值、撤销重做、保存 200、重开和匿名读回。33 入口 99 对回归无告警，双配置零警告且各 856 过、59 条件跳过。G 盘 `w171-verification.json`，台账 `#content-gutters-and-full-width`。接续核对独立文章和页面画布的全幅组宽度与实际根留白，现有手机实测 330px 对原版 390px。复用本批 23 个区块夹具，先统一侧栏和设备作用域，再对照原版画布及本站 `app.css`、主题 `editor.css` 的嵌套布局。

- TT5-W170 基准 `e57eea5b`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离 5449。核读模板层级、区块 PHP、访客脚本和动效 CSS，与本站解析及渲染逐条对照。原 32 路由矩阵补入纵向 404，三宽共 99 对，页眉／正文／页脚最大差值 0.13px。实际翻页、搜索、文章跳转、菜单和灯箱通过。原版四个手机菜单的瞬时焦点误差经源码定位，七种首页和六对灯箱等待实际焦点后复验通过。两站夹具已清理。无产品改动。G 盘 `w170-verification.json`，台账 `#visitor-route-source-recheck`。后续用 `w170-extra-matrix.cjs` 覆盖 33 条访客路由，复用 W145／W146 的附件、隐私页及索引后备证据。继续从冻结台账核对待验作者交互和主题样式的明确缺口。

- TT5-W169 基准 `fb899ad5`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5447、验收 5448。核对台账后复用 W79／81／84／107 已有证据，选择引用工具栏的真实缺口。读安装版 Quote／Pullquote／Verse 和 List 转换，冻结两宽实证后完成双向引用、诗歌、段落、直接分组和解除分组、结构化单选与多选。诗歌把出处保留为末行。两站 52 个场景，本站两宽 20 次撤销重做、十次保存 200 及访客读回。两配置 856 过、59 条件跳过，编辑器整轮 1116 过且两个断言更新后受影响 67 项全过。G 盘 `w169-verification.json`，台账 `#quote-pullquote-and-poetry-transforms`。接续按现有页面、工作区和访客路由矩阵核销具体缺口，避免沿用已经关闭的早期记录。临时数据只写 G 盘。

- TT5-W168 基准 `59ca1768`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5444、验收 5446。核读安装版样式修订集合、比较、覆盖确认、历史预览和入口源码。完成每页十条、当前／草稿／主题默认、改动摘要及确认覆盖；两宽实测撤销重做、同文档往返、旧版和默认样式发布，桌面并发 200／409。原版 390px 通过已核实的历史地址打开，本站保留「更多」入口。独立外观设置选择取消复验。两配置各 856 过、59 条件跳过，NPUI 252 过。G 盘 `w168-verification.json`，台账 `#global-style-revision-timeline`。接续可按总台账和冻结矩阵核销页面、块交互与动效证据，优先处理仍有明确复现而未闭环的入口。临时数据只写 G 盘。

- TT5-W167 基准 `a6bf53bd`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5442、验收 5443。核读安装版设计类型、缩放、改动标记和站点修订路由源码。冻结后集中处理模板、模板部件、样板与导航画布的区块排版，导航恢复和经典比较均回同一菜单。模板快照刷新后恢复由 409 转 200，重建前的可视及经典链接均提示不可用。四类两宽共 16 组实站对照，另验菜单浏览器后退回焦、模板部件实际拖动和减少动效。桌面模板与导航画布仍有 2px 框宽差。G 盘 `w167-verification.json`，台账 `#site-design-revision-canvas`。接续复用 W17 全局样式修订证据，集中核对样式历史的预览、应用与发布边界。临时数据只写 G 盘。

- TT5-W166 基准 `d62e7f48`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5441、验收 5442。先读安装版画布、轨标、格式和主题留白源码，六对 1440／768／390px 实测后冻结。文章和页面当前标题、历史标题时间线、主题流式排版、外置轨标及显隐焦点已处理。三宽标题和正文首段几何与原版测值一致，手机正文左距由 57 到 30px。两种动效偏好与触摸、键盘定位通过，新增／删除／更换格式有波浪线和读屏说明。W164 模板部件和 W165 手机内容恢复复验。双配置全量各 856 过、59 条件跳过，编辑器 1116 过、修订定向 44 过。G 盘 `w166-verification.json`，台账 `#content-revision-canvas-layout`。接续可对照设计类型的模板、模板部件、样板及导航修订画布，集中检查标题来源、实际布局、不同宽度的缩放资格和返回工作区，复用 W164／W165 的版本恢复证据。临时数据只写 G 盘。

- TT5-W165 基准 `f9a5f161`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5440、验收 5441。核读安装版视觉与经典修订、自动保存和 REST。补自动保存原位查看与回焦、旧链接提示、站点页面工作区返回及冲突刷新。四组 1440／390px 的文章与页面均验证视觉和经典 412／200、取消时保留草稿、自动保存恢复、特色图和匿名读回。补测发现同 ID 自动保存会在比较打开时被另一标签改写，本站现按快照时间和父版本核验，视觉和经典各 409／200。两配置全量各 856 过、59 条件跳过，编辑器 1116 过。G 盘 `w165-verification.json`，台账 `#content-revision-workspace`。接续可复用 W164 缩放和本批两宽截图，集中核对比较画布正文边距、标题与改动标记，以及普通和减少动效状态的焦点与触摸手势。全部临时数据在 G 盘。

- TT5-W164 基准 `2d7991a0`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5439、验收 5440。核读安装版历史 URL、REST、选择、恢复及缩放源码。修复声明区域重置后同号修订误选、历史刷新仍用旧版本、经典比较请求跨版本、内联内容模式隐藏修订入口和桌面比较画布无缩放。两宽验证旧链接、409／200、恢复及匿名读回，内联保留父模板草稿与回焦。桌面方向键和实际拖动 1112→1012→928px，手机 390px 全宽，动效 400／0ms。双配置全量各 855 过、59 条件跳过，编辑器 1115 过，定向 56 过。G 盘 `w164-verification.json`，台账 `#template-part-revision-workspace`。接续可结合 W17 比较页、W131 正文模板模式与本批共用画布调整，集中核对文章和页面在标题／正文／特色图变化、旧链接与经典比较之间的实际往返，先读安装版源码再按入口整组冻结。

- TT5-W163 基准 `f63440d2`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5438、验收 5439。核读安装版 core-data、块编辑、目录恢复和 REST 写入，两宽冻结独立／内联草稿恢复和失效引用差异。本站保留首次 409，明确覆盖后按最新版本写入。四次实际读 200、写 200，匿名读回。另一标签删除后保留草稿、写入 404、画布显示失效引用，另存父模板成功。桌面 200ms、减少动效 0，W140 单工作区分项保存及丢弃通过。两配置全量各 855 过、59 条件跳过，前端 1115 项含两项定向复跑、NP/UI 251 项。两站夹具清理，证据在 G 盘 `w163-verification.json`，台账 `#template-part-concurrent-canvas`。接续结合 W17 修订工作区和 W124 跨部件搬移证据，集中核对恢复主题原件及显式覆盖后的修订列表、打开中的比较画布、选择性恢复、返回与匿名读回，再按整页冻结实际差异。

- TT5-W162 基准 `b2a85d65`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5437、验收 5438。核读安装版 DataViews、编辑器操作及 REST 回退源码，冻结模板部件目录三项。补同 slug、带版本的主题原件恢复及历史清理，网格和表格按选择资格批量恢复／删除，表格实际预览与窄屏作者列。四宽八对目录，双端真实页眉画布保存、父模板和匿名页读回、每端两项恢复和两项删除。本站另验单行恢复、409、权限、CSRF、继承导航覆盖层文件回退、已缓存访客首页及既有样板 ZIP 和删除。双配置全量各 855 过、59 条件跳过，最终目录调整后两配置后台及翻译门禁复验通过。G 盘 `w162-verification.json`，台账 `#site-template-part-directory-reset`。接续可按 W118／W139／W140 证据集中核对模板部件的并行画布，覆盖另一标签页恢复或删除后，干净及有未保存编辑的父模板和独立部件画布怎样刷新、提示及重试。沿用用户要求的源码、实站整组发现、批量修复和统一验收，临时文件写 G 盘。

- TT5-W161 基准 `ba72fa5b`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5436、验收 5437。核对原版样板目录、分类标签选择、批量导出删除和部件添加菜单源码后采集并冻结。实现样板网格／表格选择、ZIP 与带版本的删除、创建／复制分类标签、分类内导入、分类改名删除、显式视图和回焦、表格预览及窄屏返回。四宽八对布局，两次真实块发布、两份 ZIP 解包、四次批量删除、单项 412 冲突及 204 重试。双配置各核验 854 通过、59 条件跳过。G 盘 `w161-verification.json`，台账 `#site-pattern-directory-actions-and-categories`。接续集中核模板部件的主题原件、已修改部件与用户部件三类目录操作和画布，尤其是原版已修改部件的恢复、跨入口保存及访客读回，复用 W06、W79 与本批两宽目录、新建入口证据。

- TT5-W160 基准 `7bd55fe6`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5435、验收 5436、主题 1.0.28。核读安装版站点编辑器、渲染模式偏好、模板解析和 DataViews CSS 后冻结三项。窄屏返回及 Saved 区、页面列表媒体位和状态、模板目录作者字段和操作列、正文／模板预览合批处理。四宽 16 对目录状态和 17 对画布上下文，含静态首页、文章页、最新文章首页、指定模板及草稿、私密、口令页。手机块画布编辑后回目录真实保存 200，API 读回。源码摘要、冻结、DOM 和截图在 G 盘 `w160-*`，台账 `#site-directory-layout-and-page-preview`。继续对照台账里待核的图案目录分类、来源筛选、独立区块画布及跨入口复用，从安装版目录及操作注册源码和实际往返一起采集，复用已有样板及模板部件存储证据。

- TT5-W159 基准 `22b3b2f8`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5434、验收 5435、主题 1.0.28。按安装版目录、注册操作与权限先采两宽三布局并冻结。网格／表格选中才出批量操作，页面补首页与文章页互斥和回收站确认永久删除，视觉模板补改名、删除、恢复主题版本及合格项批量处理。12 对布局、4 对块画布往返、4 对独立浏览器视图读回，实际 4 页面删除、4 改名、4 恢复、8 批量模板删除及 409 均验收。双配置各 853 通过、59 条件跳过。G 盘 `w159-verification.json`，台账 `#site-directory-selection-and-template-actions`。下一批查同页视觉：`w159-mobile-shell.json` 证明 390／782px 禁用 Saved 被后写的 `.pg-site-editor__mobile` 显示规则覆盖，页面目录未筛选时占 308.25px 行；两宽截图还显示模板目录文件路径／覆盖标签、列表密度和普通页所选画布的主题页眉页脚差异。先核原版预览路由与块内容上下文、选择和断点，再合批验收，复用 W159 目录动作数据。

- TT5-W158 基准 `d7702a6d`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5433、验收 5434、主题 1.0.28。核读安装版导航布局变量、通用布局与基础对齐类，冻结 W158-A/B。修复设备横转竖主轴和前台分组拉伸，本站显式设备对齐在画布与访客端均生效。三类入口 36 对访客宽度、9 对画布设备、6 次保存 200，旧 109.25px 列表在 768px 拉至 320px 且末端位置与原版相同。复跑 32 个访客入口共 96 对、48 组子菜单、38 组覆盖层及 4 次锚点。双配置各 853 项通过、59 项按条件跳过，编辑器 1114 项通过。G 盘 `w158-verification.json`，台账 `#navigation-responsive-main-axis`。继续按 45 和 47 台账查未验作者分支，可先核对站点编辑器页面与模板目录的独立页面选择、描述和持久视图，复用 W76 至 W80 已有证据，集中冻结当前仍存在的差异。

- TT5-W157 基准 `c798187e`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5432、验收 5433、主题 1.0.28。核读安装版导航元数据、祖先计数、列表拖放和独立菜单根，复现 W157-A 至 C。补 `maxNestingLevel` 默认 5 及每引用配置、工具栏与拖放的边界规则，修复独立画布撤销至已保存内容时的重复同步。1440／390px 核对文章、页面、分类模板和独立菜单八对入口，合计 14 次保存 200，旧六层树、撤销重做和匿名双引用读回通过。768px 复验 W155 三对自适应高列表，两站高度和首尾余量一致，固定高度待实测。双配置各 853 项通过、59 项按条件跳过，编辑器 1114 项通过。G 盘 `w157-verification.json`，台账 `#navigation-nesting-boundaries`。后续沿 45 和 47 台账核对待验入口，若续查 W155，先测导航有可用主轴余量时的访客表现。

- TT5-W156 基准 `72318e5e`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5432、主题 1.0.28。读安装版导航链接、子菜单、列表拖放与目录源码后冻结 E-022／W156-A 至 C。已加载的共享引用恢复手动转链接、最后子项移除自动转换和拖回本菜单根；拖入普通链接时转成子菜单，保留来源 ID 与单次历史，拒绝跨投影重复来源。1440／390px 两站六对文章、页面、分类模板，桌面三对逐项拖动，两宽原版目录和本站独立画布，矩阵 14 次保存 200、重开和匿名读回。跨引用和同引用末轮另验。双配置各 853 过、59 条件跳过，编辑器 1113 过。G 盘 `w156-verification.json`，台账 `#navigation-submenu-structure`。续核原版 `blocks/navigation/block.json:85–87,109` 与 `block-library.js:50249,50408,51070` 的默认五层、配置继承、末层插入器和不同层级拖动，并复用 W155 的内联横转竖证据。

- TT5-W155 基准 `9b04df2e`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5431、验收 5432、主题 1.0.28。读安装版区块元数据、布局 PHP、导航 PHP 和 CSS 后冻结 W155-A/B。本站原已提供区块间距和设备编辑，补画布与访客默认覆盖层对区块间距、设备换行与项目对齐的读取，独立模板按内层导航自己的值呈现。1440／768／390px 三对文章、页面和分类模板，真实编辑、历史、拖动重置、八次保存 200、重开及匿名隔离通过。另验 20 次覆盖层的键盘回焦与普通／减少动效。原版连续两次间距变更合为一次撤销，本站分别记录。双配置各 853 过、59 条件跳过，编辑器 1111 过。G 盘证据 `w155-verification.json`，台账 `#navigation-overlay-spacing-and-breakpoints`。续核 E-022 的子菜单转换为链接，原版 `block-library.js:50984–50990,51086–51117` 含空占位链接、含子项时禁用与末个子项移除的自动变换。独立菜单、模板内联和正文共享引用一起集中巡检。原版内联横转竖时保留桌面主轴对齐的计算值，留待同轮确认视觉影响。

- TT5-W154 基准 `dfe94ae8`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5430、验收 5431、主题 1.0.28。读安装版导航、布局和 ToolsPanel 后冻结。父级项目对齐、方向及可选换行进入「样式」，「设置」显示菜单支持单项与整组重置，工具栏同项再选清除并还焦。1440／390px 六对文章、页面、分类模板主流程和两对细项，16 次保存、重开、匿名布局与共享引用隔离通过。另实测四组独立菜单目录与两宽内联模板、重复保存和 409。双配置各 853 过、59 条件跳过，编辑器 1110 过。G 盘证据 `w154-verification.json`，台账 `#navigation-layout-and-display-controls`。接续核原版 `blocks/navigation/block.json` 的 `spacing.blockGap` 和布局响应覆盖，本站已登记站点级导航间距（`BlockGlobalStyles.cs`、`StyleCss.cs`），块级声明及画布、正文、模板、默认与自定义菜单的作用域按实际证据集中核对。

- TT5-W153 基准 `92e800c9`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站验收 5430、主题 1.0.28。核读受控菜单、父设置历史、覆盖层模板与 CSS。E-021 在 1440／390px 文章／页面通过 8 对父属性动作及 4 对跨引用两步撤销，本站混合重做四组通过，原版手机两组混合撤销后无可用重做。恢复菜单后四次文章／页面只写所属正文，另有四次独立菜单保存和双引用访客读回。子菜单分段控件 12 对状态、两宽清色与嵌套继承通过。主专项共 16 次保存 200，另复跑两宽父模板、重复保存及 409、W151 八组访客、W152 覆盖层显式色。双配置各 853 过、59 条件跳过，编辑器 1110 过。G 盘证据 `w153-verification.json`，台账 `#shared-navigation-history-and-color-fallback`。接续可集中核对原版导航方向位于 Styles、Display 组的重置和布局工具栏入口，以及独立菜单、内联模板与普通正文中相同控件的作用域；保留 W153 的共享保存和访客验证。

- TT5-W152 基准 `704c773e`。核读 Docker WordPress 7.1.3／二〇二五 1.5（8096）的 `block-library.js`、`block-editor.js` 和导航渲染，本站二〇二五 1.0.27 在 5429。先冻结侧栏分组、四个颜色控件、主题预设／自定义透明度、清除、历史、画布和覆盖层作用域，再批量修复。1440／390px 共 10 对作者状态，8 次文章／页面保存及 1 次本站独立覆盖层保存 200，均保存重开并经匿名读回；本站四组组重置撤销重做通过。原版独立覆盖层覆盖命名与预置色画布。W151 八组访客页回归通过。双配置零警告，各 853 过、59 条件跳过，编辑器 1110 过。G 盘证据 `w152-verification.json` 等，台账 `#navigation-author-color-parity`。接续核对 E-021 的独立共享导航父属性、共享菜单多引用和覆盖层配色清除后的实际回退，沿用 W151／W152 证据及安装版原生实体历史。另清理了 C 盘三个没有普通文件的旧 NetPress 临时目录，C 盘约余 166 GiB。

- TT5-W151 基准 `21534499`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5427、验收 5428，主题 1.0.27。实际复跑 32 个访客入口三宽 96 对，随后集中补齐正文导航和覆盖层动效、配色、常开层级、默认与自定义覆盖层的嵌套内容及手机页内跳转。六宽 16 对专项页面，52 组子菜单、38 组覆盖层、46 组配色、4 组锚点和 12 个本站无脚本链接通过。代表六入口再验 18 对。证据 `w151-*`、`w117-comparison-w151-{current,regression}.json`，台账 `#visitor-navigation-overlay-parity`。接续查安装版 `block-library.js:48473–48564` 与本站 `client/editor/src/inspector/BlockPanel.tsx`、导航节点视图，集中核对样式侧栏的子菜单／覆盖层文字和背景色控件、模板内外命名、默认预设／自定义、清除、保存重开和匿名读回。W151 已验证存储、公开 WXR 与访客渲染。

- TT5-W150 基准 `0912e0c3`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5426、验收 5427，主题 1.0.26。核读安装版写作流、块序列化、RawHandler 和按钮 RichText。两宽文章、页面与父模板统一修复 WordPress 区块粘贴、样式和层级、选区分段、列表、按钮及迟到转换。128 对输入，118 对语义匹配，六次保存 200、重开和匿名读回，122 次撤销重做。本站保留六个移除锁，清洗两个危险输入并保留两个可恢复的对齐属性。G 盘证据 `w150-*`，台账 `#canvas-wordpress-block-clipboard`。接续合并 W117／W138／W144–W146 的访客入口、触摸、键盘和动效证据，按整站当前模板矩阵选出缺验或最近受影响的入口，并核对当前安装版主题样板与访客脚本。

- TT5-W149 基准 `731673a9`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站二〇二五 1.0.26 在 5426。核读安装版块编辑器写作流、RawHandler、Embed 转换及 RichText 链接规则。普通画布支持空段落嵌入、文字选区链接、行内地址、富 HTML 及多段原位转换，并保留按钮目标和移除锁。两宽文章、页面和父模板 138 对同输入与原版匹配，六次真实保存 200、重开和匿名读回通过。跨段落探查按两端编辑区分别核定，本站保留原行为。G 盘证据 `w149-*`，台账 `#canvas-url-clipboard`。接续可对照同一画布的 WordPress 区块序列化剪贴板，先查原版对区块注释与原有行内选区的分支，复用 W142 列表导入及 W149 两宽文章、页面、父模板夹具，再按来源和落点整组采集。

- TT5-W148 基准 `fe4f8b3a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5425、验收 5426。核读原版发现、REST、媒体过滤与 iframe 握手。实现 HTML 页头发现、JSON／501 XML、四类输出、地址及重定向验证与只缓存清洗后资料。13 个原版对照，两条真实外站在 1440／390px 各进画布及访客，四次收到真实高度消息，两次保存 200、重开、重试、转链接与匿名读回通过。原版受控夹具与本站确定性测试分别验证其他媒体和失败。两配置零警告，各 851 项通过、59 条件跳过，十位握手修正定向通过，编辑器 1096 项通过。G 盘证据 `w148-*`，台账 `#generic-oembed-discovery`。接续核对普通画布和块列表的 URL 粘贴差异，先读安装版 `js/dist/block-editor.js:47295,63816,72931`、RichText 的粘贴路径及本站 `client/editor/src/paste/index.ts`。按空段落、正文内联、文本选区、富文本、多区块、桌面和窄屏收集，再统一处理真正的差异。保留 W147 列表及 W148 手动输入的验收边界。

- TT5-W147 基准 `420ca8b2`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5425、主题 1.0.26。核读安装版列表剪贴板、文件转换和 Embed 源码，补齐 PDF／文本 File、音频、视频、混合顺序、通用 HTTPS 嵌入与可点击地址。两宽三种文档 84 对输入、六次真实保存 200、重开、匿名 18 个媒体请求，以及迟到上传、锁定和失败路径均通过。W143 两宽 64 场景回归通过。本站保留一次撤销，失败清除占位地址。两配置构建零警告，各 850 项通过、59 条件跳过，编辑器 1095 项通过。证据 `w147-*`，台账 `#external-list-media-and-embed-links`。接续核对未注册外站的原生 oEmbed 成功发现、失败、预览和访客渲染，先读安装版 `class-wp-oembed.php:438–630,746`、`class-wp-oembed-controller.php`，复用本站 `LocalEmbedResolver` 和 W100–W107 提供者证据。真实对照用限定测试域及响应，核查协议、重定向、地址及返回 HTML 处理。现有本站在普通未解析外站地址上可重试或转链接，尚无通用远端发现。本批临时文件位于 G 盘。

- TT5-W146 基准 `a8f2edfe`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5424、验收 5425，主题 1.0.26。核读原版附件继承状态、留言提交、REST、最近评论块及表单按钮 PHP。集中补齐附件留言、嵌套回复、审核、分页、媒体详情讨论开关、RSS／Atom 与权限。两宽 24 组浏览器断言通过，桌面还验证无脚本回复和媒体开关。本站全站订阅与 JSON 在分页前排除私有／草稿父内容的附件留言，禁用附件页时公开讨论关闭。18 项夹具和原版请求筛选器回收。两配置构建零警告，各 849 项通过、59 条件跳过，唯一过期 POT 在同步后两配置各两项定向通过。NPUI 251 项通过。证据 `w146-*`，台账 `#attachment-discussion`。接续优先核销 W143 已保留的非图片文件与通用嵌入地址，先读安装版块编辑器的剪贴板、文件类型和 Embed 转换，以及本站已有列表粘贴和画布上传源码，再统一按文章、页面、模板和两宽采集。本批临时文件放 G 盘。

- TT5-W145 基准 `16d4f179`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5422、编辑器 5423、最终 5424，主题 1.0.26。核读安装版附件规范化、父内容状态、专用政策和索引模板层级。新站默认 301 到文件，已有站点缺设置时保留附件页。启用后的二〇二五附件使用单篇布局、图片／文件／音视频和描述，上一项走父内容。隐私页与编辑器共享专用模板，搜索模板缺失时实际回退到主题索引。两宽 50 对 GET／HEAD、四对媒体播放、五次真实模板保存重开及匿名读回通过。本站保留已发布政策页的页脚链接，独立附件省略相邻链接。两配置构建零警告，各 848 项全量通过、59 条件跳过，另一个内存附件夹具修正后定向通过。证据 `w145-*`，台账 `#attachment-privacy-and-index-routes`。接续沿已确认差异集中核对启用附件页后的留言、回复、审核、留言订阅、关闭和父内容授权，复用 W19／W53／W97／W98 的评论管线与 W145 已通过的附件路由。W143 的非图片文件剪贴板仍单列。

- TT5-W144 基准 `560a1232`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5419、验收 5420、最终自定义模板复核 5421，主题 1.0.26。核读原版跳过链接、聚焦样式和高级锚点控件。集中修复 32 个访客入口的正文目标、作者锚点及聚焦样式。三宽 96 对实际键盘路径，修前 66 例下一次 Tab 回页眉，修后全部与原版落点相同。两宽 14 对关闭 JavaScript 的自定义模板，以及两端四次真实锚点修改、保存 200、重开和匿名读回通过。本站实际聚焦 `main`，原版激活后 `body` 仍为焦点。两配置构建零警告，各 848 过、59 条件跳过，编辑器 1093 过。证据 `w144-*` 及 `w117-*-w144-*`，台账 `#visitor-skip-link-and-template-anchors`。接续先对照真实原版附件访问及重定向、配置后的隐私政策页与 `index` 后备模板，合并 W24／W28／W119／W132 已有证据后按入口冻结。仍保留 W143 的非图片文件与通用嵌入核对。

- TT5-W143 基准 `706b3df4`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5417、验收 5418。核读原版块列表剪贴板、HTML／Markdown 转块与文件上传源码。普通文章、页面和父模板的列表现支持外部文本、富 HTML、表格、外链图片、受支持嵌入地址及图片文件。桌面和 390px 共 64 对，区块类型、层级及聚焦块匹配，六次保存 200、重开与匿名读回。删除锁、500、撤销后迟到、重做恢复同一媒体及 W142 两宽回归通过。本站保留删除锁，图片上传和插入组成一次撤销。G 盘证据 `w143-*`，台账 `#external-document-list-clipboard`。本批文件覆盖图片，非图片文件及通用嵌入地址仍待核对。接续回到整站入口矩阵，先并看 W117／W137 的 32 个访客入口和 W138 两档动效，以及 W118／W140／W143 编辑证据；集中复采最近改动或证据薄弱的页面与互动，再按入口整组修复。

- TT5-W142 基准 `579099ec`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5416、验收 5417。核读安装版列表粘贴、块解析、选区及导航源码。本站导航列表可粘贴 WordPress 链接、嵌套子菜单和可恢复的未闭合块，混合不兼容数据保持原菜单。桌面及窄屏 22 对输入匹配，本站两次保存 200、重开与匿名页眉读回。正文到页眉的 Shift 选区提升到父模板，同时保留实际子行焦点，剪贴板与历史在焦点所属实体执行。验证迟到转换、危险协议清洗和接口权限，复跑 W141 两宽，36 项内容夹具和两账号回收。编辑器 1091 项通过。G 盘证据 `w142-*`，台账 `#external-navigation-clipboard-and-template-selection`。接续沿 S-03 核对普通文章、页面和模板列表的外部纯文本、富 HTML、图片文件及其保存历史，复用 W142 的原版 `getPasteBlocks`、本站画布粘贴和媒体上传入口。

- TT5-W141 基准 `2bd10125`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5415、验收 5416。核读原版列表剪贴板、导航实体和链接转子菜单。两宽补齐原生剪贴板、普通链接收为子菜单、锁与非法粘贴、清空列表后撤销，以及 Tab、Enter、空格和 Escape 的焦点。修复共享草稿重复投影和销毁后的高亮清理。两站各两次保存 200、重开和匿名页眉读回，本站两宽从父模板共享页眉复制已保存的嵌套链接。两配置构建零警告，全量各 847 项通过、59 项条件跳过。编辑器 1088 项通过。G 盘 `w141-*`，台账 `#navigation-list-clipboard-and-focus`。接续按 S-03／S-07 补验导航列表的外部剪贴板格式、活动行与跨实体多选边界，复用普通文章剪贴板及 W64、W118、W141 的已有场景。

- TT5-W140 基准 `71d4a2da`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5414、验收 5415。核读原版部件实体和受控内部块，复用本站共享画布、部件渲染管线和语义容器。修复同模板重复引用、跨模板草稿和已挂载预览保存后仍旧。1440／768／390px 三对完整流程共 54 对引用状态及 12 对匿名访问，涵盖拖入、切换、撤销重做、只存关联项、独立部件改字和取消／确认丢弃。窄屏 W139 两模板连续拖放复跑，80 项夹具回收。两配置构建零警告，各 847 过、59 条件跳过，编辑器 1086 过。后台接口定向验证空草稿、错部件、请求与存储隔离和订阅者 403。G 盘证据 `w140-*`，台账 `#shared-template-part-preview`。接续读 W64 概览与工具栏快捷键、S-03／S-07 的剪贴板证据及导航画布源码，集中核对窄屏键盘焦点和导航上下文剪切、复制、粘贴。已有普通文章浏览器剪贴板证据可复用。

- TT5-W139 基准 `a2df1761`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5413、验收 5414。核读安装版实体草稿、分项保存及跨根移动源码。两个模板可连续拖放到同一个共享部件，两宽实测切换、从独立部件联合撤销重做、独立页脚分项和两父模板加页眉一次保存 200。另实测段落经页眉的手风琴面板移入第二个模板。两条匿名归档读回，窄屏真实 409 保持三个已发布版本并保留本地草稿，取消和确认丢弃通过。原版可以单存页眉并暂现重复，本站整组写入。W124 七场景回归通过。两配置最终构建零警告，全量各 846 过、59 条件跳过，原文引用同步后唯一失败复验通过，编辑器 1085 过。G 盘证据 `w139-*`、`w124-np-w139-regression.json`，台账 `#shared-part-moves-across-templates`。接续先读 `client/editor/src/canvas/views/{index.ts,plugin.tsx}`、`client/editor/src/app/{InlineTemplatePart.tsx,workspace-template-part.ts}` 和原版受控内部块源码。已实测切换到第二个模板后，未进入编辑的页眉预览仍展示正式内容，原版立刻显示草稿。按引用、重复引用、独立页眉、撤销重做、发布与丢弃集中核对，再处理编辑器内的只读部件预览。

- TT5-W138 基准 `3104f92b`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5411、验收 5413。核读图片和图库的安装版 PHP、区块声明、CSS、访客脚本及编辑器。集中修复图库触摸切图、当前位置播报和回焦、三种按钮样式、说明布局及英文选项。30 对匿名页覆盖三宽和两种动效偏好，完成 30 对 Chrome 模拟触摸手势及两对编辑器场景，两次保存 200 后重开和访客读回。2123 条配对断言通过，四项临时内容回收。本站独立图片保留模态焦点循环。两配置全量各 847 项通过、59 项条件跳过，最后两处 CSS 调整后定向各三项，两配置最终构建零警告，编辑器全量 1085 项。G 盘证据 `w138-*`，台账 `#gallery-lightbox-touch-and-controls`。接续复用 W118／W124 证据，在原版和本站收集两个父模板都编辑同一共享部件时的切换、丢弃、部分保存与重开行为。

- TT5-W137 基准 `f0b666c1`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基线 5409、最终 5411。核读评论计数、评论链接、阅读时间、作者简介和头像的原版声明、PHP、CSS 及块编辑器。修复四种元信息的画布外边距与网格拉伸、头像左／右浮动选区和 2em 留白、查询段落原生间距、评论链接的读屏标题及已保存画布目标。两端各六个画布、十五个匿名页面和四次真实评论跳转。两次保存 200，头像对齐与阅读模式重开读回，简介跳正文锚点。2964 条配对断言通过，十四项临时内容及账号回收，头像几何以同一张主题图片代替 Gravatar。另复跑 W117 的 32 个访客入口与三宽，证据 `w117-comparison-w137-regression.json`，最终重点入口复采另记。两配置全量各 847 项通过、59 项按条件跳过，头像留白作用域收窄后各定向三项通过，编辑器全量 1085 项，两配置构建零警告。证据 `w137-*`，台账 `#metadata-layout-and-link-targets`。接续优先按入口核销整站范围，复用 W117 本轮访客矩阵、W119 阅读和日期入口，以及 W118／W124 站点编辑器证据，集中采集仍缺当前实测的交互与动效。

- TT5-W136 基准 `7e9ee3a6`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5407、最终 5409，CLI 确认主题 1.0.25。核读原版布局支持 PHP、头像、标题、评论正文渲染、块编辑器和主题样板。集中修复预览外框导致的默认与显式外边距偏差、无布局查询项的语义标题间距、评论组显式间距和正文段落留白。桌面标签到头像 32.2px 回到原版的 19.2px。两端各四个画布与六个匿名页面，覆盖两条查询结果、两条真实评论及桌面／平板／手机。实际从文档概览选中头像并移位、撤销、重做，两次保存 200 后重开和匿名读回。1939 条配对断言通过，十项临时文章、页面与术语回收，评论随文章清理，Gravatar 响应以同一张本地主题图片代替。编辑器全量 1085 项通过，两配置构建零警告。G 盘 `w136-*`，台账 `#contextual-preview-layout-spacing`。接续先复用 W59 的评论链接、计数和阅读时间交互，集中核对其余元信息预览在单篇及查询项的外层布局、显式对齐和访客目标。

- TT5-W135 基准 `dae10da1`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5405、最终 5407，CLI 确认 Twenty Twenty-Five for NetPress 1.0.24。核读原版作者、头像、术语 PHP、声明、CSS、块编辑器及主题样板。单篇旧作者块为有权限的当前实体提供搜索改派，查询模板只显示各自作者。独立作者名分开设置与样式，访客落到真实作者归档。头像全局和设备边框落到图片，半透明渐变替换底色，平板部分覆盖继承虚线。修复空标签查询提示、简介换行和术语前后缀的键盘边界。两端桌面实际拖至 109px、手机改至 97px，四次保存 200，18 次匿名访问与四次归档触摸跳转、614 条配对断言通过，20 项临时夹具已回收。原版画布显示实体转义的作者名，本站继续显示纯文本并保留头像 noopener。Gravatar 几何用主题图片本地替代。默认头像紧跟标签块时桌面实际空隙原版 19px、本站 32px，待与其他动态块的默认间距统一核对。Debug／Release 各 847 通过、59 条件跳过，编辑器全量 1085 过，末次键盘修复后定向 66 过。两配置零警告，格式、类型、5685 条原文和 CLI／宿主通过。证据在 G 盘 `w135-*`，台账 `#post-author-avatar-terms`。接续集中核对连续元信息块在单篇、查询和评论模板的共享画布间距，复用 W19、W46、W59 与 W135 的已有数据。

- TT5-W134 基准 `ff5ede49`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5401、最终 5405。核读原版摘要和独立阅读更多的块声明、PHP、正文分隔与查询上下文、画布 RichText 和新闻博客样板。原生自动摘要在查询中止于顶层 More，单篇永久链接保留后续文字，两者都排除图片说明等区块。修正摘要链接空格、空摘要提示、画布文字键盘边界、只读查询预览、链接颜色、平板边框和手机渐变。原版访客省略作者指定的分栏，本站继续渲染既有分栏与独立阅读更多的显式边框。两站四次编辑保存 200 和 18 次匿名访问，178 条配对断言通过，八项夹具回收。编辑器 1085 项、Debug／Release 各 846 项通过，末次设备样式和键盘变更后编辑器 14 项、Release 9 项定向复验通过，两配置零警告。Release 初次两个主题相关用例失败，缩短 G 盘临时路径后全量通过。G 盘证据 `w134-native-source.txt`、`w134-freeze.json`、`w134-final-accepted-{wp,np}.json`、`w134-browser-accepted.json`、`w134-verification.json`，台账 `#post-excerpt-and-read-more`。E-039 接续核对查询及单篇的作者名、简介、头像与文章术语的设备样式和上下文，复用 W22、W39、W62 既有样板及作者角色证据。

- TT5-W133 基准 `d74703ec`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5399、最终 5401。核读原版名称对话框、独立模板实体创建、内容草稿分配、返回导航、重复名称后缀与服务端偏好。已有文章和页面可从内容侧栏创建模板、在保留来源草稿的编辑视图修改、返回并独立保存内容。创建 201，原内容在正式保存前保持原分配。两个空名称场景使用 Custom Template。本站继续使用 `custom-` 别名和 120 字符名称上限。显示偏好按站点、账号、主题和内容类型保存到服务端，未写过的偏好可沿用旧浏览器值。两站四个主场景、空名称与本站 W132 六个路由复验合计 135 条断言，访客读回已保存模板，临时内容及模板已回收。编辑器 1085 项、TT5 定向 8 项通过。Debug／Release 构建零警告，Release 全量 845 项通过，Debug 全量首次 844 项通过及 1 项主题安装失败，隔离复跑该类 5 项通过。G 盘证据 `w133-freeze.json`、`w133-native-source-sha256.txt`、`w133-accepted-{wp,np}.json`、`w133-blank-np.json`、`w133-browser-accepted.json`、`w133-verification.json`，台账 `#create-template-from-content-editor`。E-039 接续摘要与阅读更多的设备样式证据，复用查询循环现有样板和访客分页夹具，核对单篇、查询项、链接目标、摘要长度和断点样式。

- TT5-W132 基准 `3c20e8d4`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5397、最终 5399。核读原版模板选择、阅读路由和渲染偏好。普通页面与静态首页补齐可搜索模板预览、实际画布切换及默认复位，无标题模板仍可编辑正文。文章列表页选择和访客一致的 `home` 候选，显示真实文章查询、提示与禁用分配。显示和内容模式均可按浏览器的站点、账号、主题、内容类型恢复。两端 12 主场景，另验两种站点设计入口、专用首页覆盖及无标题可见性，合计 339 条断言。八次换选和八次默认恢复均为 200，匿名输出逐次读回，测试阅读设置、内容和临时模板已恢复。本站复验 W131 10 场景。编辑器 1085 过，旧空模板兼容定向 16 过，Debug／Release 零警告且各 845 过、59 条件跳过。格式、静态检查、5676 条原文和 CLI／宿主通过。G 盘证据 `w132-freeze.json`、`w132-native-source-sha256.txt`、`w132-verified-{wp,np}.json`、`w132-spot-{wp,np}.json`、`w132-browser-accepted.json`、`w132-verification.json`，台账 `#page-template-assignment-and-reading-routes`。内容侧栏直接新建、编辑后回填分配与跨浏览器同步仍开放。随后合并摘要与阅读更多的设备样式和访客证据。

- TT5-W131 基准 `c24c170d`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5395、最终 5396。核读原版编辑器的 `template-locked` 模式、单独模板实体和两种动态块的渲染。文章、页面侧栏补齐「显示模板」与「编辑模板」，前者在真实布局中继续编辑当前标题、正文及特色图，后者在新标签页打开设计并保留内容草稿。桌面键盘和 390px 触摸均可换图。两端各 10 场景、242 条断言通过。四次内容保存及匿名读回为 200，本站另验独立模板保存、访客 H2、内容隔离和恢复原模板。作者和编辑的设计访问均为 403，本站上下文接口同样受限。两站共 15 项夹具回收。全量编辑器 1085 过，末次变更定向 133 过，Debug／Release 零警告且各 845 过、59 条件跳过。类型、资源、定向静态检查、格式、5672 条原文和 CLI／宿主通过。G 盘证据 `w131-freeze.json`、`w131-native-source-sha256.txt`、`w131-final-verified-{wp,np}.json`、`w131-browser-accepted.json`、`w131-verification.json`，台账 `#article-template-context`。E-039 后续可集中核对自定义模板分配、静态首页和文章列表页的模式与上下文。开关当前按编辑器会话保持，分配变化关闭旧布局。随后合并相邻摘要与阅读更多的设备样式证据。

- TT5-W130 基准 `c4c2c539`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5392、最终 5394。核读标题、日期、特色图的安装版声明、PHP、编辑器与主题单篇、查询样板。动态标题和链接继承作者颜色和手机 2px 字距，半透明渐变替换基础底色。特色图与遮罩共用 6／9／12px 圆角，阴影留在图片。当前文章可在画布替换、取消、移除与重新添加，手机实触通过。查询内显示独立文章并复验首图回退。日期格式组和英文译文已补，实测切回默认、改 `d/m/Y` 和链接。六次配对保存及六次匿名加载通过，1090 条断言。另验本站直传 201、保存重开和三宽访客。原版编辑器查询次项显示 2024-06-15，本站和两端匿名页为 2024-06-16。桌面流式字号及外层宽度仍有差异。编辑器 1085 过、定向 66 过，Debug／Release 零警告且全量各 845 过、59 条件跳过。原文、CLI、宿主与夹具清理通过。G 盘证据 `w130-freeze.json`、`w130-final-verified-{wp,np}.json`、`w130-browser-accepted.json`、`w130-upload-np.json`、`w130-verification.json`，台账 `#dynamic-post-title-date-featured-image`。E-039 接续在站点模板工作区核对动态标题、特色图的真实文章上下文和权限，然后归并相邻摘要与阅读更多的设备样式证据。

- TT5-W129 基准 `2ba0ba15`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5388、最终 5391。核读安装版表格声明、原版设备 CSS、条纹、分栏与主题图注。表格字号、颜色、渐变和边框落到内层，图注外层负责间距。平板宽度覆盖保留虚线，双表头条纹从正文起算，带内边距的访客表格在 1440／768／390px 为 645／645／298px。两端四次真实改字号保存 200、重开和六次匿名读回，614 条记录断言通过。分栏父子设备组合通过。桌面画布初次打开时的流式字号、显式左右外边距为 0 的访客横向起点仍有差异。编辑器 1085 过，Debug／Release 零警告且全量各 845 过、59 条件跳过。类型、资源、静态检查、格式、原文、CLI 和宿主通过。夹具回收，临时文件在 G 盘，证据 `w129-freeze.json`、`w129-native-source-sha256.txt`、`w129-final-{combined-wp,accepted-np}.json`、`w129-browser-accepted.json`、`w129-verification.json`，台账 `#scoped-table-appearance-and-columns`。E-039 接续核对查询模板与单篇上下文里的文章日期、标题与特色图，合并 W34 和 B5 的既有记录，补逐项设备覆盖、换图和重置的实测。

- TT5-W128 基准 `cace839d`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5387、验收 5388。核读分页 CSS、PHP、块声明及主题排版。修复上一页和页码在画布覆盖父级字重、页码链接盖过父级链接色，以及两端分布的下一页换行落左。画布悬停色即时更新，保留下划线。两端 390px 下一页换行后距分页左边同为 197.7px，本站手机居中覆盖实测 98.84px。四组编辑保存重开、16 组首页／归档／搜索／索引模板挂载、四组匿名对照及本站两组设备覆盖通过。首末页、越界、独立无结果、焦点、同文档翻页及后退通过。夹具已回收，证据 `w128-freeze.json`、`w128-native-source-sha256.txt`、`w128-styles-*.json`、`w128-browser-accepted.json`、`w128-verification.json`，台账 `#query-pagination-style-inheritance`。E-039 继续核对分栏、栏和表格的逐项组合，复用 W34／W83 已有布局与主题变体场景，补样式作用对象、窄屏编辑和访客。

- TT5-W127 基准 `0b9fe28a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5386、验收 5387。核读原版默认控件菜单、设备作用域、字号预设与自定义以及段落状态 CSS。默认字号、文字色、背景色可在各自菜单单项重置，保留控件、菜单焦点和其他字段。桌面、平板、手机各自保留应有属性，分组重置保留独立链接色。两端文章、页面、分类模板、独立部件及实际 390px 页面共 10 场景保存 200 并重开，三宽访客 12 次。原版在此夹具的设备缩进落在下一段，本站按编辑的区块生效。夹具回收及证据 `w127-freeze.json`、`w127-typography-scopes-*.json`、`w127-native-source-sha256.txt`、`w127-browser-accepted.json`、`w127-verification.json`，台账 `#scoped-typography-option-resets`。继续核对 E-039 的查询分页父与三个子块，优先使用 W89 已有设置证据，补逐项样式、保存重开、真实多页与空结果条件。

- TT5-W126 基准 `b829ed4f`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5385、验收 5386。核读原版菜单的实体及宽度分流、预览保存、权限和令牌，对照本站画布元数据及内容路由。桌面模板键盘打开站点首页，无工作台写入。768／390px 隐藏模板另页入口，768px 保留设备菜单。独立部件保留设备画布，主题区域和覆盖层不会调用内容预览保存。两端 1440／768／390px 共 28 例，内容的干净、已发布与草稿、模板／部件干净与编辑状态均验收。本站手机新建草稿及作者、订阅者、编辑权限另验。原版直接保存自己的已有草稿，本站沿用自动保存并保留正式草稿。夹具已回收，临时文件在 G 盘。证据 `w126-freeze.json`、`w126-native-source-sha256.txt`、`w126-preview-matrix-*.json`、`w126-browser-accepted.json`、`w126-verification.json`，台账 `#editor-new-tab-preview`。下一批继续合并 E-037／E-039 的逐块入口、逐值重置和设备／状态条件证据，再集中补齐缺口。

- TT5-W125 基准 `68cb0e51`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站基准 5383、最终 5385。核读原版画布宽度、拖动、键盘、高度插值、动效与 `block-supports/states.php`。修复显式设备画布留边、居中高度和拖动入口，右侧把手按左方向键由 781px 到 761px，实际向内拖 155px 到 451px 时切换手机作用域。宽度过渡 400ms，高度 200ms，减少动效时停用。设备与状态显式字号以原值生效，普通字号继续流式。四类真实编辑器、四个外层宽度共 32 次作者画布加载和 32 次匿名加载，60 对预览的有效宽度和七个字体样本一致。两端 4vh 在 698px 高时同为 27.92px，缩至 612px 高时同为 24.48px。两端文章与页面共四次实际改手机字号为 38px，保存 200、重开、匿名 390／768／1440px 分别读回 38／26／20px。保持紧凑桌面设备菜单、独立部件桌面布局及 Home／End。编辑器全量 1080 通过，Debug／Release 构建零警告、各 845 通过及 59 条件跳过。类型、资源、定向 ESLint／Stylelint、格式、原文、CLI 与宿主通过。夹具已回收，G 盘 `w125-freeze.json`、`w125-device-matrix-*.json`、`w125-device-resize-*.json`、`w125-responsive-author.json`、`w125-verification.json`，台账 `#device-preview-sizing-and-typography`。

- TT5-W124 基准 `01f7de31`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5380、最终复验 5383。核读原版列表移位、受控部件、实体历史和 REST 权限。本站新增部件拖回模板、两个部件之间拖放、同一部件多引用间移动。跨实体一次撤销重做，同一部件各引用共享单份内容。仅涉及两个部件时保存请求不含模板。1440／390px 六次保存、重开及匿名输出通过，另有 390px 真实 409 回滚且保留本地草稿。桌面从独立页眉只保存两部件，回模板后未勾选的草稿仍在，联动期间恢复修订受保护。原版一次撤销短时重复正文，跨同一部件两个引用时发生正文消失，本站保留原子历史和单份正文。英文撤销及恢复提示复验通过。编辑器全量复跑 1080 通过，Debug／Release 零警告且各 844 通过、59 条件跳过。类型、资源、定向 ESLint、格式、原文、CLI 与宿主通过。夹具已回收，G 盘 `w124-freeze.json`、`w124-wp-discovery-*.json`、`w124-np-verified.json`、`w124-np-localized-between.json`、`w124-verification.json`，台账 `#template-part-transfer-directions`。

- TT5-W123 基准 `0783d65a`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5379、验收 5380。核读原版嵌套上下文、真实标题、访客开合、动效和列表拖放源码。集中修复画布固定 H3、内层串用外层图标，以及两项默认打开时自动关闭遗漏同级。两端各两宽共四个分类模板与四个匿名页，侧栏切换、保存 200、重开、同组互斥、组间隔离、锚点冷载与减少动效通过。访客字号相同，桌面画布 H2 和 H4 分别差 0.71px 和 0.35px。两端桌面实拖正文由模板到页脚部件并重开，本站拒绝锁定面板、支持联合撤销重做和独立部件读草稿。本站 390px 指针实拖整项成功，模拟 409 无部分写入且保留草稿。编辑器 1080 项通过，Debug／Release 均零警告且各 843 通过、59 条件跳过，类型、资源、定向 ESLint、格式、原文、CLI 与宿主通过。夹具已回收，G 盘 `w123-*-accepted.json`、`w123-wp-linked.json`、`w123-verification.json`，台账 `#nested-accordion-and-part-transfer`。

- W125 的前置字体采样 `w125-fluid-canvas-baseline.json` 说明分类模板统一两端侧栏状态后，1440／1280／1024／390px 的 H2／H4／H5 字号一致。W123 一度记录的差异来自侧栏状态不一致，`w123-nested-baseline.json` 由原版参考采样和修前 NetPress 采样汇总并标注了来源。W57 已核过自定义字号，W33／W34 已补验相邻文章链接颜色和侧栏变体。

- TT5-W122 基准 `0290333b`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5376、验收 5378。核读原版九类结构、手风琴与标签命令、固定外壳和标题级别。修复固定标题／面板及标签栏／面板容器可被拆散、嵌套工具栏指错、添加标签顺序与实际文字光标、显式旧级别未随根更新四项。专用新增可补齐旧标签组外壳。1440／390px 四个真实分类模板和四个匿名页，48 组检查。两端实际嵌套插入、标签末尾 Enter、详情插段、撤销重做、保存 200 和重开通过。本站桌面实拖手风琴条目和标签面板，本站重排保留默认标签身份，原版保留原数字索引。访客读到 H4、互斥折叠及标签正文。两端夹具已回收。编辑器最终 1079 通过，首轮已有输入法时序用例复跑通过。两配置零警告且各 843 通过、59 条件跳过，类型、编辑器资源、定向 ESLint、格式、原文、CLI 和宿主冒烟通过。G 盘 `w122-freeze.json`、`w122-template-finite-accepted-final.json`、`w122-verification.json`，台账 `#finite-containers-in-template-canvas`。下一批可核同类 Accordion 嵌套时图标位置、级别继承和开合隔离，再核跨模板部件移动折叠正文或完整条目，复用 W118 的联合保存与冲突夹具。

- TT5-W121 基准 `0d16d9f4`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5374、验收 5375。核读原版搜索模板、样板、查询标题的 PHP／JS、投稿按钮断点、搜索路由与模板 REST 权限。修复窄屏投稿按钮遮挡文档概览，以及 `/?s=` 进入首页并丢失搜索页码。两端双宽、本站四套替代设计共 120 次标题与结果验收，另有 20 次路由加载、四次实际提交及四次翻页。八次模板编辑操作含撤销重做、保存和重开。六次普通角色内容编辑保存成功，模板写入均 403，原版模板 REST 允许普通内容编辑者读取。本站五宽复验投稿文档概览可点，390px 实际提交状态 `pending`。现有搜索词空白处理和公开类型筛选继续沿用。编辑器 1079 项通过，两配置零警告且各 843 通过、59 条件跳过。类型、资源、静态、格式、原文、CLI 与宿主冒烟通过。夹具已回收。G 盘 `w121-freeze.json`、`w121-verification.json` 与 `w121-search-title-*.json`，台账 `#search-template-title-and-narrow-submission`。下一批可补 E-005／E-019 模板画布中 Details、手风琴、标签组的插入、重排和保存，核读原版结构命令及区块锁，并以两宽实际模板重开和访客行为验收。

- TT5-W120 基准 `69795942`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5372、验收 5373。核读原版 `blocks/tabs.php`、`blocks/tab-panel.php`、`blocks/details.php`、两份 Interactivity `view.js`、手风琴样式，以及本站画布、侧栏与访客源码。集中修复隐藏标签和多层折叠的锚点定位、同片段重访及浏览器后退、收起 Details 的图片低优先级。原版只在标签初始化时检查片段，本站保留页内链接与嵌套锚点揭示。1440／390px 文章和页面 72 对、144 次访问。本站 48 次有效锚点到达视口顶部 3px 以内，16 次修前失败操作全部复验。两端手机触摸验证正常图标动画与减少动效零动画。本站桌面作者、手机投稿者和页面编辑者的结构操作、保存 200 和重开均通过。原版两个手机角色复验重排，桌面作者未取得标签次序改变证据。编辑器 1079 项通过，Debug／Release 零警告，全量各 843 通过、59 条件跳过，类型、定向 ESLint、完整格式、原文、CLI 与宿主均通过。夹具已回收，G 盘证据 `w120-freeze.json`、`w120-fragments-accepted.json`、`w120-*role*.json`，台账 `#disclosure-fragment-navigation`。下一批从 E-019 G30 开始，核读原版 `blocks/query-title.php` 和编辑器 `query-title` 注册，集中核对搜索结果模板的搜索词开关、查询上下文、窄屏及角色权限。模板画布里的容器添加和移位留作同组后续补验。

- TT5-W119 基准 `a70c01b3`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5371、验收 5372。核读原版模板分派、`WP_Query`、canonical 和导航块。集中修复四项。`page_id`／`paged` 接通指定页面与列表，静态首页正文页码留根地址，越界回首章；分项日期别名保留月日，无效分项回父归档；首页和文章列表的真实导航项高亮；两种列表首屏提升置顶、后续保持原偏移。原版朴素地址给文章列表传正文 `page` 会跳到文章 ID，本站保留当前列表页。分项日期别名沿用本站地址。
  三宽普通矩阵 204 次、双宽置顶和日期补验 36 次、导航往返 4 次。20 对翻页，普通匹配主区最大差 0.02px，时区 `Asia/Kolkata` 验闰日、跨午夜、跨月和跨年。夹具、请求筛选器、阅读设置及时区均复原。Debug／Release 构建零警告，全量各 843 过、59 项条件跳过，格式、原文清单、CLI 与宿主冒烟通过。证据 G 盘 `w119-freeze.json`、`w119-comparison-accepted.json`、`w119-comparison-sticky-accepted.json`、`w119-routes-navigation.json`，台账 `#reading-front-and-date-archives`。下一批可接 45 号台账的 E-005／E-019，先归并当前专用块的操作证据，再补未核销的角色、窄屏和跨实体作者场景。

- TT5-W118 基准 `6f67be98`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站隔离基线 5367、验收 5370。核读 `edit-site.js:17008–17043`、`editor.js:78259–78332` 和 `core-data.js:18365–18458`。W118-A 模板内、其他引用模板及独立部件共享画布历史、正文和版本，双宽实测双向、两模板、撤销重做、直接和分项保存、干净重开、真实冲突。拖放后在独立部件撤销重做通过，桌面联合保存 200，手机真实冲突 409 两份正式内容保留。当前联合保存一次提交一个父模板，同一部件的跨父模板移动需先完成已有组。
  W118-B 模板内引用、导航目录和独立画布共享菜单草稿及版本。双宽实测双向重排、连续保存、匿名读回及真实冲突。六类草稿跨分区、分项写入、单项失败后另一项成功、重试、取消和放弃均复验。编辑器最终 1079 过，Debug／Release 构建零警告且全量各 842 过、59 条件跳过。类型、资源、静态检查、空白格式、CLI 与宿主冒烟通过。G 盘 `w118-freeze.json` 与 `w118-np-*-accepted.json`，台账 `#shared-template-part-and-navigation-drafts`。下一批可补当前版静态首页、独立文章列表及月／年归档的真实访客路径，结合台账核对样板与导航在这些入口的渲染。

- TT5-W117 基准 `0854851c`。Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5365、验收 5366。核读原版模板、样板、查询、标签风格、Column、导航与灯箱源码。32 个入口先整页发现再集中修复，本站二〇二五 1.0.23 移除标签胶囊额外的行内块规则，补上原版栏内断词。修正测试数据后五种搜索设计分页一致。最终 1440／768／390px 共 96 对、192 次直接 HTTP 页面加载，主区、页眉、页脚最大差 0.82px，390px 垂直文章首屏截图哈希一致。桌面和手机包括 38 对分页、40 对列表跳正文、22 对灯箱、14 对相邻文章、10 对空搜索、8 对标签跳归档、7 对手机菜单及 2 对 404 搜索。保留本站灯箱 Escape 和焦点恢复。两端真实文章编辑器双宽复验标签与 Column。测试夹具和原版临时请求筛选器均已回收。G 盘证据 `w117-freeze.json`、`w117-comparison-accepted.json`、`w117-author-style.json`，台账 `#current-visitor-theme-matrix`。
  Debug／Release 构建零警告，两配置全量各 842 项通过、59 项条件跳过。空白格式、CLI、健康端点、匿名首页通过。本轮浏览器为 Chromium，评论表单查呈现。下一批可依原版站点编辑器源码，对照模板和导航多实体保存、放弃与返回路径的整体操作。当前访客矩阵的静态首页与独立文章页配置、月及年归档留有复查入口。

- TT5-W116 基准 `f3a72f9c`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5363、验收 5364。核读原版 Image／Media & Text 焦点、比例、拖宽及堆叠源码。图片、图文和封面共用焦点控件，拖中只预览，松手单次提交与撤销。Shift 支持 10% 步进与吸附，Escape 取消。图文拖宽同步侧栏，窄屏堆叠时隐藏把手，小图与视频铺满媒体栏。图片保留 Cover 或 Contain 及改变后的比例。真实文章 1440px／页面 390px 12 对和 300 项核验，另查访客 600／601px 堆叠边界。实拖宽度最多相差一个百分点。公开 WXR 经原版解析 14 块，夹具回收。证据 G 盘 `w116-freeze.json`、`w116-verification.json`、`w116-public-wxr.json`，台账 `#image-and-media-text-focal-point`。
  编辑器 1078 项通过。Debug／Release 均零警告，两配置全量各 842 项通过、59 项按条件跳过。类型、正式资源、变更文件 ESLint、格式、CLI 与宿主冒烟通过。下批可从整主题 25 个访客入口及作者入口的证据覆盖做当前版本复查，结合导航、分页、搜索、图像动画和内页交互寻找剩余整页差异。既有全模板访客基线见台账 W54，编辑器余项沿用 45 号台账。

- TT5-W115 基准 `c5fdea76`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5362、验收 5363。核读原版焦点控件、拖动实现、封面保存、特色图访客渲染与效果 CSS。图片、视频、特色图拖动中同步标记、坐标和画布，松手单次保存与撤销。方向键移动 1%，Shift 移动或吸附 10%，Escape 和触摸取消复原。本站固定和平铺的背景位置也随拖动实时移动。普通模式固定，减少动态效果切换滚动并取消标记过渡，平铺保留。有替代文字的效果图片在编辑器和访客呈现名称，装饰图隐藏。实测真实文章 1440px／页面 390px 10 对和 404 项核验，含 Chromium 触摸取消，公开 WXR 原版解析 10 块。WebKit 触摸回退已按源码加规则，本轮没有 Safari 宿主实测。证据 G 盘 `w115-freeze.json`、`w115-verification.json`、`w115-public-wxr.json`、`w115-{wp,np}-drag-1440.png`，台账 `#cover-focal-point-and-motion`。
  编辑器 1078 项通过。Debug／Release 均零警告，两配置全量各 842 项通过、59 条按条件跳过。类型、正式资源、变更文件 ESLint、格式、CLI 和宿主冒烟通过。下一批可集中核对原版 Image 与 Media & Text 的焦点、裁切和媒体比例设置。Docker `block-library.js:37242–37268,43109–43141` 显示二者也接入同一焦点控件。本站 Media & Text 目前仍有独立预览实现，先用真实文章和页面逐项对照再批量处理。

- TT5-W114 基准 `19d12fe7`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5361、最终 5362。核读原版 Cover 取色、对比度、媒体菜单、焦点和分辨率、特色图访客渲染及旧属性迁移。自动色随特色图更新，缺图回白。旧实色和手选实色跨换图保留，文字明暗重算。工具栏可切换并撤销特色图，换图与 Reset 保留透明度，特色图可改分辨率、拖放焦点、独立固定和平铺。保存的是编辑器遮罩状态，访客仍解析当前特色图。公开 WXR 保留可选 `isUserOverlayColor` 和自动色、明暗，特色图保持动态。手选实色与渐变在本站保持已有叠加。两站真实文章 1440px／页面 390px 14 对，12 次特色图变更，保存重开、访客、撤销和主题效果均有浏览器证据。公开 WXR 原版解析 18 块有效。G 盘 `w114-freeze.json`、`w114-verification.json`、`w114-public-wxr.json`，台账 `#featured-cover-overlay`。
  编辑器 1077 项通过，Debug／Release 构建零警告。两配置全量首轮各 840 项通过、59 跳过，生成参考和原文清单同步后，各通过 14 项 CLI 项目复验。类型、正式资源、变更文件静态检查、格式、CLI 与宿主冒烟通过。下一批可集中检查焦点拖动中的即时画布预览，以及固定和平铺背景的可访问名称，然后结合总台账选择后续页面和交互。

- TT5-W113 基准 `0f683327`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5359，最终 5361。核读 Group、Cover、Columns 转换、工具栏预览及五套主题区段样式。Group／Row／Stack／Grid 转 Cover 保留内部原树并转移背景，单内层 Cover 可提升。纯色、渐变和无媒体 Cover 可直接回 Group，内层已有背景优先，带媒体或特色图仍按原版包在 Group 内。外层锚点保留一次。Group、Columns、Column 接通 Default 和 Style 1–5 菜单，桌面悬停和键盘焦点可预览，手机直接应用。内容锁定区段和缩略总览的样式轮换包含 Default。遮罩按原版每 10% 显示，作者数值保存，缺失的旧渐变以透明底呈现。两站 1440px 文章／390px 页面 52 对，46 组撤销重做、保存重开和访客，公开 WXR 原版解析 68 块有效。特色图自动取色仍待核对。G 盘 `w113-freeze.json`、`w113-verification.json`、`w113-public-wxr.json` 及桌面菜单截图，台账 `#group-cover-and-section-styles`。
  编辑器 1076 项通过，遮罩和菜单最终定向分别 48、67 项通过。两配置零警告，全量各 842 项通过、59 项条件跳过。类型、正式资源、变更文件 ESLint、空白格式、CLI 与宿主冒烟通过。下一批可按原版源码和真实文章／页面核对封面特色图取色、替换及保存重开的全链。

- TT5-W112 基准 `e0deffd4`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5357，最终 5359。核读原版浏览器上传、附件旁载、Video 变体及保存源码。接通普通 Video 与 GIF 变体双向切换，以及不透明动图附件转 Video，保留图注、锚点、对齐、类名、外边距和固有尺寸。本站在媒体上传入口用宿主 FFmpeg 生成静音 MP4 和首帧海报，无编码器时仍保存原 GIF。两站真实文章／页面 1440px／390px 共 16 对，八组转换、撤销重做、保存重开和访客自动播放，桌面文章另验证拖放上传。静态和透明 GIF 继续作为图片。公开 WXR 的区块注释尺寸、比例和图注由原版实测 16 块有效，12 个测试原件和伴生文件删除后确认 404。编辑器 1073 过，两配置构建零警告、全量各 842 过及 59 条条件跳过。类型、正式资源、定向 ESLint、格式、CLI 与宿主冒烟通过。G 盘 `w112-freeze.json`、`w112-verification.json` 和 `w112-np-without-encoder-post-1440.json`，台账 `#gif-video-variation`。下一批可集中核对 Group↔Cover 与布局块主题样式菜单。

- TT5-W111 基准 `1035bf85`。原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5354，转换验收 5355／5356，渐变最终 5357。核读四块转换与原生保存，接通 Image／Video／Cover／Media & Text 的十条常规直接路径。图片或视频到封面保留图注为居中大字，图文与封面互转保正文，到独立媒体遵循原版媒体类型和空状态。动态特色图仍可引用，原版自动取色另待。外链封面保留可播放原块，图文目标没有外链保存结构。补 WXR 的渐变类、空视频类型和锚点，双色和文字色可共存，半透明渐变透明底。两站 1440／390px 58 对真实文章及页面编辑器，52 组转换含撤销重做和保存重开，44 对访客，半透明封面两宽截图哈希一致。原版解析 WXR 17 块，夹具已回收。编辑器 1071 过、最终定向 75 过；两配置零警告，全量各 840 过、59 跳过、1 旧字面量断言，更新后各 42 过。整仓八处既有 ESLint 错误。G 盘 `w111-verification.json`、`w111-public-wxr.json`，台账 `#direct-media-cover-transforms`。下一批可集中核对 Video 的 GIF 变体与动画 GIF 伴生媒体、Group↔Cover、布局块的主题样式菜单。

- TT5-W110 基准 `375d646b`。原版 WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5352、转换验收 5353、最终样式复验 5354。核读原版 Columns、Group、Media & Text 的专用变换、保存和 CSS。固定 Grid 等宽分栏，Columns 按原栏数转换 Grid，Media & Text 按左右位置及比例拆出图片或视频和正文。保留锚点、内容、共同外观与权限，补有背景分栏的默认内边距和公开 WXR 父子垂直对齐类。两站 1440／390px 30 对真实文章和页面编辑器、16 对访客及四对样式复验，16 组撤销重做、保存重开，图片加载与视频实际播放，原版 WXR 解析 28 块有效。本站保留作者垂直对齐，原版访客默认样式覆盖该值。夹具已回收。编辑器 1070 过，两配置最终零警告。Debug 全量 841 过、59 跳过，Release 840 过、59 跳过及旧 CSS 断言一项，更新后两配置各四项通过。变更文件静态检查通过，整仓八处既有 ESLint 错误。G 盘 `w110-verification.json`、`w110-public-wxr.json`，台账 `#grid-columns-media-text-transforms`。接续可集中核对 Media & Text／Cover／图片／视频直接变换和布局块主题样式菜单。通用变换证据见 W109。

- TT5-W109 基准 `80623804`。原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5350、验收 5352。核读通用 Details、Columns 变换、工具栏筛选和公开保存。单选及同级多选可转换成 Details 或等宽 Columns，保留原树、锁和历史，新容器直接选中。原版和本站 1440／390px 共 22 对编辑器、八对访客结果通过，本站八组撤销重做、保存重开，公开 WXR 由原版解析 13 块有效。空摘要在本站访客端保留 Details 标签。夹具已回收。编辑器 1069 过，两配置最终零警告。Debug 全量 841 过、59 跳过，Release 840 过、59 跳过且一项既有主题更新测试换独立临时目录定向通过。变更文件静态检查通过，整仓有八处既有 ESLint 错误。G 盘 `w109-verification.json`、`w109-public-wxr.json`，台账 `#details-and-columns-transforms`。接续可集中核对 Grid／Media & Text 专用分栏变换及直接变换的富文本语义，通用折叠和分栏证据可复用。

- TT5-W108 基准 `b3b95a19`。原版 WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5349、验收 5350。核读标题定义、变体作用域、插入器搜索、切换器和公开保存。补英文 Heading 与空块提示，H1–H6 变体仅出现在搜索，标题工具栏显示当前级别并提供其他五级及主题样式。按原版移除权限处理锁定。公开 WXR 保留有效 levelOptions、语义标签、锚点、富文本和样式。两站 1440／390px 实测全部六级、搜索、斜杠、级别和样式、保存重开，本站两宽撤销重做，22 对访客标题内容及字号一致。锁定块四组可应用 Annotation 且无级别入口。原版正文公开 WXR 导入再导出，原版解析 11 块有效。测试夹具已清。编辑器 1067 过；两配置最终零警告，全量首轮各 840 过、59 跳过，区块参考生成后各复验 1 过。G 盘 `w108-verification.json`、`w108-public-wxr.json`，台账 `#heading-level-variations`。原版 Details 等通用结构变换仍需按整条操作链核对。E-041 的远端样本边界见 W106。

- TT5-W107 基准 `78828974`。原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5348、验收 5349。核读原版标题清除选区、正文插入点、设置快捷键和手机焦点处理。W106 连续插入重跑未复现原顺序漂移。实际确认初开和聚焦标题后的插入目标、顶栏设置关闭焦点、手机插入后的输入三处差异。批量修复后共 28 对 1440／390px 编辑器结果与原版插入位置一致，六组撤销、重做、保存重开和匿名读回通过，手机可直接输入新区块。原版插入后面板仍覆盖画布，本站手机主动收起面板使新块可见。构建零警告，Release 840 过、59 跳过，Debug 首轮 839 过、59 跳过，原文目录行号再生后定向两项通过。编辑器 1062 过。G 盘 `w107-verification.json` 和 `w107-{wp,np}-handoff-detail.json`，台账 `#article-inserter-selection-and-focus`。后续可把原版 Heading 搜索的标题级别变体、本站英语名称及真实工具栏和保存行为作为一批；E-041 剩余远端样本仍在 W106 交接中。

- TT5-W106 基准 `1a24d362`。真实 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5347、最终 5348。核读原版提供者登记、预览尺寸和变体及本站的渲染、画布、WXR。批量补 Canva 通用嵌入及 Issuu、Scribd、Pinterest、Amazon Kindle 四个插入变体。两站 24 个 1440／390px 访客视图通过，尺寸一致，Canva 和 Issuu 翻页与返回、Canva 视频持续播放、Scribd 滚动、Pinterest 真实图卡和 Kindle 试读均实测。本站两宽插入六块、切换相应设置、保存重开、直接粘贴 Canva 视频。本站公开 WXR 由原版解析十四块有效，原版公开 WXR 导回后两宽均生成六个查看器。八项回退通过，夹具回收。两种构建零警告，全量首轮各 839 过、59 跳过、1 条原文目录失配，重新提取后两配置定向各两项通过。编辑器最终 1061 过。G 盘证据 `w106-action-verification.json`、`w106-author-{wp,np-final}.json`、`w106-public-import.json`，台账 `#public-publication-embeds`。E-041 保留 Vimeo 与 Reddit 的真实播放／读卡，以及剩余原版提供者。Kindle 当前验证美国站 `/dp/`。SmugMug 样本只返回链接，Imgur 在安装版无端点，Wolfram Cloud 和 Kickstarter 样本 403。接续可集中核对这些提供者和 Crowdsignal 等尚未覆盖的原生入口，以实际可用样本决定范围。

- TT5-W105 基准 `8f29f78a`。原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5346、最终 5347。核读 WordPress 提供者表、块预览与保存，以及四家官方组件和实际高度消息。补 Reddit、Bluesky、Tumblr、X 的专用插入、粘贴、预览、访客卡片、原帖链接及公开 WXR。X 地址规范到 twitter.com，元数据直接走当前 `publish.x.com`。两站 1440／390px 实际插入四类、切换相应设置、保存重开，本站两宽粘贴 Bluesky。八对访客 iframe 尺寸一致，六组 Bluesky／Tumblr／X 渲染真实正文，八次原帖点击打开。Reddit 元数据带明确客户端标识后 200，两站 iframe 均 403，本站可点原帖。本站两份公开 WXR 由原版解析十块有效，原版公开正文导入后两宽四块均有官方 iframe，缺失地址六组回退。夹具已回收。最终构建零警告，Debug／Release 全量各 838 过、59 跳过，末次端点改动相关组各 54 过，编辑器 1049 过。G 盘证据 `w105-verification.json`、`w105-author-{wp-verified,np-final}.json`、`w105-provider-transport.json`，台账 `#public-social-post-embeds`。E-041 继续保留 Reddit 远端可读样本、Vimeo 等实际播放、其余原生提供者。下一批可集中核对未覆盖的公开图卡和文档提供者，先核原版登记和实际可用样本。

- TT5-W104 基准 `fa39d7bb`，原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站修前 5345、最终 5346。核读原版提供者、预览比例和变体登记，补 TikTok 公开视频，以及 YouTube Shorts、直播和播放列表分享路径。直播支持仅有播放器标签宽高的 oEmbed，粘贴保留地址和同源尺寸，原版 WXR 固定模式能从提供者恢复原始宽高。两站 1440／390px 实际插入、切换尺寸、保存重开，八对响应式尺寸一致。本站两宽粘贴 Shorts 保存 422×750px，公开 WXR 经原版解析十块有效，原版公开正文关闭响应式后导入共八项固定尺寸通过，夹具已回收。两种构建零警告，全量各 836 项通过、59 项条件跳过。G 盘证据 `w104-freeze.json`、`w104-author-{wp-guest,np-final}.json`、`w104-fixed-import.json`，台账 `#video-source-variants-and-tiktok`。E-041 的连续播放、Anghami／Animoto／Mixcloud 播放列表，以及原版其余提供者继续集中核对。原版 Reddit 样本 oEmbed 已实测返回引用和官方脚本，可用于后续公开帖子卡片批次。
  YouTube Shorts 和播放列表两站双宽的八次播放均持续。直播样本两站均提示录制不可用，TikTok 两站双宽最终返回 429。Vimeo 仍无连续进度。播放证据 `w104-site-{wp,np}-playback{,-video}-final.json`。编辑器最终 1039 项通过，类型、资源、样式、静态检查、格式、CLI 与宿主冒烟通过。新临时文件和证据均在 G 盘。

- TT5-W103 基准 `bc26e4f8`。核读原版 WordPress 7.1.3 的正文保存、WXR 导出与官方导入器 0.9.7 元数据导入，以及本站转换源码。修前 5344，验收 5345，原版二〇二五 1.5 在 8096。新 WXR 记录公开正文和私有树的对应指纹。完整、旧版及缺少公开正文的备份沿用完整恢复。公开正文有改动时按当前块顺序导入，保留唯一匹配的原样块。原版块编辑器实际修改文章嵌套段落和清空页面，二次导出后均导回成功。本站两种内容在 1440／390px 的编辑器及匿名页面共八个视图通过，重复导入各跳过一项，六条测试内容及临时导入器副本已清理。Docker 中途退出，验收用空参考库已重新初始化为相同版本。G 盘证据 `w103-freeze.json`、`w103-{discovery,accepted}-roundtrip.json`、两阶段 WXR 和 `w103-wp-recovery.log`，台账 `#wordpress-edited-wxr-body`。旧备份中经外部编辑但仍带私有树的正文沿用旧规则。E-041 的 Vimeo 实播、Anghami／Animoto／Mixcloud 列表可用样本及其他原生提供者继续开放。
  Debug／Release 最终构建零警告。全量首轮每种配置 825 项通过、59 项条件跳过，唯一失败的头像迁移测试改用真实导出夹具后在两种配置各通过 1 项。格式、CLI、宿主健康和首页通过。C 盘清理 35 个 NetPress 空临时目录，约余 173 GiB，新增证据与临时文件均在 G 盘。

- TT5-W102 基准 `10c824ae`，原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5344。核读提供者、嵌入变体、比例及实际保存标记，补 Speaker Deck、Flickr 公开照片／短链／相册及 Cloudup 图片。双站 1440／390px 插入四块、尺寸切换、保存重开，本站公开 WXR 由原版解析八块有效。演示两档尺寸和翻页前后通过，Flickr 相册使用官方独立 iframe 并约束窄宽，两宽实际前进和返回。Cloudup GIF 两站两宽各四帧实测不同。失效来源回退通过，夹具清理。补证 Spotify 双站双宽匿名试听和带 Player ID 的 Dailymotion 本站双宽视频／列表持续播放。两种构建零警告，全量各 825 过、59 跳过，编辑器 1035 过。G 盘证据 `w102-freeze.json`、`w102-author-{wp,np}.json`、`w102-site-np-surfaces-{final,album-cards-final}.json`、`w102-site-{wp,np}-{surfaces-animation,media-recheck}.json`，台账 `#public-photo-album-and-deck-embeds`。E-041 的 Vimeo 实播、Anghami／Animoto／Mixcloud 列表可用样本及其他原生提供者继续开放。第三方修改公开正文但保留旧私有正文的 WXR 合并仍独立，其他页面按当前后续证据核销。

- TT5-W101 基准 `3b0ee683`，真实 WordPress 7.1.3／二〇二五 1.5 在 8096，本站验收 5342 和 5343。核读提供者表、原版变体、比例算法与保存标记。补 Mixcloud 节目和资料卡、ReverbNation 艺人和歌曲、Dailymotion 带 Player ID 的列表及参数和权限。两站 1440／390px 插入、切换尺寸、保存重开，两篇本站 WXR 经原版解析六块有效。Mixcloud 与 ReverbNation 访客实测持续播放，本站双宽失效 Mixcloud 回退链接。编辑器 1030 项，最终两配置构建零警告、相关组各 81 项。首轮 Debug 823 项通过、59 跳过，Release 822 通过、59 跳过、1 项主题切换 CLI 失败，隔离复验通过。G 盘证据 `w101-freeze.json`、`w101-author-{wp,np-final}.json`、`w101-site-wp-saved-sdk.json`、`w101-site-np-{verified,verified-final,boundaries-final}.json`，台账 `#mixcloud-reverbnation-dailymotion`。E-041 剩余 Vimeo、Spotify、配置 Dailymotion 实播，以及 Anghami、Animoto 和 Mixcloud 列表的有效嵌入样本。第三方修改旧私有正文的 WXR 合并仍独立。

- TT5-W100 基准 `8963eae4`，Docker WordPress 7.1.3／二〇二五 1.5 8096，本站最终 5341。核读原版 oEmbed 提供者表、嵌入变体和实际保存标记，本站对照粘贴、服务端解析、画布、访客和 WXR。批量修复 TED 语言、Vimeo 分享哈希、Vimeo 和 Spotify 播放器权限及 Spotify 富媒体导出 21:9。两站 1440／390px 实际插入、双向切换尺寸、保存重开；两篇本站 WXR 经原版区块解析，六块有效。TED 西班牙语与 SoundCloud 双站双宽测得持续进度。夹具已清理。两配置构建零警告，编辑器全量复验 1025 项。Release 813 过、59 跳过。Debug 首轮 812 过、59 跳过、1 个插件启用 422，隔离复验该组 3 过。G 盘证据 `w100-freeze.json`、`w100-wp-oembed.json`、`w100-author-{wp,np}.json`、`w100-site-np-verified.json`、`w100-site-{wp,np}-soundcloud.json`、`w100-spotify-wxr-verified.json`，台账 `#remote-embed-source-options`。E-041 继续集中核对 Vimeo、Spotify 和带 Player ID 的 Dailymotion 持续播放，以及 Mixcloud、Anghami、Animoto 和 ReverbNation 有效访客样本。第三方修改旧私有正文的 WXR 合并仍是独立余项。

- W99 验证记录补充。两配置零警告，编辑器 1021 项。全量首轮两配置各 799 项通过、59 跳过、1 个既有主题安装用例失败。最终相关组 Release 63 过，Debug 62 过，另一个主题安装用例失败。两个 Debug 用例单独复验均通过。证据为 `w99-{Debug,Release}-{build,test,recheck}.log`、`w99-Debug-theme-isolated.log`。

- TT5-W99 基准 `0e2b63c9`，Docker WordPress 7.1.3／二〇二五 1.5 8096，本站最终 5340。两宽发现并修复 VideoPress、WordPress.tv 和 Pocket Casts 在编辑器 422、访客链接回退。服务端目录和前端均注册，WordPress.tv 固定 oEmbed 端点读取经验证的编号和尺寸，公开 WXR 保留原版 `wordpress-tv-embed`。两站双宽实际插入、尺寸切换、保存重开，三种播放器访客时间均持续前进。本站两篇公开导出由原版解析六块有效，夹具已清理。G 盘证据 `w99-freeze.json`、`w99-wp-oembed.json`、`w99-site-{wp,np}-{candidate,existing}.json`、`w99-author-{wp,np}.json`，台账 `#remote-videopress-and-podcasts`。YouTube 桌面双站持续播放已补证。继续按 E-041 处理其余播放状态与可用提供者，Mixcloud 原版播放器连接关闭、Anghami 返回 406，Vimeo、Spotify、SoundCloud 和 TED 当前仍未确认持续进度。第三方修改旧私有正文的 WXR 合并仍是独立余项。

- TT5-W98 基准 `65b0bd32`，原版 Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5337。核读原版默认讨论、编辑器与列表控制、页面模板和评论区块，本站对照初始化、存储、渲染与订阅。页面新建默认关闭，文章随站点设置，旧库两种 provider 升级关闭旧页面的开启标志并递增版本，保留留言。WXR 显式状态往返，缺省页面关闭。两站 1440／390px 完成讨论开关保存重开、访客提交与回复、关闭后留存和订阅；本站从块插入器新增表单块并保存草稿，双站桌面快速／批量编辑实测。夹具已清理。两配置构建零警告、编辑器 1014 项。首轮后台两条断言调整后全模块各 105 过、1 跳过，Release 主题包 422 独立复验 3 过。PostgreSQL 迁移 1 过。G 盘证据 `w98-freeze.json`、`w98-{wp,np}-{discovery,verified,page-list}.json` 及日志，台账 `#page-discussion`。W97-D 闭合。接续按台账集中核实 E-041 余下远端提供者及播放进度，第三方修改旧私有正文的合并仍是独立余项。

- TT5-W97 基准 `77eda912`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5335／5336。核读发现链接、评论查询及 RSS/Atom 模板，修复全站和单篇订阅缺失。两站 1440／390px 验证获批留言、锁定及解锁、私密单篇和站点隔离。本站补 RSS 发现、路径和朴素查询别名、稳定 GUID、Atom 回复、HEAD 与审核 4／3 条更新，实际点到第一页回复及第二页锚点。锁定条目引导回文章解锁，未授权私密订阅 404，原版为空 XML。本站页面类型当前仍拒绝发表评论，显式页面订阅可访问。补采原版页面默认关闭且可手动开启，本站新建页面原始标志 true 但不支持评论。继续核对显式设置、既有页面默认和模板显示再决定迁移。临时内容已清理、原版选项已还原。编辑器 1014 项，两配置各 796 项、59 条件跳过，零警告。G 盘证据 `w97-freeze.json`、`w97-wp-{baseline,reference}.json`、`w97-np-{baseline,verified}.json`、`w97-page-discussion-defaults.json`，台账 `#visitor-comment-feeds`。E-041 其他提供者与持续播放、WXR 第三方修改旧私有正文合并继续单列。

- TT5-W96 基准 `c219684b`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5335。核读安装版 LinkPreview、URL 详情 REST 和绑定权限，冻结 E-034 的标题／图标、授权／回退、绑定只读三项。本站正文只在打开已有跨源 HTTP(S) 链接时调用同源 API，实际连接及重定向复用公开 IP 守卫，网页和图标有界。两站 1440／390px 对照两个真实网页，本站作者复验标题、位图、延迟后切换、复制原址、重开、原文与匿名页。缺失与回环 404，非 HTTP 和站内相对地址跳过站外预览，IANA 公开重定向通过，隔离夹具验证生产回调拒绝回环重定向和图标。原版未登记文章字段和本站绑定文章标题的段落均禁用链接编辑和正文输入，旁边正文可保存。两站测试内容及本站临时作者已清理。编辑器 1014 项通过，两配置零警告。Debug 796 过、59 跳过，Release 首轮 795 过、59 跳过，主题包替换所属组复验 3 项通过。G 盘 `w96-freeze.json`、`w96-native-details.json`、`w96-wp-reference-final.json`、`w96-np-baseline.json`、`w96-np-verified.json`、`w96-private-hops.log`，台账 `#external-link-preview-and-bindings`。E-041 其他远端提供者与持续播放、WXR 第三方修改旧私有正文合并继续单列。

- TT5-W95 基准 `4f6c7dff`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站 5334。核读安装版区块覆盖层、提供者变体、oEmbed PHP 和嵌入样式。冻结 E-041 的固定 Spotify 重选、SoundCloud、TED 与 Dailymotion 分支。远端预览在完整点击后才交给 iframe，桌面原复现和回归通过。两宽验证 SoundCloud 曲目固定 400px、个人页 4:3／450px、TED 16:9／画布 338px／匿名 282px，失效 422、重试、保存重开、匿名尺寸和有效播放器文档。Dailymotion 普通地址默认播放器 403，显式 Player ID 200，保留原有回退。两宽实际插入和原版解析通过，最终 CLI 反向导入保留两媒体与普通讲者链接。持续播放仍待验，旧 SoundCloud 数字 ID 裸播放器沿用迁移回退。两站夹具及转发已清理。G 盘证据 `w95-freeze.json`、`w95-providers-{wp-baseline,np-final}.json`、`w94-np-w95-reselect-verified.json`、`w95-inserter-np-{final,mobile-verified}.json`、`w95-wxr-import.json`，台账 `#remote-embed-selection-and-providers`。编辑器首轮两项异步用例失败，定向及最终 1014 项通过。两配置各 796 过／59 条件跳过，最终重建零警告，Transfer 各 32 项复验通过。接续 E-034 的站外链接元数据和绑定字段宿主验证，E-041 其他远端提供者与持续播放继续单列，WXR 第三方修改旧私有正文合并单独审查。

- TT5-W94 基准 `d5815f01`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5333。核读安装版 block-library、components、嵌入样式及 oEmbed 控制器，冻结 E-041 的 404 回退、固定视频画布、Spotify 比例与远端播放器选块四项。两站用真实 YouTube、Vimeo、Spotify 在 1440／390px 验证响应式、换源与取消、失败重试、转链接、保存重开和匿名页。本站播放器二次点击接收焦点，离开恢复选块。Vimeo 404 转 422，暂时性失败可用后备尺寸。固定视频画布高 338px，匿名页高 281px，Spotify 响应式 21:9、固定高 152px。桌面初验关闭设置后重选固定 Spotify 的侧栏回到段落，保持设置打开复验两个方向通过，重选条件留在 E-041 核对。第三方播放器已加载，持续播放未核销。两站夹具和本轮临时 HTTPS 转发已清理。G 盘证据 `w94-freeze.json`、`w94-wp-verified.json`、`w94-np-desktop-verified.json`、`w94-np-final.json`、`w94-np-accepted.json`，台账 `#remote-embed-authoring`。编辑器 1014 项通过，两配置零警告，各 796 过、59 条件跳过。类型、样式、格式、CLI、健康与首页通过。接续 E-041 的固定预览重选和其他提供者，E-034 站外元数据与绑定字段宿主验证、WXR 第三方修改旧私有正文合并继续单列。

- TT5-W93 基准 `6a7c3d6f`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5331。核读安装版 format-library、block-editor、editor，补 E-034 正文建草稿页、实体标记与同源预览、复制及反馈。管理员和作者两档宽度共四组均验证，创建权限、草稿匿名 404、撤销仅改正文、重做、保存重开、后来发布 200、手输地址清旧关联、503 重试均通过。本站窄屏管理员首轮固定等待后重开未读到链接，等待实际保存响应后复验通过。两站内容和账号均清理。编辑器 1014 过，两配置零警告，Release 796 过／59 条件跳过，Debug 全量 795 过／59 条件跳过，共享主题包同步失败一项所属组 5 项复验通过。G 盘证据 `w93-freeze.json`、`w93-wp-verified.json`、`w93-np-verified.json`、`w93-np-mobile-admin.json`，台账 `#inline-link-entities`。E-034 的站外元数据和绑定字段宿主验证仍单列。接续优先核对 E-041 远端有效嵌入提供者的响应式、换源、失败回退和匿名输出，复用 W27、W28、W82 的站内卡片与动效证据。WXR 第三方修改旧私有正文合并继续单独审查。

- TT5-W92 基准 `7220fa6b`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5330。核读安装版 format-library、block-editor、editor，冻结并修复正文链接的初始页面建议、画布点击预览与选区同步、已有链接的显示文字／nofollow／CSS 类。两站普通页面与文章各在 1440／390px 实测。本站最终 4 组通过快速扩选、撤销重做、取消、移除、保存重开与匿名读回。E-035 非空搜索一次 Escape 回顶栏和单独清空均核销。引文署名继续提供原有新窗口选项。保留本站折叠光标 Ctrl+K 和现有新窗口 `noreferrer` 策略。英文控件、点击竞态和引文首轮差异已复验通过。两端夹具已清理。编辑器 1014 过，Debug／Release 零警告，各 796 过、59 条件跳过，格式、CLI、宿主健康和首页通过。证据在 G 盘 `w92-freeze.json`、`w92-wp-matrix.json`、`w92-{wp,np}-branches.json`、`w92-{wp,np}-controls.json`、`w92-np-verified-final.json`，台账 `#inline-link-and-inserter-focus`。接续 E-034 的正文链接实体操作，先实测安装版建草稿页、选中实体的预览与复制、受限用户和绑定字段，再决定正文与导航共用的页面创建和读取契约。WXR 第三方修改旧私有正文合并继续单独审查。

- TT5-W91 基准 `9b3ccb67`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5328。核读实际安装版 keycodes、editor、block-editor、components 和焦点样式。完成 S-07 四项，含 Windows／Apple 平台访问组合键、帮助同键开关及列表键帽、窄屏设置页签和关闭回焦、区域 4px 焦点边框。本站普通页面、索引、独立页脚及父模板打开的聚焦页脚在 1440／782／390px 共 17 组通过，Apple 使用平台模拟。两站核对 781／782／783 边界、F6 及遮挡区域差异。本站跳过遮挡区域，原版关闭设置可能回到页面主体。最终夹具清理完成。编辑器全量 1014 过，修复旧分页测试夹具和首轮模板默认区块页签问题。两配置零警告，翻译源码位置重新提取后定向门禁各 2 过。G 盘证据 `w91-freeze.json`、`w91-discovery-wp.json`、`w91-focused-wp.json`、`w91-boundaries-{wp,np}.json`、`w91-accepted-np-final.json`、`w91-accepted-np-final-focused.json`，台账 `#editor-platform-shortcuts-and-keyboard-focus`。接续 E-034／E-035 的正文链接与插入器焦点实测，先核对安装版的 LinkControl、RichText 与全局插入器关闭条件，复用既有范围链接及 Escape 证据，优先补真实保存、撤销重做、已绑定和只读分支。WXR 第三方修改旧私有正文合并继续单独审查。

- TT5-W90 基准 `cad75eae`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5326。核读实际原版 query view、router、分页 PHP 和兼容声明，完成 E-036 的 W90-A 至 E。本站 1440／390px 各 10 组通过，验证上下页预取、键盘／触屏回焦、400ms 加载播报、两查询地址和历史、竞态清除忙碌、同址合并、503／10 秒超时、共享分组和不兼容短代码回退。浏览器历史两宽均 0 次新增请求。保留共享键整页同步，原版局部操作的未增强同组查询会保持旧页。两站夹具已清理。Debug／Release 零警告，各 796 过、59 条件跳过，真实 Chromium 新回归 1/1。Release 首轮短代码测试失败，原用例定向和全量复跑通过。格式、CLI 和宿主冒烟通过。G 盘 `w90-freeze.json`、`w90-discovery-{wp,np}.json`、`w90-compatibility-{wp,np}.json`、`w90-reference-boundaries-wp.json`、`w90-accepted-np.json`，台账 `#query-navigation-history`。接续 S-07 的概览已打开时从面板外按 Shift+Alt+O、区域切换、快捷键与窄屏覆盖层。沿用 W63 的三种页面、三档宽度和关闭回焦证据，先读实际安装版 edit-post、edit-site 和 block-editor 的区域导航与快捷键。WXR 第三方修改旧私有正文合并继续单独审查。

- TT5-W89 基准 `f758eda4`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096，本站最终 5325。核读原版模板、命名区段、四分页块的工具栏、设置、样式和 PHP 输出。W89-A 至 D 完成。两端 1440／390px 的首页、归档、搜索和索引都有区段外更换设计，进入区段后可编辑内部。首页更换照片博客、取消回焦、继承、同级区块和撤销通过，本站桌面保存重开并恢复原装模板。纯页码条件、箭头标签重置、四块字号和父布局、匿名链接可访问名称、保存重开和局部翻页均实测。REST 目录恢复已有交互能力，兼容查询保存后两宽实测一次文档请求和两次局部请求。双站夹具已清理。Debug／Release 各 796 过、58 条件跳过，零警告，编辑器 1014 过。格式、类型、静态检查、资产、CLI 和宿主冒烟通过。G 盘 `w89-freeze.json`、`w89-scope-wp.json`、`w89-catalog-np.json`、`w89-accepted-{wp,np}.json`、`w89-accepted-np-mobile-template.json`，台账 `#template-query-and-pagination-authoring`。本站首轮手机模板的撤销控件采集由画布快捷键复验替代。接续按 E-036 集中核对公开查询局部导航的预取、焦点、快速操作与多区域历史。先读实际 WordPress `wp-includes/blocks/query/view.js` 及当前 `query-navigation.js`，复用 W85、W86、W89 的分组、保存、前进和后退证据。WXR 第三方修改旧私有正文合并是独立余项。

- TT5-W88 基准 `db0ba3cc`，Docker WordPress 7.1.3／二〇二五 1.5，本站最终 5324。核读查询样板候选、整块替换、核心四样板与标题搜索。冻结并完成 W88-A 至 D：工具栏换设计及锁定、起始和已有查询的整块替换、候选与标题搜索、Display／Show 分离。双站 1440／390px 实测两种二〇二五样板、取消回焦、撤销重做、保存重开、访客下一页和后退；本站预览请求按页面查询。核对原版 Popover 的脚本入场条件，本站桌面保留减少动效，手机即时全屏，最终手机复验通过。两站夹具已清理。Debug／Release 各 796 过、58 条件跳过，零警告，编辑器 1014 过。格式、类型、静态检查、资产、CLI 和宿主冒烟通过。G 盘证据 `w88-freeze.json`、`w88-discovery-{wp,np}.json`、`w88-accepted-{wp,np}.json`、`w88-accepted-np-mobile.json`、`w88-picker-motion-{wp,np}.json`、`w88-template-scope.json`，台账 `#query-design-picker`。接续按 E-039 核对模板里的命名查询区段替换权限及分页子块的设置、样式和访客对应。WXR 第三方修改旧私有正文合并仍是独立余项。

- TT5-W87 基准 `3a66d959`，Docker WordPress 7.1.3／二〇二五 1.5，本站最终 5323。核读原版查询检查器、父级与文章形式令牌、显示和单篇上下文。冻结并完成 W87-A 至 D：父级令牌与顺序排序、文章形式令牌、显示重置与站点每页设置、条件排除与继承提示。双站 1440／390px 通过保存重开、图片形式、C／B／A 排序、下一页及返回。本站 390px 菜单用键盘复验。两站阅读设置临时改 6 后恢复 10，夹具已清理。本站索引、搜索、单篇和页眉部件编辑器挂载通过。Debug／Release 各 796 过、58 条件跳过，零警告，编辑器 1014 过。格式、类型、静态检查、资产、CLI 和健康检查通过。证据在 G 盘 `w87-freeze.json`、`w87-discovery-{wp,np}.json`、`w87-accepted-wp.json`、`w87-accepted-final-np.json`、`w87-site-editor-smoke.json`，台账 `#query-settings-and-filters`。接续按 E-039 核对已填充查询的样板替换、查询起始样板选取与预览。原版 `PatternPicker` 在 `block-library.js:64720` 附近，本站当前入口为 `canvas/views/QueryStarter.tsx`。分页子块样式与第三方修改后的旧私有正文合并策略另有余项。

- TT5-W86 基准 `26ff9a5d`，Docker WordPress 7.1.3／二〇二五 1.5，本站最终 5321。核读原版查询补号、块复制、公开 WXR 导出及官方导入器 0.9.7，对照本站画布事务和渲染、导入、导出。冻结并完成查询复制身份与公开 WXR 分组两项。两端 1440／390px 通过打开、复制、撤销重做、保存重开、匿名下一页和后退。本站用列表菜单完成复制，首轮画布快捷键的自动化未触发。验证官方导入器、本站完整备份和纯公开正文三条路径，夹具与导入器临时副本已清理。Debug／Release 各 796 过、58 条件跳过，零警告。编辑器首轮一条既有输入法时序测试失败，定向及最终全量 1014 项均通过。格式、类型、ESLint、资产构建、CLI、宿主健康和匿名首页通过。G 盘证据 `w86-freeze.json`、`w86-discovery-{wp,np}.json`、`w86-accepted-{wp,np}.json`，台账 `#query-pagination-identity`。36 个 C 盘旧验收目录均为空。继续按 E-036、E-039 核对查询检查器的条件控件、画布编辑和访客联动。第三方编辑后的旧私有正文合并策略留在导入审查。

- TT5-W85 基准 `ba8cddd5`，Docker WordPress 7.1.3／二〇二五 1.5，本站最终 5320。核读三个原版新闻首页样板、查询参数、偏移、分页与 found_posts。12／14 篇，1440／390px，三个首页、归档、搜索共 20 组双站验收，结果顺序、页码、空页、返回和旧链接通过。数字共享组及无 ID 独立局部导航两宽通过，独立查询焦点和参数保留，夹具已清理。Debug／Release 最终各 795 过、58 条件跳过，零警告。G 盘 `w85-freeze.json`、`w85-discovery-*.json`、`w85-accepted-final-*.json`，台账 `#news-query-pagination`。本批使用原版页码语义于原版查询树，本站旧 WXR 投影仍保持独立。接续可核查询循环经真实编辑器复制或 WXR 导出、重导入时的分组和导航契约，并对照 E-036 及 E-039。

- TT5-W84 基准 `f5b6a4a8`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5317。核读 `Caption`、原版分组行列命令与区块声明。补齐表格图注富文本、移除撤销、多行表头、画布真实 th、分组提示和按选区启用的工具栏。两端 1440／390px 真实输入、插行插列、列对齐、保存重开、访客分组均通过。桌面顶部工具栏偏好已恢复，夹具已清理。多行表头兼容旧记录，HTML／WXR 及组内 rowspan 复验。Debug 795 过、58 条件跳过，Release 首跑仅参考文档生成检查，刷新后定向通过。编辑器 1013 项。G 盘 `w84-freeze.json`、`w84-discovery-*.json`、`w84-reference-*-wp.json`、`w84-accepted-*-np.json`，台账 `#table-caption-and-sections`。画布以单一格网承载编辑，公开输出采用实际 HTML 分组。下一批从 E-039 余项和主题匿名页台账交叉筛选同一页面流程，先核对源码和真实操作再冻结。

- TT5-W83 基准 `89c71ac9`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5316。核读分栏、单栏和表格区块声明、原版命令、工具栏及 CSS。实测增加栏数保持比例和自动栏宽、父子垂直对齐、桌面拖动撤销、窄屏堆叠和表格分组重置。两端 1440／390px 保存、重开、访客验证通过，夹具已清理。保留减少栏数合并正文及表格工具栏提升首行行为。Debug／Release 构建零警告，各 795 项通过、58 项按条件跳过，编辑器 1011 项通过。G 盘 `w83-native-layout-{metadata,source}.json`、`w83-freeze.json`、`w83-discovery-{wp,np}.json`、`w83-reference-*-wp.json` 和 `w83-accepted-*-np.json`，台账 `#columns-and-table-authoring`。继续按 E-039 核表格工具栏图注与画布分组及相关区块。另将 C 盘 3 个已停用的 TT5 临时目录中的 78 个文件（260715 字节）移到 G 盘，校验哈希。清单 `c-temp-recovery-w83/move-report.json`。

- TT5-W82 基准 `a34ff421`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5315。核读 Gallery、Video、Embed 声明与检查器、原版图库 CSS、主题间距。图库分离局部列表／设置／样式，补媒体库追加、文章附图确认与撤销、短行铺满，保留旧 ID 图库。视频分离样式、补播放联动和重置。站内嵌入两模式与原版匿名实测，响应式 645×363 和 330×186，关闭走原尺寸及沙箱高度。两宽保存重开、访客和清理通过。G 盘 `w82-native-media-{metadata,source}.json`、`w82-freeze.json`、`w82-reference-wp.json`、`w82-embed-public-wp.json`、`w82-accepted-np.json`，台账 `#gallery-video-and-embed-authoring`。接续 E-039 的 Columns、Column、Table，先核实际控件和已验范围，补真实拖动与保存重开证据后一次冻结。临时文件在 G 盘。

- TT5-W81 基准 `1e6e54b7`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5314。先核原版 `PreviewField2`、模板编辑的主实体、评论和查询分页源码，以及 `useMovingAnimation`。八个内置模板两视图均呈现结构示例，公开循环、实际页面样例和私密隔离通过。首页、页面和模板的点击、键盘、拖宽松手与两种返回通过同文档验证，实际帧记录为 400ms 画布变换、300ms 侧栏淡入淡出，减少动效为零。本站使用浏览器快照，原版移动实时画布。两目录各五组回归通过，夹具已清理。Debug／Release 最终零警告，各 795 过／58 条件跳过，翻译生成后两配置定向复验。NP/UI 250 项。G 盘 `w81-native-source.json`、`w81-freeze.json`、`w81-discovery-{wp,np}.json`、`w81-motion-wp.json`、`w81-accepted-np.json`，台账 `#stock-template-previews-and-canvas-transition`。下一批优先从 E-039 的 Gallery、Video、Embed 的真实设置与样式侧栏开始，核当前主题能露出的控件与旧验收证据，按媒体编辑流程一次冻结。

- TT5-W80 基准 `43187db6`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5313。核原版模板目录 `PreviewField2`、八类动态区块和 `ResizableFrame`。自建模板目录与列表画布在有无分配时均呈现占位，独立预览只选实际分配的无密码公开内容。首页、页面和模板列表补齐 150% 拖宽、200px 阈值、松手回弹或进入编辑，方向键保持常规范围。两站实测 1440／1920px 和返回，本站另验 390px 缩略图、权限及公开样例。证据 `w80-native-source.json`、`w80-freeze.json`、`w80-discovery-wp.json`、`w80-discovery-np.json` 和 `w80-accepted-np.json`，台账 `#site-editor-template-examples-and-canvas-snap`。继续对照原装模板在列表与网格的具体动态区块，以及原版 `canvas-mode-edit-transition` 与本站路由过渡差异。临时文件留在 G 盘。

- TT5-W79 基准 `82b551ea`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5312。核 `core/views`、四目录 useView 和原版账号元数据。按账号分别保存页面、模板、样板、模板部件的布局、排序、密度、条数、适用字段和筛选。旧深链接显式参数优先，搜索、选择、页码及路由分组继续由地址承载。两站均实测两账号，本站 1440 修改、390 重新登录验证恢复、重置、权限及筛选。Debug／Release 零警告，完整门禁唯一失败为本地化行号，刷新复验后各 794 项通过、58 跳过。G 盘证据 `w79-native-source.json`、`w79-freeze.json`、`w79-discovery-wp.json`、`w79-discovery-np.json`、`w79-final-browser.json` 和 `w79-canvas-regression-np.json`，台账 `#site-editor-directory-account-views`。接续从原版无样例时动态区块的预览数据，以及极限拖宽到全编辑的交互开始集中核对。临时文件留在 G 盘。

- TT5-W78 基准 `fa2ed7a3`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5311。核模板 REST 作者来源、说明和无样例预览。完成无公开样例时渲染指定主题模板、自建可视模板记录真实创建者、内置修改版保持主题来源、工作台 API 说明写入及清空。两端 390／1440px 和本站五组目录回归通过；实测第二账号保存、401／403／404、公开样例、纯文本转义和夹具清理。双配置各 793 过／58 跳过，最终构建零警告。G 盘 `w78-freeze.json`、`w78-native-metadata-source.json` 和 `w78-final-browser.json`，台账 `#template-author-description-and-empty-sample-preview`。继续核原版 `core/views` 的按用户视图与 URL 查询优先级，复用现有用户偏好机制。另有动态区块无样例占位和 W76 极限拖宽差异。临时文件留在 G 盘。

- TT5-W77 基准 `8f539b68`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5310。核读 `PageTemplates2`、模板路由和默认类型说明。完成三视图可见字段、标准说明、1440px 四列 251px 网格、380px 列表加真实主题画布、窄屏操作菜单、拖动／键盘／减少动效和返回。两站十组目录、本站五组页面目录及延迟搜索历史通过。双配置各 793 过／58 跳过，最终构建零警告，NP/UI 250 项。G 盘 `w77-freeze.json`、`w77-native-template-source.json`、`w77-final-browser.json` 和 `w77-grid-geometry.json`，台账 `#site-template-directory-description-and-preview`。接续核真实模板作者、自定义说明和没有公开样例的块画布；原版 `core/views` 的持久化继续按共享存储契约核对。临时文件留在 G 盘。

- TT5-W76 基准 `73b2a2dd`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5309。核读 `edit-site.js` 的列表路由、区域、画布实体与调宽源码。合批实现桌面 380px 列表及选中预览、独立 Edit、触屏目录、调宽与减少动效、编辑返回焦点，以及受授权的草稿／私密／密码页预览。两站 390／782／783／1440px 共十组通过，无脚本异常且夹具已清理。Debug／Release 各 793 通过、58 跳过，NP/UI 250 项。证据 `w76-freeze.json`、`w76-native-shell-source.json`、`w76-native-resize-source.json` 和 `w76-final-browser.json`，台账 `#site-page-list-preview-canvas`。本站画布调宽受右栏限制，原版极限拖宽切编辑仍有差异。接续集中核对模板目录的说明字段、属性、列表右侧画布与来源视图，原版 `core/views` 用户偏好另有共享存储契约。临时文件留在 G 盘。

- TT5-W75 基准 `c0279ff5`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5308。先核安装版 DataViews、`PageTemplates2`、`PostList` 和实际路由，再合批修正两目录的窄屏工具栏、外观、编号分页及进入真实编辑器后的返回。两站各六组通过，另五组动效与四组样板目录回归。原版页面与模板夹具已清理。两配置各 792 项通过、58 项条件跳过，NP/UI 250 项。G 盘证据 `w75-native-dataviews-source.json`、`w75-freeze.json`、`w75-directory-accepted-{wp,np}.json` 和 `w75-directory-motion.json`，台账 `#site-pages-and-templates-directory-controls`。接续从原版 `edit-site.js:60560–60568` 与选中页面路由集中核对桌面 380px 列表和右侧画布、编辑入口及焦点，另核模板说明、标题字段与 `core/views` 用户视图。临时文件继续在 G 盘。

- TT5-W74 基准 `6e63b860`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5307。核读安装版 DataViews 路由、筛选、外观、预览尺寸与分页。合批修复窄屏图标工具栏、越界菜单、外观面板、活动筛选和页码选择。9 组浏览器操作通过，含 390px 两种动效偏好、同步筛选的真实原版夹具、视图重置和后退后的组合状态。本站设置随地址，原版用户偏好另存。G 盘 `w74-freeze.json`、`w74-native-toolbar-source.json`、`w74-native-options-source.json` 和 `w74-final-browser.json`，台账 `#site-pattern-directory-toolbar`。接续从站点页面、模板目录的同类窄屏控件与路由开始，先核既有验收和真实 WordPress 源码。

- TT5-W73 基准 `3e636a47`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5306。恢复专用参考站，核读 `edit-site.js`、`compose.js` 和 `edit-site/style.css`。补齐 W48 手机卡片标题证据，合批修正 782px 含边界的分类导航与卡片列宽、只读标记、目录与详情返回焦点。两站 12 组目录状态加四组手机／键盘用户样板实进块编辑器与返回，临时作者样板已清理。本站保留主题卡只读详情。G 盘 `w73-freeze.json`、`w73-native-layout-source.json`、`w73-native-breakpoint-source.json` 和 `w73-final-browser.json`，台账 `#site-pattern-directory-responsive-navigation`。接续核样板目录在窄屏的工具栏、视图和筛选组合，复用 W48 桌面及本批目录路线证据。

- TT5-W72 基准 `8fded046`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5305。核读安装版 `usePatternCategories`、`searchItems`、`BlockPatternsTab`、样板 REST 与三个主题 PHP。合批对齐分类、拆词搜索、样板优先和全屏继承，保留本站 390px 全屏入口。两站共 12 组实插、保存、重开、访客读回，桌面真实拖放和历史均过。本站全屏搜索跨分类、清除、回焦通过。参考浏览器只复放目录响应，其他请求实际走安装站。G 盘 `w72-freeze.json`、`w72-native-source-branches.json`、`w72-native-search-source.json`、`w72-pattern-probe-paired.json` 和 `w72-final-browser.json`，台账 `#page-pattern-inserter-search-and-categories`。接续核对站点编辑器的样板目录窄屏分类、卡片和详情返回，并与正文插入器区分。

- TT5-W71 基准 `14621b84`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5304。核读安装版样式注册、预览示例与回退、样式类替换、重置及窄屏条件。两站两宽盘点文章及原装页脚的 28 个区块状态。按 W71-A～C 合批为六种区块接入样式卡、重置与桌面预览，补英文 Checkmark。单栏预览当前内容，术语预览实际分类。原版和本站各四组保存重开与匿名读回，本站另验预览只读、历史、旧样式类和组卡回归。G 盘 `w71-freeze.json`、`w71-native-style-source.json`、`w71-style-discovery.json`、`w71-final-browser.json`，台账 `#theme-style-variation-families`。下一批继续核对 45／47 号台账中缺少配对验收的作者交互。

- TT5-W70 基准 `9068a57c`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5303。核读真实 Group 布局变体、样式菜单、预览与主题区段样式。页脚和大标题页眉的两宽检查器按 W70-A～C 批量对齐变体位置、单选键盘、Styles 菜单、桌面示例和高级设置顺序。两宽验证样式重置历史、组内排序、旧默认类、保存重开与匿名页网格。G 盘 `w70-freeze.json`、`w70-wp-group-source.json`、`w70-style-preview-reference.json`、`w70-wp-native-save.json`、`w70-group-acceptance.json`，台账 `#group-inspector-variations`。

- TT5-W69 基准 `3bfeab6c`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5302。核读已安装 `resolve_pattern_blocks`、`PatternsManageButton` 和七个主题部件引用。六个单根部件的真实区块附加样板标题、来源、分类和描述，Sidebar 保留三根。两宽独立入口和首页聚焦入口验证概览收折、选区、Enter 回画布、检查器和桌面面包屑。两宽测试页脚从列表和工具栏实测取消、拆分、撤销、重做、保存重开、匿名读回，拆分只清来源。原位内容树、导航排序和跨部件联合保存回归。G 盘 `w69-wp-all-parts.json`、`w69-wp-root.json`、`w69-wp-detach.json`、`w69-np-acceptance.json`、`w69-inline-regression.json`、`w69-linked-regression.json`，台账 `#template-part-pattern-roots`。保留原有工作区脏文件，下一批从 45/47 台账的未关闭交互与控件收口。

- TT5-W68 基准 `a07befb0`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5301。核读受控部件内容角色、概览过滤、面包屑与移动和插入权限。首页、普通页面、404 的页眉和页脚在 1440／390px 对齐可见内容层级与读屏计数。两宽验证页脚导航键盘排序和撤销、页眉及页脚聚焦时的结构入口、返回原位、嵌套段落保存重开与匿名读回。模式保留在会话，序列化未新增模板锁。W67 跨部件拖放与冲突回归通过。原版聚焦树保留部件名称根行，本站从布局组开始。G 盘证据 `w68-freeze.json`、`w68-acceptance.json`、`w68-nested-save-5301.json`、`w68-linked-regression.json`，台账 `#template-part-content-only`。

- TT5-W67 基准 `5f79c9d7`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5300。核读实际拖放、受控块与实体历史。原版撤销分两次，单选部件保存会产生匿名重复。本站父模板拖入部件后保留区块 ID，双文档历史同时撤销和重做，复核联动选择，事务校验版本后联合落盘。1440px 页脚联合保存、撤销和重做分别再保存、重开与访客唯一读回。390px 页眉模拟源冲突返回 409，存储未变且草稿保留。G 盘证据 `w67-freeze.json`、`w67-wp-discovery.json`、`w67-netpress-acceptance.json`、`w67-netpress-extended.json`，台账 `#template-part-linked-move`。接续核读仅内容编辑的容器层级、可见性和权限，按原装页眉、页脚及聚焦编辑成组处理。

- TT5-W66 基准 `8a4dbd03`，Docker WordPress 7.1.3／二〇二五 1.5，本站 5299。核读安装版受控部件、记录绑定、列表选区和移动权限，统一树展示父模板与按引用展开的部件。390／1440px 实测跨部件选择、Shift 边界、键盘入画布及页脚分项保存、重开与访客读回。桌面验证父模板拖动与撤销。原版可以把父模板段落拖入页脚，两条记录变脏，单次撤销只恢复页脚。接续 S-03 的跨实体拖入、联合撤销、分项持久化及仅内容模式的布局容器层级。G 盘证据 `w66-freeze.json`、`w66-wp-tree.json`、`w66-netpress-tree-5299.json`、`w66-stock-overview.json`，台账 `#template-part-document-overview`。

- TT5-W65 基准 `c1dca623`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5297、修后 5298。核读模板部件内层、原部件按钮、站点编辑器导航和当前实体保存。两站在 390／1440px 的父模板页眉和页脚核验原位快捷键、聚焦入口、回焦、窄屏覆盖。四组真实分项保存分别写入页脚、页眉和父模板，匿名按次回读及保存重开通过。台账 `#template-part-original-and-inline-save`，G 盘 `w65-freeze.json`、`w65-browser-verification.json`。接续 S-03／S-07 对照概览中的父模板与部件子树、跨实体选区、收折和拖放范围，复用本批保存结果。

- TT5-W64 基准 `8d3fb371`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5296、修后 5297。核读已安装快捷键、概览和工具栏实现。普通页、索引和独立页脚的 390／1440px 六对会话验证 Shift+Alt+O、列表／大纲、区域轮换和遮挡。普通页另在三种工具栏模式核对 Alt+F10、方向键、Escape、标题转向插入器及输入后撤销。G 盘 `w64-freeze.json`、`w64-browser-verification.json`，台账 `#editor-overview-and-toolbar-shortcuts`。接续从真实父模板进入同路由内联部件，集中核对内部焦点、双层面板、编辑返回和保存范围，复用独立部件及 W61 的多实体结果。

- TT5-W63 基准 `7e54b030`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5295、修后 5296。核读设置、概览、工具栏与过渡的已安装源码，合批修区块设置回画布、概览关闭回顶栏、覆盖层焦点和换宽行为。普通页、索引、独立页脚各 390／768／1440px 共九对会话，术语模板在 390px 不重选即可切网格，保存重开及匿名回读通过。G 盘 `w63-focus-wp-discovery.json`、`w63-focus-acceptance.json`、`w63-browser-verification.json`，台账 `#editor-panel-focus-and-viewport`。下一批 S-07 继续核文档概览已打开时的 Shift+Alt+O、关联区域焦点和窄屏其他入口，复用已有关闭按钮与 Escape 验收。

- TT5-W62 基准 `21a44fdc`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5294、修后 5295。核读已安装版术语查询、模板和三个叶块的声明、编辑器与 PHP。合批补归档默认／自定义、术语列表／网格、默认样式控件、计数单选语义和双语空态。两站 1440／390 的普通页、分类和标签归档共 12 组保存、重开与匿名回读。G 盘 `w62-native-terms-source.json`、`w62-freeze.json`、`w62-browser-verification.json`，台账 `#terms-query-archive-and-grid`。390px 关闭设置后焦点落到页面主体，重选区块可恢复，接续把焦点交接与 E-039 余下同类窄屏条件按页面一起核对。

- TT5-W61 基准 `d582b9f5`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5293、修后 5294。对照原版加载器、REST、编辑器和键盘源码，核索引真实保存、重开、匿名回退、分页、无结果及恢复。单改模板或独立部件时顶栏和 Ctrl+S 直接保存，多实体继续按项复核。两宽四组索引、四组部件实际写入重开，四组混合草稿确认前零写入。G 盘 `w61-index-acceptance.json`、`w61-buttons-acceptance.json`、`w61-parts-acceptance.json` 与 `w61-parts-cleanup.json`，台账 `#index-fallback-and-direct-template-save`。系统索引与默认关闭的实验复制保持区分。接续 E-039 对照 45 号台账的剩余逐值条件，优先复用关联数据及已验共享控件，成组核定相同页面的未覆盖值。

- TT5-W60 基准 `4ff9d41c`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5291、修后 5292。核读原版查询标题编辑器、PHP、元数据和索引目录源码，合批对齐特定归档画布、空循环文章类型标签和设置文字。两站 1440/390 验证归档、搜索、文章类型三种标题，四组保存重开及访客读回。索引两宽 74 项，默认进入系统索引，实验复制开关关闭。G 盘 `w60-query-final.json`、`w60-templates-final.json`、`w60-index-acceptance.json`，台账 `#query-title-context-and-index`。继续核索引保存与访客回退，区分系统兜底模板与实验复制实体，再对照 E-039 尚未核销的逐值条件。另将 8 个旧测试文件迁往 G 盘，清单 `c-temp-recovery-w60/move-report.json`。

- TT5-W59 基准 `14874ba0`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5282、修后 5291。E-007、E-019 G22/G24/G27 与 E-039 的文章信息成批核对。修复零评论跳 `#respond`、默认评论块样式控件、旧作者设置/样式与重建提示、阅读模式的切换标签。两端 1440/390 四组实际变换、范围单值、旧作者撤销重做、保存重开和查询目标。28 项组合断言含 8 次匿名链接跳转。Debug／Release 各 784 项通过、64 跳过，翻译生成同步后两配置定向复跑通过。编辑器 1003。G 盘 `w59-freeze.json`、`w59-metadata-acceptance.json`，台账 `#post-metadata-authoring-and-comment-targets`。W58 原版首测 419 来自段落继承字号，首次高度通过 100vh 保持，作者样式应用后稳定固有高度两端 317，见 `w59-preview-timeline-0-1440-768-390.json`。接续 E-039 查询与文章相关块剩余条件时先复用 W38–W42、W46、W53 及本批，核索引副本、查询标题和逐值设置的真实入口，再集中冻结与修复。

- TT5-W58 基准 `13ad6b2d`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5279，统一实机 5281，颜色返修 5282。1.0.22 批量对齐目录预览的标题、隐藏预设、根留白、列与媒体间距、空 Logo 和静态分页。52 张英文卡片三档 156 对宽度一致，153 对高度 ≤1px，可配对正文与标题颜色一致，图像全部解码。本站八项动态验收含桌面／手机插入、历史、保存重开、Logo 和访客分页。G 盘 `w58-freeze.json`、`w58-acceptance-5281-1440-768-390-comparison.json`、`w58-dynamic-acceptance.json`，台账 `#directory-preview-layout-and-placeholders`。剩全高媒体文字卡原版初次 419px，本站 317px，原版预览框重新测高后三档也为 317px。下一批先核原版初次 iframe 的实际测高事件，再复用 45、47 号台账检查尚缺配对的作者交互，继续集中冻结、批修与统一验收。

- TT5-W57 基准 `ae862439`，Docker WordPress 7.1.3／二〇二五 1.5，本站修前 5277、修后 5279。核读原版 PHP 流体字号、`ScaledBlockPreview` 的固定宽／自动测高及样板间距。访客、画布与缩略图按各自有效视口计算作者字号，保存与导出保留原始输入。两站三档宽度验证五种字号，本站真实检查器改 160px 为 148px 后立即重绘、保存重开及手机访客读回。链接主页、促销横幅、渐变封面、图文样板共 12 对预览宽高一致。Debug 783 项加两项复跑、Release 784 项加一项复跑，编辑器 1001 项加一项复跑均通过。G 盘 `w57-native-preview-source.json`、`w57-editor-previews-verified.json` 和 `w57-author-actions.json`，台账 `#directory-preview-fluid-typography`。下一批复用 W56 的 52 项源数据，对剩余 48 张英文卡片集中测量，按源块和预览上下文冻结差异后合批验收。

- TT5-W56 基准 `8fbb3588`，Docker WordPress 7.1.3／二〇二五 1.5，隔离本站 5276／5277／5278。1.0.21 接通目录核心与精选来源，本地优先、语言独立、同名去重和失败隔离。英文 52 项元数据／区块树／渲染通过，中文 56 项同序。真实桌面点选拖入、手机键盘、撤销重做、保存重开和访客通过。站点管理目录及整页／页眉／页脚设计列表隔离通过。Release 785 项通过，Debug 784 项及 Windows 安装文件锁用例独立复跑通过，各 64 项按条件跳过。编辑器 1001 项，末次缩略图改动受影响的 24 项通过。G 盘 `w56-editor-previews.json` 和 `w56-fluid-native.json` 留有 W56-D 未闭项。远程卡片已移除输入留白，同为 800px 样板宽时原版 160px 作者字号缩放至约 113.5px，本站仍固定 160px，且缩略图纵向尺寸随宿主视口变化。接续从 `FluidFontSizes.cs`、`BlockTypography.cs`、`schema/typography.ts` 与原版流体计算入手，集中核对作者字号、预览视口单位与剩余间距。台账 `#wordpress-directory-patterns`。

- TT5-W55 基准 `772a9293`，Docker WordPress 7.1.3／二〇二五 1.5 和隔离本站 5273／5275。按已安装源码接入整页设计：现有模板精确匹配，新建模板按别名前缀，普通插入器隔离。七类 28 个设计位置逐项替换撤销，每类重做，搜索、404、新首页保存重开及 390px 访客读回。新首页 7 项与原版同序，手机核验键盘、取消及减少动效。台账 `#site-editor-template-designs`，G 盘 `w55-np-design-ui.json` 无错误。W55-C 仍开，远程响应经原版控制器去重为核心 43 项与精选 9 项。后续从 `w55-native-editor-source.json`、`w55-native-bridged.json`、`w55-wporg-core.json` 和 `w55-wporg-featured.json` 核对目录加载、预览与插入。Docker 外部请求超时，宿主取得官方数据后在请求内重放，无须更换原版主题。

- TT5-W54 基准 `0c22ffbe`，Docker WordPress 7.1.3／二〇二五 1.5 和隔离本站 5271／5272。28 个模板专用项由已安装源码追踪到 25 个真实入口。1.0.20 恢复默认 404 地标全宽与页脚间距，以及默认列表内正文图片的块间距。最终 150 个访客视图、75 对、3813 个匹配叶元素。72 对外框 ≤0.15px，另三对为 12 篇数据时新闻原版额外的空页链接。14 篇时两端第二页均显示第 14 篇，本站保留查询隔离和实际页码。40 个模板画布全部打开，两端纯文本搜索块真实拖动、撤销重做、保存重开及访客读回通过。台账 `#template-only-stock-patterns`，本地 98 个样板的访客核对完成。下一批从 `w55-native-template-design-source.json`、`w55-native-editor-source.json` 继续核对原版整页设计选择以及远程样板的核心／精选来源。证据均在 G 盘。

- TT5-W53 基准 `559baf5a`，Docker WordPress 7.1.3／二〇二五 1.5 和隔离本站 5269／5270。其余 11 个公开样板用匹配文章、特色图、分类和评论树核对。版本 1.0.19 恢复音频占位播放器、手机内容列限宽、评论网址文案及提交样式。66 个修前及 66 个最终视图，33 对外框最大差 0.14px。四项桌面／手机音频替换保存重开与访客播放、四项嵌套回复实发和四项评论分页通过。`w53-assert.cjs` 统一校验。台账 `#dynamic-post-and-page-stock-patterns`，公开样板逐项访客矩阵 70／70。下一批 `w54-template-only-intake.json` 为 28 个原版模板专用项，按源码实际引用的模板和页面分批核对，之后仍有 WordPress.org 远程来源。临时文件和证据在 G 盘。

- TT5-W52 基准 `87e09307`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，隔离本站 5267／5268。10 个页眉页脚样板在实际模板部件与区域、390／768／1440px 下各 60 个修前和最终访客视图。1.0.18 恢复全宽组背景、社交页脚零间距、横向链接行高。匹配侧栏文章后纵向正文几何一致。30 对区域及主容器误差 ≤0.1px，159 对可匹配元素 ≤1px，双站覆盖 16 组桌面子菜单、24 组覆盖层，含普通及减少动效和回焦。两站桌面页眉插段、撤销重做及手机页脚保存重开、访客回读通过。证据 `w52-visitor-acceptance.json`、`w52-comparison-acceptance.json`、`w52-author-acceptance.json`，台账 `#header-and-footer-stock-regions`。公开样板逐项矩阵 59／70，`w53-source-intake.json` 列 11 个剩余公开样板，下一批以评论、文章形式、相邻文章、查询及模板的真实上下文核对，之后仍有 28 个模板专用项与远程来源。临时文件留在 G 盘。

- TT5-W51 基准 `e0381a94`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，隔离本站 5265／5266。15 个联系、活动、媒体、封面、标志和静态问答样板，390／768／1440px 修前与最终各 90 个 Chrome 访客视图。1.0.17 修地点图原始比例、竖排导航行高、导入空视频的控件默认。最终 45 对正文高度差 ≤0.1px，396 对元素几何差 ≤1px。两站核对社交悬停与减少动效、竖排 Tab 顺序和 RSVP 占位链接。本站两宽视频文件上传、原版两宽 URL 插入，保存、重开、访客播放和开启控件通过，原版文件选择待复验。本站地点图方形与原图比例双向保存通过。证据 `w51-native-media.json`、`w51-visitor-final.json`、`w51-author-location-control.json`、`w51-author-controls-final.json` 和 `w51-author-np-controls.json`，台账 `#contact-events-media-and-static-faq-patterns`。公开样板的这组逐项矩阵已覆盖 49／70，下一批 `w52-region-intake.json` 登记 10 个页眉页脚样板与原版 7 个部件，按真实区域验证。另有 11 个公开样板、28 个模板专用项与远程来源继续核对。临时文件继续在 G 盘。

- TT5-W50 基准 `39baf478`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，隔离本站 5263／5264。商业、作品集、叠放图、评价、定价、服务与叠放书封共 12 个，修前／最终各 72 访客视图，390／768／1440px。1.0.16 修叠放图显式尺寸、带内边距的百分比列、引文出处的软换行和带样式的首段，最终 36 对正文高度差 ≤0.1px，无横向溢出。两站匹配 11 篇文章，作品集六组查询、缺省图和桌面／触摸内页跳转通过，编辑器改第二组偏移到 30 后仅该组显示空结果。两站两宽验证引用出处换行、保存重开及访客，桌面另验证撤销重做。Debug／Release 各 784 通过、64 跳过，零构建警告，编辑器 999。证据 `w50-reference.json`、`w50-visitor-discovery.json`、`w50-visitor-acceptance.json`、`w50-author-acceptance.json`、`w50-query-author.json`，台账 `#business-testimonials-and-matched-portfolio`。接续按 70 个公开样板清单核剩余媒体、图集、英雄区、联系及其他区块族，另核 28 个模板专用项和远程样板。继续先核源码及整组页面再批修，临时文件留在 G 盘。

- TT5-W49 基准 `cfd2dd29`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，隔离本站 5261／5262。对照真实样板 PHP、区块渲染与流体字号源码，11 整页＋6 横幅＋7 行动号召，390／768／1440px 修前与最终各 144 个 Chrome 视图。1.0.15 批修商品和简历标题、注释样式、网格与 Flex 图片间距、宽幅子项、封面内宽及文字颜色、播客空视频行与价格局部字号。67／72 对正文高度误差 ≤1px，144 视图无横向溢出，社交悬停与减少动效通过。本站五个样板插入、保存、重开及访客通过，搜索组拖放及提交通过。原版搜索与 Coming soon 已验，其余三个选择器操作仍待复验。Debug／Release 各 783 通过、64 跳过，最终构建零警告。证据 `w49-native-source.json`、`w49-pages-final.json`、`w49-comparison-final.json`、`w49-author-netpress-editor.json` 及 `w49-author-drag.json`，台账 `#published-page-banner-and-cta-patterns`。接续集中核商业首页重叠图片与评价区、用匹配文章数据复查作品集，然后推进其余区块族及独立的 28 个模板专用项与远程来源。临时文件继续留在 G 盘。

- TT5-W48 基准 `022db66a`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，隔离本站 5259／5260。核安装版站点编辑器的登记、分类、搜索排名、视图状态与缩略图源码。1.0.14 修默认源文件顺序、文章分类合并、未分类、我的样板、多词搜索、即时视图和缩略图。两站桌面四页 70 个条目顺序、七个分类和六组搜索结果逐项相同。本站 70 张卡宽度、四列 251px 方形、封面 288px 标题及图像解码、详情返回、即时同步筛选和设置恢复通过。两端 390px 触摸进入媒体分类，本站卡片通过，原版移动卡片标题未稳定出现。Debug／Release 全量各 782 通过、64 跳过，最终预览调整后两种构建零警告，样板工作区各 5 项定向通过。证据 `w48-acceptance-final.json`、`w48-acceptance-mobile-final.json`、`w48-preview-detail.json` 和 `w48-stock-checklist.json`，台账 `#pattern-directory-order-search-and-previews`。接续按清单优先集中核整页、横幅与行动号召样板的页面布局和编辑操作，同时保持 28 项模板专用和远程来源的独立核对。继续先读实际源码和整批实测，再冻结、批修、统一验收。临时文件留在 G 盘。

- TT5-W47 比对 Docker WordPress 7.1.3／二〇二五 1.5 与本站的 98 个样板，基准 `e2fec903`，原版 8096 经 18097，本站 5257／5258。核安装版登记、REST、编辑器筛选及预览和主题绑定回调。1.0.13 恢复 25 个原分类、42 个声明宽度、8 个模板入口和文章形式名称绑定。本站通用、页面、模板各 70，文章 62。两站 140 个匿名页面均 200，本站 70 个预览和正文结构通过。两站桌面插入格式名称并撤销重做，两站 390px 触摸插入图书页并保存重开。本站导出的绑定由原版解析，Quote 与标准空值正确，旧本站树兼容。Debug／Release 各 782 通过、64 跳过，构建零警告，编辑器 998，格式退出 0。证据 `w47-runtime.json`、`w47-author-netpress.json`、`w47-native-format-insertion.json` 和 `w47-binding-roundtrip.json`。台账 `#stock-pattern-catalog-and-binding`。下批按区块族和具体样板整理目录排序、原版分类交互及逐项视觉与操作，区分 28 个模板专用项、70 个通用项和 WordPress.org 远程项。保持按页集中发现、批量修复和统一验收。

- TT5-W46 集中核对内页整页、评论、相邻文章和灯箱。基准 `f3775058`，Docker WordPress 7.1.3／二〇二五 1.5 8096 经 18097，本站 5254–5256 隔离。实读 3 模板、10 样板、5 部件、14 区块及评论与图片 CSS。匹配站名菜单、三文章、一页面、正文图和两层评论，修前 96 访客与 44 画布。1.0.12 修主框全宽、内页图间距及正文对齐、新闻与纵向侧栏、摄影元信息、页脚根间距、评论字段间距；补分组 nav 与可访问名称，生成 113 份树中 9 份变动，区块 ID 和顺序不变。修后 48 对主框、图片、评论外框和整页误差 ≤1px，168 对控件最大 2.69px，29 对导航地标、54 次相邻跳转、54 次回复取消和 16 组灯箱动效。真实编辑器两宽改名、保存重开和访客读取通过。Debug／Release 各全量 781 通过、64 跳过，唯一生成参考失败更新后各 1 项通过，WXR 导航语义往返定向各 1 项通过，最终构建零警告。编辑器 998。证据 `w46-verification.json`、`w46-nav-author.json`，台账 `#matched-inner-pages-and-post-navigation`。下一批先按原版 98 样板目录和当前证据建立缺项清单，集中补核目录、筛选、画布插入与实际访客输出；早期 64 项欠覆盖数字需按现有证据重新核算。

- TT5-W45 修复特色图冷加载和首次安装默认分类。基准 `17b90249`，核 Docker WordPress 7.1.3／二〇二五 1.5 安装版 9 份源码。匹配 18 篇文章、1 个页面、2 图及 2 分类。真实 Chrome 三宽各 114 个修前和修后视图，扣住图片请求后再滚动解码，保留原懒加载。只有普通新闻首页复现，侧列纵向查询少算高度，原版稳定。修前最大位移 99.55／742／257.89px，增加懒图自动尺寸后均为 0，保留作者换行与独立裁切。修后 816 张图解码通过，本站 25 次自动选择小图，51 对列表整页误差在 1.1px 内，6 对内页图尺寸在 1px 内。默认分类等待站点语言落库后建立，沿用已有 ID 与名称。CLI 和 Web 各两种语言的首次安装、发表归类、访问归档、改名和重启都通过。两站新闻首页桌面拖放及手机移动，本站两组保存重开和访客读取共 18 项断言。Release 782 项通过，Debug 全量 781 通过，单项插件包同步复跑通过，两者各 64 跳过，编辑器 998。G 盘证据 `w45-verification-acceptance.json`、`w45-install-smoke.json`、`w45-editor-acceptance.json`，台账 `#featured-image-loading-and-default-category`。下一批集中核文章、普通页面的所有内页变体，优先看默认文章图起点 19px、主容器外框、页脚前根间距与正文后评论及相邻链接。W45 仅比较内页特色图宽高及解码稳定性，准备同正文、评论和邻接数据后再作整页与编辑验收。

- TT5-W44 集中修复新闻、新闻网格、新闻侧栏与纵向列表。基准 `c29f891e`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096 经 18097，隔离本站 5246／5247 已关闭。核 29 份安装版源码、匹配 18 篇文章和 1 个页面，主查询与独立查询均按请求限定。修前 108 个访客、48 个解码后、8 个独立分页及 32 个画布视图。生成器只改变 5 个新闻根标记。1.0.11 对齐新闻及纵向的全宽、留白、特色图、卡片及页脚。修后 54 对整页误差均在 1px 内，87 对查询、360 对条目、324 对图、128 个操作结果。两端每种首页桌面拖放与手机移动，本站 16 组保存重开及访客共 196 项断言，两组跨父块按保存和重开位置定向通过，测试覆盖均回收。新闻底部翻页的目标条目相同，本站保持其它查询的当前页及真实有效页数。Debug／Release 各 780 通过、64 跳过，编辑器 998。G 盘证据 `w44-verification-acceptance.json`，台账 `#matched-news-and-vertical-lists`。下批先集中核普通新闻和其它图卡的冷加载几何、图片尺寸元数据与前端实际解码。W44 受控 550ms 延迟及 `w44-parity-ordinary-final.json` 保留前后坐标，未生效的 flex 规则已撤回。英文新站默认术语仍中文，CLI 与接口实测，`SiteInstaller.cs:429` 先启动 Shell，`:510` 才写语言，`DefaultTermSeeder` 调 `TermStore.SiteLocaleAsync` 缺站点行用 zh-CN。核对首次安装、启动和保留已修改分类名，再合批验收。继续按实际 WordPress、源码、完整发现、集中修复和统一门禁推进。

- TT5-W43 集中验收默认、纯文本和摄影首页、分类、搜索及分页。基准 `65873bd2`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096 经 18097，本站修前 5244、修后 5245 均为独立新站。先核 26 份安装版源码和修前 144 个视图。14 篇文章、1 个搜索页面、2 个分类、2 张相同图片，三宽。修复纯文本及摄影 30px 窄屏页眉偏移、主容器全宽和内侧留白、摄影图片及空态、页脚间距。两宽画布列表 19.2px，作者值优先。画布分页 2px，访客自然空格，图片链接的可访问名称随目标文章，图片替代文本照旧。修后 72 对整页和导航均在 1px 内，含默认搜索「更多文章」同数据补采 18 视图。核 360 对主条目、36 对附加条目、240 对特色图链接，96 个操作结果含分页、搜索、手机菜单及实际内页。Debug／Release 各首轮 779 通过、64 跳过，补草稿标题夹具后定向各 1 通过。编辑器首轮 997 通过，输入法断言定向通过。主题 1.0.10，G 盘证据 `w43-verification-acceptance.json`，台账 `#matched-blog-lists-and-pagination`。下一批核新闻、新闻网格、新闻侧栏及纵向整页和样板画布。`w43-parity-vertical-control.json` 两宽导航与搜索正文一致，纵向首页和分类的主容器仍短约 365px 到 440px。新闻首采 `w43-parity-news-vertical-control.json` 只取其中 news，头条来源和整页差异仍需原版独立查询匹配文章后核定。先核相关源码并给两类查询统一数据，再冻结、集中修复、统一验收。原版夹具已回收。

- TT5-W42 已集中对齐页眉页脚地标、默认桌面菜单和特色图正文首图回退。基准 `15a81b7e`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096 经 18097，本站修前 5242、修后 5243。核对原版部件区域和样板、导航 CSS/JS、特色图属性和 PHP 渲染。冻结前 92 个导航、26 个同站点标识视图、20 个首图视图及原版设置。修复后 170 个导航视图中，85 对页眉页脚横坐标及宽高差均在 1px 内，73 对导航同阈值。26 个操作视图通过，默认桌面箭头为 11px，移动菜单正常及减少动效分别为 100ms 和 0ms。15 个样板共恢复 21 个地标。首图回退默认关闭，已存与迁入可开启，显式特色图优先。28 个首图视图与真实编辑器未保存草稿通过，含「媒体与文字」按保存顺序取图的 8 个视图。原版的锁定文章会露出正文首图，本站在正确解锁后显示。原版夹具清零，隔离宿主关闭。Debug／Release 各 780 项通过、64 项跳过，组合块末次定向复验各 1 项通过，编辑器 998 项通过。G 盘证据 `w42-final-verification.json`，台账 `#navigation-landmarks-and-first-body-image`。下批先集中核对纯文本、摄影的首页、归档和搜索在 600px／390px 的 30px 菜单横向偏移，及相同文章清单下的正文、空态、分页和整页尺寸。保留现有导航、作者操作及动效证据。继续先读原版和本站相关源码、集中采集并冻结，再批量修复与统一验收。

- TT5-W41 合批对齐独立文章和页面、特色图与模板目录。基准 `ffe46f19`，Docker 原版 8096 经 18097，隔离本站 5240、5241。已核安装版 3 模板、10 样板、5 部件和 14 块源码。七种文章、四种页面的两端 44 组编辑器基线、本站 22 组复验、两端 58 组匿名页面，22 对特色图宽高差不超过 1px。五组实际保存与重开、75 项断言，含三组可信滑杆拖动、颜色和 123° 渐变、填充、链接、普通页面目录及匿名读回。恢复内页地标和新闻页眉外宽，修复网格与特色图翻译注入。模板目录区分生效页面和页面后备模板。28 组相邻文章跳转与评论回复取消、16 组灯箱及减少动效、8 组新闻页眉通过。G 盘证据 `w41-final-verification.json`，台账 `#inner-templates-and-featured-image`。下一批先核原版无特色图时的正文首图条件，再按总表复查尚缺配对内容的导航、整页和动效状态。两站导航页面数量与站点名各自独立，全文高度留同内容核对。继续先核源码和实机，再冻结、批量修复和统一验收。

- TT5-W40 已批量对齐新闻网格、新闻侧栏及纵向版式。基准 `d4800485`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096 经 18097，本站修前 5238、修后 5239。先核对 14 个安装版样板和模板加载、区块注册、编辑及渲染源码，再在两宽集中浏览。修前两端 68 组编辑器与 62 组匿名浏览器。修后 34 组编辑器、195 项断言、14 组实际保存重开，31 组匿名浏览器及普通新闻首页补采。两端 599／600／601px 分别一／一／三列，纵向六路由正文位置与滚动对齐。移动控件双端触屏实测可重排，长按移动本次未触发。修复固定列断点、命名查询入口及五份新闻页眉地标。编辑器 997，Debug／Release 各 780 通过、64 跳过，原版夹具清零，两隔离宿主已关闭。G 盘证据 `w40-final-verification.json`，台账 `#news-and-vertical-template-variants`。继续集中核对独立文章与页面模板，优先正文、特色图、评论内链及关联动效，复用已有匿名回归和本批单篇、页面检查器记录。补核英文界面固定网格的「栏目」标签与新闻页眉外层宽度。仍先对照整批安装版源码及实测，再统一修复验收。

- TT5-W39 已集中验收纯文本、图片、新闻三种首页和归档。基准 `bf35348d`，原版 Docker 8096 经 18097，本站修前 5236、修后 5237。原版在已安装样板临时草稿中实际编辑，版式选择器在审计站没有候选。已核九个 PHP 样板、区块注册与编辑/渲染源码，修前两端共 24 组整页。本站补五个模板的查询样板身份、摘要的固定重置和样式、独立查询的设置重置及阅读更多默认样式。修复设计模式下插入事务丢失模式状态。修后两宽 12 组、198 项断言，六组桌面拖放及保存重开、匿名页。编辑器全量 996、返修定向 31，Debug/Release 各 780 项通过、64 跳过。G 盘证据 `w39-final-verification.json`，台账 `#blog-variant-query-and-excerpt`。两隔离宿主关闭，原版临时测试文章及本站临时覆盖已回收。接续先集中核新闻网格、新闻侧栏、纵向变体和同范围触摸重排，补原版变体匿名渲染证据，再按台账推进整页、内页与动效。继续先集中对照源码和实机，再合批修复和验收。

- TT5-W38 已合批验收 E-039 的默认首页及归档查询样板。基准 `9180b4e4`，Docker WordPress 7.1.3／二〇二五 1.5 在 8096 经 18097，本站修前 5234、修后 5235。先核已安装模板、样板展开、块定义与检查器及渲染源码；两端 1440px 和 390px 共 240 项浏览器断言。本站可直接选四类样板内容，临时进入和退出设计，重置继承查询、布局及分页，保存重开和匿名首页/分类页通过。根因是查询子块的直接父级限制和动态叶节点的位置识别，已按原版改为查询祖先约束并保留显式编辑锁。编辑器全量 996 项，Debug 全量 780 项通过，Release 生成参考同步后定向通过。证据 `w38-final-verification.json`，台账 `#template-query-pattern-and-pagination`。两套隔离宿主关闭，临时覆盖已还原，原版未保存。接续先按实际模板整页核对纯文本、图片、新闻博客布局及其中的摘要/更多链接，再核其余条件和拖放。继续先对照源码和原版实机、集中记录、合批修复并统一验收。临时文件在 G 盘。

- TT5-W37 已集中核对 E-039 的普通样式侧栏。基准 `607fb331`，原版 WordPress 7.1.3／二〇二五 1.5 在 Docker 8096 经 18097，本站修前 5232、修后 5233。对照六块注册、检查器、PHP 样式和主题设置。两端 1440px 文章、390px 页面实按 Group、Image、Cover、Column、Button、List Item。本站对齐内外边距滑杆、Cover 比例和默认标题色、叠加渐变及独立透明度重置、Button 文字方向、元素顺序和菜单重置焦点。286 项断言含四组保存重开、14 项成对比较、3 块公开 WXR 由实际 WordPress 解析。证据 `w37-final-verification.json`，台账 `#ordinary-dimension-and-cover-overlay-tools`。接续按整页核 E-039 余下逐值及条件，优先查询循环的文章相关块与模板编辑器侧栏，复用本批共享滑杆和重置证据。验证文件位于 G 盘。

- TT5-W36 批量验收 E-041 的提供者专用身份、Spotify 和显式 Dailymotion、真实视频比例。基准 `c2d67933`，原版 Docker 8096 经 18097，本站修前 5230、修后 5231。原版运行时列出四个插入变体，无同块变换。本站核 1440px 文章、390px 手机插入聚焦、尺寸切换、保存重开与两宽访客播放器文档。竖版 Vimeo 422×750 同源数据及 Spotify 单曲、专辑和视频节目经过真实解析。六块公开 WXR 由实际 WordPress 解析。128 项证据 `w36-final-verification.json`，台账 `#embed-provider-variations-and-native-sizing`。无 Player ID 的 Dailymotion 继续回退，直接粘贴沿用静态尺寸。接续 E-039 余下逐值组合，按页面集中对照源码、控件条件、重置与两宽保存。验证文件位于 G 盘。

- TT5-W35 已对齐 E-041 现有远端视频的媒体设置、固定和流体尺寸、公开 WXR。基准 `50efd284`，WordPress 8096 经 18097，本站修前 5228、修后 5229。已安装源码 `w35-native-embed-source.json`，容器出网超时后由 Windows 侧获取完全一致参数的真实响应，再经过原版 REST 控制器和访客短代码缓存，浏览器实际加载播放器文档。106 项覆盖 1440px 文章、390px 页面及两宽访客。本站切换、换源保留偏好、错误恢复、撤销重做、保存重开，及实际 WordPress 回读公开 WXR 均通过。证据 `w35-final-verification.json`，台账 `#remote-embed-responsive-settings`。E-041 接续并核 Dailymotion、Spotify 等覆盖、新增视频的真实比例，以及原版提供者专用标题、图标和说明。保留原有可信 URL 与 HTML 边界。E-039 余下逐值组合仍开放。G 盘留验证记录和隔离数据。

- TT5-W34 已批量对齐 E-039 的相邻文章侧栏变体及折叠选项，补齐 E-012 表格画布和访客表尾。基准 `e83e3d7a`，原版 Docker 8096 经 18097，本站修前 5226、修后 5227。核对已安装 WordPress 7.1.3／二〇二五 1.5 的变体、选项菜单、表格样式与表注源码。两端用 1440px 文章和 390px 页面复验定宽、自适应、条纹、作者样式、换向、键盘和访客目标。488 项断言含本站两宽保存重开，原版桌面重开引用同安装版前一轮记录。证据 `w34-native-contract.json`、`w34-freeze.json`、`w34-final-verification.json`，台账 `#adjacent-variation-compact-table-canvas`。接续 E-039 其余逐值组合及 E-041 有效远端提供者，先核真实安装源码、现有测试与现存页面证据，再按相关页面集中修复和验收。

- TT5-W33 已验 E-037 的四项段落排版与 E-039 的相邻文章链接、代表条件和行内代码。基准 `8af6823f`，原版 Docker 8096 经 18097，本站修前 5224、修后 5225。原版安装源码覆盖 34 块与检查器，本站注册 API 通过原冻结 30 块 219 项。两端 1440px 文章、390px 页面实按缩进、分栏、方向、适应文本、保存重开和重置。本站对齐排版选项顺序、相邻链接三组颜色默认、方向及独立重置。段落、预格式和诗歌的画布行内代码恢复主题字体大小与透明背景。证据 `w33-native-source.json`、`w33-freeze.json`、`w33-final-verification.json`，台账 `#shared-typography-canvas-and-navigation-color`。接续先核相邻文章链接侧栏变体、全折叠检查器的紧凑加号和表格画布字级。分别复用现有变体工具栏和 E-012 定宽逻辑，表格夹具两端明确设相同定宽，文章日期使用各端原生格式。E-039 其余逐值及 E-041 有效远端提供者仍开放。

- TT5-W32 已核销 E-020 密码保护访客页。基准 `876e0291`，原版 Docker 8096 经 18097，本站修前 5222、修后 5223。对照安装版表单、postpass、正文块和 REST 权限源码。两端 1440、390、320px 验证空值 0 次 POST、错密提示、回车解锁、刷新、同密页面、评论表单和新访客隔离。本站补错误状态类、保护 HTML 和 REST 禁用缓存、显式错密 403 与保护单条的条件响应。写入继续接受版本标签。G 盘证据 `w32-native-source.json`、`w32-freeze.json`、`w32-final-verification.json`，台账 `#visitor-password-form-and-cache`。原版夹具与本站两套隔离数据均已回收。接续 B5 的 E-037／E-039，先关联四项排版、30 块 219 项声明与既有 TT5-B08、W20、W30 的实测。集中补相邻文章链接默认折叠颜色、预格式行内代码灰底及尚缺的逐值重置和条件证据。E-041 远端响应式继续按有效提供者条件核对。

- TT5-W31 已合批核销 E-027／E-038 的插件故障选择与同步样板原件权限。基准 `a469a6b0`，原版 Docker 8096 经 18097，本站修前 5220、修后 5221。核对真实原版崩溃边界、样板控件和 REST 授权。原版窄屏警告点击、邻接保存和重开恢复通过。本站两宽三回调错误局限在对应块，可点击选中，邻接撤销重做、保存重开及 404／500／中断恢复通过。本站投稿者原件访问和写入返回 403，文章内分离保存仍允许。作者在带 `noopener` 的独立窗口保存原件后，原编辑页与另一窗口的实例同步刷新，文章草稿、实例覆盖和两篇访客文章版本保留。证据 `w31-native-source.json`、`w31-freeze.json`、`w31-final-verification.json`，台账 `#plugin-recovery-and-synced-original-permissions`。接续 B4 核对 E-020 `#password-empty-validation-gap`，先复用原版035／本站025及 W12/W28 的密码隔离证据，再按真实两宽合并核空值、错密码、键盘正确提交、刷新、新访客、页面和请求边界。E-037／E-039 共享样式与 E-041 远端响应式仍保留原核对入口。

- TT5-W30 已合批核销 E-024 与 E-045 的预格式、诗歌和代码链路。基准 `7c6c6230`，原版 Docker 8096 经 18097，本站修前 5218、修后 5219。核对安装版定义、编辑、合并、转换、保存和样式。实测三块保留换行和格式，修复代码 Shift+Enter、连续回车退出、同类合并、CRLF 粘贴、窄屏溢出及代码示例被误当简码执行。本站桌面管理员、窄屏投稿者和迁入文章作者完成编辑、撤销与保存重开。公开 WXR 再由原版解析，并在原版临时文章访客页实测字面值。证据 `w30-native-source.json`、`w30-freeze.json`、`w30-text-browser-acceptance.json`、`w30-text-browser-presentation-final.json`，台账 `#whitespace-block-editing-and-roundtrip`。接续 B4 优先核对 E-027 `#plugin-callback-warning-gap` 与 E-038 `#pattern-edit-permission-entry-gap`，复用真实 404／500／abort、三处插件回调异常及已有样板权限证据，成组核对相邻块、保存重开、恢复、窄屏和用户权限。E-037／E-039 共享富文本样式接续核对预格式行内代码灰底，E-041 远端提供者响应式仍按有效来源条件保留。

- TT5-W29 已合批核销 E-023 未知块迁移、画布和插件恢复。基准 `26bbf9ac`，原版 Docker 8096 经 18097，本站修前 5216、修后 5217。核对实际原版缺失组件、解析与 WXR 导出以及本站迁移、渲染、预览、画布。原生 WXR 实际导入、重导、390px 匿名页和公开导出再由原版解析通过。本站 1440px 管理员、390px 投稿者和迁入文章作者完成邻接编辑、保存重开、转换、撤销重做和再次保存重开。迁入首存正常补发块 ID，其余原数据完整，转换沿用该 ID。实际活动插件停用、恢复、模块改标题保存也通过。证据 `w29-native-source.json`、`w29-freeze.json`、`w29-unknown-browser-verified.json`、`w29-final-verification-verified.json`、`w29-native-parse-verified.json`、`w29-plugin-restore.json`，台账 `#unknown-block-fallback-and-recovery`。接续优先核销 E-024 `#native-pre-verse-import-loss`，复用 NP031 和 WordPress 实际证据，查验当前预格式、诗歌与代码的源码和 WXR 往返。已有实现先实测核销，差异集中入账。E-041 远端提供者响应式条件仍待有效来源实测。

- TT5-W28 已合批对齐 E-041 访客嵌入卡片。基准 `77e200d1`，原版 Docker 8096 经 18097，本站修前 5214、修后 5215。原版已安装模板、卡片样式和脚本与两端 1440px／390px 实测。本站 500px／330px、两类特色图、继续阅读、评论 `#comments` 与 `#respond`、分享键盘和两种实际复制、直接访问、异来源片段 340px 收缩与点击回站均通过。继续隐藏密码文章的特色图及评论，减少动效停用弹窗过渡。证据 `w28-native-card-source.json`、`w28-card-browser.json`、`w28-card-browser-width-probe.json`、`w28-card-browser-verified.json`，台账 `#visitor-embed-card-and-sharing`。接续核销 E-023 `#unknown-child-fallback-gap`，用原生 039 和本站 NP030 已有邻接编辑证据关联现有未知父块子内容与迁移实现，补低权、窄屏、保存重开与实际访客的缺项。E-041 远端提供者响应式仍待有效来源实测。

- TT5-W27 合批修复 E-041 的投稿者解析、已迁入目标的嵌入及对应图注链接、公开导出的原版块校验。基准 `bc7df4d6`，原版 Docker 8096 经 18097，本站修前 5212、修后 5213。原版安装源码和当前两端实际证据齐全，本站三角色完成图注加粗、撤销重做、换源和保存重开，两宽匿名标题导航通过。实际原生 WXR 导入两条、重导跳过两条，窄屏匿名卡片加载目标摘要，本站导出交给真实原版编辑器解析通过。证据 `w27-native-embed-source.json`、`w27-freeze.json`、`w27-embed-browser*-guest.json`、`w27-embed-browser-acceptance.json`、`w27-embed-wxr-results*.json`、`w27-native-parse-export*.json`，台账 `#local-embed-authoring-and-wxr`。接续 E-041 访客卡片内页，复用两端访客记录中的标题导航、330px 与密码隔离证据，以及已从 Docker 提取的 `w28-native-card-source.json`。补齐宽度、阅读与评论入口、分享弹窗、复制与键盘，集中冻结后统一修复验收。远端提供者响应式仍按其网络条件留证。

- TT5-W26 已合批修复搜索失焦复位和自定义 HTML 弹窗 Escape 丢弃草稿与回焦，基准 `30610e70`，原版 Docker 8096 经 18097，本站修前 5210、修后 5211。核对已安装三块定义、编辑器、搜索交互脚本和 PHP、简码渲染、主题搜索模板及本站实现。本站 1440px 管理员、390px 投稿者和页面编辑者完成三块编辑与实际保存重开，两宽匿名提交搜索并命中文章。预览沙箱、原样简码及角色授权边界见 47 号台账 `#search-shortcode-and-html-interactions`。G 盘证据 `w26-native-source.json`、`w26-native-windows.json`、`w26-native-html-modal.json`、`w26-freeze.json`、`w26-discovery-*.json`、`w26-acceptance.json`。接续核销 45 号台账 E-041 `#embed-caption-own-preview-gap` 的同站内容嵌入与说明，先将原生 053 和本站 043 的修前证据关联当前 `LocalEmbedResolver`、画布图注和 WXR 路径，再冻结访问权限、来源切换、错误恢复、窄屏及迁移往返的待补范围。

- TT5-W25 已对齐访客标签方向键只移焦、确认才激活，以及编辑器保留最后一个标签。原版 Docker 8096 经 18097，本站修前 5208、修后 5209，源码覆盖九块、原版编辑器与两份访客脚本。两端 390px 投稿及页面编辑验证成对移位和保存重开。本站 1440px 作者在列表视图鼠标拖动手风琴条目，标签末项删除禁用并重开；原版当轮桌面工具栏采集只作部分证据。访客两端 1440px／390px 同名详情、自动关闭、按键、减少动效和溢出有实测。本站重排保留默认标签身份，原版保留数字索引。证据 `w25-native-finite-source.json`、`w25-freeze.json`、`w25-finite-discovery-{wp,np}-{guest,reorder}.json`、`w25-finite-acceptance.json` 与 `w25-finite-acceptance-desktop.json`，台账 `#finite-container-keyboard-and-order`。接续从原生搜索、简码与 HTML 的既有交互证据核销，按 45 号台账集中补角色、窄屏和真实保存链。

- TT5-W24 已补音频附件详情的特色图设置、更换及移除。原版 8096 经 18097，本站修前 5205、修后 5207、隔离接收方 5206。核对实际经典附件页、编辑与上传源码、原生 WXR 导出，本站 1440px 取消/回焦及替换、390px 移除/回焦、资料保存重开通过。原版音频优先导入 3 个、重导跳过 3 个，本站图片优先导入 5 个、重导跳过 5 个，手改艺术家专辑、自选封面映射及本站明确移除均保留。390px 匿名页用迁入附件和封面播放，音频字节哈希与原件相同。证据 `w24-native-audio-source.json`、`w24-authoring-discovery-wp-selected.json`、`w24-authoring-discovery-wp-remove.json`、`w24-artwork-acceptance.json`，台账 `#audio-attachment-artwork-transfer`。原版未安装导入插件，接收方是本站。下一批回到 E-005／E-019 的详情、手风琴、标签页专用交互，先核销既有 B3 实现及台账浏览器证据，再按组补原生源码、低权和窄屏保存链。

- TT5-W23 的文件复制、PDF 拖动及投稿者音频 URL 已合批修复，基准 `bde32295`，Docker 原版 8096 经 18097，NetPress 修前 5203、修后 5204。源码定位包含 `block-library.js`、`block-editor.js`、四块定义和 PHP 渲染器。两端桌面作者、窄屏投稿者和页面编辑者各一组，本站修后按同一角色矩阵实测完整剪贴板地址、600→620px、公开音频 URL 保存重开。投稿者直接地址绕过要求上传权限的嵌入解析。两端 390px 匿名页实际换第二首，取得 WAV 并计时到 0:01。保留原版网址轨道字符串 ID 边界和本站已有媒体复用能力差异。证据 `w23-native-media-source.json`、`w23-media-discovery.json`、`w23-file-valid-actions.json`、`w23-np-clipboard.json`、`w23-contributor-audio.json`、`w23-media-acceptance.json`、`w23-playlist-visitor.json`，台账 `#audio-file-playlist-authoring`。夹具已回收，证据留 G 盘。接续从 45 号台账 E-005／E-019 音频附件资料、封面和迁移往返，与 W23 浏览器结果分开核销。

- TT5-W22 的裁切行高和双重留白已合批修复，基准 `ae796fd9`，原版 Docker 8096 经 18097，NetPress 修前 5201、修后 5202，主题资源 1.0.8。E-045 八类已有两端桌面作者和 390px 投稿者实测。修后裁切拖宽保持 250px，长正文、链接、焦点、视频、堆叠、保存重开已验。默认全幅正文补偿 body 留白，普通和宽幅按视口限宽，布局输出区分横向与纵向内边距，设备值沿用生成规则。390px 普通 330px、全幅 390px、左右 22px 后 346px，768px 和 1440px 普通 645px。9 个布局样本、18 个两端路由样本、两组编辑器真实拖宽通过。投稿者复用已有附件单列授权差异。证据 `w22-author-blocks-freeze.json`、`w22-layout-acceptance.json`、`w22-route-gutters-acceptance.json`、`w22-author-blocks-discovery-np-acceptance.json`，台账 `#author-blocks-and-media-layout`。Release 零警告，两配置各 779 项通过、64 项条件跳过，格式、CLI 和宿主冒烟通过。产物留 G 盘，夹具、覆盖与上传视频已回收。接续从 45 号台账 E-005／E-019 的媒体、文件、播放列表和其他专用入口逐项关联现有验收，再集中补缺失的角色、条件状态或跨实体动作。

- TT5-W21 的 E-004 两项差异已合批修复并验收，基准 `ba517fae`。原版 Docker 8096 经 18097，修前 5199、修后 5200。对照实际 `edit-post.js`、`template.php`、`ajax-actions.php` 及编辑和授权源码，声明字段与任意字段共用底部元框，键盘、指针、短视口及保存偏好均接通。字段名候选取自当前记录和公开无密码的已发布内容。两端八组作者和投稿者在 1440px／390px 完成增删改、草稿隔离、403 拒绝、E-006 链接建议和保存重开。四项 NetPress 候选定位超时由同构建实际选择动作复验通过。证据 `w21-native-source.json`、`w21-authoring-freeze.json`、`w21-editor-authoring-acceptance-both.json` 与 `w21-editor-authoring-acceptance-np-choices.json`，台账 `#custom-field-authoring-and-keyboard`。Release 零警告，两配置各 779 项通过、64 项条件跳过，编辑器 991 项、NP/UI 250 项，格式、CLI 和宿主冒烟通过。测试账号已删除，隔离夹具已回收，产物留 G 盘。接续从 45 号台账 E-005／E-019 和 E-045 的专用入口与条件控件挑选成组页面，先将实际操作关联到对应安装源码和已有修后证据，再冻结需补范围。

- TT5-W20-F1～F4 已合批修复并验收，基准 `fc6105f6`，原版 Docker 8096 经 18097，本站修前 5197、修后 5198。核对原版安装的 `states.php`、`layout.php`、`class-wp-theme-json.php`、`block-editor.js`、`editor.js`，复用 21 组检查器、九组控件动作及原版实际保存的 WXR 标记。本站的设备样式与按钮状态分别写原生嵌套值，真实控件覆盖滑杆、色板、边框、尺寸、背景媒体、链接色和布局。原记录保存重开、撤销重做、清除、访客四态及剥离私有元数据后的 WXR 往返通过。实际网格拖动后子块设备跨度保留，普通流、受限流与堆叠在三设备读回。七组断点规则共 28 个访客宽度组合，核对自定宽度和禁用菜单。证据 `w20f-freeze.json`、`w20f-netpress-acceptance.json`、`w20f-authoring-acceptance.json`、`w20f-media-elements-acceptance.json`、`w20f-layout-acceptance.json` 与 `w20f-typography-regression.json`，台账 `#responsive-block-style-followup`。Release 零警告，两配置各 778 项通过、64 项条件跳过，编辑器 990 项、NP/UI 250 项，格式及命令行和宿主冒烟通过。设置、夹具与上传媒体已清理，临时产物留 G 盘。接续从 45 号台账尚未逐条关联的专用控件、角色和窄屏条件中选择成组页面，对照原版安装源码与实际交互后再统一处理。

- TT5-W20-A～E 与首轮 F 排版在 `fc6105f6` 验收。修前 `e2846ba2`，NetPress 5195／5196，24 组设备与 8 组手册为修前，修后 12 组设备、4 组手册和两项扩展流程。默认设备宽度、400ms／减少动效、流体字号及间距、双栏和禁用堆叠、嵌套预设、主题样式回退与页眉拖动通过。手册实按变体按钮，桌面 300ms／70ms 侧栏转场，画布保持原实例。手机 34px、基础 20px、平板独立行高，撤销、清除、保存、七个访客断点及公开 WXR 往返通过。证据 `w20-style-device-freeze.json`、`w20-device-acceptance.json`、`w20-device-layout-acceptance.json`、`w20-style-book-acceptance.json` 与 `w20-responsive-netpress.json`，台账 `#style-book-and-device-canvas`。

- TT5-W19 评论组 A～E 已统一验收，修前 `e7afc9fa`，Docker WordPress 8096 经 18097，NetPress 修前 5193、修后 5194，1440px／390px。对照原版已安装的模板、评论树、查询参数、标题及分页源码，合批对齐回复行唯一性、只读排版、真实零评论及表单、编辑排序、英文分页设置和页码示例。两宽实测模板和文章保存重开，匿名首末页、平铺、回复取消及第二页待审。原版共享指纹一致，临时模板覆盖和夹具已清理。NetPress 保留真实的第二层回复，原版该样例的预览只带一层。证据 `w19-comments-freeze.json`、`w19-comment-native-source.json`、`w19-comments-native-lines.txt`、`w19-comments-acceptance.json`、`w19-comments-sort-acceptance.json`、`w19-comment-pending-acceptance.json`、`w19-pagination-acceptance.json` 与 `w19-template-save-acceptance.json`，台账 `#single-post-comment-workspace`。Release 零警告，两配置各 778 项通过、64 项条件跳过，编辑器 985 项通过。继续从 45、47 台账核对样式手册内嵌内容动效及设备流体字号，先复用已验证的外壳动效与键盘路径。临时产物放 G 盘。

- TT5-W18 脚注与画布字号 A～C 已统一验收。原版 Docker 8096 经 18097，NetPress 修前 5191、修后 5192。读取实际安装的脚注格式、块渲染、占位断点及 REST 持久化相关代码。在 1440px 和 390px 分别从真实文章／页面格式菜单新增、保存、重开、删末条、撤销重做、再次发布及匿名跳转。空卡由 24px 对齐原版 120px／88px，英中操作、鼠标和触屏通过。移动正文和脚注 18.2744px，关闭主题样式仍回退 22px，相关四类画布的两宽修订回归通过。证据 <code>w18-footnotes-freeze.json</code>、<code>w18-footnotes-native-source.json</code>、<code>w18-footnotes-acceptance.json</code>、<code>w18-canvas-font-acceptance.json</code> 及 <code>w18-related-canvas-regression.json</code>，台账 <code>#footnote-authoring</code>。Release 零警告，两配置各 778 项通过、64 项条件跳过，编辑器 985 项通过。G 盘保留证据。接续先核对含真实评论的单篇模板、评论子块与分页条件画布，另保留样式手册内嵌内容动效和桌面模拟设备流体单位的核对入口。

- TT5-W17 修订历史与恢复已实施并统一验收。Docker WordPress 8096 经 18097，NetPress 修前 5189、修后隔离 5190，1440px／390px。核对实际安装的 `edit-site.js`、`editor.js`、`core-data.js`、修订 REST 与 CSS。两宽七类实测，模板部件独立及原位历史、过期拒绝、取消和保留模板草稿、回焦、深链与匿名回读通过。自建部件复用已有正式修订，声明区域从启用后的首次保存起积累旧快照。英中目录与中文冲突提示、经典比较新标签、1144px／374px 画布、默认 400ms 桌面画布和 120ms 提示及减少动效通过。样式历史两宽 25 项，验证方向键、键盘预览和应用草稿。参考站共享指纹一致，夹具清理。证据 `w17-revision-freeze.json`、`w17-revision-native-source.json`、`w17-revision-acceptance.json`、`w17-part-history-acceptance.json`、`w17-declared-part-locale.json`、`w17-motion-*.json`，台账 `#site-editor-revision-workspaces`。Release 零警告，两配置各 778 项通过、64 项条件跳过，NP/UI 249 项通过，编辑器首轮 984 项通过，数学块异步断言在关联 56 项复跑中通过。继续按整页对照原版安装源码及真实交互，从 45、47 号台账核销剩余条件画布和页面覆盖。临时产物放 G 盘。

- TT5-W16 同步样板实例覆盖已实施并统一验收。原版 Docker 8096 经 18097，施工前隔离站 5187，修后 5188。核对真实 `patterns.js`、`block-library.js`、`block-bindings.php`、`block.php`、`pattern-overrides.php` 后，以 WordPress 当前的块名与属性结构存储覆盖。两宽四种动效组合共 14 组实测通过，覆盖原件启停与回焦、八类区块的画布操作、历史和保存、双值重置、分离与两个匿名页的传播隔离。真实后台 WXR 导入后编辑器和访客页均显示实例值。嵌套引用缓存和 WXR 媒体映射、跨站导出再导入有集成覆盖。证据 `w16-pattern-freeze.json`、`w16-pattern-native-source.json`、`w16-pattern-acceptance.json`、`w16-pattern-import-final.json`，台账 `#synced-pattern-instance-overrides`。Release 零警告，双配置全量加定向复跑各覆盖 777 项通过、64 项按条件跳过，编辑器 985、NP/UI 248 项通过。两宽实测用管理员账号，低权限边界依托授权源码及已有角色测试。临时产物放 G 盘。接续其他主题内页仍先合并真实页面、交互与对应源码的证据，再冻结、批修和统一验收。

- TT5-W15 A～E 已实施并统一验收，原版 8096、修前 5183/5185、修后隔离 5186。核对 Docker 原版 `edit-site.js`、`core-data.js` 和滑入 CSS 后，五区通过现有增强导航，编辑器与样式草稿跨分区保留，统一复核复用各实体版本写入。原版与修后各 20 次入口，桌面三个区为 140ms 滑入，减少动效时停止。两宽验证可见焦点、前进后退、筛选返回、深链、实际块拖拽、重开页面后的撤销重做、六分项仅保存页面、匿名回读、样式独立保存、版本冲突覆盖重试和单次离开保护。空导航生成一个默认菜单，单菜单和多菜单的指针与键盘返回已复验，隔离站菜单及样式恢复。证据 `w15-validation-reference-routes.json`、`w15-validation-routes-final.json`、`w15-workspace-acceptance.json`、`w15-style-selective-acceptance.json`、`w15-nav-topologies-final.json`，台账 `#site-editor-cross-section-discovery`。双配置 775 过、64 按条件跳过，编辑器 984 过、NP/UI 248 过，格式、CLI、宿主均过。所有本轮临时产物放 G 盘。后续内页依旧先合并浏览与对应源码证据、冻结整页差异，再批修与统一验收。

- TT5-W14 A～E 已统一验收。修前 `96ea05d9`，原版 8096/18097，修后隔离 5181 摘要与评论、5182 全文。1440px/390px 共 80 组会话、2,248 条列表订阅请求，另有同会话撤权恢复、真实表单、JSON 与落库检查。4,950 项浏览器断言通过。登录态私密条目在计数前按作者和类型权限过滤，日期与搜索 RSS/Atom 保留查询，评论按实际文章、密码与父评论校验。源码复核 `WP_Query`、`WP::parse_request`、评论提交与 REST。原版忽略朴素标签 ID 及显式页面搜索类型。验收用正确标签 URL，本站沿用页面类型筛选，锁定正文与摘要在通过密码前不参与匹配。原版主题、选项与样式指纹一致，合成数据已清理。仅持评论审核权限时的私密评论 REST 行为另列实站核对。证据 `site-private-visibility-acceptance-*.json`、`w14-feed-collision-recheck.json`、`w14-final-browser-verify.log`、`w14-final-source-index.json`，台账 `#authenticated-private-visibility`。

- W14 双配置构建零警告，Release 775 过、64 门控跳过。Debug 全量运行中个别插件与主题包测试偶发失败，两类串行各 5 项复跑通过。格式、CLI 和两套宿主冒烟通过。W14 临时产物均在 G 盘。另将 23 个旧 NetPress 测试日志和隔离数据库从 C 盘用户临时目录移到 G 盘，释放 151.8 MiB，清理后 C 盘可用约 205.0 GiB。清单见 `artifacts/twentytwentyfive/wp-parity/c-temp-recovery-20261109/move-report.json`。

- W15 施工前冻结基线为 `3d73aa8e`，原版与修前来源、40 次入口和跨区草稿复现见 `w15-shell-freeze.json` 及 `w15-shell-{discovery,coverage}-verify.log`。两站手机从 404 模板返回均重置滚动。九次直接调用增强导航的可行性证据见 `w15-enhanced-navigation-spike.json`。

- TT5-W13 A～C 已统一验收。原版 Docker WordPress 8096/18097，修前隔离 5175，修后 5176/5177。1440px、390px 的 32 组角色会话覆盖普通地址、显式编辑预览、REST 与公开出口，671 项浏览器断言通过。普通固定链接按 private Read 与 draft/pending/scheduled Edit 对齐原版，保留显式预览的编辑授权及独立自动保存。两种地址实测缓存、正文分页和状态变化。密码锁页四种讨论状态、静态标题、按钮行高和焦点通过。原版样式与设置哈希一致，夹具已清理。Debug、Release 各 774 项通过、64 项条件跳过，零构建警告，格式、CLI 与宿主通过。证据在 `artifacts/twentytwentyfive/wp-parity/site-unpublished-links-{discovery-final,lock-discovery,freeze,acceptance-*}.json` 和 `w13-wp-source-index.json`，台账 `#unpublished-permalinks`。

- 接续 W14 的登录态私密文章。A 已有首页、搜索与 RSS 的原版和本站差异，下一轮集中采集归档、分页总数、Atom、本人范围、角色变化与缓存。B 已核对原版 `wp_handle_comment_submission` 与本站 `CommentStore.SaveAsync`，后续两站实测私密文章留言提交、审核和返回链接。可复用 W13 角色与隔离宿主。整个页面组集中发现、冻结、批量修复并统一验收，临时文件放 G 盘。

- TT5-W12 访客受保护内容与发布状态已完成 A～C，D 的匿名访问和显式预览回归通过。真 WordPress 8096（18097 转接），修前隔离 5171/5172，修后 5173/5174，1440px/390px。合批修复密码表单语言、错密、窄屏宽度、锁页 SEO 摘要泄出及 RSS/Atom 全文 500 和摘要泄出。292 项浏览器断言通过，真实原版与隔离站夹具均清理。Debug 和 Release 各 774 项通过、64 项条件跳过，含翻译模板重提取后的 CLI 复验。证据 `artifacts/twentytwentyfive/wp-parity/site-visitor-visibility-{freeze,discovery*,acceptance*}.json`、原版安装源码 `w12-wp-*.php/html`、台账 `#visitor-content-visibility`。原版样式及修订哈希未变。下一批从原版 `WP_Query` 和 `map_meta_cap`、本站 `FrontController` 和 `ContentAuthorizer` 核对未发布内容的普通链接，对照匿名、作者、其他编辑角色及缓存。锁页空评论标题及按钮高度差异亦留有截图。临时文件继续用 G 盘。

- TT5-W11 样式手册 A～D 已统一验收。Docker 8096（18097 转接）、修前 5169、修后 5170，1440px/390px × 默认/减少动效。原版手机通过 `canvas=edit` 进入画布。修后总览五个真实区块、排版样张、三列与一列色板、14 排版和 98 区块样例通过。方向键、Enter、焦点、调色板和块变体深链接、历史、无效路径、实际保存与拒绝后的地址和草稿均通过。默认平滑回顶、减少动效即时、目录恢复滚动及原 iframe 复用通过。证据 `artifacts/twentytwentyfive/wp-parity/site-style-book-{freeze,discovery,discovery-extra,discovery-mobile,acceptance,transaction,media-recheck,motion-regression}.json`，台账 `#site-editor-style-book`。Debug 与 Release 各 774 过、64 条件跳过，NP/UI 247 过，格式、类型检查、正式资产、CLI 和宿主通过。原版样式及修订哈希均未改。下一批以 45、47 台账已有证据核对其余外层导航和访客条件状态，先查源码并按整页收口。临时文件继续用 G 盘。

- TT5-W10 已统一验收。在 Docker 8096 的实际 WordPress 7.1.3、Twenty Twenty-Five 1.5 结合安装源码及 1440px、390px 浏览器核对样式工作区。A～C 成批对齐七个分面、附加 CSS、排版内页、字号、调色板、区块详情转场和历史回焦。对照源码 `w10-wp-components.js:45715-45798,46016-46166`。5169 四组浏览器通过时序、焦点、快速切换、地址和草稿，转场中间帧核对动画边界，两宽另验从样式手册打开真实段落控件。Debug 与 Release 各 774 过、64 条件跳过，NP/UI 247 过，格式、类型检查、正式资产、CLI 和宿主通过。入口见 47 台账 `#site-editor-style-motion`，证据 `artifacts/twentytwentyfive/wp-parity/site-style-motion-*.json`。后续核对样式手册内嵌预览、其他外层导航和访客条件状态，先复用原有通过证据，再集中核对、冻结、批修和统一验收。临时输出在 G 盘，已经清理本批可重建的隔离副本。

- TT5-W09 页面目录 A～E 统一浏览器验收完成。真实 WordPress 8096 经 18097、修前 NetPress 5167、修后隔离 5168。证据 `artifacts/twentytwentyfive/wp-parity/site-page-edit-workspace-{freeze,acceptance-final}.json` 与 47 台账 `#site-editor-page-workspace`。两宽通过实际多选四字段、取消、部分冲突与仅重试失败页、密码和日期、父页搜索、阅读模板守卫、目录筛选排序、调序与块画布返回。桌面属性实拖，390px 菜单不裁切。原版及本站临时阅读设置已恢复，参考页与临时账号已清理，隔离站夹具已回收。下一步从 45、47 台账和原版源码复核整站剩余内页与动效，继续整页冻结、批修和统一验收。临时文件继续在 G 盘。

- TT5-W08 在真实 Docker WordPress 7.1.3 与 Twenty Twenty-Five 1.5 完成两宽排版、字号预设、渐变和手机原版配色保存核对。NetPress 5167 通过 1440px、390px 整批验收，覆盖五个排版内页和 H1、字号改名删除及流式预设、三处轨道、真实触屏拖放、一次撤销重做、访客隔离和发布。原版两宽通过选色加点、键盘每步 10 个百分点和删点。原版触屏拖动未观察到 CSS 变化，本站支持。原版样式与修订已恢复，精确转场时长仍待核对。证据见 47 台账 `#site-editor-typography-detail` 及 `artifacts/twentytwentyfive/wp-parity/site-typography-detail-{freeze,native-persist,native-gradient-actions,acceptance-final,gates}.json`。双配置各 773 过、64 门控跳过，NP/UI 247 过。下一批从原版设计页面目录与本站 `/admin/site-editor/pages` 集中对照快速编辑、行操作、详情与实际块画布往返。复用 W01/W02 证据，已知元数据原版分项编辑、本站集中抽屉，核对每项现行差异后统一冻结。后续构建和浏览器临时目录继续指向 G 盘，旧验收宿主结束后释放对应输出。

- 2026-11-08 应用户要求完成块编辑器 E-052～E-061 集中修复。真实宿主 Chromium 十组场景通过，验证 1440/390px 的 Spacer、五个视口的文档概览、Classic 入口和回焦、三类空态按钮、五档字号与六档下拉、图库动态字段、三个重复排版、特色图比例和尺寸往返、六类移动空态及中英文递归提示。证据在 `artifacts/editor-visual-repair-20261108/index.html`、`browser.json` 与 45 号台账 `#editor-visual-repair-20261108`。G 盘 Release 零警告、Debug 和 Release 各 775 项通过和 58 项门控跳过，前端 983 项通过。额外启用的绑定 E2E 在导航添加器等待超时。未配对条件画布、角色与全部动效组合继续保留在原台账。用户要求后续构建使用 G 盘，空间不足优先清理 `artifacts` 中可重建的构建产物。

- 2026-11-08 按用户纠正补做块编辑器视觉整表。隔离 `a6d2a50a` 加工作区前端与 WordPress 7.1.3，在 1440/390px 取 450 张选中检查器、1600 张主采集图。同名 108 类型两宽检查器均有双端截图，配对画布 90/89，另附入口截图、尺寸测量、五个视口的顶栏鼠标命中和实际插入。E-052 至 E-061 冻结为下一批，重点为间隔高度 16px 输入/12px 滑杆、390px 英文概览裁切、74 块字号下拉、特色图尺寸文本框、图库内部字段及窄屏占位。E-051 表格和分栏当前真实插入已有选择界面。45 号台账 `#editor-visual-matrix-20261108` 及 `artifacts/editor-visual-matrix-20261108/index.html`。本轮为发现，后续修复验收按台账分组。未成对条件画布、各值和动效待续。

- TT5-P01A～B 统一验收。Docker 原版 8095，NetPress 修前 5131、修后 5132。样板目录有实际区块预览，每页 20 项，即时搜索、翻页、来源和同步筛选、详情及权限通过。Hero 搜索卡片从 1200px 恢复为原版 155px。原版和修后在两段之间可信拖放，本站锁定、取消、撤销、重做、同步引用、非同步独立 ID、保存重开及访客渲染通过。390px 无溢出并复验键盘插入。证据 pattern-workspace-discovery.json、pattern-workspace-flows.json、pattern-workspace-acceptance.json 与 47 台账 pattern-workspace。Release 零警告，Debug/Release 各 772 过、58 门控跳过，编辑器 974 项、四项真实 E2E、格式、CLI 通过。下一批集中查全屏样板浏览与单样板 JSON、复制和重命名等管理差异，确认原生操作及既有 WXR 能力后再冻结。

- TT5-T01A～C 统一验收。Docker 原版 8095，修前 NetPress 5130，修后 5131。原版 10 个模板画布（8 个主题、2 个夹具），NetPress 模板目录 19 个条目（含核心回退），11 个 TT5 模板走真实前台样例。即时搜索、详情返回、源码校验保存和复位、访客隔离及权限通过。原版平板 781px、手机 479px 和 0.4 秒切换已对齐，320px、390px 和减少动效通过。由模板进入现有区域画布复验真实拖放、撤销、重做、取消、锁定和保存重开。原版所测拖放落点未改变顺序，上移及单模板保存重开通过。Debug/Release 各 771 过、58 门控跳过，Release 零警告，格式、CLI 与宿主两项通过。证据 template-workspace-discovery.json、template-workspace-acceptance.json、template-workspace-native-devices.json、template-workspace-region-drag.json 和 47 台账 template-workspace。整页模板拖放、网格表格切换和跨实体保存仍开放，下一批集中对照样板工作区和正文插入流程。

- TT5-S08A～C 统一验收。Docker WordPress 8095，NetPress 5129。样式目录和样式手册从 10 项扩至 34 项，原版 98 项。手册显示主题 8 色，键盘从样例进入设置。按钮悬停、焦点、焦点可见和按下在访客页实际触发，变体和默认值独立保存、复位及重开。区段配色与作者颜色优先、图片圆形及八个变体计算样式复验。背景、阴影、历史、并发保存、390px 和减少动效回归。证据 style-catalog-acceptance.json、style-catalog-variants-sweep.json、style-catalog-suite-regression.json 和 47 台账 style-catalog-expansion。整站审计继续开放，下一批一次核对模板目录、详情、拖拽画布和跨实体保存边界。

- TT5-B01A～C 已完成。Docker 原版 8095，NetPress 5124。相同文章与独立页面对照四块，390px 画布恢复 330px，标题 35.33px，两个引文的空态、正文和出处一致。搜索空态、自动聚焦、真实拖拽、撤销与重开通过，访客变体按钮和 300ms 展开通过。正文导航默认收起子项，桌面可编辑撤销，移动可开关与 Esc 回焦；主题区域菜单与 E-051 回归通过。证据 `inline-navigation-acceptance.json`、`inline-page-parity.json` 和 `inline-navigation-region-acceptance.json`，主题 1.0.3。Release 零警告，两配置曾各 769 过、58 门控跳过，Debug 并行复跑有一次开发插件卸载偶发异常，单独复测通过。编辑器 973 及真实宿主 7 通过。下一批优先对照样式工作区尚开放的全局区块目录、各区块样式状态和样式手册，同时核对原版较广能力与既有 NetPress 主题编辑边界。

- E-051 表格与分栏已完成集中对照和统一验收。Docker 原版 8095，NetPress 5120，1440px 与 390px。表格先设尺寸，分栏有六种原版布局，空栏能打开快速插入器。实际验证键盘、拖入、取消、撤销重做、两种未配置块保存重开、现有表格结构与手机触屏堆叠。NetPress 增设 10,000 格上限，手机画布与原版分别为 290px 和 330px。证据 `artifacts/twentytwentyfive/wp-parity/structure-insertion-baseline.json`、`structure-acceptance.json` 和截图。下一批先在等价夹具下一次查清搜索、引文、拉引文和导航的编辑画布与相关内页，区分主题与编辑器差异，再冻结修复范围。整站审计继续开放，参见 45 和 47 台账。

- TT5-S07A～E 样式工作区批次已统一验收。Docker 8095、NetPress 5115。样式手册十种样例、色板和字体，键盘点击直达面板，更新保留滚动位置。区块样式搜索、段落变色、按钮自定义两层及内阴影、媒体选图与位置尺寸重复、渐变、撤销重做与复核保存通过。历史最多 25 份，已复验跨刷新、预览取消、应用到草稿、保存、访客隔离和并发过期拒绝。阴影删除撤销和已保存的区块编辑器调色板通过。390px 无溢出，支持键盘和减少动效。证据 style-suite-ui-acceptance.json、style-suite-ui-recheck.json、style-suite-ui-e2e.log 与 47 台账 style-editor-suite。Debug/Release 各 769 过、58 门控跳过，Release 零警告，格式、CLI、NP/UI 246 项及真实宿主 E2E 通过。样式手册同时显示核心和主题色板，区块目录覆盖十类已有全局样式能力，按状态和变体专用控件仍有原版差异。
- 下一步做整站目标完成审计。从当前 HEAD、Docker 原版 8095、47 台账和浏览器索引复核每类前台、编辑入口、交互与动效。旧用户确认的 Liquid、区域与现有区块编辑边界在 47 文档开头。块编辑器 45 号台账有并行未提交工作，按实际证据区分与默认主题相关的差距，仍开放的差距需整页冻结再修。避免仅凭 TT5-S07 已验收判断整站目标完成。并发编辑器和翻译改动未纳入本批。

- TT5-03 与 TT5-Q01～Q03 搜索和 404 批次完成。Docker 8095、修前 5111、修后隔离 5112，主题 1.0.2。先比较七种布局和三宽度的 42 对页面、11 对查询及两端 404 搜索到翻页流程，再批修正文、相关性、新闻页头、404 插图和照片/新闻/纵向结果卡。第二页从 2 条增至同原版的 8 条，标题命中优先。两端发布时间、图库与 768px 菜单折行仍有夹具差异。SQLite 与 Docker PostgreSQL 共用场景验证，前台密码保护内容排除，后台与 API 查询契约保留。修后 244 条浏览器断言、24 对受影响布局和 6 个延迟插图场景通过；新闻菜单 100ms、减少动效 0ms、Esc 回焦。Release 零警告，Debug 和 Release 各 768 过、58 门控跳过，格式与 CLI 通过。证据 `search-acceptance.json`、`search-final.json`、`search-layout-recheck.json`，台账 47 的 `#search-parity-batch`。下一批 TT5-S07，复用原版布局与样式巡检，集中冻结样式手册、区块全局样式、背景、阴影与历史的已有能力和实际缺口，再批修和统一验收。先区分已确认的 NetPress 产品边界，不用空入口代替编辑能力。并发编辑器改动仍排除。

- TT5-02、TT5-05、TT5-06 日期及 TT5-A01 文章与纵向批次完成。Docker 8095、修前 5109、最终隔离 5111。27 对实站场景，六类纵向路由三宽列宽、标题宽、导航及滚动与原版匹配，100ms 移动菜单淡入与减少动效通过。左对齐标题、左对齐和错位页眉的全宽与正文间距通过。根与子评论同页换位、保留草稿、取消回焦、无脚本回退、待审单提示与访客隔离通过。四类页面英文缺省日期匹配，中文缺省与自定义格式验证通过。主题 1.0.1，八份生成树与两份主题样式产物一致。证据 `article-final.json`、`article-gates.json`、`article-test-rechecks.json`。双配置首轮各 760 过、58 跳过，快照与表单八项修正断言后双配置全通过，真实 CommentFlow E2E 通过。顺带修正上批主题设计标签的本地化静态检查。TT5-03 搜索正文与分页、TT5-S07 样式手册和完整样式编辑仍开放，纵向 404 标题纵向位置仍差 27–33px，纳入 404 内容区。并发编辑器改动从隔离门禁和提交排除。

- 2026-11-08 块编辑器继续按全入口集中巡检、冻结、批修、统一验收。WordPress 7.1.3 桌面与 7.1.4 中文参考站，NetPress 28 类对照采样覆盖媒体、正文和容器，并访问文章、页面、样板、主题区域。E-047 说明占位、E-048 嵌入交互、E-049 图标宽度、E-050 媒体空态及文件入口已完成冻结场景验收，见 45 号台账 `#editor-parity-20261108` 和 `artifacts/editor-parity-20261108/acceptance*.json`。验收采用隔离数据和随机端口，英文桌面、中文 390px、真实文件上传、图标与嵌入保存重开通过。同期 5f38d78f 的翻译已合并，当前分支 Release 构建零警告，826 项测试中 767 通过、58 门控跳过、1 项失败，失败为主题设计选项中文字符串判定。没有提交本批。E-051 表格及分栏初始选择已确认开放，搜索、引文、拉引文、导航的等价状态及旧台账逐控件缺口待续。失败嵌入地址的持久化差异单列保留。

- TT5-S01～S06 主题设置批次。先对照 Docker 8095 与修前 NetPress 5106，覆盖原版风格、排版、颜色、背景、阴影、布局、区块、样式手册、模板、更多、复核和手机，以及 NetPress 四标签两宽、重置、离页与访客状态。冻结清单见 47 文档 `#theme-settings-discovery`。修后 5109 有 24 个风格卡片、16 个布局图示、共享的草稿和真实站点预览。统一 Chromium 复验覆盖中英文、设备宽度 852/766/388px、减少动效、页眉页脚和侧栏、变体与令牌同步、跨标签、撤销重做、复核取消、保存、访客和原有区块样式。草稿并发隔离和权限证据 `theme-settings-core-smoke.json`，界面证据 `theme-design-acceptance.json`。TT5-S07 样式手册、区块全局样式入口、背景、阴影和历史继续开放。前台 TT5-02 评论、TT5-03 正文搜索、TT5-05 纵向版式和 TT5-06 日期未核销。下批继续按整页巡检、冻结、批修、统一复验推进。

- 主题设置门禁为 Debug/Release 各 768 过、58 跳过，NP/UI 246 过，最终 Release 零警告、格式、CLI、本地化、原主题切换和新设计 E2E 通过。浏览器截图引出的英文分组文案与色板同步调整已复验。新的 E2E 改用浏览器计算样式后通过。证据 `theme-design-gates.json`、`theme-design-final-gates.json`、`theme-design-final-e2e-recheck.log`。另有同一工作区的编辑器改动，提交及隔离门禁只包含本批文件和本批本地化增量。

- TT5-R10 页脚站点标志批次通过集中浏览器验收。Docker 8095 对照修前 5105，隔离修后 5106 使用 `region-logo-data`。默认页脚、双栏页脚和页眉各两宽无溢出，默认页脚的占位 60×60px，375/1440px 画布高度与原版同为 547.6/505.5px。中英文键盘打开与回焦、选取现有图、宽度编辑、替换菜单回焦、真实上传、保存重开、访客页和测试状态恢复均通过。沿用共享选择器与站点标志草稿。前端类型、样式、构建和 973 项测试通过。证据 `region-logo-before.json`、`region-logo-native.json`、`region-logo-replace-focus.json`、`region-logo-acceptance.json` 和审计索引。下一批进入主题设置，先集中对照原版站点编辑器的布局、风格与全局样式，再冻结和统一验收。TT5-02 评论、TT5-03 搜索、TT5-05 纵向前台、TT5-06 日期仍开放。

- TT5-R10 门禁通过。Release 零警告，Debug 与 Release 各 768 过、57 门控跳过，格式、CLI、本地化与 Chromium 区域真实宿主 E2E 通过。编辑器首次全量数学块异步断言失败，单独与 Logo 测试复跑 8 项通过，限制并行度后的全量 973 项通过。前端及宿主门禁证据见 `region-logo-gates.json`、`region-logo-editor-tests-final.log`。主题设置下批可复用 `editor-scan.cjs` 的原版 `/wp-admin/site-editor.php?path=%2Fstyles` 与 NetPress `/admin/themes/current/settings` 路由。

- TT5-R09 区域几何批次完成。Docker 8095 与修前 5104 七区域×三视口采集 21 对，修后隔离 5105 全部通过定位断言。默认页眉 375px 左右 30px，1440px 未选中高度 70.8px；大标题三宽字体与盒高匹配原版，两宽访客页通过，移植生成器同步八份树。桌面宽幅区域未选中隐藏追加与子链接，预览点击选导航后出现追加，子菜单键盘开关通过。29 区域交互/侧栏与可信拖放保存回归通过。前端 971 过，Release 零警告，双配置各 768 过/57 门控跳过，格式、CLI、I18n、生成器及 BlockHooksRegionFlow E2E 通过。`region-geometry-before.json`、`region-geometry-after.json`、`region-geometry-browser-results.json`、`region-geometry-gates.json`。后续 TT5-R10 空站点标志占位与本地化已入账；主题设置实时预览以及前台 TT5-02/03/05/06 日期继续开放。用户工作区原有脏文件排除。

- 区域响应与设计预览批次 TT5-R07、R08 已统一复验。原版 Docker 8095，修前 5103，修后 5104（C 盘隔离构建，G 盘 `region-responsive-data`）。七区域两宽侧栏 14 项、三个页眉四断点 12 项、设备与拖动、关闭折叠、键盘和鼠标编辑保存访客页 3 项，共 29 项、0 失败、0 页面脚本异常。样板预览原用 region 内容类型返回 404，现保留样板筛选并发真实区域模板上下文，页眉四卡均有动态标题导航，63–111px。证据 `region-interaction-followup.json`、`region-preview-context-before.json`、`region-responsive-acceptance.json`。前端最终 968 过，Release 构建 0 警告，双配置初轮各 767 过/57 跳过/POT 引用行号 1 败，最终 I18n 各 2 过，格式、CLI、真实 EditorBinding E2E 通过。待查 TT5-R09 区域内容内边距、大标题折行及桌面未选中菜单展开状态；主题设置实时预览和 TT5-02/03/05/06 日期仍开放。见 47 文档 `#region-editor-responsive-batch`。

- 最新用户要求：每页先集中发现全部问题，冻结后批量修复，最后统一验收。区域编辑页 7×2 原版/NetPress 页面和 10 组交互已记录，冻结 TT5-R01～R06 后完成整批实施，见 47 文档 `#region-editor-audit`。原版 Docker 8095，修前 NetPress 5102，修后 5103。浏览器通过 14 个画布场景、页眉与页脚换版撤销和保存到访客页、真实段落上下拖动和独立撤销、重做、取消、锁、ID、重开、宽度把手及中英文检查器。证据 `region-batch-acceptance.json`、`canvas-drag-after.json`。编辑器类型、CSS 和 966 项测试已通过。全局样式/布局实时预览及其余前台 TT5 问题仍开放，目标保持活跃。

- 原版前台基线 220 组及 13 项双端交互见 47 文档和 `artifacts/twentytwentyfive/wp-parity/index.html`。上一轮主题区域改为真实区块预览画廊，当前主题卡片主入口指向画廊，收起纯文本操作。5102 验证 7 个预览、字体、375px、预览点击、列表拖动、保存重开、访客渲染和恢复缺省。已复验 TT5-01/04 和 TT5-06 流体字号。下一批范围包含主题设置的布局与风格实时预览，前台 TT5-02/03/05/06 日期也待处理。证据 `editor-scan.json`、`editor-workflow.json`、`front-recheck.json`。5098 保留基线，5103 是区域验收版本。用户站数据保留。

- 区域批次门禁：Release 零警告，Debug/Release 各 825 项（768 成功、0 失败、57 门控跳过），格式和 CLI 冒烟退出 0。真实 Chromium 区域保存恢复和定时发文各 1 项通过。首次嵌套产物测试根路径错误，随后 G 盘 Debug 空间不足，清理本轮生成的重复测试产物被自动审批拦截，删除未执行；在 C 盘隔离源副本完成最终门禁。证据 `region-final-results.json`、`region-final-*.log`、`region-e2e.log`。验收截图补发现 TT5-R07 手机区域画布导航未折叠并挤压标题，TT5-R08 区域设计卡片缺动态内容。12 组断点数据与卡片状态已入账，见 47 文档 `#region-editor-followup`。先集中补查整个响应和样板预览流程，再一起修复、统一验收。

- 旧运行时告警与主题保存按钮修正（本条随代码提交）：ShellHost 新增弱引用退役观测，完成下线后经过15秒宽限期及两轮完整GC仍存活才算待检查；原始计数仍用于诊断，正常等待不再建议重启，站点健康同步判定和中英文文案。生产没有新增强制GC/自动重启。主题设置三个标签移除局部save-state绑定，未修改/保存后按钮常显可提交，保留验证、CSRF与离页提示。Release零警告、完整格式检查通过，双配置各825项（768过、0败、57门控跳过），新增生命周期场景含持续引用与解除引用回收，真实ThemeFlow及1280/390两宽实测通过。Debug默认输出被用户5080宿主PID41784锁定，未停用户进程；最终采用 -p:ArtifactsPivots=debug-runtime-notice 保持测试路径层级隔离。一次嵌套ArtifactsPath试验导致路径定位失败已终止，不能算产品回归失败。证据 artifacts/runtime-notice-save。5097隔离预览已加载新版本；5080仍需重新启动以加载代码更新（与正常垃圾回收无关）。用户原有dirty与untracked排除，不push。

- Twenty Twenty-Five 默认主题移植已在 `codex/twentytwentyfive-default` 完成并准备随本条提交。按用户约束复用 Liquid、区域与原生区块，不新增 FSE/模板画布；Aurora 仅留 tests/Fixtures。113 份设计树、23 风格、完整字体图片、转换器、许可、子主题与演示脚本已交付。核心补齐稳定素材地址、页面资源延后输出、正文钩子去重、模板区块携带自动保存预览模型。Debug/Release 全量各824项：761过、0败、63门控跳过；Release构建0警告，格式全查两处换行修复后定点复验通过。浏览器53场景分轮修复闭合（全轮40/53、受影响13/17、继而6/7、最后1/1），92个视觉状态无溢出/丢图，24组样式覆盖、真包安装/父子主题/旧正文保留通过。最终ZIP为 artifacts/twentytwentyfive/twentytwentyfive-netpress.zip，SHA256 d9dfb4a9db94ace85e41fadff34f997a402e522ef4bdb8789ae80f853e384261；完整证据和限制见47文档与主题README。5097保留隔离 preview-data 演示站，原站未改；无运行中的测试。用户原有 docs/plan/33-collaboration.html、AGENTS.md、CLAUDE.md、tmp和图标__pycache__不纳入提交，不push。主题批次无剩余实施项；既有全仓审计等历史任务未据此宣称完成。

- A-001～A-003按用户“前3项先修复”已闭环：数据库唯一活动占位/周期身份及双库保留历史迁移，发布按既有时间+ID游标推进，预览登记与摘除协调并接管进行中构建回收；胜者完成后冲突恢复也有双库先红后绿证据。新增8项通过；Debug/Release各823项（766过、0败、57门控跳过），两配置全构建0警告、格式行尾修复复查过、实际ThemeFlow宿主1过。见full-source-audit-20261107.json repairBatch。剩余审计未冒充完成。
- 媒体库 M001～M005 已完成探查、冻结、修复与统一验收，详见 media-library-parity-20261107.json。按 WordPress round 容器列数、12列上限及640px阈值，1801px内图143.5→129（原站128.984）；官方视图图标、18.2px标题行高、缩略图边线、鼠标/键盘焦点与勾选悬停、Shift正反连选及取消当前后的加入顺序锚点均已修复。原站详情/批量/上传区即时切换，未添加臆造滑动动画；已有250ms拖入淡入保留，缩略图100ms样式对齐。NPUI246项、全客户端类型检查、lint/build、格式、真实MediaFlow宿主1项及四宽1801/1082/390/320通过。Debug/Release全量首轮各765过、57门控跳过、1项POT引用行号失败，同步26处引用后两配置I18n各2项复验通过，不重复已通过流程。前三项后台修复在 b91727a7。
- 媒体修复预览保留在 http://localhost:5096/admin/media，独立副本 artifacts/media-library-review-20261107/site-data、Development、Jobs:Worker=false；自有PID46688（以host.pid和进程CommandLine实时核对为准）。源自src/NetPress.Host/data只读备份；原5080未启动，用户原数据与WordPress未改。Chrome验证后已恢复视口和减少动效设置；截图 selected-after.jpg/grid-after-1082.jpg，CUA已完成。无运行中的测试或子代理，预览宿主有意保留。全仓逐行审计仍未完成，后续按原台账继续，不把本媒体批次称为全仓完成。

- 最新分级要求：用户要求筛掉无关紧要和过度防御的改造。已核销A-001～A-007并下调原先过高的优先级：A001任务去重/A002否决循环/A003预览回收为P2普通缺陷批次，A004迁移构造失败清理为P3小修；A005性能仅超门槛2.7%～5.1%，先查SQL收益，不改API；A006缓存观察内存/键基数再决定，不立即引入Redis/全局合并；A007缺少必须送达业务需求，暂不建设Outbox。`artifacts/full-source-audit/triage-probe/Program.cs`及日志保留A001/A003/A004实际生产类隔离复现，A002实际处理器配受控存储复现。默认单宿主只有一个串行JobsWorker，重载不会再起一个；并发风险来自多节点、CLI与宿主并行或同进程并发调用。已更新full-source-audit台账，本轮未改产品代码，全仓审计仍未完成。
- **最新用户纠正：要求全仓逐行审计，并审查架构、性能及更好的架构选择。上一轮抽查不算完成，不得再次缩小范围。** 已创建 `full-source-audit-20261107.json`；基线`1d65c853`清点3064文件、727975行文本、59项目/231引用边。逐文件哈希与行范围在`artifacts/full-source-audit/inventory.json`及root/jobs/cache/frontend.json，目前仅28个文件有完整阅读记录，调用链/复现核实另计，整体仍在发现阶段，未改产品。初步A-001～A-007涵盖周期任务查后插入竞态、否决发布饥饿、预览Shell回收竞态、迁移服务解析失败释放遗漏、查询性能、缓存容量/并发建值和提交后事件可靠性。SQLite十万条正式基准两轮capacity>=500 p95=105.1/102.7ms，均超过100ms，日志包含首轮SQL计划与第二轮无EXPLAIN复测；不得外推PostgreSQL/生产性能。下一步按全文件台账继续审读并确定性复现，集中完成发现后再冻结修复；不能把本条阶段进展称为全仓审计交付。
- 2026-11-07 源码审查批次 R-001～R-004 已修复验收：查询键文本加长度前缀防过滤器碰撞；文档保存先准备数据并在完成/失败后解除跟踪，修复跨作用域漏写与失败半成品；自动保存补慢请求期间的新编辑调度，旧表单预览尊重保存结果。见 `source-review-20261107.json`，证据 `artifacts/source-review-20261107/`。先复现后修复，未改SDK契约。双配置全量构建0警告；测试各757过、57门控跳过、1条POT坐标失败，同步后两配置I18n定向各2项过；前端965项、类型检查、ESLint、pnpm build、C#格式检查与独立宿主修订/自动保存/预览1项通过。Debug产物用`debug-review`隔离，原宿主未停。同期导出页修改已由其他工作提交为`de873a5e`，本批仅同步它的POT坐标。冻结4项无余项；本轮是风险抽查，后续源码审查可继续身份/API等未全面覆盖区域，不能视为全仓逐行审计。提交仅含本批文件，用户dirty协作文档及untracked文件保留，不push。无主动压缩工具，已保存接续记录。
- 回查块编辑器 E-001 至 E-045，原五批 30 组加先前 15 组均有对应处理记录，12 份发现证据哈希一致。已补 Chrome 真实宿主 E-024 原 WXR 导入、E-030 视频替换撤销及匿名播放、E-043 正文分隔和 E-044 双布局媒体导入。未发现漏掉整组修复。剩余按同一批合并 E-005/E-019/E-045 专用块操作、E-039 样式入口及 E-004/E-006 窄屏键盘和权限证据，重点跑未覆盖子场景。见 45 号台账 `ledger-closeout-recheck`。
- P-026 常规设置补齐站点图标，站点图标选择、更换和移除在保存后生效。Chrome 实测空按钮 186×48px、裁剪副本 512×512px、媒体原图保留。P-027 对齐讨论分页三行的文案和间距，讨论、阅读、媒体共 11 个数字框统一桌面 65×40px、手机 70×40px，1082/390/320px 与 WordPress 7.1.4 实测一致。最新 Debug/Release 定向后台各 4 项、NPUI 9 项通过。见 46 号台账 `site-icon-pagination`。
- 块编辑器集中复核新增并修复 E-046。已自动保存时新标签页预览显示最新正文，503 失败关窗提示并保留改动，重试成功。Chrome 15 项宿主测试及双站插入器搜索、插入和撤销通过，编辑器 958 项通过。后续可复用本轮证据，定向核对窄屏外接键盘焦点、导航上下文剪贴板、媒体匿名播放。见 45 号台账 `editor-spotcheck-20261107`。
- 讨论设置 P-024/P-025 已交付。按 WordPress 7.1.4 补齐 4 档头像分级、10 种默认头像、显示联动及评论和头像块渲染，审核与禁词均为 10 行且说明置前，待审队列直达。六种真实评论与原生分流一致。P-010 完成旧评论关闭天数独立子行，关闭后重新载入记住天数仍有差异。Chrome 1082/390/320 无溢出。两配置全量各 757 过、1 个旧头像断言修改后各 4 项定向通过，证据在 artifacts/discussion-parity。外部 Gravatar 图片在当前网络不可达，地址和参数已回读。余项继续见 46 号台账 remaining。
- P-018 至 P-023 覆盖八个 NetPress 独有后台入口。复用 WordPress 7.1.4 同类列表、表单与文件编辑器组件，对齐手机行详情、修正应用错误回填与删除/撤销确认、审计日期图标遮字与详情裁切、SEO/Webhook 重复标签、主题样式失败和区域草稿、模板警告和窄屏文件入口。Chrome 156 最终 42 个页面状态、8 组操作通过，320px 日期图标与文字间隔 7px、两个日期框同排。Release、Debug 各 758 过，区域 Chrome 端到端另 1 过，证据在 artifacts/admin-unique-ui。其余入口继续按 46 号台账 remaining 的 P-010、P-012 至 P-017 处理。
- 后台「任务队列」页面及专用表单入口已移除，「工具 → 诊断」和管理栏入口统一称「站点健康」。导航现有 38 个入口。任务调度、REST、命令行和健康检查的任务状态继续使用原有逻辑。Chrome 登录实测站点健康菜单和信息标签，旧页 404、任务 API 200。Debug 758 项通过，Release 首轮 757 过、翻译清单定向重跑通过，证据在 artifacts/admin-tools-simplify。
- 经典编辑器改为随宿主和 CLI 交付的内置模块，默认停用。直接从已安装插件列表或 CLI 启用，设置在撰写页。新站和安全模式描述仅纳入默认启用的内置模块。Release、复用前一批隔离输出的 Debug 各 761 过，另有浏览器 6 过和 CLI 生命周期冒烟，证据 artifacts/classic-editor-bundled。此前安装包作为历史证据保留。
- 用户截图的块编辑器「分类目录」已对齐。两站同宽 280px，NetPress 展开高 114.38→128.19px，原生 128.20px。标题、箭头、复选框、添加入口同位，展开表单时的面板总高及首个输入框位置差 ≤0.01px。15 项侧栏测试通过，见43号台账 post-categories-spacing。
- 设置外九组30页逐页复核，WordPress 7.1.4 隔离参考站按25个地址，1082/390/320px 共165个200响应。站点编辑器样板及模板部件按正确路由另采。双方实测快速草稿、分类/标签新增、上传、评论批准、用户搜索、密码显隐、健康信息、经典菜单创建与 WXR 下载。NetPress定向宿主9项通过。证据目录 artifacts/admin-sidebar-review-20261107。新增 P-011至P-017，分类/标签快速编辑、P-005等无对应能力单列。逐页结果和余项见46号台账sidebar-review。
- 按用户顺序先补验插件更新、原生 WXR 和受限权限，再实施 P-011。两站后台用本地包实际升级并重开，WP 7.1.4 经官方 Importer 0.9.7 导入 NetPress WXR，作者和文章/页面发布状态回读。双方订阅者直达导入、导出、诊断、插件、用户均 403，NetPress 另有 18 项相关集成测试。见46号台账sidebar-followup。
- P-011 已实施，宿主默认块编辑器。独立安装包提供经典表单和设置，宿主处理授权、选择、内容写入。撰写页两个设置、个人偏好和切换入口接入同一策略。停用后恢复块编辑。按用户决定省去旧站迁移及旧偏好兼容。当前正文格式用于已保存内容的打开选择，空内容走个人或站点偏好。真包 Chrome 156 验收见 artifacts/classic-editor-plugin/run-162feba32b4643a4b90240bac5cca473/summary.json。块画布里的经典区块继续由宿主管理。
- 本批 Release 零警告、Debug 全量 761 过、57 门控跳过。Release 首轮 759 过、2 条测试断言修正后定向通过，6 条 Chrome 端到端通过。CLI 使用同一独立包安装、启停通过。用户正在运行的 Debug 宿主占用原输出，测试改用独立 Debug 输出。自动工具策略拒绝递归删除该临时输出，目录 artifacts-classic-debug-662f1e55 保留。下一批入口见46号台账remaining。
- 设置九页已逐一复核，七页WP7.1.4同宽对照，SEO/Webhook按本站现有表单。P-006媒体65×40六框与原生桌面几何最大差0.3px，P-007固定链接320px溢出17→0，P-008常规和撰写首组间距，P-009隐私现有功能的布局均已处理。九页实测保存回读，后台首轮8过1旧标题断言后定向过，资源架构2过。P-010讨论的关闭天数子行及剩余权限/错误组合待按组核对。入口和原始证据见46号台账settings-review。
- P-001至P-004已实施。复用用户列表行详情和底部批量提交，修正个人资料只读字段、主题安装表单和站点健康头部。Release整体零警告，后台10项通过。Chrome156五宽20组几何无溢出，四项交互合并核销，证据见46号台账mobile-repair。P-005显示选项按能力差异单列。
- 用户明确核对后台实际左侧导航的所有页面UI和现有内部交互，双方无对应能力单列，访客端移出当前范围。46号台账按运行时10个一级组和39个不同入口列出，均已打开，含搜索引擎和Webhook通知。双方菜单悬停、折叠持久化及390px开合，阅读、讨论和固定链接联动均已有实测。已复现四处窄屏溢出及三类列表显示选项差异。继续按菜单组补齐提交、错误、权限和动态子状态，再冻结整组修复。
- 2026-11-07 E-002按用户选择保留完整原生滑入，清理次栏、设置栏、插入器分类的共享面板调度。Chrome 156 同环境首击p95为WordPress 177.6ms、NP改前180.8ms、改后180.7ms，63次真实插入成功。5条宿主及途中重开、减少动效通过。前端首轮957过、1败，修并发查询顺序断言后受影响文件19项通过。原100ms留作历史目标。见32-progress.html#inserter-motion-closeout。
- 2026-11-07 用户确认钩子保留默认逐处理器完整统计，接受五个同步过滤器的本轮均值191.79ns。验收决定与测量见14、30、32及机器核销表。
- `9f1f5624`校正45台账的当前批次表与历史标注，记录全模块发现入账→冻结→分组修复→集中验收。`93b433fd`补齐容器共享输入、主线和开发目录热替换及用户删除验收。`8c080fa3`集中返修编辑器宿主和默认flex间距。
- **没有运行中的检查或自有宿主/容器。** 旧88257/52160/94386/93872/71332等均终态。自有Docker容器5c73048c...及匿名卷已移除；netpress:repo-audit-8c080fa3镜像保留。用户WordPress容器未碰。
- 保护用户dirty docs/plan/33-collaboration.html；untracked AGENTS.md、CLAUDE.md、tmp/、icons __pycache__不碰。不push、npm外部发布暂缓。
- 原阶段0–9验收/交付在docs/plan/roadmap-closeout-20261107.json逐条核销。42行含34已验证、4按用户确认方案验收、4外部条件行。两条引用同一钩子决定。E-002按编辑器冻结范围另计。
- 原路线阶段验收与块编辑器45组已核销。外部条件在总计划单列。新增页面补审的待核范围以46号台账为准。

## 用户要求与批次方法

按整模块发现入账、冻结、批量修复、集中测试和失败归并推进。页面补审先完成各模块巡检，再以冻结台账驱动产品修复。

两项批准WP例外为手机图片URL保可用宽度，以及删除当前导航覆盖层后返回原文章并保留引用。E-002旧Chromium153原生p95 190.7ms、本站214.5ms和起始20%位移82.5ms各保留在历史记录。按350px、250ms缓动和最终中心约69px推算，即时启动仍需约161ms才进入裁切区。新对照使用Chrome156。

## 本批实际交付与证据

证据目录 artifacts/roadmap-closeout-20261107。

- Docker首次默认node:24-alpine因Docker Hub token网络失败，10886未监听；未改全局代理/Docker配置。用原Dockerfile支持的NODE_VARIANT指定本地node:24-bookworm-slim固定摘要后，发现实际产品交付缺陷：client stage只COPY client，漏共享Core源。
- Root静态扫描全部越出client的导入，一次收齐authoring-supports.json、fit-text.js、file.css、finite.css；Dockerfile新增COPY src/NetPress.Blocks/Core。第三轮完整pnpm构建、Linux Host publish/R2R及镜像退出0，docker-shared-inputs-build-status.json记录源Dockerfile哈希和Node摘要。镜像id sha256:4a523609d32e7599f018b22e81bf8ba30863d145a8d267a5c8d1fadf7aacb12a，非root1654。
- 新空卷未知路由302到/setup属预期。CI原先未安装就用curl验证首页与404，会失败；现先POST真实setup再校验。docker-installed-http-result.json：setup201、health/Hello/home200、unknown404、安装后setup404。CI YAML解析、抽取准确shell段并在Linux sh -n均0；无origin，远端CI未运行，不能当远端绿。
- DevelopmentPluginTests扩原Fact：同站点临时开发DLL v1/v2同id/version，经真实FS watcher和FakeTimeProvider quiet期驱动，写后无手动reload。MVID/影子路径/钩子输出变化，旧/新上下文均回收。原HelloHooks启停断言保留。
- UserApiTests扩原Fact：真实REST创建/拒删/自删/缺失/合法删除与作者改派，比较正文/id/uid/slug等保留。额外using NetPress.Contents导致首次IDE0005，两配置都收集到，Root删冗余using后两配置整体build0warning、两个原Fact各1过。acceptance-repair-status.json六项0；acceptance-format-status.json两文件verify0（workspace加载警告文本，未报格式错误）。无新Fact/Theory/测试文件。
- 主线直接证据 core-line-74ad93b416664e3a900dd2038dbbf4fe/result.json succeeded=true：CLI install后**显式创建**Hello World，不声称自动seed；Aurora默认single三阶段200，H1 Hello World→Hello World ✦→Hello World，正文和宿主PID34792保持。Ready/Published/Greeted日志均true，本地HelloHooks包sha验证。Host/CLI均自有进程，已结束，数据留证据。
- 主线采集前几次失败只在设施：默认format-standard使最初过严article标记不匹配；Host stdout是CP936而CLI是UTF8；异步CopyTo结果须[void]避免PS输出污染。最终原始字节只在内存、严格UTF8失败后按系统ANSI解码并脱敏，不落原字节或密码。脚本只在ignored artifacts，未加repo测试。
- S1原始RESULT和unloadlab、S2原始120014个2xx/无失败、S3原始31.44µs报告已实查。S4/S5按用户D2/D3正式决定接续，不能补造“独立主题构建SDK”；原计划没有该包要求，伪缺口已移除。
- 性能既有原始数据复核：page-cache-final-measure.log p95=0.576ms<5ms；site-benchmark/run-10c4a71b7e4646ef88cab4b81cbff16f summary passed=true，R2R cold2794.4ms、uncached18.271ms、rebuild103.437ms。历史数据不称本次重测，不重复绿基准。

## 上一批保留结论

8c080fa3：原53宿主43过10败，失败范围+2场景12项10过2败，尾部两条完整长场景修后2/2/0，原10核销，不称同一次跑53全绿。编辑器完整155文件958过；UI44、gap40、后端13通过。Debug/Release完整815各757/1/57，唯一导航旧CSS断言修后两配置各1过，合并758/0/57；53宿主另有真实执行，不把门控跳过算过。完整format、后改文件verify0，整体两配置零警告，40本地包，未发布。

实际修复782px footer、菜单组index键引发弹窗来源节点替换而回焦丢失、默认flex gap压过全局逐轴间距；原插入器关闭按E-035回顶部，测试显式回正文。Spike tools=1才挂生产把手，默认200块裸画布不变；原Fact集中收集HTML六子流程。E-001当前同场景及确定DOM/PM分支通过，历史首次失败缺事务trace，不作追溯归因。

10106c19第一组已核销原17前端/26.NET失败。资源5102，实际共享JSON标签141(92core+49social)，惰性/复数提取正确，删10弃用补3UI键。文件块缺下载文字应空，不造默认；Words/Characters必须实际字面量TranslatePlural。SDK独立tarball消费者smoke-5af54095a036474a9b8162556cc884d9已过，未发布。详证见editor-discovery-freeze.json对应groupedRepairOne/Two，不重载整轮历史。

## 外部条件与清理阻断

- npm用户暂缓；真机输入、跨机生产恢复/加密密钥、生产长期流量、独立外部安全、公测与真实候选版本/负责人/环境仍需外部条件。此仓库无origin，不擅自建立remote或push造CI结果。
- 缓存worker空闲命中、任务后重渲染、PG同实例跨库写导致本站失效已有双库原始证据；首次历史未命中缺事务，不追溯证明其根因，不当未开发项重做。
- **本轮artifacts/bin非Windows运行库副本删除被自动审批blocked by policy拒绝，CreateProcess未执行，零文件删除。** 不改方法绕过。约16GB盘点在roadmap-artifact-inventory-20261107.json；root无artifacts-xxx目录。已向用户commentary说明，最终仍须单独说明该拒绝。
- 先前 Windows 临时模板夹具 `netpress-template-981ee67f212c41ceb04e5f88376cba53` 的清理当时被拒。Mac 的测试临时根为 `/Volumes/NetPress-Mac/temp`，该旧路径不用于 Mac 续作。

## 执行约定

读agent.md；Root核心/SDK/存储/认证/主题/迁移，Terra只读、Sol high独立叶子，fork none显式模型。当前子任务都完成；旧query_wxr_import_scene pending_init不干预。所有本机.NET串行，Docker隔离构建可并行；pnpm cwd client。MTP同类filter OR，class必须全名NetPress.Contents.Tests等，不混class/method。先rg --files或查实际class定义再读，不能再猜文件名；解析rg行号用--with-filename或Python，不假定单文件带路径。Python输出加PYTHONIOENCODING=utf-8，避免Windows CP936乱码。

外部Git逐命令先用代理http://127.0.0.1:10886。外部条件与npm暂缓决定见总计划。

## TT5-P02 样板全屏浏览与单样板管理

真实 WordPress Twenty Twenty-Five 8095 对照 NetPress 5133。先做全模块巡检与冻结，集中完成 A～C，再统一浏览器与仓库门禁。全屏分类、搜索、每页 20 项、真实预览、插入、撤销与 Esc 回焦均覆盖；窄屏插入后收起侧栏，减少动效下无入场动画。目录与详情能重命名、复制、导入和下载，筛选保留。原版 JSON 导入 NetPress、NetPress 下载文件导回原版均已实际验证。证据见 `artifacts/twentytwentyfive/wp-parity/pattern-tools-discovery.json`、`pattern-tools-acceptance.json` 和 `screens/pattern-after-np-explorer-*.jpg`。
下一批从 `docs/plan/47-twentytwentyfive.html#template-workspace` 出发，集中核对原版模板目录视图、模板新建、整页画布、跨实体保存和历史，冻结后统一施工与验收。沿用用户要求，已有区域编辑证据直接复用，保留工作区中并行的媒体与编辑器改动。

## TT5-T02 整页模板工作区

上一批 TT5-P02 已提交 676695fa。本批先集中巡检 Docker WordPress 7.1.3 的 Twenty Twenty-Five 1.5（8095）和 NetPress 5133。证据索引 `artifacts/twentytwentyfive/wp-parity/template-workbench-freeze.json`。WordPress 的网格/表格/列表、分类作用范围、自定义模板命名后实际应用起始样板、同一画布双击组件并修改两个实体、复核保存并重开、从第三版选择第二版恢复均已实测。1440 和 390 的向导入场 200ms，减少动效为 0ms，Esc 回焦。前批原版拖拽捕获有可信事件，位置交换由移动按钮验证，后续真实拖放验收单列。

`docs/plan/47-twentytwentyfive.html#template-workbench` 冻结 TT5-T02A～E。隔离 NetPress 5134/5135 完成目录三视图与筛选、真实草稿和六类模板应用、整页可信拖放与撤销重做、独立页眉草稿选择保存、可视修订恢复、删除模板回退和权限检查。证据在 `artifacts/twentytwentyfive/wp-parity/template-workbench-acceptance.json` 和截图。共享 `core/template-part` 接现有 RegionStore 与真实区块模板渲染。相同页面模板的 `.liquid` 和视觉覆盖合并展示，保留已有源码入口。

剩余对齐项记录在 47 文档。当前新建向导是独立页面，目录按来源排序，共享组件在同一会话内打开独立块画布。继续按用户要求将相关交互收齐后一起施工和验收，整站目标仍开放。本批清单 `template-workbench-owned.txt`，隔离目录 `template-workbench-root.txt`。原工作区同时有媒体、排版、翻译和文档改动，提交从隔离副本逐文件取本批增量。

## TT5-S09 样式目录与手册补审

上一批 TT5-T02 已提交 3cf52b91。Docker WordPress Twenty Twenty-Five 8095 与 NetPress 5135 全量打开两端样式目录及 98 / 34 个面板，核对两宽、搜索、回退、原版手册 55 个集合样例和 14 个排版样例、键盘跳转和单块变体。真实注册接口查明目录差额 64 中有 62 个已注册，原版 `core/home-link` 和 `core/query-total` 未注册。原始证据 `style-coverage-discovery.json`，逐项冻结 `style-coverage-freeze.json`。TT5-S09B/C 应从已有注册及原版控件矩阵推进，先按是否需要父区块、动态文章、评论、分类或导航上下文分组，不能用空预览替代真实渲染。

TT5-S09A 批量修复手册范围、真实样例分组、目录与样例互跳、搜索清除和回焦。隔离 NetPress 5136 浏览器 1440/390 均通过，手机滚动锚定修后原位 4300px，桌面原位 2838px。实测按钮 Outline、悬停、撤销、访客隔离、窄屏及减少动效。初轮 Debug/Release 各 774 过、58 按条件跳过，最终仅手册滚动 CSS 调整后 Release 零警告、真实宿主 E2E 和两宽复验通过，NP/UI 246 过，前端构建、格式、CLI、宿主健康通过。见 47 文档和 `stylebook-navigation-acceptance.json`。本批仍有 34 样例，排版仅字样，手机手册入口保留。工作区原有脏文件排除。隔离目录 `stylebook-root.txt` 有已还原依赖及构建，可复用以节省 C 盘。

## TT5-S09B 已注册区块的全局样式

TT5-S09A 提交 d76048c9。继续复用 Docker 原版 8095 的 98 项逐条证据。62 个已注册缺项的样式目录与真实手册样例接通，现 96 项。能力来自实际区块注册，保留原有选择器与作者优先级。样例可用已发布正文、评论、术语、图片、音频和必要父树。上一页手册明确预览实际第二页，旧正文预览保持原行为。iframe 手册加载后再开放点击。

NetPress 5137 真实宿主桌面 1440 与 390 无溢出。两个视口各验 62 个新项计算样式和样例，共 124 项，Logo Rounded、标签云 Outline 与默认独立。真实侧栏改折叠标题与最新文章链接，保存前访客不变，复核发布后访客和正文编辑器均更新，作者字号 21px 保留。RSS 样例是未配置状态，无外网读取。无音频、Logo、术语描述时显示暂无预览。证据 `style-catalog-expanded-audit.json`、`style-catalog-expanded-live.json` 及 stable 日志。Release/Debug 首轮各 771 过/58 跳过，三项失败定向解决，最终两配置各 7 条查询及样式测试、各 4 条本地化、NP/UI 246、Release 零警告、格式、CLI、宿主与 1 条主题设计 E2E 通过。

下一批 TT5-S09C 从冻结表中的首页链接、查询结果总数、滤镜、元素和高级控件继续；排版手册 14 个原版样例仍需实际复刻。原工作区脏文件排除。校验源副本仍为 `stylebook-root.txt`，其中 pnpm 已重新建立依赖链接，可复用。归并只从 `style-catalog-expanded-owned.txt` 列出的已验文件取提交。

## TT5-S09C-1 目录缺项与排版手册

接续 TT5-S09B 提交 1395bbbb。真实 Docker 原版 WordPress 7.1.3、Twenty Twenty-Five 1.5 的补审冻结记录为 `style-parity-last-discovery.json`。补齐 core/home-link 与 core/query-total 的访客渲染、块编辑、查询上下文、原生 WXR 与全局样式，目录达到 98 项，排版页有 14 个实块样例。原版 Home Link 的编辑首页入口仍需对齐。

隔离 NetPress 5138 在 1440px 和 390px 通过实际浏览器验收。首页当前态、前台两页真实总数及零结果、追加器搜索并插入首页链接、查询总数切换与撤销、移除 WXR 私有元数据的往返都通过。证据 `style-parity-last-live.json`。Release 零警告、前端构建与类型检查、NP/UI 246、真实宿主主题设计 E2E、格式、CLI 和健康检查通过。Debug、Release 首轮各 773 过、58 跳过、1 项间距预期失败，修正后两配置各自定向通过。编辑器首轮 976 过、3 项失败，相关四个文件集中复验 9 项通过。

下批 TT5-S09C-2 先收齐并冻结原版全局双调色和其他高级样式入口及其作用目标，连同同一面板的交互、撤销与发布行为统一验收。现有作者级双调色、全局样式级联和访客草稿隔离都纳入。整站目标保持开放。本批仍复用 `stylebook-root.txt` 的隔离副本，提交从 `style-parity-last-owned.txt` 逐文件提取。原工作区其他修改排除。

## TT5-S09C-2 全局样式高级控件冻结

从 e6e66dfb 继续。真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 8095 与 NetPress 5138 已打开两端 98 个面板，捕获原版工具菜单及本站展开字段。32 类缺项与对应区块冻结在 `style-advanced-freeze.json`，原始证据 `style-advanced-explore.json`、`style-advanced-matrix.json`、`style-advanced-edges.json`、`style-advanced-workflow.json`，同名 CJS 为复现。1440、390 各 8 个原版区块或变体，Esc 回焦和横向几何通过。WordPress 的参考样式已恢复。采用隔离预设，原版图像手册滤镜生效但访客虽有选择器却缺预设变量及 SVG。访问器基线和发布前隔离通过，发布后组背景、阴影、元素与作用域 CSS 生效，图片放大仅影响继承的图像，Esc 退出通过。

施工依照 47 文档四个子项统一收口。优先连通核心能力与选择器，再在同一侧栏落地媒体、滤镜、元素、尺寸、排版及高级控件，并验证同一草稿跨区域操作和统一发布。原版普通属性比对发现渐变、边框、圆角等也有多项缺口，具体受影响区块读冻结文件，不重新扫全部页面。已有 BlockElements、BlockTextFlow、BlockBackground、ThemePalette、ImageDuotone、ImageLightbox 等可复用。保留作者局部值优先级。当前仅完成冻结，未改产品。本批原工作区有用户修改，使用 `stylebook-root.txt` 所记隔离副本。首页链接编辑入口仍待另处对齐，整站目标保持开放。

TT5-S09C-2 施工和浏览器验收完成。目录 98 项，原版 32 类控件的 1,223 个目录覆盖单元均有对应入口定义。侧栏完成元素层次、作用域 CSS、背景媒体与定位、阴影、双色、灯箱和文字流控件。隔离 NP 5139 在 1440/390 实测同一草稿、即时手册与真实文章/页面、保存前访客隔离、复核发布、回开、焦点回位，及 SVG、局部覆盖、灯箱关闭。正文块编辑器继承、明确关闭、恢复及连续撤销通过。证据 `style-advanced-acceptance.json`、`style-advanced-editor-live.json`。旧缩进保留既有语义，新增样式默认相邻段落。Release 构建零警告，编辑器 979、NP/UI 246、真实宿主 E2E 1、格式与健康检查通过。Release/Debug 全量首轮分别 772/774 过，3/1 失败，各 58 跳过。受影响的 Release 内容 38、两配置 CLI 各 3 通过。

下一步结合最新 45 台账与真实原版核销剩余块编辑器及整站证据。Home Link 的编辑首页入口仍开放。现有完整前台、区域、模板、样板、样式证据应复用，待查的菜单内部行为和跨页面差异按目标模块集中收齐。整站目标仍开放。

## TT5-N01 导航目的地和块编辑返回

从 17bce496 接续。用户要求按整个页面或模块先集中核对，再冻结清单、批修和统一验收。真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 的 8095 与修前 NetPress 5139 对比了正文和站点编辑器、静态首页和最新文章、普通链接及子项。47 文档 `#navigation-destinations` 记录 TT5-N01a～c。原版普通绑定链接的 Edit 条件有安装源码和实体探查，缺实际点按画面。原版设置恢复。

隔离宿主 5140 接入首页与已授权内容目的地，复用真正的块编辑页，来源画布在同一会话保留。覆盖自定义 front-page 与默认 home 的层级、静态页、嵌套首页链接、内部与外部地址、失效和无权限目标、自链接、访客新标签页、目标保存、取消及放弃目标草稿、来源草稿、选区与回焦。390px 和减少动效复验通过。证据 `home-navigation-discovery.json`、`home-navigation-acceptance.json` 和 `home-navigation-custom-template-evidence.json`。子菜单结构的集中返修增加一个编解码回归。Release 构建零警告，两配置全量各 775 通过、58 条门控跳过。前端工作区类型检查，编辑器全量 979 项，返修关联 17 项，Transfer 定向 30 项、真实宿主 EditorFlow 两项、CLI、健康和格式通过。

整站目标仍开放。下批从 45 台账 `#ledger-closeout-recheck` 核对 E-005、E-019、E-045 尚缺逐控件证据的专用区块，集中归并原版空态、内部按钮、权限、历史、窄屏和保存重开。E-002 已有完整原生动效及同环境证据，可直接复用。沿用已验的导航、区域、样板、样式及模板证据。用户工作区的媒体、编辑器和台账并行改动仍排除。本批隔离路径见 `stylebook-root.txt`，提交范围见 `home-navigation-owned.txt`。

## TT5-B02 专用区块设置与条件控件

从 78305ff4 接续。按用户要求先集中核对整个范围，再冻结、批修、统一验收。真实 Docker WordPress 7.1.3 / Twenty Twenty-Five 1.5 8095 与 NetPress 5140 双端各 41 类桌面、16 类 390px，来自 E-005、E-019、E-045。每端实际操作同组 15 个代表设置，记录文章、页面、样板库、整页模板与页眉入口。按条件的全部值、权限及跨上下文逐项仍有缺口。证据 `specialized-blocks-matrix.json`、`specialized-blocks-actions*.json`，冻结见 `specialized-blocks-freeze.json` 与 47 文档 `#specialized-block-authoring`。

TT5-B02a～c 在隔离 NetPress 5141 通过 11 组实站检查。清理内置重复原始样式字段，保留实际样式与作者数据。手风琴列表、工具栏标题级别、设置复位与整块选区、详情设置及样式页签接通。文章、页面和样板保存重开，访客手风琴、详情及实际插入标签页键盘切换通过。低权限和中英文 390px 减少动效通过。46 个已验证控件词条补前端引用，术语胶囊变体接主题词条。证据 `specialized-blocks-acceptance.json`。Release 零警告、前端全量 980 及集中返修后定向 118、实际 EditorFlow 两项、两配置参考重生成复验、CLI 版本、格式与健康已验。上轮生成参考同步只含子菜单首页链接一行。 Debug / Release 全量首轮 773 / 774 通过，各 58 门控跳过。生成参考两配置已定向复验。Debug CLI 的 UTC 03:00 任务窗口导致数量断言失败，窗口结束后本类 5 项全过。

整站仍开放。先复用 41 类矩阵与已有页面证据，下一批集中核对需要真实关联数据的专用控件（音频／文件／播放列表、评论／作者／术语、RSS 等），对照媒体有无、列表排序、作者或访客权限、状态、窄屏与保存链。此次未合并工作区的 E-047 至 E-050 媒体并行改动，空态后续基于整合结果集中核对。不要重跑已有原版动效、样式手册、前台、导航、样板及区域全量证据。隔离源位置 `stylebook-root.txt`，提交范围 `specialized-blocks-owned.txt`。

## TT5-B03 已关联数据的区块控件

从 fc0dbd31 接续，按用户的整组巡检、冻结、批修、统一验收流程。原版 Docker WordPress 7.1.3 / Twenty Twenty-Five 1.5 8095 与修前 NetPress 5141，每端 20 类桌面、7 类窄屏、10 个真实设置操作。两条音轨、有效 PDF、头像、父子术语、作者简介和已审核及待审核评论有实际数据。媒体和文本替代文字两端均可改和保存。原版上传目录临时权限已恢复。证据 `data-associated-freeze.json`、`data-associated-discovery*.json`、`data-associated-actions.json` 和 `data-associated-media-text-alt.json`。

TT5-B03a～c 在隔离 5142 通过 8 组浏览器验收。覆盖音频复位和真实媒体库替换、PDF 高度滑杆、最新评论下拉和数字联动、评论高级设置、术语分区、播放列表排序和替代文字、重开和匿名及低权窄屏。访客第二首音轨播放时间实际推进。浏览器首轮错用 button 定位媒体库条目，导致弹窗遮住后续流程。修正为 option 后只成组补验受阻的 6 项，保留之前通过的 2 项。汇总证据 `data-associated-acceptance.json`。Release 零警告，Debug 和 Release 各 775 通过及 58 按条件跳过，编辑器全量 980，实站 EditorFlow 2 项，前端类型检查、格式、CLI 和健康通过。

整站目标继续开放。下一步集中核对合法 RSS 数据、失效订阅与权限场景，以及专用控件跨实体的剩余组合。另有未核销的 45 台账子项，保留各自关闭条件。工作区已有 E-047 至 E-050 媒体改动，未收入本批。隔离路径 `stylebook-root.txt`，提交文件 `data-associated-owned.txt`。

## TT5-B04 RSS 区块的编辑、错误和窄屏布局

从 aed38041 接续。WordPress 7.1.3 / Twenty Twenty-Five 1.5 的 Docker 8095 与修前 NetPress 5142 使用相同公开订阅、网页发现、有效空订阅、404 及被拒本机地址，对照桌面及 390px、文章和独立页面、管理员／文章作者／匿名。源内容、作者、日期和链接一致。两站均允许作者预览自己的文章，拒绝其预览管理员页面，并要求匿名登录才可调用预览。冻结 `rss-freeze.json`，发现及操作、原版布局证据见 `rss-discovery.json`、`rss-actions.json`、`rss-layout-context*.json`。

隔离 5143 的 TT5-B04a～c 通过 7 组实际浏览器验收。配置后的设置及样式由公共页签支持键盘，三个数值可用滑杆和数字框，补齐英文词条。空态高度 162px，输入高 40px，失败采用占位卡，仅公开安全的 HTTP 数值状态。发布空地址走空订阅提示。文章网格和独立页列表在 390px 同为 330px，主题 1.0.4 的资源路径及长期缓存响应已验。桌面网格白空行移除后约 698px，原版样例约 676px。首轮两项脚本问题集中补验。汇总 `rss-acceptance.json`。前端工作区类型检查、980 项测试、Release 零警告，两配置全量各 775 项与 58 条门控跳过、格式、EditorFlow 2 项、主题定向 2 项、从 Docker 原版重生成资源、CLI 与健康通过。

整站目标继续开放。G32 的实际 RSS 数据和授权已补验。下批以 45 台账 `#ledger-closeout-recheck` 为入口，先将 TT5-B02 至 B04 的证据逐项映射到 E-005、E-019、E-045，再集中覆盖仍缺的角色、实体和条件控件。外壳的手机偏好、回焦与低权快捷键仍有独立 E-004、E-006 组合。E-047 至 E-050 并行媒体编辑未纳入本批。隔离目录 `stylebook-root.txt`，提交文件 `rss-owned.txt`。

## TT5-B05 动态区块与正文全宽容器

从 a6d2a50a 接续。把 E-005 的 6 类、E-019 的 27 类与 E-045 的 8 类映射到原版和修后证据，区分采样与实际值。原版 8095 与修前 5143 加真实作者、术语、评论、父子页面及查询样本。桌面文章 18 类，另覆盖页面、390px、作者和访客。WordPress 编辑锁导致首次作者补测被遮挡，独立进入后作者开启评论已保存并确认其它页面 403。NP 阅读更多在采集标记消失后用实际编辑锚点补证。词搜索和术语参数一度因两端夹具不同命中不同记录，保留为待核，不计产品差异。证据 `closure-freeze.json`、`closure-discovery.json`、`closure-actions-*.json`、`closure-author-recheck.json`。

TT5-B05a～c 在隔离 5144 实施并统一验收。主题 1.0.5 普通和宽幅正文在 390px 下为 330px，全宽组 390px 而其子块 330px，作者指定 22px 保留，RSS 同宽。E-045 最新文章和术语查询联动滑杆、数字、撤销、保存，最新文章四组菜单与英文分辨率补齐。E-019 同样本计数 259 words，动态链接保持。统一验收集中返修默认 404 重复横向外扩和首次点击开启评论时焦点引起的位移。窄屏鼠标和触屏真实点按均可保存，404 三宽度与搜索通过。首轮数字断言改为等待控件更新。7 组及专项补验见 `closure-acceptance.json`。全量编辑器 980，返修 3，Debug/Release 各 775 过及 58 门控跳过，Release 零警告，类型、格式、主题定向 2 项、EditorFlow 2 项、重生成、CLI 和健康通过。

整站目标继续开放，E-005／E-019／E-045 保持各自完整关闭条件。下一轮优先合批核对 E-004、E-006 手机偏好、焦点和低权快捷键，继续归并 41 类已冻结的未覆盖控制组合。E-047 至 E-050 仍是工作区并行改动。隔离源 `stylebook-root.txt`，提交范围 `closure-owned.txt`。

## TT5-B06 编辑器偏好、焦点与快捷键

从 35263d44 接续。真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 在 Docker 8095，NetPress 修前 5144、修后 5145。冻结四页偏好、手机 782px 分界、桌面键盘页签、跨文档真实设置、菜单回焦、动效和作者快捷键。原版手机作者站内链接建议本次未采到。证据见 `shell-freeze.json`、`shell-discovery.json`、`shell-actions*.json`。

六组浏览器验收通过，含 390px 作者保存重开、403、双向跨断点回焦及快捷键帮助替换偏好。首验集中区分脚本定位与顶部工具栏重建菜单，修复并复跑受影响场景。汇总 `shell-acceptance.json`。Debug 和 Release 各 775 项通过与 58 项门控跳过，Release 零警告。编辑器初验 979 项通过，关联文件修后 20 项通过。类型、偏好样式、格式、真实 EditorViewMode、CLI 和健康通过。全量样式检查仍有既有 `app.css` 两处色值报错。

整站目标继续开放。E-004 任意自定义字段和 E-006 其余组合留在关闭条件内。后续以编辑器整页为单位集中推进，参考 45 台账待核项和同类控件。E-047 至 E-050 媒体与并行巡检工作各自保留。隔离源 `stylebook-root.txt`，提交范围 `shell-owned.txt`。

## TT5-B07 文章结构编辑与手机顶栏

从 7a783161 接续，以 8095 原版 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和 5145 修前 NetPress 对照。E-052 核实浮动标签压窄间隔行，px 范围与六单位步长。E-053 核实 390px 英文草稿文档概览被裁，原版手机从选项进入批注，文字模式采用 Add。E-051 两端已有插入选择。冻结及证据在 layout-freeze.json、layout-discovery*.json、layout-header-probe.json 和 layout-mobile-probe.json，WordPress 测试账户的两项偏好已重新读取确认恢复。

隔离 5146 完成 8 组验收，含 320–600px 实点、文字模式、间隔滑杆与画布拖动、425px 大值保存、表格分栏取消和撤销重做、画布与列表拖放后顺序和嵌套保存。浏览器首验脚本定位与保存查询参数集中修正，补跑相关场景，汇总 layout-acceptance.json。编辑器 980 项、真实宿主 E2E 4 项，Debug/Release 首轮各 774 项通过、58 项门控跳过、1 项 POT 行号差异。提取修后两配置各 2 项通过。类型、正式资产、构建零警告、格式、CLI 和健康通过，app.css 两处既有样式报错留账。

整站目标继续开放。下一批可用同页已冻结 E-056/E-058 进入排版检查器和条件样式整组，现存媒体与图标宽度独立改动保留。此次取已验证的隔离文件入提交，主工作区的 DimensionsPanel.tsx 合并图标宽度现有改动，POT 由主工作区实际源码重生成。隔离目录 stylebook-root.txt，提交范围 layout-owned.txt。

## TT5-B08 排版检查器与主题字号

从 3f66ac8f 接续。真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 在 8095，NetPress 修前 5146、修后 5147。文章和页面的字号候选、保存与动态块页签集中冻结，见 typography-freeze.json、typography-discovery*.json、typography-actions.json。主题关闭核心默认字号时，从编辑器候选移出仅核心提供的四档，保留 CSS 令牌。动态块只由专用面板显示排版和高级项，设置仍有绑定。

浏览器六组通过，覆盖五档及六档、旧字号访客渲染、三动态块与条件设置。六档在 WordPress 共享控件实测，本站浏览器从同源候选响应增加一档。动态块首验脚本点到了原生输入的装饰轨道，改按空格后两种内容实体通过。原版条件采样和结果见 typography-native-conditions.json、typography-acceptance.json。E-037/E-039 的相邻文章链接文字颜色默认显隐与更多逐块条件待核。

隔离源 stylebook-root.txt，提交范围 typography-owned.txt。并行工作区的媒体、主题和检查器改动按文件合并，实站验收以隔离版本为准。G 盘曾短时耗尽，验收数据移到 C 盘隔离目录后恢复。

编辑器全量 981 项、真实宿主排版 E2E 1 项、类型及正式资产通过。Release 与 Debug 全量各 774 项通过、58 项按条件跳过，唯一初验失败为新增的旧字号测试对 Aurora 候选项和渲染形式的预期。调整为保留主题声明项并断言核心旧令牌后，两配置相关测试各 3 项通过。Release 构建零警告，C# 行尾格式经定向复验通过。宿主、CLI 和本地化提取编译均通过。

## TT5-T03 模板新建向导与目录往返

原版 WordPress 7.1.3 / Twenty Twenty-Five 1.5 在 Docker 8095。NetPress 修前 5147，以 1440 和 390px 对照新建、范围、命名、返回与共享页眉。冻结见 template-wizard-parity-freeze.json，修前交互和尺寸见 template-wizard-parity-discovery*.json。初始参考 61979a04，最终合入并行媒体改动 bf566af7。

修后 5148 七组通过。目录弹层维持 URL，200ms 框及 100ms 遮罩，窄屏减少动效为零。即时搜索、范围搜索、重名保留、空白和起始内容、草稿至保存及重开、Esc 回焦和网络回退均覆盖。共享页眉首验文本受延迟预览影响，改用区块树比较后通过。起始内容在进入画布前选定，模板部件的原版内联编辑留在整站范围内。

隔离根见 stylebook-root.txt，审计数据在该根的 artifacts/template-wizard-parity-data。原隔离范围 Debug 与 Release 各 775 项通过和 58 项条件跳过，NP/UI 246 项、编辑器 981 项。类型、正式资产、格式、CLI 和本地化编译通过。

合入版 5149 七组、Release 零警告、翻译提取 2 项与工作区类型通过。最终证据 template-wizard-parity-acceptance-merged.json，提交范围 template-wizard-parity-owned.txt。

## TT5-T04 共享页眉与页脚的原位编辑

从 15c4b650 接续。Docker 8095 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和修前 NetPress 5149 对照 1440 与 390px，冻结原位选择和编辑、独立入口、返回、模板与部件分项保存。原版首击选中引用，继续点入内部块。编辑原件进入专注视图，返回后保留原引用选区。证据见 template-parts-parity-discovery.json、template-workbench-entities.json、template-parts-parity-freeze.json。

在已有版本化会话内挂入部件画布，外壳控件随活动实体切换。模板根画布及树保持独立，页眉页脚可原位编辑，也可走原有独立入口。当前实体内可拖放，离开部件后其引用显示已保存预览。首验发现手机首次点按受初始选区影响、手机缺返回键、页脚首次点击的选区被浏览器改回正文，三处合批修正。

最终 5152 六组浏览器验收通过。桌面真实拖放、撤销重做，390px 触屏原位编辑及返回，页脚深滚动键盘往返，模板与部件分别保存和访客发布，只读修订及模板／页眉／站点标题三项选择性保存均覆盖。退出页脚时恢复原选区、引用焦点和滚动位置。首轮脚本光标问题单列，返修仅复验受影响路径。汇总 template-parts-parity-acceptance.json，原始分批报告为 template-parts-parity-acceptance-5152.json 和 template-parts-parity-acceptance-return.json。

标准目录 Release 零警告，Debug 和 Release 全量各 775 项通过、58 项条件跳过。编辑器全量 983 项，最终关联 11 项，两配置本地化提取各 2 项，类型、资产、格式、CLI 和宿主健康均通过。隔离源及提交范围见 template-parts-parity-gates-root.txt 和 template-parts-parity-owned.txt。整站核对继续按页面合批推进。

## TT5-N02 共享导航菜单详情

从 7654b59e 接续。Docker 8095 的真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和修前 NetPress 5152 集中对照目录、空态、嵌套行选中、动作、添加与独立画布。原版 1440 与 390px 的临时菜单实际执行顶层上移、嵌套下移与删除。桌面搜索添加页面保存 ID，手机直接提交地址。两端临时记录已清理。发现和冻结见 navigation-manager-discovery.json、navigation-manager-flow-discovery.json、navigation-manager-wp-actions.json 与 navigation-manager-freeze.json。

NetPress 5153 的详情侧栏挂接实际块列表和同一画布、历史及版本化保存。首验确认添加、侧栏结构及分项复核在两宽度正常，集中修正链接选择器既有参数、复核翻译、搜索建议保存实体 ID 及中心预览。完整画布入口与返回保持同一会话和 URL。

最终隔离 5154 十三组管理页加一组真实访客页通过。包括直接拖放、内层移除、站内搜索实体 ID、英文复核、保存重开、移动版 Esc 回焦、权限及版本保护。原始管理报告有一次目录 iframe 加载等待超时，定向修正只等待目录文档后通过。访客保存前旧序，保存后顺序和链接同步。390px 减少动效为零。汇总 navigation-manager-acceptance-summary.json，验收记录已清理。

Release 零警告，Debug 和 Release 全量各 775 项通过、58 项条件跳过。编辑器首轮 980 项通过，链接调用修正后关联 56 项通过。工作区类型、资源、格式、本地化提取、CLI 及宿主健康通过。隔离根与提交范围见 navigation-manager-root.txt 和 navigation-manager-owned.txt。空目录自动创建默认菜单、单菜单落点、链接浮层创建页面及未核原版动效留待整站后续对照。

## TT5-N03 导航目录入口与创建页面

从 209e8aea 接续。WordPress 7.1.3 / Twenty Twenty-Five 1.5 独立 Docker 8096，原参考 8095 数据未改。真实空目录生成已发布动态页面列表，经典菜单夹具验证主菜单优先，唯一菜单保持目录地址。1440 与 390px 实测新建页面的已发布、草稿、取消和菜单独立复核。冻结与证据见 navigation-entry-freeze.json、navigation-entry-native-empty.json、navigation-entry-native-classic.json 和 navigation-entry-native-discovery.json。

实现管理页打开时显式初始化共享导航，带权限和防伪检查、锁及二次查询。访客和无脚本 GET 不写入。动态页面列表转换、创建页面与菜单独立保存均复用现有内容和块编辑服务。截图补测对齐 350px 浮层、返回初始焦点、英文占位与入场动画。

5155 经典主菜单和 5157 无经典菜单各通过两标签页并发、唯一菜单原址和多菜单详情。5157 额外通过动态页面列表转换、失败重试、低权及三组创建页面实操。发布后菜单仍需复核，草稿菜单链接对访客隐藏。390px 取消零写入并保留查询及焦点。两宽度浮层无横向溢出，两端计算入场动画与过渡为 0 秒。汇总 navigation-entry-acceptance-summary.json，原始验收夹具已回收。

Release 零警告，Debug 和 Release 全量各 775 项、58 项条件跳过，编辑器 983 项与最终关联 45 项通过。类型、正式资源、格式、本地化提取、CLI 及宿主健康通过。隔离目录和提交范围见 navigation-entry-root.txt、navigation-entry-owned.txt。整站继续按页面合批核对，导航的独立「添加区块」子面板与精确弹层锚点仍有差异。

## TT5-N04 菜单快速插入区块

从 cf909cd1 接续。使用真实 Docker 8096 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5，在 1440 和 390px 核对「添加链接 → 添加区块」的六项、返回、焦点、Esc、入场动效及保存。原版页面链接和自定义链接打开各自的选择器，四类内容块替换临时链接。参考端测试夹具已删除。证据为 navigation-inserter-discovery.json、navigation-inserter-candidates.json、navigation-inserter-link-types.json 与 navigation-inserter-freeze.json。

NetPress 在同一菜单树插入实块，页面链接选择器请求页面范围，自定义链接接受 URL。按钮默认附空子按钮。统一验收发现空按钮输入不可见及长动态页面列表挤压，合批修复后只复验受影响的桌面画布及保存链路。窄屏使用可读的 350px 网格，锚点沿用 NetPress 触发按钮。未完成的链接留在弹层，访客端使用单个有效列表并将同一 DOM 移进移动覆盖层。

隔离 5158 桌面和触屏均通过，含六项、真实键盘方向键与回车、返回焦点、取消零写入、画布编辑按钮、撤销重做、版本化复核、重开和访客搜索提交。创建页面三组回归通过。证据见 navigation-inserter-desktop-final.json、navigation-inserter-acceptance.json、navigation-inserter-create-regression.json。编辑器 983 项通过，两配置全量各 774 项通过、58 项条件跳过，更新生成参考后各复验 1 项通过。类型、资产、格式、CLI、两配置零警告和宿主健康通过。下一批继续从整站发现冻结清单核销待验项，按页面集中比较和验收。

## TT5-W01 设计主页与页面目录

从 50278e34 接续。用真实 Docker 8096 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5 对照设计主页、页面目录、两种尺寸、状态视图、三布局、快捷操作及创建草稿。修前 5158 两条站点编辑工作区路由均为 404。发现和冻结见 site-pages-discovery.json、site-pages-native-flows.json、site-pages-native-desktop.json 与 site-pages-freeze.json。

新增设计主页与真实首页预览，并接入独立页面目录。状态、搜索、分页、权限、草稿、快速编辑和站点阅读设置均走已有服务。桌面与手机从页面正文块编辑器返回可恢复筛选和布局。首次集中验收补齐模块上下文，修正缺少返回参数时的正常编辑入口、英文状态与手机返回按钮。已记录原版快速编辑的特色图和分项控件，以及完整分区外壳的差异，后续继续逐页对照。

最终 5159 的两种尺寸通过目录、弹层、草稿、块编辑往返、版本冲突、快速编辑、回收与恢复。桌面实际写正文，访客页面能读到改动。单独复验 View 新标签页、访客首页、文章页设置、外部返回保护并恢复隔离站阅读设置。汇总 site-pages-acceptance-summary.json。两配置全量首轮 770 项通过、58 项条件跳过，修复返回参数后后台各 94 项通过。最终双配置零警告，编辑器 983 项、两配置提取各 2 项、工作区类型、正式资源、格式和健康通过。隔离路径与提交范围见 site-pages-root.txt 和 site-pages-owned.txt。

## TT5-W02 站点标识与页面快速编辑

从 602ee67f 接续。在真实 Docker 8096 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5 按页面集中核对站点标识和页面快速编辑，覆盖 1440 与 390px、桌面动画和减少动效。原版实际保存站点标题、副标题与临时页讨论设置。证据见 site-editor-refinements-discovery.json、site-editor-refinements-native-write.json、site-editor-refinements-native-quick.json 和 site-editor-refinements-freeze.json。站点设置还原，原版测试页已删除。

隔离 5160 的站点标识通过真实首页草稿预览、访客隔离、图片裁剪、分项保存、移除、版本冲突和触屏返回。快速编辑使用右侧抽屉，分项聚焦、特色图往返、同次保存、实际访客图片、清除和取消均在两宽度通过。首验修正手机加载时序，日期空格归一化后定向复验日期回读、状态写入和旧版本冲突。日期与实体选择的具体控件及手机媒体库版式仍有差异。汇总 site-editor-refinements-acceptance-summary.json。隔离目录与提交范围见 site-editor-refinements-root.txt、site-editor-refinements-owned.txt。

Debug 和 Release 均零构建警告。两配置全量各通过 775 项、58 项条件跳过，最终后台复验各通过 94 项。编辑器全量 983 项及最终标识存储复验 2 项通过。类型、正式资源、翻译生成、格式、CLI 和宿主健康通过。整站其余页面继续按发现、冻结、批改及统一验收推进。

## TT5-W03 设计中的模板目录与画布往返

从 c3a6c488 接续。使用 Docker 8096 的真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和修前 NetPress 5160。集中对照模板入口、桌面与手机外壳、筛选、布局、排序、行菜单、新建向导、原位块画布和返回。原版实际打开 Blog Home 并返回已搜索目录。冻结与证据见 design-shell-template-freeze.json、design-shell-discovery.json、design-shell-native-desktop.json、design-shell-native-flows.json、design-shell-template-controls.json。

隔离 5161 两宽度通过模板目录、搜索、来源、布局和排序、行菜单回焦、可视标题和缩略图直达画布、返回保留查询、新建向导与取消。桌面通过真实拖放、保存与重开，试验模板已重置清理。首页预览返回设计以及原主题设置入口的详情往返已单验。目录显示真实渲染和本站模板，保留预览、源码入口，原版逐卡模板用途说明仍有差异。汇总 design-shell-template-acceptance-summary.json。

Debug 和 Release 构建零警告，Release 全量通过 776 项、58 项条件跳过。Debug 全量有 1 项主题启用 API 检查返回 404，单独复验同类 3 项通过。两配置最终模板测试各通过 4 项。下一批从 design-shell-native-desktop.json 与 design-shell-native-flows.json 的样板分类、模板部件和样式分面证据接续，分别集中核对。隔离目录和提交范围见 design-shell-template-root.txt 与 design-shell-template-commit-owned.txt。

## TT5-W04 设计中的样板与模板部件目录

从 411cb6db 接续。使用 Docker 8096 的真实 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和修前 NetPress 5161，在 1440 与 390px 核对样板与模板部件目录、分类、布局、视图选项、同步、新建对话框和画布返回。原版在两宽度真实打开用户样板与页眉，返回保留查询。使用的原版临时样板已删除。冻结见 site-patterns-freeze.json，证据见 site-patterns-native.json、site-patterns-native-controls.json 与 site-patterns-native-mobile.json。

隔离 5162 在两宽度验收目录、筛选、视图、回焦、直接编辑、草稿创建与发布、改名和回收。单独验收 JSON 导入、下载、独立复制和页眉实际保存，缩略图读到新内容。已还原页眉并清理本站测试样板和分类。首验修正搜索替换控件引起的菜单收起，统一验收后定向核对重置视图保留过滤及网格预览显隐。现有主题区域已按用途接入，新增和复制可分配的模板部件仍未实现。汇总 site-patterns-acceptance-summary.json。

Debug 和 Release 均零构建警告，全量各通过 771 项、64 项按条件跳过，其中 6 项 PostgreSQL 集成场景未启用。两配置最终样板测试各通过 3 项，翻译生成、格式、CLI 和宿主健康通过。下一批继续在真实原版核对样式面板及其预览、草稿和往返。隔离目录和提交范围见 site-patterns-root.txt 与 site-patterns-commit-owned.txt。

## TT5-W05 设计中的样式工作区

从 3832d587 接续。用真实 Docker 8096 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和修前 NetPress 5162，在 1440px 与 390px 集中核对设计导航、样式概览、七个分面、真实预览、样式手册、更多菜单、地址往返及保存复核。原版两宽度切换分面后仍保留变体草稿，实际保存前已发布设置保持原值。桌面发布并恢复原设置已验证。证据见 site-styles-native.json、site-styles-native-save.json、site-styles-baseline.json 和 site-styles-freeze.json。

隔离 5163 的设计样式入口复用真实预览和保存服务。分面挂在同一份表单，样式手册可直接进入区块设置，概览色板和文字使用当前预览值。两宽度统一验收分面、草稿、样式手册和预览。桌面可拖动或用键盘调宽，初始导航、控件和预览分别为 300、380 和 728px。触屏可以切换控件与预览，测试启用减少动效。首验的地址栏后退草稿丢失已修复，两宽度复验通过。独立浏览器探针验证前进与后退均留在同一文档。桌面通过取消复核、保存前访客隔离、发布、回读、恢复及原入口。汇总 site-styles-acceptance-summary.json。

Debug 和 Release 最终构建零警告。首轮两配置全量各通过 771 项、64 项按条件跳过，最终相关后台测试各通过 1 项。NP/UI 最终通过 247 项，类型、正式资源、翻译生成、格式检查、CLI 和宿主健康通过。字体库、完整的元素级调色板和原版恢复默认样式动作仍有差异。后续按原版页面继续核对这些动作及 W04 已登记的独立模板部件。隔离目录与提交范围见 site-styles-root.txt 和 site-styles-commit-owned.txt。

## TT5-W06 独立模板部件与画布分配

从 257d8505 接续。使用真实 Docker 8096 的 WordPress 7.1.3 / Twenty Twenty-Five 1.5 和 NetPress 5163，对照模板部件目录、添加与复制弹层、独立块画布、行操作、块菜单替换和访客页面。原版新建时立即保存指定用途的空部件，复制会带上原区块树，用途可改。用户部件可改名和删除。桌面实际输入段落并保存，桌面和 390px 触屏从区块的选项菜单打开同用途替换面板，选择部件后保存模板引用。访客临时页面读取到独立保存的段落。手机面板 390×900px，减少动效时动画与过渡为零。桌面和手机实际删除通过，临时模板、部件、访客页面已清理。

完整冻结见 `site-template-parts-freeze.json`。原版证据见 `site-template-parts-persisted.json`、`site-template-parts-targeted.json`、`site-template-parts-assignment.json`、`site-template-parts-assignment-mobile.json`、`site-template-parts-delete-mobile.json` 和 `site-template-parts-guest.json`。NetPress 基线见 `site-template-parts-discovery.json` 的两种宽度，既有部件可用真实画布并返回保留分类及搜索。Docker Windows 端口转发超时，容器网络中的 Apache 正常。临时 WSL 回环转发保留 `127.0.0.1:8096` 的浏览器来源并完成验证，未重启 Docker。参考数据清理见 `site-template-parts-cleanup.json`。

W06-A 至 W06-E 在隔离 5164 接通。用户部件使用独立的 `TemplatePartContent`，导航覆盖层复用既有内容类型和选择器，主题默认区域继续使用原区域存储。权限、防伪、版本检查、同主题边界及访客缓存失效均纳入保存和渲染。桌面与 390px 统一验收目录、实际块编辑、复制改名删除、缩略图、插入、替换、撤销重做、保存重开及访客隔离。首轮定位手机顶栏重叠、删除回焦及英文脚本文案，修后定向复验。选择器实测桌面 1360×820、手机 390×900，减少动效时为零。桌面补验主题原件复制、真实拖放、覆盖层在导航块选中。汇总 `site-template-parts-acceptance-summary.json`。

Debug 和 Release 全方案构建零警告，Debug 全量 772 项通过、64 项条件跳过。Release 全量 771 项通过、64 项条件跳过，有 1 项插件解包在较深的 Windows 临时目录中被拒，改短 G 盘路径后相关 5 项通过。前端全量 983 项通过，有 1 项文章术语输入法检查单独复验通过，最终相关前端 70 项、两配置目录后端各 4 项通过。工作区类型、正式资产、双语生成、格式、CLI 和宿主健康均通过。编译和验收使用 G 盘的独立输出与数据，继续从整站剩余页面和 W05 样式工作区登记的差异对照。

## TT5-W07 元素配色、字体库与恢复默认

从 551e558d 接续。原版继续使用 Docker 8096 的 WordPress 7.1.3 与 Twenty Twenty-Five 1.5，Windows 直连转发超时时使用 18097 的 WSL 回环转发。真实原版桌面保存链接默认及悬停色，恢复默认先清空草稿中的 styles/settings，确认后才发布。实际上传 Fira Sans WOFF2 生成字体族及字形。实测字体库取消启用 Manrope 后点更新立即保存，不经过样式复核。测试字形和文件已删除，原版样式原文与历史恢复。390px 完成读取及控件操作，原版手机配色保存未确认。冻结和证据见 `site-styles-tools-freeze.json`、`site-styles-tools-native-persist.json`、`site-styles-tools-native-theme-toggle.json` 和 `site-styles-tools-native-mobile.json`。

W07-A 元素和调色板在设计侧栏操作，支持正文、背景、链接悬停、说明文字、按钮、标题和 H1–H6。背景两入口共用草稿。全局元素与块作者显式覆盖保持各自层级。W07-B 恢复默认进入既有草稿、历史和复核，布局设置及安装清单保留。W07-C 字体库独立安装与管理真实 TTF、OTF、WOFF、WOFF2 文件，字形启用走版本化的独立保存，字体分配随样式草稿及复核。字体清单的写入使用数据库事务。刷新样式预览时更新同一沙箱文档，避免为分面历史加入 iframe 导航记录。

隔离 5166 的最终 1440px 和 390px 报告 `site-styles-tools-acceptance-transaction.json` 两端均无失败和脚本错误。实测真实正文链接和 H1、样式手册的按钮和标题、颜色和渐变增删、地址后退、撤销重做、访客隔离、预览字体加载、发布、恢复默认保留不同的布局，以及删除时并行读取和最终资源 404。桌面字体弹层 936×820px、200ms 过渡，手机 390×900px，减少动效过渡为零。桌面另验证三种字体容器的真实元数据、MIME 和原始字节，手机以 WOFF2 实测上传。隔离测试页面与字体已清理。验收产物在 G 盘 `artifacts/twentytwentyfive/wp-parity`，初始夹具含较早 Group 块级配色，统一验收前在独立副本恢复默认后测全局颜色。

Debug 全量与 Release 首轮全量各通过 773 项、64 项按条件跳过。Debug 首次编译与格式工具争用生成器，分开后 Debug 全方案零警告。最终字体清单事务修正后 Release 宿主编译零警告，Release 站点集成场景复验 1 项通过。NP/UI 247 项通过。编辑器首轮 982 项通过，数学区块和术语查询首轮失败，定向复验两项通过。工作区类型、前端正式资源、双语生成、格式、CLI 与宿主健康通过。

下一批从原版排版内页的字号、外观、行高、字距、大小写、对齐，以及渐变色标拖动和更多配色细节继续集中核对。已验证的字体库与复核流程保留作为回归证据，整站核对继续按页面推进。


## 2026-11-18 异常处理架构（ERR-01–10）

用户要求设计高效精炼的异常架构，独立复审后实施。`docs/design/21-errors.html` 已记录设计、复审修正和最终验收；ERR-01–10 全部实施。主会话完成 SDK、HTTP、Jobs、CLI、后台服务和熔断核心，子代理完成独立客户端与场景测试。保留现有业务结果与异常签名，仅增加 ExceptionProblem / IExceptionProblemMapper、客户端纯 errors 入口。

HTTP 统一安全 Problem Details / HTML、code / traceId / X-Request-ID，覆盖绑定与结果输出，区分取消与断流；输入 JSON 使用绑定异常，服务端 JSON 失败为 500；保留端点已有 no-store 策略。自动保存、冲突备份和正式保存失败持续可见、保留内容并可重试；旧备份结果不能覆盖正式保存成功。后台 ExecuteTask 被观察；熔断有限退避、停止等待，旧 Shell 事件和排队动作不影响新 Shell，提交后的暂停记录单独条件补偿。Job 同步反射取消保留原异常，真实停止归还租约且不计故障，自行抛出的取消按失败处理。CLI 不再将数据库故障伪装成未安装，插件加载保留堆栈。客户端请求序列化失败不再误报为断网。

最终门禁：Release / Debug 全方案构建均 0 警告 / 0 错误；每种配置全量 903 项通过、62 项条件跳过、0 失败。dotnet format、前端 lint / typecheck / build 通过。相关前端 66 项通过（恢复 50、npui API 11、helpers 5）。真实浏览器独立错误恢复场景通过，包含 CLI 安装、宿主启动、登录、错误编号、自动保存重试、正式保存重试、重开内容；1440px 与 390px 截图已查看。条件跳过的全量 E2E、基准与 S3 专项未冒充已验证；未做性能基准。

验证副本 `/Volumes/NetPress-Mac/docker-tt5/errors/work`（复用容器 `netpress-tt5-dev-1`，容器内 `/lab/errors/work`）。证据在 `errors/logs`：`verified-release-build.log`、`verified-release-tests.log`、`full-debug-build.log`、`full-debug-tests.log`、`verified-format.log`、`error-recovery-e2e-final.log`、`editor-recovery-final-verified.log`、`helpers-final.log`、`frontend-{lint,typecheck,build}.log`。npui 11 项测试的成功证据仅在子代理工具会话 15817，无独立日志文件。截图在 `errors/work/artifacts/error-recovery`。构建使用 `flock --close /lab/errors/build.lock`、MSBUILDDISABLENODEREUSE=1、DOTNET_CLI_USE_MSBUILD_SERVER=0；前端使用 frontend.lock。数据库复用已有实例，测试连接配置在权限 600 的 test-env.sh，不输出秘密。Vitest 外置盘 worker 启动偶发超时，相关验收用单 threads worker，未修改产品配置。

源码、设计、资源和测试已写回主仓；本批没有执行 Git 提交。当前工作区仍有其他架构任务的并行改动，不应整体暂存。CliRuntime.cs 只有 CurrentDescriptorAsync 异常传播变更属于本任务；PublicAPI.Unshipped.txt 只有 ExceptionProblem / IExceptionProblemMapper 条目属于本任务；本接续记录仅本节属于本任务。验收基于包含并行改动的当前工作树。

## 2026-11-19 站点 SEO 前台替代文本

支持当前主题实际输出的特色图、媒体库回退、动态绑定和附件图库。渲染依赖用于主动重算持久评分及数据库筛选索引。编辑器保留媒体加载的初始画布状态，未修改正文复用已保存评分。图片检查和分级沿用 Yoast SEO 28.9 的对照台账。

主管负责 SDK、提交后通知、渲染和存储接线，以及最终证据和 Git。Sol 中档子代理完成前台源码归集和编辑器刷新，Sol 高档子代理完成依赖勘察及真实主题回归。基线查证复用已有子代理和工具链。跨模块缓存修正、打包和两站验收由主管顺序执行。替代文本接口和媒体通知也同步到本地 `main` 的 4c88ab8，以旧主线真实单页场景验证。主线的正文分页、动态图库和数据库评分筛选依赖各自的宿主实现。

交付基座为 818df0b，包和隔离宿主均使用 1.0.0-preview.0.793。中文站 5675、英文站 5676。三处替代文本从问题值更新到描述性文本后，两个站点的 SEO 分数均从 69 变为 74，文章版本维持不变。测试先请求批量筛选，再验证评分接口、已打开编辑器和匿名前台 DOM。每站有 1440、390 和 320 px 的 15 张截图。证据、每项 TRX、包及校验信息都在 `artifacts/seo-rendered-alt/delivery/`。5518 与上一任务的测试站数据保持原状。

初轮五个本批媒体与区块缓存回归均修正并通过。额外启用的 macOS Chromium 旧候选套件中，媒体网格、快捷键等六个用例在纯 05e0ebb 基线复现，额外套件在后续无障碍用例超时后停止。Debug 和 Release 全量各发现 1,001 项，939 项通过，62 项条件跳过，0 失败。两配置的用例集合相同。汇总见 `delivery/verified-gates.json`，本功能的两站 Chrome 验收见 `delivery/visual/results.json`。数据库用例分场景隔离进程串行执行，MySQL 8.4 和 PostgreSQL 17 使用独立容器。外置 APFS 构建卷容量不足，编译使用现有工具链及内盘冻结副本。

## 2026-11-21 单篇编辑器记忆与受保护的经典正文

本批在 `codex/redirection`、基座 `6e479f9` 上完成 P-011 的后续。主管实现 SDK、插件事务、正文存储、REST 和编辑页接线。原探查代理复核修订和首存路径后编写双作者站点回归；另一代理准备隔离编译环境，浏览器代理验证新稿首次保存到经典正文转换。主管统一复核并验收。对照 WordPress Classic Editor 1.7.0 的打开时记忆，行为与源码链接见[经典编辑器台账](46-page-parity-audit.html#classic-editor-history)。

内置插件按内容保存共享的编辑器选择，新稿与内容在同一事务中写入。区块编辑器仅在其创建请求中标记来源，普通 REST 调用、导入及自动保存沿用各自语义。已有结构化正文的经典整页默认保护原树；手动转换在内容事务中保留原修订，无旧修订时补建。经典自动保存在数据库锁内核对版本，旧表单仍能按站点当前策略保存。单个经典区块保留原 ID 和属性。

共享开发容器挂载的 APFS 空余不足，本批编译及依赖临时放置于该容器的 `/classic-switch`，日志和截图导出到外置工作区 `artifacts/classic-editor-switch/`。隔离站通过 CLI 安装并使用随宿主交付的经典编辑器，程序集版本 `1.0.0-preview.0.822+6e479f9`。5518 的配置继续由站点管理员控制。

大正文路径复核后，编辑页复用已读取的文章，先解析编辑器选择，按需准备要显示的正文。仅无共享记录的非空旧稿需要看顶层区块与属性类型。Release 真程序集上，4 KiB 和 4 MiB 的单经典块、四段落文章各判断 1,280 次，四组执行线程新增托管分配都是 0 B。后台集成用例以 256 KiB 旧稿验证经典 HTML 完整回显，另一位作者切块后原作者再次打开仍采用共享选择。见[分配实测](../../artifacts/classic-editor-switch/performance/result.log)。

Debug、Release 均零警告、零错误。使用现有 MySQL 和 PostgreSQL 分配置串行完成全量，两种配置各发现 1,056 项，991 项通过，65 项按条件跳过，0 项失败。Release 全量期间追加大正文优化，最终程序集另行复跑全部后台测试（127 通过，1 条件跳过）、翻译提取和 Chromium。前端构建、类型检查、12 项针对性测试、CLI 与独立宿主均通过。为通过整解格式检查，整理了一个既有测试文件的两条 using 顺序。[本批门禁和截图](../../artifacts/classic-editor-switch/verified-gates.json)。
