using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Standalone;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CaptionRect(double X, double Y, double Width, double Height);
