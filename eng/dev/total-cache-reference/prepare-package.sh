#!/usr/bin/env bash
set -euo pipefail

here=$(cd -- "$(dirname -- "$0")" && pwd)
repo=$(cd -- "$here/../../.." && pwd)
directory="$repo/artifacts/total-cache/reference"
archive="$directory/w3-total-cache.2.11.0.zip"
checksum=d73574ef0dc385f44282096e4049c3b5f66db39d0c1bebb4cc33629e460904e1

check() {
  printf '%s  %s\n' "$checksum" "$1" | shasum -a 256 --check --status
}

mkdir -p "$directory"
if ! [[ -f "$archive" ]] || ! check "$archive"; then
  partial=$(mktemp "$directory/w3-total-cache.2.11.0.XXXXXX")
  trap 'rm -f -- "$partial"' EXIT
  curl --fail --silent --show-error --location --retry 2 \
    https://downloads.wordpress.org/plugin/w3-total-cache.2.11.0.zip --output "$partial"
  if ! check "$partial"; then
    echo 'W3 Total Cache 2.11.0 发布包 SHA-256 不符。' >&2
    exit 1
  fi
  mv -- "$partial" "$archive"
fi
printf '%s\n' "$archive"
