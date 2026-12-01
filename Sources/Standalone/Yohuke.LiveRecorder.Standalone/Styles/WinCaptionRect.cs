using System.Runtime.InteropServices;

namespace Yohuke.LiveRecorder.Standalone;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WinCaptionRect(int Left, int Top, int Right, int Bottom);
