#Requires -Version 5.1
<#
.SYNOPSIS
  验证 dotnet new netpress-plugin / netpress-theme 模板：生成的插件能用打包出来的 NetPress.Plugin.Sdk 与 NetPress.Sdk 编译并打包。
.DESCRIPTION
  1. dotnet pack 整个解决方案到 PackagesDir（-SkipPack 跳过）：生成的测试项目要从本地包源还原
     NetPress.Testing 及它依赖的全部子系统包，插件间依赖那一步还要 Events 示例的插件包
     （netpress.samples.events），所以不能只打那三个包；
  2. 安装模板包，在临时目录生成 Acme.Events 插件，用本地包源还原、构建、打包；
  3. 检查输出里的 plugin.json 已同步版本、nupkg 按插件 ID 命名（acme.events.<版本>.nupkg）且含 plugin.json；
  4. 跑生成的测试项目（tests/Acme.Events.Tests）：模板带的冒烟测试要在用户机器上用普通 dotnet test 跑通；
  5. 插件间依赖（PluginReference）：让 Acme.Events 依赖 Events 示例，只拿它清单 exports 里的契约程序集编译，
     契约既不进输出目录也不进包；两个反例确认主程序集看不见（CS0234）、清单没声明依赖会被拦住（NP1005）；
  6. 生成主题模板并检查 theme.json；
  7. 卸载模板、删除临时目录。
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

# 反例：构建必须失败，且输出里带上指定错误码。Invoke-Step 碰到非零退出码就抛，所以反例直接调 dotnet build，
# 自己看 $LASTEXITCODE。标题里写出预期的错误码，日志才读得懂。
function Assert-BuildFails([string]$Title, [string]$ExpectedCode, [string]$ProjectDir) {
    Write-Host ""
    Write-Host "== $Title（预期构建失败，错误码 $ExpectedCode） ==" -ForegroundColor Cyan
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try { $output = (& dotnet build $ProjectDir -c $Configuration --nologo 2>&1 | Out-String) }
    finally { $ErrorActionPreference = $previous }
    $exit = $LASTEXITCODE
    Write-Host $output
    if ($exit -eq 0) { throw "$Title：构建本应失败（预期 $ExpectedCode），实际退出码为 0。" }
    if ($output -notmatch $ExpectedCode) { throw "$Title：构建确实失败了（退出码 $exit），但输出里没有预期的 $ExpectedCode。" }
    Write-Host "如期失败：退出码 $exit，输出里有 $ExpectedCode。" -ForegroundColor Green
}

# 写文本文件：UTF-8 无 BOM，中文原样留着
function Write-TextFile([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

# 读文本文件：按 UTF-8（有 BOM 就按 BOM）解码。Windows PowerShell 5.1 的 Get-Content -Raw 不带 -Encoding
# 时按系统 ANSI 代码页解码，模板生成的无 BOM UTF-8 文件里的中文会被 GBK 解码器连着后一个 ASCII 字节一起吃掉
# （改完写回去就变成 <Description>…/Description>，MSB4025）。
function Read-TextFile([string]$Path) {
    return [System.IO.File]::ReadAllText($Path)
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

# 插件间依赖那一步要引用 Events 示例的插件包。插件包的 ID 就是清单里的插件 ID（小写），
# -SkipPack 时本地包源必须已经有它（CI 的解决方案打包会产出，samples 是 IsPackable）——缺了就在这里早失败，
# 不要等到还原时才报「找不到包」。-clike 是大小写敏感的：id 改小写之前的旧包（NetPress.Samples.Events.*）不算。
$eventsPackage = Get-ChildItem $PackagesDir -Filter "netpress.samples.events.*.nupkg" |
    Where-Object { $_.Name -clike "netpress.samples.events.*" -and $_.Name -notlike "*.symbols.nupkg" } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $eventsPackage) {
    $available = (Get-ChildItem $PackagesDir -Filter "*.nupkg" | ForEach-Object { $_.Name }) -join ", "
    throw "在 $PackagesDir 里找不到 netpress.samples.events.*.nupkg：插件间依赖（PluginReference）这一步要用 Events 示例的插件包。`n现有：$available"
}
$eventsVersion = $eventsPackage.BaseName.Substring("netpress.samples.events.".Length)
Write-Host "Events 示例插件包：$($eventsPackage.Name)（版本 $eventsVersion）"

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

    $manifest = Read-TextFile (Join-Path $pluginDir "plugin.json")
    if ($manifest -notmatch '"id":\s*"acme.events"') { throw "生成的 plugin.json 里 id 应为 acme.events：`n$manifest" }
    if (-not (Test-Path (Join-Path $pluginDir "AcmeEventsPlugin.cs"))) { throw "入口类文件应重命名为 AcmeEventsPlugin.cs" }
    $csproj = Read-TextFile (Join-Path $pluginDir "Acme.Events.csproj")
    if ($csproj -notmatch [regex]::Escape("NetPress.Plugin.Sdk/$version")) { throw "csproj 应引用 NetPress.Plugin.Sdk/$version：`n$csproj" }

    Invoke-Step "构建插件" { dotnet build $pluginDir -c $Configuration --nologo }

    $outManifest = Get-ChildItem (Join-Path $pluginDir "bin") -Recurse -Filter "plugin.json" | Select-Object -First 1
    if (-not $outManifest) { throw "输出目录里没有 plugin.json" }
    $outDir = Split-Path $outManifest.FullName
    $synced = Read-TextFile $outManifest.FullName
    if ($synced -notmatch '"version":\s*"0\.1\.0"') { throw "输出的 plugin.json 版本应同步为 0.1.0：`n$synced" }
    if ($synced -notmatch '"assembly":\s*"Acme\.Events\.dll"') { throw "输出的 plugin.json assembly 应为 Acme.Events.dll：`n$synced" }
    $sdkCopied = Get-ChildItem $outDir -Filter "NetPress.Sdk.dll"
    if ($sdkCopied) { throw "共享程序集 NetPress.Sdk.dll 不应复制到插件输出目录" }

    # 模板带的测试项目：用户机器上没有仓库的 global.json（也就没有 Microsoft.Testing.Platform 运行器配置），
    # 所以它必须能用普通 dotnet test 跑通，并且只从本地包源 + nuget.org 还原
    $testDir = Join-Path $pluginDir "tests/Acme.Events.Tests"
    $testProject = Join-Path $testDir "Acme.Events.Tests.csproj"
    if (-not (Test-Path $testProject)) { throw "测试项目应为 tests/Acme.Events.Tests/Acme.Events.Tests.csproj" }
    if (-not (Test-Path (Join-Path $testDir "AcmeEventsPluginTests.cs"))) { throw "测试文件应重命名为 AcmeEventsPluginTests.cs" }
    $testCsproj = Read-TextFile $testProject
    if ($testCsproj -notmatch [regex]::Escape("Include=""NetPress.Testing"" Version=""$version""")) { throw "测试项目应引用 NetPress.Testing $version：`n$testCsproj" }
    Invoke-Step "核对仓库外消费者的传递依赖安全公告" { dotnet restore $testProject --force-evaluate -p:NuGetAuditMode=all "-p:WarningsAsErrors=NU1902%3BNU1903%3BNU1904" --nologo }
    Invoke-Step "跑生成的测试项目" { dotnet test $testProject -c $Configuration --no-restore --nologo }

    $packOut = Join-Path $work "packages"
    Invoke-Step "打包已构建的插件" { dotnet pack $pluginDir -c $Configuration --no-build -o $packOut --nologo }
    # 插件包的 ID 是清单里的插件 ID，不是程序集名：acme.events.0.1.0.nupkg（-clike 大小写敏感，Acme.Events.* 不算）
    $pluginPackage = Get-ChildItem $packOut -Filter "*.nupkg" | Where-Object { $_.Name -clike "acme.events.*" } | Select-Object -First 1
    if (-not $pluginPackage) { throw "没有产出 acme.events.*.nupkg（包 ID 应为小写的插件 ID），实际：$((Get-ChildItem $packOut -Filter '*.nupkg' | ForEach-Object { $_.Name }) -join ', ')" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($pluginPackage.FullName)
    try {
        $entries = $zip.Entries | ForEach-Object { $_.FullName }
        if ($entries -notcontains "plugin.json") { throw "插件包根目录应有 plugin.json，实际：$($entries -join ', ')" }
        if (-not ($entries | Where-Object { $_ -like "lib/net10.0/Acme.Events.dll" })) { throw "插件包应含 lib/net10.0/Acme.Events.dll，实际：$($entries -join ', ')" }
        if ($entries | Where-Object { $_ -like "lib/*/NetPress.Sdk.dll" }) { throw "插件包不应含共享程序集 NetPress.Sdk.dll" }
    }
    finally { $zip.Dispose() }

    # ---- 插件间依赖（PluginReference）：依赖方只看得见被依赖插件 exports 里的契约程序集 ----
    Write-Host ""
    Write-Host "== 插件间依赖（PluginReference）：让 Acme.Events 依赖 Events 示例 ==" -ForegroundColor Cyan

    # 1. 清单里声明依赖：没有这一条，NetPressApplyPluginReferences 会报 NP1005（下面反例 2 验证）
    $manifestPath = Join-Path $pluginDir "plugin.json"
    $manifestText = Read-TextFile $manifestPath
    $manifestWithDeps = $manifestText -replace '"assembly"\s*:', ('"dependencies": { "netpress.samples.events": "*" },' + "`r`n  " + '"assembly":')
    if ($manifestWithDeps -notmatch '"dependencies"') { throw "没能往 plugin.json 里插入 dependencies：`n$manifestText" }
    Write-TextFile $manifestPath $manifestWithDeps

    # 2. csproj 里引用 Events 的插件包：Include 写插件 ID，版本取本地包源里那一个
    $csprojPath = Join-Path $pluginDir "Acme.Events.csproj"
    $csprojText = Read-TextFile $csprojPath
    $withPluginReference = $csprojText -replace '</Project>\s*$', ("  <ItemGroup>`r`n    <PluginReference Include=`"netpress.samples.events`" Version=`"$eventsVersion`" />`r`n  </ItemGroup>`r`n`r`n</Project>`r`n")
    if ($withPluginReference -notmatch "PluginReference") { throw "没能往 csproj 里插入 PluginReference：`n$csprojText" }
    Write-TextFile $csprojPath $withPluginReference

    # 3. 只用契约程序集里的类型
    Write-TextFile (Join-Path $pluginDir "Reminder.cs") @"
using NetPress.Samples.Events.Contracts;

namespace Acme.Events;

/// <summary>只用 Events 导出的契约：编译期引用，运行期那一份由 Events 的加载上下文提供。</summary>
internal static class Reminder
{
    public static string Describe(IEventCalendar calendar) => calendar.GetType().Name + " / " + EventsContracts.PluginId;
}
"@

    Invoke-Step "构建依赖 Events 的插件" { dotnet build $pluginDir -c $Configuration --nologo }

    # 契约只在编译期可见：输出目录里不该有被依赖插件的任何程序集
    foreach ($leaked in @("NetPress.Samples.Events.Contracts.dll", "NetPress.Samples.Events.dll")) {
        if (Test-Path (Join-Path $outDir $leaked)) { throw "PluginReference 只在编译期可见：$leaked 不应出现在插件输出目录 $outDir" }
    }

    $packOutWithDependency = Join-Path $work "packages-pluginref"
    Invoke-Step "打包依赖 Events 的插件" { dotnet pack $pluginDir -c $Configuration -o $packOutWithDependency --nologo }
    $dependentPackage = Get-ChildItem $packOutWithDependency -Filter "*.nupkg" | Where-Object { $_.Name -clike "acme.events.*" } | Select-Object -First 1
    if (-not $dependentPackage) { throw "没有产出 acme.events.*.nupkg（带 PluginReference）" }
    $dependentZip = [System.IO.Compression.ZipFile]::OpenRead($dependentPackage.FullName)
    try {
        $dependentEntries = $dependentZip.Entries | ForEach-Object { $_.FullName }
        if (-not ($dependentEntries | Where-Object { $_ -like "lib/net10.0/Acme.Events.dll" })) { throw "插件包应含 lib/net10.0/Acme.Events.dll，实际：$($dependentEntries -join ', ')" }
        if ($dependentEntries | Where-Object { $_ -like "*NetPress.Samples.Events*.dll" }) { throw "插件包不应含被依赖插件的程序集（契约与主程序集都不进包），实际：$($dependentEntries -join ', ')" }
    }
    finally { $dependentZip.Dispose() }

    # 反例 1：EventsPlugin 在 Events 的主程序集里，不在清单 exports 里 —— 编译期就该看不见
    $leakSource = Join-Path $pluginDir "MainAssemblyLeak.cs"
    Write-TextFile $leakSource @"
// 反例：EventsPlugin 在 Events 的主程序集里，不在清单 exports 里，依赖方不该看得见
internal static class MainAssemblyLeak
{
    public static string Name => typeof(NetPress.Samples.Events.EventsPlugin).Name;
}
"@
    Assert-BuildFails "反例 1：用 Events 主程序集里的 EventsPlugin" "CS0234|CS0246" $pluginDir
    Remove-Item $leakSource

    # 反例 2：清单里不声明依赖 → NP1005
    Write-TextFile $manifestPath $manifestText
    Assert-BuildFails "反例 2：清单的 dependencies 里没有 netpress.samples.events" "NP1005" $pluginDir
    Write-TextFile $manifestPath $manifestWithDeps

    Invoke-Step "两个反例收拾干净后重新构建" { dotnet build $pluginDir -c $Configuration --nologo }

    $themeDir = Join-Path $work "demo-theme"
    Invoke-Step "生成主题 demo-theme" { dotnet new netpress-theme -n demo-theme -o $themeDir --themeName "Demo Theme" }
    $theme = Read-TextFile (Join-Path $themeDir "theme.json")
    if ($theme -notmatch '"id":\s*"demo-theme"') { throw "theme.json 的 id 应为 demo-theme：`n$theme" }
    if ($theme -notmatch '"name":\s*"Demo Theme"') { throw "theme.json 的 name 应为 Demo Theme：`n$theme" }
    if (-not (Test-Path (Join-Path $themeDir "templates/index.liquid"))) { throw "主题应含 templates/index.liquid" }

    Write-Host ""
    Write-Host "模板验证通过：Acme.Events 可编译、测试可跑、可打包成 $($pluginPackage.Name)，PluginReference 只拿到 Events 的契约程序集；demo-theme 已生成。" -ForegroundColor Green
}
finally {
    dotnet new uninstall NetPress.Templates | Out-Null
    if (-not $KeepTemp) { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
}
