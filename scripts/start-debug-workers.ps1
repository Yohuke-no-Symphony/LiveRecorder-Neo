#requires -Version 7.4

[CmdletBinding(DefaultParameterSetName = 'Single')]
param(
    [Parameter(ParameterSetName = 'Single', Mandatory)]
    [ValidateSet('Transcoding', 'Clipping', 'Recording', 'AI', 'Analytics')]
    [string]$Kind,

    [Parameter(ParameterSetName = 'All', Mandatory)]
    [switch]$All,

    [uri]$ServerUrl = 'http://127.0.0.1:4784'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Read-WorkerId
{
    param([string]$Path, [uri]$Server, [string]$ControlHost, [int]$ControlPort)

    if (-not (Test-Path -LiteralPath $Path))
    {
        return
    }

    try
    {
        $settings = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
        $binding = $settings.Worker
        $matchesServer = [uri]$binding.ApiBaseUrl -eq $Server -and $binding.ControlHost -eq $ControlHost -and
            $binding.ControlPort -eq $ControlPort -and $binding.ControlUseTls -eq $false
        $hasCredentials = -not [string]::IsNullOrWhiteSpace($binding.WorkerId) -and -not [string]::IsNullOrWhiteSpace($binding.Secret)
    }
    catch
    {
        throw "无法读取 Worker 配置 $Path。请检查 JSON 格式和 Worker 字段。"
    }

    if (-not ($matchesServer -and $hasCredentials))
    {
        throw "无法复用 Worker 配置 $Path。请核对本机连接地址、Worker ID 和 Secret。"
    }

    return $binding.WorkerId
}

function Save-WorkerSettings
{
    param([string]$Path, [System.Collections.IDictionary]$Settings)

    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($Settings | ConvertTo-Json -Depth 16))
    $temporaryPath = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    $options = [System.IO.FileStreamOptions]::new()
    $options.Mode = [System.IO.FileMode]::CreateNew
    $options.Access = [System.IO.FileAccess]::Write
    $options.Share = [System.IO.FileShare]::None
    if (-not $IsWindows)
    {
        $options.UnixCreateMode = [System.IO.UnixFileMode]::UserRead -bor [System.IO.UnixFileMode]::UserWrite
    }

    try
    {
        $stream = [System.IO.File]::Open($temporaryPath, $options)
        try
        {
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        }
        finally
        {
            $stream.Dispose()
        }

        [System.IO.File]::Move($temporaryPath, $Path)
    }
    finally
    {
        [System.IO.File]::Delete($temporaryPath)
    }
}

function Register-Workers
{
    param([object[]]$Workers, [string]$Origin, [hashtable]$Requests, [string]$ControlHost, [int]$ControlPort)

    $session = $null
    try
    {
        $anonymous = Invoke-RestMethod @Requests -Uri "$Origin/api/auth/me" -SessionVariable session
        $credential = Get-Credential -Message "请输入 $Origin 的管理员邮箱和密码以注册 Debug Worker"
        if ($null -eq $credential)
        {
            throw '注册已取消。'
        }

        $post = @{ Method = 'Post'; ContentType = 'application/json; charset=utf-8'; WebSession = $session }
        try
        {
            $loginBody = @{ email = $credential.UserName; password = $credential.GetNetworkCredential().Password } | ConvertTo-Json -Compress
            $login = Invoke-RestMethod @Requests @post -Uri "$Origin/api/auth/login" `
                -Headers @{ 'X-CSRF-TOKEN' = $anonymous.csrfToken } -Body $loginBody
        }
        finally
        {
            $loginBody = $null
            $credential.Password.Dispose()
        }

        $workersUrl = "$Origin/api/transcoding/workers"
        $registered = Invoke-RestMethod @Requests -Uri $workersUrl -WebSession $session
        foreach ($worker in $Workers)
        {
            $existing = $registered | Where-Object { $_.name -eq $worker.Name } | Select-Object -First 1
            if ($null -ne $existing)
            {
                throw "主站已有 $($worker.Name)（ID $($existing.id)）。请先恢复与该登记匹配的配置 $($worker.SettingsPath)。"
            }

            [void][System.IO.Directory]::CreateDirectory($worker.CachePath)
        }

        foreach ($worker in $Workers)
        {
            $registrationBody = @{ name = $worker.Name; kind = $worker.Kind } | ConvertTo-Json -Compress
            $created = Invoke-RestMethod @Requests @post -Uri $workersUrl `
                -Headers @{ 'X-CSRF-TOKEN' = $login.csrfToken } -Body $registrationBody
            if ([string]::IsNullOrWhiteSpace($created.worker.id) -or [string]::IsNullOrWhiteSpace($created.secret))
            {
                throw "Server 未返回 $($worker.Name) 的完整注册信息。请在管理页核对该登记。"
            }

            $worker.Id = $created.worker.id
            $configuration = $created.worker.configuration
            $configuration.tempDirectory = $worker.CachePath
            try
            {
                Save-WorkerSettings -Path $worker.SettingsPath -Settings ([ordered]@{
                    Worker = [ordered]@{
                        ApiBaseUrl = $Origin
                        ControlHost = $ControlHost
                        ControlPort = $ControlPort
                        ControlUseTls = $false
                        WorkerId = $worker.Id
                        Secret = $created.secret
                    }
                    Configuration = $configuration
                    ConfigurationRevision = $created.worker.configurationRevision
                })
            }
            catch
            {
                throw "已注册 $($worker.Name)（ID $($worker.Id)），写入 $($worker.SettingsPath) 失败。$($_.Exception.Message)"
            }

            Write-Host "已注册 $($worker.Name)（ID $($worker.Id)）"
        }
    }
    finally
    {
        if ($null -ne $session)
        {
            $session.Dispose()
        }
    }
}

function Build-Worker
{
    param([string]$Dotnet, [string]$ProjectPath, [string]$WorkerKind)

    Write-Host "正在生成 $WorkerKind Worker（Debug）"
    $output = & $Dotnet build $ProjectPath --configuration Debug --nologo '-t:Build' '-getProperty:TargetPath'
    if ($LASTEXITCODE -ne 0)
    {
        $output | Write-Host
        throw "$WorkerKind Worker 构建失败，退出码 $LASTEXITCODE。"
    }

    $assemblyPath = $output | Where-Object { [System.IO.Path]::GetExtension($_) -eq '.dll' -and [System.IO.File]::Exists($_) } |
        Select-Object -Last 1
    if ($null -eq $assemblyPath)
    {
        throw "$WorkerKind Worker 构建后找不到 DLL。"
    }

    return $assemblyPath
}

if (-not $ServerUrl.IsAbsoluteUri -or -not $ServerUrl.IsLoopback -or $ServerUrl.Scheme -notin @('http', 'https') -or
    $ServerUrl.AbsolutePath -ne '/' -or $ServerUrl.UserInfo -or $ServerUrl.Query -or $ServerUrl.Fragment)
{
    throw '请为 -ServerUrl 指定本机环回 HTTP 或 HTTPS 地址，例如 http://127.0.0.1:4784。'
}

$workerKinds = @('Transcoding', 'Clipping', 'Recording', 'AI', 'Analytics')
$selectedKinds = if ($All) { $workerKinds } else { $workerKinds -eq $Kind }
if (-not $selectedKinds)
{
    throw '请选择 -Kind 或 -All。'
}

$serverOrigin = $ServerUrl.GetLeftPart([System.UriPartial]::Authority)
$controlHost = '127.0.0.1'
$controlPort = 4790
$httpRequests = @{ NoProxy = $true; MaximumRedirection = 0; ConnectionTimeoutSeconds = 10; OperationTimeoutSeconds = 10 }
try
{
    $setup = Invoke-RestMethod @httpRequests -Uri "$serverOrigin/api/setup/status"
}
catch
{
    throw "无法读取 $serverOrigin 的安装状态。请先启动本机 Debug Server。$($_.Exception.Message)"
}

if (-not $setup.installed)
{
    throw "请先在 $serverOrigin 完成本机 Debug Server 的安装。"
}

$probe = [System.Net.Sockets.TcpClient]::new()
try
{
    [void]$probe.ConnectAsync($controlHost, $controlPort).WaitAsync([TimeSpan]::FromSeconds(3)).GetAwaiter().GetResult()
}
catch
{
    throw "无法连接 Worker 控制端口 ${controlHost}:$controlPort。$($_.Exception.GetBaseException().Message)"
}
finally
{
    $probe.Dispose()
}

$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$repository = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$originBytes = [System.Text.Encoding]::UTF8.GetBytes($serverOrigin)
$serverKey = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($originBytes)).ToLowerInvariant()
$stateRoot = Join-Path $repository "Artifacts/debug-workers/$serverKey"
$workers = @(foreach ($workerKind in $selectedKinds)
{
    $project = "Yohuke.LiveRecorder.$workerKind.Worker"
    $directory = Join-Path $stateRoot $workerKind
    [pscustomobject]@{
        Kind = $workerKind
        Name = "local-debug-$workerKind"
        Id = $null
        Directory = $directory
        SettingsPath = Join-Path $directory 'settings.json'
        CachePath = Join-Path $directory 'cache'
        ProjectPath = Join-Path $repository "Sources/Worker/$project/$project.csproj"
        AssemblyPath = $null
        Lock = $null
        Process = $null
    }
})

$stopGraceMilliseconds = 10000
try
{
    foreach ($worker in $workers)
    {
        [void][System.IO.Directory]::CreateDirectory($worker.Directory)
        $lockPath = Join-Path $worker.Directory '.launcher.lock'
        try
        {
            $worker.Lock = [System.IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
        }
        catch [System.IO.IOException]
        {
            throw "无法锁定 $($worker.Name) 的配置目录。请检查是否已启动该 Worker。$($_.Exception.GetBaseException().Message)"
        }

        $worker.Id = Read-WorkerId -Path $worker.SettingsPath -Server $ServerUrl -ControlHost $controlHost -ControlPort $controlPort
    }

    foreach ($worker in $workers)
    {
        $worker.AssemblyPath = Build-Worker -Dotnet $dotnet -ProjectPath $worker.ProjectPath -WorkerKind $worker.Kind
    }

    $missing = @($workers | Where-Object { $null -eq $_.Id })
    if ($missing.Count -gt 0)
    {
        Register-Workers -Workers $missing -Origin $serverOrigin -Requests $httpRequests -ControlHost $controlHost -ControlPort $controlPort
    }

    foreach ($worker in $workers)
    {
        $worker.Process = [System.Diagnostics.Process]::new()
        $start = $worker.Process.StartInfo
        $start.FileName = $dotnet
        $start.WorkingDirectory = $repository
        $start.UseShellExecute = $false
        $start.ArgumentList.Add($worker.AssemblyPath)
        $start.ArgumentList.Add('run')
        $start.ArgumentList.Add('--config')
        $start.ArgumentList.Add($worker.SettingsPath)
        try
        {
            if (-not $worker.Process.Start())
            {
                throw '系统未创建进程。'
            }
        }
        catch
        {
            throw "无法启动 $($worker.Name)（ID $($worker.Id)）。$($_.Exception.GetBaseException().Message)"
        }

        Write-Host "已启动 $($worker.Name)（ID $($worker.Id)，PID $($worker.Process.Id)）"
    }

    Write-Host '按 Ctrl+C 停止本次启动的 Worker。'
    while ($true)
    {
        foreach ($worker in $workers)
        {
            if ($worker.Process.HasExited)
            {
                throw "$($worker.Name)（ID $($worker.Id)）已退出，退出码 $($worker.Process.ExitCode)。详情见上方 Worker 日志。"
            }
        }

        Start-Sleep -Milliseconds 200
    }
}
catch
{
    if ($_.Exception -isnot [System.Management.Automation.PipelineStoppedException])
    {
        $stopGraceMilliseconds = 0
    }
    throw
}
finally
{
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($worker in $workers)
    {
        if ($null -eq $worker.Process)
        {
            continue
        }

        try
        {
            $remaining = [int][Math]::Max(0, $stopGraceMilliseconds - $stopwatch.ElapsedMilliseconds)
            if (-not $worker.Process.WaitForExit($remaining))
            {
                $worker.Process.Kill($true)
            }
        }
        catch [System.InvalidOperationException]
        {
            # Start 可能失败，进程也可能在调用 Kill 前退出。
        }
        catch
        {
            [Console]::Error.WriteLine("无法停止 $($worker.Name)。$($_.Exception.GetBaseException().Message)")
        }
    }

    foreach ($worker in $workers)
    {
        if ($null -ne $worker.Process)
        {
            try
            {
                if (-not $worker.Process.WaitForExit(5000))
                {
                    [Console]::Error.WriteLine("停止后仍在等待 $($worker.Name)（PID $($worker.Process.Id)）退出。")
                }
            }
            catch [System.InvalidOperationException]
            {
                # Start 失败时没有进程可等待。
            }
            catch
            {
                [Console]::Error.WriteLine("无法确认 $($worker.Name) 已退出。$($_.Exception.GetBaseException().Message)")
            }
            finally
            {
                $worker.Process.Dispose()
            }
        }

        if ($null -ne $worker.Lock)
        {
            $worker.Lock.Dispose()
        }
    }
}
