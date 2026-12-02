#requires -Version 7.4

[CmdletBinding(DefaultParameterSetName = 'Single')]
param(
    [Parameter(ParameterSetName = 'Single', Mandatory)]
    [ValidateSet('Transcoding', 'Clipping', 'Recording', 'Analytics', 'Agent')]
    [string]$Kind,

    [Parameter(ParameterSetName = 'All', Mandatory)]
    [switch]$All,

    [uri]$ServerUrl = 'http://127.0.0.1:9089',

    [ValidateRange(1, 65535)]
    [int]$ControlPort = 4790,

    [string]$PythonWorkDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$sessionCookieNamePattern = '^lr\.session(?:C[0-9]+)?$'

function Save-PrivateJson
{
    param([string]$Path, [System.Collections.IDictionary]$Data)

    $bytes = [System.Text.Encoding]::UTF8.GetBytes(($Data | ConvertTo-Json -Depth 16))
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

        [System.IO.File]::Move($temporaryPath, $Path, $true)
    }
    finally
    {
        [System.IO.File]::Delete($temporaryPath)
    }
}

function Import-AdminSession
{
    param([string]$Path, [uri]$Origin, [Microsoft.PowerShell.Commands.WebRequestSession]$Session)

    if (-not [System.IO.File]::Exists($Path))
    {
        return
    }

    try
    {
        $saved = [System.IO.File]::ReadAllText($Path) | ConvertFrom-Json -AsHashtable
        if ($saved.ServerUrl -cne $Origin.AbsoluteUri)
        {
            return
        }

        $cookies = [System.Net.CookieContainer]::new()
        foreach ($entry in $saved.Cookies.GetEnumerator())
        {
            if ($entry.Key -cmatch $sessionCookieNamePattern)
            {
                $cookie = [System.Net.Cookie]::new($entry.Key, $entry.Value, '/')
                $cookie.Secure = $Origin.Scheme -eq 'https'
                $cookie.HttpOnly = $true
                $cookies.Add($Origin, $cookie)
            }
        }

        $email = [string]$saved.Email
        $Session.Cookies = $cookies
        return $email
    }
    catch
    {
        Write-Verbose "无法读取 $Origin 的本地登录会话。"
    }
}

function Save-AdminSession
{
    param([string]$Path, [uri]$Origin, [Microsoft.PowerShell.Commands.WebRequestSession]$Session, [string]$Email)

    $cookies = [ordered]@{}
    foreach ($cookie in $Session.Cookies.GetCookies($Origin))
    {
        if ($cookie.Name -cmatch $sessionCookieNamePattern)
        {
            $cookies[$cookie.Name] = $cookie.Value
        }
    }

    if ($cookies.Count -eq 0)
    {
        return
    }

    try
    {
        $directory = [System.IO.Path]::GetDirectoryName($Path)
        if ($IsWindows)
        {
            [void][System.IO.Directory]::CreateDirectory($directory)
        }
        else
        {
            $mode = [System.IO.UnixFileMode]'UserRead, UserWrite, UserExecute'
            [void][System.IO.Directory]::CreateDirectory($directory, $mode)
        }

        Save-PrivateJson -Path $Path -Data ([ordered]@{
            ServerUrl = $Origin.AbsoluteUri
            Email = $Email
            Cookies = $cookies
        })
    }
    catch
    {
        Write-Warning "无法将 $Origin 的登录会话保存到 $Path。"
    }
}

function Register-Workers
{
    param([object[]]$Workers, [string]$Origin, [hashtable]$Requests, [string]$SessionPath, [string]$ControlHost, [int]$ControlPort,
        [string]$AgentInterpreter, [string]$AgentWorkDirectory)

    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    try
    {
        $email = Import-AdminSession -Path $SessionPath -Origin $Origin -Session $session
        $identity = Invoke-RestMethod @Requests -Uri "$Origin/api/auth/me" -WebSession $session
        $post = @{ Method = 'Post'; ContentType = 'application/json; charset=utf-8'; WebSession = $session }
        if ($null -eq $identity.user -or $identity.user.role -ne 'Admin')
        {
            $prompt = @{ Message = "请输入 $Origin 的管理员邮箱和密码以配置 Debug Worker" }
            if (-not [string]::IsNullOrWhiteSpace($email))
            {
                $prompt.UserName = $email
            }

            $credential = Get-Credential @prompt
            if ($null -eq $credential)
            {
                throw '已取消配置 Debug Worker。'
            }

            try
            {
                $loginBody = @{ email = $credential.UserName; password = $credential.GetNetworkCredential().Password } | ConvertTo-Json -Compress
                $identity = Invoke-RestMethod @Requests @post -Uri "$Origin/api/auth/login" `
                    -Headers @{ 'X-CSRF-TOKEN' = $identity.csrfToken } -Body $loginBody
            }
            finally
            {
                $loginBody = $null
                $credential.Password.Dispose()
            }

            if ($identity.user.role -ne 'Admin')
            {
                throw '请使用管理员账号配置 Debug Worker。'
            }
        }

        $workersUrl = "$Origin/api/transcoding/workers"
        $registered = Invoke-RestMethod @Requests -Uri $workersUrl -WebSession $session
        Save-AdminSession -Path $SessionPath -Origin $Origin -Session $session -Email $identity.user.email
        $adminHeaders = @{ 'X-CSRF-TOKEN' = $identity.csrfToken }
        foreach ($worker in $Workers)
        {
            [void][System.IO.Directory]::CreateDirectory($worker.CachePath)
        }

        foreach ($worker in $Workers)
        {
            $registration = $registered | Where-Object { $_.name -eq $worker.Name -and $_.kind -eq $worker.Kind } |
                Select-Object -First 1
            if ($null -eq $registration)
            {
                $body = @{ name = $worker.Name; kind = $worker.Kind } | ConvertTo-Json -Compress
                $created = Invoke-RestMethod @Requests @post -Uri $workersUrl -Headers $adminHeaders -Body $body
                $registration = $created.worker
                $secret = $created.secret
                $action = '已注册'
            }
            else
            {
                $registrationId = [uri]::EscapeDataString($registration.id)
                $rotated = Invoke-RestMethod @Requests @post -Uri "$workersUrl/$registrationId/rotate-key" -Headers $adminHeaders
                $secret = $rotated.secret
                $action = '已接管'
            }

            if ([string]::IsNullOrWhiteSpace($registration.id) -or [string]::IsNullOrWhiteSpace($secret))
            {
                throw "主站未返回 $($worker.Name) 的完整登记信息。"
            }

            $worker.Id = $registration.id
            $configuration = $registration.configuration
            if ($worker.Kind -eq 'Agent') {
                $configuration.pythonExecutable = $AgentInterpreter
                $configuration.pythonWorkDirectory = if ($AgentWorkDirectory) { $AgentWorkDirectory } else { Join-Path $worker.Directory 'python-work' }
            } else {
                $configuration.tempDirectory = $worker.CachePath
            }
            try
            {
                Save-PrivateJson -Path $worker.SettingsPath -Data ([ordered]@{
                    Worker = [ordered]@{
                        ApiBaseUrl = $Origin
                        ControlHost = $ControlHost
                        ControlPort = $ControlPort
                        ControlUseTls = $false
                        WorkerId = $worker.Id
                        Secret = $secret
                    }
                    Configuration = $configuration
                    ConfigurationRevision = $registration.configurationRevision
                })
            }
            catch
            {
                throw "$action $($worker.Name)（ID $($worker.Id)），写入 $($worker.SettingsPath) 失败。$($_.Exception.Message)"
            }

            Write-Host "$action $($worker.Name)（ID $($worker.Id)）"
        }
    }
    finally
    {
        $session.Dispose()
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
    throw '请为 -ServerUrl 指定本机环回 HTTP 或 HTTPS 地址，例如 http://127.0.0.1:9089。'
}

$workerKinds = @('Transcoding', 'Clipping', 'Recording', 'Analytics', 'Agent')
$selectedKinds = if ($All) { $workerKinds } else { $workerKinds -eq $Kind }
if (-not $selectedKinds)
{
    throw '请选择 -Kind 或 -All。'
}

$serverOrigin = $ServerUrl.GetLeftPart([System.UriPartial]::Authority)
$controlHost = '127.0.0.1'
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
    [void]$probe.ConnectAsync($controlHost, $ControlPort).WaitAsync([TimeSpan]::FromSeconds(3)).GetAwaiter().GetResult()
}
catch
{
    throw "无法连接 Worker 控制端口 ${controlHost}:$ControlPort。$($_.Exception.GetBaseException().Message)"
}
finally
{
    $probe.Dispose()
}

$dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
$repository = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$originBytes = [System.Text.Encoding]::UTF8.GetBytes($serverOrigin)
$serverKey = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($originBytes)).ToLowerInvariant()
$sessionPath = Join-Path $repository ".worker/$serverKey.json"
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
        LauncherLock = $null
        SettingsLock = $null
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
            $worker.LauncherLock = [System.IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
            $worker.SettingsLock = [System.IO.File]::Open("$($worker.SettingsPath).lock", 'OpenOrCreate', 'ReadWrite', 'None')
        }
        catch [System.IO.IOException]
        {
            throw "无法锁定 $($worker.Name) 的配置目录。请检查是否已启动该 Worker。$($_.Exception.GetBaseException().Message)"
        }
    }

    foreach ($worker in $workers)
    {
        $worker.AssemblyPath = Build-Worker -Dotnet $dotnet -ProjectPath $worker.ProjectPath -WorkerKind $worker.Kind
    }

    $agentInterpreter = ''
    if ($selectedKinds -contains 'Agent') {
        if ($PythonWorkDirectory -and -not [IO.Path]::IsPathFullyQualified($PythonWorkDirectory)) {
            throw 'PythonWorkDirectory 需要绝对路径。'
        }
        $rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
        $pythonRuntime = Join-Path $repository ".dependency/agent-python/runtime/$rid"
        & (Join-Path $repository 'scripts/standalone/Publish-AgentPython.ps1') -Runtime $rid -Destination $pythonRuntime
        $agentInterpreter = Join-Path $pythonRuntime $(if ($IsWindows) { 'python.exe' } else { 'bin/python3' })
    }
    Register-Workers -Workers $workers -Origin $serverOrigin -Requests $httpRequests -SessionPath $sessionPath `
        -ControlHost $controlHost -ControlPort $ControlPort -AgentInterpreter $agentInterpreter -AgentWorkDirectory $PythonWorkDirectory

    foreach ($worker in $workers)
    {
        $worker.SettingsLock.Dispose()
        $worker.SettingsLock = $null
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

        if ($null -ne $worker.SettingsLock)
        {
            $worker.SettingsLock.Dispose()
        }

        if ($null -ne $worker.LauncherLock)
        {
            $worker.LauncherLock.Dispose()
        }
    }
}
