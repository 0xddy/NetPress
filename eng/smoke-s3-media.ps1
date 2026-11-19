#Requires -Version 7.0
<#
.SYNOPSIS
使用独立 RustFS 容器与随机凭证运行真实 S3 媒体站点验收，不接触用户桶或 AWS 账户。
.DESCRIPTION
需要 Docker 中已有下方固定摘要的 RustFS 镜像，以及已执行 dotnet restore
tests/NetPress.Content.Tests/NetPress.Content.Tests.csproj。脚本不拉取镜像，自动构建指定配置。
.EXAMPLE
pwsh -File eng/smoke-s3-media.ps1 -Configuration Release
.EXAMPLE
pwsh -File eng/smoke-s3-media.ps1 -Configuration Release -VerifyRestore
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$VerifyRestore
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$run = Join-Path $repo ('artifacts/s3-media/smoke-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$name = 'netpress-s3-smoke-' + [Guid]::NewGuid().ToString('N')
$image = 'rustfs/rustfs@sha256:8cc9801755448b71a786705ce76692c77e14936cccd87cf2fc31842e58f4d1ff'
$key = 'np' + [Guid]::NewGuid().ToString('N')
$secret = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')

function Invoke-Owned([string]$Executable, [string[]]$Arguments, [hashtable]$EnvironmentValues = @{}, [string]$LogName = '') {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Executable
    $info.WorkingDirectory = $repo
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    foreach ($variable in @($info.Environment.Keys)) {
        if ($variable -match '^(AWS_|NETPRESS_S3_|Media__)') { [void]$info.Environment.Remove($variable) }
    }
    foreach ($entry in $EnvironmentValues.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    $process = [Diagnostics.Process]::Start($info)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    try {
        if (-not $process.WaitForExit(600000)) { $process.Kill($true); throw "$Executable 超时" }
        $output = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        # 证据中不留凭证，即使下游异常意外包含它们。
        $output = $output.Replace($key, '[REDACTED]').Replace($secret, '[REDACTED]')
        if ($LogName) { [IO.File]::WriteAllText((Join-Path $run $LogName), $output) }
        if ($process.ExitCode -ne 0) { throw "$Executable 退出码 $($process.ExitCode)：$output" }
        return $output.Trim()
    }
    finally { $process.Dispose() }
}

try {
    [void](Invoke-Owned docker @('run', '--pull', 'never', '--detach', '--name', $name, '--publish', '127.0.0.1::9000',
        '--env', 'RUSTFS_ACCESS_KEY', '--env', 'RUSTFS_SECRET_KEY', '--env', 'RUSTFS_CONSOLE_ENABLE=false', $image, '/data') @{
        RUSTFS_ACCESS_KEY = $key; RUSTFS_SECRET_KEY = $secret
    } 'container-start.log')
    $port = (Invoke-Owned docker @('port', $name, '9000/tcp')).Split(':')[-1]
    $endpoint = "http://127.0.0.1:$port"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $ready = $false
    while ($timer.Elapsed.TotalSeconds -lt 60) {
        try {
            $response = Invoke-WebRequest "$endpoint/health" -TimeoutSec 2 -SkipHttpErrorCheck
            if ([int]$response.StatusCode -lt 500) { $ready = $true; break }
        } catch { }
        Start-Sleep -Milliseconds 250
    }
    if (-not $ready) { throw '隔离 S3 容器未就绪' }
    Write-Host "S3 站点验收：$endpoint；证据目录：$run"
    $testEnvironment = @{
        NETPRESS_S3_SMOKE = '1'; NETPRESS_S3_ENDPOINT = $endpoint
        AWS_ACCESS_KEY_ID = $key; AWS_SECRET_ACCESS_KEY = $secret; AWS_REGION = 'us-east-1'; AWS_EC2_METADATA_DISABLED = 'true'
        NETPRESS_S3_VERIFY_RESTORE = $(if ($VerifyRestore) { '1' } else { '0' })
        NETPRESS_S3_EVIDENCE = $run
    }
    $result = Invoke-Owned dotnet @('test', 'tests/NetPress.Content.Tests/NetPress.Content.Tests.csproj',
        '-c', $Configuration, '--no-restore', '--filter-class', 'NetPress.Contents.Tests.S3MediaTests',
        '--report-trx', '--report-trx-filename', 's3-media.trx', '--results-directory', $run) $testEnvironment 'test.log'
    Write-Host $result
}
finally {
    [void](Invoke-Owned docker @('rm', '--force', '--volumes', $name) @{} 'container-cleanup.log')
    [IO.File]::WriteAllText((Join-Path $run 'environment.txt'), "Image=$image`nContainer=$name`nConfiguration=$Configuration`nVerifyRestore=$VerifyRestore`nContainerRemoved=true`n")
}
