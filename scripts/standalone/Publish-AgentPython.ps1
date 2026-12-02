#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('linux-x64','linux-arm64','win-x64','osx-x64','osx-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Destination,
    [string]$CacheRoot = (Join-Path $PSScriptRoot '../../.dependency')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Dependencies.ps1')
$manifest = Join-Path $PSScriptRoot 'agent-python.json'
$lock = (Get-Content -Raw -LiteralPath $manifest | ConvertFrom-Json -AsHashtable)[$Runtime]
$destinationPath = [IO.Path]::GetFullPath($Destination)
$program = if ($Runtime -eq 'win-x64') { 'python.exe' } else { 'bin/python3' }
$siteDirectory = if ($Runtime -eq 'win-x64') { 'Lib/site-packages' } else { 'lib/python3.12/site-packages' }
$stamp = (Get-FileHash $manifest -Algorithm SHA256).Hash + '-' + $Runtime
$marker = Join-Path $destinationPath '.ylr-python'

function Test-AgentPythonLibraries([string]$Root) {
    $site = Join-Path $Root $siteDirectory
    foreach ($wheel in $lock.wheels) {
        $name, $version, $tags = [IO.Path]::GetFileName(([uri]$wheel.url).AbsolutePath).Split('-', 3)
        if (![IO.File]::Exists((Join-Path $site "$name-$version.dist-info/RECORD"))) { return $false }
    }
    foreach ($name in @('pandas', 'numpy', 'matplotlib')) {
        if (![IO.File]::Exists((Join-Path $site "$name/__init__.py"))) { return $false }
    }
    return $true
}

if ((Test-Path -LiteralPath $marker) -and (Get-Content -Raw $marker).Trim() -eq $stamp -and
    (Test-Path -LiteralPath (Join-Path $destinationPath $program)) -and (Test-AgentPythonLibraries $destinationPath)) {
    Assert-AgentPythonInterpreter (Join-Path $destinationPath $program) $Runtime
    return
}
$parent = [IO.Path]::GetDirectoryName($destinationPath)
[IO.Directory]::CreateDirectory($parent) | Out-Null
$stage = Join-Path $parent ('.python-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    $archive = Get-StandaloneDownload $lock.interpreter $CacheRoot $Runtime
    & tar -xzf $archive -C $stage --strip-components=1
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $stage $program))) {
        throw "Incomplete CPython archive for $Runtime."
    }
    $site = Join-Path $stage $siteDirectory
    [IO.Directory]::CreateDirectory($site) | Out-Null
    foreach ($wheel in $lock.wheels) {
        $package = Get-StandaloneDownload $wheel $CacheRoot $Runtime
        [IO.Compression.ZipFile]::ExtractToDirectory($package, $site, $true)
    }
    foreach ($wheelData in (Get-ChildItem -LiteralPath $site -Directory -Filter '*.data')) {
        foreach ($library in @('purelib','platlib')) {
            $source = Join-Path $wheelData.FullName $library
            if (Test-Path $source) { Copy-Item (Join-Path $source '*') $site -Recurse -Force }
        }
    }
    if (!(Test-AgentPythonLibraries $stage)) { throw "Incomplete Python libraries for $Runtime." }
    Assert-AgentPythonInterpreter (Join-Path $stage $program) $Runtime
    $native = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier -eq $Runtime
    if ($native) {
        $renderProbe = @'
import io, os, tempfile
with tempfile.TemporaryDirectory() as cache:
    os.environ["MPLCONFIGDIR"] = cache
    import pandas, matplotlib
    matplotlib.use("Agg")
    from matplotlib import pyplot
    pyplot.plot(pandas.Series([1, 2]))
    image = io.BytesIO()
    pyplot.savefig(image, format="png")
    assert image.getvalue().startswith(b"\x89PNG")
'@
        & (Join-Path $stage $program) -I -B -c $renderProbe
        if ($LASTEXITCODE -ne 0) { throw "Bundled Python could not render a PNG." }
    }
    [IO.File]::WriteAllText((Join-Path $stage '.ylr-python'), $stamp)
    if ([IO.Directory]::Exists($destinationPath)) {
        if (!(Test-Path $marker) -and [IO.Directory]::EnumerateFileSystemEntries($destinationPath).GetEnumerator().MoveNext()) {
            throw "Refusing to replace an unmanaged directory: $destinationPath"
        }
        $previous = Join-Path $parent ('.python-old-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::Move($destinationPath, $previous)
        try { [IO.Directory]::Move($stage, $destinationPath) }
        catch { [IO.Directory]::Move($previous, $destinationPath); throw }
        [IO.Directory]::Delete($previous, $true)
    } else { [IO.Directory]::Move($stage, $destinationPath) }
} finally {
    if ([IO.Directory]::Exists($stage)) { [IO.Directory]::Delete($stage, $true) }
}
