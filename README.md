# NetPress

用 .NET 做一个 WordPress 式的高自由度 CMS：装主题换外观、装插件加功能，插件通过类型化钩子改变核心行为，内容类型、字段、分类、区块都能扩展，后台开箱可用。

完整技术方案见 [docs/index.html](docs/index.html)（在浏览器中打开）。当前进度见 [docs/plan/32-progress.html](docs/plan/32-progress.html)。

## 状态

阶段 2「核心骨架」进行中（第 3 周完成）：钩子表、核心 DbContext 与迁移、Shell 构建与原子切换、插件加载、内容存储（文章与页面）、固定链接路由与前端控制器。还没有模板与主题——`/` 仍是宿主的 Hello 页（会显示当前 Shell），其余路径由前端控制器按 slug 出页，用占位渲染器输出最简 HTML；第 4 周接 Liquid 主题与命令行。

## 快速开始

需要 .NET SDK 10.0.4xx（见 `global.json`）、Node 22+ 与 pnpm（仅前端）、Docker（仅 PostgreSQL 集成测试与容器镜像）。

```bash
dotnet build
```

```bash
dotnet test
```

```bash
dotnet run --project src/NetPress.Host
```

然后打开 <http://localhost:5080>。

完整本地环境（PostgreSQL、Redis、Mailpit 与 Aspire 仪表盘）：

```bash
dotnet run --project src/NetPress.AppHost
```

前端工作区：

```bash
cd client && pnpm install && pnpm build
```

验证 `dotnet new netpress-plugin` 模板能生成可编译的插件：

```bash
pwsh eng/verify-template.ps1
```

## 仓库结构

| 目录 | 内容 |
| --- | --- |
| `src/NetPress.Sdk*` | 插件 SDK：钩子键、注册表接口、清单模型、源生成器与分析器。插件只引用这里 |
| `src/NetPress.Kernel`、`src/NetPress.Data*` | 宿主核心（Shell、钩子调度、插件加载）与数据层（EF Core，PostgreSQL / SQLite） |
| `src/NetPress.{Content,Routing,Theming,Blocks,Identity,Media,Jobs,Api,Admin}` | 子系统，只通过 SDK 里的接口互相交流 |
| `src/NetPress.Host`、`src/NetPress.Cli` | 组合根：Web 宿主与命令行 |
| `src/NetPress.Testing` | 插件测试夹具，随 SDK 发布 |
| `modules/` | 内置模块，和第三方插件用同一套 SDK |
| `themes/` | 默认主题 Aurora 与主题开发模板 |
| `build/NetPress.Plugin.Sdk` | 插件用的 MSBuild SDK |
| `templates/` | `dotnet new` 模板：`netpress-plugin`、`netpress-theme` |
| `samples/` | 示例插件 |
| `client/` | 前端工作区（区块编辑器、编辑器 SDK、后台脚本） |
| `tests/` | 架构、单元、快照、集成测试 |
| `docs/` | 技术方案与实施日志 |

依赖方向由 `tests/NetPress.Architecture.Tests` 锁住：插件和内置模块只能引用 `NetPress.Sdk`（和 `NetPress.Sdk.Data`）。

## 许可证

[Apache-2.0](LICENSE)。
