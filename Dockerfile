# 单容器形态：一个镜像 + 一个数据卷（/data：SQLite 库、上传文件、插件包、密钥）。
ARG DOTNET_VERSION=10.0
ARG NODE_VERSION=24
ARG NODE_VARIANT=alpine

# 前端：后台组件库的样式与行为脚本（client/npui → src/NetPress.UI/wwwroot）、编辑器；产物不进 git，镜像里现构建
FROM node:${NODE_VERSION}-${NODE_VARIANT} AS client
WORKDIR /src
RUN corepack enable
COPY client/ client/
# 编辑器与服务端共用区块声明、字号测量和原生样式；前端构建阶段也需要这些规范来源。
COPY src/NetPress.Blocks/Core/ src/NetPress.Blocks/Core/
RUN cd client && pnpm install --frozen-lockfile && pnpm build

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG VERSION=0.1.0-local
WORKDIR /src
COPY . .
COPY --from=client /src/src/NetPress.UI/wwwroot/ src/NetPress.UI/wwwroot/
COPY --from=client /src/src/NetPress.Admin/wwwroot/ src/NetPress.Admin/wwwroot/
RUN dotnet publish src/NetPress.Host/NetPress.Host.csproj \
      -c Release --use-current-runtime --self-contained false -o /app/publish \
      -p:MinVerVersionOverride=${VERSION} -p:UseAppHost=false -p:PublishReadyToRun=true \
 && cp -r themes /app/publish/themes \
 && mkdir -p /app/data

# 站点安装和日期显示需要 ICU 与系统时区库；extra 保留这两项并继续以非 root 运行。
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled-extra AS final
WORKDIR /app
COPY --from=build /app/publish .
COPY --from=build --chown=$APP_UID:$APP_UID /app/data /data
# 基础镜像已通过 ASPNETCORE_HTTP_PORTS=8080 监听 8080，不再另设 ASPNETCORE_URLS
ENV ASPNETCORE_ENVIRONMENT=Production \
    DataDirectory=/data
VOLUME /data
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "NetPress.Host.dll"]
