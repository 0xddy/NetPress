#!/usr/bin/env bash
# 仅在一次性 Linux SDK 容器运行；不构建 NetPress，不访问包源。
# docker run --rm --network none \
#   --mount type=bind,source=<Release CLI 绝对目录>,target=/cli,readonly \
#   --mount type=bind,source=<本地 nupkg 目录>,target=/packages,readonly \
#   --mount type=bind,source=<本脚本绝对路径>,target=/smoke.sh,readonly \
#   mcr.microsoft.com/dotnet/sdk:10.0 /bin/bash /smoke.sh
# 私钥、系统/SDK 信任修改、站点和日志只在容器层；由 --rm 回收。
set -Eeuo pipefail
umask 077
fail() { printf 'FAIL: %s\n' "$*" >&2; exit 1; }
[[ -f /.dockerenv && $EUID -eq 0 ]] || fail '必须在一次性 Docker 容器内以 root 运行'
for tool in dotnet openssl update-ca-certificates mktemp mkdir cp cat grep sed tr tee readlink dirname find; do
    command -v "$tool" >/dev/null || fail "缺少工具：$tool"
done
[[ -f /cli/netpress.dll && -f /cli/netpress.runtimeconfig.json && -f /cli/netpress.deps.json ]] || fail '缺少完整 Release CLI'
shopt -s nullglob
packages=(/packages/netpress.samples.forms.[0-9]*.nupkg)
[[ ${#packages[@]} -eq 1 ]] || fail '需要恰好一个 netpress.samples.forms.<版本>.nupkg'
dotnet_root=$(dirname "$(readlink -f "$(command -v dotnet)")")
bundles=("$dotnet_root"/sdk/*/trustedroots/codesignctl.pem)
[[ ${#bundles[@]} -gt 0 ]] || fail 'SDK 中没有 trustedroots/codesignctl.pem'
for bundle in "${bundles[@]}"; do [[ -f $bundle && -w $bundle ]] || fail "信任 bundle 不可写：$bundle"; done
[[ -d /usr/local/share/ca-certificates ]] || fail '缺少容器 CA 安装目录'

work=$(mktemp -d /tmp/netpress-signed-smoke.XXXXXXXX)
printf 'Evidence: %s\n' "$work"
trap 'status=$?; if ((status != 0)); then printf "FAIL (exit %s), evidence: %s\n" "$status" "$work" >&2; fi' EXIT
mkdir -p "$work/ca" "$work/signed" "$work/site/themes/smoke/templates"
export DOTNET_CLI_HOME="$work/dotnet-home" DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
# 离线验证证书链；本烟测不提供外部时间戳或在线吊销结论。
export NUGET_CERT_REVOCATION_MODE=offline
openssl req -x509 -newkey rsa:3072 -nodes -sha256 -days 2 \
    -subj '/CN=NetPress Disposable Smoke Root' \
    -addext 'basicConstraints=critical,CA:TRUE,pathlen:0' \
    -addext 'keyUsage=critical,keyCertSign,cRLSign' \
    -keyout "$work/ca/root.key" -out "$work/ca/root.crt" >"$work/ca/root.log" 2>&1
openssl req -new -newkey rsa:3072 -nodes -sha256 \
    -subj '/CN=NetPress Disposable Smoke Signer' \
    -keyout "$work/ca/leaf.key" -out "$work/ca/leaf.csr" >"$work/ca/leaf.log" 2>&1
cat >"$work/ca/leaf.ext" <<'EOF'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
extendedKeyUsage=codeSigning
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid,issuer
EOF
openssl x509 -req -in "$work/ca/leaf.csr" -CA "$work/ca/root.crt" -CAkey "$work/ca/root.key" \
    -CAcreateserial -days 1 -sha256 -extfile "$work/ca/leaf.ext" -out "$work/ca/leaf.crt" >"$work/ca/issue.log" 2>&1
export NETPRESS_SMOKE_PFX_PASSWORD
NETPRESS_SMOKE_PFX_PASSWORD=$(openssl rand -hex 24)
openssl pkcs12 -export -inkey "$work/ca/leaf.key" -in "$work/ca/leaf.crt" -certfile "$work/ca/root.crt" \
    -passout env:NETPRESS_SMOKE_PFX_PASSWORD -out "$work/ca/signer.pfx"
fingerprint=$(openssl x509 -in "$work/ca/leaf.crt" -noout -fingerprint -sha256 | sed 's/.*=//' | tr -d ':' | tr '[:upper:]' '[:lower:]')
[[ $fingerprint =~ ^[0-9a-f]{64}$ ]] || fail '签名证书 SHA-256 指纹无效'
cp "$work/ca/root.crt" /usr/local/share/ca-certificates/netpress-disposable-smoke.crt
update-ca-certificates >"$work/ca/update-trust.log" 2>&1
printf 'System trust: /etc/ssl/certs/ca-certificates.crt\n' | tee "$work/trust-paths.log"
for bundle in "${bundles[@]}"; do
    cat "$work/ca/root.crt" >>"$bundle"
    printf 'SDK code signing trust: %s\n' "$bundle" | tee -a "$work/trust-paths.log"
done
openssl verify -purpose any -CAfile /etc/ssl/certs/ca-certificates.crt "$work/ca/leaf.crt" | tee "$work/ca/verify-chain.log"
dotnet nuget sign "${packages[0]}" --certificate-path "$work/ca/signer.pfx" \
    --certificate-password "$NETPRESS_SMOKE_PFX_PASSWORD" --output "$work/signed" >"$work/sign.log" 2>&1 \
    || { cat "$work/sign.log" >&2; fail 'NuGet 实际签名失败'; }
unset NETPRESS_SMOKE_PFX_PASSWORD
signed=("$work"/signed/*.nupkg)
[[ ${#signed[@]} -eq 1 ]] || fail '签名后包文件数量错误'

# 空站点使用最小主题；后续安装、启用和清单查询均走实际 CLI。
cat >"$work/site/themes/smoke/theme.json" <<'EOF'
{"id":"smoke","name":"签名烟测","version":"1.0.0","author":"NetPress","description":"一次性签名验收主题"}
EOF
printf '<p>signed package smoke</p>\n' >"$work/site/themes/smoke/templates/index.liquid"
cd "$work/site"
export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development
export DataDirectory="$work/site/data" Database__Provider=sqlite
export ConnectionStrings__netpress="Data Source=$work/site/data/netpress.db"
export Plugins__RequireSignedPackages=true Plugins__TrustedSigners__0="$fingerprint"
export Plugins__AuditVulnerabilities=false Plugins__WatchDevPaths=false
export Plugins__InstallDirectory="$work/site/plugins" Plugins__ShadowCopyDirectory="$work/site/shadow"
export Identity__AllowInsecureOAuth=true Themes__Path="$work/site/themes"
cli() {
    local log=$1; shift
    dotnet /cli/netpress.dll "$@" >"$work/$log.log" 2>&1 || { cat "$work/$log.log" >&2; return 1; }
    cat "$work/$log.log"
}
cli init install --name '签名烟测' --theme smoke --url http://localhost:5080
cli trusted-install plugin install "${signed[0]}" --no-audit --enable
grep -F '受信任，证书链通过' "$work/trusted-install.log" >/dev/null || fail '真实安装未报告受信签名及有效证书链'
grep -F "$fingerprint" "$work/trusted-install.log" >/dev/null || fail '真实安装的签名指纹不符'
cli installed plugin installed
grep -F 'netpress.samples.forms' "$work/installed.log" >/dev/null || fail '已安装清单缺少 Forms'
cli enabled plugin list
grep -F '[启用] netpress.samples.forms ' "$work/enabled.log" >/dev/null || fail 'Forms 没有实际启用'

reject() {
    local label=$1 package=$2 reason=$3
    export Plugins__InstallDirectory="$work/rejected-$label"
    if dotnet /cli/netpress.dll plugin install "$package" --no-audit --force >"$work/$label.log" 2>&1; then
        fail "$label 应拒绝却成功"
    fi
    cat "$work/$label.log"
    grep -F 'signature' "$work/$label.log" >/dev/null || fail "$label 不是签名错误"
    grep -F "$reason" "$work/$label.log" >/dev/null || fail "$label 拒绝原因不符"
    [[ -z $(find "$Plugins__InstallDirectory" -name install.json -print 2>/dev/null) ]] || fail "$label 拒绝后仍留下安装记录"
}
export Plugins__TrustedSigners__0=0000000000000000000000000000000000000000000000000000000000000000
reject untrusted "${signed[0]}" '不在受信任发布者列表里'
export Plugins__TrustedSigners__0="$fingerprint"
reject unsigned "${packages[0]}" '包没有签名'
printf 'PASS: 私有 CA 受信签名包安装/启用/清单；错误指纹及无签名包（含 --force）均被真实管线拒绝。\n离线证书链验收；不覆盖在线吊销、外部时间戳或公有证书。\n' | tee "$work/result.log"
