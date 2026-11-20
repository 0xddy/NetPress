#Requires -Version 7.0
<#
.SYNOPSIS
使用真实 Aspire 编排、独立 PostgreSQL 卷和数据目录进行本机烟测。
.DESCRIPTION
仅支持 Windows；需要 Docker 已缓存 postgres:18.3、redis:8.6、axllent/mailpit:latest。
结束时停止本次宿主并回收该次创建的容器、临时卷和会话网络。原始记录保存在 artifacts/apphost。
通过普通安装和找回密码表单验证后台任务经 SMTP 投递到本次 Mailpit；Redis 仅验证 PONG。
.EXAMPLE
pwsh -File eng/smoke-apphost.ps1 -Configuration Release
#>
[CmdletBinding()]
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw '此烟测使用 Windows 进程树和监听端口查询。' }
$repo = Split-Path -Parent $PSScriptRoot
$suffix = 'np-smoke-' + [Guid]::NewGuid().ToString('N')
$run = Join-Path $repo ('artifacts/apphost/run-' + [Guid]::NewGuid().ToString('N'))
$data = Join-Path $run 'data'
$buildArtifacts = Join-Path $run 'build'
[void][IO.Directory]::CreateDirectory($data)
$volume = $suffix + '-postgres-data'
$postgresPassword = [Guid]::NewGuid().ToString('N')
$redisPassword = [Guid]::NewGuid().ToString('N')
$adminPassword = 'Np!' + [Guid]::NewGuid().ToString('N') + 'a9'
$adminName = 'smoke' + [Guid]::NewGuid().ToString('N')
$adminEmail = "$adminName@netpress.invalid"
$app = $null
$stdout = $null
$stderr = $null
$containers = @()
$ownedHost = $null
$result = [ordered]@{ Passed = $false; Configuration = $Configuration; ResourceSuffix = $suffix;
    PostgresVolume = $volume; DataDirectory = $data; EvidenceDirectory = $run;
    NotVerified = @('宿主消费 Redis 缓存'); Containers = @() }

function Protect-Text([string]$Value) {
    $Value = $Value.Replace($postgresPassword, '[REDACTED]').Replace($redisPassword, '[REDACTED]').Replace($adminPassword, '[REDACTED]')
    return [regex]::Replace($Value, '(?i)([?&]t=|token[=: ]+|password[=: ]+)[^\s;"&]+', '$1[REDACTED]')
}

# 仅取普通表单的隐藏字段，保留 Blazor 的表单处理器和防伪令牌；不落盘令牌。
function Get-HiddenFields([string]$Html) {
    $fields = @{}
    foreach ($input in [regex]::Matches($Html, '<input\b[^>]*>', 'IgnoreCase')) {
        $attributes = @{}
        foreach ($attribute in [regex]::Matches($input.Value, '([\w-]+)="([^"]*)"')) {
            $attributes[$attribute.Groups[1].Value] = [Net.WebUtility]::HtmlDecode($attribute.Groups[2].Value)
        }
        if ($attributes['type'] -eq 'hidden' -and $attributes.ContainsKey('name')) {
            $fields[$attributes['name']] = $attributes['value']
        }
    }
    if (-not $fields['__RequestVerificationToken']) { throw '普通表单缺少防伪令牌' }
    return $fields
}

function New-OwnedProcess([string]$Executable, [string[]]$Arguments, [hashtable]$Variables = @{}) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable
    $info.WorkingDirectory = $repo
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    # 桌面代理的精简环境可能缺少 OS；Aspire 的 DCP 路径推导需要它补上 .exe。
    $info.Environment['OS'] = 'Windows_NT'
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($entry in $Variables.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    return [Diagnostics.Process]::Start($info)
}

function Invoke-Owned([string]$Executable, [string[]]$Arguments, [hashtable]$Variables = @{}, [string]$LogName = '') {
    $process = New-OwnedProcess $Executable $Arguments $Variables
    $outputTask = $process.StandardOutput.ReadToEndAsync()
    $errorTask = $process.StandardError.ReadToEndAsync()
    try {
        if (-not $process.WaitForExit(600000)) { $process.Kill($true); throw "$Executable 超时" }
        $output = Protect-Text ($outputTask.GetAwaiter().GetResult() + $errorTask.GetAwaiter().GetResult())
        if ($LogName) { [IO.File]::WriteAllText((Join-Path $run $LogName), $output) }
        if ($process.ExitCode -ne 0) {
            if ($LogName) { throw "$Executable 退出码 $($process.ExitCode)，详见 $LogName" }
            throw "$Executable 退出码 $($process.ExitCode)：$output"
        }
        return $output.Trim()
    }
    finally { $process.Dispose() }
}

function Get-FreePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}

function Remove-SmokeResources {
    $ids = @()
    $networks = @{}
    $rows = Invoke-Owned docker @('ps', '-a', '--no-trunc', '--filter', "name=$suffix", '--format', '{{.ID}} {{.Names}}')
    foreach ($row in ($rows -split '\r?\n')) {
        if (!$row) { continue }
        if ($row -notmatch "^([a-f0-9]{64}) (postgres|redis|mailpit)-[a-z0-9]+-$suffix$") {
            throw "临时容器名称与预期不符：$row"
        }
        $id = $Matches[1]
        $ids += $id
        $attached = (Invoke-Owned docker @('inspect', '--format', '{{json .NetworkSettings.Networks}}', $id)) | ConvertFrom-Json -AsHashtable
        foreach ($name in $attached.Keys) {
            if ($name -like 'aspire-session-network-*') { $networks[$attached[$name].NetworkID] = $true }
        }
    }
    foreach ($id in $ids) {
        try { [void](Invoke-Owned docker @('rm', '--force', '--volumes', $id)) }
        catch {
            if (Invoke-Owned docker @('ps', '-a', '--no-trunc', '--filter', "id=$id", '--format', '{{.ID}}')) { throw }
        }
    }
    foreach ($id in $networks.Keys) {
        $existing = Invoke-Owned docker @('network', 'ls', '--no-trunc', '--filter', "id=$id", '--format', '{{.ID}}')
        if ($existing -eq $id) {
            $net = (Invoke-Owned docker @('network', 'inspect', '--format', '{{json .}}', $id)) | ConvertFrom-Json -AsHashtable
            if ($net.Containers.Count -eq 0 -and $net.Labels['com.microsoft.developer.usvc-dev.persistent'] -eq 'false' -and
                [DateTimeOffset]::Parse($net.Created) -ge $app.StartTime) { [void](Invoke-Owned docker @('network', 'rm', $id)) }
        }
    }
    $existing = Invoke-Owned docker @('volume', 'ls', '--filter', "name=^$volume$", '--format', '{{.Name}}')
    if ($existing -eq $volume) { [void](Invoke-Owned docker @('volume', 'rm', $volume)) }
}

function Get-OwnedProcesses {
    $all = @(Get-CimInstance Win32_Process)
    $ids = [Collections.Generic.HashSet[int]]::new()
    [void]$ids.Add($app.Id)
    do {
        $changed = $false
        foreach ($item in $all) {
            # DCP 经短命启动器脱离父进程，但 --monitor 仍明确指向本次 AppHost。
            $monitored = $item.Name -eq 'dcp.exe' -and $item.CommandLine -match '--monitor (\d+)' -and $ids.Contains([int]$Matches[1])
            if (($ids.Contains([int]$item.ParentProcessId) -or $monitored) -and $ids.Add([int]$item.ProcessId)) { $changed = $true }
        }
    } while ($changed)
    return @($all | Where-Object { $ids.Contains([int]$_.ProcessId) })
}

try {
    if (Invoke-Owned docker @('volume', 'ls', '--filter', "name=^$volume$", '--format', '{{.Name}}')) {
        throw "预期全新的 PostgreSQL 卷已存在：$volume"
    }
    foreach ($image in @('postgres:18.3', 'redis:8.6', 'axllent/mailpit:latest')) {
        # 只查询镜像标识，不输出环境变量或凭证。
        $identity = Invoke-Owned docker @('image', 'inspect', '--format', '{{.Id}} {{join .RepoDigests ","}}', $image)
        Add-Content (Join-Path $run 'images.txt') "$image $identity"
    }
    # 独立构建输出避免占用现有宿主文件；仅从本机 NuGet 缓存还原，不访问外部源。
    [void](Invoke-Owned dotnet @('build', 'src/NetPress.AppHost/NetPress.AppHost.csproj', '-c', $Configuration,
        '--artifacts-path', $buildArtifacts, '--source', (Join-Path $env:USERPROFILE '.nuget/packages')) @{} 'build.log')
    $environmentValues = @{
        DOTNET_ENVIRONMENT = 'Development'; ASPNETCORE_ENVIRONMENT = 'Development';
        ASPNETCORE_URLS = "http://127.0.0.1:$(Get-FreePort)";
        ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL = "http://127.0.0.1:$(Get-FreePort)";
        ASPIRE_RESOURCE_SERVICE_ENDPOINT_URL = "http://127.0.0.1:$(Get-FreePort)";
        ASPIRE_ALLOW_UNSECURED_TRANSPORT = 'true';
        DcpPublisher__RandomizePorts = 'true'; DcpPublisher__ResourceNameSuffix = $suffix;
        DcpPublisher__WaitForResourceCleanup = 'true'; Redis__Enabled = 'true';
        Postgres__DataVolume = $volume; NetPress__DataDirectory = $data; ArtifactsPath = $buildArtifacts
    }
    # 参数名包含连字符，不能通过普通环境变量名称写法推导。
    $environmentValues['Parameters__postgres-password'] = $postgresPassword
    $environmentValues['Parameters__redis-password'] = $redisPassword
    $app = New-OwnedProcess dotnet @('run', '--project', 'src/NetPress.AppHost/NetPress.AppHost.csproj',
        '-c', $Configuration, '--artifacts-path', $buildArtifacts, '--no-build', '--no-restore', '--no-launch-profile') $environmentValues
    $stdout = $app.StandardOutput.ReadToEndAsync()
    $stderr = $app.StandardError.ReadToEndAsync()
    Write-Host "Aspire 烟测已启动；证据目录：$run"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $hostUrl = $null
    while ($timer.Elapsed.TotalSeconds -lt 180) {
        if ($app.HasExited) { throw "AppHost 提前退出：$($app.ExitCode)" }
        $containers = @((Invoke-Owned docker @('ps', '-a', '--filter', "name=$suffix", '--format', '{{.Names}}')) -split '\r?\n' | Where-Object { $_ })
        if ($containers.Count -eq 3) {
            # dotnet run 的短命启动器可能退出；以下再用状态页中的唯一数据目录确认归属。
            $hostProcesses = @(Get-CimInstance Win32_Process -Filter "Name = 'NetPress.Host.exe'" |
                Where-Object { $_.CreationDate -ge $app.StartTime })
            foreach ($hostProcess in $hostProcesses) {
                $listeners = @(Get-NetTCPConnection -State Listen -OwningProcess $hostProcess.ProcessId -ErrorAction SilentlyContinue)
                foreach ($listener in $listeners) {
                    try {
                        $candidate = "http://127.0.0.1:$($listener.LocalPort)"
                        $hello = Invoke-WebRequest "$candidate/_np/hello" -TimeoutSec 2 -SkipHttpErrorCheck
                        if ([int]$hello.StatusCode -eq 200 -and $hello.Content -match 'PostgreSQL' -and $hello.Content.Contains([Net.WebUtility]::HtmlEncode($data))) {
                            if ($listener.LocalAddress -notin @('127.0.0.1', '::1')) { throw '宿主监听地址不是回环地址' }
                            $hostUrl = $candidate
                            $ownedHost = $hostProcess
                            [IO.File]::WriteAllText((Join-Path $run 'host-hello.html'), $hello.Content)
                            break
                        }
                    } catch { }
                }
                if ($hostUrl) { break }
            }
        }
        if ($hostUrl) { break }
        Start-Sleep -Milliseconds 750
    }
    if (-not $hostUrl) { throw '180 秒内未发现本次独立数据目录的 HTTP 宿主' }
    $result.HostUrl = $hostUrl
    $setup = Invoke-WebRequest "$hostUrl/setup" -SessionVariable browserSession -TimeoutSec 20 -SkipHttpErrorCheck
    if ([int]$setup.StatusCode -ne 200 -or $setup.Content -notmatch 'NetPress' -or $setup.Content -notmatch '<form') { throw '安装页没有返回预期表单' }
    $health = Invoke-WebRequest "$hostUrl/health" -TimeoutSec 10
    $result.Http = @{ SetupStatus = [int]$setup.StatusCode; HealthStatus = [int]$health.StatusCode }
    foreach ($container in $containers) {
        $inspect = (Invoke-Owned docker @('inspect', '--format', '{{json .}}', $container)) | ConvertFrom-Json
        $bindings = @($inspect.NetworkSettings.Ports.PSObject.Properties | ForEach-Object { $_.Value } | Where-Object { $_ })
        foreach ($binding in $bindings) {
            if ($binding.HostIp -notin @('127.0.0.1', '::1')) { throw "$container 存在非回环端口" }
        }
        $result.Containers += @{ Name = $container; Image = $inspect.Config.Image; ImageId = $inspect.Image;
            Ports = $inspect.NetworkSettings.Ports; Mounts = @($inspect.Mounts | Select-Object Type, Name, Destination) }
        if ($container -like 'postgres-*') {
            if ($volume -notin @($inspect.Mounts | ForEach-Object Name)) { throw 'PostgreSQL 没有使用本次唯一数据卷' }
            $sql = 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'
            $migrations = Invoke-Owned docker @('exec', '--env', 'PGPASSWORD', $container, 'psql', '-U', 'postgres', '-d', 'netpress', '-At', '-c', $sql) @{ PGPASSWORD = $postgresPassword }
            if (-not $migrations) { throw 'PostgreSQL 迁移表为空' }
            [IO.File]::WriteAllText((Join-Path $run 'postgres-migrations.txt'), $migrations)
            $result.PostgresMigrations = @($migrations -split '\r?\n')
        } elseif ($container -like 'redis-*') {
            $pong = Invoke-Owned docker @('exec', '--env', 'REDISCLI_AUTH', $container, 'redis-cli', 'PING') @{ REDISCLI_AUTH = $redisPassword }
            if ($pong -ne 'PONG') { throw 'Redis 未返回 PONG' }
            $result.RedisPing = $pong
        } elseif ($container -like 'mailpit-*') {
            $port = $inspect.NetworkSettings.Ports.'8025/tcp'[0].HostPort
            $mail = Invoke-RestMethod "http://127.0.0.1:$port/api/v1/messages" -TimeoutSec 10
            if ($null -eq $mail.total) { throw 'Mailpit API 返回值缺少 total' }
            $result.Mailpit = @{ ApiStatus = 200; MessageCount = $mail.total }
            $mailpitUrl = "http://127.0.0.1:$port"
            if ([int]$mail.total -ne 0) { throw '本次专属 Mailpit 初始邮件不为空' }
        }
    }
    if (-not $result.Contains('PostgresMigrations') -or -not $result.Contains('RedisPing') -or -not $result.Contains('Mailpit')) { throw '资源验证不完整' }
    # 完整走三步安装向导，不调用管理 API 或直接写入数据库。
    foreach ($step in 1..3) {
        $fields = Get-HiddenFields $setup.Content
        if ($fields['step'] -ne "$step") { throw "安装向导没有进入预期第 $step 步" }
        $fields['go'] = 'next'
        if ($step -eq 2) {
            $fields['name'] = $suffix; $fields['url'] = $hostUrl
            $fields['locale'] = 'zh-CN'; $fields['timeZone'] = 'Asia/Shanghai'
        } elseif ($step -eq 3) {
            $fields['userName'] = $adminName; $fields['email'] = $adminEmail
            $fields['password'] = $adminPassword; $fields['passwordConfirm'] = $adminPassword
        }
        $setup = Invoke-WebRequest "$hostUrl/setup" -Method Post -Body $fields -WebSession $browserSession -TimeoutSec 60 -SkipHttpErrorCheck
        if ([int]$setup.StatusCode -ne 200) { throw "安装向导第 $step 步 HTTP $($setup.StatusCode)" }
    }
    $postgres = @($containers | Where-Object { $_ -like 'postgres-*' })[0]
    # 只读核对本次管理员 ID；SQL 只包含脚本生成的十六进制用户名和 .invalid 地址。
    $sql = "SELECT id FROM users WHERE user_name = '$adminName' AND email = '$adminEmail';"
    $adminId = Invoke-Owned docker @('exec', '--env', 'PGPASSWORD', $postgres, 'psql', '-U', 'postgres', '-d', 'netpress', '-At', '-c', $sql) @{ PGPASSWORD = $postgresPassword }
    if ($adminId -notmatch '^\d+$') { throw '安装向导没有创建本次唯一管理员' }
    $result.Installation = @{ AdminId = $adminId; Email = $adminEmail; WizardSteps = 3 }
    $lost = Invoke-WebRequest "$hostUrl/admin/lost-password" -WebSession $browserSession -TimeoutSec 20
    $fields = Get-HiddenFields $lost.Content
    if ($fields['resetUrl'] -ne '/admin/reset-password' -or $fields['doneUrl'] -ne '/admin/lost-password' -or
        $lost.Content -notmatch 'action="/account/lost-password"') { throw '找回密码表单不符合预期' }
    $fields['userName'] = $adminEmail
    $sent = Invoke-WebRequest "$hostUrl/account/lost-password" -Method Post -Body $fields -WebSession $browserSession -TimeoutSec 20
    if ($sent.BaseResponse.RequestMessage.RequestUri.AbsolutePath -ne '/admin/lost-password' -or
        $sent.BaseResponse.RequestMessage.RequestUri.Query -notmatch 'sent=1') { throw '找回密码提交没有返回成功标记' }
    # 由真实后台任务投递；只读 Mailpit API，邮件正文与重置令牌始终只在内存里。
    $deliveryTimer = [Diagnostics.Stopwatch]::StartNew()
    $delivered = $false
    while ($deliveryTimer.Elapsed.TotalSeconds -lt 90) {
        $mail = Invoke-RestMethod "$mailpitUrl/api/v1/messages" -TimeoutSec 10
        foreach ($summary in $mail.messages) {
            $message = Invoke-RestMethod "$mailpitUrl/api/v1/message/$($summary.ID)" -TimeoutSec 10
            $recipients = @($message.To | ForEach-Object Address)
            if ($recipients.Count -ne 1 -or $recipients[0] -cne $adminEmail) { throw 'Mailpit 收到非本次唯一测试收件人的邮件' }
            $body = [Net.WebUtility]::HtmlDecode($message.Text + "`n" + $message.HTML)
            $links = [regex]::Matches($body, 'https?://[^\s<>"'']+/admin/reset-password\?[^\s<>"'']+')
            foreach ($link in $links) {
                $uri = [Uri]$link.Value
                if ($uri.GetLeftPart([UriPartial]::Authority) -cne $hostUrl) { throw '重置链接不属于本次宿主' }
                $query = @{}
                foreach ($pair in $uri.Query.TrimStart('?').Split('&')) {
                    $parts = $pair.Split('=', 2)
                    if ($parts.Count -eq 2) { $query[$parts[0]] = [Uri]::UnescapeDataString($parts[1]) }
                }
                if ($query['uid'] -ne $adminId -or -not $query['token']) { throw '重置链接用户 ID 或令牌不符合预期' }
                $reset = Invoke-WebRequest $uri.AbsoluteUri -WebSession $browserSession -TimeoutSec 20 -SkipHttpErrorCheck
                if ([int]$reset.StatusCode -ne 200 -or $reset.Content -notmatch 'id="np-rp-pass"') { throw '本次重置链接没有显示密码表单' }
                $result.MailDelivery = @{ Transport = 'smtp'; Recipient = $adminEmail; UserId = $adminId;
                    ResetOrigin = $hostUrl; ResetPath = $uri.AbsolutePath; ResetFormStatus = [int]$reset.StatusCode;
                    MessageId = $summary.ID; MessageCount = $mail.total; BackgroundDelivery = $true }
                $delivered = $true
                break
            }
            if ($delivered) { break }
        }
        if ($delivered) { break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $delivered) { throw '90 秒内本次 Mailpit 未收到符合收件人、宿主和用户 ID 的重置邮件' }
    $result.Passed = $true
    Write-Host "烟测通过：$hostUrl；安装向导、后台任务 SMTP 投递、Mailpit 收件人与重置表单均通过；Redis 仅验证 PONG。"
}
catch {
    $result.Error = Protect-Text $_.Exception.Message
    throw $result.Error
}
finally {
    if ($app) {
        $ownedProcesses = @(Get-OwnedProcesses)
        if (-not $app.HasExited) { $app.Kill($true); $app.WaitForExit() }
        foreach ($owned in $ownedProcesses) {
            $process = Get-Process -Id $owned.ProcessId -ErrorAction SilentlyContinue
            if ($process -and $process.StartTime -eq $owned.CreationDate) { $process.Kill($true) }
        }
        if ($ownedHost) {
            $process = Get-Process -Id $ownedHost.ProcessId -ErrorAction SilentlyContinue
            if ($process -and $process.StartTime -eq $ownedHost.CreationDate) { $process.Kill($true) }
        }
        if ($stdout -and $stderr) {
            $log = Protect-Text ($stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult())
            [IO.File]::WriteAllText((Join-Path $run 'apphost.log'), $log)
        }
        $app.Dispose()
    }
    $result.ProcessTreeStopped = $true
    try {
        if ($app) { Remove-SmokeResources }
        if ($app -and (Test-Path -LiteralPath $buildArtifacts)) {
            [void](Invoke-Owned dotnet @('clean', 'src/NetPress.AppHost/NetPress.AppHost.csproj',
                '-c', $Configuration, '--artifacts-path', $buildArtifacts) @{ OS = 'Windows_NT' } 'clean.log')
        }
        $result.Cleanup = '本次临时容器、卷和会话网络已回收。'
    } catch {
        $result.Passed = $false
        $result.Cleanup = Protect-Text $_.Exception.Message
        throw
    } finally {
        [IO.File]::WriteAllText((Join-Path $run 'result.json'), ($result | ConvertTo-Json -Depth 12))
        Write-Host "结果：$(Join-Path $run 'result.json')"
    }
}
