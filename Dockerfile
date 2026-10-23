# syntax=docker/dockerfile:1
# 单容器形态：一个镜像 + 一个数据卷（/data：SQLite 库、上传文件、插件包、密钥）。
ARG DOTNET_VERSION=10.0
ARG NODE_VERSION=24

# 前端：后台组件库的样式与行为脚本（client/npui → src/NetPress.UI/wwwroot）、编辑器；产物不进 git，镜像里现构建
FROM node:${NODE_VERSION}-alpine AS client
WORKDIR /src
RUN corepack enable
COPY client/ client/
RUN cd client && pnpm install --frozen-lockfile && pnpm build

FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG VERSION=0.1.0-local
WORKDIR /src
COPY . .
COPY --from=client /src/src/NetPress.UI/wwwroot/ src/NetPress.UI/wwwroot/
COPY --from=client /src/src/NetPress.Admin/wwwroot/ src/NetPress.Admin/wwwroot/
RUN dotnet publish src/NetPress.Host/NetPress.Host.csproj \
      -c Release -o /app/publish \
      -p:MinVerVersionOverride=${VERSION} -p:UseAppHost=false \
 && cp -r themes /app/publish/themes \
 && mkdir -p /app/data

# 精简（chiseled）运行时镜像，非 root 运行
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-noble-chiseled AS final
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
