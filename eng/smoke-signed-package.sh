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
for tool in dotnet openssl update-ca-certificates mktemp mkdir cp cat grep sed tr tee readlink dirname find sha256sum; do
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
# 插件和模板主题复用同一张一次性证书；输出目录由调用方隔离。
sign_package() {
    local package=$1 output=$2 log=$3
    mkdir -p "$output"
    dotnet nuget sign "$package" --certificate-path "$work/ca/signer.pfx" \
        --certificate-password "$NETPRESS_SMOKE_PFX_PASSWORD" --output "$output" >"$work/$log.log" 2>&1 \
        || { cat "$work/$log.log" >&2; fail "NuGet 实际签名失败：$log"; }
}
sign_package "${packages[0]}" "$work/signed" sign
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
export Themes__InstallDirectory="$work/site/installed-themes"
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
# 同一站点先验本地文件包替换，再验本地 NuGet 文件源的真正 theme update。
export Plugins__InstallDirectory="$work/site/plugins"
theme_id=signed-smoke
for version in 1.0.0 2.0.0 3.0.0; do
    source="$work/theme-source/$version"
    mkdir -p "$source/templates"
    printf '{"id":"%s","name":"受信主题烟测","version":"%s","author":"NetPress","description":"一次性模板主题签名验收"}\n' "$theme_id" "$version" >"$source/theme.json"
    printf '<p>signed theme %s</p>\n' "$version" >"$source/templates/index.liquid"
    cli "theme-pack-$version" theme pack "$source" --nupkg --output "$work/theme-unsigned/$theme_id.$version.nupkg"
    sign_package "$work/theme-unsigned/$theme_id.$version.nupkg" "$work/theme-signed" "theme-sign-$version"
done
theme_root="$Themes__InstallDirectory/$theme_id"
assert_theme() {
    local label=$1 version=$2 package=$3 pointer hash
    hash=$(sha256sum "$package"); hash=${hash%% *}
    pointer=$(cat "$theme_root/current")
    [[ $pointer == "${version}_${hash:0:8}" ]] || fail "$label 实际 current 指针不符：$pointer"
    grep -E '"version"[[:space:]]*:[[:space:]]*"'"$version"'"' "$theme_root/$pointer/theme.json" >/dev/null || fail "$label 实际主题版本不符"
    grep -F "$hash" "$theme_root/$pointer/install.json" >/dev/null || fail "$label 安装记录哈希不符"
    grep -F "$fingerprint" "$theme_root/$pointer/install.json" >/dev/null || fail "$label 安装记录签名指纹不符"
    cli "$label-list" theme list
    grep -F "[当前] $theme_id $version " "$work/$label-list.log" >/dev/null || fail "$label 活动主题/版本不符"
    cli "$label-installed" theme installed
    grep -F "$theme_id $version" "$work/$label-installed.log" >/dev/null || fail "$label 安装清单版本不符"
    printf 'Theme evidence [%s]: active=%s version=%s current=%s sha256=%s\n' "$label" "$theme_id" "$version" "$pointer" "$hash"
}
cli theme-trusted-install theme install "$work/theme-signed/$theme_id.1.0.0.nupkg" --no-audit --activate
grep -F '受信任，证书链通过' "$work/theme-trusted-install.log" >/dev/null || fail '主题安装未报告受信签名及有效证书链'
assert_theme theme-initial 1.0.0 "$work/theme-signed/$theme_id.1.0.0.nupkg"
cli theme-trusted-replace theme install "$work/theme-signed/$theme_id.2.0.0.nupkg" --no-audit --replace
grep -F '受信任，证书链通过' "$work/theme-trusted-replace.log" >/dev/null || fail '主题替换未报告受信签名及有效证书链'
grep -F '已按新版本重建 Shell' "$work/theme-trusted-replace.log" >/dev/null || fail '活动主题替换未重建 Shell'
assert_theme theme-replaced 2.0.0 "$work/theme-signed/$theme_id.2.0.0.nupkg"
accepted_pointer=$(cat "$theme_root/current")
accepted_files=$(sha256sum "$theme_root/$accepted_pointer/theme.json" "$theme_root/$accepted_pointer/install.json" "$theme_root/$accepted_pointer/package.nupkg" "$theme_root/$accepted_pointer/templates/index.liquid")
reject_theme() {
    local label=$1 reason=$2; shift 2
    if dotnet /cli/netpress.dll "$@" >"$work/$label.log" 2>&1; then
        fail "$label 应拒绝却成功"
    fi
    cat "$work/$label.log"
    grep -F 'signature' "$work/$label.log" >/dev/null || fail "$label 不是签名错误"
    grep -F "$reason" "$work/$label.log" >/dev/null || fail "$label 拒绝原因不符"
    [[ $(cat "$theme_root/current") == "$accepted_pointer" ]] || fail "$label 改动了已激活版本的指针"
    [[ $(sha256sum "$theme_root/$accepted_pointer/theme.json" "$theme_root/$accepted_pointer/install.json" "$theme_root/$accepted_pointer/package.nupkg" "$theme_root/$accepted_pointer/templates/index.liquid") == "$accepted_files" ]] || fail "$label 改动了已激活主题文件"
    [[ -z $(find "$theme_root" -type d -name '3.0.0_*' -print) ]] || fail "$label 拒绝后仍解出了候选版本"
    assert_theme "$label-retained" 2.0.0 "$work/theme-signed/$theme_id.2.0.0.nupkg"
    printf 'Theme rejection [%s]: signature rejected; activated 2.0.0 retained\n' "$label"
}
export Plugins__TrustedSigners__0=0000000000000000000000000000000000000000000000000000000000000000
reject_theme theme-untrusted '不在受信任发布者列表里' theme install "$work/theme-signed/$theme_id.3.0.0.nupkg" --no-audit --replace --force
export Plugins__TrustedSigners__0="$fingerprint"
reject_theme theme-unsigned '包没有签名' theme install "$work/theme-unsigned/$theme_id.3.0.0.nupkg" --no-audit --replace --force
# 来源安装记录必须由包 ID 安装产生；文件替换的 upload 记录不能用于源端更新。
export Plugins__Sources__0__Name=local Plugins__Sources__0__Url="$work/theme-signed"
cli theme-source-install theme install "$theme_id" --source local --version 1.0.0 --no-audit --replace --activate
assert_theme theme-source-initial 1.0.0 "$work/theme-signed/$theme_id.1.0.0.nupkg"
grep -F '来源 local' "$work/theme-source-initial-installed.log" >/dev/null || fail '来源安装未记录 local'
cli theme-source-update theme update "$theme_id" --version 2.0.0
grep -F '受信任，证书链通过' "$work/theme-source-update.log" >/dev/null || fail '源端主题更新未报告受信签名及有效证书链'
grep -F '已按新版本重建 Shell' "$work/theme-source-update.log" >/dev/null || fail '源端活动主题更新未重建 Shell'
assert_theme theme-source-updated 2.0.0 "$work/theme-signed/$theme_id.2.0.0.nupkg"
grep -F '来源 local' "$work/theme-source-updated-installed.log" >/dev/null || fail '源端更新未记录 local'
accepted_pointer=$(cat "$theme_root/current")
accepted_files=$(sha256sum "$theme_root/$accepted_pointer/theme.json" "$theme_root/$accepted_pointer/install.json" "$theme_root/$accepted_pointer/package.nupkg" "$theme_root/$accepted_pointer/templates/index.liquid")
export Plugins__TrustedSigners__0=0000000000000000000000000000000000000000000000000000000000000000
reject_theme theme-source-untrusted '不在受信任发布者列表里' theme update "$theme_id" --version 3.0.0
export Plugins__TrustedSigners__0="$fingerprint" Plugins__Sources__0__Url="$work/theme-unsigned"
reject_theme theme-source-unsigned '包没有签名' theme update "$theme_id" --version 3.0.0
# 只改写隔离副本的清单版本，复用 Forms 实际程序集；不是发布新插件或构建 NetPress。
mkdir -p "$work/repack" "$work/plugin-unsigned"
cat >"$work/repack/Repack.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>
EOF
printf '<configuration><packageSources><clear /></packageSources></configuration>\n' >"$work/repack/NuGet.Config"
cat >"$work/repack/Program.cs" <<'EOF'
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
// 版本只用于隔离的来源更新验收，程序集字节保持与原始 Forms 包一致。
using var input = ZipFile.OpenRead(args[0]);
foreach (var version in new[] { "1.0.0", "2.0.0", "3.0.0" })
{
    using var output = ZipFile.Open(Path.Combine(args[1], $"netpress.samples.forms.{version}.nupkg"), ZipArchiveMode.Create);
    foreach (var entry in input.Entries)
    {
        using var source = entry.Open();
        using var target = output.CreateEntry(entry.FullName).Open();
        if (entry.FullName == "plugin.json")
        {
            var manifest = JsonNode.Parse(source)!;
            manifest["version"] = version;
            using var writer = new StreamWriter(target);
            writer.Write(manifest.ToJsonString());
        }
        else if (entry.FullName.EndsWith(".nuspec", System.StringComparison.OrdinalIgnoreCase))
        {
            var spec = XDocument.Load(source);
            spec.Descendants().Single(e => e.Name.LocalName == "metadata").Elements().Single(e => e.Name.LocalName == "version").Value = version;
            spec.Save(target);
        }
        else { source.CopyTo(target); }
    }
}
EOF
dotnet build "$work/repack/Repack.csproj" --configfile "$work/repack/NuGet.Config" -o "$work/repack/bin" >"$work/repack.log" 2>&1 \
    || { cat "$work/repack.log" >&2; fail '离线 Forms 验收副本工具构建失败'; }
dotnet "$work/repack/bin/Repack.dll" "${packages[0]}" "$work/plugin-unsigned"
for version in 1.0.0 2.0.0 3.0.0; do
    sign_package "$work/plugin-unsigned/netpress.samples.forms.$version.nupkg" "$work/plugin-signed" "plugin-sign-$version"
done
unset NETPRESS_SMOKE_PFX_PASSWORD
export Plugins__Sources__0__Url="$work/plugin-signed"
cli plugin-source-disable plugin disable netpress.samples.forms
cli plugin-source-install plugin install netpress.samples.forms --source local --version 1.0.0 --no-audit --enable
cli plugin-source-update plugin update netpress.samples.forms --version 2.0.0
grep -F '已更新 netpress.samples.forms：1.0.0 → 2.0.0' "$work/plugin-source-update.log" >/dev/null || fail 'Forms 未真正从源切换版本'
plugin_current="$Plugins__InstallDirectory/netpress.samples.forms/2.0.0"
plugin_hash=$(sha256sum "$work/plugin-signed/netpress.samples.forms.2.0.0.nupkg"); plugin_hash=${plugin_hash%% *}
grep -F "$plugin_hash" "$plugin_current/install.json" >/dev/null || fail 'Forms 更新包哈希不符'
grep -F "$fingerprint" "$plugin_current/install.json" >/dev/null || fail 'Forms 更新签名指纹不符'
plugin_files=$(sha256sum "$plugin_current/plugin.json" "$plugin_current/install.json" "$plugin_current/package.nupkg" "$plugin_current/NetPress.Samples.Forms.dll")
reject_plugin_update() {
    local label=$1 reason=$2
    if dotnet /cli/netpress.dll plugin update netpress.samples.forms --version 3.0.0 >"$work/$label.log" 2>&1; then
        fail "$label 应拒绝却成功"
    fi
    cat "$work/$label.log"
    grep -F "$reason" "$work/$label.log" >/dev/null || fail "$label 拒绝原因不符"
    [[ ! -d "$Plugins__InstallDirectory/netpress.samples.forms/3.0.0" ]] || fail "$label 拒绝后仍解出了候选版本"
    [[ $(sha256sum "$plugin_current/plugin.json" "$plugin_current/install.json" "$plugin_current/package.nupkg" "$plugin_current/NetPress.Samples.Forms.dll") == "$plugin_files" ]] || fail "$label 改动了已激活插件文件"
    # Check 读取 Shell 描述里的启用版本；插件列表会同时列出保留的旧版本。
    cli "$label-check" plugin updates --check
    grep -F 'netpress.samples.forms 2.0.0 → 3.0.0' "$work/$label-check.log" >/dev/null || fail "$label 未保留活动插件 2.0.0"
    printf 'Plugin rejection [%s]: activated Forms 2.0.0 retained; package sha256=%s\n' "$label" "$plugin_hash"
}
export Plugins__TrustedSigners__0=0000000000000000000000000000000000000000000000000000000000000000
reject_plugin_update plugin-source-untrusted '不在受信任发布者列表里'
export Plugins__TrustedSigners__0="$fingerprint" Plugins__Sources__0__Url="$work/plugin-unsigned"
reject_plugin_update plugin-source-unsigned '包没有签名'
printf 'PASS: 私有 CA 受信插件安装/启用；模板主题文件替换及真实本地源 theme update、Forms plugin update 均从 1.0.0 到 2.0.0；错误指纹及无签名候选 3.0.0 被拒绝，活动版本及文件保持 2.0.0（文件替换含 --force）。\n离线证书链验收；不覆盖在线吊销、外部时间戳或公有证书。\n' | tee "$work/result.log"
