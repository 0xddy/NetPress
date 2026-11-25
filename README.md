# NetPress

基于 .NET 10 的模块化 CMS：以强类型钩子（Hooks）、独立插件包与 Liquid 主题体系为核心，提供区块编辑器、管理后台、REST API、MCP 服务与命令行工具。

完整架构与设计文档见 [docs/index.html](docs/index.html)，开发与验收记录见 [docs/plan/32-progress.html](docs/plan/32-progress.html)。

## 核心特性

- **模块化内核与插件隔离**：内置模块（文章/页面、评论、经典编辑器、菜单、SEO、Feed、站点地图、搜索、Webhook、审计日志、通知、MCP）与第三方插件走同一套 `NetPress.Sdk` 契约与 `AssemblyLoadContext` 隔离机制，支持包签名、依赖审计、自建表迁移（`PluginDbContext`）、生命周期回调及不停服启停/升级/回滚。
- **区块编辑器与主题体系**：自研 ProseMirror 区块编辑器与 NP/UI 组件库；内置 `Twenty Twenty-Five` 默认主题（Liquid 模板、`theme.json` 全局样式与可编辑区域、样板与区块绑定）。
- **多域名模式（默认开启）**：单实例管理一个主域名，默认随请求 `Host` 输出前台页面 `site.url`、SEO 标签、站点地图、Feed 与公开站点 API，邮件、后台任务及 OAuth Issuer 保持主域名；可在后台「常规选项」随时切换。
- **三数据库支持**：统一支持 SQLite（默认零配置）、PostgreSQL 与 MySQL 8.4+，WXR 1.2 导入导出支持与 WordPress 互迁。
- **官方扩展插件**：提供原生 Pre-Shell 极速缓存与前端优化引擎（`TurboCache`）、深度 SEO 工具（`SeoTools`）、重定向管理（`Redirection`）、请求诊断（`QueryMonitor`）及 `Redis` / `Memcached` 分布式缓存适配器。

## 快速开始

环境要求：.NET SDK `10.0.402`（见 [global.json](global.json)）、Node `22+` 与 `pnpm`（前端构建）、Docker（可选，用于容器部署或三库集成测试）。

### 1. 构建并运行

> [!NOTE]
> 后台样式与区块编辑器静态资源由 `client/` 构建产出（不入库），执行 .NET 编译前须先构建前端；工作区内 `pnpm build` 需先于 `pnpm typecheck`。

```bash
pnpm --dir client install --frozen-lockfile
pnpm --dir client build
dotnet build -c Release
```

安装本地站点并启动宿主：

```bash
dotnet run --project src/NetPress.Cli -- install \
  --name "我的站点" --url http://localhost:5080 \
  --admin-user admin --admin-email admin@example.com --admin-password "请替换强密码"

dotnet run --project src/NetPress.Host
```

启动后访问：
- 前台首页：<http://localhost:5080/hello-world>
- 管理后台：<http://localhost:5080/admin>
- API 文档：<http://localhost:5080/api/docs>（OpenAPI：`/api/openapi/v1.json`）

也可使用 Aspire 编排本地依赖（PostgreSQL / Redis / Mailpit）运行完整开发环境：

```bash
dotnet run --project src/NetPress.AppHost
```

### 2. Docker 单容器部署

```bash
docker build -t netpress:local .
docker run -d --name netpress -p 8080:8080 -v netpress-data:/data netpress:local
```

若容器位于 Nginx / Caddy 等 HTTPS 反向代理之后，需在反向代理传递 `Host`、`X-Forwarded-Proto` 与 `X-Forwarded-For`，并为容器注入环境变量 `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`。

## 常用配置与 CLI

### 数据库配置

在宿主配置或环境变量指定 `Database:Provider`（`sqlite` / `postgresql` / `mysql`）与连接串 `ConnectionStrings:netpress`：

```json
{
  "Database": { "Provider": "postgresql" },
  "ConnectionStrings": {
    "netpress": "Host=db.example.com;Database=netpress;Username=netpress;Password=<由部署环境注入>"
  }
}
```

### 常用命令

```bash
# 插件与主题包管理
dotnet run --project src/NetPress.Cli -- plugin list
dotnet run --project src/NetPress.Cli -- plugin install ./my-plugin.nupkg --enable
dotnet run --project src/NetPress.Cli -- theme install ./my-theme.zip --activate

# WXR 导出与导入（WordPress 迁移）
dotnet run --project src/NetPress.Cli -- export --output ./site.xml
dotnet run --project src/NetPress.Cli -- import wxr ./site.xml --fetch-attachments

# 更新开发者参考文档与多语言原文模板
dotnet run --project src/NetPress.Cli -- docs reference
dotnet run --project src/NetPress.Cli -- i18n extract --output src/NetPress.Localization/Languages/netpress.pot
```

## 插件与主题开发

`NetPress.Sdk*` 与 `NetPress.Testing` 自 `1.0.0-preview.1` 起冻结公开 API 基线（`PublicAPI.Shipped.txt`），插件通过 `NetPress.Plugin.Sdk` 构建并通过 `ShellFixture` 进行全站集成测试：

```bash
dotnet new netpress-plugin -n Acme.Events
dotnet test Acme.Events/tests/Acme.Events.Tests
```

打包全部 NuGet 包并端到端验证 `dotnet new netpress-plugin` / `netpress-theme` 模板：

```bash
pwsh eng/verify-template.ps1
```

仓库内置多项示例位于 [samples/](samples/)（`HelloHooks`、`Events`、`EventReminders`、`Forms`、`Membership`、`ReadingTime`、`SeoEnhancements`、`TwentyTwentyFiveChild`）。

## 测试与验证

### 前端门禁

```bash
pnpm --dir client lint
pnpm --dir client build
pnpm --dir client typecheck
```

### .NET 测试（Microsoft.Testing.Platform）

所有后端编译启用 `TreatWarningsAsErrors=true` 与代码风格校验，测试统一输出至 `artifacts/`（不污染工作区根目录）：

```bash
dotnet format --verify-no-changes
dotnet build -c Release
dotnet test -c Release --no-build --max-parallel-test-modules 1 --report-trx --results-directory artifacts/test-results
```

| 环境变量 | 作用 | 默认行为 |
| --- | --- | --- |
| `NETPRESS_TEST_MYSQL` | 指定 MySQL 8.4 测试连接串（运行跨库场景与集成测试） | 未设置时 `Integration.Tests` 尝试 Testcontainers，其余跳过 |
| `NETPRESS_TEST_POSTGRES` | 指定 PostgreSQL 测试连接串（运行跨库场景与集成测试） | 未设置时 `Integration.Tests` 尝试 Testcontainers，其余跳过 |
| `NETPRESS_E2E=1` | 运行 `tests/NetPress.E2E.Tests` Chromium Playwright + axe 流程 | 默认跳过 |
| `NETPRESS_SKIP_DOCKER_TESTS=1` | 禁用 `Integration.Tests` 自动拉起 Testcontainers | 未设置时按 Docker 可用性自动探测 |

开发容器辅助脚本见 [eng/dev/README.md](eng/dev/README.md)，复用现有 MySQL / PostgreSQL 容器串行运行全量套件：

```bash
bash eng/dev/reuse.sh db-exec dotnet test -c Release --no-build --max-parallel-test-modules 1
```

## 仓库结构

| 目录 | 说明 |
| --- | --- |
| `src/NetPress.Sdk*` | 插件 SDK、数据契约、源生成器与分析器 |
| `src/NetPress.Kernel`、`src/NetPress.Data*` | 内核（Shell、钩子、包管线、ALC）与 SQLite / PostgreSQL / MySQL 数据层 |
| `src/NetPress.*` | 内容、路由、主题、区块、身份、媒体、任务、邮件、迁移、本地化、API、后台、`Host`、`Cli`、`Testing` |
| `modules/` | 随宿主分发的内置模块（与第三方插件共享同一套 SDK） |
| `plugins/` | 官方插件（`TurboCache`、`SeoTools`、`Redirection`、`QueryMonitor`、`RedisCache`、`MemcachedCache`） |
| `themes/`、`samples/` | 默认主题（`Twenty Twenty-Five` / `Starter`）与插件/子主题示例 |
| `build/`、`templates/` | 插件 MSBuild SDK（`NetPress.Plugin.Sdk`）与 `dotnet new` 模板 |
| `client/` | 前端工作区（`@netpress/editor`、`@netpress/editor-sdk`、`@netpress/npui`） |
| `tests/`、`docs/`、`eng/` | 7 个测试项目、技术设计/参考文档与工程脚本 |

## 许可证

[Apache-2.0](LICENSE)
