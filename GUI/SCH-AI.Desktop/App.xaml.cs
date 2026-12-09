using System.Configuration;
using System.Data;
using System.Windows;
using SchAi.Core.Services;

namespace SchAi.Desktop;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var preferences = new SchAi.Data.Settings.DesktopPreferencesStore().Load();
        Appearance.UiText.Apply(preferences.Language);
        Appearance.Presentation.SetTheme(preferences.Theme, preferences.BackgroundFile is not null);
        if (OperatingSystem.IsWindows()) SetCurrentProcessExplicitAppUserModelID("Qiao.SchAi.Workbench");
        DispatcherUnhandledException += (_, args) =>
        {
            WriteError(args.Exception);
            System.Windows.MessageBox.Show("程序遇到未处理错误，请重启。日志位于本机 LocalAppData\\SCH-AI\\logs。\n" +
                args.Exception.Message, "SCH-AI 错误");
            args.Handled = true;
            Shutdown(1);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteError(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteError(args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject.ToString()));
        base.OnStartup(e);
    }

    private static void WriteError(Exception error)
        => DiagnosticLog.Write("Application", error);
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}

