using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Agent;

[StructLayout(LayoutKind.Sequential)]
internal struct AgentWorkspaceFileStatus
{
    private int flags;
    private int mode;
    private uint uid;
    private uint gid;
    private long size;
    private long accessSeconds;
    private long accessNanoseconds;
    private long modificationSeconds;
    private long modificationNanoseconds;
    private long changeSeconds;
    private long changeNanoseconds;
    private long birthSeconds;
    private long birthNanoseconds;
    private long device;
    private long specialDevice;
    private long inode;
    private uint userFlags;

    private const int FILE_TYPE_MASK = 0xF000;
    private const int REGULAR_FILE = 0x8000;

    [DllImport("System.Native", EntryPoint = "SystemNative_LStat")]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out AgentWorkspaceFileStatus status);

    internal static bool IsRegularFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Device | FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0
                && !IsWindowsDeviceName(Path.GetFileName(path));
        }

        return LStat(path, out var status) == 0 && (status.mode & FILE_TYPE_MASK) == REGULAR_FILE;
    }

    internal static bool IsWindowsDeviceName(string part)
    {
        var name = part.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return part.EndsWith('.') || part.EndsWith(' ') || name is "NUL" or "CON" or "PRN" or "AUX" or "CONIN$" or "CONOUT$"
            || name.Length == 4 && name[..3] is ("COM" or "LPT") && "0123456789¹²³".Contains(name[3]);
    }
}
