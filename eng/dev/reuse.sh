#!/usr/bin/env bash
# 在工作区使用可反复启动的二〇二五开发环境。
set -euo pipefail

tool_dir=$(cd -- "$(dirname -- "$0")" && pwd -P)
repo=$(cd -- "$tool_dir/../.." && pwd -P)
if [[ -z ${NP_DEV_STATE:-} && $repo == /Volumes/TOSHIBA/* ]]; then
  if [[ ! -d /Volumes/NetPress-Mac/cache ]]; then
    hdiutil attach -quiet -noautoopen "$repo/artifacts/.mac/netpress.sparsebundle"
  fi
  NP_DEV_STATE=/Volumes/NetPress-Mac/docker-tt5
fi
mkdir -p "${NP_DEV_STATE:=$repo/artifacts/.docker-tt5}"
NP_DEV_STATE=$(cd -- "$NP_DEV_STATE" && pwd -P)
NP_DEV_GIT_OBJECTS=$(git -C "$repo" rev-parse --path-format=absolute --git-path objects)
export NP_DEV_STATE NP_DEV_GIT_OBJECTS
export TMPDIR="$NP_DEV_STATE/tmp"
mkdir -p "$TMPDIR"

if [[ ! -s $NP_DEV_STATE/reference.env ]]; then
  (umask 077; {
    printf 'NP_REFERENCE_PASSWORD=%s\n' "$(openssl rand -hex 18)"
    printf 'NP_REFERENCE_DB_PASSWORD=%s\n' "$(openssl rand -hex 24)"
  } > "$NP_DEV_STATE/reference.env")
fi

compose() {
  docker compose --env-file "$NP_DEV_STATE/reference.env" -f "$tool_dir/compose.yaml" "$@"
}

container_env() {
  docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$1" | sed -n "s/^$2=//p"
}

connection_value() {
  printf '"%s"' "${1//\"/\"\"}"
}

build_dev() {
  # Docker 的上下文只需 Dockerfile，避免上传仓库或读取 exFAT 的 AppleDouble 元数据。
  mkdir -p "$NP_DEV_STATE/image-context"
  cat "$tool_dir/Dockerfile" > "$NP_DEV_STATE/image-context/Dockerfile"
  compose build dev
}

case ${1:-} in
  start)
    shift
    if [[ $# -eq 0 || " $* " == *" dev "* ]]; then
      # 平日只启动已有容器。首次缺少镜像时才构建。
      docker image inspect netpress-tt5-dev:10.0.402 >/dev/null 2>&1 || build_dev
    fi
    compose up -d --no-recreate --no-build "$@"
    ;;
  init-reference)
    # 等 entrypoint 完成源文件和 wp-config.php 的初始化。
    for ((attempt=0; attempt<40; attempt++)); do
      if compose exec -T wordpress test -s /var/www/html/wp-config.php 2>/dev/null; then break; fi
      sleep 1
    done
    compose exec -T wordpress php <<'PHP'
<?php
define('WP_INSTALLING', true);
require '/var/www/html/wp-load.php';
require_once ABSPATH . 'wp-admin/includes/upgrade.php';
if (!is_blog_installed()) {
    add_filter('pre_wp_mail', '__return_true');
    wp_install('TT5 Reference', 'audit', 'audit@example.invalid', false, '', getenv('NP_REFERENCE_PASSWORD'));
    switch_theme('twentytwentyfive');
    wp_set_current_user(1);
    update_option('blogdescription', 'Unchanged reference tagline');
}
printf("WordPress %s / %s %s\n", get_bloginfo('version'), wp_get_theme()->get('Name'), wp_get_theme()->get('Version'));
PHP
    ;;
  tools)
    bash "$tool_dir/bootstrap-tools.sh"
    compose exec -T dev bash -c 'if [[ $(pnpm --version 2>/dev/null) != 11.19.0 || $(playwright --version 2>/dev/null) != "Version 1.63.0" ]]; then npm install -g --no-audit --no-fund pnpm@11.19.0 playwright@1.63.0; fi; dotnet --version && node --version && pnpm --version'
    ;;
  browsers)
    compose exec -T dev playwright install --with-deps chromium webkit
    ;;
  sync)
    shift
    work="$NP_DEV_STATE/work"
    mkdir -p "$work"
    # 只同步主仓已跟踪的文件。新建验收文件可按仓库相对路径显式附加。
    if [[ -d $work/.git ]]; then
      git -C "$work" ls-files -z | while IFS= read -r -d '' file; do
        if [[ ! -e $repo/$file && ! -L $repo/$file && ( -f $work/$file || -L $work/$file ) ]]; then
          unlink "$work/$file"
        fi
      done
    else
      git init -q "$work"
      git -C "$work" config core.filemode false
      printf '%s\n' "$NP_DEV_GIT_OBJECTS" > "$work/.git/objects/info/alternates"
    fi
    git -C "$repo" ls-files -z | while IFS= read -r -d '' file; do
      if [[ -e $repo/$file || -L $repo/$file ]]; then printf '%s\0' "$file"; fi
    done | rsync -rlt --exclude='._*' --from0 --files-from=- "$repo/" "$work/"
    if [[ $# -gt 0 ]]; then
      printf '%s\0' "$@" | rsync -rlt --exclude='._*' --from0 --files-from=- "$repo/" "$work/"
    fi
    git -C "$repo" for-each-ref --format='update %(refname) %(objectname)' refs/tags | git -C "$work" update-ref --stdin
    git -C "$work" update-ref --no-deref HEAD "$(git -C "$repo" rev-parse HEAD)"
    git -C "$work" read-tree HEAD
    ;;
  shell|exec)
    command=$1
    shift
    if [[ $command == shell ]]; then compose exec dev bash "$@"; else compose exec -T dev "$@"; fi
    ;;
  db-exec)
    shift
    runner=netpress-tt5-dev-1
    if [[ ${1:-} == --runner ]]; then
      runner=${2:?请指定已有的测试容器}
      shift 2
    fi
    if [[ $# == 0 ]]; then
      printf >&2 '请传入要在共享数据库上运行的命令。\n'
      exit 2
    fi
    docker start "$runner" netpress-mysql-84 netpress-postgres-compat >/dev/null
    if [[ $(docker inspect --format '{{if index .NetworkSettings.Networks "netpress-tt5_default"}}connected{{end}}' "$runner") != connected ]]; then
      docker network connect netpress-tt5_default "$runner"
    fi
    mysql_password=$(container_env netpress-mysql-84 MYSQL_ROOT_PASSWORD)
    postgres_password=$(container_env netpress-postgres-compat POSTGRES_PASSWORD)
    postgres_user=$(container_env netpress-postgres-compat POSTGRES_USER)
    if [[ -z $mysql_password || -z $postgres_password ]]; then
      printf >&2 '现有 MySQL 或 PostgreSQL 容器缺少测试连接所需的凭据。\n'
      exit 1
    fi
    mysql_connection="Server=mysql-84;User ID=root;Password=$(connection_value "$mysql_password");SslMode=Disabled;AllowPublicKeyRetrieval=True"
    postgres_connection="Host=postgres-compat;Database=postgres;Username=$(connection_value "${postgres_user:-postgres}");Password=$(connection_value "$postgres_password")"
    printf '%s\0' "$mysql_connection" "$postgres_connection" | docker exec -i "$runner" bash -ec '
      IFS= read -r -d "" NETPRESS_TEST_MYSQL
      IFS= read -r -d "" NETPRESS_TEST_POSTGRES
      export NETPRESS_TEST_MYSQL NETPRESS_TEST_POSTGRES
      exec "$@"
    ' bash "$@"
    ;;
  site|stack)
    if [[ $1 == stack ]]; then
      docker start netpress-mysql-84 netpress-postgres-compat
    fi
    compose start dev >/dev/null
    site_url=http://127.0.0.1:5518
    if curl --silent --fail --max-time 3 "$site_url/health" >/dev/null; then
      printf 'NetPress 已运行：%s\n' "$site_url"
      exit 0
    fi
    compose exec -T dev bash -ec 'cd /lab/sites/tt5 && test -s runtime/NetPress.Host.dll && test -s data/netpress.db && test -d themes' || {
      printf >&2 '找不到已部署的 5518 站点，请核对 /lab/sites/tt5 的 runtime、data 和 themes。\n'
      exit 1
    }
    compose exec -T -d dev bash -ec '
      cd /lab/sites/tt5
      export DataDirectory="$PWD/data" Themes__Path="$PWD/themes" ASPNETCORE_ENVIRONMENT=Development Jobs__Worker=true
      exec flock -n host.lock dotnet "$PWD/runtime/NetPress.Host.dll" --contentRoot "$PWD/runtime" --urls http://0.0.0.0:5518 >> host.log 2>&1
    '
    for ((attempt=0; attempt<360; attempt++)); do
      if curl --silent --fail --max-time 2 "$site_url/health" >/dev/null; then
        printf 'NetPress 已就绪：%s\n' "$site_url"
        exit 0
      fi
      sleep 1
    done
    printf >&2 '5518 尚未就绪，宿主日志在 /lab/sites/tt5/host.log。\n'
    exit 1
    ;;
  stop|ps)
    command=$1
    shift
    compose "$command" "$@"
    ;;
  rebuild-dev)
    build_dev
    compose up -d --no-build --no-deps dev
    ;;
  *)
    printf >&2 '用法：bash eng/dev/reuse.sh {start [service...]|site|stack|tools|browsers|init-reference|sync [文件...]|shell|exec 命令|db-exec 命令|stop|ps|rebuild-dev}\n'
    exit 2
    ;;
esac
