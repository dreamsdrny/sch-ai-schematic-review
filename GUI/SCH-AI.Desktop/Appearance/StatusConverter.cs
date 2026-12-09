using System.Globalization;
using System.Windows.Data;
using SchAi.Core.Models;

namespace SchAi.Desktop.Appearance;

public sealed class StatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is CheckStatus status ? UiText.Status(status) : value is ChecklistItem item ? UiText.Grade(item) :
        value is string text ? text switch
        {
            "Match" => UiText.Choose("标注匹配（非实测）", "Annotation match (not measured)"),
            "Conflict" => UiText.Choose("标注冲突/超范围", "Conflict / out of range"),
            "MissingAnnotation" => UiText.Choose("未找到标注", "Missing annotation"),
            "Unknown" => UiText.Choose("条件/证据不足", "Insufficient conditions/evidence"),
            "NotRequired" => UiText.Choose("当前规则不要求", "Not required by current rules"),
            "Annotated" => UiText.Choose("已找到速率标注", "Rate annotation found"),
            _ => text
        } : value;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
