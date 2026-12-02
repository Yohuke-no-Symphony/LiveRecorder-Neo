[CmdletBinding(DefaultParameterSetName = 'Runtime')]
param(
    [Parameter(ParameterSetName = 'Runtime')]
    [Alias('-runtime')]
    [ValidateSet('linux-x64', 'linux-arm64', 'win-x64', 'osx-x64', 'osx-arm64')]
    [string]$Runtime = 'linux-x64',

    [Parameter(ParameterSetName = 'All', Mandatory)]
    [Alias('-all')]
    [switch]$All,

    [Alias('-version')]
    [ValidateNotNullOrEmpty()]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/Release.Common.ps1')

function Write-WorkerCommandScripts
{
    param(
        [string]$OutputDirectory,
        [string]$ExecutableName,
        [bool]$WindowsTarget
    )

    $extension = if ($WindowsTarget) { 'bat' } else { 'sh' }
    $lineEnding = if ($WindowsTarget) { "`r`n" } else { "`n" }
    $templateDirectory = Join-Path $PSScriptRoot 'scripts/worker/templates'
    $commandTemplate = [IO.File]::ReadAllText((Join-Path $templateDirectory "command.$extension.template"))
    $restartTemplate = [IO.File]::ReadAllText((Join-Path $templateDirectory "restart.$extension.template"))
    $inspectTemplate = if ($WindowsTarget) { [IO.File]::ReadAllText((Join-Path $templateDirectory 'inspect.bat.template')) }
    $scriptPaths = foreach ($command in @('start', 'stop', 'status', 'log', 'restart'))
    {
        $template = switch ($command)
        {
            'restart' { $restartTemplate }
            { $WindowsTarget -and $_ -in @('status', 'log') } { $inspectTemplate }
            default { $commandTemplate }
        }
        $contents = $template.Replace('@WORKER_EXECUTABLE@', $ExecutableName).Replace('@WORKER_COMMAND@', $command)
        $scriptPath = Join-Path $OutputDirectory "$command.$extension"
        [IO.File]::WriteAllText($scriptPath, $contents.ReplaceLineEndings($lineEnding))
        $scriptPath
    }
    if (-not $WindowsTarget -and -not $IsWindows)
    {
        & chmod 755 @scriptPaths
        if ($LASTEXITCODE -ne 0)
        {
            throw "Failed to set execute permissions on the command scripts for $ExecutableName."
        }
    }
}

$workerProjects = @(
    @{
        ProjectName = 'Yohuke.LiveRecorder.Transcoding.Worker'
        DirectoryName = 'transcoding'
        ExecutableName = 'ylr-tc-worker'
    },
    @{
        ProjectName = 'Yohuke.LiveRecorder.Clipping.Worker'
        DirectoryName = 'clip'
        ExecutableName = 'ylr-clip-worker'
    },
    @{
        ProjectName = 'Yohuke.LiveRecorder.Recording.Worker'
        DirectoryName = 'recording'
        ExecutableName = 'ylr-rec-worker'
    },
    @{
        ProjectName = 'Yohuke.LiveRecorder.Agent.Worker'
        DirectoryName = 'agent'
        ExecutableName = 'ylr-agent-worker'
    },
    @{
        ProjectName = 'Yohuke.LiveRecorder.Analytics.Worker'
        DirectoryName = 'analytics'
        ExecutableName = 'ylr-analytics-worker'
    }
)
$workerVersionProject = Join-Path $PSScriptRoot "Sources/Worker/$($workerProjects[0].ProjectName)/$($workerProjects[0].ProjectName).csproj"
$workerRuntimes = @($Runtime)

if ($All)
{
    $workerRuntimes = @('linux-x64', 'win-x64', 'osx-arm64')
}

foreach ($workerRuntime in $workerRuntimes)
{
    $windowsTarget = $workerRuntime.StartsWith('win-', [System.StringComparison]::Ordinal)
    $workerVersion = Get-ReleaseVersion -ProjectPath $workerVersionProject -Runtime $workerRuntime -Version $Version
    $workerVersionDirectory = Join-Path $PSScriptRoot "Artifacts/workers/$workerVersion"
    $workerStagingDirectory = Join-Path $workerVersionDirectory ".$workerRuntime-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $workerStagingDirectory -Force | Out-Null
    try
    {
        foreach ($workerProject in $workerProjects)
        {
            $workerProjectDirectory = Join-Path $PSScriptRoot "Sources/Worker/$($workerProject.ProjectName)"
            $workerProjectPath = Join-Path $workerProjectDirectory "$($workerProject.ProjectName).csproj"
            $workerOutputDirectory = Join-Path $workerStagingDirectory $workerProject.DirectoryName
            $workerPublishArguments = @(
                'publish',
                $workerProjectPath,
                '--configuration', 'Release',
                '--runtime', $workerRuntime,
                '--self-contained', 'true',
                '-p:PublishSingleFile=true',
                '-p:IncludeNativeLibrariesForSelfExtract=true',
                '-p:DebugType=embedded',
                '-p:RuntimeFrameworkVersion=10.0.13',
                "-p:Version=$workerVersion",
                '--output', $workerOutputDirectory
            )
            & dotnet @workerPublishArguments
            if ($LASTEXITCODE -ne 0)
            {
                throw "$($workerProject.ProjectName) publish failed for $workerRuntime."
            }
            $workerExecutableName = $workerProject.ExecutableName
            if ($windowsTarget)
            {
                $workerExecutableName += '.exe'
            }
            if (-not (Test-Path -LiteralPath (Join-Path $workerOutputDirectory $workerExecutableName) -PathType Leaf))
            {
                throw "Worker publish did not produce $workerExecutableName for $workerRuntime."
            }
            Write-WorkerCommandScripts -OutputDirectory $workerOutputDirectory -ExecutableName $workerExecutableName -WindowsTarget $windowsTarget
            if ($workerProject.DirectoryName -eq 'agent')
            {
                & (Join-Path $PSScriptRoot 'scripts/standalone/Publish-AgentPython.ps1') -Runtime $workerRuntime -Destination (Join-Path $workerOutputDirectory 'python')
            }
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $workerOutputDirectory
            Copy-Item -LiteralPath (Join-Path $workerProjectDirectory 'README.md') -Destination $workerOutputDirectory
            Copy-Item -LiteralPath (Join-Path $workerProjectDirectory 'settings.example.json') -Destination $workerOutputDirectory
        }
        Compress-ReleaseArtifact -OutputDirectory $workerStagingDirectory -Component 'workers' -Version $workerVersion -Runtime $workerRuntime
        $workerRuntimeDirectory = Join-Path $workerVersionDirectory $workerRuntime
        $previousDirectory = $workerStagingDirectory + '.previous'
        if ([IO.Directory]::Exists($workerRuntimeDirectory))
        {
            [IO.Directory]::Move($workerRuntimeDirectory, $previousDirectory)
        }
        try { [IO.Directory]::Move($workerStagingDirectory, $workerRuntimeDirectory) }
        catch
        {
            if ([IO.Directory]::Exists($previousDirectory)) { [IO.Directory]::Move($previousDirectory, $workerRuntimeDirectory) }
            throw
        }
        if ([IO.Directory]::Exists($previousDirectory)) { [IO.Directory]::Delete($previousDirectory, $true) }
        Write-Host "Published worker files to $workerRuntimeDirectory"
    }
    finally
    {
        if (Test-Path -LiteralPath $workerStagingDirectory)
        {
            Remove-Item -LiteralPath $workerStagingDirectory -Recurse -Force
        }
    }
}
