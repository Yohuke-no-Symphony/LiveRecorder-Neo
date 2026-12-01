using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Standalone;

internal static class ProcessGroup
{
    [DllImport("libc", SetLastError = true)]
    private static extern int setpgid(int pid, int pgid);

    [DllImport("libc", SetLastError = true)]
    private static extern int getpgrp();

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    internal static void Enter()
    {
        if (!OperatingSystem.IsWindows() && getpgrp() != Environment.ProcessId && setpgid(0, 0) != 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    internal static void Terminate(int leader)
    {
        if (!OperatingSystem.IsWindows() && leader > 1 && leader != getpgrp())
        {
            kill(-leader, 9);
        }
    }
}
