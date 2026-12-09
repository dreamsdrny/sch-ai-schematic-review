using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SchAi.Core.Models;
using SchAi.Data.Settings;
using SchAi.Data.Storage;
using SchAi.Desktop;
using SchAi.Desktop.Appearance;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Specify a new artifact directory");
        var root = Path.GetFullPath(args[0]);
        if (Directory.Exists(root)) throw new IOException("Use a new artifact directory");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("SCHAI_SETTINGS_ROOT", Path.Combine(root, "settings"));
        Environment.SetEnvironmentVariable("SCHAI_WORKSPACE", Path.Combine(root, "workspace"));
        var checks = new List<string>();
        void Check(bool passed, string message) { if (!passed) throw new InvalidOperationException(message); checks.Add(message); }
        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("pack://application:,,,/SchAi.Desktop;component/Appearance/ThemeStyles.xaml") });
        UiText.Apply("zh-CN");
        Presentation.SetTheme("Light", false);
        var source = Path.Combine(root, "source.png");
        MakeImage(source);
        var settings = new DesktopPreferencesStore();
        var ownedName = BackgroundImage.Import(source, settings);
        Check(File.Exists(settings.BackgroundPath(ownedName)), "Background imported into app-owned storage");
        using (var stream = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.None))
            Check(stream.Length > 0, "Import releases the original image file handle");
        var p = new DesktopPreferences { Language = "en-US", Theme = "Dark", BackgroundFile = ownedName, BackgroundOpacity = .25, Zoom = 1.1 };
        settings.Save(p);
        var window = new MainWindow();
        var language = (ComboBox)window.FindName("LanguageBox");
        var theme = (ComboBox)window.FindName("ThemeBox");
        var tabs = (TabControl)window.FindName("MainTabs");
        // Exercise the real Loaded flow and template preview, not only construction.
        window.Show();
        WaitFor(() => ((Button)window.FindName("RunButton")).IsEnabled && ((DataGrid)window.FindName("ChecklistGrid")).Items.Count == 102);
        Check(((DataGrid)window.FindName("ChecklistGrid")).Items.Count == 102, "Real Loaded flow previews all 102 template items");
        Check(((Button)window.FindName("RunButton")).Content.ToString() == "Start analysis", "Loaded flow preserves selected language");
        Check((string)((ComboBoxItem)language.SelectedItem).Tag == "en-US", "Saved English selection restored");
        Check((string)((ComboBoxItem)theme.SelectedItem).Tag == "Dark", "Saved dark theme restored");
        Check(window.Title.Contains("Schematic review"), "English window title");
        Check(((TabItem)window.FindName("SetupTab")).Header.ToString() == "Task setup", "English navigation labels");
        Check(((Button)window.FindName("RunButton")).Content.ToString() == "Start analysis", "English action labels");
        Check(((MenuItem)window.FindName("NewProjectButton")).Header.ToString() == "New project", "New project moved into localized menu: " + ((MenuItem)window.FindName("NewProjectButton")).Header);
        Check(((MenuItem)window.FindName("OpenWorkspaceButton")).Header.ToString() == "Open workspace folder", "Workspace folder menu label");
        Check(((Image)window.FindName("BackdropImage")).Source is not null, "Saved background restored");
        var foreground = ((SolidColorBrush)window.FindResource("TextBrush")).Color;
        Check(foreground.R > 200 && foreground.G > 200, "Dark theme uses high-contrast text");
        var converter = new StatusConverter();
        Check(converter.Convert(CheckStatus.Warning, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture).ToString()!.Contains("Warning"), "English result status conversion");
        var pdfPath = Path.Combine(root,"pdf-review.json");
        JsonFileStore.Write(pdfPath,new PdfReviewDocument { Pages = [new PdfReviewPage { Number=1, Name="PDF-1", Width=100, Height=100 }],
            Candidates = [new PdfReviewCandidate { Id="candidate-1",Page=1,Kind="label",Bbox=[0,0,10,10],NetName="用户原网名" }] });
        var pdf = new PdfReviewWindow(pdfPath,source,"reviewer");
        Presentation.Refresh(pdf);
        Check(pdf.Title.StartsWith("PDF candidate review"),"PDF review labels follow language");
        Check(((Button)pdf.FindName("DraftButton")).Content.ToString() == "Save draft & exit","PDF draft action is translated");
        Check(JsonFileStore.Read<PdfReviewDocument>(pdfPath)!.Candidates[0].NetName == "用户原网名","Original PDF evidence is not translated or rewritten");
        foreach (var t in new[] { "Light", "Dark" })
        {
            theme.SelectedIndex = t == "Dark" ? 1 : 0;
            Check(((SolidColorBrush)window.Background).Color == (Color)ColorConverter.ConvertFromString(t == "Dark" ? "#0D1422" : "#F1F5F9"), "Theme changes window background: " + t);
            Check(((Button)window.FindName("RunButton")).Foreground is SolidColorBrush, "Action remains readable: " + t);
            foreach (var page in new[] { "SetupTab", "AppearanceTab", "ChecklistTab" })
            {
                tabs.SelectedItem = window.FindName(page);
                Render(window, Path.Combine(root, t + "-" + page + ".png"));
                if (page == "ChecklistTab")
                {
                    var grid = (DataGrid)window.FindName("ChecklistGrid");
                    var frame = tabs.Template.FindName("ContentFrame", tabs) as Border;
                    Check(frame is not null && grid.ActualWidth > frame.ActualWidth * .94, "Checklist fills available content width: " + grid.ActualWidth);
                    Check(grid.Columns[3].ActualWidth > grid.ActualWidth * .4, "Requirement column uses the available width");
                    Check(grid.Columns[2].ActualWidth >= 95 && grid.Columns[4].ActualWidth >= 140, "English grade and status do not collapse to narrow columns");
                }
            }
        }
        var checklist = (DataGrid)window.FindName("ChecklistGrid");
        checklist.ItemsSource = new[] { new ChecklistResult { Item = new ChecklistItem { Number=1, Category="General", Grade="Mandatory", Content="DRC evidence required" }, Status=CheckStatus.Warning, Note="Keep original 中文 evidence" } };
        checklist.SelectedIndex = 0;
        tabs.SelectedItem = window.FindName("ChecklistTab");
        Render(window,Path.Combine(root,"Dark-Result-Status.png"));
        Check(((TextBox)window.FindName("ChecklistDetailBox")).Text.Contains("Requirement"),"Selected item details use UI language without rewriting note");
        language.SelectedIndex = 0;
        tabs.SelectedItem = window.FindName("SetupTab");
        Render(window, Path.Combine(root,"Chinese-Light-Setup.png"));
        language.SelectedIndex = 0;
        Check(((Button)window.FindName("RunButton")).Content.ToString() == "启动分析", "Switch back to Chinese without restarting");
        language.SelectedIndex = 1;
        Check(((Button)window.FindName("RunButton")).Content.ToString() == "Start analysis", "Switch back to English without restarting");
        ((Button)window.FindName("RemoveBackgroundButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(((Image)window.FindName("BackdropImage")).Source is null, "Background removal updates display");
        Check(settings.Load().BackgroundFile is null, "Background removal is persisted");
        ((Button)window.FindName("ResetAppearanceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(settings.Load().Language == "zh-CN" && settings.Load().Theme == "Light" && settings.Load().Zoom == 1, "Reset restores safe defaults");
        Check(!File.Exists(settings.BackgroundPath(ownedName)), "Removal deletes only the app-owned cached image, not the original");
        Check(File.Exists(source), "Original background artwork is unchanged");
        var invalid = Path.Combine(root, "bad.png");
        File.WriteAllText(invalid, "not an image");
        try { BackgroundImage.Import(invalid, settings); throw new InvalidOperationException("Corrupt image was accepted"); }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidDataException) { checks.Add("Corrupt image rejected"); }
        var oversized = Path.Combine(root,"oversized.png");
        using (var stream=File.Create(oversized)) stream.SetLength(BackgroundImage.FileLimit+1);
        try { BackgroundImage.Load(oversized); throw new InvalidOperationException("Oversized image accepted"); }
        catch (InvalidDataException) { checks.Add("Oversized image rejected before decoding"); }
        var webReference = Path.Combine(root,"remote.svg");
        File.WriteAllText(webReference,"<svg/>");
        try { BackgroundImage.Load(webReference); throw new InvalidOperationException("Unsupported format accepted"); }
        catch (InvalidDataException) { checks.Add("Executable/vector image formats are rejected"); }
        var missing = new DesktopPreferences { BackgroundFile = new string('f',32) + ".png", Theme = "Dark" };
        settings.Save(missing);
        var fallback = new MainWindow();
        Check(((Image)fallback.FindName("BackdropImage")).Source is null, "Missing background does not block window construction");
        Presentation.SetTheme("Dark",false);
        var darkColor=((SolidColorBrush)app.Resources["TextBrush"]).Color;
        var darkSurface=((SolidColorBrush)app.Resources["SurfaceBrush"]).Color;
        Check(Contrast(darkColor,darkSurface)>=7,"Dark text contrast exceeds WCAG AAA 7:1");
        Presentation.SetTheme("Light",false);
        Check(Contrast(((SolidColorBrush)app.Resources["TextBrush"]).Color,((SolidColorBrush)app.Resources["SurfaceBrush"]).Color)>=7,"Light text contrast exceeds WCAG AAA 7:1");
        window.Close(); fallback.Close();
        JsonFileStore.Write(Path.Combine(root,"summary.json"), new { success = true, checks, screenshotMethod = "WPF RenderTargetBitmap, not screen capture" });
        Console.WriteLine($"Appearance tests passed: {checks.Count} checks; {root}");
    }

    private static void WaitFor(Func<bool> condition)
    {
        var deadline=DateTime.UtcNow.AddSeconds(20);
        var frame=new System.Windows.Threading.DispatcherFrame();
        var timer=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(30) };
        timer.Tick+=(_,_) => { if (condition() || DateTime.UtcNow>=deadline) frame.Continue=false; };
        timer.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame); timer.Stop();
        if (!condition()) throw new TimeoutException("Window initialization did not complete");
    }

    private static double Contrast(Color a,Color b)
    {
        static double Linear(byte channel) { var c=channel/255.0; return c<=.04045 ? c/12.92 : Math.Pow((c+.055)/1.055,2.4); }
        static double L(Color c) => .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
        var x=L(a); var y=L(b); return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }

    private static void MakeImage(string path)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(35,78,150), Color.FromRgb(120,65,160),45), null, new Rect(0,0,1200,800));
            for (var i=0;i<12;i++) dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(110,190,225,255)), null, new Point(i*120,300+(i%3)*100),100,100);
        }
        var bitmap = new RenderTargetBitmap(1200,800,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }

    private static void Render(Window window,string path)
    {
        window.Width = 1020; window.Height = 790;
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(content.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(content.ActualHeight));
        var bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen()) dc.DrawRectangle(window.Background, null, new Rect(0,0,width,height));
        bitmap.Render(backdrop);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path); encoder.Save(output);
    }
}
