#!/usr/bin/env bash
set -euo pipefail
umask 077

here=$(cd -- "$(dirname -- "$0")" && pwd)
runtime=${NETPRESS_REFERENCE_RUNTIME:-/private/tmp/netpress-total-cache-reference}
private="$runtime/private"
web="$runtime/wordpress"
mysql="$runtime/mysql-8.4.11-macos15-arm64"
franken="$runtime/frankenphp"
dbpath="$private/mysql-data"
socket="$private/mysql.sock"
archive=$(bash "$here/prepare-package.sh")
mkdir -p "$private" "$private/tmp" "$dbpath" "$private/caddy-config" "$private/caddy-data"
export TMPDIR="$private/tmp/"
export XDG_CONFIG_HOME="$private/caddy-config"
export XDG_DATA_HOME="$private/caddy-data"

if [[ $(uname -s) != Darwin || $(uname -m) != arm64 ]]; then
  echo '原生参考站脚本需要 Apple Silicon macOS。其它宿主使用 Docker。' >&2
  exit 1
fi

verify_sha256() {
  printf '%s  %s\n' "$1" "$2" | shasum -a 256 --check --status
}

if [[ ! -x "$franken" ]]; then
  curl --fail --silent --show-error --location --retry 2 \
    https://github.com/php/frankenphp/releases/download/v1.13.5/frankenphp-mac-arm64 --output "$franken.download"
  verify_sha256 22618dc9d33d064b95c457daf97ec9fadc53d898548dc58ae1adf80854cb4829 "$franken.download"
  mv -- "$franken.download" "$franken"
  chmod 700 "$franken"
fi
if [[ ! -x "$mysql/bin/mysqld" ]]; then
  mysqlArchive="$runtime/mysql-8.4.11-macos15-arm64.tar.gz"
  curl --fail --silent --show-error --location --retry 2 \
    https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.11-macos15-arm64.tar.gz --output "$mysqlArchive"
  if [[ $(md5 -q "$mysqlArchive") != 6e89113f04f2af85d0a164573493db3a ]]; then
    echo 'MySQL Community Server 压缩包的发布校验码不符。' >&2
    exit 1
  fi
  tar xzf "$mysqlArchive" -C "$runtime"
fi
if [[ ! -f "$web/wp-load.php" ]]; then
  wpArchive="$runtime/wordpress-7.1.3.tar.gz"
  curl --fail --silent --show-error --location --retry 2 \
    https://wordpress.org/wordpress-7.1.3.tar.gz --output "$wpArchive"
  verify_sha256 d2a09acb6a15e3b9c471d72557753c266d6f41a79ed19bfe04cbfe49e283b2a5 "$wpArchive"
  tar xzf "$wpArchive" -C "$runtime"
fi

if [[ ! -s "$private/password" ]]; then openssl rand -hex 24 > "$private/password"; fi
if [[ ! -s "$private/db-password" ]]; then openssl rand -hex 24 > "$private/db-password"; fi

if [[ ! -d "$dbpath/mysql" ]]; then
  "$mysql/bin/mysqld" --no-defaults --basedir="$mysql" --datadir="$dbpath" \
    --initialize-insecure --log-error="$private/mysql-init.log"
fi
if ! "$mysql/bin/mysqladmin" --no-defaults --protocol=socket --socket="$socket" ping --silent 2>/dev/null; then
  nohup "$mysql/bin/mysqld" --no-defaults --basedir="$mysql" --datadir="$dbpath" \
    --skip-networking --mysqlx=OFF --socket="$socket" --pid-file="$private/mysql.pid" \
    --log-error="$private/mysql.log" > "$private/mysql-console.log" 2>&1 < /dev/null &
fi
for ((attempt=1; attempt<=30; attempt++)); do
  if "$mysql/bin/mysqladmin" --no-defaults --protocol=socket --socket="$socket" ping --silent 2>/dev/null; then break; fi
  if [[ $attempt -eq 30 ]]; then echo '独立 MySQL 未启动' >&2; exit 1; fi
  sleep 1
done

if [[ ! -f "$web/wp-config.php" ]]; then
  dbPassword=$(< "$private/db-password")
  {
    printf '%s\n' 'CREATE DATABASE IF NOT EXISTS netpress_total_cache_ref CHARACTER SET utf8mb4;'
    printf "CREATE USER IF NOT EXISTS 'netpress_total_cache'@'localhost' IDENTIFIED BY '%s';\n" "$dbPassword"
    printf '%s\n' "GRANT ALL ON netpress_total_cache_ref.* TO 'netpress_total_cache'@'localhost';"
  } | "$mysql/bin/mysql" --no-defaults --protocol=socket --socket="$socket" --user=root
  {
    printf '%s\n' '<?php'
    printf '%s\n' "define('DB_NAME', 'netpress_total_cache_ref');" "define('DB_USER', 'netpress_total_cache');"
    printf "define('DB_PASSWORD', '%s');\n" "$dbPassword"
    printf "define('DB_HOST', 'localhost:%s');\n" "$socket"
    printf '%s\n' "define('DB_CHARSET', 'utf8mb4');" "define('DB_COLLATE', '');"
    for key in AUTH_KEY SECURE_AUTH_KEY LOGGED_IN_KEY NONCE_KEY AUTH_SALT SECURE_AUTH_SALT LOGGED_IN_SALT NONCE_SALT; do
      printf "define('%s', '%s');\n" "$key" "$(openssl rand -hex 32)"
    done
    printf '%s\n' "define('WP_HTTP_BLOCK_EXTERNAL', true);" "define('WP_ACCESSIBLE_HOSTS', '127.0.0.1,localhost');"
    printf '%s\n' "define('AUTOMATIC_UPDATER_DISABLED', true);" "define('WP_AUTO_UPDATE_CORE', false);"
    printf '%s\n' '$table_prefix = "wp_";' "if (!defined('ABSPATH')) { define('ABSPATH', __DIR__ . '/'); }" "require_once ABSPATH . 'wp-settings.php';"
  } > "$web/wp-config.php"
  unset dbPassword
fi

for phase in install activate; do
  NETPRESS_REFERENCE_PHASE="$phase" NETPRESS_REFERENCE_WORDPRESS="$web" NETPRESS_REFERENCE_PASSWORD_FILE="$private/password" NETPRESS_REFERENCE_ARCHIVE="$archive" \
    "$franken" php-cli "$here/bootstrap-wordpress.php"
done

if ! curl --silent --max-time 2 -o /dev/null http://127.0.0.1:8097/; then
  cat > "$private/Caddyfile" <<EOF
{
    admin off
    auto_https off
    frankenphp
}
http://127.0.0.1:8097 {
    bind 127.0.0.1
    root * "$web"
    php_server
}
EOF
  nohup "$franken" run --config "$private/Caddyfile" --adapter caddyfile > "$private/web.log" 2>&1 < /dev/null &
  printf '%s\n' "$!" > "$private/web.pid"
fi
for ((attempt=1; attempt<=20; attempt++)); do
  if curl --fail --silent --max-time 3 http://127.0.0.1:8097/cache-fixture/ | grep NETPRESS_CACHE_FIXTURE_V1 >/dev/null; then
    exit 0
  fi
  sleep 1
done
echo '独立 WordPress 未通过匿名夹具检查' >&2
exit 1
