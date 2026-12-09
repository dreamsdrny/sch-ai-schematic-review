using ClosedXML.Excel;
using SchAi.Core.Models;

namespace SchAi.Reports.Checklist;

public static class ImpedanceSheetWriter
{
    public static void Write(XLWorkbook workbook, HighSpeedReport report)
    {
        const string name = "SCH-AI Impedance";
        if (workbook.Worksheets.Any(w => w.Name == name)) workbook.Worksheets.Delete(name);
        var sheet = workbook.Worksheets.Add(name);
        sheet.Cell(1, 1).Value = "原理图阻抗/设计速率核对：Match 仅表示标注匹配参考规则，不证明器件能力、SI 仿真或 PCB 实测通过。";
        ReportText.Set(sheet.Cell(2, 1), "规则来源: " + report.RuleSource);
        sheet.Cell(3, 1).Value = "Match=图纸标注匹配；Conflict=标注冲突；MissingAnnotation=未找到标注；Unknown=条件/证据不足；NotRequired=当前规则不要求。";
        var headers = new[] { "Net", "Net ID", "Pages", "Interface", "Topology", "Rated/protocol hint (not actual)",
            "Drawing impedance", "Annotation source", "Expected impedance", "Impedance check", "Signal Mbps",
            "Signal MHz", "Rate check", "Rule ID", "Conditions/reference", "Evidence" };
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(4, column + 1).Value = headers[column];
            sheet.Cell(4, column + 1).Style.Font.Bold = true;
        }
        var row = 5;
        foreach (var net in report.Nets)
        {
            var values = new[] { net.Net, net.NetId, string.Join(";", net.Pages), net.SignalClass, net.Topology, net.RateHint,
                net.AnnotatedImpedance, net.AnnotationSource, net.ExpectedImpedance, net.ImpedanceCheck,
                net.SignalRateMbps?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                net.SignalClockMhz?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                net.RateCheck, net.CheckRule, net.CheckConditions, net.CheckEvidence };
            for (var col = 0; col < values.Length; col++) ReportText.Set(sheet.Cell(row, col + 1), values[col]);
            sheet.Cell(row, 10).Style.Fill.BackgroundColor = net.ImpedanceCheck == "Conflict" ? XLColor.LightPink :
                net.ImpedanceCheck == "Match" ? XLColor.LightGreen : XLColor.LightYellow;
            row++;
        }
        sheet.Range(4, 1, Math.Max(4, row - 1), headers.Length).Style.Alignment.WrapText = true;
        sheet.Range(4, 1, Math.Max(4, row - 1), headers.Length).SetAutoFilter();
        row += 2;
        sheet.Cell(row++, 1).Value = "未绑定/未确认的图纸阻抗及速率注释（不可自动套用全页网络）";
        foreach (var note in report.UnassignedAnnotations)
        {
            ReportText.Set(sheet.Cell(row, 1), note.Page);
            ReportText.Set(sheet.Cell(row, 2), note.Source);
            ReportText.Set(sheet.Cell(row, 3), note.Text);
            ReportText.Set(sheet.Cell(row, 4), note.Evidence);
            row++;
        }
        sheet.Columns(1, 14).Width = 22;
        sheet.Columns(15, 16).Width = 65;
        sheet.SheetView.FreezeRows(4);
    }
}
