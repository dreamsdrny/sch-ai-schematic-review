using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SchAi.Core.Services;
using SchAi.Data.Settings;
using SchAi.Desktop.Appearance;

namespace SchAi.Desktop;

public partial class MainWindow
{
    private readonly DesktopPreferencesStore _preferencesStore = new();
    private DesktopPreferences _preferences = new();
    private bool _appearanceReady;
    private bool _applyingAppearance;

    private void InitializeAppearance()
    {
        _preferences = _preferencesStore.Load();
        _applyingAppearance = true;
        LanguageBox.SelectedIndex = _preferences.Language == "en-US" ? 1 : 0;
        ThemeBox.SelectedIndex = _preferences.Theme == "Dark" ? 1 : 0;
        BackgroundOpacitySlider.Value = _preferences.BackgroundOpacity;
        ZoomBox.SelectedIndex = Array.IndexOf(new[] { .8, .9, 1, 1.1, 1.25 }, _preferences.Zoom);
        _applyingAppearance = false;
        _appearanceReady = true;
        LoadBackground();
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        UiText.Apply(_preferences.Language);
        Presentation.SetTheme(_preferences.Theme, BackdropImage.Source is not null);
        Presentation.Refresh(this);
        BackdropImage.Opacity = _preferences.BackgroundOpacity;
        BackgroundInfoText.Text = UiText.Get(BackdropImage.Source is null ? "未设置背景图片" : "图片已保存在本机");
        RemoveBackgroundButton.IsEnabled = BackdropImage.Source is not null;
        BackgroundOpacitySlider.IsEnabled = BackdropImage.Source is not null;
        if (_design is not null) UpdateUi();
        else
        {
            ApplyChecklistFilter();
            WorkflowStatusText.Text = UiText.Get("就绪：在任务配置中选择原理图和检查表");
            OverviewTitle.Text = UiText.Choose("尚未提取原理图资料", "No schematic data extracted");
            ChecklistSummaryText.Text = _templatePreview is null ? UiText.Choose("请先选择检查表。", "Choose a Checklist template.") :
                UiText.Choose("模板预览：选择原理图后开始提取并填写。", "Template preview: choose a schematic and start analysis.");
            if (_templatePreview is not null)
                TemplateInfoText.Text = UiText.Format("{0} · {1} 项 · {2}", "{0} · {1} items · {2}", System.IO.Path.GetExtension(ChecklistTemplateBox.Text), _templatePreview.Items.Count, _templatePreview.ProfileId);
        }
        if (!_busy) StatusText.Text = UiText.Get("就绪");
    }

    private void LoadBackground()
    {
        BackdropImage.Source = null;
        BackgroundPreview.Source = null;
        if (_preferences.BackgroundFile is null) return;
        try
        {
            var image = BackgroundImage.Load(_preferencesStore.BackgroundPath(_preferences.BackgroundFile));
            BackdropImage.Source = BackgroundPreview.Source = image;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("Load background image", ex);
            _preferences.BackgroundFile = null;
            // Missing/corrupt cached artwork falls back to the solid theme; never blocks analysis.
        }
    }

    private bool SaveAppearance()
    {
        try { _preferencesStore.Save(_preferences); return true; }
        catch (Exception ex) { ShowError(ex, UiText.Choose("保存显示设置失败", "Could not save display settings")); return false; }
    }

    private void AppearanceChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_appearanceReady || _applyingAppearance || _busy) return;
        _preferences.Language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "zh-CN";
        _preferences.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Light";
        ApplyAppearance();
        SaveAppearance();
    }

    private void DisplaySettings_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = AppearanceTab;

    private async void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new OpenFileDialog { Title = UiText.Get("选择背景图片"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp", RestoreDirectory = true };
        if (dialog.ShowDialog(this) != true) return;
        SetBusy(true);
        try
        {
            var name = await Task.Run(() => BackgroundImage.Import(dialog.FileName, _preferencesStore));
            var previous = _preferences.BackgroundFile;
            _preferences.BackgroundFile = name;
            try { _preferencesStore.Save(_preferences); }
            catch { _preferences.BackgroundFile = previous; DeleteCachedBackground(name); throw; }
            DeleteCachedBackground(previous);
            LoadBackground();
            ApplyAppearance();
        }
        catch (Exception ex) { ShowError(ex, UiText.Choose("背景图片设置失败", "Could not set background image")); }
        finally { SetBusy(false); }
    }

    private void RemoveBackground_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var previous = _preferences.BackgroundFile;
        _preferences.BackgroundFile = null;
        if (!SaveAppearance()) { _preferences.BackgroundFile = previous; return; }
        LoadBackground();
        ApplyAppearance();
        DeleteCachedBackground(previous);
    }

    private void BackgroundOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_appearanceReady || _applyingAppearance || _busy) return;
        _preferences.BackgroundOpacity = e.NewValue;
        BackdropImage.Opacity = e.NewValue;
        SaveAppearance();
    }

    private void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var previous = _preferences.BackgroundFile;
        _preferences = new();
        _applyingAppearance = true;
        LanguageBox.SelectedIndex = ThemeBox.SelectedIndex = 0;
        ZoomBox.SelectedIndex = 2;
        BackgroundOpacitySlider.Value = .18;
        _applyingAppearance = false;
        LoadBackground();
        ApplyAppearance();
        if (SaveAppearance()) DeleteCachedBackground(previous);
    }

    private void DeleteCachedBackground(string? name)
    {
        if (name is null || name == _preferences.BackgroundFile) return;
        try
        {
            var path = _preferencesStore.BackgroundPath(name);
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
        catch (Exception ex) { DiagnosticLog.Write("Remove app-owned background cache", ex); }
    }
}
