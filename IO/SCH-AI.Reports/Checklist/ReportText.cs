using ClosedXML.Excel;

namespace SchAi.Reports.Checklist;

public static class ReportText
{
    public const int CellLimit = 32767;
    public static string Fit(string? value)
    {
        value ??= string.Empty;
        if (value.Length <= CellLimit) return value;
        var marker = $"…（已截断；原始 {value.Length} 字符，完整内容见工作区 JSON）";
        var length = CellLimit - marker.Length;
        if (char.IsHighSurrogate(value[length - 1])) length--;
        return value[..length] + marker;
    }
    public static void Set(IXLCell cell, string? text) => cell.Value = Fit(text);
}
