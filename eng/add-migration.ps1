<#
.SYNOPSIS
  为 PostgreSQL、SQLite 和 MySQL 生成同名的 EF Core 迁移，并统一为 UTF-8 无 BOM、LF。
.EXAMPLE
  ./eng/add-migration.ps1 -Name AddContents
#>
param(
  [Parameter(Mandatory = $true)][string]$Name
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
  dotnet build src/NetPress.Host/NetPress.Host.csproj
  if ($LASTEXITCODE -ne 0) { throw "宿主构建失败" }
  dotnet ef migrations add $Name --project src/NetPress.Data.PostgreSql --startup-project src/NetPress.Host --context NetPressDbContext --output-dir Migrations --no-build -- --Database:Provider=postgresql "--ConnectionStrings:netpress=Host=localhost;Database=netpress"
  if ($LASTEXITCODE -ne 0) { throw "PostgreSQL 迁移生成失败" }
  dotnet ef migrations add $Name --project src/NetPress.Data.Sqlite --startup-project src/NetPress.Host --context NetPressDbContext --output-dir Migrations --no-build -- --Database:Provider=sqlite "--ConnectionStrings:netpress=Data Source=design.db"
  if ($LASTEXITCODE -ne 0) { throw "SQLite 迁移生成失败" }
  dotnet ef migrations add $Name --project src/NetPress.Data.MySql --startup-project src/NetPress.Host --context NetPressDbContext --output-dir Migrations --no-build -- --Database:Provider=mysql "--ConnectionStrings:netpress=Server=localhost;Database=netpress;User=netpress;SslMode=Disabled"
  if ($LASTEXITCODE -ne 0) { throw "MySQL 迁移生成失败" }
  # dotnet ef 在 Windows 上生成的文件可能带 BOM 和 CRLF，统一为仓库使用的格式。
  Get-ChildItem src/NetPress.Data.PostgreSql/Migrations, src/NetPress.Data.Sqlite/Migrations, src/NetPress.Data.MySql/Migrations -Filter *.cs | ForEach-Object {
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $text = [System.IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($_.FullName, $text, $utf8)
  }
}
finally {
  Pop-Location
}
