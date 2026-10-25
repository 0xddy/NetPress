#!/usr/bin/env bash
# 把 WordPress 参考站容器里的后台 CSS / JS 拷到一个本地目录（默认 artifacts/wp-source，不进 git），对照着读数值与交互逻辑。
# 只读、只取数值：WordPress 是 GPL，NetPress 是 Apache-2.0，不要把它的代码抄进仓库。
set -euo pipefail
out="${1:-$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))/artifacts/wp-source}"
mkdir -p "$out"
export MSYS_NO_PATHCONV=1
container="${WP_CONTAINER:-wp-reference-wordpress-1}"
for dir in wp-admin/css wp-admin/js wp-includes/css wp-includes/js/dist wp-includes/fonts; do
  mkdir -p "$out/$dir"
  docker cp "$container:/var/www/html/$dir/." "$out/$dir/" >/dev/null
done
echo "已拷到 $out"
