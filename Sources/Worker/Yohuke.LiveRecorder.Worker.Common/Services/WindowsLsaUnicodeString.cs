using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Transcoding.Worker.Services;

[StructLayout(LayoutKind.Sequential)]
internal readonly struct WindowsLsaUnicodeString
{
    private readonly ushort length;
    private readonly ushort maximumLength;

    [MarshalAs(UnmanagedType.LPWStr)]
    private readonly string buffer;

    internal WindowsLsaUnicodeString(string value)
    {
        length = checked((ushort)(value.Length * sizeof(char)));
        maximumLength = checked((ushort)(length + sizeof(char)));
        buffer = value;
    }
}
