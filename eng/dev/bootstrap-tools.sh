#!/usr/bin/env bash
# reuse.sh 调用：解包 Linux SDK 到外置缓存，校验发布方提供的哈希。
set -euo pipefail

case $(docker version --format '{{.Server.Arch}}') in
  arm64)
    arch=arm64
    sdk_sha=db85ae85527251fbb1290720ac3bf324bb1d9eea74516ef291ed4bb1f8ff6ec63a17593367f49b456115e8b24ead6d0c2ece2801e501f36a6cd4444ed01a498f
    node_sha=6e51a2ada00f0011cc266f65d98922b403d7ad88f809ca2aa615a5fe1ce6e86c
    ;;
  amd64)
    arch=x64
    sdk_sha=1904a98dda2db34ba78ba3c4fb1b224455329af91c341d83547843c1839e112b04ae699ee92fa2449a8f62249196a938723078c0c60b9f65c88539d5687729c2
    node_sha=4f2b175a6d53a5c617a80dba2676238a0688cef28c6da4eba35c7d844e66fcfb
    ;;
  *) printf >&2 '开发环境支持 Linux arm64 和 amd64。\n'; exit 1 ;;
esac

mkdir -p "$NP_DEV_STATE/downloads" "$NP_DEV_STATE/toolchains"
install_archive() {
  local base=$1 filename=$2 bits=$3 checksum=$4 destination=$5
  shift 5
  local archive="$NP_DEV_STATE/downloads/$filename"
  if [[ -f $destination/.ready-$arch ]]; then return; fi
  verify() { printf '%s  %s\n' "$checksum" "$archive" | shasum -a "$bits" -c -; }
  if ! verify >/dev/null 2>&1; then
    curl --fail --location --retry 3 --continue-at - "$base/$filename" -o "$archive"
  fi
  verify
  mkdir -p "$destination"
  tar -xf "$archive" -C "$destination" "$@"
  touch "$destination/.ready-$arch"
}

install_archive https://nodejs.org/dist/v24.22.3 "node-v24.22.3-linux-$arch.tar.xz" 256 "$node_sha" \
  "$NP_DEV_STATE/toolchains/node-24.22.3" --strip-components=1 &
node_install=$!
install_archive https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.402 "dotnet-sdk-10.0.402-linux-$arch.tar.gz" \
  512 "$sdk_sha" "$NP_DEV_STATE/toolchains/dotnet-10.0.402"
wait "$node_install"
