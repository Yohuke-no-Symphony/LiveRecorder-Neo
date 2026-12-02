#requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Runtime')]
param(
    [Parameter(ParameterSetName = 'Runtime')][Alias('Runtime', '-runtime', '-runtimeidentifier')][ValidateSet('win-x64', 'osx-arm64')]
    [string]$RuntimeIdentifier,
    [Parameter(ParameterSetName = 'All', Mandatory)][Alias('-all')][switch]$All,
    [Alias('-version')][string]$Version,
    [string]$MacCodeSignIdentity = '-',
    [string]$NsisPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/Release.Common.ps1')
. (Join-Path $PSScriptRoot 'scripts/standalone/Dependencies.ps1')
. (Join-Path $PSScriptRoot 'scripts/standalone/Packaging.ps1')

$runtimes = @(Get-StandaloneTargets -RuntimeIdentifier $RuntimeIdentifier -All:$All -MacHost $IsMacOS)
if ($runtimes -contains 'osx-arm64' -and -not $IsMacOS) {
    throw 'Use a macOS build host for Finder .app signing and DMG creation.'
}
if ($runtimes -contains 'win-x64') { $nsisCompiler = Resolve-StandaloneNsisCompiler $NsisPath }
$source = Join-Path $PSScriptRoot 'Sources'
$guiProject = Join-Path $source 'Standalone/Yohuke.LiveRecorder.Standalone/Yohuke.LiveRecorder.Standalone.csproj'
$hostProject = Join-Path $source 'Standalone/Yohuke.LiveRecorder.Standalone.ServerHost/Yohuke.LiveRecorder.Standalone.ServerHost.csproj'
$Version = Get-ReleaseVersion -ProjectPath $guiProject -Runtime $runtimes[0] -Version $Version
if ($Version -notmatch '^(\d+\.\d+(?:\.\d+){0,2})(?:[-+][0-9A-Za-z.+-]+)?$') {
    throw "Invalid installer version: $Version."
}
$numericVersion = [version]$Matches[1]
$components = @($numericVersion.Major, $numericVersion.Minor, [Math]::Max(0, $numericVersion.Build),
    [Math]::Max(0, $numericVersion.Revision))
if (($components | Measure-Object -Maximum).Maximum -gt 65534) { throw "Installer version component exceeds 65534: $Version." }
$windowsVersion = $components -join '.'
$bundleVersion = $components[0..2] -join '.'
$tools = Join-Path $PSScriptRoot 'scripts/standalone'
$manifest = Get-Content (Join-Path $tools 'dependencies.json') -Raw | ConvertFrom-Json -AsHashtable
$cache = Join-Path $PSScriptRoot '.dependency'
$frameworkVersion = '10.0.13'
$output = Join-Path $PSScriptRoot 'Artifacts/standalone' $Version
[IO.Directory]::CreateDirectory($output) | Out-Null
$web = Join-Path $source 'WebUI'
Invoke-StandaloneTool 'pnpm' @('--dir', $web, 'install', '--frozen-lockfile')
Invoke-StandaloneTool 'pnpm' @('--dir', $web, 'build')

$workersByBinary = @{}
foreach ($project in Get-ChildItem (Join-Path $source 'Worker') -Filter '*.csproj' -File -Recurse) {
    $assembly = ([xml](Get-Content -LiteralPath $project.FullName -Raw)).Project.PropertyGroup.AssemblyName
    if ($assembly) { $workersByBinary[[string]$assembly] = $project.FullName }
}

foreach ($target in $runtimes) {
    $staging = Join-Path $output ('.' + $target + '-' + [guid]::NewGuid().ToString('N'))
    $imageRoot = Join-Path $staging 'image'
    $payload = if ($target -eq 'osx-arm64') { Join-Path $imageRoot 'Yohuke Live Recorder.app/Contents/MacOS' }
               else { Join-Path $staging 'payload' }
    [IO.Directory]::CreateDirectory($payload) | Out-Null
    try {
        $webViewInstaller = $null
        foreach ($package in $manifest[$target]) {
            $archive = Get-StandaloneDownload $package $cache $target
            if ($package.installer) { $webViewInstaller = $archive }
            else { Copy-StandaloneDependency $package $archive $payload $staging }
        }
        $publishArguments = @('--configuration', 'Release', '--runtime', $target, '--self-contained', 'true',
            '-p:DebugType=embedded', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:BuildWebUI=false',
            "-p:RuntimeFrameworkVersion=$frameworkVersion", "-p:Version=$Version")
        $server = Join-Path $payload 'server'
        Invoke-StandaloneTool 'dotnet' (@('publish', $guiProject) + $publishArguments + @('-p:PublishSingleFile=false', '--output', $payload))
        Invoke-StandaloneTool 'dotnet' (@('publish', $hostProject) + $publishArguments + @('-p:PublishSingleFile=true', '--output', $server))
        foreach ($relative in Get-StandalonePrograms $target | Where-Object { $_.StartsWith('workers/') }) {
            $binaryName = [IO.Path]::GetFileNameWithoutExtension($relative)
            $project = $workersByBinary[$binaryName]
            if (-not $project) { throw "No worker project produces $binaryName." }
            $destination = Join-Path $payload ([IO.Path]::GetDirectoryName($relative))
            Invoke-StandaloneTool 'dotnet' (@('publish', $project) + $publishArguments + @('-p:PublishSingleFile=true', '--output', $destination))
        }

        & (Join-Path $tools 'Publish-AgentPython.ps1') -Runtime $target -Destination (Join-Path $payload 'workers/agent/python')
        $webPayload = Join-Path $server 'webui'
        [IO.Directory]::CreateDirectory($webPayload) | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $web 'dist') -Force | Copy-Item -Destination $webPayload -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $source 'Yohuke.LiveRecorder.Server/appsettings.json') -Destination $server -Force
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $payload
        Copy-Item -LiteralPath (Join-Path $tools 'THIRD-PARTY.md') -Destination $payload
        Copy-Item -LiteralPath (Join-Path $source 'ThirdParty/BililiveRecorder.Flv/NOTICE') -Destination (Join-Path $payload 'licenses/BililiveRecorder.Flv-NOTICE.txt')
        Copy-Item -LiteralPath (Join-Path $source 'ThirdParty/BililiveRecorder.Flv/LICENSE') -Destination (Join-Path $payload 'licenses/BililiveRecorder.Flv-LICENSE.txt')
        Get-ChildItem -LiteralPath (Join-Path $tools 'licenses') -File | Copy-Item -Destination (Join-Path $payload 'licenses')
        Copy-Item -LiteralPath (Join-Path $web 'node_modules/@mdi/font/LICENSE') -Destination (Join-Path $payload 'licenses/Pictogrammers-LICENSE.txt')
        Copy-StandaloneRuntimeNotices (Join-Path (Split-Path $guiProject) 'obj/project.assets.json') $target $frameworkVersion $payload
        foreach ($symbols in Get-ChildItem -LiteralPath $payload -File -Recurse -Filter '*.pdb') {
            [IO.File]::Delete($symbols.FullName)
        }
        if ($target -eq 'osx-arm64') {
            [IO.Directory]::CreateDirectory((Join-Path $payload 'licenses/ffmpeg')) | Out-Null
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination (Join-Path $payload 'licenses/ffmpeg/LICENSE')
        }

        Test-StandalonePayload $payload $target
        if ($target -eq 'win-x64') {
            $name = "standalone-$Version-win-x64-setup.exe"
            New-StandaloneWindowsInstaller $payload $staging $Version $windowsVersion $webViewInstaller (Join-Path $staging $name) $nsisCompiler
        }
        else {
            $name = "standalone-$Version-osx-arm64.dmg"
            New-StandaloneMacImage $imageRoot $payload $staging $bundleVersion (Join-Path $web 'public/branding/yohuke-logo.png') $MacCodeSignIdentity (Join-Path $staging $name)
        }
        [IO.File]::Move((Join-Path $staging $name), (Join-Path $output $name), $true)
        Write-Host "Created $(Join-Path $output $name)"
    }
    finally {
        if ([IO.Directory]::Exists($staging)) { [IO.Directory]::Delete($staging, $true) }
    }
}
