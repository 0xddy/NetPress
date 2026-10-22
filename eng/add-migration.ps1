<#
.SYNOPSIS
  Adds one EF Core migration to both provider projects (PostgreSQL and SQLite) and normalizes line endings.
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
  if ($LASTEXITCODE -ne 0) { throw "build failed" }
  dotnet ef migrations add $Name --project src/NetPress.Data.PostgreSql --startup-project src/NetPress.Host --context NetPressDbContext --output-dir Migrations --no-build -- --Database:Provider=postgresql "--ConnectionStrings:netpress=Host=localhost;Database=netpress"
  if ($LASTEXITCODE -ne 0) { throw "postgresql migration failed" }
  dotnet ef migrations add $Name --project src/NetPress.Data.Sqlite --startup-project src/NetPress.Host --context NetPressDbContext --output-dir Migrations --no-build -- --Database:Provider=sqlite "--ConnectionStrings:netpress=Data Source=design.db"
  if ($LASTEXITCODE -ne 0) { throw "sqlite migration failed" }
  # dotnet ef writes UTF-8 BOM + CRLF on Windows; the repository uses LF without BOM.
  Get-ChildItem src/NetPress.Data.PostgreSql/Migrations, src/NetPress.Data.Sqlite/Migrations -Filter *.cs | ForEach-Object {
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    $text = [System.IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
    [System.IO.File]::WriteAllText($_.FullName, $text, $utf8)
  }
}
finally {
  Pop-Location
}
