using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Threading;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DesktopTitleBar : Border
{
    internal const double BAR_HEIGHT = 44;
    private Window? window;

    public DesktopTitleBar()
    {
        Height = BAR_HEIGHT;
        ClipToBounds = true;
        WindowDecorationProperties.SetElementRole(this, WindowDecorationsElementRole.TitleBar);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            window = owner;
            owner.Opened += Refresh;
            owner.ScalingChanged += Refresh;
            owner.PropertyChanged += OnWindowChanged;
            ApplyInsets();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (window is { } owner)
        {
            owner.Opened -= Refresh;
            owner.ScalingChanged -= Refresh;
            owner.PropertyChanged -= OnWindowChanged;
            window = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Window.WindowStateProperty || args.Property == Window.WindowDecorationMarginProperty ||
            args.Property == Window.CanMaximizeProperty || args.Property == Window.CanMinimizeProperty)
        {
            Dispatcher.UIThread.Post(ApplyInsets, DispatcherPriority.Loaded);
        }
    }

    private void Refresh(object? sender, EventArgs args) => ApplyInsets();

    private void ApplyInsets()
    {
        if (window is null)
        {
            return;
        }
        var left = 12d;
        var right = 12d;
        var handle = window.TryGetPlatformHandle();
        if (window.WindowState != WindowState.FullScreen && handle is { Handle: not 0 })
        {
            if (OperatingSystem.IsMacOS() && handle.HandleDescriptor == "NSWindow")
            {
                left += MacCaptionButtons.RightEdge(handle.Handle);
            }
            else if (OperatingSystem.IsWindows() && handle.HandleDescriptor == "HWND")
            {
                const uint CAPTION_BUTTON_BOUNDS = 5;
                var result = DwmGetWindowAttribute(handle.Handle, CAPTION_BUTTON_BOUNDS, out var bounds, Marshal.SizeOf<WinCaptionRect>());
                var width = bounds.Right - bounds.Left;
                right += result == 0 && width > 0 ? width / window.RenderScaling : 46 * (1 + (window.CanMinimize ? 1 : 0) + (window.CanMaximize ? 1 : 0));
            }
        }
        Padding = new(left, 0, right, 0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, uint attribute, out WinCaptionRect bounds, int size);
}
