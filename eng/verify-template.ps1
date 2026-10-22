#Requires -Version 5.1
<#
.SYNOPSIS
  验证 dotnet new netpress-plugin / netpress-theme 模板：生成的插件能用打包出来的 NetPress.Plugin.Sdk 与 NetPress.Sdk 编译并打包。
.DESCRIPTION
  1. dotnet pack 整个解决方案到 PackagesDir（-SkipPack 跳过）：生成的测试项目要从本地包源还原
     NetPress.Testing 及它依赖的全部子系统包，所以不能只打那三个包；
  2. 安装模板包，在临时目录生成 Acme.Events 插件，用本地包源还原、构建、打包；
  3. 检查输出里的 plugin.json 已同步版本、nupkg 含 plugin.json；
  4. 跑生成的测试项目（tests/Acme.Events.Tests）：模板带的冒烟测试要在用户机器上用普通 dotnet test 跑通；
  5. 生成主题模板并检查 theme.json；
  6. 卸载模板、删除临时目录。
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$PackagesDir = "",
    [switch]$SkipPack,
    [switch]$KeepTemp
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $PackagesDir) { $PackagesDir = Join-Path $root "artifacts/packages" }
$PackagesDir = [System.IO.Path]::GetFullPath($PackagesDir)

function Invoke-Step([string]$Title, [scriptblock]$Action) {
    Write-Host ""
    Write-Host "== $Title ==" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "步骤失败（退出码 $LASTEXITCODE）：$Title" }
}

if (-not $SkipPack) {
    # 整个解决方案：NetPress.Testing 的依赖（Kernel、Data、Content、Routing、Theming、Blocks、Identity、Media、Jobs、Api）
    # 也必须进本地包源，否则生成的测试项目还原不了
    Invoke-Step "打包整个解决方案" { dotnet pack (Join-Path $root "NetPress.slnx") -c $Configuration -o $PackagesDir --nologo }
}

$sdkPackage = Get-ChildItem $PackagesDir -Filter "NetPress.Plugin.Sdk.*.nupkg" | Where-Object { $_.Name -notlike "*.symbols.nupkg" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $sdkPackage) { throw "在 $PackagesDir 里找不到 NetPress.Plugin.Sdk.*.nupkg" }
$version = $sdkPackage.BaseName.Substring("NetPress.Plugin.Sdk.".Length)
$templatePackage = Get-ChildItem $PackagesDir -Filter "NetPress.Templates.*.nupkg" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $templatePackage) { throw "在 $PackagesDir 里找不到 NetPress.Templates.*.nupkg" }
Write-Host "插件 SDK 版本：$version"

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("netpress-template-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null
Write-Host "临时目录：$work"

try {
    Invoke-Step "安装模板包" { dotnet new install $templatePackage.FullName --force }

    $pluginDir = Join-Path $work "Acme.Events"
    Invoke-Step "生成插件 Acme.Events" { dotnet new netpress-plugin -n Acme.Events -o $pluginDir --netpressVersion $version }

    $nugetConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="netpress-local" value="$PackagesDir" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"@
    Set-Content -Path (Join-Path $pluginDir "nuget.config") -Value $nugetConfig -Encoding UTF8

    $manifest = Get-Content (Join-Path $pluginDir "plugin.json") -Raw
    if ($manifest -notmatch '"id":\s*"acme.events"') { throw "生成的 plugin.json 里 id 应为 acme.events：`n$manifest" }
    if (-not (Test-Path (Join-Path $pluginDir "AcmeEventsPlugin.cs"))) { throw "入口类文件应重命名为 AcmeEventsPlugin.cs" }
    $csproj = Get-Content (Join-Path $pluginDir "Acme.Events.csproj") -Raw
    if ($csproj -notmatch [regex]::Escape("NetPress.Plugin.Sdk/$version")) { throw "csproj 应引用 NetPress.Plugin.Sdk/$version：`n$csproj" }

    Invoke-Step "构建插件" { dotnet build $pluginDir -c $Configuration --nologo }

    $outManifest = Get-ChildItem (Join-Path $pluginDir "bin") -Recurse -Filter "plugin.json" | Select-Object -First 1
    if (-not $outManifest) { throw "输出目录里没有 plugin.json" }
    $synced = Get-Content $outManifest.FullName -Raw
    if ($synced -notmatch '"version":\s*"0\.1\.0"') { throw "输出的 plugin.json 版本应同步为 0.1.0：`n$synced" }
    if ($synced -notmatch '"assembly":\s*"Acme\.Events\.dll"') { throw "输出的 plugin.json assembly 应为 Acme.Events.dll：`n$synced" }
    $sdkCopied = Get-ChildItem (Split-Path $outManifest.FullName) -Filter "NetPress.Sdk.dll"
    if ($sdkCopied) { throw "共享程序集 NetPress.Sdk.dll 不应复制到插件输出目录" }

    # 模板带的测试项目：用户机器上没有仓库的 global.json（也就没有 Microsoft.Testing.Platform 运行器配置），
    # 所以它必须能用普通 dotnet test 跑通，并且只从本地包源 + nuget.org 还原
    $testDir = Join-Path $pluginDir "tests/Acme.Events.Tests"
    $testProject = Join-Path $testDir "Acme.Events.Tests.csproj"
    if (-not (Test-Path $testProject)) { throw "测试项目应为 tests/Acme.Events.Tests/Acme.Events.Tests.csproj" }
    if (-not (Test-Path (Join-Path $testDir "AcmeEventsPluginTests.cs"))) { throw "测试文件应重命名为 AcmeEventsPluginTests.cs" }
    $testCsproj = Get-Content $testProject -Raw
    if ($testCsproj -notmatch [regex]::Escape("Include=""NetPress.Testing"" Version=""$version""")) { throw "测试项目应引用 NetPress.Testing $version：`n$testCsproj" }
    Invoke-Step "跑生成的测试项目" { dotnet test $testProject -c $Configuration --nologo }

    $packOut = Join-Path $work "packages"
    Invoke-Step "打包插件" { dotnet pack $pluginDir -c $Configuration -o $packOut --nologo }
    $pluginPackage = Get-ChildItem $packOut -Filter "Acme.Events.*.nupkg" | Select-Object -First 1
    if (-not $pluginPackage) { throw "没有产出 Acme.Events.*.nupkg" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($pluginPackage.FullName)
    try {
        $entries = $zip.Entries | ForEach-Object { $_.FullName }
        if ($entries -notcontains "plugin.json") { throw "插件包根目录应有 plugin.json，实际：$($entries -join ', ')" }
        if (-not ($entries | Where-Object { $_ -like "lib/net10.0/Acme.Events.dll" })) { throw "插件包应含 lib/net10.0/Acme.Events.dll，实际：$($entries -join ', ')" }
        if ($entries | Where-Object { $_ -like "lib/*/NetPress.Sdk.dll" }) { throw "插件包不应含共享程序集 NetPress.Sdk.dll" }
    }
    finally { $zip.Dispose() }

    $themeDir = Join-Path $work "demo-theme"
    Invoke-Step "生成主题 demo-theme" { dotnet new netpress-theme -n demo-theme -o $themeDir --themeName "Demo Theme" }
    $theme = Get-Content (Join-Path $themeDir "theme.json") -Raw
    if ($theme -notmatch '"id":\s*"demo-theme"') { throw "theme.json 的 id 应为 demo-theme：`n$theme" }
    if ($theme -notmatch '"name":\s*"Demo Theme"') { throw "theme.json 的 name 应为 Demo Theme：`n$theme" }
    if (-not (Test-Path (Join-Path $themeDir "templates/index.liquid"))) { throw "主题应含 templates/index.liquid" }

    Write-Host ""
    Write-Host "模板验证通过：Acme.Events 可编译、测试可跑、可打包；demo-theme 已生成。" -ForegroundColor Green
}
finally {
    dotnet new uninstall NetPress.Templates | Out-Null
    if (-not $KeepTemp) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}
