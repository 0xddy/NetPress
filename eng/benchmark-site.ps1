#Requires -Version 7.0
<#
.SYNOPSIS
  手动执行的 Release / PostgreSQL / 20 插件单站基准；默认只做无负载自检。
.DESCRIPTION
  不构建产品，不接受现有连接串。每次新建忽略目录、Release 文件副本、随机回环端口和带唯一标签的 --rm PG 容器。
  冷启动是新宿主进程 Start 到真实文章首次合法 200；不是 OS/JIT/数据库冷缓存。
  Reference A 设置主查询 NoCache、响应 no-store，并为每次 HTML 渲染写唯一 meta；模板及其它对象缓存保留。
  通过 CLI 禁用 B 得到 19 插件，再启用得到 20 插件候选。20 插件构建耗时取宿主结构日志，
  CLI 到文章重新出现 B 标记的耗时另记（含 CLI 候选验证、默认 5 秒描述轮询）。期间持续并发请求同一真实文章。
  两个轻量参照不代表两个完整业务插件。仅在准备阶段编译它们，引用待测 Release 的 SDK，无产品/测试项目引用。
  日志和 JSON 保留；不递归删除文件。只停止本脚本持有的进程，以及核对完整 ID/名称/标签后的自建容器。
.EXAMPLE
  pwsh -File eng/benchmark-site.ps1 -SelfCheck
.EXAMPLE
  pwsh -File eng/benchmark-site.ps1 -Run -HostDirectory artifacts/phase9-soak/release/host -CliDirectory artifacts/phase9-soak/release/cli -Baseline artifacts/site-benchmark/run-previous/summary.json
.EXAMPLE
  # 预先编译的参照插件按 ID 分目录放在此处，可完全跳过准备阶段编译。
  pwsh -File eng/benchmark-site.ps1 -Run -FixturesDirectory artifacts/prepared-benchmark-fixtures
.EXAMPLE
  # 只增加诊断日志与就绪尝试记录；不移动计时起点、不预打文章、不降低目标。
  pwsh -File eng/benchmark-site.ps1 -Run -TraceStartup
#>
[CmdletBinding()]
param(
    [switch]$Run,
    [switch]$SelfCheck,
    [switch]$TraceStartup,
    [string]$HostDirectory = '',
    [string]$CliDirectory = '',
    [string]$SampleArtifactsDirectory = '',
    [string]$FixturesDirectory = '',
    [string]$OutputDirectory = '',
    [string]$Baseline = '',
    [string]$PostgresImage = 'postgres:17-alpine',
    [ValidateRange(1, 30)][int]$ColdRuns = 5,
    [ValidateRange(0, 1000)][int]$WarmupRequests = 20,
    [ValidateRange(20, 100000)][int]$RequestCount = 200,
    [ValidateRange(1, 32)][int]$Concurrency = 1,
    [ValidateRange(1, 32)][int]$RebuildConcurrency = 4,
    [ValidateRange(1, 30)][int]$RebuildCycles = 3,
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Run -and $SelfCheck) { throw '-Run 与 -SelfCheck 互斥。' }
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts'))
if (!$HostDirectory) { $HostDirectory = Join-Path $artifactRoot 'bin/NetPress.Host/release' }
if (!$CliDirectory) { $CliDirectory = Join-Path $artifactRoot 'bin/NetPress.Cli/release' }
if (!$SampleArtifactsDirectory) { $SampleArtifactsDirectory = Join-Path $artifactRoot 'bin' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $artifactRoot 'site-benchmark' }
foreach ($variable in @('HostDirectory', 'CliDirectory', 'SampleArtifactsDirectory', 'OutputDirectory')) {
    Set-Variable $variable ([IO.Path]::GetFullPath((Get-Variable $variable -ValueOnly)))
}
if (!$OutputDirectory.StartsWith($artifactRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDirectory 必须位于本仓库忽略的 artifacts 子目录。'
}
if ($FixturesDirectory) { $FixturesDirectory = [IO.Path]::GetFullPath($FixturesDirectory) }
$runId = [Guid]::NewGuid().ToString('N')
$runPath = Join-Path $OutputDirectory ('run-' + $runId)
$data = Join-Path $runPath 'site'
$binaries = Join-Path $runPath 'binaries'
$fixtureSources = Join-Path $PSScriptRoot 'benchmark-fixtures'
$referenceB = 'netpress.benchmark.reference-b'
$marker = 'NETPRESS-BENCHMARK-' + $runId
$articlePath = '/netpress-benchmark-post'
$betaMarker = 'NP-BENCHMARK-REFERENCE-B'
$builtIns = @('netpress.posts','netpress.comments','netpress.menus','netpress.seo','netpress.feeds','netpress.sitemaps','netpress.search','netpress.webhooks','netpress.mcp','netpress.audit','netpress.notifications')
# 顺序保留 Events → EventReminders 的真实插件契约依赖。
$samples = @('Events','EventReminders','HelloHooks','ReadingTime','Forms','Membership','SeoEnhancements')
$sampleInfo = @($samples | ForEach-Object {
    $manifest = Get-Content -LiteralPath (Join-Path $repo "samples/$_/plugin.json") -Raw | ConvertFrom-Json
    [pscustomobject]@{ name = $_; id = $manifest.id; assembly = $manifest.assembly; source = Join-Path $SampleArtifactsDirectory "NetPress.Samples.$_/release" }
})
$fixtureInfo = @('alpha','beta' | ForEach-Object {
    $manifest = Get-Content -LiteralPath (Join-Path $fixtureSources "$_.plugin.json") -Raw | ConvertFrom-Json
    [pscustomobject]@{ name = $_; id = $manifest.id; assembly = $manifest.assembly; manifest = Join-Path $fixtureSources "$_.plugin.json" }
})
$pluginIds = @($builtIns) + @($sampleInfo.id) + @($fixtureInfo.id)
if ($pluginIds.Count -ne 20 -or @($pluginIds | Sort-Object -Unique).Count -ne 20) { throw '基准组合必须恰好 20 个唯一插件。' }
$owned = [Collections.Generic.List[object]]::new()
$jobs = [Collections.Generic.List[object]]::new()
$cold = [Collections.Generic.List[object]]::new()
$transitions = [Collections.Generic.List[object]]::new()
$checks = [Collections.Generic.List[object]]::new()
$phaseState = [Collections.Concurrent.ConcurrentDictionary[string,string]]::new()
$containerId = $null
$containerName = 'netpress-benchmark-' + $runId
$secret = $null
$childEnvironment = @{}
$step = 0

function Write-Json([string]$Name, $Value) {
    $Value | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $runPath $Name) -Encoding utf8
}
function Assert-Benchmark([bool]$Condition, [string]$Name) {
    $checks.Add([pscustomobject]@{name=$Name; passed=$Condition})
    Write-Json 'assertions.json' @($checks)
    if (!$Condition) { throw $Name }
}
function Percentile($Values, [double]$Percent = 0.95) {
    $sorted = @($Values | ForEach-Object { [double]$_ } | Sort-Object)
    if (!$sorted.Count) { return $null }
    return [Math]::Round($sorted[[Math]::Max(0, [int][Math]::Ceiling($Percent * $sorted.Count) - 1)], 3)
}
function Compare-Metric([string]$Name, [double]$Old, [double]$Current) {
    if (![double]::IsFinite($Old) -or $Old -le 0 -or ![double]::IsFinite($Current) -or $Current -lt 0) { throw '基线或当前指标不是有效非负测量值。' }
    $change=($Current-$Old)/$Old*100
    return @{metric=$Name; baseline=$Old; current=$Current; changePercent=[Math]::Round($change,2); regression=($change -gt 10)}
}
function Relative-Milliseconds([long]$Start, [long]$End) {
    return ($End - $Start) * 1000.0 / [Diagnostics.Stopwatch]::Frequency
}
function Ready-WorkerCount([string]$Name) {
    $prefix='ready:' + $Name + '-'
    return @($phaseState.Keys | Where-Object { $_.StartsWith($prefix,[StringComparison]::Ordinal) -and $phaseState[$_] -eq 'true' }).Count
}
function Startup-Events($Entry, [string]$Log) {
    $events=@()
    $articleRequestId=$null
    foreach ($raw in $Log -split '\r?\n') {
        if (!$raw) { continue }
        try {
            $line=$raw | ConvertFrom-Json
            if (!$line.PSObject.Properties['Timestamp'] -or !$line.PSObject.Properties['Category']) { continue }
            if ($line.Category -notmatch '^(?:Microsoft\.Hosting\.Lifetime|NetPress\.Data\.CoreMigrator|NetPress\.Kernel\.Shells\.|BenchmarkSite\.TraceStartup\.TraceHost$)') { continue }
            $articleStage=$line.Category -ceq 'BenchmarkSite.TraceStartup.TraceHost'
            # PS 7.5 会把 ISO 字符串自动读成 DateTime；不能先转本地字符串，否则丢小数秒和 UTC Kind。
            $utc=if($line.Timestamp -is [DateTimeOffset]){$line.Timestamp}elseif($line.Timestamp -is [DateTime]){[DateTimeOffset]::new($line.Timestamp)}else{[DateTimeOffset]::Parse($line.Timestamp,[Globalization.CultureInfo]::InvariantCulture)}
            $relative=($utc-$Entry.startUtc).TotalMilliseconds
            # Completed 钩子可能在客户端收完正文后才写日志；仅该首请求的四个固定阶段允许跨过此截点。
            if (!$articleStage -and $null -ne $Entry.firstLegalMs -and $relative -gt $Entry.firstLegalMs) { continue }
            if ($articleStage) {
                $state=$line.State
                if ($state.Stage -cnotin @('routing-entry','main-query-resolved','template-head','request-completed') -or $state.ProcessId -ne $Entry.pid) { continue }
                $requestId=[string]$state.RequestId
                $elapsed=[double]$state.ElapsedMs
                if (!$requestId -or $requestId.Length -gt 128 -or ![double]::IsFinite($elapsed) -or $elapsed -lt 0) { continue }
                if ($null -eq $articleRequestId) {
                    if ($state.Stage -cne 'routing-entry') { continue }
                    $articleRequestId=$requestId
                }
                if ($requestId -cne $articleRequestId -or @($events | Where-Object { $_.category -ceq $line.Category -and $_.stage -ceq $state.Stage }).Count) { continue }
            }
            $event=[ordered]@{utc=$utc.ToUniversalTime().ToString('O'); relativeMs=$relative; category=$line.Category; eventId=$line.EventId; message=(Redact $line.Message)}
            if ($articleStage) {
                $event.stage=$state.Stage; $event.requestElapsedMs=$elapsed; $event.requestId=$requestId; $event.processId=$state.ProcessId
            }
            if ($line.EventId -in @(200,203) -and $line.State.PSObject.Properties['Plugins']) {
                $event.plugins=$line.State.Plugins
                $duration=if($line.EventId -eq 203){[double]$line.State.Build}else{[double]$line.State.Elapsed}
                $event.buildMs=$duration
                # 这是日志时刻减已有构建报告的估算，不能当成新增的核心迁移边界。
                $event.estimatedBuildStartRelativeMs=$relative-$duration
            }
            $events+=[pscustomobject]$event
        } catch { }
    }
    return $events
}
function Save-StartupTrace($Entry, [string]$Log) {
    if (!$Entry.traceStartup) { return }
    try {
        $events=@(Startup-Events $Entry $Log)
        $application=@($events | Where-Object category -CEQ 'BenchmarkSite.TraceStartup.TraceHost')
        $missingStages=@(@('routing-entry','main-query-resolved','template-head','request-completed') | Where-Object { $_ -cnotin @($application | ForEach-Object { $_.stage }) })
        Write-Json ($Entry.name + '.startup.json') @{
            process=$Entry.name; processStartUtc=$Entry.startUtc.ToString('O'); pid=$Entry.pid
            measuredColdStartMs=$Entry.coldMeasuredMs; firstLegalArticleRelativeMs=$Entry.firstLegalMs
            attempts=@($Entry.attempts); events=$events; shellReport=$Entry.shellReport
            applicationTrace=@{complete=($missingStages.Count -eq 0); missingStages=$missingStages; stages=$application}
            notes=@('HTTP times use the original monotonic process-start stamp. UTC was sampled immediately before that stamp for log correlation only.', 'Diagnostic serialization and shell-snapshot requests happen after the cold-start measurement. Logging/in-memory tracing overhead is not subtracted.', 'Application stages describe the first target article only. Routing is the existing Routing hook after route matching, not HTTP accept; requestElapsedMs uses a monotonic clock from that hook. Completed may be logged after the client receives its first legal 200 and is retained explicitly.', 'Application tracing is enabled only for cold host processes, never CLI or steady/hot hosts. Missing stages can mean an old prebuilt reference fixture, an interrupted request or a missing template head; they do not change measured results.', 'CoreMigrator event 400 reports completed pending migrations only; no event does not measure or rule out migration-check time.', 'HelloPage exposes plugin IDs and total build time only. Per-step data requires the existing site:diagnostics endpoint; no credentials are created.', 'No SQL command logging is enabled. The original cold-start targets and process-start timing remain unchanged.')
        }
    } catch { Write-Warning ('启动诊断落盘失败（不改写基准结果）：' + $_.Exception.GetType().FullName) }
}
function Read-StartupShellReport([long]$ExpectedVersion) {
    $endpoint='/api/v1/admin/diagnostics/shell'
    try {
        $response=$http.GetAsync($baseUrl+$endpoint).GetAwaiter().GetResult()
        try {
            $status=[int]$response.StatusCode
            if ($status -ne 200) { return @{available=$false; endpoint=$endpoint; status=$status; reason=if($status -in @(401,403)){'Requires site:diagnostics; anonymous benchmark has no credentials. No authentication or extra account was created.'}else{'Existing diagnostic endpoint did not return 200.'}} }
            $body=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            if ($body.version -ne $ExpectedVersion -or @($body.pluginOrder).Count -ne 20) { return @{available=$false; endpoint=$endpoint; status=$status; reason='Snapshot was not the measured 20-plugin Shell.'} }
            return @{available=$true; endpoint=$endpoint; status=$status; version=$body.version; totalMs=$body.totalMs; pluginOrder=@($body.pluginOrder); steps=@($body.steps | ForEach-Object { @{step=$_.step; elapsedMs=$_.elapsedMs} }); migrations=@($body.migrations | ForEach-Object { @{pluginId=$_.pluginId; elapsedMs=$_.elapsedMs} })}
        } finally { $response.Dispose() }
    } catch { return @{available=$false; endpoint=$endpoint; exceptionType=$_.Exception.GetBaseException().GetType().FullName; reason='Diagnostic snapshot unavailable; no retry and no change to measured result.'} }
}
function Get-AssemblyConfiguration([string]$Path) {
    # 只读 PE 元数据；不把宿主程序集加载到自检进程，也不执行应用代码。
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            foreach ($handle in $metadata.GetAssemblyDefinition().GetCustomAttributes()) {
                $attribute = $metadata.GetCustomAttribute($handle)
                if ($attribute.Constructor.Kind -ne [Reflection.Metadata.HandleKind]::MemberReference) { continue }
                $member = $metadata.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$attribute.Constructor)
                if ($member.Parent.Kind -ne [Reflection.Metadata.HandleKind]::TypeReference) { continue }
                $type = $metadata.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$member.Parent)
                if ($metadata.GetString($type.Name) -ne 'AssemblyConfigurationAttribute') { continue }
                $blob = $metadata.GetBlobBytes($attribute.Value)
                if ($blob.Length -ge 3 -and $blob[0] -eq 1 -and $blob[1] -eq 0 -and $blob[2] -lt 128 -and $blob.Length -ge 3 + $blob[2]) {
                    return [Text.Encoding]::UTF8.GetString($blob, 3, $blob[2])
                }
            }
            return 'unknown'
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}
function Set-Phase([string]$Name) {
    $phaseState['current'] = $Name
    [IO.File]::WriteAllText($phaseFile,$Name)
}
function Redact([string]$Text) {
    if ($secret) { return $Text.Replace($secret, '[redacted]') }
    return $Text
}
function Copy-SafeTree([string]$Source, [string]$Destination) {
    $item = Get-Item -LiteralPath $Source
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "拒绝复制重解析点：$Source" }
    [void][IO.Directory]::CreateDirectory($Destination)
    foreach ($entry in Get-ChildItem -LiteralPath $Source -Force) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "拒绝复制重解析点：$($entry.FullName)" }
        # 不把原输出目录的运行数据、配置、数据库或凭证带到基准副本。
        if ($entry.Name -match '^(?:data|keys|uploads|plugins|shadow|obj|\.git|\.env.*|appsettings.*\.json)$' -or $entry.Name -match '\.db(?:-wal|-shm)?$') { continue }
        $target = Join-Path $Destination $entry.Name
        if ($entry.PSIsContainer) { Copy-SafeTree $entry.FullName $target }
        else { [IO.File]::Copy($entry.FullName, $target, $false) }
    }
}
function Start-Owned([string]$Executable, [string[]]$Arguments, [string]$Name, [bool]$Application = $false, [bool]$Docker = $false) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable; $info.WorkingDirectory = $runPath
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8; $info.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
    $info.Environment['DOTNET_SKIP_FIRST_TIME_EXPERIENCE']='1'
    $info.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE']='true'
    foreach ($key in @($info.Environment.Keys)) {
        if ($key -match '^(Plugins__|ConnectionStrings__|Database__|DataDirectory$|Theming__|Media__|Localization__|Identity__|Mail__|Jobs__|Shell__|Logging__|BenchmarkSite__|ASPNETCORE_)') { [void]$info.Environment.Remove($key) }
    }
    if ($Application) { foreach ($key in $childEnvironment.Keys) { $info.Environment[$key] = $childEnvironment[$key] } }
    if ($Docker) { $info.Environment['POSTGRES_PASSWORD'] = $secret }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    $traceThisProcess=[bool]($TraceStartup -and $Name -match '^host-cold-\d+$')
    if ($traceThisProcess) {
        $info.Environment['BenchmarkSite__TraceStartup__TraceHost']='true'
        $info.Environment['Logging__LogLevel__BenchmarkSite.TraceStartup.TraceHost']='Information'
    }
    $startUtc=if($traceThisProcess){[DateTimeOffset]::UtcNow}else{$null}
    $stamp = [Diagnostics.Stopwatch]::GetTimestamp()
    if (!$process.Start()) { throw "无法启动 $Name" }
    # 持续异步排空管道，退出后脱敏落盘；不向终端透传应用日志或连接串。
    $entry = [pscustomobject]@{process=$process; stdout=$process.StandardOutput.ReadToEndAsync(); stderr=$process.StandardError.ReadToEndAsync(); name=$Name; stamp=$stamp; closed=$false; pid=$process.Id; traceStartup=$traceThisProcess; startUtc=$startUtc; attempts=[Collections.Generic.List[object]]::new(); firstLegalMs=$null; coldMeasuredMs=$null; shellReport=@{available=$false; reason='Not requested before the first legal article response.'}}
    $owned.Add($entry)
    return $entry
}
function Close-Owned($Entry) {
    if ($Entry.closed) { return }
    if (!$Entry.process.HasExited) { $Entry.process.Kill($true); $Entry.process.WaitForExit() }
    $stdout=Redact $Entry.stdout.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $runPath ($Entry.name + '.stdout.log')), $stdout)
    [IO.File]::WriteAllText((Join-Path $runPath ($Entry.name + '.stderr.log')), (Redact $Entry.stderr.GetAwaiter().GetResult()))
    $Entry.process.Dispose(); $Entry.closed = $true
    Save-StartupTrace $Entry $stdout
}
function Invoke-Owned([string]$Executable, [string[]]$Arguments, [string]$Name, [bool]$Application = $false, [bool]$Docker = $false, [bool]$AllowFail = $false) {
    $entry = Start-Owned $Executable $Arguments $Name $Application $Docker
    try {
        if (!$entry.process.WaitForExit($TimeoutSeconds * 1000)) { throw "$Name 超时。" }
        $exitCode = $entry.process.ExitCode
    } finally { Close-Owned $entry }
    if (!$AllowFail -and $exitCode -ne 0) { throw "$Name 退出码 $exitCode；见脱敏日志。" }
    return [IO.File]::ReadAllText((Join-Path $runPath ($Name + '.stdout.log'))).Trim()
}
function Invoke-BenchmarkCli([string[]]$Arguments) {
    $script:step++
    $name = 'cli-{0:D3}' -f $script:step
    ($Arguments -join ' ') | Set-Content -LiteralPath (Join-Path $runPath ($name + '.command.log'))
    return Invoke-Owned $dotnet (@($cli, '--data-directory', $data) + $Arguments) $name $true
}
function Verify-EnabledPlugins {
    $output = Invoke-BenchmarkCli @('plugin','list')
    $enabled = @([regex]::Matches($output, '(?m)^\s*\[启用\]\s+(\S+)\s+') | ForEach-Object { $_.Groups[1].Value })
    Assert-Benchmark ($enabled.Count -eq 20 -and !(Compare-Object ($pluginIds | Sort-Object) ($enabled | Sort-Object))) 'CLI 恰好启用预期 20 插件'
    Write-Json 'enabled-plugins.json' $enabled
}
function Free-Port {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $listener.Start(); return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}
function Read-Article {
    $response = $http.GetAsync($baseUrl + $articlePath).GetAwaiter().GetResult()
    try {
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $nonce = [regex]::Match($body, '<meta name="np-benchmark-render" content="([a-f0-9]{32})">').Groups[1].Value
        return [pscustomobject]@{status=[int]$response.StatusCode; valid=([int]$response.StatusCode -eq 200 -and $body.Contains($marker) -and $nonce -ne '' -and [string]$response.Content.Headers.ContentType -like 'text/html*' -and [string]$response.Headers.CacheControl -match 'no-store'); beta=$body.Contains($betaMarker); body=$body; nonce=$nonce}
    } finally { $response.Dispose() }
}
function Wait-Article($HostProcess, [bool]$Beta, [bool]$RecordStartup = $false) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($HostProcess.process.HasExited) { throw '宿主提前退出。' }
        $attemptStart=if($RecordStartup){[Diagnostics.Stopwatch]::GetTimestamp()}else{0L}
        $page=$null; $exceptionType=$null
        try { $page = Read-Article } catch { if($RecordStartup){$exceptionType=$_.Exception.GetBaseException().GetType().FullName} }
        $legal=$null -ne $page -and $page.valid -and $page.beta -eq $Beta
        if ($RecordStartup) {
            $attemptEnd=[Diagnostics.Stopwatch]::GetTimestamp()
            $endMs=Relative-Milliseconds $HostProcess.stamp $attemptEnd
            $HostProcess.attempts.Add(@{attempt=$HostProcess.attempts.Count+1; startRelativeMs=(Relative-Milliseconds $HostProcess.stamp $attemptStart); endRelativeMs=$endMs; status=if($page){$page.status}else{$null}; exceptionType=$exceptionType; validArticle=if($page){$page.valid}else{$false}; betaMarker=if($page){$page.beta}else{$false}; firstLegalArticle=$legal})
            if($legal){$HostProcess.firstLegalMs=$endMs}
        }
        if ($legal) { return $page }
        Start-Sleep -Milliseconds 20
    }
    throw '等待真实文章合法 200 超时。'
}
function Verify-HostPlugins {
    $html = $http.GetStringAsync($baseUrl + '/_np/hello').GetAwaiter().GetResult()
    $text = [Net.WebUtility]::HtmlDecode([regex]::Match($html, '(?s)<dt>Shell</dt><dd>(.*?)</dd>').Groups[1].Value)
    $script:actualRuntime=[Net.WebUtility]::HtmlDecode([regex]::Match($html, '(?s)<dt>运行时</dt><dd>(.*?)</dd>').Groups[1].Value)
    $actual = @([regex]::Matches($text, 'netpress\.[a-z0-9.-]+') | ForEach-Object Value)
    Assert-Benchmark ($text -notmatch '安全模式' -and $actual.Count -eq 20 -and !(Compare-Object ($pluginIds | Sort-Object) ($actual | Sort-Object))) '实际宿主完整加载 20 插件且非安全模式'
    return [long][regex]::Match($text, '版本 (\d+)').Groups[1].Value
}

# 独立线程仅访问本次回环文章；每个 worker 的文件独占，无后台调度或常驻进程。
$requestWorker = {
    param($Url, $Marker, $Csv, $StopFile, $PhaseState, $Limit, $Timeout)
    $handler = [Net.Http.HttpClientHandler]::new(); $handler.UseProxy = $false; $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler); $client.Timeout = [TimeSpan]::FromSeconds($Timeout)
    $client.DefaultRequestHeaders.CacheControl = [Net.Http.Headers.CacheControlHeaderValue]::new()
    $client.DefaultRequestHeaders.CacheControl.NoCache = $true
    $writer = [IO.StreamWriter]::new($Csv, $false, [Text.UTF8Encoding]::new($false))
    $writer.WriteLine('utc,phase,status,elapsedMs,valid,nonce')
    $count = 0
    $reportedReady=$false
    try {
        while (!(Test-Path -LiteralPath $StopFile) -and ($Limit -eq 0 -or $count -lt $Limit)) {
            # ThreadJob 保留对象引用；并发字典避免 Windows 上读写阶段文件的共享冲突。
            $phase = $PhaseState['current']
            $watch = [Diagnostics.Stopwatch]::StartNew(); $status = 0; $valid = $false; $nonce = ''
            try {
                $response = $client.GetAsync($Url).GetAwaiter().GetResult()
                try {
                    $status = [int]$response.StatusCode
                    $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                    $nonce = [regex]::Match($body, '<meta name="np-benchmark-render" content="([a-f0-9]{32})">').Groups[1].Value
                    $valid = $status -eq 200 -and $body.Contains($Marker) -and $nonce -ne '' -and [string]$response.Content.Headers.ContentType -like 'text/html*' -and [string]$response.Headers.CacheControl -match 'no-store'
                } finally { $response.Dispose() }
            } catch { }
            $watch.Stop()
            if ($valid -and !$reportedReady) { $PhaseState['ready:'+[IO.Path]::GetFileNameWithoutExtension($Csv)]='true'; $reportedReady=$true }
            $writer.WriteLine(('{0},{1},{2},{3},{4},{5}' -f [DateTimeOffset]::UtcNow.ToString('O'), $phase, $status, $watch.Elapsed.TotalMilliseconds.ToString('F3', [Globalization.CultureInfo]::InvariantCulture), $valid, $nonce))
            $writer.Flush(); $count++
        }
    } finally { $writer.Dispose(); $client.Dispose() }
    return $count
}
function Start-Requests([string]$Name, [int]$Workers, [int]$Count = 0) {
    $stopFile = Join-Path $runPath ($Name + '.stop')
    $result = @()
    foreach ($worker in 0..($Workers - 1)) {
        $limit = if ($Count) { [int][Math]::Floor($Count / $Workers) + [int]($worker -lt ($Count % $Workers)) } else { 0 }
        if ($Count -and !$limit) { continue }
        $csv = Join-Path $runPath "$Name-$worker.csv"
        $job = Start-ThreadJob -ThrottleLimit $Workers -ScriptBlock $requestWorker -ArgumentList ($baseUrl + $articlePath), $marker, $csv, $stopFile, $phaseState, $limit, 10
        $jobs.Add($job); $result += $job
    }
    return $result
}
function Finish-Requests($Group, [string]$Name) {
    if ($Name -eq 'hot') { [IO.File]::WriteAllText((Join-Path $runPath 'hot.stop'), 'stop') }
    $finished = @($Group | Wait-Job -Timeout $TimeoutSeconds)
    Assert-Benchmark ($finished.Count -eq @($Group).Count -and !(@($Group | Where-Object State -ne 'Completed').Count)) "$Name 请求线程完整结束"
    $Group | Receive-Job -ErrorAction Stop | Out-Null
}

$cursor=$OutputDirectory
while ($cursor) {
    if (Test-Path -LiteralPath $cursor) {
        $entry=Get-Item -LiteralPath $cursor -Force
        if (!$entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "证据路径祖先不是普通目录：$cursor" }
    }
    $parent=[IO.Directory]::GetParent($cursor)
    $cursor=if($parent){$parent.FullName}else{$null}
}
[void][IO.Directory]::CreateDirectory($runPath)
$configuration = [ordered]@{postgresImage=$PostgresImage; pluginIds=$pluginIds; coldRuns=$ColdRuns; warmupRequests=$WarmupRequests; requestCount=$RequestCount; concurrency=$Concurrency; rebuildConcurrency=$RebuildConcurrency; rebuildCycles=$RebuildCycles; environment='Production'; configuration='Release'; article=$articlePath; descriptorPollSeconds=5}
if ($TraceStartup) { $configuration.traceStartup=$true }
$missing = [Collections.Generic.List[string]]::new()
foreach ($file in @('NetPress.Host.dll','NetPress.Host.deps.json','NetPress.Host.runtimeconfig.json','NetPress.Sdk.dll','NuGet.Versioning.dll' | ForEach-Object { Join-Path $HostDirectory $_ }) + @('netpress.dll','netpress.deps.json','netpress.runtimeconfig.json','NetPress.Sdk.dll' | ForEach-Object { Join-Path $CliDirectory $_ })) { if (!(Test-Path -LiteralPath $file -PathType Leaf)) { $missing.Add($file) } }
foreach ($sample in $sampleInfo) { foreach ($name in @('plugin.json', $sample.assembly)) { $file=Join-Path $sample.source $name; if (!(Test-Path -LiteralPath $file -PathType Leaf)) { $missing.Add($file) } } }
foreach ($fixture in $fixtureInfo) { if ($FixturesDirectory) { foreach ($name in @('plugin.json',$fixture.assembly)) { $file=Join-Path (Join-Path $FixturesDirectory $fixture.id) $name; if (!(Test-Path -LiteralPath $file -PathType Leaf)) { $missing.Add($file) } } } }
foreach ($tool in @('dotnet','docker','Start-ThreadJob')) { if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { $missing.Add("command:$tool") } }
$binaryConfiguration = @()
foreach ($file in @((Join-Path $HostDirectory 'NetPress.Host.dll'),(Join-Path $CliDirectory 'netpress.dll')) + @($sampleInfo | ForEach-Object { Join-Path $_.source $_.assembly })) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { continue }
    $buildConfiguration=Get-AssemblyConfiguration $file
    $binaryConfiguration+=@{path=$file; configuration=$buildConfiguration}
    if ($buildConfiguration -cne 'Release') { $missing.Add("not-Release:$file") }
}
$hostSdk=Join-Path $HostDirectory 'NetPress.Sdk.dll'; $cliSdk=Join-Path $CliDirectory 'NetPress.Sdk.dll'
if ((Test-Path -LiteralPath $hostSdk) -and (Test-Path -LiteralPath $cliSdk) -and (Get-FileHash -LiteralPath $hostSdk).Hash -cne (Get-FileHash -LiteralPath $cliSdk).Hash) { $missing.Add('Host 与 CLI 的 SDK 二进制不同，请提供一致的 Release 副本。') }
if ($Baseline) {
    $Baseline=[IO.Path]::GetFullPath($Baseline)
    try {
        $baselinePreflight=Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json
        if ($baselinePreflight.schemaVersion -ne 1 -or ($baselinePreflight.configuration | ConvertTo-Json -Depth 10 -Compress) -cne ($configuration | ConvertTo-Json -Depth 10 -Compress)) { throw '基线版本或负载参数不匹配。' }
        foreach ($metric in @('coldStartP95Ms','uncachedArticleP95Ms','shellRebuildP95Ms','cliToVisibleP95Ms')) { [void](Compare-Metric $metric ([double]$baselinePreflight.metrics.$metric) ([double]$baselinePreflight.metrics.$metric)) }
    } catch { $missing.Add('baseline:需要同一参数组合的有效 summary.json。') }
}
$plan = @{schemaVersion=1; mode=if($Run){'run'}else{'self-check'}; configuration=$configuration; evidenceDirectory=$runPath; binaryConfiguration=$binaryConfiguration; prerequisitesMissing=@($missing); notProbed=@('Docker daemon/local PG image','runtime plugin compatibility'); noLoadStarted=(!$Run); limitations=@('New process cold start; OS and PostgreSQL buffers are not flushed.','HTTP latency includes loopback/client/HTML body transfer, without browser asset downloads; not server-only timings.','Main content query and full HTML uncached; template, metadata and other caches retained.','20 = 11 built-in + 7 actual samples + 2 intentionally small measurement references.','Rebuild CLI/end-to-end latency includes candidate verification and default 5-second descriptor polling.','No production database, external source, automatic schedule or filesystem deletion is used.')}
Write-Json 'plan.json' $plan
Assert-Benchmark ((Percentile @(1,2,3,4,5)) -eq 5 -and (Percentile @(0,10)) -eq 10) 'nearest-rank p95 非负且排序正确'
Assert-Benchmark ((Compare-Metric 'test' 100 111).regression -and !(Compare-Metric 'test' 100 110).regression) '仅超过 10% 报告退化'
Assert-Benchmark ((Relative-Milliseconds 100 (100+[Diagnostics.Stopwatch]::Frequency)) -eq 1000) '启动尝试与原进程起点使用相同单调时钟'
$traceFixture=[pscustomobject]@{startUtc=[DateTimeOffset]::UnixEpoch; firstLegalMs=3000; pid=123}
$traceLines=@(
    '{"Timestamp":"1970-01-01T00:00:01.5000000Z","Category":"NetPress.Kernel.Shells.ShellHost","EventId":203,"Message":"built","State":{"Plugins":20,"Build":500}}',
    '{"Timestamp":"1970-01-01T00:00:02.0000000Z","Category":"Microsoft.Hosting.Lifetime","EventId":14,"Message":"listening"}',
    '{"Timestamp":"1970-01-01T00:00:04.0000000Z","Category":"Microsoft.Hosting.Lifetime","EventId":0,"Message":"later"}'
) -join "`n"
$traceEvents=@(Startup-Events $traceFixture $traceLines)
Assert-Benchmark ($traceEvents.Count -eq 2 -and $traceEvents[0].plugins -eq 20 -and $traceEvents[0].estimatedBuildStartRelativeMs -eq 1000 -and $traceEvents[1].relativeMs -eq 2000) 'UTC 日志只关联首合法页面之前的启动事件，构建起点明确标记为估算'
$applicationLines=@(
    '{"Timestamp":"1970-01-01T00:00:02.1000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7101,"Message":"routing","State":{"Stage":"routing-entry","ElapsedMs":0,"RequestId":"first","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:02.4000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7102,"Message":"resolved","State":{"Stage":"main-query-resolved","ElapsedMs":300,"RequestId":"first","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:02.7000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7104,"Message":"head","State":{"Stage":"template-head","ElapsedMs":600,"RequestId":"first","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:03.1000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7108,"Message":"completed","State":{"Stage":"request-completed","ElapsedMs":1000,"RequestId":"first","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:03.2000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7101,"Message":"later","State":{"Stage":"routing-entry","ElapsedMs":0,"RequestId":"second","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:03.3000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7104,"Message":"duplicate","State":{"Stage":"template-head","ElapsedMs":1200,"RequestId":"first","ProcessId":123}}',
    '{"Timestamp":"1970-01-01T00:00:03.4000000Z","Category":"BenchmarkSite.TraceStartup.TraceHost","EventId":7108,"Message":"other process","State":{"Stage":"request-completed","ElapsedMs":1300,"RequestId":"first","ProcessId":999}}'
) -join "`n"
$applicationEvents=@(Startup-Events $traceFixture ($traceLines+"`n"+$applicationLines) | Where-Object category -CEQ 'BenchmarkSite.TraceStartup.TraceHost')
Assert-Benchmark ($applicationEvents.Count -eq 4 -and ($applicationEvents.stage -join ',') -ceq 'routing-entry,main-query-resolved,template-head,request-completed' -and $applicationEvents[3].relativeMs -eq 3100 -and $applicationEvents[3].requestElapsedMs -eq 1000) '首次文章四阶段关联进程 UTC 与请求单调耗时，保留首 200 后 Completed，排除其它请求、进程及重复阶段'
$phaseState['ready:self-check-0']='true'; $phaseState['ready:other-0']='true'
Assert-Benchmark ((Ready-WorkerCount 'self-check') -eq 1 -and (Ready-WorkerCount 'hot') -eq 0) '工人就绪只读取共享字典的有效响应信号，不依赖 CSV 长度'
$phaseState.Clear()
Assert-Benchmark ($requestWorker.Ast.FindAll({param($node) $node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -eq 'Invoke-WebRequest'}, $true).Count -eq 0) '请求工作器使用直连 HttpClient'
if (!$Run) { Write-Output "SELF-CHECK PASS（未启动进程、数据库或负载；缺少先决条件 $($missing.Count) 项）：$runPath"; return }
if ($missing.Count) { throw "缺少先决条件；见 $runPath/plan.json。" }

$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$docker = (Get-Command docker -CommandType Application | Select-Object -First 1).Source
$failure = $null; $http = $null; $summary = $null
try {
    [void][IO.Directory]::CreateDirectory($data)
    Copy-SafeTree $HostDirectory (Join-Path $binaries 'host')
    Copy-SafeTree $CliDirectory (Join-Path $binaries 'cli')
    Copy-SafeTree (Join-Path $repo 'themes') (Join-Path $binaries 'themes')
    $hostDll = Join-Path $binaries 'host/NetPress.Host.dll'; $cli = Join-Path $binaries 'cli/netpress.dll'
    foreach ($sample in $sampleInfo) { Copy-SafeTree $sample.source (Join-Path $binaries ('plugins/' + $sample.id)) }
    if ($FixturesDirectory) {
        foreach ($fixture in $fixtureInfo) { Copy-SafeTree (Join-Path $FixturesDirectory $fixture.id) (Join-Path $binaries ('plugins/' + $fixture.id)) }
    } else {
        # 仅准备参照程序集；禁用仓库级构建导入，以二进制引用隔绝 SDK/宿主的重建。
        $localSource = Join-Path $runPath 'empty-nuget-source'; [void][IO.Directory]::CreateDirectory($localSource)
        foreach ($fixture in $fixtureInfo) {
            $project = Join-Path $fixtureSources 'Reference.csproj'
            $obj = Join-Path $runPath ('obj-' + $fixture.name)
            $output = Join-Path $binaries ('plugins/' + $fixture.id)
            $properties = @('-p:ImportDirectoryBuildProps=false','-p:ImportDirectoryBuildTargets=false',"-p:BenchmarkSdkDirectory=$(Join-Path $binaries 'host')","-p:BenchmarkManifest=$($fixture.manifest)","-p:AssemblyName=$([IO.Path]::GetFileNameWithoutExtension($fixture.assembly))","-p:BaseIntermediateOutputPath=$obj/",'-p:UseSharedCompilation=false','-p:NuGetAudit=false')
            if ($fixture.name -eq 'beta') { $properties += '-p:ReferenceB=true' }
            [void](Invoke-Owned $dotnet (@('restore',$project,'--source',$localSource) + $properties) ('fixture-restore-' + $fixture.name))
            [void](Invoke-Owned $dotnet (@('build',$project,'--no-restore','-c','Release','-o',$output,'--disable-build-servers') + $properties) ('fixture-build-' + $fixture.name))
        }
    }
    $files = @(Get-ChildItem -LiteralPath $binaries -File -Recurse | ForEach-Object { @{path=[IO.Path]::GetRelativePath($binaries,$_.FullName); sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} })
    Write-Json 'binary-hashes.json' $files
    [IO.File]::WriteAllText((Join-Path $runPath 'appsettings.json'), '{}')
    [IO.File]::WriteAllText((Join-Path $binaries 'host/appsettings.json'), '{}')
    $secret = 'Benchmark-' + [Guid]::NewGuid().ToString('N')
    $image = Invoke-Owned $docker @('image','inspect',$PostgresImage,'--format','{{.Id}}') 'docker-local-image'
    Assert-Benchmark ($image -match '^sha256:[0-9a-f]{64}$') '仅使用现有本机 PG 镜像（禁止拉取）'
    $containerId = Invoke-Owned $docker @('run','--detach','--rm','--pull=never','--name',$containerName,'--label',"netpress.benchmark=$runId",'-e','POSTGRES_PASSWORD','-p','127.0.0.1::5432',$PostgresImage) 'docker-create' $false $true
    Assert-Benchmark ($containerId -match '^[0-9a-f]{64}$') '新建容器完整 ID 有效'
    $binding = Invoke-Owned $docker @('port',$containerId,'5432/tcp') 'docker-port'
    Assert-Benchmark ($binding -match '^127\.0\.0\.1:(\d+)$') '数据库只绑定本次随机回环端口'
    $pgPort = [int]$Matches[1]
    $ready = $false
    foreach ($attempt in 1..60) {
        $probe = Invoke-Owned $docker @('exec',$containerId,'pg_isready','-U','postgres') "docker-ready-$attempt" $false $false $true
        if ($probe -match 'accepting connections') { $ready=$true; break }
        Start-Sleep -Milliseconds 250
    }
    Assert-Benchmark $ready '隔离 PostgreSQL 就绪'
    $baseUrl = 'http://127.0.0.1:' + (Free-Port)
    $childEnvironment = @{
        ASPNETCORE_ENVIRONMENT='Production'; DOTNET_ENVIRONMENT='Production'; ASPNETCORE_URLS=$baseUrl
        Database__Provider='postgresql'; ConnectionStrings__netpress="Host=127.0.0.1;Port=$pgPort;Database=postgres;Username=postgres;Password=$secret"
        DataDirectory=$data; Plugins__WatchDevPaths='false'; Plugins__SyncPackages='false'; Plugins__AuditVulnerabilities='false'
        Plugins__InstallDirectory=(Join-Path $data 'plugins'); Plugins__ShadowCopyDirectory=(Join-Path $data 'shadow')
        Theming__Path=(Join-Path $binaries 'themes'); Theming__InstallDirectory=(Join-Path $data 'themes')
        Identity__KeysDirectory=(Join-Path $data 'keys'); Jobs__Worker='false'; Shell__DescriptorPollInterval='00:00:05'
        Logging__Console__FormatterName='json'; Logging__LogLevel__Default='Warning'; Logging__LogLevel__Microsoft='Warning'; 'Logging__LogLevel__NetPress.Kernel.Shells'='Information'
    }
    if ($TraceStartup) {
        $childEnvironment['Logging__Console__FormatterOptions__UseUtcTimestamp']='true'
        $childEnvironment['Logging__Console__FormatterOptions__TimestampFormat']="yyyy-MM-ddTHH:mm:ss.fffffff'Z'"
        $childEnvironment['Logging__LogLevel__Microsoft.Hosting.Lifetime']='Information'
        $childEnvironment['Logging__LogLevel__NetPress.Data.CoreMigrator']='Information'
    }
    for ($index=0; $index -lt 9; $index++) { $childEnvironment["Plugins__DevPaths__$index"] = Join-Path $binaries ('plugins/' + (@($sampleInfo.id) + @($fixtureInfo.id))[$index]) }
    [void](Invoke-BenchmarkCli @('install','--name','Isolated benchmark','--url',$baseUrl))
    foreach ($id in @($sampleInfo.id) + @($fixtureInfo.id)) { [void](Invoke-BenchmarkCli @('plugin','enable',$id)) }
    Verify-EnabledPlugins
    $body = $marker + (' PostgreSQL Release benchmark article.' * 64)
    [void](Invoke-BenchmarkCli @('content','create','--type','post','--title','Benchmark article','--slug','netpress-benchmark-post','--status','published','--body',$body))
    # 监听前的旧连接在 Windows 上可能等待两秒才报告拒绝。限制回环建连耗时，已连接的首次真实 GET 仍等完整正文。
    $handler = [Net.Http.SocketsHttpHandler]::new(); $handler.UseProxy=$false; $handler.AllowAutoRedirect=$false
    $handler.ConnectTimeout=[TimeSpan]::FromMilliseconds(100)
    $http = [Net.Http.HttpClient]::new($handler); $http.Timeout=[TimeSpan]::FromSeconds(10)
    $http.DefaultRequestHeaders.CacheControl=[Net.Http.Headers.CacheControlHeaderValue]::new(); $http.DefaultRequestHeaders.CacheControl.NoCache=$true
    $phaseFile = Join-Path $runPath 'phase.txt'; Set-Phase 'warmup'
    foreach ($iteration in 1..$ColdRuns) {
        $name = "host-cold-$iteration"
        $hostProcess = Start-Owned $dotnet @($hostDll,'--urls',$baseUrl,'--environment','Production','--contentRoot',(Join-Path $binaries 'host'),'--DataDirectory',$data) $name $true
        $page = Wait-Article $hostProcess $true ([bool]$TraceStartup)
        $elapsed = ([Diagnostics.Stopwatch]::GetTimestamp() - $hostProcess.stamp) * 1000.0 / [Diagnostics.Stopwatch]::Frequency
        $hostProcess.coldMeasuredMs=$elapsed
        $version = Verify-HostPlugins
        if ($TraceStartup) { $hostProcess.shellReport=Read-StartupShellReport $version }
        $cold.Add(@{iteration=$iteration; milliseconds=$elapsed; descriptorVersion=$version; pid=$hostProcess.process.Id})
        Write-Json 'cold-starts.json' @($cold)
        if ($iteration -eq 1) { [IO.File]::WriteAllText((Join-Path $runPath 'first-article.html'),$page.body) }
        if ($iteration -lt $ColdRuns) { Close-Owned $hostProcess }
    }
    foreach ($iteration in 1..$WarmupRequests) { if ($WarmupRequests -eq 0) { break }; Assert-Benchmark ((Read-Article).valid) "预热文章 $iteration" }
    Set-Phase 'steady'
    $steadyJobs = @(Start-Requests 'steady' $Concurrency $RequestCount)
    Finish-Requests $steadyJobs 'steady'
    Set-Phase 'hot-baseline'
    $hotJobs = @(Start-Requests 'hot' $RebuildConcurrency)
    # 先确认各工人已产生真实响应，避免只启动了线程但未与重建重叠。
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while ((Ready-WorkerCount 'hot') -lt $RebuildConcurrency) {
        if ($watch.Elapsed.TotalSeconds -gt $TimeoutSeconds) { throw '并发工人未开始真实请求。' }
        Start-Sleep -Milliseconds 25
    }
    foreach ($cycle in 1..$RebuildCycles) {
        Set-Phase "hot-disable-$cycle"
        [void](Invoke-BenchmarkCli @('plugin','disable',$referenceB))
        [void](Wait-Article $hostProcess $false)
        Set-Phase "hot-enable-$cycle"
        $watch=[Diagnostics.Stopwatch]::StartNew()
        [void](Invoke-BenchmarkCli @('plugin','enable',$referenceB))
        [void](Wait-Article $hostProcess $true)
        $visible=$watch.Elapsed.TotalMilliseconds
        $version=Verify-HostPlugins
        $transitions.Add(@{cycle=$cycle; descriptorVersion=$version; cliToVisibleMilliseconds=$visible})
    }
    Finish-Requests $hotJobs 'hot'
    Verify-EnabledPlugins
    Close-Owned $hostProcess
    $builds=@(Get-Content -LiteralPath (Join-Path $runPath ($hostProcess.name + '.stdout.log')) | ForEach-Object {
        try {
            $line = $_ | ConvertFrom-Json
            if ($line.Category -eq 'NetPress.Kernel.Shells.ShellHost' -and $line.EventId -eq 203 -and $line.State.Plugins -eq 20 -and !$line.State.SafeMode) {
                [pscustomobject]@{version=[long]$line.State.Version; milliseconds=[double]$line.State.Build}
            }
        } catch { }
    })
    foreach ($transition in $transitions) {
        $build=@($builds | Where-Object version -eq $transition.descriptorVersion)
        Assert-Benchmark ($build.Count -eq 1) "找到第 $($transition.cycle) 次真实 20 插件宿主构建日志"
        $transition.buildMilliseconds=$build[0].milliseconds
    }
    $steadyRows=@(Get-ChildItem -LiteralPath $runPath -Filter 'steady-*.csv' | ForEach-Object { Import-Csv -LiteralPath $_.FullName })
    $hotRows=@(Get-ChildItem -LiteralPath $runPath -Filter 'hot-*.csv' | ForEach-Object { Import-Csv -LiteralPath $_.FullName })
    $allRows=@($steadyRows)+@($hotRows)
    $failed=@($allRows | Where-Object valid -ne 'True')
    $nonces=@($allRows | Where-Object valid -eq 'True' | ForEach-Object nonce)
    Assert-Benchmark ($steadyRows.Count -eq $RequestCount) '稳态请求样本数准确'
    Assert-Benchmark ($nonces.Count -eq @($nonces | Sort-Object -Unique).Count) '所有成功 HTML 渲染标记唯一，未复用整页缓存'
    foreach ($cycle in 1..$RebuildCycles) { Assert-Benchmark (@($hotRows | Where-Object phase -eq "hot-enable-$cycle").Count -gt 0) "第 $cycle 次重建期间有并发真实文章样本" }
    $metrics=[ordered]@{coldStartP95Ms=(Percentile @($cold | ForEach-Object milliseconds)); uncachedArticleP95Ms=(Percentile @($steadyRows.elapsedMs)); shellRebuildP95Ms=(Percentile @($transitions | ForEach-Object buildMilliseconds)); cliToVisibleP95Ms=(Percentile @($transitions | ForEach-Object cliToVisibleMilliseconds))}
    $comparison=@()
    if ($Baseline) {
        $previous=Get-Content -LiteralPath $Baseline -Raw | ConvertFrom-Json
        Assert-Benchmark ($previous.schemaVersion -eq 1 -and ($previous.configuration | ConvertTo-Json -Depth 10 -Compress) -ceq ($configuration | ConvertTo-Json -Depth 10 -Compress)) '基线版本及测试组合/负载参数一致'
        Assert-Benchmark ($previous.postgresImageId -ceq $image) '基线使用相同 PG 镜像摘要'
        foreach ($key in $metrics.Keys) {
            $old=[double]$previous.metrics.$key; $value=[double]$metrics[$key]
            Assert-Benchmark ($old -gt 0) "基线 $key 为有效正数"
            $comparison+=Compare-Metric $key $old $value
        }
    }
    $goals=@{coldStart=($metrics.coldStartP95Ms -lt 3000); uncachedArticle=($metrics.uncachedArticleP95Ms -lt 50); shellRebuild=($metrics.shellRebuildP95Ms -lt 1000); zeroFailures=($failed.Count -eq 0)}
    $summary=@{schemaVersion=1; configuration=$configuration; metrics=$metrics; goals=$goals; baselineComparison=$comparison; requests=@{steady=$steadyRows.Count; duringRebuild=$hotRows.Count; failures=$failed.Count}; coldStarts=@($cold); rebuilds=@($transitions); machine=@{os=[Runtime.InteropServices.RuntimeInformation]::OSDescription; architecture=[Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString(); processors=[Environment]::ProcessorCount; runtime=$actualRuntime; dotnetSdk=(& $dotnet --version)}; postgresImageId=$image; limitations=$plan.limitations; passed=(!($goals.Values -contains $false) -and !(@($comparison | Where-Object regression).Count))}
    Write-Json 'summary.json' $summary
    if (!$summary.passed) { throw '基准存在目标未达标、真实失败请求或超过 10% 的退化；见 summary.json。' }
} catch { $failure=Redact $_.Exception.Message }
finally {
    [IO.File]::WriteAllText((Join-Path $runPath 'hot.stop'),'stop')
    foreach ($job in $jobs) { if ($job.State -notin @('Completed','Failed','Stopped')) { $job | Stop-Job }; $job | Remove-Job -Force }
    foreach ($entry in $owned) { try { Close-Owned $entry } catch { $failure='子进程清理失败；' + $failure } }
    if ($http) { $http.Dispose() }
    if ($containerId -match '^[0-9a-f]{64}$') {
        try {
            $identity=Invoke-Owned $docker @('inspect','--format','{{.Id}}|{{.Name}}|{{index .Config.Labels "netpress.benchmark"}}',$containerId) 'docker-verify-owned'
            if ($identity -cne "$containerId|/$containerName|$runId") { throw '容器身份不匹配，拒绝清理。' }
            [void](Invoke-Owned $docker @('stop','--time','10',$containerId) 'docker-stop-owned')
            Write-Json 'cleanup.json' @{ownedContainer=$containerId; stopped=$true; autoRemove=$true; filesystemDeleted=$false}
        } catch { $failure='隔离容器清理未完成；' + $failure }
    }
    $secret=$null; $childEnvironment.Clear()
}
if ($failure) { Write-Json 'result.json' @{passed=$false; error=$failure; summaryWritten=($null -ne $summary)}; throw "基准失败：$failure 证据：$runPath" }
Write-Json 'result.json' @{passed=$true}
Write-Output "BENCHMARK PASS：$runPath"
