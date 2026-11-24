using System.Windows;
using System.Windows.Interop;

namespace SchAi.Desktop.Layout;

public static class WindowSizing
{
    public static void ApplyCompactSize(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var screen = System.Windows.Forms.Screen.FromHandle(handle);
        var dpi = HwndSource.FromHwnd(handle)?.CompositionTarget?.TransformToDevice;
        var scaleX = dpi?.M11 ?? 1;
        var scaleY = dpi?.M22 ?? 1;
        var area = screen.WorkingArea;
        var (width, height) = CompactWindowLayout.Calculate(area.Width / scaleX, area.Height / scaleY);
        window.MinWidth = Math.Min(480, width);
        window.MinHeight = Math.Min(360, height);
        window.Width = width;
        window.Height = height;
        window.Left = area.Left / scaleX + (area.Width / scaleX - width) / 2;
        window.Top = area.Top / scaleY + (area.Height / scaleY - height) / 2;
    }
}
