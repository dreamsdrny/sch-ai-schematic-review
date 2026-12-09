using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace SchAi.Desktop.Appearance;

public static class Presentation
{
    private sealed class Strings { public Dictionary<DependencyProperty, string> Values { get; } = new(); }
    private static readonly ConditionalWeakTable<DependencyObject, Strings> Original = new();

    public static void Refresh(Window window)
    {
        foreach (var element in Walk(window))
        {
            // Do not translate user-entered data/evidence in TextBoxes or bound cells.
            Localize(element, TextBlock.TextProperty);
            Localize(element, ContentControl.ContentProperty);
            Localize(element, HeaderedContentControl.HeaderProperty);
            Localize(element, HeaderedItemsControl.HeaderProperty);
            Localize(element, FrameworkElement.ToolTipProperty);
            if (element is Window) Localize(element, Window.TitleProperty);
            if (element is DataGrid grid)
                foreach (var column in grid.Columns) Localize(column, DataGridColumn.HeaderProperty);
            ThemeLocalBrushes(element);
        }
    }

    private static void Localize(DependencyObject element, DependencyProperty property)
    {
        var headerProperty = property == HeaderedItemsControl.HeaderProperty && element is HeaderedItemsControl ||
                             property == HeaderedContentControl.HeaderProperty && element is HeaderedContentControl;
        if (!headerProperty && !property.OwnerType.IsAssignableFrom(element.GetType()) &&
            !(property == FrameworkElement.ToolTipProperty && element is FrameworkElement)) return;
        if (BindingOperations.IsDataBound(element, property)) return;
        var strings = Original.GetValue(element, _ => new Strings()).Values;
        if (!strings.TryGetValue(property, out var original))
        {
            if (element.GetValue(property) is not string text || !UiText.Catalog.ContainsKey(text)) return;
            strings[property] = original = text;
        }
        element.SetCurrentValue(property, UiText.Get(original));
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        var children = LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>();
        if (root is ItemsControl items) children = children.Concat(items.Items.OfType<DependencyObject>());
        foreach (var child in children.Distinct())
            foreach (var item in Walk(child)) yield return item;
        // Menu/context menu contents are not necessarily connected to the window logical tree.
        if (root is FrameworkElement { ContextMenu: { } menu })
            foreach (var item in Walk(menu)) yield return item;
    }

    private static void ThemeLocalBrushes(DependencyObject element)
    {
        var properties = new List<DependencyProperty>();
        if (element is Control) properties.AddRange([Control.BackgroundProperty, Control.ForegroundProperty, Control.BorderBrushProperty]);
        if (element is TextBlock) properties.Add(TextBlock.ForegroundProperty);
        if (element is Border) properties.AddRange([Border.BackgroundProperty, Border.BorderBrushProperty]);
        if (element is Panel) properties.Add(Panel.BackgroundProperty);
        if (element is DataGrid) properties.Add(DataGrid.AlternatingRowBackgroundProperty);
        foreach (var property in properties)
        {
            if (element.ReadLocalValue(property) is not SolidColorBrush brush) continue;
            var key = brush.Color.ToString().ToUpperInvariant() switch
            {
                "#FFFFFFFF" when property == Control.BackgroundProperty || property == Border.BackgroundProperty => "SurfaceBrush",
                "#FF334155" or "#FF374151" => "TextBrush",
                "#FF475569" or "#FF64748B" or "#FF6B7280" => "MutedBrush",
                "#FFE2E8F0" or "#FFCBD5E1" or "#FFD1D5DB" => "BorderBrush",
                "#FFF9FAFB" => "AlternateBrush",
                _ => null
            };
            if (key is null) continue;
            if (element is FrameworkElement framework) framework.SetResourceReference(property, key);
        }
    }

    public static void SetTheme(string theme, bool background)
    {
        var dark = theme == "Dark";
        var colors = new Dictionary<string, string>
        {
            ["WindowBrush"] = dark ? "#0D1422" : "#F1F5F9",
            ["SurfaceBrush"] = dark ? "#182235" : "#FFFFFF",
            ["FieldBrush"] = dark ? "#101A2C" : "#FFFFFF",
            ["TextBrush"] = dark ? "#E5EDF7" : "#243449",
            ["MutedBrush"] = dark ? "#A9BAD1" : "#52657D",
            ["BorderBrush"] = dark ? "#3A4C66" : "#CBD5E1",
            ["NavigationBrush"] = dark ? "#162034" : "#E2E8F0",
            ["HoverBrush"] = dark ? "#2C405D" : "#DCE7F5",
            ["AlternateBrush"] = dark ? "#1D2B40" : "#F5F8FC",
            ["HeaderBrush"] = dark ? "#25354D" : "#E7EEF7",
            ["AccentBrush"] = "#2563EB",
            ["AccentTextBrush"] = "#FFFFFF",
            ["ToolbarBrush"] = dark ? "#101827" : "#EDF3FA"
        };
        foreach (var (key, value) in colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            if (background && key is "SurfaceBrush" or "NavigationBrush" or "ToolbarBrush") brush.Opacity = .82;
            brush.Freeze();
            System.Windows.Application.Current.Resources[key] = brush;
        }
    }
}
