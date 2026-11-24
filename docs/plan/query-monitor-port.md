# Query Monitor 4.1.1 移植对照

上游基线为 John Blackbourn 发布的免费插件 Query Monitor 4.1.1，Git 标签对应提交 `e53a8172c8e24da8c44ebe0fde864b71ea3bb90a`。WordPress.org 发行包 SHA-256 为 `d62c6ddb98479df7ac5cd8d111de6f967565aa149c54688fa5482dd3edc8d788`。发行包声明 WordPress ≥ 6.3、PHP ≥ 7.4，许可证 GPL v2 或更高。证据坐标均相对于该标签根目录。界面与文案证据来自发行包内的编译资源和插件目录截图。NetPress 采用独立实现和宿主视觉。[4.1.1 源码](https://github.com/johnbillion/query-monitor/tree/4.1.1) · [4.1.1 发行包](https://downloads.wordpress.org/plugin/query-monitor.4.1.1.zip) · [插件说明、截图和变更日志](https://wordpress.org/plugins/query-monitor/) · [官方文档](https://querymonitor.com/)

隔离参考站实际使用 WordPress 7.1.3、PHP 8.3.36、MariaDB 11.4。取样文章的管理员前台显示 32 条 SQL。已核对 1440 px 桌面与 390 px 移动面板、匿名页面、带管理员会话及 nonce 的 REST 请求，以及签发和清除调试 Cookie。原版截图与脱敏响应已保存在[参考站实测记录](../../artifacts/query-monitor/wordpress/README.md)。

## 诊断界面与采集

| 编号及用户任务 | 原版入口和证据 | NetPress 验收步骤与预期 | 状态 |
| --- | --- | --- | --- |
| QM-01 打开当前请求诊断 | `dispatchers/Html.php::action_admin_bar_menu`、`before_output`、`is_active` 在前后台工具栏提供摘要和面板菜单，主题页脚触发后注入 `QueryMonitorData`。`assets/build/query-monitor.js` 负责切换、关闭、定位、拖动高度、停靠方向及浏览器偏好。4.1.1 恢复窄屏工具栏。 | 在管理员前台及后台打开一条真实请求，核对计数、详情、关闭与返回焦点。以 390 和 320 px 及键盘重复打开、切换、筛选与关闭，操作后页面可继续导航。逐项登记停靠、缩放和偏好的取舍。 | 已实现前台页脚抽屉、后台管理栏深链接和工具页。支持拖拽停靠底、左、右三边以及拖动调整宽高。停靠和尺寸也可通过键盘调整，偏好按浏览器保存。窄屏使用底部抽屉。 |
| QM-02 概览与时间线 | `collectors/overview.php::process_timing`、`process` 汇总请求分段、耗时、峰值内存、数据库及缓存。`dispatchers/Html.php::before_output` 注册 Timeline，`assets/build/query-monitor.js` 汇合事件、按类别显示或隐藏并定位条目。 | 触发一个可控请求，确认总耗时覆盖事件区间，SQL 次数及累计耗时与详情一致。点时间线里的 SQL/HTTP 条目可定位数据行或看到等价细节，类别筛选和空状态可复现。分别写出无峰值内存或未采集阶段的可见行为。 | 已实现认证后采集时段、SQL 总数/耗时及可跳转事件行的时间线。详情显示请求期间的托管堆采样峰值、起止值和分配量估算，范围为同一 .NET 进程。页脚和响应头给出各自生成时刻的数据。 |
| QM-03 SQL 明细与异常 | `wp-content/db.php`、`classes/DB.php`、`collectors/db_queries.php::process` 汇总 SQL、调用者、归属组件、耗时、行数及错误，缺 drop-in 时保留部分信息并提示。`QM_DB_EXPENSIVE` 控制慢查询阈值，默认 0.05 秒。`output/html/db_queries.php` 与编译资源提供按类型、组件和调用者筛选，以及数据库错误、慢查询及非 SELECT 子视图。 | 同次请求触发读写 SQL、阈值上下的 SQL 和一条受控失败，确认类型、范围、组件、调用者、排序和状态均可核对。比较基础提供程序与另一已支持提供程序。记录脱敏后展示的字段和实际阈值语义。 | 已实现 EF Core 关系型命令成功/失败、脱敏形状、毫秒、类型和来源，慢阈值固定为 50ms。钩子内归因到处理器，其他命令采用可识别的 NetPress 调用帧，缺少调用帧时显示 DbContext。直接 ADO.NET 通过 SDK 诊断执行入口计数和归因，可按 SQL 来源筛选。查询返回行数及任意调用栈暂未覆盖。 |
| QM-04 SQL 聚合与重复 | `collectors/db_{callers,components,dupes}.php` 共享 `collectors/db_queries.php` 的数据。`output/html/db_{callers,components,dupes}.php` 生成查询者、组件和重复组入口，原版按 SQL 字符串识别重复。 | 执行两次相同命令，再执行不同命令，核对次数和累计耗时。NetPress 按请求内加钥的命令文本指纹判断重复；绑定值不参与，显示文本截断或遮蔽相同也不会合并。 | 已实现按命令指纹识别重复、按组件和调用者汇总。相同命令使用不同绑定值也会计为重复；超过 65,536 字符的命令跳过指纹计算。使用 SQL 筛选时总计对应当前筛选结果。 |
| QM-05 出站 HTTP | `collectors/http.php::{filter_http_request_args,filter_pre_http_request,action_http_api_debug,process,guzzle_middleware}` 采集 WordPress HTTP API 与可接入的 Guzzle 调用。面板显示方法、URL、状态、调用者、组件、超时和耗时，分别标记短路、无响应或错误。 | 对本地受控服务发成功、失败、超时及取消请求，再触发一条宿主可观察的短路。核对耗时、状态、归属、是否实际出网及原请求行为，记录已接入的 HTTP 客户端范围。 | 已实现 System.Net.Http 的实际出站活动，仅保留方法、主机、状态、时间和可确定的来源。应用直接返回的模拟响应、原始 URL/载荷及 WordPress 客户端专用短路事件不在此来源内。 |
| QM-06 PHP 错误及运行时异常 | `collectors/php_errors.php` 接管 PHP 错误和 shutdown 的 fatal 信息，分级分组并保留调用堆栈和组件。4.1.1 继续调用原错误处理器，fatal 继续交 PHP 写日志。`output/html/php_errors.php` 转成警告和错误面板。 | 用受控异常和重复警告核对错误路径、日志链路、聚合次数和提示。错误请求保持宿主正常错误响应，清单写出 .NET 可见级别与脱敏后的堆栈范围。 | 已实现宿主错误边界观测到的异常类型和函数，以及钩子处理失败标记。仍使用原有错误页与日志路径。未接入所有 ILogger 消息、进程终止事件或完整堆栈。 |
| QM-07 不当用法及弃用 | `collectors/doing_it_wrong.php::set_up` 消费 WordPress `doing_it_wrong_run` 和 deprecated 函数、构造、文件、参数、钩子、类事件，显示版本、替代项和调用路径。 | 若宿主有等价运行时事件，用一个已知弃用入口验证真实来源与建议。登记缺少等价事件的 PHP 分支，确认普通错误不会被标为弃用。 | 平台差异。NetPress 的编译期弃用诊断由 .NET 编译器给出，目前无等价运行时弃用通知源。 |
| QM-08 日志、断言与计时 | `classes/QM.php`、`collectors/logger.php::set_up` 支持 `qm/{level}`、`qm/assert`、`qm/log`。`collectors/timing.php::set_up` 接收 `qm/start`、`qm/stop`、`qm/lap`，可查看耗时、调用者和组件。 | 触发一个带上下文的日志、失败断言和含分段的工作，验证级别、标签、时间与请求相符。登记 NetPress 现有或新增采集入口，检查跨请求时不会串入别人的日志。 | 已实现插件可选的 ActivitySource 时间段、标记和错误状态。开发者显式标记操作，不自动摘录业务日志正文。 |
| QM-09 钩子及过滤器 | `collectors/hooks.php::process` 对照执行过的 actions、filters、优先级、回调和组件。各采集器可汇总 `Hooks in Use`。`QM_HIDE_CORE_ACTIONS`、`QM_SHOW_ALL_HOOKS`、`QM_HIDE_SELF` 影响范围。 | 为同一宿主钩子注册两个不同优先级处理器并触发一次，核对出现条件、顺序和组件。区分注册快照与已执行事件，核对默认噪声策略。 | 已实现实际调用的钩子名、组件、处理器、耗时及失败标记；无处理器的空调度和静态注册顺序可另查内置诊断。 |
| QM-10 块、模板和模板部件 | `collectors/block_editor.php::{filter_render_block_context,filter_render_block_data,filter_render_block}` 采集块名、嵌套、属性、上下文、回调和时间。`collectors/theme.php` 采集真实匹配模板、层级、已加载或缺失部件、body class 及可用的 Timber/Twig 数据。 | 渲染含嵌套块和模板部件的页面，核对渲染来源、选中模板、回退与事件耗时。未采集的块属性、类、部件解析及 Timber 适配逐项登记。 | 已实现已知区块的渲染时间（含子块）、提供组件和属性名，已选模板、候选顺序及经过 render.region 的区域。模板文件内部任意 Liquid include、缺失部件及区块原始属性值暂未展开。 |
| QM-11 路由、条件及后台上下文 | `collectors/request.php::process` 给出匹配及可能匹配的重写、查询变量、被查询对象、用户及多站点上下文。`collectors/conditionals.php::process` 显示真假条件，`collectors/admin.php::process` 提供后台屏幕和列表上下文。 | 分别请求单篇、列表、搜索、404 与后台页面，核对实际端点、参数、身份和路由区分。原版重写、条件函数、列表屏幕粒度与 NetPress 功能差异分别记录。 | 已实现路由类型、常用条件、分页、主查询与次查询摘要、后台和 API 端点名。重写规则和 PHP 条件函数采用宿主等价项。 |
| QM-12 请求与响应数据 | `collectors/raw_request.php::process` 读取方法、URL、IP、查询串、请求头和响应状态及头。`output/html/headers.php` 提供 Request Data。 | 请求带普通测试头及模拟凭据头，核对状态、可展示的头、查询及路径。验收权限、脱敏及长度上限，确认凭据和 Cookie 值未进入任何可读诊断。 | 已实现请求方法与路径、HTTP 协议、状态及请求编号。请求正文、查询字符串、Cookies 和任意原始请求/响应头不进入历史。 |
| QM-13 资源依赖 | `collectors/assets_{scripts,styles}.php`、`classes/Collector_Assets.php` 从 WordPress 队列解析脚本/样式、位置、来源、版本、依赖/被依赖和缺失依赖。4.1.0 起可显示文件大小。 | 在主题和后台插入具有依赖关系的已知资源，确认类型、来源、加载状态和可观测的依赖信息。测缺项及无资源分支，登记宿主资源契约覆盖到的字段。 | 已实现前台队列和登记的依赖、缺失依赖标记、类型和提供插件。该清单描述排队及依赖，未测量浏览器下载字节、实际加载时间或内联脚本正文。 |
| QM-14 缓存与临时条目 | `collectors/cache.php::process` 记录对象缓存命中率、命中和未命中以及持久缓存/字节码缓存状态。`collectors/transients.php::setted_transient` 记录站点或博客 transient 的键、值、期限、调用者，亦进入时间线。 | 在隔离站点触发缓存命中、未命中和过期写入。核对实际能观察到的操作、计数及期限，检查无统计来源的状态和缓存键/值敏感数据处理。 | 已实现内置 MemoryObjectCache 的 hit/miss 和耗时。缓存键、值与各替换后端的内部事件、PHP OPcache 及 transient 写入不在本版。 |
| QM-15 语言与环境 | `collectors/languages.php` 跟踪站点/用户语言和每个域加载的翻译文件。`collectors/environment.php::process` 展示 PHP、数据库、WordPress、服务器版本、配置及扩展。 | 切换 `en-US`/`zh-CN` 并请求页面，核对真实文化环境、.NET、数据库提供程序和可报告的服务器字段。证据中标出能否追踪各翻译源，以及无数据时的呈现。 | 已实现运行时版本、SDK、Shell、主题、启用插件、语言和采集到的 EF 提供程序。未提供逐文件翻译加载、完整服务器配置或连接串。 |
| QM-16 能力与多站点诊断 | `collectors/caps.php::{enabled,filter_user_has_cap,filter_map_meta_cap}` 展示能力校验、结果、用户、参数及调用者，由 `QM_ENABLE_CAPS_PANEL` 显式开启。`collectors/multisite.php::action_switch_blog` 在网络站点记录切换与恢复。 | 用相同权限规则走允许与拒绝分支，核对事件状态和默认配置。租户 A/B 运行隔离场景，验证诊断不能跨租户查询，单独记录是否支持观察租户上下文切换。 | 已实现 ICapabilityChecker 的能力名称与允许/拒绝结果，启用诊断请求时生效；Shell 独占采集器、会话与历史。WordPress 进程内多站点切换无宿主等价入口。 |

## 输出方式、权限与生命周期

| 编号及用户任务 | 原版入口和证据 | NetPress 验收步骤与预期 | 状态 |
| --- | --- | --- | --- |
| QM-17 诊断查看授权、保密和缓存 | `classes/QueryMonitor.php::filter_user_has_cap` 单站为 `manage_options` 提供 `view_query_monitor` 默认值，保留显式能力，多站点默认网络超级管理员。`classes/Dispatcher.php::{init,user_can_view}` 抑制公开缓存，未经授权停止采集，已清除登录 cookie 的重新认证请求不沿用旧登录态。 | 分别用管理员、低权限和匿名请求前台、后台、诊断 API。同 URL 交叉请求和猜测已有请求 ID，检查响应和缓存中无他人诊断。前台诊断资源与数据输出均应经过查看规则。 | 已实现 query-monitor:view 能力、请求所有者及调试会话校验，以及 private, no-store 响应。认证、账户及静态资源路径排除。 |
| QM-18 匿名前台复现 | `dispatchers/Html.php::{ajax_on,ajax_off,secure_cookie}` 提供面板内签发/清除操作，使用 nonce，签发需查看能力，cookie 有效期两天、HttpOnly，在 HTTPS 条件成立时 Secure。`classes/Dispatcher.php::verify_cookie` 再验签并查询原用户能力。 | 如果纳入，依序测签发、退出登录后查看、撤权、过期、篡改、错误 nonce、清除。若保持宿主授权访问，确认无签发入口且登出后立即无诊断。 | 已实现 48 小时、HttpOnly 的显式浏览器授权；签发和撤销使用后台登录及宿主防伪机制，读取时复核账户和能力。凭据只用于读取同会话诊断，Shell 重建提前失效。 |
| QM-19 Ajax 与 REST | `dispatchers/AJAX.php::dispatch`、`dispatchers/REST.php::filter_rest_post_dispatch` 经授权在可写响应头时输出 `X-QM-*` 概览和 PHP 错误。`dispatchers/REST_Envelope.php` 为授权的 WordPress `_envelope` 补充 `qm`，从 `output/raw/` 汇入缓存、条件、SQL、HTTP、日志和 transient 数据。 | 对照授权、匿名、低权限及响应已启动分支，记录宿主 API 采用诊断头、独立查询入口或其他方式。核对业务响应、内容类型与状态，确认公开 JSON 无诊断。 | 已实现 X-QM-Request-Id、SQL 计数/耗时及已用时间响应头。API 请求的完整诊断经独立授权端点读取，现有 API 响应体保持宿主协议。 |
| QM-20 重定向与错误输出 | `collectors/redirects.php` 记录目标和调用链。`dispatchers/Redirect.php::filter_wp_redirect` 通过 `output/headers/redirects.php` 发调用栈。`dispatchers/WP_Die.php` 只向有权限者输出 `wp_die` 轨迹，PHP fatal 另走相应格式。 | 分别触发已授权的 3xx、失败响应和相同匿名请求。确认目标、状态、调用来源以及正文均保持宿主语义，私密诊断只出现在授权入口。记录与宿主异常处理中间件的差异。 | 已实现授权重定向响应的请求编号、状态和无查询串目标，关联本次已记录钩子；错误走宿主异常边界。未复制 PHP 调用栈响应头。 |
| QM-21 安装、停用和按请求退出 | `query-monitor.php` 注册启停与 WP-CLI，`classes/Activation.php` 有条件地链接/删除自己的 `wp-content/db.php`，`classes/CLI.php::enable` 拒绝覆盖外部 drop-in。`qm/cease` 触发 `classes/QueryMonitor.php::action_cease`，停采集、丢弃当次资料并关闭输出。`classes/Collectors.php::request_supported` 排除特定预览、iframe、站点编辑器及临时登录。 | 通过宿主安装包启用、停用、重新启用，在各阶段检测前台、后台、API 和请求相互隔离。长任务或排除入口如有宿主等价机制，验证既有条目处理及同次请求后续行为。 | 使用标准插件包与启停命令，Shell 释放时退订全局 .NET 监听。无需数据库 drop-in。尚无供第三方在单个请求中途丢弃所有记录的 qm/cease 等价控制。 |
| QM-22 管理设置与扩展 | `assets/build/query-monitor.js` Settings 的外观、耗时单位、编辑器、鉴权 cookie、Help 和浏览器偏好，`output/Html.php::{get_file_link_format,get_file_path_map}` 支持堆栈转编辑器链接。`classes/QueryMonitor.php` 对接角色插件，`collectors/debug_bar.php` 与 `output/html/debug_bar.php` 对接 Debug Bar 扩展，`qm/collectors`、`qm/dispatchers`、`qm/outputter/*` 可扩展。 | 在独立浏览器配置中设置后刷新，逐项记录支持的设置、清理方式和缺项。支持编辑器链接时验证合法路径及未知编辑器。支持宿主扩展时用测试插件登记一个来源并验证卸载。 | 已实现系统明暗主题、中英界面和原生 ActivitySource 扩展入口；未实现 PHP 文件编辑器跳转、Debug Bar 第三方 UI 或完整外观偏好。 |
| QM-23 数据留存与故障隔离 | 官方隐私声明为本地请求诊断，无持久化和第三方传输。4.1.1 修复无效 UTF-8 导致的面板渲染失败。 | 对授权诊断注入无效字符、长值和 HTML 样式字符串，验证面板可渲染、内容以文本呈现且列表有界。记录 NetPress 请求级快照的容量、保留期和宿主退出后的行为。检查超限及过期时反馈。 | 已实现每 Shell 最近 32 条，请求详情限 10 分钟，后台定时清理。各类别 256 项、总数 1,024 项，额外事件计入省略数；SQL 总数和累计时间继续统计。 |

## 平台差异与定点补证

- WordPress 的 PHP `wpdb`/`db.php`、WP-CLI 链接命令、PHP 错误处理器、`wp_die`、PHP 字节码、MO 文件、Debug Bar、Timber、原版权限编辑插件及 WordPress 网络站点接口依附原平台。NetPress 侧按用户任务核对等价的宿主信息与实际接入边界。停用和卸载以 NetPress 插件生命周期验证。上游未声明需迁入诊断数据，诊断 cookie、浏览器偏好和上游 API 契约按各自条目确认本批范围。
- 台账中的 NetPress 栏给出验收目标，逐行核销时填入决定、实际契约/实现位置及运行证据。重点补证 SQL 来源、SSR 区块、出站 HTTP、缓存、权限和日志的覆盖条件，另登记认证前后、响应已启动、请求过期和站点隔离的实测。缺失采集结果须能区分未发生与未接入。
- 原版已有普通前台、移动/桌面、匿名、REST 与 Cookie 实测。经典主题条件、缺失 drop-in、REST envelope、PHP fatal 与 HTTP 短路分支目前采用 4.1.1 源码证据。最终包在 NetPress 上按仓库门禁与真实宿主检查同一冻结版本。[插件移植手册](../guide/wordpress-plugin-porting.md) · [仓库验收规则](../../AGENTS.md)

## NetPress 入口与开发者接入

安装本批宿主及其插件包后启用 `netpress.query-monitor`。管理员打开普通前台页面，在右下角展开 **Query Monitor**，或在后台 **工具 → Query Monitor** 查看同一 Shell 中自己的近期请求。后台管理栏可直接打开当前页面的请求。API 的 `X-QM-Request-Id` 可用于读取 `GET /api/netpress.query-monitor/v1/requests/{id}`。时间单位为毫秒。历史存在处理该请求的进程上，多实例部署应保持同一节点访问。匿名复现从后台显式启用调试会话，完成后可在同处撤销。

扩展可以在自己的代码中创建名为 `NetPress.QueryMonitor` 的标准 .NET `ActivitySource`。对实际工作使用 `StartActivity("操作名称")`、`AddEvent(new ActivityEvent("阶段名称"))` 与 `SetStatus(ActivityStatusCode.Error)`。面板显示操作名称、标记和耗时，适合性能计时与断言；名称应使用固定的开发者标签。原始标签、异常正文和请求参数不会复制到历史。SQL 通过 EF Core 的关系型诊断源及 SDK 的直接命令入口采集。调用归属取当前钩子处理器，钩子之外选择发起命令时的 NetPress 调用帧。

直接执行 `DbCommand` 的宿主和扩展可以使用 `NetPress.Diagnostics.DbCommandDiagnostics` 中的 `ExecuteObservedNonQuery`、`ExecuteObservedScalar` 和 `ExecuteObservedReader` 及其异步重载。命令的连接、事务、读取行为、返回值和异常仍由提供者处理。读取器命令计时到读取器返回，后续流式读取不在该时段。插件对进程内诊断事件应用同一 SQL 脱敏规则，EF Core 命令继续由自身诊断源提供。直接命令采集需要部署包含该 SDK 契约的宿主。

内存监控在已授权请求的起止点取样，每个 Shell 在有活动诊断请求时每 25 毫秒共享一次托管堆采样。峰值和分配量反映请求时段内的进程，可能包含并行请求与后台任务。短暂峰值可能落在两次采样之间。

新增的宿主观测入口为 `RequestHooks.Authenticated`、`AdminHooks.Toolbar` 和各子系统的 ActivitySource。原有 `RequestHooks.Starting` 仅在公开前台执行，缺少后台和 API 的认证后阶段；现有 Shell 快照仅有累计处理器统计，无法把一次 SQL 归到正在运行的回调。宿主负责提供阶段、当前处理器与实际运行结果；权限、留存、脱敏、界面和 SQL 聚合由插件维护。未安装插件且无其他订阅者时，额外认证中间件不会挂载，ActivitySource 也不创建活动实例。

## 安装与验收记录

当前包为 `netpress.query-monitor.1.0.0-preview.0.772.nupkg`。插件和公开钩子已通过 `7ac2ea6` 合入 `codex/redirection`。本地宿主另外采用 `a334640`，其中包含站点已启用的 Redirection 所需的内容提交与异常映射接口。插件清单的最低宿主版本为 `1.0.0-preview.0.769`，并行开发分支还需包含 Query Monitor 的钩子。CLI 可校验包摘要并启用插件。

```sh
netpress --data-directory "$SITE_DATA" plugin install "$PACKAGE_PATH" --enable \
  --sha256 37121111e2358688f2ea1e1bf4c25d410c10ae4820c96a57abed2e03637910fc
```

本批由主会话实现并接线 SDK、宿主观测、权限、留存与 API。独立工作覆盖原版 4.1.1 源码/实站、采集器、界面与场景测试，以及外置 APFS 的隔离构建和冒烟站。首次移植使用 Query Monitor 专属站点验收。包通过 Release 独立构建（零警告、零错误），已核对清单、DLL 和包内两份静态资源。原版 32 条查询是参考站该次取样的实测数量，NetPress 的任意页面无需重现同一条数。

**首次移植验收（0.769）。** CLI 校验初版包摘要、安装并启用后，Chrome 在 1440 和 320 像素视口通过 10 组检查。管理员首页的请求详情列出 15 条 SQL，与同一快照的总数一致，并记录资源、区块、缓存、钩子、路由和模板。页脚数字在渲染时取样，详情在请求结束后结算。后台工具页、管理栏当前请求链接、时间线定位、SQL 筛选与汇总均可操作。未登录浏览器读列表或详情均得 401。单独签发的 48 小时调试 Cookie 只可读取本会话的前台详情，撤销后原浏览器再次读取返回 401。本地验收输出位于 `artifacts/query-monitor/netpress/`，内含 `smoke-results.json`、`desktop-admin.png` 和 `mobile-guest.png`。

实站另用 CLI 停用、重新启用插件。Shell 切换后菜单、管理栏链接、页脚和四个响应头随状态消失、恢复；重新启用后新报告返回 200，先前报告返回 404，历史列表也已清空。记录见同目录 `lifecycle.json`。

**定向集成测试。** Release 的 Kestrel/SQLite 场景通过。它在真实前台钩子内执行两次含私密字面量的查询和一次失败查询，检查脱敏、重复命令指纹、调用插件归属和失败标记；还检查前台与 API 能按编号对应、跨管理员读取返回 404、普通账户无入口，以及停用后的页面和 API 行为。

**仓库回归。** Debug 和 Release 整解构建均为零警告、零错误，`dotnet format --verify-no-changes` 通过。按每个程序集的最终 TRX 去重汇总，两种配置各覆盖 8 个程序集、1,001 个用例，其中 938 通过、63 跳过、0 失败。跳过项为仓库默认关闭的 59 个全站浏览器用例、3 个性能基准和需要外部 S3 的 1 个测试。上面的 Query Monitor 实站浏览器检查另行执行。

回归中补齐了架构测试目录及翻译模板中的源码行号。架构项目最终 73 项通过，CLI 项目 15 项通过。共享 MySQL 的迁移锁被其他任务持续占用，数据库回归改用两套专用 MySQL，内容模块按配置串行执行，另覆盖 PostgreSQL 和 SQLite。最后从 `ce5c297` 加上本批改动单独检出，Release 插件、SDK、宿主和集成测试再次编译通过，独立 Kestrel 场景通过，重新提取的翻译模板与提交内容逐字节一致。

## 0.771–0.772 视觉复核

| 页面或状态 | 修正与验收 |
| --- | --- |
| 筛选控件 | 保留原生下拉菜单和键盘操作。箭头锚定各自控件，尾部预留 32 像素。切到非 SQL 类别会清除并隐藏 SQL 专属条件。 |
| 后台工具页 | 宽屏显示请求列表、选中状态和可滚动的明细表。窄屏可以收起请求列表，事件按带列名的卡片排列。长路径、SQL、组件和调用者可展开阅读。限定名可在点号后换行，复制保留完整标识符。 |
| 前台抽屉 | 底部通栏显示，滚动内容时标题和关闭按钮保持可见。按 Escape 后焦点回到触发按钮。管理员可直达同一请求的后台详情。 |
| 时间线、汇总与状态 | 各轨道的起点和宽度一致。筛选保留折叠状态，时间线条目可以定位对应的明细。覆盖加载、无记录、筛选无结果、拒绝、过期和网络错误重试。 |

独立浏览器夹具覆盖 320、390、768、1440 像素和明暗主题，143 项检查通过，保存 39 张截图。16 个布局均确认 `GetAsync` 字符在同一行。完整结果、截图及复跑入口位于本地 `artifacts/query-monitor/visual-audit/`。

本地 NetPress 主线已在 `46d6064` 合入两项公共钩子、宿主观测、内容事务参与者和异常映射器。该提交基于原有 `main` 单独验证，采用旧主线自己的认证与事务接口。Debug、Release 整解均为零警告、零错误，各运行 700 项（661 通过、39 按条件跳过、0 失败）。跳过项为 31 个浏览器 E2E、5 个需要新建 PostgreSQL 容器的用例和 3 个基准测试。主线 CLI 安装、宿主首页和健康检查均通过。

本地 TT5 站点已在原容器 `netpress-tt5-dev-1` 的 5518 端口启用本版。CLI 确认 Query Monitor 和原有的 Redirection 0.762 同时启用。首次加载 0.771 后，使用 CLI 将插件热更新至 0.772，宿主进程持续运行。切换前后的站点、账号、2 条内容、1 条重定向规则和 2 个分组记录逐项相同，SQLite 完整性检查通过。首页与健康端点返回 200，未登录访问诊断列表返回 401。重复运行 `bash eng/dev/reuse.sh site` 会沿用同一宿主进程。

登录现有管理员会话，在 390 和 320 像素的前台打开抽屉，选中 SQL 筛选并从页内链接打开同一快照。在 1680 像素后台，0.772 的一次首页请求返回 200，记录 20 条 SQL，用时合计 3.18 ms。已展开长查询，并确认调用者 `SettingStore.GetAsync` 能在点号后换行。实站截图见本地 `artifacts/query-monitor/visual-audit/live-5518/`。


插件交付版本与上述主线分别通过回归。在 `a334640` 宿主代码加上 0.772 插件和 `c86ffa5` 架构检查修正的冻结输入上，Debug、Release 整解构建均为零警告、零错误，各测试 987 项，925 通过、62 按条件跳过、0 失败；格式检查通过。跳过覆盖默认关闭的浏览器场景、性能基准及外部 S3。
