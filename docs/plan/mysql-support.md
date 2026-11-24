# MySQL 8.4 支持实施记录

用户于 2026-11-17 确认：使用官方 MySql.EntityFrameworkCore，保留 SQLite 与 PostgreSQL，运行真实 MySQL 集成测试。构建、测试均使用 Docker。用户于 2026-11-18 调整：数据库使用 Docker 本地专用命名卷，开发期间复用容器；删除容器时一并删除其专用卷。构建、测试报告、导出日志和缓存仍放外置硬盘。

## 冻结范围

- [x] 官方 MySQL 8.4 提供者、独立核心迁移、宿主 / CLI 接线与架构依赖检查。
- [x] 原生 JSON、大文本、UTC datetime(6)、utf8mb4 大小写敏感比较、JSON 默认值。
- [x] 主题活动代数的条件唯一性，删除后可重装。
- [x] 正文 JSON 搜索、日期时区聚合、评论定位与递归祖先查询。
- [x] 自动保存行锁、跨实例锁、事务内内容 ID 预留、唯一约束识别。
- [x] 事务提交后跨连接缓存版本，覆盖 EF、直接 SQL 和插件表写入。
- [x] 插件中立迁移的 JSON / 文本 / 时间 / 自增及共享程序集。
- [x] 真实 MySQL 场景、SQLite / PostgreSQL 回归、Release 零警告构建、Debug / Release 测试、格式检查和 CLI / 宿主冒烟。
- [x] 部署要求、测试命令、已验证范围及接续记录。

## 已确认依据

前轮验证使用 EF Core 10.0.13 + MySql.EntityFrameworkCore 10.0.12，在现有 Docker 开发环境成功加载 34 个实体并生成 SQL。确认 TEXT 默认值、过滤索引丢失、日期函数与插件自增缺失；正文搜索、评论定位、行锁、ID 预留与缓存需要提供者适配。

完成分支：`codex/mysql-84`。既有 `docs/plan/33-collaboration.html` 的工作区改动保持原状。执行目录为外置 APFS 镜像内 `/Volumes/NetPress-Mac/docker-tt5`（容器 `/lab`），主仓产品代码在 `/Volumes/TOSHIBA/Projects/NetPress` 编辑。

## 实现与插件契约

- `DatabaseDialect` 通过 DbContext 选项绑定 SQLite、PostgreSQL、MySQL 方言，统一正文 JSON 搜索、日期投影、递归 SQL、行锁及 LIKE 字面量转义。
- 钩子仍由业务服务调度，兼容层不发业务通知。三库共用 `HookContractAssertions` 验证 Normalize/Saving/Saved/StatusChanged/Published/RevisionCreated/Deleted 的顺序、批量提交后的跨作用域可见性、否决回滚、旧版本冲突与删除。
- 插件迁移经 `IPluginDatabase.MigrateAsync` 调用提供者初始化。新增接口方法有默认实现，原有配置签名保留。MySQL 为插件 DbContext 模型中的表安装事务内缓存版本触发器；模型之外的手写表需由插件管理缓存失效。
- `PluginColumnTypes.AddIdentity` 保留 CreateTable 中整数列的类型、位宽和符号，覆盖既有 long 主键以及 int 自增主键与外键。插件自行编写的数据库专属 SQL、迁移和 LINQ 表达式仍需在目标数据库验证。
- MySQL 使用应用 TZDB 区间进行日期聚合，无需导入服务端时区表；日期边界的 NULL 传播与年/月整数分桶已验证。正文搜索使用 JSON_TABLE 直接连接并去重，避免实测 8.4.13 的相关 EXISTS 在空正文混排时返回错误结果。媒体前缀集合展开成参数化 OR，避开官方 EF 驱动不兼容的内联 VALUES 语法。

## 最终验收（2026-11-18）

全部应用构建、测试及数据库运行在 Docker 中。正式编译产物、测试报告、日志和依赖缓存保存在外置 APFS 工作目录。测试环境的 SQLite 临时站点使用容器本地 `TMPDIR=/tmp/netpress-mysql-84`。

证据根目录：`/Volumes/NetPress-Mac/docker-tt5/mysql-84`；汇总为 `verification.json`。本批提交快照与构建副本的 68 个代码/项目文件已逐个核对 SHA-256 一致。验收结束时并行架构任务将额外补丁同步回工作区，这些未暂存改动保留，未纳入本批提交或本批验证结论。

| 检查 | 结果 | 证据（相对证据根目录） |
| --- | --- | --- |
| 完整 Release 构建 | 0 警告、0 错误 | `logs/release-verified-build.log` |
| 完整 Debug 构建 | 0 警告、0 错误 | `logs/debug-verified-build.log` |
| Release 全套回归 | 885 成功、61 条件跳过、0 失败 | `logs/release-final-tests.log`、`results/release-final/` |
| 末次插件整数主键修复的 Release 三库复验 | 3/3 成功，包含搜索、钩子、缓存、插件自建表及新增 int 外键 | `logs/plugin-identity-tests.log`、`results/plugin-identity/` |
| 最终 Debug 全套回归 | 885 成功、61 条件跳过、0 失败 | `logs/debug-verified-tests.log`、`results/debug-verified/` |
| 三库模型与迁移一致性 | 均无待生成的模型变更 | `logs/model-mysql.log`、`model-sqlite.log`、`model-postgresql.log` |
| 格式检查 | 完整检查及后续两处修复的定点检查均通过 | `logs/format-final.log`、`format-search-fix.log`、`format-plugin-identity.log` |
| CLI 与真实 Host | 安装、重复迁移、发布、诊断、健康页、首页、文章、正文搜索、内容 API 均通过 | `smoke/result.json`、`logs/smoke-verification.log` |

两种配置均实际执行 14 个 MySQL 场景和 6 个 PostgreSQL 集成场景，全部通过；SQLite 原有回归保持通过。61 项条件跳过为 57 项浏览器 E2E、3 项性能基准及 1 项独立 S3 验收，未把它们计为已执行。Release 全测先通过，末次 SDK 自增类型修复后按影响范围重跑三库共用场景；Debug 全测包含最终修复。格式工具有工作区加载提示，无格式错误。早期失败及中止的日志仅保留作调试证据，不计入以上门禁。

真实版本为 MySQL **8.4.13**、PostgreSQL **17.12**，官方驱动 **MySql.EntityFrameworkCore 10.0.12**，EF Core **10.0.13**。MySQL 核心迁移生成 35 个模型表、迁移历史表、缓存版本表，共 37 张 InnoDB 表；站点库为 `utf8mb4_0900_bin`，有 102 个核心写跟踪触发器。插件模型表在插件迁移后补装触发器。MariaDB 与跨数据库数据搬迁不在本批支持范围。

## 开发环境与接续

- 本批实现及验收完成，提交内容覆盖上述范围。已有 `docs/plan/33-collaboration.html` 及并行架构任务的额外工作区改动不包含在本批提交内；架构任务独立提交在 `codex/architecture-lean`，两批的分支与提交以 Git 为准。
- 保留复用 `netpress-mysql-84` / `netpress-postgres-compat`，网络 `netpress-tt5_default`，别名 `mysql-84` / `postgres-compat`；专用卷分别为 `netpress-mysql-84-data` / `netpress-postgres-compat-data`，使用 Docker 本地存储和默认持久化设置。
- 测试通过 `NETPRESS_TEST_MYSQL` / `NETPRESS_TEST_POSTGRES` 连接复用容器，每个夹具隔离并清理自己的数据库。删除容器时同步清理专用数据卷的规则已写入根 `AGENTS.md`；命名卷需显式删除，共享或明确保留的卷除外。
- CLI 冒烟库 `np_smoke_20261118_mysql84` 和外置 `mysql-84/smoke-site` 保留供后续检查；冒烟宿主已退出，原有 5518 宿主及 WordPress 参考环境未改动。
- 产品代码在主仓编辑，构建副本为开发容器 `/lab/work`。同步需包含新增文件并排除 `._*`；累计清单在证据根目录 `synced-files.txt`，本批文件清单为 `commit-files.txt`。构建产物在 `/lab/work/artifacts`。
- 使用 EF CLI 时配置参数写 `--configuration Release`（`-c` 是 context）；多提供者的模型检查顺序执行，避免共用 BuildHost 复制目录产生竞争。
