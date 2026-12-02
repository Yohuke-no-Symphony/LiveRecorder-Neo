BeforeAll {
    $root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
    . (Join-Path $root 'scripts/standalone/Dependencies.ps1')
    . (Join-Path $root 'scripts/standalone/Packaging.ps1')
}

Describe 'Standalone release parameters' {
    It 'publishes both targets by default on macOS and Win64 by default on Windows' {
        (@(Get-StandaloneTargets -MacHost $true) -join ',') | Should -Be 'win-x64,osx-arm64'
        @(Get-StandaloneTargets -MacHost $false) | Should -Be 'win-x64'
        @(Get-StandaloneTargets -MacHost $true -RuntimeIdentifier osx-arm64) | Should -Be 'osx-arm64'
        (@(Get-StandaloneTargets -All -MacHost $true) -join ',') | Should -Be 'win-x64,osx-arm64'
    }

    It 'preserves Runtime and All alongside RuntimeIdentifier and NsisPath' {
        $parameters = (Get-Command (Join-Path $root 'release-standalone.ps1')).Parameters
        $parameters['RuntimeIdentifier'].Aliases | Should -Contain 'Runtime'
        $parameters['RuntimeIdentifier'].Aliases | Should -Contain '-runtime'
        $parameters.Keys | Should -Contain 'All'
        $parameters.Keys | Should -Contain 'NsisPath'
    }

    It 'passes an explicit NSIS compiler path containing spaces as one executable' {
        $staging = Join-Path $TestDrive 'build files'
        $payload = Join-Path $staging 'app'
        [IO.Directory]::CreateDirectory($payload) | Out-Null
        $compiler = Join-Path $staging 'NSIS compiler'
        [IO.File]::WriteAllText($compiler, 'fixture')
        $resolved = Resolve-StandaloneNsisCompiler -NsisPath $compiler
        $resolved | Should -Be $compiler
        Mock Invoke-StandaloneTool {}
        New-StandaloneWindowsInstaller -Payload $payload -Staging $staging -Version 1.2.3 -FileVersion 1.2.3.0 -WebViewInstaller 'fixture.exe' -OutputFile 'test.exe' -NsisCompiler $resolved
        Should -Invoke Invoke-StandaloneTool -Times 1 -Exactly -ParameterFilter { $Program -eq $compiler }
    }
}

Describe 'Standalone release dependencies' {
    It 'locks the interpreter and the same offline wheel set for each independent Agent worker platform' {
        $python = Get-Content -Raw (Join-Path $root 'scripts/standalone/agent-python.json') | ConvertFrom-Json -AsHashtable
        $expected = @('linux-x64', 'linux-arm64', 'win-x64', 'osx-x64', 'osx-arm64')
        $python.Count | Should -Be $expected.Count
        $wheelNames = @($python['osx-arm64'].wheels | ForEach-Object cache)
        foreach ($rid in $expected) {
            $runtime = $python[$rid]
            $runtime.interpreter.sha256 | Should -Match '^[a-f0-9]{64}$'
            ([uri]$runtime.interpreter.url).Host | Should -Be 'github.com'
            ($runtime.wheels.cache -join ',') | Should -Be ($wheelNames -join ',')
            foreach ($wheel in $runtime.wheels) {
                ([uri]$wheel.url).Host | Should -Be 'files.pythonhosted.org'
                $wheel.sha256 | Should -Match '^[a-f0-9]{64}$'
            }
        }
    }

    It 'pins each platform download and installs all five workers and media/database tools' {
        $packages = Get-Content -Raw (Join-Path $root 'scripts/standalone/dependencies.json') | ConvertFrom-Json -AsHashtable
        foreach ($rid in @('win-x64', 'osx-arm64')) {
            $destinations = foreach ($package in $packages[$rid]) {
                $package.sha256 | Should -Match '^[a-f0-9]{64}$'
                ([uri]$package.url).Scheme | Should -Be 'https'
                if ($package.files) { $package.files.Values }
            }
            $programs = @(Get-StandalonePrograms $rid)
            @($programs | Where-Object { $_ -like 'workers/*' }).Count | Should -Be 5
            foreach ($relative in $programs | Where-Object { $_ -like 'media/*' -or $_ -like 'mongodb/*' }) {
                $destinations | Should -Contain $relative
            }
        }
        @($packages['win-x64'] | Where-Object installer).Count | Should -Be 1
    }

    It 'reuses a verified local download without contacting a host' {
        $directory = Join-Path $TestDrive 'cache/mongodb/1/win-x64'
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        $file = Join-Path $directory 'mongo.zip'
        [IO.File]::WriteAllText($file, 'test fixture')
        $package = @{ cache = 'mongodb/1'; url = 'https://example.invalid/mongo.zip'; sha256 = (Get-FileHash $file).Hash }
        Get-StandaloneDownload $package (Join-Path $TestDrive 'cache') 'win-x64' | Should -Be $file
    }

    It 'extracts the specified archive member when competing filenames are present' {
        $tree = Join-Path $TestDrive 'tree'
        [IO.Directory]::CreateDirectory((Join-Path $tree 'redist')) | Out-Null
        [IO.Directory]::CreateDirectory((Join-Path $tree 'debug_nonredist')) | Out-Null
        [IO.File]::WriteAllText((Join-Path $tree 'redist/codec.dll'), 'release')
        [IO.File]::WriteAllText((Join-Path $tree 'debug_nonredist/codec.dll'), 'debug')
        $archive = Join-Path $TestDrive 'distribution.zip'
        [IO.Compression.ZipFile]::CreateFromDirectory($tree, $archive)
        $payload = Join-Path $TestDrive 'payload'
        $package = @{ prefix = 'redist/'; files = @{ 'codec.dll' = 'mongodb/codec.dll' } }
        Copy-StandaloneDependency $package $archive $payload $TestDrive
        [IO.File]::ReadAllText((Join-Path $payload 'mongodb/codec.dll')) | Should -Be 'release'
        $package.files = @{ 'missing.dll' = 'mongodb/missing.dll' }
        { Copy-StandaloneDependency $package $archive $payload $TestDrive } | Should -Throw '*Missing redist/missing.dll*'
    }

    It 'rejects a Windows arm64 executable in an x64 payload' {
        $image = [byte[]]::new(0x48)
        $image[0] = 0x4d
        $image[1] = 0x5a
        $image[0x3c] = 0x40
        $image[0x40] = 0x50
        $image[0x41] = 0x45
        $image[0x44] = 0x64
        $image[0x45] = 0xaa
        [IO.File]::WriteAllBytes((Join-Path $TestDrive 'Yohuke.LiveRecorder.Standalone.exe'), $image)
        { Test-StandalonePayload $TestDrive 'win-x64' } | Should -Throw '*not a native Windows x64 executable*'
    }

    It 'requires the modern Windows version inside the apphost manifest compatibility declaration' {
        Mock Get-StandaloneWindowsManifest { [xml](Get-Content -LiteralPath (Join-Path $root 'Sources/Standalone/Yohuke.LiveRecorder.Standalone/app.manifest') -Raw) }
        { Assert-StandaloneWindowsManifest 'apphost.exe' } | Should -Not -Throw
        Mock Get-StandaloneWindowsManifest { [xml]'<assembly><other><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" /></other></assembly>' }
        { Assert-StandaloneWindowsManifest 'apphost.exe' } | Should -Throw '*must declare support for Windows 10/11*'
    }

    It 'rejects an Intel Mach-O executable in an Apple Silicon payload' {
        $image = [byte[]](0xcf, 0xfa, 0xed, 0xfe, 0x07, 0x00, 0x00, 0x01)
        [IO.File]::WriteAllBytes((Join-Path $TestDrive 'Yohuke.LiveRecorder.Standalone'), $image)
        { Test-StandalonePayload $TestDrive 'osx-arm64' } | Should -Throw '*not a native macOS arm64 executable*'
    }
}
