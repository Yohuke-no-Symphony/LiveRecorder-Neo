#requires -Version 7.0

[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Low')]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$localData = [Environment]::GetFolderPath(
    [Environment+SpecialFolder]::LocalApplicationData,
    [Environment+SpecialFolderOption]::DoNotVerify)
if (-not [IO.Path]::IsPathFullyQualified($localData))
{
    throw '无法定位当前用户的本机应用数据目录。'
}

$preferences = Join-Path $localData 'Yohuke.LiveRecorder' 'Standalone.Debug'
$active = Join-Path $preferences 'active.json'
if (-not (Test-Path -LiteralPath $active -PathType Leaf))
{
    Write-Output '调试版没有记录上次使用的数据目录。'
    return
}
if ((Get-Item -LiteralPath $preferences -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)
{
    throw '调试偏好目录指向文件系统链接，无法安全清除安装记录。'
}

$backup = "$active.$([Guid]::NewGuid().ToString('N')).bak"
if ($PSCmdlet.ShouldProcess($active, "将调试安装记录改名为 $backup"))
{
    try
    {
        [IO.File]::Move($active, $backup)
    }
    catch [IO.FileNotFoundException]
    {
        Write-Output '调试版没有记录上次使用的数据目录。'
        return
    }
    Write-Output "已清除调试安装记录，备份保存在 $backup"
}
