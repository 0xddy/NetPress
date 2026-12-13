# NetPress

开箱即用的个人博客与内容建站系统（风格接近 WordPress）：自带可视化安装向导、所见即所得区块编辑器与默认主题，支持更换主题、安装插件、多域名绑定，并可直接从 WordPress 一键导入搬家。

## 一、Docker 快速部署（推荐）

只需服务器装好 **Docker**，零配置即可跑起来。

### 1. 拉取代码并构建镜像

```bash
git clone https://github.com/0xddy/NetPress.git
cd NetPress
docker build -t netpress .
```

### 2. 启动容器

**方式 A：直接运行**

```bash
docker run -d \
  --name netpress \
  --restart unless-stopped \
  -p 127.0.0.1:8080:8080 \
  -v netpress-data:/data \
  -e ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
  netpress
```

> [!TIP]
> - `-p 127.0.0.1:8080:8080` 只允许本机 Nginx 反代访问（更安全）；若想不配域名直接用 `http://服务器IP:8080` 访问，改成 `-p 8080:8080` 并去掉 `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`。
> - 所有文章、图片、数据库、主题和插件都会保存在 Docker 卷 `netpress-data`（容器内的 `/data` 目录）。

**方式 B：使用 Docker Compose**（新建 `docker-compose.yml`）

```yaml
services:
  netpress:
    image: netpress
    build: .
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:8080"
    environment:
      ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
    volumes:
      - netpress-data:/data

volumes:
  netpress-data:
```

启动命令：`docker compose up -d`

### 3. 打开浏览器完成安装

打开站点地址（`http://你的域名` 或 `http://服务器IP:8080`），系统会自动进入**安装向导**，填写站点名称、管理员账号和密码，约 1 分钟即可完成安装：

- 网站首页：`/`
- 管理后台：`/admin`

## 二、直接运行编译产物（无 Docker）

如果不使用 Docker，也可以直接把编译发布包解压到服务器目录（例如 `/opt/netpress`）运行。

### 1. 准备目录与启动

确保程序目录中包含发布文件与同级 `themes/` 主题目录，进入目录后直接启动：

- **Linux / macOS**：
  - 自包含版（免装 .NET 运行时）：`./NetPress.Host --urls http://127.0.0.1:8080`
  - 依赖框架版（需已装 ASP.NET Core 10 运行时）：`dotnet NetPress.Host.dll --urls http://127.0.0.1:8080`
- **Windows**：
  - `NetPress.Host.exe --urls http://127.0.0.1:8080`（或依赖框架版 `dotnet NetPress.Host.dll --urls http://127.0.0.1:8080`）

> [!TIP]
> - 站点数据默认保存在运行目录下的 `data/`；推荐通过环境变量 `DataDirectory=/var/lib/netpress` 放到独立目录，升级覆盖程序时就不会误删数据。
> - 如需不经 Nginx 直接公网 IP 访问，把 `127.0.0.1:8080` 改成 `0.0.0.0:8080`。本机 Nginx 反代到 `127.0.0.1:8080` 时无需设置 `ASPNETCORE_FORWARDEDHEADERS_ENABLED`（仅反代在另一台机器时需要设为 `true`）。
> - 启动后打开浏览器访问对应地址，按提示完成约 1 分钟的安装向导即可使用（首页 `/`，后台 `/admin`）。

### 2. Linux 后台常驻运行（`systemd`）

新建 `/etc/systemd/system/netpress.service`（依赖框架版可把 `ExecStart` 改为 `/usr/bin/dotnet /opt/netpress/NetPress.Host.dll ...`）：

```ini
[Unit]
Description=NetPress CMS
After=network.target

[Service]
Type=simple
WorkingDirectory=/opt/netpress
ExecStart=/opt/netpress/NetPress.Host --urls http://127.0.0.1:8080
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=DataDirectory=/var/lib/netpress
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
```

启用并启动服务：`sudo systemctl daemon-reload && sudo systemctl enable --now netpress`

<details>
<summary>自己从源码打包发布产物（可选）</summary>

```bash
pnpm --dir client install --frozen-lockfile
pnpm --dir client build

# 依赖框架版（需目标机器已安装 ASP.NET Core 10 运行时）
dotnet publish src/NetPress.Host/NetPress.Host.csproj -c Release -o ./publish

# 或自包含版（免装 .NET 运行时；目标架构可选 linux-x64 / linux-arm64 / win-x64）
dotnet publish src/NetPress.Host/NetPress.Host.csproj -c Release -r linux-x64 --self-contained true -p:PublishReadyToRun=true -o ./publish

# 复制默认主题目录到发布目录
cp -r themes ./publish/themes
```

</details>

## 三、绑定域名与 Nginx 反向代理（支持多域名）

给站点套 HTTPS 并绑定域名时，在 Nginx 中添加如下配置（记得在容器启动参数里保留 `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`，否则站点无法识别 https）：

```nginx
# 安全建议：拒绝未绑定的恶意域名解析，防止 Host 头伪造
server {
    listen 80 default_server;
    listen 443 ssl default_server;
    server_name _;
    return 444;
}

server {
    listen 443 ssl;
    server_name example.com www.example.com mirror.example.com;

    # 你的 SSL 证书配置 ...

    client_max_body_size 50m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    }
}
```

- **多域名模式（默认已开启）**：`server_name` 中填写多个域名时，访客从哪个域名进来，页面链接、SEO、站点地图就会自动使用哪个域名；无需改任何配置文件。
- **固定单一主域名**：如果只希望全站统一跳转到主域名，登录后台 **「设置 → 常规选项」**，取消勾选「多域名模式：跟随当前请求域名（Host）」并保存即可。

## 四、数据库选择（默认免配置）

- **SQLite（默认）** 将数据保存在 `/data/netpress.db`。可写文件库默认开启 WAL，写入时其他连接仍能读取已提交的数据。请挂载整个数据目录，确保可以在库文件旁创建 `-wal` 和 `-shm` 文件。宿主与 CLI 使用相同的环境变量。
  - `Database__Sqlite__BusyTimeoutMilliseconds` 默认为 `5000`，控制 SQLite 原生忙等待时间，驱动的命令超时与重试仍单独生效。
  - WAL 下默认使用 `synchronous=NORMAL`，断电时最近提交的数据可能丢失。文件系统不支持共享内存或需要保留原同步策略时，可设置 `Database__Sqlite__EnableWal=false`，停止自动启用 WAL 和调整同步策略。WAL 模式保存在数据库文件中，已有库若要切回回滚日志，请先停止所有访问、备份，再用 SQLite 执行 `PRAGMA journal_mode=DELETE;`。
- **外接 PostgreSQL / MySQL 8.4+**：如需独立数据库，只需在启动容器时增加两个环境变量：

```bash
# PostgreSQL 示例
-e Database__Provider=postgresql \
-e ConnectionStrings__netpress="Host=数据库地址;Database=netpress;Username=用户名;Password=密码"

# MySQL 8.4+ 示例
-e Database__Provider=mysql \
-e ConnectionStrings__netpress="Server=数据库地址;Database=netpress;User=用户名;Password=密码;SslMode=VerifyFull"
```

## 五、日常维护：备份、升级、搬家

- **备份**时先停服务，复制完整的 Docker 卷 `netpress-data`（容器内 `/data`，直接运行时为 `DataDirectory` 或同级 `data/` 目录），并单独备份外置数据库。在线备份 SQLite 请用 SQLite 备份接口或 `.backup`，同时备份媒体、主题和插件。运行中只复制 `netpress.db` 可能遗漏已经提交到 WAL 的数据。
- **升级**：Docker 部署重新 `docker build -t netpress .` 后挂载**同一个 `netpress-data` 卷**重启；直接运行发布包时保留 `DataDirectory`/`data/` 目录、覆盖程序文件后重启服务，数据库结构会自动升级。
- **从 WordPress 搬家**：在 WordPress 后台「工具 → 导出」下载 XML 文件，再到 NetPress 后台 **「工具 → 导入」** 上传，即可迁入文章、页面、分类标签、评论与附件。
- **主题与插件**：可在后台 **「外观 → 主题」** 与 **「插件」** 页面直接切换、启停或上传安装包（仓库在 `plugins/` 目录附带了 `TurboCache`、`SeoTools`、`Redirection`、`QueryMonitor` 等官方扩展）。

---

<details>
<summary>开发者入口（源码构建、本地调试与测试说明）</summary>

环境要求：`.NET SDK 10.0.402`（见 [global.json](global.json)）、`Node 22+` 与 `pnpm`。后台前端产物需在 .NET 构建前生成：

```bash
pnpm --dir client install --frozen-lockfile
pnpm --dir client build

dotnet build -c Release
dotnet run --project src/NetPress.Host
dotnet test -c Release --max-parallel-test-modules 1
```

其他参考：[global.json](global.json) · [AGENTS.md](AGENTS.md)

</details>

## 许可证

[Apache-2.0](LICENSE)
