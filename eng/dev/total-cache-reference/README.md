# W3 Total Cache 独立参考站

从仓库根目录运行。站点只监听 `127.0.0.1:8097`，使用 WordPress 7.1.3 和 W3 Total Cache 2.11.0。登录名为 `audit`。匿名夹具地址为 `http://127.0.0.1:8097/cache-fixture/`，正文标记为 `NETPRESS_CACHE_FIXTURE_V1`。

## Docker

```sh
bash eng/dev/total-cache-reference/start-docker.sh
```

脚本需要 Docker、`curl` 和 `shasum`。优先复用本机镜像 `wordpress:7.1.3` 与 `mariadb:11.4`，首次运行下载并校验插件发布包。脚本创建专用网络、WordPress 容器、MariaDB 容器和数据卷，复跑沿用现有数据。服务间的数据库地址为 `netpress-total-cache-db`，数据库名称为 `netpress_total_cache_ref`。容器中测试同站 HTTP 可在 `netpress-total-cache-wp` 内使用 `http://127.0.0.1:8097`。测试程序可从 `netpress-total-cache-wp` 容器内的 `/run/netpress-reference/password` 读取凭据。旧的 `8096` 站使用另一套容器和数据库。

## Apple Silicon macOS 原生回退

```sh
bash eng/dev/total-cache-reference/start-native.sh
```

此脚本仅用于 Docker 不可用的场景，依赖 `curl`、`shasum`、`md5`、`tar` 和 `openssl`。默认把 FrankenPHP、MySQL、WordPress 及私密数据库状态放入 `/private/tmp/netpress-total-cache-reference`。可通过 `NETPRESS_REFERENCE_RUNTIME` 指定私有目录。`private/password` 供本地测试程序读取，`private/mysql.sock` 用于独立 MySQL 数据库，`private/mysql.log` 与 `private/web.log` 留在运行目录。保持同一运行目录可再次执行启动脚本并复用站点。

2026 年 11 月 18 日的实机对照使用 FrankenPHP v1.13.5、PHP 8.5.12、Caddy 和 MySQL 8.4.11。该环境跑通页面 Disk Basic 和真实 MySQL 查询，并用新数据库与新 WordPress 文件验证了安装、启用和夹具生成。OrbStack 的容器创建间歇挂起，Docker 启动脚本完成 Shell 检查。Apache `.htaccess`、Nginx 规则以及不经 PHP 的 Disk Enhanced 请求需要对应 Web 服务器。Docker 和原生方案择一占用 `8097`。运行结果及限制记录在 [操作证据](../../../docs/plan/total-cache-reference-operations.json)。
