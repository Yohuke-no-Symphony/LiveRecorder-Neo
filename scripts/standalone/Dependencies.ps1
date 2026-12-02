function Get-StandaloneDownload {
    param($Package, [string]$CacheRoot, [string]$Runtime)

    $directory = Join-Path $CacheRoot $Package.cache $Runtime
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $name = [IO.Path]::GetFileName(([uri]$Package.url).AbsolutePath)
    $path = Join-Path $directory $name
    if ((Test-Path -LiteralPath $path -PathType Leaf) -and
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $Package.sha256) {
        return $path
    }

    $partial = Join-Path $directory ".$([guid]::NewGuid()).part"
    try {
        $legacy = Join-Path $PSScriptRoot '../../.denpendcy' $Package.cache $Runtime $name
        if ([IO.File]::Exists($legacy)) {
            [IO.File]::Copy($legacy, $partial)
            if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -eq $Package.sha256) {
                [IO.File]::Move($partial, $path, $true)
                return $path
            }
            [IO.File]::Delete($partial)
        }
        Write-Host "Downloading $name for $Runtime"
        $curl = if ($IsWindows) { 'curl.exe' } else { 'curl' }
        & $curl --http1.1 --fail --show-error --silent --location --retry 3 --connect-timeout 20 --output $partial $Package.url
        if ($LASTEXITCODE -ne 0) { throw "Download failed for $($Package.url)" }
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Package.sha256) {
            throw "SHA-256 mismatch for $name. See scripts/standalone/dependencies.json."
        }
        [IO.File]::Move($partial, $path, $true)
        return $path
    }
    finally {
        [IO.File]::Delete($partial)
    }
}

function Copy-StandaloneDependency {
    param($Package, [string]$Archive, [string]$Payload, [string]$Staging)

    $tar = $Archive.EndsWith('.tgz', [StringComparison]::OrdinalIgnoreCase)
    if ($tar) {
        $extractRoot = Join-Path $Staging ([guid]::NewGuid().ToString())
        [IO.Directory]::CreateDirectory($extractRoot) | Out-Null
        $names = @($Package.files.Keys | ForEach-Object { $Package.prefix + $_ })
        & tar -xzf $Archive -C $extractRoot @names
        if ($LASTEXITCODE -ne 0) { throw "Cannot extract $Archive." }
    }
    else {
        $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    }
    try {
        foreach ($member in $Package.files.GetEnumerator()) {
            $destination = Join-Path $Payload $member.Value
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
            $name = $Package.prefix + $member.Key
            if ($tar) {
                [IO.File]::Copy((Join-Path $extractRoot $name), $destination, $true)
            }
            else {
                $entry = $zip.GetEntry($name)
                if ($null -eq $entry) { throw "Missing $name in $Archive." }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
            }
        }
    }
    finally {
        if ($tar) { [IO.Directory]::Delete($extractRoot, $true) }
        else { $zip.Dispose() }
    }
}

function Assert-AgentPythonInterpreter {
    param([string]$Path, [string]$Runtime)

    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $magic = $reader.ReadUInt32()
        if ($Runtime -eq 'win-x64' -and ($magic -band 0xffff) -eq 0x5a4d) {
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadUInt32()
            if ($reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664) { return }
        }
        if ($Runtime.StartsWith('osx-') -and $magic -eq 0xfeedfacfu) {
            $cpu = if ($Runtime -eq 'osx-arm64') { 0x0100000c } else { 0x01000007 }
            if ($reader.ReadUInt32() -eq $cpu) { return }
        }
        if ($Runtime.StartsWith('linux-') -and $magic -eq 0x464c457f -and
            $reader.ReadByte() -eq 2 -and $reader.ReadByte() -eq 1) {
            $reader.BaseStream.Position = 18
            $machine = if ($Runtime -eq 'linux-arm64') { 183 } else { 62 }
            if ($reader.ReadUInt16() -eq $machine) { return }
        }
        throw "Python executable does not match $Runtime."
    }
    finally { $reader.Dispose() }
}

function Get-StandalonePrograms {
    param([string]$Runtime)

    $names = @(
        'Yohuke.LiveRecorder.Standalone',
        'server/Yohuke.LiveRecorder.Standalone.ServerHost',
        'workers/recording/ylr-rec-worker', 'workers/transcoding/ylr-tc-worker', 'workers/clip/ylr-clip-worker',
        'workers/analytics/ylr-analytics-worker', 'workers/agent/ylr-agent-worker',
        'mongodb/mongod', 'mongodb/mongodump', 'mongodb/mongorestore',
        'media/ffmpeg', 'media/ffprobe'
    )
    if ($Runtime -eq 'win-x64') { return $names | ForEach-Object { "$_.exe" } }
    return $names
}

function Copy-StandaloneRuntimeNotices {
    param([string]$AssetsFile, [string]$Runtime, [string]$FrameworkVersion, [string]$Payload)

    $assets = Get-Content -LiteralPath $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
    $platform = if ($Runtime -eq 'win-x64') { 'Win32' } else { 'macOS' }
    $paths = @("microsoft.netcore.app.runtime.$Runtime/$FrameworkVersion", "microsoft.aspnetcore.app.runtime.$Runtime/$FrameworkVersion")
    foreach ($id in @("SkiaSharp.NativeAssets.$platform", "HarfBuzzSharp.NativeAssets.$platform")) {
        $library = @($assets.libraries.Keys | Where-Object { $_ -like "$id/*" })
        if ($library.Count -ne 1) { throw "Cannot locate the resolved $id package." }
        $paths += $assets.libraries[$library[0]].path
    }
    foreach ($path in $paths) {
        $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $path } |
            Where-Object { [IO.Directory]::Exists($_) } | Select-Object -First 1
        if (-not $folder) { throw "Missing restored runtime package $path." }
        $destination = Join-Path $Payload 'licenses' ($path.Split('/')[0])
        [IO.Directory]::CreateDirectory($destination) | Out-Null
        $notices = @(Get-ChildItem -LiteralPath $folder -File |
            Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)\.txt$' })
        if ($notices.Count -ne 2) { throw "Missing runtime notices for $path." }
        $notices | Copy-Item -Destination $destination
    }
}

function Get-StandaloneResourceChild {
    param([byte[]]$Section, [int]$Directory, [Nullable[int]]$Id)

    $namedCount = [BitConverter]::ToUInt16($Section, $Directory + 12)
    $idCount = [BitConverter]::ToUInt16($Section, $Directory + 14)
    $first = $Directory + 16 + 8 * $namedCount
    for ($index = 0; $index -lt $idCount; $index++) {
        $entry = $first + 8 * $index
        if ($null -eq $Id -or [BitConverter]::ToUInt32($Section, $entry) -eq $Id) {
            return [int]([BitConverter]::ToUInt32($Section, $entry + 4) -band 0x7fffffffu)
        }
    }
    throw 'The Windows apphost is missing its embedded RT_MANIFEST resource.'
}

function Get-StandaloneWindowsManifest {
    param([string]$Executable)

    $pe = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Executable))
    try {
        $table = $pe.PEHeaders.PEHeader.ResourceTableDirectory
        if ($table.Size -eq 0) { throw 'The Windows apphost has no Win32 resources.' }
        [byte[]]$section = $pe.GetSectionData($table.RelativeVirtualAddress).GetContent(0, $table.Size)
        $type = Get-StandaloneResourceChild $section 0 24
        $name = Get-StandaloneResourceChild $section $type 1
        $data = Get-StandaloneResourceChild $section $name $null
        $address = [BitConverter]::ToInt32($section, $data)
        $length = [BitConverter]::ToInt32($section, $data + 4)
        [byte[]]$bytes = $pe.GetSectionData($address).GetContent(0, $length)
        $stream = [IO.MemoryStream]::new($bytes, $false)
        try {
            $document = [Xml.XmlDocument]::new()
            $document.XmlResolver = $null
            $document.Load($stream)
            return $document
        }
        finally { $stream.Dispose() }
    }
    finally { $pe.Dispose() }
}

function Assert-StandaloneWindowsManifest {
    param([string]$Executable)

    $document = Get-StandaloneWindowsManifest $Executable
    $namespaces = [Xml.XmlNamespaceManager]::new($document.NameTable)
    $namespaces.AddNamespace('compat', 'urn:schemas-microsoft-com:compatibility.v1')
    $supported = $document.SelectNodes('//compat:compatibility/compat:application/compat:supportedOS', $namespaces)
    $ids = @($supported | ForEach-Object { $_.GetAttribute('Id') })
    if ($ids -notcontains '{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}') {
        throw 'The native Windows apphost manifest must declare support for Windows 10/11 so WebView2 can create its child window.'
    }
}

function Test-StandalonePayload {
    param([string]$Payload, [string]$Runtime)

    foreach ($relative in Get-StandalonePrograms $Runtime) {
        $file = Join-Path $Payload $relative
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($file))
        try {
            if ($Runtime -eq 'win-x64') {
                if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Missing PE signature in $relative." }
                $reader.BaseStream.Position = 0x3c
                $reader.BaseStream.Position = $reader.ReadUInt32()
                if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
                    throw "$relative is not a native Windows x64 executable."
                }
            }
            elseif ($reader.ReadUInt32() -ne 0xfeedfacfu -or $reader.ReadUInt32() -ne 0x0100000c) {
                throw "$relative is not a native macOS arm64 executable."
            }
        }
        finally { $reader.Dispose() }
    }
    if ($Runtime -eq 'win-x64') {
        Assert-StandaloneWindowsManifest (Join-Path $Payload 'Yohuke.LiveRecorder.Standalone.exe')
    }
    $pythonEntry = if ($Runtime -eq 'win-x64') { 'python.exe' } else { 'bin/python3' }
    Assert-AgentPythonInterpreter (Join-Path $Payload 'workers/agent/python' $pythonEntry) $Runtime
    foreach ($relative in @('server/webui/index.html', 'server/appsettings.json')) {
        if (-not [IO.File]::Exists((Join-Path $Payload $relative))) { throw "Missing $relative." }
    }
    $legal = $Payload
    if ($Runtime -eq 'osx-arm64') {
        $resources = Join-Path (Split-Path $Payload) 'Resources'
        if ([IO.Directory]::Exists((Join-Path $resources 'licenses'))) { $legal = $resources }
    }
    foreach ($relative in @('THIRD-PARTY.md', 'licenses/mongodb/LICENSE-Community.txt',
            'licenses/database-tools/LICENSE.md', 'licenses/ffmpeg/LICENSE', 'licenses/Inter-OFL.txt',
            'licenses/Material.Icons-LICENSE.txt', 'licenses/Pictogrammers-LICENSE.txt', 'licenses/Apache-2.0.txt')) {
        if (-not [IO.File]::Exists((Join-Path $legal $relative))) { throw "Missing $relative." }
    }
}
