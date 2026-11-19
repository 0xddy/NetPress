# Redirection for NetPress

参照 [Redirection 5.10.1](https://cn.wordpress.org/plugins/redirection/) 的功能与工作流程独立实现，使用 NetPress 标准后台、权限、PO 翻译、任务队列和插件数据库。PHP、WordPress 样式及源码不随插件分发。

实现范围与验收证据见 [复刻台账](../../docs/plan/redirection-port.html)，[保留差异及原因](../../docs/plan/redirection-port.html#remaining-differences) 单独列出平台边界和增强行为。提供重定向、分组、站点、日志、404、导入、导出、选项和支持九页；内置简体中文与英文，其他语言可沿用 NetPress PO 翻译机制扩展。

## 构建与安装

在包含本批 SDK 改动的 NetPress 仓库根目录执行：

```sh
dotnet build NetPress.slnx -c Release
dotnet pack plugins/Redirection/NetPress.Plugins.Redirection.csproj -c Release --no-build -o artifacts/packages
dotnet artifacts/bin/NetPress.Cli/release/netpress.dll plugin install <插件包.nupkg> --enable
```

安装后在「工具 → 重定向」完成初次设置。已启用的本地开发包需要先执行 `plugin disable netpress.redirection`，再安装新包并加 `--enable`，以明确切换站点绑定版本；仅重复安装不会切换已经启用的旧版本。自定义站点数据目录使用 CLI 的全局 `--data-directory <目录>` 参数。停用使用 `plugin disable netpress.redirection`；停用后执行 `plugin uninstall netpress.redirection` 保留数据，明确添加 `--delete-data` 才删除插件表、迁移历史与排队任务。再次安装会恢复保留的规则。

启用后，插件列表中的「设置」快捷入口直接打开 Redirection 的「选项」页，与 WordPress 一致。拥有设置权限时显示，停用后隐藏。模块页通过 SDK 的 `AdminModulePage.IsPluginSettings` 声明该入口，其他第三方插件也可使用；未声明时继续沿用已有的声明式设置表单。

插件自建表支持 SQLite、MySQL 和 PostgreSQL；不要求 WordPress 数据库。所有规则写入、导入和设置均使用宿主权限、CSRF 与标准错误边界，后台采用 np-* 标准样式。

## 扩展接口

插件 ID 为 `netpress.redirection`。自定义条件通过导出的 `NetPress.Plugins.Redirection.Contracts` 程序集注册 `RedirectionHooks.Condition.For(name)`，输入包含规则 ID、当前 HTTP 请求与条件值，返回布尔值。默认不匹配。

## 管理 API 契约

路径前缀 `/api/netpress.redirection/v1`；JSON 为 camelCase，DTO 形状以 `Models.cs` 为准。写请求沿用宿主 CSRF 与能力校验；更新规则、分组和设置须带读取时的 `version`，冲突返回 409。失败使用宿主 Problem Details、`code`、`traceId`、`fieldErrors`，界面保留输入，不自动重试写请求。

| 方法与路径 | 输入 | 输出 / 能力 |
| --- | --- | --- |
| GET `/bootstrap` | 无 | `{ settings, groups, contentTypes:[{name,label}], version, schemaVersion }`；任一插件能力 |
| GET `/rules` | `TableQuery` 查询参数 | `TablePage<RedirectRule>`；view |
| GET `/rules/{id}` | 无 | `RedirectRule`；view |
| POST `/rules` | `RedirectRule` | 新规则；edit |
| PUT `/rules/{id}` | `RedirectRule` | 更新后规则；edit |
| POST `/rules/bulk` | `BulkRequest`，action=delete/enable/disable/reset/move/duplicate | `{ affected }`；edit |
| GET `/groups` | `TableQuery` | `TablePage<RedirectGroup>`；任一插件能力 |
| POST `/groups` | `RedirectGroup` | 新分组；edit |
| PUT `/groups/{id}` | `RedirectGroup` | 更新后分组；edit |
| POST `/groups/bulk` | `BulkRequest`，action=delete/enable/disable | `{ affected }`；edit；删除组同时删除规则，保留历史日志 |
| GET `/logs/{kind}` | kind=redirect/404，`TableQuery` | `TablePage<RedirectLog>`；logs；groupBy=url/agent/ip 或空 |
| POST `/logs/{kind}/bulk` | action=delete/ignore/redirect/block；可传完整 rule、deleteLogs | `{ affected }`；logs；创建规则另需 edit，删除另需 logs-delete；保存规则与所选日志清理原子提交；block 仅支持按 IP 分组的 404 日志 |
| GET `/settings` | 无 | `RedirectionSettings`；settings |
| PUT `/settings` | 完整 `RedirectionSettings` | 更新后设置；settings；setupComplete=true 完成引导 |
| GET `/rss-link` | 无 | `{ url, token }`；logs；首次创建随机令牌 |
| POST `/rss-link` | 空对象 | 轮换令牌后的 `{ url, token }`；settings |
| PUT `/rss-link` | `{ token }`；16–64 位 ASCII 字母、数字、下划线或短横线 | `{ url, token }`；settings；空值生成随机令牌 |
| GET `/rss` | token；可选 kind=redirect/404 | 默认订阅已启用原生规则的活动；另提供事件订阅，最多 100 条 |
| POST `/import/preview` | `ImportRequest` | `ImportReport`；import；不写数据 |
| POST `/import` | 与预览相同的 `ImportRequest` | `ImportReport`；import；原子提交 |
| POST `/export/preview` | `ExportRequest` | `ExportFile` 文本预览；export；日志另需 logs，settings 分区另需 settings |
| POST `/export` | `ExportRequest` | 文件下载；同上 |
| GET `/diagnostics` | 无 | 实际迁移、规则/分组引用、统计及候选 IP 头；view；数据库不可读时 healthy=false、统计为 null |
| POST `/diagnostics/ping` | 空对象 | `{ ok:true }`；view；检查实际 POST 连接 |
| POST `/check` | `CheckRequest`，mode=simulate/http，可传 expectedCode/expectedTarget/expectedRuleId | 首次结果、逐跳 chain、loop/truncated、预期比较；view；simulate 使用当前用户，http 匿名 GET/HEAD 并返回实际 finalCode/redirectBy/error |
| POST `/maintenance` | 空对象 | `{ queued:true }`；settings；排队清理日志及校准内容 URL |
| GET `/suggest` | search | `[{id,title,url}]`；view；仅公开已发布内容 |

`TableQuery`：page/pageSize/search/searchBy/searchExact/sort/descending/groupId/ruleId/enabled/code/groupBy/from/to，以及规则的 regex/match/action/lastAccess、规则和分组的 module、日志的 method/redirectBy；pageSize 1–200。`lastAccess` 为 never/month/year，月份与年份使用日历边界。日志 searchBy 另支持 domain/redirectBy；searchExact=true 时对空值也精确匹配。`sort` 支持 id/url/title/position/hits/lastAccess（规则）、id/name/position（分组）、id/createdAt/url/agent/ip/count（日志）。日期使用 UTC ISO 8601。列表、全部匹配项批量操作与导出使用相同筛选范围。

规则的 `match` 为 url/login/role/referrer/agent/cookie/ip/server/header/custom/page/language，`action` 为 url/random/pass/error/nothing，`query` 为 exact/exactorder/ignore/pass；exactorder 比较原始查询内容及顺序。绝对源 URL 保留外域约束；目标支持公开已发布内容 ID。`condition.name` 为 Cookie/请求头/自定义过滤器名；`condition.value` 为角色或能力、IP/CIDR 列表、语言列表或匹配值。`page` 表示仅 404；有条件的规则使用 target/unmatchedTarget 两个分支，空目标表示该分支不接管。

导入格式 json/csv/apache/redirects；导出另支持 nginx。分区 redirects/groups/logs/errors_404/settings。JSON 默认保留文件内分组和模块，可显式指定目标分组；无已知分区的 JSON 会被拒绝。重复策略 new/ignore/update；duplicateMatch=source 按 URL+regex 判重，definition 使用更严格的条件身份。预览包含最多 20 条样本及分组、两类日志的分项数量。JSON 设置只覆盖文件中实际存在的字段。日志按 URL、IP 或浏览器分组时，表格导出为键和请求数的 JSON/CSV 汇总；普通日志导出可通过 columns 按显示列选择，独立完整备份仍保留每条请求及域名、来源与 IP 精度。汇总文件不是完整备份，不能作为日志导入。转换器实现 `Transfer.IRedirectionTransfer`，必须无数据库及网络副作用，不能自行更改 DTO 或 API 契约。

按 IP 或浏览器分组的 404 日志可以创建相应条件的全路径规则；按 IP 分组还支持返回 403。404 创建表单支持完整条件、动作、状态码和分组；可选择在同一事务中清理本次选择或筛选范围的日志。已知匿名化 IP 转为 IPv4 /24 或 IPv6 /64 网段，界面要求确认作用范围。旧日志未记录匿名化精度时须手动检查后创建 IP 规则，不根据地址尾部猜测精度。

## 界面契约

模块 `/admin/redirection` 及 groups/site/log/404s/import/export/options/support 子路径共用 `wwwroot/admin/redirection.js`；默认导出 `mount(el,ctx)` 并返回 `unmount()`。外壳已经提供本地化页面标题。只在挂载点内操作 DOM，使用原生 np-* 表格、按钮、表单、通知样式与共享 `@netpress/editor-sdk` 翻译/错误解析。九页布局对照本机参考截图；不提供未实现的入口。

UI 支持 source/target 自动补全、内联编辑、扩展条件、批量选择与导出、表格列选择与显示预设、各页搜索筛选分页、导入预览与警告确认、导出分区预览、初次设置引导、站点响应头预设、日志详情和规则创建、支持诊断。列表查询可通过 URL 恢复，浏览器前进/后退保留筛选；切换列与显示预设保留正在编辑的草稿。规则行提供检查跳转入口，日志可定位对应规则或精确下钻请求；手机宽度使用可展开的标准表格行。中文与英文资源放 `languages/netpress.redirection-{locale}.po`；普通 JS 文件的 PO 引用也会发送到客户端。

## 平台差异

管理/API/登录/预览与静态资源由宿主管线处理。插件规则和站点规则作用于公开前台；插件内部重写保持原身份，并限制重写深度。Apache/Nginx 规则以文件导出交给部署者，不写宿主配置文件。数据库升级、停用和删除数据使用 NetPress 插件生命周期；自动任务使用原生队列与 REST，PHP 回调和 WP-CLI 命令分别由强类型钩子及原生接口替代。

原版 JSON 备份可导入，原版正则使用 PCRE、本站使用 .NET 正则；不兼容表达式和文本格式无法表达的条件会明确报错或列入预览警告。没有对应 WordPress 数据源的「其他插件数据库导入」入口不显示。完整 JSON 备份保留公开设置，RSS 私密令牌与认证头不导出。

关联路径可指定 `feed`、`amp` 等后缀；留空且启用时扩展为所有后代路径。启用回收站监测后，为已删除内容生成停用的 301 规则，等待管理员设置目标后启用；恢复内容时清理相应监测规则。内容 URL 变更通过提交事务中的持久化任务与即时钩子处理，并由定期校准补偿；手工编辑的规则不会被后台监测覆盖。

外部透传只读取公共 HTTP(S) 目标，端口限于 80/443；不转发本站 Cookie 或认证头，DNS 解析与连接地址绑定，限制 20 秒、2 MiB 和八次跳转。内部重写最多八层，保留当前用户身份与内容访问权限。

选项提供默认正则、多 IP 来源顺序和可信代理；常用响应头有类型化编辑，复杂 CSP 保留原值编辑。RSS 令牌可手动设置或轮换，不进入备份。支持页保留规则模拟并新增真实匿名 HTTP 检查；本机仅访问当前站点监听端口，远端使用公网 HTTP(S) 80/443，最多 20 秒和八跳，不转发登录凭据。
