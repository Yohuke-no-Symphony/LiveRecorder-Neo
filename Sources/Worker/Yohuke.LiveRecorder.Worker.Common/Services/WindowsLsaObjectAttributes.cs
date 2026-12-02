using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct WindowsLsaObjectAttributes
{
    private readonly uint length;
    private readonly IntPtr rootDirectory;
    private readonly IntPtr objectName;
    private readonly uint attributes;
    private readonly IntPtr securityDescriptor;
    private readonly IntPtr securityQualityOfService;

    public WindowsLsaObjectAttributes()
    {
        length = (uint)Marshal.SizeOf<WindowsLsaObjectAttributes>();
    }
}
