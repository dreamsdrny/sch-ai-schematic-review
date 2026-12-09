using System.Windows;
using System.Windows.Controls;
using SchAi.Core.Models;
using SchAi.Desktop.Appearance;

namespace SchAi.Desktop;

public partial class MainWindow
{
    private void ChecklistGrid_SizeChanged(object sender, SizeChangedEventArgs e) => FitChecklistColumns();

    private void FitChecklistColumns()
    {
        if (ChecklistGrid?.Columns.Count != 5 || ChecklistGrid.ActualWidth < 100) return;
        // Pixel widths avoid star columns being measured as infinity inside nested scrolling.
        var available = Math.Max(430, ChecklistGrid.ActualWidth - 24);
        var number = 40d;
        var category = Math.Clamp(available * .18, 85, 150);
        var grade = UiText.English ? 100d : 60d;
        var status = UiText.English ? 150d : 112d;
        var requirement = Math.Max(120, available - number - category - grade - status);
        var widths = new[] { number, category, grade, requirement, status };
        for (var i = 0; i < widths.Length; i++)
            if (Math.Abs(ChecklistGrid.Columns[i].ActualWidth - widths[i]) > .5)
                ChecklistGrid.Columns[i].Width = new DataGridLength(widths[i]);
    }
    private void ChecklistFilter_Changed(object sender, RoutedEventArgs e) => ApplyChecklistFilter();

    private void ChecklistGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChecklistDetailBox is null) return;
        ChecklistDetailBox.Text = ChecklistGrid.SelectedItem is ChecklistResult result
            ? $"{UiText.Choose("第", "Item")} {result.Item.Number} · {result.Item.Category} · {UiText.Status(result.Status)}\n" +
              $"{UiText.Choose("检查要求", "Requirement")}: {result.Item.DisplayContent}\n{UiText.Choose("填写说明", "Note")}: {result.Note}\n{UiText.Choose("原理图证据", "Schematic evidence")}: {result.Evidence}"
            : UiText.Choose("选择上方条目可查看完整检查要求、填写说明及证据。", "Select an item to see its full requirement, note and evidence.");
    }

    private void ApplyChecklistFilter()
    {
        if (ChecklistGrid is null || ChecklistSearchBox is null || ChecklistOnlyPending is null) return;
        IEnumerable<ChecklistResult> items = _checklist?.Items ?? _templatePreview?.Items.Select(i => new ChecklistResult
        {
            Item = i, Status = CheckStatus.Unknown, Note = UiText.Choose("等待原理图资料提取后填写", "Waiting for schematic extraction")
        }).ToList() ?? new List<ChecklistResult>();
        var all = items.ToList();
        var query = ChecklistSearchBox.Text.Trim();
        var filtered = all.Where(r =>
            (ChecklistOnlyPending.IsChecked != true || r.Status is not (CheckStatus.Pass or CheckStatus.NotApplicable)) &&
            (string.IsNullOrWhiteSpace(query) || Contains(r.Item.Number.ToString(), query) || Contains(r.Item.Content, query) ||
                Contains(r.Item.Category, query) || Contains(r.Note, query) || Contains(r.Evidence, query))).ToList();
        ChecklistGrid.ItemsSource = filtered;
        FitChecklistColumns();
        ChecklistCountText.Text = UiText.Format("{0} / {1} 项", "{0} / {1} items", filtered.Count, all.Count);
        if (filtered.Count > 0) ChecklistGrid.SelectedIndex = 0;
    }
}
