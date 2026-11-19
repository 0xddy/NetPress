#!/usr/bin/env bash
set -euo pipefail

here=$(cd -- "$(dirname -- "$0")" && pwd)
archive=$(bash "$here/prepare-package.sh")

wp=netpress-total-cache-wp
db=netpress-total-cache-db
network=netpress-total-cache-reference
files=netpress-total-cache-wp-files
data=netpress-total-cache-db-data
secrets=netpress-total-cache-reference-secrets
dbRootSecret=netpress-total-cache-db-root-secret
port=8097

for name in "$wp" "$db"; do
  if docker container inspect "$name" >/dev/null 2>&1; then
    label=$(docker container inspect "$name" --format '{{ index .Config.Labels "netpress.reference" }}')
    if [[ $label != total-cache ]]; then
      echo "容器 $name 已被占用。" >&2
      exit 1
    fi
  fi
done
for image in wordpress:7.1.3 mariadb:11.4; do
  docker image inspect "$image" >/dev/null 2>&1 || docker pull "$image"
done
docker network inspect "$network" >/dev/null 2>&1 || docker network create "$network" >/dev/null
docker volume create "$files" >/dev/null
docker volume create "$data" >/dev/null
docker volume create "$secrets" >/dev/null
docker volume create "$dbRootSecret" >/dev/null
docker run --rm --network none --entrypoint php \
  --mount "type=volume,src=$secrets,dst=/secrets" \
  --mount "type=volume,src=$dbRootSecret,dst=/db-root" wordpress:7.1.3 -r '
    umask(0077);
    foreach (["/secrets/password" => 0640, "/secrets/db-password" => 0444, "/db-root/password" => 0444] as $path => $mode) {
        $handle = @fopen($path, "x");
        if ($handle === false && is_file($path)) { continue; }
        if ($handle === false) { throw new RuntimeException("无法创建参考站凭据文件"); }
        fwrite($handle, bin2hex(random_bytes(24)) . PHP_EOL);
        fclose($handle);
        if ($path === "/secrets/password") { chgrp($path, 33); }
        chmod($path, $mode);
    }'

if ! docker container inspect "$db" >/dev/null 2>&1; then
  docker create --name "$db" --network "$network" \
    --label netpress.reference=total-cache \
    --mount "type=volume,src=$data,dst=/var/lib/mysql" \
    --mount "type=volume,src=$secrets,dst=/run/netpress-reference,readonly" \
    --mount "type=volume,src=$dbRootSecret,dst=/run/netpress-db-root,readonly" \
    --env MARIADB_DATABASE=netpress_total_cache_ref \
    --env MARIADB_USER=netpress_total_cache \
    --env MARIADB_PASSWORD_FILE=/run/netpress-reference/db-password \
    --env MARIADB_ROOT_PASSWORD_FILE=/run/netpress-db-root/password \
    mariadb:11.4 >/dev/null
fi
docker start "$db" >/dev/null

if ! docker container inspect "$wp" >/dev/null 2>&1; then
  docker create --name "$wp" --network "$network" \
    --label netpress.reference=total-cache \
    --publish "127.0.0.1:$port:80" \
    --mount "type=volume,src=$files,dst=/var/www/html" \
    --mount "type=volume,src=$secrets,dst=/run/netpress-reference,readonly" \
    --env WORDPRESS_DB_HOST="$db" \
    --env WORDPRESS_DB_NAME=netpress_total_cache_ref \
    --env WORDPRESS_DB_USER=netpress_total_cache \
    --env WORDPRESS_DB_PASSWORD_FILE=/run/netpress-reference/db-password \
    --env 'WORDPRESS_CONFIG_EXTRA=define("WP_HTTP_BLOCK_EXTERNAL", true); define("WP_ACCESSIBLE_HOSTS", "127.0.0.1,localhost"); define("AUTOMATIC_UPDATER_DISABLED", true); define("WP_AUTO_UPDATE_CORE", false);' \
    wordpress:7.1.3 >/dev/null
fi
docker start "$wp" >/dev/null

for ((attempt=1; attempt<=60; attempt++)); do
  if docker exec "$db" healthcheck.sh --connect --innodb_initialized >/dev/null 2>&1 \
    && docker exec "$wp" test -s /var/www/html/wp-config.php; then
    break
  fi
  if [[ $attempt -eq 60 ]]; then
    echo '参考站的数据库或 WordPress 配置未在时限内就绪' >&2
    exit 1
  fi
  sleep 2
done

docker exec "$wp" sh -c '
  if ! test -f /etc/apache2/conf-enabled/netpress-reference-loopback.conf; then
    set -e
    a2enmod rewrite >/dev/null
    printf "Listen 8097\n" > /etc/apache2/conf-enabled/netpress-reference-loopback.conf
    sed -i "s/<VirtualHost \*:80>/<VirtualHost *:80 *:8097>/" /etc/apache2/sites-enabled/000-default.conf
    apache2ctl -k graceful
  fi
'
docker exec -i --user www-data "$wp" sh -c 'cat > /tmp/netpress-w3-total-cache.2.11.0.zip' < "$archive"
for phase in install activate; do
  docker exec -i --user www-data --env "NETPRESS_REFERENCE_PHASE=$phase" \
    --env NETPRESS_REFERENCE_SERVER_SOFTWARE=Apache --workdir /var/www/html "$wp" php < "$here/bootstrap-wordpress.php"
done
docker exec --user www-data "$wp" rm /tmp/netpress-w3-total-cache.2.11.0.zip
curl --fail --silent --show-error --max-time 15 "http://127.0.0.1:$port/cache-fixture/" | grep NETPRESS_CACHE_FIXTURE_V1 >/dev/null
