# NetPress 开发与验收规则

> 本文是仓库内开发与工程交付的唯一规则依据；用户对当前任务的明确要求优先。容器与数据库脚本见 [eng/dev/README.md](eng/dev/README.md)，最近批次与接续上下文见 [docs/plan/context-handoff.md](docs/plan/context-handoff.md)（阶段与分支状态一律以当前 Git 工作区为准）。

## 1. 工作区与主线纪律

- **统一在 `main` 主线工作**：开发、插件维护、审查与提交均在主仓共享工作区的 `main` 进行。开工先执行 `git branch --show-current`；若遗留在旧分支，核对未提交改动与差异后安全切回 `main`。
- **不新建开发分支**：构建、测试或打包需要隔离时，使用固定提交的源码副本（如 `bash eng/dev/reuse.sh sync`）或分离 HEAD 工作树。
- **保留并行改动与依赖顺序**：开工先核对现有未提交改动与本批依赖，保留其他会话已有的改动；用户要求等待或前置依赖未就绪时，按条件启动。
- **基座与插件同区整合**：插件需修改公共 SDK、内核或宿主时，在同一共享工作区整合验证最新基座；交付时注明基座提交与实站插件包版本。
- **需用户授权的高风险操作**：对外发布与外部服务调用、提交与推送、删除和不可逆操作，未经用户授权不执行。

## 2. 执行环境、容器与存储

**核心原则：尽量保持宿主机环境不变。** 构建、测试、数据库和参考站优先复用已有 Docker 容器与配置，不为单次任务在宿主机全局安装 SDK / 数据库或修改系统配置（已有轻量宿主工具可直接使用）。

| 资源 | 复用方式与定位思路 | 必须遵守的约束 |
| --- | --- | --- |
| 开发容器与预览站 | 优先复用已有开发容器与常驻本地预览站；仓库存在本地复用脚本（如 `eng/dev/reuse.sh`）时经脚本 `start / sync / site / stack` 管理，否则由 `docker ps -a` 识别当前容器、工作目录与端口 | 不在规则中写死本机容器名、工作目录或端口；开工先核对已有运行实例。隔离验证在同容器使用临时数据目录和独立空闲端口，验完停止；预览结束后保留既有常驻预览站运行。 |
| 共享数据库实例 | 复用已有 MySQL / PostgreSQL 容器实例，优先经复用脚本（如 `eng/dev/reuse.sh db-exec`）或动态读取已有容器连接信息注入 `NETPRESS_TEST_MYSQL` / `NETPRESS_TEST_POSTGRES` | 先通过 `docker ps -a` 与现有网络配置发现共享库实例，不写死本机容器名、主机或端口；测试夹具建唯一命名测试库并只清理本次创建的库，热数据留在 Docker 命名卷持续复用。**禁止**通过 Testcontainers 或 Compose 自动新建同类容器；仅在实例未初始化或验收明确要求独立实例时才新建。 |
| SQLite 临时站点 | 容器内本地临时目录（如 `/tmp`） | 测试完成后及时清理。 |
| 构建产物、缓存与报告 | 优先落外置存储或工作区 `artifacts/`、`tmp/`；需符号链接的构建副本与缓存优先复用支持符号链接的本地挂载目录（按实际挂载位置动态识别，不写死路径） | 正式编译产物、导出日志与测试报告保存至外置或工作区产物目录；按工具能力配置 `ArtifactsPath` 与结果目录。不擅自迁移 Docker 全局存储或清理共享镜像/缓存。 |
| 本地外部复核 CLI（如 GPT Codex CLI） | 按「环境变量（如 `CODEX_BIN`）→ `PATH`（`command -v`）→ 本机未入库缓存（如 `eng/dev/local-tools.env`）」顺序解析并用 `test -x` 直接校验；仅在未命中或失效时，按当前平台常见应用/包管理器安装目录定向探测。非交互复核使用只读沙盒与临时会话；若 shell 未设置代理变量而宿主机开启了系统代理，按当前操作系统机制动态读取并临时注入代理变量 | **禁止每次全盘 `find`**，也不在入库规则中写死本机绝对路径或代理端口。若已缓存路径失效，先明确提示用户原路径已失效并重新定向定位，找到有效新路径后自动回写更新本机缓存文件。仅在用户明确要求外部复核/调用时使用。 |

- **资源与并发保护**：资源紧张时先用 `docker stats --no-stream` 核对占用，串行运行构建与测试（`--max-parallel-test-modules 1`）；优先停本会话重型进程，核对其他会话占用后再清理已确认闲置的副本。
- **删除容器时同步清理专用卷**：删除开发/测试容器前先记录其挂载卷，删容器后显式删除仅属于该容器的专用卷（含命名卷，`docker rm -v` 不会删除命名卷），并确认容器与卷均已移除。共享卷、共享站点、共享数据库与明确保留的数据不随单个容器删除。
- 受平台或工具限制无法遵循上述策略时，先说明限制与实际写入位置，选对宿主机影响最小的方案。

## 3. 代码与架构契约

### C#、SDK 与架构

- **注释、提交与编译**：使用简体中文 XML 注释与简体中文提交信息；`TreatWarningsAsErrors=true`，Release 构建零警告；遵循 `.editorconfig` 与 `dotnet format`。`NetPress.Sdk*` 与 `NetPress.Testing` 强制开启 `CS1591`。
- **禁用 API（`RS0030`，清单见 [build/BannedSymbols.txt](build/BannedSymbols.txt)）**：
  - 时间一律使用 `TimeProvider`（禁止 `DateTime`/`DateTimeOffset` 的 `Now`、`UtcNow`、`Today`）。
  - 异步一律使用 `await` / `Task.Delay` / `TimeProvider`（禁止 `Task.Result`、`Task.Wait`、`GetAwaiter()`、`Thread.Sleep`）。
  - 插件程序集只能由内核 `AssemblyLoadContext` 加载（禁止 `Assembly.LoadFrom`/`LoadFile`/`Load(byte[])`）。
- **源生成 JSON**：DTO 属性使用 `set`。
- **依赖方向**：子系统之间只经 SDK 交流，内置模块与插件只引用 `NetPress.Sdk`、`NetPress.Sdk.Data` 与 `.Contracts`；由 `tests/NetPress.Architecture.Tests` 自动把关。
- **公开 API 基线**：改动 `NetPress.Sdk`、`NetPress.Sdk.Data` 或 `NetPress.Testing` 公开成员时，必须同步对应项目的 `PublicAPI.Unshipped.txt`（可用 `dotnet format analyzers <项目文件> --diagnostics RS0016` 辅助登记）。
- **多语言与生成参考**：
  - 界面文案源语言为简体中文，禁止在代码中写死未本地化的中文；改文案后执行 `netpress i18n extract` 更新 `netpress.pot` 并补齐 `src/NetPress.Localization/Languages/netpress-en-US.po`（`LocalizationTests` 会校验）。
  - 改动 SDK 钩子或 XML 注释后执行 `netpress docs reference` 同步 `docs/reference/`。
- **插件开发与 WordPress 移植**：优先复用现有 SDK，公共钩子表达通用宿主行为，业务与供应商细节留在插件内部（见 [公共钩子设计](docs/design/14-hooks.html#public-hook-design)、[插件开发标准](docs/design/15-plugins.html#plugin-development-standard)）。从 WordPress 复刻或移植插件按 [WordPress 插件复刻与移植手册](docs/guide/wordpress-plugin-porting.md) 执行勘察、台账与验收。
- **官方插件市场与独立发布强约束（`plugins/marketplace.json`）**：
  - **单一事实来源**：`plugins/` 下全部非契约插件必须在 [plugins/marketplace.json](plugins/marketplace.json) 中登记 `channel`（`marketplace` 或 `internal-dev`）与 `bundled` 标记，并同步生成 [plugins/Marketplace.Versions.g.props](plugins/Marketplace.Versions.g.props)（`python3 build/marketplace/marketplace.py sync-props`）；由 MSBuild（`NP2001`/`NP2002`/`NP2003`）与 `MarketplaceCatalogTests` 强制把关。
  - **版本与宿主隔离**：`marketplace` 插件使用独立语义化版本（仅改 `plugins/marketplace.json` 后 `sync-props` 或直接 `bump`），禁止脱离台账在 `.csproj` / `plugin.json` 硬编码不一致版本；外部传入宿主版本统一使用 `-p:NetPressHostVersion=...`（禁止用全局 `MinVerVersionOverride` 覆写受管插件）。涉及宿主新 SDK/UI 能力时，必须同步提升对应插件 `plugin.json` 的 `requires.netpress`。
  - **一句话检查与发布标准流程**：当用户要求「检查哪些插件需要发版」或「发布插件新版本到应用市场」时，必须先运行 `python3 build/marketplace/marketplace.py status [--online]` 依据确定性输入指纹（含插件源码、契约、引用的中央包版本与公共打包规则）输出精确清单（严禁凭记忆猜插件）；经用户确认后执行 `bump` → 容器内干净 `build + pack` 与 `build/marketplace/marketplace.py audit` → 经用户明确授权后提交 `main` 并推送无斜线、非 `v` 前缀的附注发布标签（如 `marketplace-YYYY.MM.DD.N`）触发两阶段 GitHub 发布流水线。
- **多域名与站点 URL 契约（主题与插件）**：系统默认开启「多域名模式：跟随请求 Host」（`GeneralSettings.UrlFromRequest = true`，可在后台常规设置切换，见 [20-crosscutting.html](docs/design/20-crosscutting.html)）：
  - **主题与前端区块**：站内导航、Logo、站点标题与静态资源链接优先输出相对路径（如 `/`、`/_themes/*`、`/media/*`）；需要绝对基址时在模板使用 `site.url`，禁止硬编码数据库主域名。
  - **插件与模块公开输出**（前台页面、SEO / `canonical` / `og:url`、Sitemap、Feed、公开站点 API）：必须使用 `ISiteInfo.Current.ForPublic()`、`PublicUrl` 或 `PublicAbsolute(path)`；缓存含绝对 URL 的公开输出时，必须实时读取 `ISiteInfo.Current.UrlFromRequest`（禁止构造时一次性缓存）并按协议 + Host（`Scheme://Host`）隔离缓存键，避免跨域名串缓存。
  - **内部与无请求场景**：OAuth Issuer、域名别名重定向目标、账号邮件、后台任务、WXR 迁移与后台主域名设置表单继续读取 `ISiteInfo.Current.Url`（数据库主域名 `PrimaryUrl`），防止 Host 头注入或重定向死循环。
- **外部缓存弹性与工程边界（Redis / 页面与对象缓存）**：遵循「业务热路径 Fail-Open + 熔断快退、可观测通道 Fail-Loud、显式管理操作 Fail-Fast」（见 [21-object-cache.html](docs/design/21-object-cache.html)）：
  - **异常隔离与强语义禁区**：外部缓存适配器须递归解包 `AggregateException` 与底层厂商异常，统一包装为 `CacheStoreUnavailableException`（`IOException`）；单外部存储故障不得令已提交写请求返回 500 或阻断 L0 `IFastPageCache` 失效。分布式锁、限流、验证码/Session 等强语义依赖**禁止**套用纯缓存的 Fail-Open 降级。
  - **强暴露与显式操作**：通过 `ISiteHealthContributor` 将故障暴露至 `/health`（`Degraded` / HTTP 200）、站点健康、诊断 API 与管理员告警，并配边沿 + 节流 `LogError` 与 `Meter` 指标；主动「测试连接 / 手动清缓存」须经 `ICacheStoreHealthProbe` 实时探测并 Fail-Fast，常规设置保存保持容错以便切回 `memory`。已启用但未被选中的外部缓存连接也会主动探测，不可达时上报 `Degraded`，运维应修复后端或停用闲置连接。
  - **恢复防陈旧与多节点/淘汰边界**：断联期间失效持久化记录脏版本，恢复时做 O(1) 条件代际轮转（禁止 `FLUSHDB`/`SCAN`）。多节点基于数据库 `Revision` + 3–5 秒后台轮询实现秒级最终一致（毫秒级强一致需另行叠加 Pub/Sub）；换代后旧页面键随 TTL 过期，旧对象版本键依赖 Redis `maxmemory-policy`（生产建议 `allkeys-lru`）。
  - **严格模式边界（`Caching:Redis:StrictMode`，默认 `false`）**：仅用于测试/预发环境排查显式失效与 `GroupedObjectCache` 问题；因 .NET 10 `HybridCache` 内部会吞掉部分 L2 `Get/Set` 异常且生产钩子默认 `Isolate`，**生产环境必须保持默认的 Fail-Open + 强暴露模式**。

### 前端、后台 UI 与编辑器（`client/`、`plugins/`）

- **优先复用 NetPress 组件与样式（NPUI）**：无特殊定制要求时，后台页面、内置模块与插件界面一律优先复用 NetPress 现有 NPUI 组件结构、类名与设计变量（`client/npui/src/`，如 `.np-admin-page`、`.np-admin-stack`、`.np-tabs.np-tabs--line`、`.np-card`、`.np-kpi-grid`/`.np-kpi`、`.np-card-actions`、`.np-option-cards`/`.np-option-card`、`.np-settings`、`.np-field`、`.np-check`、`.np-switch`、`.np-btn`、`.np-savebar`、`.np-dialog`、`.np-table`、`.np-badge`、`.np-inline-alert` 及 `--npa-*` token）；禁止直接输出未套 NPUI 样式的裸原生控件（如裸 `<input type="checkbox">`、无样式 `<button>`/`<select>`/`<input>`），插件自定义 CSS 仅用于局部布局补充。
- **后台插件/工具页统一间距与扩展契约（以 TurboCache 为基准）**：
  - 页面容器使用 `.np-admin-page`（最大宽度 `60rem` / `960px`，网格间距 `16px` / `var(--npa-sp-4)`）；状态提示容器挂 `.np-admin-status`（空时自动隐藏不占位）。
  - 标签栏使用 `.np-tabs.np-tabs--line`（底留 `16px` + 网格间距 `16px` = Tabs 到首张卡片固定 `32px`）；卡片与卡片间距固定 `16px`；4 列指标概览使用 `.np-kpi-grid` + `.np-kpi`，指标区下方的操作按钮行使用 `.np-card-actions`（卡片正文 `12px` + 顶部 `16px` = `28px`）。
  - 多档预设/模式选择卡片使用 `.np-option-cards` + `<button type="button" class="np-option-card" aria-pressed="...">`，禁止给多行卡片强套 `.np-btn` 或自造缺失焦点环的按钮卡片。
  - 若插件面板确需跨前后台自包含样式（如 `QueryMonitor`）或定制复合交互控件，应优先用 `var(--npa-*, 回退值)` 映射后台配色、补齐 `cursor: pointer` / `:focus-visible` / 禁用态 `cursor: default`，并在组件或面板根元素标注 `data-np-ui="custom"` 或 `data-np-ui="standalone"`（与 `Web Monitor` 探针契约对齐）。
- 工作区使用 `pnpm`（包含 `@netpress/editor-sdk`、`@netpress/editor`、`@netpress/npui`）。
- **构建顺序**：`pnpm --dir client build` 必须先于 `pnpm --dir client typecheck`（`@netpress/npui` 依赖 `@netpress/editor-sdk/dist`），且必须先于 `dotnet build`（前端产出静态资源供 .NET 嵌入/托管）。
- **编辑器推进原则**：改动 `client/editor` 先对照 WordPress 参考站对应页面，复刻已有功能的界面、文案与交互；缺少能力时先补能力再补 UI，不添加无功能支撑的空入口。

### 测试克制原则

- **一个站点一条场景**：后端新测试严格遵循「一个站点一条场景」，优先扩展现有综合场景测试，**禁止**按方法粒度堆砌碎片单测、重复边界用例、冗余 HTML 快照或纯样式/文案镜像测试。
- **测试项目分工**（共 7 个项目）：
  - `NetPress.Architecture.Tests`：依赖方向、打包、项目目录与本地化门禁；
  - `NetPress.Kernel.Tests`：钩子、插件、包管线、多语言与 Shell 生命周期；
  - `NetPress.Content.Tests`：内容、模块、主题、WXR 与插件核心场景；
  - `NetPress.Admin.Tests`：安装向导与后台核心页面；
  - `NetPress.Cli.Tests`：命令行核心流程；
  - `NetPress.Integration.Tests`：SQLite / MySQL / PostgreSQL 三库集成；
  - `NetPress.E2E.Tests`：Playwright 真实宿主主流程（默认门控跳过，设 `NETPRESS_E2E=1` 开启）。
- **前端测试策略**：`client/` 不维护 Vitest 单元测试，质量由 `lint`（ESLint + Stylelint）+ `build` + `typecheck` 及必要的 Playwright E2E 保障。

## 4. 推进流程与验证门禁

### 常规流程

```text
探查定位 → 确定范围与契约 → 实施与开发期验证
  → 冻结源码 → 完整门禁与冒烟 → 更新接续记录并按授权提交
```

### 大模块巡检与批量整改

- 面对整模块对齐、大规模巡检或移植整改时，先完成全模块集中巡检并入账（逐项记录原生行为、本站差异、复现证据、影响范围与验收条件，分开记录已确认差异与待核实项）。发现期只修采集设施，不边查边改产品代码，不反复跑完整门禁；已有有效证据直接复用。
- 清单逐行有结论后冻结范围，按共同根因与依赖分批施工；新增基础设施必须直接服务于当前批次验收。
- 核销台账时严格沿用原始问题编号与关闭条件，分开统计「已验收 / 已实现待验 / 未实现 / 有意差异 / 排除」，不得篡改原编号定义，也不以提交数或局部检查通过替代整批闭合。
- 续接任务先读对应台账当前阶段与 [项目接续记录](docs/plan/context-handoff.md)，避免重扫整轮历史。

### 分层验证门禁

- **开发期（迭代中）**：仅运行受影响范围的编译、类型/风格检查与定向场景测试，不在每次小改动后重复全量门禁。
- **完整交付门禁（冻结源码及打包输入后，对同一版本执行）**：
  1. **前端**（涉及 `client/` 时，在开发容器工作目录内）：
     `CI=true pnpm --dir client install --frozen-lockfile`（按需）→ `pnpm --dir client lint` → `pnpm --dir client build` → `pnpm --dir client typecheck`。
  2. **格式与编译**：`dotnet format --verify-no-changes --no-restore` 与 `dotnet build -c Release --no-restore`（零警告零错误）。
  3. **后端测试**：通过 `bash eng/dev/reuse.sh db-exec dotnet test -c Release --no-build --max-parallel-test-modules 1` 覆盖三库集成与全部常规套件；重大交付/基座批次同时验证 Debug 配置，涉及前后台交互主流程时开启 `NETPRESS_E2E=1` 验证 Chromium 流程。
  4. **打包与冒烟**（涉及 CLI / 宿主 / SDK / 插件发布时）：执行 `dotnet pack -c Release`、模板验证（`./build/verify-template.ps1`）及命令行与真实宿主冒烟。
  5. 若门禁发现产品问题，集中返修后复跑失败与受影响项并记录最终冻结版本结果；纯截图/采集问题仅补采。

### 收尾与接续记录

- 验收后统一更新台账并按用户授权提交。
- 重要交付在对应台账或 [docs/plan/context-handoff.md](docs/plan/context-handoff.md) 中简明记录：用户约束、完成项、验证证据、提交与工作区状态、遗留及下一步。
