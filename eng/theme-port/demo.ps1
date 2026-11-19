param(
    [Parameter(Mandatory = $true)][string]$DataDirectory,
    [Parameter(Mandatory = $true)][string]$AdminPassword,
    [string]$Url = 'http://127.0.0.1:5097'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$data = [IO.Path]::GetFullPath($DataDirectory)
if (Test-Path -LiteralPath $data) { throw '演示目录必须尚不存在，避免修改已有站点。' }
$cli = Join-Path $repo 'artifacts/bin/NetPress.Cli/release/netpress.dll'
if (!(Test-Path -LiteralPath $cli)) { throw '请先从仓库根目录运行 dotnet build -c Release。' }
function Invoke-NetPress([string[]]$Arguments) {
    & dotnet $cli --data-directory $data @Arguments
    if ($LASTEXITCODE -ne 0) { throw "NetPress 命令失败：$($Arguments[0])" }
}
Push-Location $repo
try {
    Invoke-NetPress @('install', '--name', '日常之间 · Field Notes', '--url', $Url, '--locale', 'zh-CN', '--time-zone', 'Asia/Shanghai', '--admin-user', 'demo', '--admin-email', 'demo@example.com', '--admin-password', $AdminPassword)
    $scenes = @(
        @('从一朵花开始的观察', 'a-small-beginning', 'northern-buttercups-flowers.webp'),
        @('在城市之外，重新发现日常', 'outside-the-city', 'marshland-birds-square.webp'),
        @('让文字拥有呼吸的空间', 'room-for-words', 'typewriter.webp')
    )
    foreach ($scene in $scenes) {
        $upload = Invoke-NetPress @('media', 'upload', (Join-Path $repo "themes/twentytwentyfive/assets/images/$($scene[2])"), '--title', $scene[0], '--alt', $scene[0])
        $match = [regex]::Match(($upload -join "`n"), '#(\d+)')
        if (!$match.Success) { throw '未能读取媒体上传结果。' }
        Invoke-NetPress @('content', 'create', '--title', $scene[0], '--slug', $scene[1], '--status', 'published', '--featured', $match.Groups[1].Value, '--excerpt', '记录自然、城市和生活中值得停留的片刻。', '--body', "好的设计给内容留下空间。这个案例使用 NetPress 原生区块与主题能力。`n文字、图片与留白共同组成阅读的节奏。你可以在编辑器中修改这些内容，也可以从主题图案开始创作。")
    }
    Invoke-NetPress @('content', 'create', '--type', 'page', '--title', '关于这个案例', '--slug', 'about', '--status', 'published', '--body', 'Twenty Twenty-Five for NetPress：以原版设计为基线，使用 Liquid 页面框架、原生可编辑区域和内容区块。')
    Invoke-NetPress @('content', 'create', '--type', 'page', '--title', '图案展示', '--slug', 'patterns', '--status', 'published', '--body-file', (Join-Path $repo 'themes/twentytwentyfive/patterns/hero-full-width-image.json'))
    Write-Output "演示数据已创建：$data；管理员 demo；站点 $Url。启动宿主时将 DataDirectory 指向此目录。"
}
finally { Pop-Location }
