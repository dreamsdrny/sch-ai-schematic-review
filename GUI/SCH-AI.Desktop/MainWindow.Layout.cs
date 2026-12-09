using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace SchAi.Desktop;

public partial class MainWindow
{
    public static readonly DependencyProperty ContentHeightProperty = DependencyProperty.Register(
        nameof(ContentHeight), typeof(double), typeof(MainWindow), new PropertyMetadata(440d));

    // A bounded content viewport preserves DataGrid virtualization. Small windows scroll the page
    // rather than collapsing fixed-height detail areas or hiding lower controls.
    public double ContentHeight
    {
        get => (double)GetValue(ContentHeightProperty);
        set => SetValue(ContentHeightProperty, value);
    }

    private void ContentFrame_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ContentHeight = Math.Max(440, e.NewSize.Height - 20);

    private void Zoom_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (UiScale is null || ZoomBox?.SelectedItem is not ComboBoxItem item) return;
        if (!double.TryParse(item.Tag?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)) return;
        UiScale.ScaleX = scale;
        UiScale.ScaleY = scale;
        if (_appearanceReady && !_applyingAppearance)
        {
            _preferences.Zoom = scale;
            SaveAppearance();
        }
    }

    private void Navigation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs || MainTabs.SelectedItem is not TabItem tab) return;
        Dispatcher.BeginInvoke(new Action(tab.BringIntoView));
    }
}
