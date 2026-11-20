# Total Cache

Total Cache 管理 NetPress 的匿名页面、共享对象、公开查询、REST 响应与模板片段。在「Total Cache → 常规设置」启用页面缓存，选择内存、磁盘、Redis 或 Memcached，设置 1 至 86400 秒的有效期。页面缓存默认关闭，有效期默认 3600 秒。首页和已发布的内容详情纳入缓存，可选公开归档。路径排除支持 `/exact` 和 `/path/*`，每站最多 64 条。目录规则也匹配目录本身。登录、带未登记 Cookie 或查询串的页面访问走正常渲染。

## 对象缓存

启用 Redis Cache 或 Memcached Cache 插件后，在「设置 → 缓存连接」选择服务，测试并启用连接。管理员只需为站点保存一次设定。只有一个公布的对象缓存提供方时，宿主自动选择它。多个提供方共存时，在各节点用相同的 `ObjectCache__Provider` 显式选择，Redis 对应 `core.redis`，Memcached 对应 `core.memcached`。「Total Cache → 对象缓存」显示共享后端、连通性和已登记的共享组。

共享对象的最长存活时间默认为 180 秒，可设为 1 至 86400 秒。实际存活时间取条目与站点设置的较短值。非持久组以 `所有者/组名` 标识，只在一次请求或后台任务内复用。关闭站点共享时，已配置后端的共享组也按请求复用。每个使用共享组的服务作用域读一次本站管理设置，后续对象操作复用这份快照。设置保存后，新请求从新分区读取。

仪表盘可单独清对象或清全部。清对象只切换本站在该后端的对象缓存版本，其他节点和第三方组在下一次读取时重新加载。清全部会切换对象、页面和公开读取的版本。共享后端不可连接时，共享对象读取回源。依赖该后端应答的清理返回 HTTP 503，恢复连接后可重试。管理配置使用 `total-cache:manage`，清理使用 `total-cache:purge`。

在「Total Cache → 对象缓存」可启用定时清理。默认关闭，初始设置为站点时间 00:00、每天一次。首次时刻按半小时选择，间隔可选每小时、每 12 小时、每天或每周。保存后可看到站点时区和下次清理时间。当天所选时刻已过时，首轮排到次日，此后按所选间隔执行。重复保存相同设置保留原排期。关闭定时清理或共享对象缓存会撤下待执行作业，重新启用会沿用保存的时刻与间隔。

同站至少一个节点启用宿主作业处理（`Jobs__Worker=true`）。通过 `netpress job list --type total-cache.object-purge` 可查看清理记录和下次作业。多节点共用同一轮，延迟或重试会合并已完成的清理。清理后第一次读取共享对象会回源，已预热的页面继续命中。后端暂不可用时，当前轮交给现有队列重试，下一轮保留原定节奏。

## 存储和清理

- 内存是每个宿主节点自身的默认存储。
- 磁盘默认从宿主数据目录的 `cache/pages/` 下创建 `netpress-output-v1`。`Caching__Pages__DiskPath` 可指定父目录。同机节点可配置同一个本地目录，由原子文件替换保证读到完整条目。写入时按间隔清理过期文件，目录大小目标为 128 MiB。
- Redis 由官方 Redis Cache 插件提供。在「设置 → 缓存连接 → Redis」保存并启用连接后，页面及公开读取等设置即可选择 Redis。
- Memcached 由官方 Memcached Cache 插件提供。在「设置 → 缓存连接 → Memcached」保存并启用连接后，页面及公开读取等设置即可选择 Memcached。启用插件后，已有的 `ConnectionStrings__memcached` 可作为部署默认值，后台保存的连接设置优先。同站各节点使用同一 `ObjectCache__Instance`。

公开内容发生提交或撤回，评论、术语、站点和主题等公开依赖变更时，站点输出版本作废。新版本的请求从源站渲染，同时同步进程内的对象缓存。运维作业和审计写入不改变公开版本。仪表盘的「清除页面缓存」通过 `total-cache:purge` 能力推进整个站点的版本。正常的配置保存使用 `total-cache:manage`。旧条目在存储后端故障期间仍会失去命中资格，物理回收可等待存储恢复或条目到期。

## 公开读取与分组

在「Total Cache → 常规设置」分别启用公开数据库读取、REST 响应与模板片段。三项默认关闭，共用所选存储和有效期，初始为 180 秒，可设为 1 至 86400 秒。

- **只读查询**。公开内容类型的已发布列表、提纲及对应的日期和祖先查询可复用结果。内容、分类等公开依赖提交后，下一次读取从数据库取得新版。事务、显式 `ContentQuery.NoCache`、带身份或命中查询路径排除规则的请求均可直接查源。插件可通过 `IPublicReadCache` 为自己的确定性查询提供含所有参数的专属键。任意 SQL、未登记的表和第三方数据源需由调用方明确选择并管理依赖。
- **请求分组**。可按 User-Agent、Referer 和公开 Cookie 设置有序规则。每类取首个匹配组，再把三类结果合成分区。组可选择绕过缓存。UA 和 Referer 使用不区分大小写的正则；Cookie 使用明确的名字或 `名字=值正则`，例如 `layout=compact|wide`。会影响输出的不同值应设到不同组。身份、预览和未经声明的 Cookie 访问回源。Referer 只作用于当前请求。
- **公开 REST**。核心内容列表与详情支持 GET 和 HEAD。第三方端点可用 ASP.NET Core 的 `OutputCacheAttribute` 显式指定 `PolicyName = "netpress.public"`。命中响应保留 ETag、分页及内容类型，`Cache-Status: NetPress-REST; hit` 表示复用了缓存。冷 HEAD 返回空正文，下一次 GET 仍会生成完整内容。草稿、授权端点、条件请求和私有响应由原端点处理。
- **模板片段**。在 Liquid 页面、partial 或区块模板中使用 `{% cache 'sidebar:recent' %}…{% endcache %}`。`sidebar` 为清理组，`recent` 为业务键。键可以来自表达式，需包含循环项等影响输出的局部输入；省略组时使用 `default`。组名支持小写字母、数字、点、下划线和连字符。含片段的页面可独立重渲染，其他片段继续命中。带本次请求的 nonce、CSRF 令牌或会修改渲染上下文的片段直接渲染。清理组版本与片段位于同一存储。使用 Memcached、Redis 或共享磁盘的站点，管理页按组清理后，另一个节点首次访问也会重算该组；进程内存的组清理作用于当前节点。

## 站点地图预热

部署配置 `TotalCache__Preload__Origin` 指向可匿名访问本站的可信 HTTP 或 HTTPS 源，例如 `http://127.0.0.1:5000`。每个承担作业的节点需要能够访问配置的源。站点地图的 `<loc>` 只用于提取站点主域的路径。若开启 `NetPress__Site__UrlFromRequest`，预热源须与站点主域的协议、主机和端口一致。安装并启用插件后，工作节点应开启宿主后台任务，预热使用相同的正常匿名 GET 入口。

在常规设置填写站内地图路径（默认 `/sitemap.xml`）和每批页面数（1 至 50，默认 20）。自动预热每小时触发。仪表盘可手工将发现任务入队，并查看发现任务状态。发现会读取普通 URL 列表及多级站点地图索引，将首页和合格的页面分批交给 Jobs。发现上限为 64 个地图、4 层子图、5000 个网址和单份 2 MiB XML。

`netpress job list --type total-cache.preload-batch` 可查看实际执行的批次，`netpress job retry <id>` 可重排失败任务。批次日志记录已确认命中与跳过的数量。前台匿名响应有 `Cache-Status: NetPress; hit` 时已从输出缓存读取。预热通过相同标记核验回填，存储故障由作业队列退避重试。

## 页面再生

在「Total Cache → 常规设置」启用页面缓存和页面再生。工作节点沿用 `TotalCache__Preload__Origin` 的本站 HTTP 地址，并启用 `Jobs__Worker=true`。再生延迟默认 60 秒，可设为 1 至 3600 秒。使用共享 Redis、Memcached 或同机共享磁盘时，两个节点可复用同一份页面；内存仍是各自的本地存储。

普通已发布内容的标题、正文和摘要编辑可保留上一版匿名页面，保留时间以旧条目原有的有效期为限。撤回、私密化、密码、固定链接和其他公开依赖提交后立即使用新版本。后台、预览、需要身份的请求沿用原来的实时权限检查。再生面向可重复访问的默认匿名分区。指定了请求组的其它变体按提交版本直接失效。

同网址活动任务由现有 Jobs 队列去重。页面再生界面可查看状态、提前处理和清理队列。清理队列只处理任务记录，清理页面缓存仍走原页面清理入口。后台暂时无法访问来源时记录失败并按队列策略重试。旧输出响应带有 `Cache-Status: NetPress; hit; detail=editorial-stale`，已再生页面回复 `NetPress; hit`。

## 数据库读副本

在每个宿主的部署环境保留 `ConnectionStrings__netpress` 指向主库，增加 `ConnectionStrings__netpressReplica` 指向同一个站点数据库的只读副本。支持 PostgreSQL 和 MySQL 的只读事务，SQLite 使用原有本地读取。数据安装、迁移、管理与写入使用主连接。建议为副本连接使用只读账号。可用 `Data__ReadReplicaTimeoutSeconds` 设置单次副本尝试预算，缺省为 1 秒。

匿名且显式声明公开已发布类型的内容查询可以使用已追平的副本。主库采样最新的已提交版本，副本在一个只读一致性快照中核对站点及同一版本，并在该快照完成查询。事务、同作用域经宿主 EF 写入后的读取、`ContentQuery.NoCache` 和登录请求使用主库。副本落后、断连或超出预算时直接回主库。共享查询缓存若已经命中，就直接复用结果。

页面再生和数据库读副本随插件及宿主免费提供。功能启用由本站管理员和部署配置控制。

## 资源精简、浏览器缓存和压缩

这三项免费开放，安装升级后按原样交付。可在「Total Cache → 代码压缩」和「Total Cache → 浏览器缓存」分别启用。

- **资源精简**。自动模式处理本页队列中由宿主管理的 CSS 和经典 JavaScript。手动模式选择已登记的资源句柄，两种模式均支持排除。保留资源的原始目录、依赖顺序和标签属性。外链、带完整性校验的链接、ES 模块和无法由解析器安全处理的资源保留原始字节。可另外启用 HTML 空白、内联样式和内联 JavaScript 精简。
- **精简失效**。精简链接的版本取决于来源字节、变换器版本和站点配置。重新部署资源后，新页面使用新链接；此前的派生链接在源站失效。派生结果可选用内存、磁盘、Redis 或 Memcached，打开 Redis 或 Memcached 的同站节点可共享。设置和手动清理更新站点世代，已缓存的页面随之重新生成链接。
- **浏览器缓存**。CSS/JS、HTML/XML 和媒体分别设置有效期、Expires、ETag、Last-Modified、gzip 和 Brotli。静态文件使用来源时间，公开动态文档在字节稳定时支持 ETag 条件读取。需要本次安全随机数的页面使用本次表示的标签。零秒表示客户端每次重新验证，整页输出缓存仍按自己的期限工作。
- **压缩**。可独立启用 gzip 和 Brotli。遵循客户端的 `Accept-Encoding` 及质量值，压缩字节在写出时生成。未压缩与压缩表示使用 `Vary: Accept-Encoding`，静态 Range 使用原始表示。私密响应、带身份或 Cookie 的文档、禁止转换的响应保留原发送规则。已压缩的图片、音视频和字体沿用原始编码。

## 本地图片交付

在「Total Cache → 媒体交付」分别启用 WebP、AVIF 和懒加载。图片类型、质量、存储和懒加载均由本站控制，各功能默认关闭。

- **格式转换**。本地媒体目录的静态 JPEG、PNG 保留原文件，首次按请求协商生成 WebP 或 AVIF。根据显式 `Accept` 质量选格式，平局优先 AVIF，`q=0` 禁止该格式。地址加 `?type=original` 可强制取原图。既有动画与无法编码的图片继续使用原件，编码失败的回源响应标记为 `no-store`。源字节、质量、设置和编码器版本参与派生缓存键。图片清理会更新站点世代。
- **懒加载**。保留首屏指定数量的图片为 eager，并尊重已有 eager、`fetchpriority="high"`、`no-lazy` 和自定义排除词。后续图片使用浏览器的 `loading="lazy"`。内联单图 `background-image` 可独立启用，在接近视口时加载，关闭 JavaScript 时仍可显示。主题样式表中的背景规则沿用原样。

## CDN 分发和清理

「Total Cache → CDN」接受独立的 HTTPS 静态分发域名，可分别选择主题、插件和本地媒体。回环 HTTP 地址可用于本机联调。保持源站路径及已有参数，加入站点交付版本后指向边缘。相对 CSS 图片和字体仍沿对应目录加载，主题的 `current` 地址遵循源站每次重新验证的要求。ES 模块与带完整性校验的标签保留原地址，页面、后台及私密响应走原有路径。边缘应保留查询串，并按 `Vary: Accept` 和 `Vary: Accept-Encoding` 区分表示。使用自定义 CSP 时，把 CDN 域加入相关资源指令。[Varnish 配置示例](examples/varnish.vcl)

部署侧用 `TotalCache__Cdn__PurgeEndpoint` 指定 Varnish 管理监听器的 HTTP(S) 根地址，用 `TotalCache__Cdn__PurgeToken` 注入共享访问令牌。示例需要配置 CDN 主机、源站、管理 ACL 与令牌。管理 API 使用站点配置的 CDN authority 作为 Host，发出带 Bearer 认证的 BAN。带路径时清除该路径的所有查询和编码变体，留空时清除该 CDN 主机的静态对象。仅在边缘返回成功后显示清理完成。

### 供应商连接

凭证由部署提供。在配置树 `TotalCache:Cdn:Sites:<站点规范域名>:Static:<供应商 ID>` 或 `TotalCache:Cdn:Sites:<站点规范域名>:FullSite:<供应商 ID>` 下增加连接项。每个连接的 `PublicBase` 是该分发对应的公开根地址。静态回源填写与后台一致的 CDN 域名。资源推送可以附加目录或容器路径。整站则填写站点设置里的规范地址。后台选择供应商、保存并测试连接。

| 模式 | ID | 连接参数 |
| --- | --- | --- |
| CloudFront 静态回源、整站 | `cf2`、`cloudfront` | `DistributionId`。用 AWS 凭证链，或提供 `AccessKey`、`SecretKey` 及可选 `SessionToken`。同一站点的其他别名可列入 `SiteAliases`。独立站点使用独立分发。 |
| Bunny 静态回源、整站 | `bunnycdn` | `PullZoneId`、`AccessKey`。使用为本站配置的 Pull Zone。精确清理带尾斜杠的路径，需要 Pull Zone 保留查询参数。 |
| Cloudflare 静态回源、整站 | `cloudflare` | `ZoneId`、`ApiToken`。令牌包含该 Zone 的读取及缓存清理权限。全量清理按已绑定的主机或前缀。 |
| Rackspace CDN 静态回源 | `rackspace_cdn` | `Username`、`ApiKey`、`ServiceId`，可选 `Region`。站点使用专用 CDN 服务。 |
| TransparentCDN 整站 | `transparentcdn` | `CompanyId`、`ClientId`、`ClientSecret`。已在服务端为规范域名启用站点。 |
| S3、兼容存储、CloudFront + S3 推送 | `s3`、`s3_compatible`、`cf` | `Bucket`、可选 `Region` 和 AWS 凭证。兼容存储设置 `Endpoint`、`ForcePathStyle`。`cf` 同时配置 CloudFront 的 `DistributionId`。 |
| Azure Blob 推送 | `azure`、`azuremi` | `AccountName`、`Container`。共享密钥使用 `AccountKey`。托管身份可配置 `ClientId`，省略时使用系统分配身份。 |
| Rackspace Cloud Files 推送 | `rscf` | `Username`、`ApiKey`、`Region`、`Container`。容器需要可供已配置的公开 CDN 回源。 |
| Google Drive 推送 | `google_drive` | `FolderId`、`ClientId`、`ClientSecret`、`RefreshToken`。公开地址由独立只读 HTTP 网关交付，网关以该目录为根保留文件路径和 MIME 类型。可用 [rclone serve http](https://rclone.org/commands/rclone_serve_http/) 提供站点资源目录。 |
| 自托管 FTP 推送 | `ftp` | `Host`、`Username`、`Password`，可选 `Port`、`Root`、`Encryption`。默认显式 FTPS，可设 `implicit` 或 `none`。公开 Web 根目录指向对应上传目录。 |

推送连接还需要 `SourceOrigin` 指向这个 NetPress 站点的源站监听地址。`KeyPrefix` 可选，公开地址需要映射到桶或服务器上的同一前缀。推送支持按类同步已注册的静态文件、媒体和相对 CSS 依赖，也可通过 API 提交具体文件。同步成功后才改写相应链接。需要按请求协商图片格式或按查询串变换的表示仍由源站提供。媒体上传、编辑、重新生成和删除自动同步，定期同步可用于主题和插件。`netpress job list --type total-cache.cdn-sync` 可查看作业。

### 整站边缘缓存

为选定服务配置规范站点域名，遵循源站缓存期限。边缘规则在缓存查找之前绕过携带 Cookie、Authorization、查询参数的请求，以及登录、后台、API、预览和其他私有路由。公开匿名主题文档由本站通过 `s-maxage` 声明共享有效期。边缘最短 TTL 应设为 0，并遵守 `private`、`no-store` 和 `Set-Cookie`。部署后用匿名、登录和撤回发布三个场景检查命中与失效。 [CloudFront 缓存策略](https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/cache-key-understand-cache-policy.html) · [Cloudflare Cookie 绕过](https://developers.cloudflare.com/cache/how-to/cache-rules/examples/bypass-cache-on-cookie/)

多节点源站统一设置 `Caching__TrackDatabaseWrites=true`（已启用宿主页面缓存写入追踪的部署沿用现有配置）。这样边缘清理后的请求回到任一节点，都能看到最新的发布状态。

后台区分服务已清理和已受理。CloudFront 进行中的任务、Cloudflare、Rackspace 和 TransparentCDN 受理后仍按其边缘传播时间生效。精确清理依赖服务的缓存键，请让静态域保留站点生成的版本，使用自定义缓存键或其他变体时可按站点全量清理。用于自动发布或清理的节点启用 `Jobs__Worker=true`。可用 `netpress job list --type total-cache.cdn-media-purge` 查看边缘清理重试状态。

插件依赖含 `IPublicImageVariantPolicy`、`IPublicPageCachePolicy` 和公开页面版本跟踪的宿主。SQLite、PostgreSQL 和 MySQL 站点应先完成宿主迁移。停用插件会暂停其作业，重新启用会读取此前保存的设置。原版 W3 Total Cache 2.11.0 对照见仓库的 `docs/plan/total-cache-reference.html`。
