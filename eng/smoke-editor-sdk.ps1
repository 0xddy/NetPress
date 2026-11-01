#Requires -Version 7.0
<#
.SYNOPSIS
  从两个本地 tarball 验证独立编辑器插件的安装、类型和真实 Vite 构建。
.DESCRIPTION
  自动将 @netpress/i18n 与 @netpress/editor-sdk pack 到绝对路径。
  依赖已安装 client 开发依赖的仓库；消费者、包和日志保留在 artifacts/editor-sdk-release。
.EXAMPLE
  pwsh -File eng/smoke-editor-sdk.ps1
#>
[CmdletBinding()]
param([switch]$Offline)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$outputRoot = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/editor-sdk-release'))
$runPath = Join-Path $outputRoot ('smoke-' + [Guid]::NewGuid().ToString('N'))
$consumerPath = Join-Path $runPath 'consumer'
$packageCopies = Join-Path $runPath 'packages'
foreach ($directory in @($consumerPath, $packageCopies, (Join-Path $consumerPath 'src'))) {
    [void][IO.Directory]::CreateDirectory($directory)
}
Write-Host "验收证据目录：$runPath"
$pnpmCommand = (Get-Command pnpm -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
$log = Join-Path $runPath 'smoke.log'

function Invoke-SmokeStep([string]$Name, [scriptblock]$Command) {
    "`n=== $Name ===" | Tee-Object -FilePath $log -Append
    & $Command 2>&1 | Tee-Object -FilePath $log -Append
    if ($LASTEXITCODE -ne 0) { throw "$Name 失败（退出码 $LASTEXITCODE）；详见 $log" }
}

Push-Location (Join-Path $repo 'client')
try {
    # pnpm 按子包目录解释相对路径，因此打包目标必须为绝对路径。
    Invoke-SmokeStep 'pack-i18n' { & $pnpmCommand --filter '@netpress/i18n' pack --pack-destination $packageCopies }
    Invoke-SmokeStep 'pack-sdk' { & $pnpmCommand --filter '@netpress/editor-sdk' pack --pack-destination $packageCopies }
    $sdkTar = @(Get-ChildItem -LiteralPath $packageCopies -Filter 'netpress-editor-sdk-*.tgz')
    $i18nTar = @(Get-ChildItem -LiteralPath $packageCopies -Filter 'netpress-i18n-*.tgz')
    if ($sdkTar.Count -ne 1 -or $i18nTar.Count -ne 1) { throw 'SDK 与 i18n 必须各有一个 tarball。' }
    $sdkRef = 'file:../packages/' + $sdkTar[0].Name
    $i18nRef = 'file:../packages/' + $i18nTar[0].Name
    Get-ChildItem -LiteralPath $packageCopies -File | Get-FileHash -Algorithm SHA256 |
        Select-Object Path, Hash | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runPath 'packages.sha256.json') -Encoding utf8

    # 工具版本来自仓库锁文件，不以浮动版本掩盖发布包问题。
    $lock = [IO.File]::ReadAllText((Join-Path $repo 'client/pnpm-lock.yaml'))
    $versions = @{}
    foreach ($name in @('typescript', 'vite', 'preact')) {
        $match = [regex]::Match($lock, "(?m)^      ${name}:\r?\n        specifier: [^\r\n]+\r?\n        version: ([0-9]+\.[0-9]+\.[0-9]+)")
        if (-not $match.Success) { throw "锁文件中未找到 $name 精确版本。" }
        $versions[$name] = $match.Groups[1].Value
    }
    @{
        name = 'netpress-editor-sdk-release-smoke'; version = '0.0.0'; private = $true; type = 'module'
        dependencies = @{
            '@netpress/editor-sdk' = $sdkRef
            '@netpress/i18n' = $i18nRef
            preact = $versions.preact
        }
        devDependencies = @{ typescript = $versions.typescript; vite = $versions.vite }
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $consumerPath 'package.json') -Encoding utf8
    # 当前消费者自成项目；传递 i18n 也使用同一 tarball，不能请求远端 NetPress 包。
    "packages:`n  - .`noverrides:`n  '@netpress/i18n': '$i18nRef'" |
        Set-Content -LiteralPath (Join-Path $consumerPath 'pnpm-workspace.yaml') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $repo 'templates/netpress-plugin/editor/tsconfig.json') -Destination $consumerPath
    Copy-Item -LiteralPath (Join-Path $repo 'templates/netpress-plugin/editor/src/callout.tsx') -Destination (Join-Path $consumerPath 'src')
    @'
import { defineConfig } from 'vite';
import { netpressExternals } from '@netpress/editor-sdk/vite';

export default defineConfig({
  esbuild: { jsx: 'automatic', jsxImportSource: 'preact' },
  build: {
    lib: { entry: 'src/callout.tsx', formats: ['es'], fileName: () => 'callout.js' },
    outDir: 'dist', emptyOutDir: false, minify: false, sourcemap: false,
    rollupOptions: { external: netpressExternals() },
  },
  plugins: [{
    name: 'verify-shared-module-boundary',
    generateBundle(_options, bundle) {
      const chunks = Object.values(bundle).filter(chunk => chunk.type === 'chunk');
      const modules = chunks.flatMap(chunk => Object.keys(chunk.modules));
      // 只允许当前消费者源码进入产物，共享 SDK、i18n、preact 均不能被打包。
      const sourceRoot = `${process.cwd().replaceAll('\\', '/')}/src/`;
      if (modules.some(id => !id.replaceAll('\\', '/').startsWith(sourceRoot))) {
        this.error(`产物包含消费者以外的实现：${JSON.stringify(modules)}`);
      }
      const imports = [...new Set(chunks.flatMap(chunk => chunk.imports))];
      for (const id of ['@netpress/editor-sdk', 'preact/jsx-runtime']) {
        if (!imports.includes(id)) this.error(`产物未保留共享说明符：${id}`);
      }
      this.emitFile({ type: 'asset', fileName: 'module-boundary.json', source: JSON.stringify({ modules, imports }, null, 2) });
    },
  }],
});
'@ | Set-Content -LiteralPath (Join-Path $consumerPath 'vite.config.mjs') -Encoding utf8
    @'
import assert from 'node:assert/strict';
import { readFile, realpath } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const root = await realpath(process.cwd());
for (const name of ['@netpress/editor-sdk', '@netpress/i18n', '@netpress/editor-sdk/vite']) {
  const resolved = await realpath(fileURLToPath(import.meta.resolve(name)));
  assert(resolved.startsWith(root + path.sep + 'node_modules' + path.sep), `${name} 必须来自独立安装：${resolved}`);
  console.log(`${name}: ${resolved}`);
}
const sdk = await import('@netpress/editor-sdk');
const vite = await import('@netpress/editor-sdk/vite');
assert.equal(typeof sdk.defineBlockEditor, 'function');
assert.equal(typeof sdk.InspectorPanel, 'function');
assert.equal(typeof sdk.createLocalizer, 'function');
const definition = { edit: () => null };
assert.equal(sdk.defineBlockEditor(definition), definition);
assert(sdk.isBlockEditor(definition));
const external = vite.netpressExternals();
for (const id of ['@netpress/editor-sdk', '@netpress/editor-sdk/vite', 'preact', 'preact/hooks', 'preact/jsx-runtime']) assert(external(id), id);
for (const id of ['preact-extra', '@netpress/editor-sdk-extra', './local']) assert(!external(id), id);
for (const name of ['editor-sdk', 'i18n']) {
  const manifest = JSON.parse(await readFile(`node_modules/@netpress/${name}/package.json`, 'utf8'));
  assert.equal(manifest.name, `@netpress/${name}`);
  assert(!JSON.stringify(manifest.dependencies ?? {}).includes('workspace:'));
}
console.log('PASS：Node ESM 根入口、/vite、正常依赖解析与包身份。');
'@ | Set-Content -LiteralPath (Join-Path $consumerPath 'verify-imports.mjs') -Encoding utf8

    $installArguments = @('install', '--ignore-scripts', '--prefer-offline', '--registry=https://registry.npmjs.org')
    if ($Offline) { $installArguments += '--offline' }
    Push-Location $consumerPath
    try {
        Invoke-SmokeStep 'install' { & $pnpmCommand @installArguments }
        Invoke-SmokeStep 'node-esm' { & node verify-imports.mjs }
        Invoke-SmokeStep 'types' { & node node_modules/typescript/bin/tsc --noEmit }
        Invoke-SmokeStep 'vite-build' { & node node_modules/vite/bin/vite.js build }
    } finally { Pop-Location }
    "PASS：独立 tarball 安装、Node ESM、模板类型、真实 Vite 构建、共享模块无副本。`nEvidence: $runPath" |
        Set-Content -LiteralPath (Join-Path $runPath 'result.log') -Encoding utf8
    Write-Host "全部通过；证据：$runPath"
} catch {
    "FAIL：$($_.Exception.Message)" | Set-Content -LiteralPath (Join-Path $runPath 'result.log') -Encoding utf8
    throw
} finally { Pop-Location }
