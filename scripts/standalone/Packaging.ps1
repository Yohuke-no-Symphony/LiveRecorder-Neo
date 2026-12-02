function Invoke-StandaloneTool {
    param([string]$Program, [string[]]$Arguments)

    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}

function Get-StandaloneTargets {
    param([string]$RuntimeIdentifier, [switch]$All, [bool]$MacHost)

    if ($RuntimeIdentifier) { return $RuntimeIdentifier }
    if ($All -or $MacHost) { return @('win-x64', 'osx-arm64') }
    return 'win-x64'
}

function Resolve-StandaloneNsisCompiler {
    param([string]$NsisPath)

    if ($NsisPath) {
        if (-not (Test-Path -LiteralPath $NsisPath -PathType Leaf)) { throw "Cannot find the specified NSIS compiler: $NsisPath" }
        return (Get-Item -LiteralPath $NsisPath).FullName
    }
    $command = Get-Command makensis -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { return $command.Path }
    if ($IsWindows) {
        foreach ($base in @([Environment]::GetFolderPath('ProgramFilesX86'), [Environment]::GetFolderPath('ProgramFiles'))) {
            if ($base) {
                $candidate = Join-Path $base 'NSIS/makensis.exe'
                if ([IO.File]::Exists($candidate)) { return $candidate }
            }
        }
    }
    throw 'Install NSIS or specify the compiler executable with -NsisPath.'
}

function New-StandaloneWindowsInstaller {
    param([string]$Payload, [string]$Staging, [string]$Version, [string]$FileVersion,
        [string]$WebViewInstaller, [string]$OutputFile, [string]$NsisCompiler)

    $include = Join-Path $Staging 'uninstall-files.nsh'
    $commands = [Collections.Generic.List[string]]::new()
    $entries = Get-ChildItem -LiteralPath $Payload -Recurse -Force
    foreach ($entry in $entries | Sort-Object { $_.FullName.Length } -Descending) {
        $relative = [IO.Path]::GetRelativePath($Payload, $entry.FullName).Replace('/', '\')
        if ($relative.Contains('"') -or $relative.Contains('$') -or $relative.Contains([char]10)) {
            throw "Unsupported Windows installer filename: $relative"
        }
        $action = if ($entry.PSIsContainer) { 'RMDir' } else { 'Delete' }
        $commands.Add($action + ' "$INSTDIR\' + $relative + '"')
    }
    [IO.File]::WriteAllLines($include, $commands)
    $prefix = if ($IsWindows) { '/' } else { '-' }
    $icon = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../Sources/Standalone/Yohuke.LiveRecorder.Standalone/yohuke.ico'))
    $arguments = @(
        ($prefix + 'V2'), ($prefix + 'DOUTPUT=' + $OutputFile),
        ($prefix + 'DPAYLOAD=' + $Payload), ($prefix + 'DUNINSTALL_FILES=' + $include),
        ($prefix + 'DPRODUCT_VERSION=' + $Version), ($prefix + 'DFILE_VERSION=' + $FileVersion),
        ($prefix + 'DWEBVIEW_INSTALLER=' + $WebViewInstaller), ($prefix + 'DAPP_ICON=' + $icon),
        (Join-Path $PSScriptRoot 'Installer.nsi')
    )
    Invoke-StandaloneTool $NsisCompiler $arguments
}

function New-StandaloneMacImage {
    param([string]$ImageRoot, [string]$Payload, [string]$Staging, [string]$Version,
        [string]$Logo, [string]$Identity, [string]$OutputFile)

    $contents = Split-Path $Payload -Parent
    $app = Split-Path $contents -Parent
    $iconSet = Join-Path $Staging 'AppIcon.iconset'
    $resources = Join-Path $contents 'Resources'
    [IO.Directory]::CreateDirectory($iconSet) | Out-Null
    [IO.Directory]::CreateDirectory($resources) | Out-Null
    [IO.Directory]::Move((Join-Path $Payload 'licenses'), (Join-Path $resources 'licenses'))
    foreach ($document in @('LICENSE', 'THIRD-PARTY.md')) {
        [IO.File]::Move((Join-Path $Payload $document), (Join-Path $resources $document))
    }
    foreach ($size in @(16,32,128,256,512)) {
        foreach ($scale in @(1,2)) {
            $suffix = if ($scale -eq 2) { '@2x' } else { '' }
            $pixels = $size * $scale
            $icon = Join-Path $iconSet ('icon_{0}x{0}{1}.png' -f $size, $suffix)
            Invoke-StandaloneTool 'sips' @('-z', $pixels, $pixels, $Logo, '--out', $icon) | Out-Null
        }
    }
    Invoke-StandaloneTool 'iconutil' @('-c', 'icns', $iconSet, '-o', (Join-Path $resources 'AppIcon.icns'))
    $plist = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Info.plist') -Raw).Replace('@VERSION@', $Version)
    [IO.File]::WriteAllText((Join-Path $contents 'Info.plist'), $plist)
    Invoke-StandaloneTool 'plutil' @('-lint', (Join-Path $contents 'Info.plist'))

    $programs = @(Get-StandalonePrograms 'osx-arm64' | ForEach-Object { Join-Path $Payload $_ })
    Invoke-StandaloneTool 'chmod' (@('755') + $programs)
    $signing = @('--force', '--sign', $Identity)
    $managedSigning = @()
    if ($Identity -ne '-') {
        $signing += @('--options', 'runtime', '--timestamp')
        $managedSigning = @('--entitlements', (Join-Path $PSScriptRoot 'Managed.entitlements'))
    }
    foreach ($library in Get-ChildItem -LiteralPath $Payload -File -Recurse | Where-Object { !$_.LinkTarget -and $_.Extension -in @('.dylib', '.so') }) {
        Invoke-StandaloneTool 'codesign' ($signing + $library.FullName)
    }
    $python = (Get-Item (Join-Path $Payload 'workers/agent/python/bin/python3')).ResolveLinkTarget($true)
    if (!$python) { $python = Get-Item (Join-Path $Payload 'workers/agent/python/bin/python3') }
    Invoke-StandaloneTool 'codesign' ($signing + $python.FullName)
    foreach ($program in $programs) {
        if ([IO.Path]::GetDirectoryName($program) -eq $Payload) { continue }
        $managed = $program.Contains('/server/') -or $program.Contains('/workers/')
        if ($managed) { Invoke-StandaloneTool 'codesign' ($signing + $managedSigning + $program) }
        else {
            & codesign --verify --strict $program 2>$null
            if ($LASTEXITCODE -ne 0) { Invoke-StandaloneTool 'codesign' ($signing + $program) }
        }
    }
    $workerPython = Join-Path $Payload 'workers/agent/python'
    [IO.Directory]::Move($workerPython, (Join-Path $resources 'agent-python'))
    Invoke-StandaloneTool 'ln' @('-s', '../../../Resources/agent-python', $workerPython)
    Invoke-StandaloneTool 'codesign' ($signing + @('--deep') + $managedSigning + $app)
    Invoke-StandaloneTool 'codesign' @('--verify', '--deep', '--strict', $app)
    Invoke-StandaloneTool 'ln' @('-s', '/Applications', (Join-Path $ImageRoot 'Applications'))
    Invoke-StandaloneTool 'hdiutil' @('create', '-volname', 'Yohuke Live Recorder', '-srcfolder', $ImageRoot,
        '-format', 'UDZO', '-fs', 'HFS+', '-ov', $OutputFile)
    Invoke-StandaloneTool 'hdiutil' @('verify', $OutputFile)
}
