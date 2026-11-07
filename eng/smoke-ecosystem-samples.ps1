#Requires -Version 7.0
<#
.SYNOPSIS
  从回环 HTTP 包地址安装三个生态示例，再用真实宿主验证公开端点。
.DESCRIPTION
  依赖 PowerShell 7、Python 3、dotnet，以及已构建的 Release CLI/Host、三个 nupkg。
  仅在本次运行目录离线编译 Configure 失败夹具；不重建产品或示例包。保留全部证据。
.EXAMPLE
  pwsh -File eng/smoke-ecosystem-samples.ps1 -PackagesDirectory artifacts/ecosystem-samples/packages -VerifyRestore
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackagesDirectory,
    [string]$OutputDirectory = '',
    [string]$PythonExecutable = 'python',
    [switch]$VerifyRestore,
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$packagesPath = (Resolve-Path -LiteralPath $PackagesDirectory).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts/ecosystem-samples' }
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
$runPath = Join-Path $outputRoot ('smoke-' + [Guid]::NewGuid().ToString('N'))
$sitePath = Join-Path $runPath 'site'
$httpPath = Join-Path $runPath 'http'
$cli = Join-Path $repo 'artifacts/bin/NetPress.Cli/release/netpress.dll'
$hostDll = Join-Path $repo 'artifacts/bin/NetPress.Host/release/NetPress.Host.dll'
foreach ($file in @($cli, $hostDll)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "缺少 Release 二进制：$file" }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$python = (Get-Command $PythonExecutable -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$ids = @('netpress.samples.forms', 'netpress.samples.membership', 'netpress.samples.seoenhancements')
$packages = @{}

# 每类只选一个包，包身份和完整性由实际安装管线检查。
foreach ($id in $ids) {
    $pattern = '^' + [regex]::Escape($id) + '\.[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.+-]+)?\.nupkg$'
    $candidates = @(Get-ChildItem -LiteralPath $packagesPath -File -Filter '*.nupkg' |
        Where-Object { $_.Name -cmatch $pattern })
    if ($candidates.Count -ne 1) { throw "$id 需要恰好一个精确命名的 nupkg，找到 $($candidates.Count) 个。" }
    $packages[$id] = $candidates[0]
}
[void][IO.Directory]::CreateDirectory($sitePath)
[void][IO.Directory]::CreateDirectory($httpPath)
Write-Host "验收证据目录：$runPath"

# 使用子进程专属环境，既不改变用户配置，也不放开其他进程的包下载策略。
$childEnvironment = @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    DOTNET_ENVIRONMENT = 'Development'
    Database__Provider = 'sqlite'
    ConnectionStrings__netpress = "Data Source=$([IO.Path]::Combine($sitePath, 'netpress.db'))"
    Plugins__AllowPrivatePackageUrls = 'true'
    Plugins__AuditVulnerabilities = 'false'
    Plugins__WatchDevPaths = 'false'
    Plugins__InstallDirectory = (Join-Path $sitePath 'plugins')
    Plugins__ShadowCopyDirectory = (Join-Path $sitePath 'shadow')
    Identity__AllowInsecureOAuth = 'true'
    Identity__KeysDirectory = (Join-Path $sitePath 'keys')
    Caching__Pages__Enabled = 'true'
    Caching__Pages__Paths__0 = '/ecosystem-smoke'
    Caching__Pages__Paths__1 = '/ecosystem-smoke-form'
    Logging__Console__FormatterName = 'json'
    Themes__ContentSecurityPolicy = "script-src 'nonce-{nonce}'"
}
$ownedProcesses = [Collections.Generic.List[object]]::new()
$script:cliStep = 0
$failureId = 'netpress.smoke.configurefailure'
$failureMarker = 'NETPRESS-SMOKE-CONFIGURE-FAILURE'
$adminPassword = 'Smoke-' + [Guid]::NewGuid().ToString('N') + '!'

function Start-OwnedProcess([string]$Executable, [string[]]$Arguments, [string]$LogName) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable
    $info.WorkingDirectory = $repo
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    # 排除继承的源、开发插件、连接串配置，避免装入工作区插件或访问远端数据库/包源。
    foreach ($key in @($info.Environment.Keys)) {
        if ($key -match '^(Plugins__|ConnectionStrings__|Database__|DataDirectory$|Theming__|Themes__|Caching__|Media__|Localization__)') {
            [void]$info.Environment.Remove($key)
        }
    }
    foreach ($key in $childEnvironment.Keys) { $info.Environment[$key] = $childEnvironment[$key] }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    $outStream = [IO.File]::Create((Join-Path $runPath "$LogName.stdout.log"))
    $errStream = [IO.File]::Create((Join-Path $runPath "$LogName.stderr.log"))
    try {
        if (-not $process.Start()) { throw "无法启动 $LogName" }
        $entry = [pscustomobject]@{
            Process = $process; OutStream = $outStream; ErrStream = $errStream
            OutTask = $process.StandardOutput.BaseStream.CopyToAsync($outStream)
            ErrTask = $process.StandardError.BaseStream.CopyToAsync($errStream)
            Closed = $false
        }
        $ownedProcesses.Add($entry)
        return $entry
    } catch {
        $outStream.Dispose(); $errStream.Dispose(); $process.Dispose()
        throw
    }
}

function Close-OwnedProcess($Entry) {
    if ($Entry.Closed) { return }
    # 只操作本次 Start() 得到的进程对象，不按名称查找或停止进程。
    if (-not $Entry.Process.HasExited) {
        $Entry.Process.Kill()
        $Entry.Process.WaitForExit()
    }
    try {
        [void]$Entry.OutTask.GetAwaiter().GetResult()
        [void]$Entry.ErrTask.GetAwaiter().GetResult()
    } finally {
        $Entry.OutStream.Dispose(); $Entry.ErrStream.Dispose()
        $Entry.Process.Dispose(); $Entry.Closed = $true
    }
}

function Invoke-Cli([string[]]$Arguments) {
    $script:cliStep++
    $name = 'cli-{0:D2}' -f $script:cliStep
    (($Arguments -join ' ').Replace($adminPassword, '[REDACTED]')) | Set-Content -LiteralPath (Join-Path $runPath "$name.command.log") -Encoding utf8
    $entry = Start-OwnedProcess $dotnet (@($cli, '--data-directory', $sitePath) + $Arguments) $name
    try {
        if (-not $entry.Process.WaitForExit($TimeoutSeconds * 1000)) { throw "$name 超时；见 $runPath 下的日志。" }
        if ($entry.Process.ExitCode -ne 0) { throw "$name 失败（退出码 $($entry.Process.ExitCode)）；见 $runPath 下的日志。" }
    } finally { Close-OwnedProcess $entry }
    $script:lastCliName = $name
}

function New-ConfigureFailurePackage {
    # 手工 PluginEntry，只引用当前候选 SDK；空 NuGet 源保证夹具构建不访问外网。
    $fixture = Join-Path $runPath 'configure-failure'
    $emptySource = Join-Path $fixture 'empty-source'
    $packageRoot = Join-Path $fixture 'package'
    $lib = Join-Path $packageRoot 'lib/net10.0'
    foreach ($directory in @($emptySource, $lib)) { [void][IO.Directory]::CreateDirectory($directory) }
    $manifest = @{ id=$failureId; name='Configure 失败烟测夹具'; version='1.0.0'; assembly='ConfigureFailure.dll'; requires=@{netpress='>=0.1.0'} } | ConvertTo-Json
    $manifest | Set-Content (Join-Path $fixture 'plugin.json') -Encoding utf8
    $manifest | Set-Content (Join-Path $packageRoot 'plugin.json') -Encoding utf8
    @'
using NetPress;
using NetPress.Plugins;
[assembly: PluginEntry(typeof(ConfigureFailurePlugin))]
/// <summary>仅供隔离烟测，验证候选 Shell 配置失败。</summary>
public sealed class ConfigureFailurePlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell) => throw new System.InvalidOperationException("NETPRESS-SMOKE-CONFIGURE-FAILURE");
}
'@ | Set-Content (Join-Path $fixture 'ConfigureFailure.cs') -Encoding utf8
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors><EnableDynamicLoading>true</EnableDynamicLoading>
    <AssemblyName>ConfigureFailure</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
    <Reference Include="NetPress.Sdk" HintPath="$(SmokeSdkDirectory)/NetPress.Sdk.dll" Private="false" />
    <EmbeddedResource Include="plugin.json" LogicalName="plugin.json" />
  </ItemGroup>
</Project>
'@ | Set-Content (Join-Path $fixture 'ConfigureFailure.csproj') -Encoding utf8
    $project = Join-Path $fixture 'ConfigureFailure.csproj'
    $properties = @('-p:ImportDirectoryBuildProps=false', '-p:ImportDirectoryBuildTargets=false', '-p:NuGetAudit=false', '-p:UseSharedCompilation=false', "-p:SmokeSdkDirectory=$([IO.Path]::GetDirectoryName($hostDll))")
    foreach ($step in @('restore', 'build')) {
        $arguments = if ($step -eq 'restore') { @('restore', $project, '--source', $emptySource) } else { @('build', $project, '-c', 'Release', '--no-restore', '-o', $lib) }
        $entry = Start-OwnedProcess $dotnet ($arguments + $properties) "fixture-$step"
        try {
            if (-not $entry.Process.WaitForExit($TimeoutSeconds * 1000) -or $entry.Process.ExitCode -ne 0) { throw "失败夹具 $step 失败，见 fixture-$step 日志。" }
        } finally { Close-OwnedProcess $entry }
    }
    $package = Join-Path $fixture "$failureId.1.0.0.nupkg"
    [IO.Compression.ZipFile]::CreateFromDirectory($packageRoot, $package)
    return $package
}

function Get-SmokeHiddenFields([string]$Html) {
    $fields = @{}
    foreach ($input in [regex]::Matches($Html, '<input\b[^>]*>', 'IgnoreCase')) {
        $attributes = @{}
        foreach ($attribute in [regex]::Matches($input.Value, '([\w-]+)="([^"]*)"')) {
            $attributes[$attribute.Groups[1].Value] = [Net.WebUtility]::HtmlDecode($attribute.Groups[2].Value)
        }
        if ($attributes['type'] -eq 'hidden' -and $attributes.ContainsKey('name')) { $fields[$attributes['name']] = $attributes['value'] }
    }
    if (-not $fields['__RequestVerificationToken']) { throw '烟测管理员表单缺少防伪令牌。' }
    return $fields
}

function Test-ConfigureFailure {
    Invoke-Cli @('plugin', 'list')
    $before = [IO.File]::ReadAllText((Join-Path $runPath "$lastCliName.stdout.log"))
    $before | Set-Content (Join-Path $runPath 'configure-before-list.log')
    # 普通管理员登录与带防伪令牌的动作入口，令在线宿主自身构建失败候选。
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    $login = Invoke-WebRequest ($baseUrl + '/admin/login') -WebSession $session -NoProxy -TimeoutSec 10
    $fields = Get-SmokeHiddenFields $login.Content
    $fields['userName'] = 'configure-smoke'; $fields['password'] = $adminPassword
    $signedIn = Invoke-WebRequest ($baseUrl + '/account/login') -Method Post -Body $fields -WebSession $session -NoProxy -TimeoutSec 10
    $plugins = Invoke-WebRequest ($baseUrl + '/admin/plugins') -WebSession $session -NoProxy -TimeoutSec 10
    if ($plugins.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/admin/plugins') { throw '烟测管理员未登录插件管理页。' }
    $fields = Get-SmokeHiddenFields $plugins.Content
    $fields['action'] = "enable:$failureId"; $fields['returnUrl'] = '/admin/plugins'
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false; $handler.AllowAutoRedirect = $false; $handler.CookieContainer = $session.Cookies
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds($TimeoutSeconds)
    $pairs = [Collections.Generic.Dictionary[string,string]]::new()
    foreach ($key in $fields.Keys) { $pairs[$key] = $fields[$key] }
    $content = [Net.Http.FormUrlEncodedContent]::new($pairs)
    try {
        $action = $client.PostAsync(($baseUrl + '/admin/_actions/plugins'), $content)
        $count = 0; $concurrentCount = 0
        do {
            if (-not $action.IsCompleted) { $concurrentCount++ }
            Test-ConfigureContinuity "configure-host-during-$count"
            $count++
        } while (-not $action.IsCompleted)
        $response = $action.GetAwaiter().GetResult()
        try {
            "POST /admin/_actions/plugins`nStatus: $([int]$response.StatusCode)`nLocation: $($response.Headers.Location)`nProbe pairs started before action completion: $concurrentCount`nTotal probe pairs: $count" | Set-Content (Join-Path $runPath 'configure-host-action.response.log')
            if ([int]$response.StatusCode -ne 302 -or $response.Headers.Location.OriginalString -ne '/admin/plugins') { throw '插件启用动作没有返回预期管理页。' }
            if ($concurrentCount -eq 0) { throw '在线失败动作结束过快，未获得期间 HTTP 请求证据。' }
        } finally { $response.Dispose() }
    } finally { $content.Dispose(); $client.Dispose() }
    Test-ConfigureContinuity 'configure-host-after'
    # CLI 的用户错误输出单独核对，不把结构化宿主日志冒充 CLI 输出。
    "netpress --data-directory $sitePath plugin enable $failureId" | Set-Content (Join-Path $runPath 'configure-cli.command.log')
    $entry = Start-OwnedProcess $dotnet @($cli, '--data-directory', $sitePath, 'plugin', 'enable', $failureId) 'configure-cli'
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            Test-ConfigureContinuity ('configure-cli-during-' + $timer.ElapsedMilliseconds)
            if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw '失败候选 CLI 超时。' }
        } while (-not $entry.Process.HasExited)
        "ExitCode: $($entry.Process.ExitCode)" | Set-Content (Join-Path $runPath 'configure-cli.exit.log')
        if ($entry.Process.ExitCode -eq 0) { throw 'Configure 失败插件被 CLI 错误启用。' }
    } finally { Close-OwnedProcess $entry }
    $errorText = [IO.File]::ReadAllText((Join-Path $runPath 'configure-cli.stderr.log'))
    if ($errorText -notmatch [regex]::Escape($failureId) -or $errorText -notmatch $failureMarker -or $errorText -notmatch 'Configure') { throw 'CLI 用户输出没有指出 Configure 失败插件及原因。' }
    Invoke-Cli @('plugin', 'list')
    $after = [IO.File]::ReadAllText((Join-Path $runPath "$lastCliName.stdout.log"))
    $after | Set-Content (Join-Path $runPath 'configure-after-list.log')
    # 描述版本、主题和完整启用列表必须逐行一致；候选仍保持停用。
    $pattern = '(?m)^.*(?:描述版本|\[启用\]|\[停用\].*netpress\.smoke\.configurefailure).*$'
    if (([regex]::Matches($before, $pattern).Value -join "`n") -cne ([regex]::Matches($after, $pattern).Value -join "`n") -or $after -notmatch ('\[停用\] ' + [regex]::Escape($failureId))) { throw '失败候选替换了描述版本或启用列表。' }
    Test-ConfigureContinuity 'configure-cli-after'
}

function Test-ConfigureContinuity([string]$Name) {
    $page = Get-LocalResponse '/ecosystem-smoke' ($Name + '-page') @{ Cookie = 'configure-bypass=1' }
    $forms = Get-LocalResponse '/api/netpress.samples.forms/v1/contact' ($Name + '-forms')
    if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'ECOSYSTEM-SMOKE-PUBLIC' -or
        $forms.StatusCode -ne 200 -or $forms.Content -notmatch '__RequestVerificationToken') { throw 'Configure 失败期间旧页面或已启用插件端点不可用。' }
}

function Get-LocalResponse([string]$Path, [string]$EvidenceName, [hashtable]$Headers = @{}) {
    # 禁用系统代理和重定向，只允许发到本次宿主地址。
    $response = Invoke-WebRequest -Uri ($script:baseUrl + $Path) -Headers $Headers -NoProxy -MaximumRedirection 0 -SkipHttpErrorCheck -TimeoutSec 10
    [IO.File]::WriteAllText((Join-Path $runPath "$EvidenceName.body"), [string]$response.Content)
    "GET $Path`nStatus: $($response.StatusCode)`nContent-Type: $($response.Headers['Content-Type'])`nCache-Control: $($response.Headers['Cache-Control'])`nSet-Cookie present: $($response.Headers.ContainsKey('Set-Cookie'))`nCSP: $($response.Headers['Content-Security-Policy'])`nRequest header names: $($Headers.Keys -join ',')" |
        Set-Content -LiteralPath (Join-Path $runPath "$EvidenceName.response.log") -Encoding utf8
    return $response
}

function Get-PageProbe($Response) {
    $nonce = [regex]::Match(($Response.Headers['Content-Security-Policy'] -join ' '), "^script-src 'nonce-([^']{32})'$")
    $marker = [regex]::Match($Response.Content, 'data-smoke-render="([^"]{16})"')
    if ($Response.StatusCode -ne 200 -or -not $nonce.Success -or -not $marker.Success -or
        $Response.Content -notmatch ('nonce="' + [regex]::Escape($nonce.Groups[1].Value) + '"')) {
        throw '页面缺少与 CSP 一致的完整 nonce 或渲染标记。'
    }
    return [pscustomobject]@{ Nonce = $nonce.Groups[1].Value; Marker = $marker.Groups[1].Value }
}

function Test-PageCache($Cold, [string]$Prefix) {
    $coldProbe = Get-PageProbe $Cold
    if ($coldProbe.Marker -cne $coldProbe.Nonce.Substring(0, 16) -or $Cold.Headers.ContainsKey('Set-Cookie')) {
        throw '公开页冷请求应实际渲染，且不产生 Cookie。'
    }
    $hit = Get-LocalResponse '/ecosystem-smoke' ($Prefix + 'page-cache-hit')
    $hitProbe = Get-PageProbe $hit
    # 缓存只替换完整 nonce；截取前缀的标记只在模板真正执行时生成。
    if ($hitProbe.Nonce -ceq $coldProbe.Nonce -or $hitProbe.Marker -cne $coldProbe.Marker -or
        $hitProbe.Marker -ceq $hitProbe.Nonce.Substring(0, 16) -or $hit.Headers.ContainsKey('Set-Cookie') -or
        $hit.Content.Replace($hitProbe.Nonce, 'NONCE') -cne $Cold.Content.Replace($coldProbe.Nonce, 'NONCE')) {
        throw '匿名页面未真正命中，或命中时复用了旧 nonce / 改变了公开表示。'
    }
    # 这里只验证带凭据头的请求绕过，不把无效凭据声称为真实登录身份。
    foreach ($probe in @(
        @{ Name = 'cookie'; Headers = @{ Cookie = 'sample-cache-probe=1' } },
        @{ Name = 'authorization'; Headers = @{ Authorization = 'Bearer sample-cache-probe' } }
    )) {
        $response = Get-LocalResponse '/ecosystem-smoke' ($Prefix + 'page-' + $probe.Name) $probe.Headers
        $rendered = Get-PageProbe $response
        if ($rendered.Marker -cne $rendered.Nonce.Substring(0, 16) -or $rendered.Marker -ceq $coldProbe.Marker -or
            $response.Content -notmatch 'ECOSYSTEM-SMOKE-PUBLIC' -or $response.Content -match 'ECOSYSTEM-SMOKE-PRIVATE') {
            throw '带凭据头的请求错误复用了匿名缓存。'
        }
    }
    $after = Get-LocalResponse '/ecosystem-smoke' ($Prefix + 'page-cache-after-credentials')
    $afterProbe = Get-PageProbe $after
    if ($afterProbe.Marker -cne $coldProbe.Marker -or $afterProbe.Nonce -in @($coldProbe.Nonce, $hitProbe.Nonce)) {
        throw '带凭据头的请求覆盖了匿名缓存，或独立请求复用 nonce。'
    }
    # 同一站点的 Forms 注册表在主题内产生真实 CSRF / Set-Cookie，不能成为整页缓存。
    $previousToken = ''; $previousNonce = ''
    foreach ($attempt in 1..2) {
        $form = Get-LocalResponse '/ecosystem-smoke-form' ($Prefix + "page-csrf-$attempt")
        $rendered = Get-PageProbe $form
        $token = [regex]::Match($form.Content, 'name="__RequestVerificationToken" value="([^"]+)"')
        if (-not $form.Headers.ContainsKey('Set-Cookie') -or -not $token.Success -or
            $rendered.Marker -cne $rendered.Nonce.Substring(0, 16) -or $rendered.Nonce -ceq $previousNonce -or
            $token.Groups[1].Value -ceq $previousToken) {
            throw '含 Forms 防伪字段与 Cookie 的页面被复用，或独立请求未生成新令牌。'
        }
        $previousNonce = $rendered.Nonce; $previousToken = $token.Groups[1].Value
    }
}

function Test-SampleHost([string]$HostLog) {
    $prefix = if ($HostLog -eq 'restored') { 'restored-' } else { '' }
    $hostProcess = Start-OwnedProcess $dotnet @($hostDll, '--urls', $baseUrl, '--environment', 'Development', '--contentRoot', (Join-Path $repo 'src/NetPress.Host'), '--DataDirectory', $sitePath) $HostLog
    $ready = $false
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($hostProcess.Process.HasExited) { throw '宿主提前退出，请检查 host 日志。' }
        try {
            $health = Invoke-WebRequest ($baseUrl + '/health') -NoProxy -MaximumRedirection 0 -SkipHttpErrorCheck -TimeoutSec 2
            if ($health.StatusCode -eq 200) { $ready = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 250
    }
    if (-not $ready) { throw '宿主未能就绪。' }

    if ($HostLog -eq 'host') {
        Test-ConfigureContinuity 'configure-before'
        Test-ConfigureFailure
    }

    if ($HostLog -eq 'restored') {
        $absent = Get-LocalResponse '/source-after-backup' 'restored-isolation'
        if ($absent.StatusCode -ne 404) { throw '恢复库不应包含备份后写入源站的页面。' }
    }
    $forms = Get-LocalResponse '/api/netpress.samples.forms/v1/contact' ($prefix + 'forms')
    if ($forms.StatusCode -ne 200 -or $forms.Content -notmatch '<form\b' -or $forms.Content -notmatch '__RequestVerificationToken') {
        throw 'Forms GET 未返回含防伪字段的表单。'
    }
    $member = Get-LocalResponse '/api/netpress.samples.membership/v1/articles/member-smoke' ($prefix + 'membership-anonymous')
    if ($member.StatusCode -ne 401 -or $member.Content -match 'ECOSYSTEM-SMOKE-PRIVATE') { throw 'Membership 匿名请求应为 401。' }
    $page = Get-LocalResponse '/ecosystem-smoke' ($prefix + 'page')
    if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'ECOSYSTEM-SMOKE-PUBLIC') { throw '公开页面未正常渲染。' }
    $hasBreadcrumb = $false
    foreach ($match in [regex]::Matches($page.Content, '(?is)<script\b[^>]*type\s*=\s*["'']application/ld\+json["''][^>]*>(.*?)</script>')) {
        $json = $match.Groups[1].Value | ConvertFrom-Json -Depth 100
        if ($json.'@type' -eq 'BreadcrumbList' -and $json.itemListElement.Count -eq 2 -and
            $json.itemListElement[1].item -eq ($baseUrl + '/ecosystem-smoke')) { $hasBreadcrumb = $true }
    }
    if (-not $hasBreadcrumb) { throw '公开页面缺少有效的 BreadcrumbList JSON-LD。' }
    Test-PageCache $page $prefix
    $formsAgain = Get-LocalResponse '/api/netpress.samples.forms/v1/contact' ($prefix + 'forms-independent')
    if ($formsAgain.StatusCode -ne 200 -or -not $forms.Headers.ContainsKey('Set-Cookie') -or
        -not $formsAgain.Headers.ContainsKey('Set-Cookie') -or ($formsAgain.Headers['Cache-Control'] -join ',') -notmatch 'no-store' -or
        $formsAgain.Content -ceq $forms.Content) { throw 'Forms 独立请求缺少防伪隔离或禁止缓存策略。' }
    $memberAgain = Get-LocalResponse '/api/netpress.samples.membership/v1/articles/member-smoke' ($prefix + 'membership-anonymous-repeat')
    $cacheDirectives = ($memberAgain.Headers['Cache-Control'] -join ',') -split '\s*,\s*'
    if ($memberAgain.StatusCode -ne 401 -or $memberAgain.Content -match 'ECOSYSTEM-SMOKE-PRIVATE' -or
        'private' -notin $cacheDirectives -or 'no-store' -notin $cacheDirectives) { throw 'Membership 重复匿名请求未保持私有且禁止缓存。' }
    $index = Get-LocalResponse '/sitemap.xml' ($prefix + 'sitemap-index')
    [xml]$indexXml = $index.Content
    if ($index.StatusCode -ne 200 -or $indexXml.DocumentElement.LocalName -ne 'sitemapindex' -or
        $indexXml.DocumentElement.NamespaceURI -ne 'http://www.sitemaps.org/schemas/sitemap/0.9') { throw '站点地图索引无效。' }
    $map = Get-LocalResponse '/sitemap-page.xml' ($prefix + 'sitemap-page')
    [xml]$mapXml = $map.Content
    $locations = @($mapXml.SelectNodes('//*[local-name()="url"]/*[local-name()="loc"]') | ForEach-Object { $_.InnerText })
    if ($map.StatusCode -ne 200 -or $mapXml.DocumentElement.LocalName -ne 'urlset' -or
        $locations -notcontains ($baseUrl + '/ecosystem-smoke') -or $map.Content -match 'member-smoke|ECOSYSTEM-SMOKE-PRIVATE') { throw '公开页面站点地图无效或泄露会员内容。' }
    Close-OwnedProcess $hostProcess
    if ($HostLog -eq 'host') {
        $events = @([IO.File]::ReadAllLines((Join-Path $runPath "$HostLog.stdout.log")) | ForEach-Object {
            if ($_.StartsWith('{')) { $_ | ConvertFrom-Json -Depth 30 }
        } | Where-Object { $_.EventId -eq 202 -and $_.Category -eq 'NetPress.Kernel.Shells.ShellHost' })
        $failure = @($events | Where-Object { $_.State.PluginId -eq $failureId -and $_.State.Step -eq 'Configure' -and $_.Message -match $failureMarker })
        if ($failure.Count -eq 0) { throw '在线宿主没有产生含插件 ID、Configure 步骤及原因的结构化失败日志。' }
        $failure | ConvertTo-Json -Depth 30 | Set-Content (Join-Path $runPath 'configure-host-failure.json')
    }
}

try {
    foreach ($id in $ids) { Copy-Item -LiteralPath $packages[$id].FullName -Destination $httpPath }
    $serverScript = Join-Path $runPath 'package-server.py'
    $portFile = Join-Path $runPath 'package-server.port'
    # Python 自己绑定端口 0 后公布真实端口，不先探测再占用包服务器端口。
    @'
import functools
import http.server
import pathlib
import sys

handler = functools.partial(http.server.SimpleHTTPRequestHandler, directory=sys.argv[1])
with http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
    pathlib.Path(sys.argv[2]).write_text(str(server.server_address[1]), encoding="ascii")
    server.serve_forever()
'@ | Set-Content -LiteralPath $serverScript -Encoding utf8
    $server = Start-OwnedProcess $python @('-u', $serverScript, $httpPath, $portFile) 'package-server'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $portFile -PathType Leaf)) {
        if ($server.Process.HasExited) { throw '包服务器提前退出，请检查 package-server 日志。' }
        if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw '等待包服务器超时。' }
        Start-Sleep -Milliseconds 100
    }
    $packagePort = [int]([IO.File]::ReadAllText($portFile))
    if ($packagePort -lt 1 -or $packagePort -gt 65535) { throw '包服务器端口无效。' }
    $packageBase = "http://127.0.0.1:$packagePort"

    # 站点需要在安装前确定地址；只短暂保留系统分配的回环端口。
    $reservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $reservation.Start(); $hostPort = $reservation.LocalEndpoint.Port } finally { $reservation.Stop() }
    $script:baseUrl = "http://127.0.0.1:$hostPort"
    Invoke-Cli @('install', '--name', 'Ecosystem sample smoke', '--url', $baseUrl, '--admin-user', 'configure-smoke', '--admin-email', 'configure-smoke@example.invalid', '--admin-password', $adminPassword)
    foreach ($id in $ids) {
        $url = $packageBase + '/' + [Uri]::EscapeDataString($packages[$id].Name)
        $sha = (Get-FileHash -LiteralPath $packages[$id].FullName -Algorithm SHA256).Hash
        Invoke-Cli @('plugin', 'install', $url, '--sha256', $sha, '--no-audit', '--enable')
    }
    Invoke-Cli @('plugin', 'installed')
    $failurePackage = New-ConfigureFailurePackage
    Invoke-Cli @('plugin', 'install', $failurePackage, '--sha256', (Get-FileHash -LiteralPath $failurePackage -Algorithm SHA256).Hash, '--no-audit')
    Invoke-Cli @('content', 'create', '--type', 'page', '--title', 'Ecosystem smoke page', '--slug', 'ecosystem-smoke', '--status', 'published', '--body', 'ECOSYSTEM-SMOKE-PUBLIC')
    Invoke-Cli @('content', 'create', '--type', 'member-article', '--title', 'Ecosystem member page', '--slug', 'member-smoke', '--status', 'private', '--body', 'ECOSYSTEM-SMOKE-PRIVATE')

    # 仅本次站点的数据库覆盖：保留真实主题布局/SEO 钩子，用 nonce 前缀区分执行与命中。
    $template = [IO.File]::ReadAllText((Join-Path $repo 'themes/twentytwentyfive/templates/single-page.liquid')) +
        "`n" + '<span data-smoke-render="{{ csp_nonce | slice: 0, 16 }}"></span>'
    Invoke-Cli @('theme', 'template', 'set', '--theme', 'twentytwentyfive', '--path', 'templates/single-page-ecosystem-smoke.liquid', '--content', $template)
    Invoke-Cli @('content', 'create', '--type', 'page', '--title', 'Ecosystem form cache smoke', '--slug', 'ecosystem-smoke-form', '--status', 'published', '--body', 'ECOSYSTEM-SMOKE-FORM')
    Invoke-Cli @('theme', 'template', 'set', '--theme', 'twentytwentyfive', '--path', 'templates/single-page-ecosystem-smoke-form.liquid', '--content', ($template + "`n{% form 'sample-contact' %}{% endform %}"))

    Test-SampleHost 'host'
    if ($VerifyRestore) {
        # 源站和包服务器都已停止；可恢复的内容只取数据库、密钥与已安装包。
        Close-OwnedProcess $server
        $restored = Join-Path $runPath 'restored'
        [void][IO.Directory]::CreateDirectory($restored)
        $files = @(Get-ChildItem -LiteralPath $sitePath -File -Filter 'netpress.db*')
        if (!$files.Count) { throw '没有可备份的 SQLite 数据文件。' }
        foreach ($name in @('plugins','keys')) {
            $files += @(Get-ChildItem -LiteralPath (Join-Path $sitePath $name) -File -Recurse)
        }
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($sitePath, $file.FullName)
            $dest = Join-Path $restored $relative
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
            Copy-Item -LiteralPath $file.FullName -Destination $dest
            if ((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "冷备文件内容不一致：$relative"
            }
        }
        Invoke-Cli @('content','create','--type','page','--title','Source after backup','--slug','source-after-backup','--status','published','--body','SOURCE-ONLY')
        $source = (Resolve-Path -LiteralPath $sitePath).Path
        $owned = (Resolve-Path -LiteralPath $runPath).Path
        if ($source -ne (Join-Path $owned 'site') -or [IO.Directory]::Exists((Join-Path $owned 'source-offline'))) {
            throw '源目录不属于本次演练。'
        }
        Rename-Item -LiteralPath $source -NewName 'source-offline'
        $sitePath = $restored
        $childEnvironment['ConnectionStrings__netpress'] = "Data Source=$([IO.Path]::Combine($restored, 'netpress.db'))"
        $childEnvironment['Plugins__InstallDirectory'] = Join-Path $restored 'plugins'
        $childEnvironment['Plugins__ShadowCopyDirectory'] = Join-Path $restored 'shadow'
        $childEnvironment['Identity__KeysDirectory'] = Join-Path $restored 'keys'
        Invoke-Cli @('plugin','installed')
        Test-SampleHost 'restored'
    }
    $summary = "PASS：三个包通过回环 HTTP URL 安装并启用；Forms GET 200；Membership 重复匿名 401；公开页面 BreadcrumbList 与 sitemap XML 通过；路径级整页缓存真实命中、独立 nonce、Cookie/Authorization 头绕过、Forms CSRF/Set-Cookie 页面不复用通过（未验证真实登录身份）。`nSite: $baseUrl`nPackages: $packageBase`nEvidence: $runPath"
    if ($VerifyRestore) { $summary += "
冷备恢复通过：源站离线、包服务关闭，三个插件均能在恢复站运行，恢复站不含源站后续写入。" }
    $summary += "`nConfigure 失败通过：临时 SDK-only 插件离线编译零警告；管理员防伪动作触发在线宿主候选失败，结构日志 Event 202 指出插件/步骤/原因；独立 CLI 非零且用户错误输出指出插件/原因；期间文章及 Forms 端点持续 200，前后描述版本/启用列表一致。"
    $summary | Set-Content -LiteralPath (Join-Path $runPath 'result.log') -Encoding utf8
    Write-Host $summary
} catch {
    "FAIL：$($_.Exception.Message)" | Set-Content -LiteralPath (Join-Path $runPath 'result.log') -Encoding utf8
    throw
} finally {
    # 单个清理异常不阻止其余已创建进程退出；所有工作目录与日志均保留。
    $cleanupErrors = [Collections.Generic.List[string]]::new()
    foreach ($entry in $ownedProcesses) {
        try { Close-OwnedProcess $entry } catch { $cleanupErrors.Add($_.Exception.Message) }
    }
    if ($cleanupErrors.Count -gt 0) { throw ('子进程清理失败：' + ($cleanupErrors -join '；')) }
}
