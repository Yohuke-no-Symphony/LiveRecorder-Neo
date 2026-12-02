#requires -Version 7.2
[CmdletBinding()]
param(
    [Alias('RuntimeIdentifier')][string[]]$Runtime = @([Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier),
    [ValidateSet('All', 'MongoDB', 'Python')][string]$Component = 'All'
)

$ErrorActionPreference = 'Stop'
$toolsPath = Join-Path $PSScriptRoot 'scripts/standalone'
. (Join-Path $toolsPath 'Dependencies.ps1')
$desktop = Get-Content -Raw -LiteralPath (Join-Path $toolsPath 'dependencies.json') | ConvertFrom-Json -AsHashtable
$python = Get-Content -Raw -LiteralPath (Join-Path $toolsPath 'agent-python.json') | ConvertFrom-Json -AsHashtable
$cacheRoot = Join-Path $PSScriptRoot '.dependency'
foreach ($target in $Runtime) {
    if (!$desktop.Contains($target) -and !$python.Contains($target)) {
        throw "不支持的目标平台 $target。"
    }
    if ($Component -eq 'MongoDB' -and !$desktop.Contains($target)) {
        throw "Standalone 未提供 $target 的 MongoDB 清单。"
    }
    $packages = @()
    if ($Component -ne 'Python' -and $desktop.Contains($target)) {
        $packages += @($desktop[$target] | Where-Object { $Component -eq 'All' -or $_.cache -match '^(mongodb|msvc)/' })
    }
    if ($Component -ne 'MongoDB') {
        if (!$python.Contains($target)) { throw "缺少 $target 的 Python 清单。" }
        $packages += $python[$target].interpreter
        $packages += $python[$target].wheels
    }
    foreach ($package in $packages) {
        Get-StandaloneDownload $package $cacheRoot $target | Out-Null
    }
    if ($Component -ne 'MongoDB') {
        $environmentPath = Join-Path $cacheRoot 'agent-python/runtime' $target
        & (Join-Path $toolsPath 'Publish-AgentPython.ps1') -Runtime $target -Destination $environmentPath -CacheRoot $cacheRoot
    }
    Write-Host "$target 的 $($packages.Count) 项依赖已校验并缓存到 $cacheRoot。"
}
