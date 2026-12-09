using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SchAi.Desktop.Layout;

public static class WindowIcon
{
    public static void Apply(Window window)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory,"Assets","Qiao_Sch.ico");
        if (!System.IO.File.Exists(path)) return;
        var handle = new WindowInteropHelper(window).Handle;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var small = LoadImage(IntPtr.Zero,path,1,(int)Math.Round(16*scale),(int)Math.Round(16*scale),0x10);
        var big = LoadImage(IntPtr.Zero,path,1,(int)Math.Round(32*scale),(int)Math.Round(32*scale),0x10);
        if (small != IntPtr.Zero) SendMessage(handle,0x80,IntPtr.Zero,small);
        if (big != IntPtr.Zero) SendMessage(handle,0x80,new IntPtr(1),big);
        window.Closed += (_,_) => { if (small != IntPtr.Zero) DestroyIcon(small); if (big != IntPtr.Zero) DestroyIcon(big); };
    }
    [DllImport("user32.dll",EntryPoint="LoadImageW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr LoadImage(IntPtr instance,string name,uint type,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
