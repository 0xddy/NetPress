# 二〇二五本地对照环境

从仓库根目录运行下列命令。Docker Compose 项目名固定为 `netpress-tt5`，首次创建 Ubuntu 开发容器、WordPress 7.1.3 与 MariaDB。WordPress 使用 Twenty Twenty-Five 1.5，主机入口 `http://127.0.0.1:8096`，开发容器入口 `http://wordpress`；本站宿主可绑定容器内 `0.0.0.0:5518`，Mac 从 `http://127.0.0.1:5518` 访问。

```sh
# 首次设置：构建 Ubuntu 环境、装入固定版本的工具、初始化参考站。
bash eng/dev/reuse.sh start
bash eng/dev/reuse.sh tools
bash eng/dev/reuse.sh init-reference
# 需要在 Ubuntu 中跑浏览器时，安装一次操作系统库与运行时。
bash eng/dev/reuse.sh browsers

# 后续批次：启动现有容器并将当前工作区同步到构建副本。
bash eng/dev/reuse.sh start
bash eng/dev/reuse.sh sync
bash eng/dev/reuse.sh shell
```

`sync` 保留工作区文件的当前内容以及 MinVer 所需的 Git 历史。新文件还未被 Git 跟踪时，可在 `sync` 后显式传入其仓库相对路径。构建副本只用于执行安装、构建和验收，产品代码在主仓编辑。容器内在 `/lab/work` 执行 `CI=true pnpm --dir client install --frozen-lockfile`，等 `pnpm --dir client build` 完成再运行 .NET 构建；前端编译期间会替换静态文件。还原会复用本地缓存。

在 TOSHIBA 上的 NetPress 使用现有的 `artifacts/.mac/netpress.sparsebundle`，从 APFS 挂载点 `/Volumes/NetPress-Mac/docker-tt5` 保存工具、依赖缓存、日志及构建副本。这也允许 pnpm 建立符号链接。其他工作区默认用 `artifacts/.docker-tt5`，也可设置 `NP_DEV_STATE` 指向一个支持符号链接的独立目录。WordPress 的参考数据留在其专用 Docker 卷中；测试运行时可使用 Ubuntu 的 `/tmp`。参考管理员为 `audit`，本地凭据存放在状态目录的 `reference.env`。

`bash eng/dev/reuse.sh stop` 停止现有容器并保留数据库、工具和缓存。只有 Ubuntu 系统依赖或开发镜像变更时执行 `rebuild-dev`；它只更新开发容器。多批工作后集中清理构建副本、旧日志和下载归档；保留 `toolchains`、`cache`、`reference.env` 和参考站的数据卷供下批复用。

日常查看已部署的本地 NetPress 站点可运行 `bash eng/dev/reuse.sh site`。它复用已有开发容器：站点在线时沿用当前进程，停止时从 `/lab/sites/tt5/runtime` 启动，数据与密钥在 `/lab/sites/tt5/data`，主题通过同级的 `themes` 路径访问，日志写入 `host.log`。从 Mac 打开 [本地站点](http://127.0.0.1:5518/)；已授权的管理员可直接进入 [Query Monitor](http://127.0.0.1:5518/admin/query-monitor)。

用 `bash eng/dev/reuse.sh stack` 一起启动已有的 5518 站点、MySQL 容器 `netpress-mysql-84` 和 PostgreSQL 容器 `netpress-postgres-compat`。三者共用 `netpress-tt5_default` 网络。从开发容器通过 `mysql-84:3306` 或 `postgres-compat:5432` 连接，各测试使用自己的数据库并在结束后清理。

需要 MySQL 和 PostgreSQL 的回归从 `db-exec` 运行。它将现有实例的连接传给开发容器内的命令。测试夹具通过 `NETPRESS_TEST_MYSQL` 和 `NETPRESS_TEST_POSTGRES` 建立独立测试库。验收产物在另一个已有容器的挂载目录时，可用 `db-exec --runner 容器名` 运行。内存紧张时串行运行测试模块。

```sh
bash eng/dev/reuse.sh db-exec dotnet test --max-parallel-test-modules 1
```
