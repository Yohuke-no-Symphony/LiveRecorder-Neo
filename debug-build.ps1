#requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/standalone/Dependencies.ps1')
. (Join-Path $PSScriptRoot 'scripts/standalone/Packaging.ps1')

$desktop = Join-Path $PSScriptRoot 'Sources/Standalone/Yohuke.LiveRecorder.Standalone/Yohuke.LiveRecorder.Standalone.csproj'
$runtime = (& dotnet msbuild $desktop -nologo -getProperty:NETCoreSdkRuntimeIdentifier | Select-Object -Last 1).Trim()
if ($LASTEXITCODE -ne 0 -or $runtime -notin @('win-x64', 'osx-arm64')) {
    throw "桌面调试需要 Windows x64 或 macOS arm64 的 .NET 10 SDK。当前 SDK 平台为 $runtime。"
}

$assets = Join-Path $PSScriptRoot 'Artifacts/standalone-debug' $runtime
$cache = Join-Path $PSScriptRoot '.dependency'
$manifestFile = Join-Path $PSScriptRoot 'scripts/standalone/dependencies.json'
$manifest = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json -AsHashtable
$manifestHash = (Get-FileHash -LiteralPath $manifestFile -Algorithm SHA256).Hash
$stamp = Join-Path $assets 'prepared.sha256'
$dependencies = @($manifest[$runtime] | Where-Object { -not $_.installer })

function Test-DebugWebView2 {
    $client = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    foreach ($pair in @(
        @{ Hive = 'LocalMachine'; View = 'Registry32' },
        @{ Hive = 'CurrentUser'; View = 'Registry64' }
    )) {
        $registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey($pair.Hive, $pair.View)
        $key = $null
        try {
            $key = $registry.OpenSubKey($client)
            if ($key) {
                $installed = $key.GetValue('pv')
                if ($installed -and $installed -ne '0.0.0.0') { return $true }
            }
        }
        finally {
            if ($key) { $key.Dispose() }
            $registry.Dispose()
        }
    }
    return $false
}

if ($IsWindows -and -not (Test-DebugWebView2)) {
    $package = $manifest[$runtime] | Where-Object { $_.installer }
    $installer = Get-StandaloneDownload $package $cache $runtime
    $setup = Start-Process -FilePath $installer -ArgumentList '/silent', '/install' -Wait -PassThru
    if (-not (Test-DebugWebView2)) { throw "WebView2 运行时安装失败，退出码为 $($setup.ExitCode)。" }
}
$missing = @($dependencies | ForEach-Object { $_.files.Values } | Where-Object { -not [IO.File]::Exists((Join-Path $assets $_)) })
if ($missing.Count -or -not [IO.File]::Exists($stamp) -or [IO.File]::ReadAllText($stamp) -ne $manifestHash) {
    [IO.Directory]::CreateDirectory($assets) | Out-Null
    [IO.File]::Delete($stamp)
    foreach ($package in $dependencies) {
        $archive = Get-StandaloneDownload $package $cache $runtime
        Copy-StandaloneDependency $package $archive $assets $assets
    }
    if ($IsMacOS) {
        $native = Get-StandalonePrograms $runtime | Where-Object { $_ -match '^(mongodb|media)/' }
        Invoke-StandaloneTool 'chmod' (@('755') + @($native | ForEach-Object { Join-Path $assets $_ }))
    }
    [IO.File]::WriteAllText($stamp, $manifestHash)
}

& (Join-Path $PSScriptRoot 'scripts/standalone/Publish-AgentPython.ps1') -Runtime $runtime -Destination (Join-Path $assets 'workers/agent/python')

$web = Join-Path $PSScriptRoot 'Sources/WebUI'
Invoke-StandaloneTool 'pnpm' @('--dir', $web, 'install', '--frozen-lockfile')
Invoke-StandaloneTool 'pnpm' @('--dir', $web, 'build')
Invoke-StandaloneTool 'dotnet' @('build', $desktop, '--configuration', 'Debug', '--nologo', '-m:1', '-nodeReuse:false', '-p:BuildWebUI=false')
Write-Host '调试文件已就绪。在 Rider 中打开 Sources/Yohuke.LiveRecorder.sln，选择 Yohuke.LiveRecorder.Standalone 并启动调试。'
