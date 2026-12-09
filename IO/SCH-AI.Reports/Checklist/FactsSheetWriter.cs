using ClosedXML.Excel;
using SchAi.Core.Models;

namespace SchAi.Reports.Checklist;

public static class FactsSheetWriter
{
    public static void Write(XLWorkbook workbook, DesignFacts facts)
    {
        const string sheetName = "SCH-AI Facts";
        if (workbook.Worksheets.Any(ws => ws.Name == sheetName))
        {
            workbook.Worksheets.Delete(sheetName);
        }

        var sheet = workbook.Worksheets.Add(sheetName);
        var row = 1;

        row = WriteTable(
            sheet, row, "Power rails 电源树",
            new[] { "Net", "Voltage", "Source", "Load ICs", "Decoupling caps", "Page" },
            facts.PowerRails.Select(r => new[]
            {
                r.Net, r.Voltage, Join(r.SourceRefs), Join(r.LoadIcs), Join(r.DecouplingCaps), r.Page
            }));

        row = WriteTable(
            sheet, row, "Connectors 连接器",
            new[] { "RefDes", "Value", "Pins", "GND pins", "High-speed nets", "Unconnected pins", "Page" },
            facts.Connectors.Select(c => new[]
            {
                c.RefDes, c.Value, c.PinCount.ToString(), c.GndPins.ToString(),
                Join(c.HighSpeedNets), Join(c.UnconnectedPins), c.Page
            }));

        row = WriteTable(
            sheet, row, "Clocks 时钟",
            new[] { "RefDes", "Value", "Kind", "Output nets", "Load caps", "Target ICs", "Page" },
            facts.Clocks.Select(c => new[]
            {
                c.RefDes, c.Value, c.Kind, Join(c.OutputNets), Join(c.LoadCaps), Join(c.TargetRefs), c.Page
            }));

        row = WriteTable(
            sheet, row, "Protection 保护器件",
            new[] { "RefDes", "Value", "Part number", "Nets", "Page" },
            facts.Protection.Select(p => new[]
            {
                p.RefDes, p.Value, p.PartNumber, Join(p.Nets), p.Page
            }));

        row = WriteTable(
            sheet, row, "Reset nets 复位网络",
            new[] { "Net", "Receivers", "Pull-up", "Pull-down", "Series R", "Caps to GND", "Page" },
            facts.Resets.Select(r => new[]
            {
                r.Net, Join(r.Receivers), Join(r.PullUp), Join(r.PullDown),
                Join(r.SeriesResistors), Join(r.CapsToGnd), r.Page
            }));

        row = WriteTable(
            sheet, row, "JTAG pins",
            new[] { "RefDes", "Pin", "Pin name", "Net", "Pull", "Page" },
            facts.JtagPins.Select(p => new[]
            {
                p.RefDes, p.PinNumber, p.PinName, p.Net, p.Pull, p.Page
            }));

        row = WriteTable(
            sheet, row, "Test points 测试点",
            new[] { "RefDes", "Net", "Near GND TP", "Page" },
            facts.TestPoints.Select(t => new[] { t.RefDes, t.Net, t.NearGroundTp, t.Page }));

        row = WriteTable(
            sheet, row, "Differential pairs 差分对",
            new[] { "Base", "Positive", "Negative", "Page" },
            facts.DifferentialPairs.Select(p => new[] { p.Base, p.Positive, p.Negative, p.Page }));

        if (facts.DdrRefs.Count > 0)
        {
            row = WriteTable(
                sheet, row, "DDR devices",
                new[] { "RefDes" },
                facts.DdrRefs.Select(r => new[] { r }));
        }

        if (facts.EthernetRefs.Count > 0)
        {
            row = WriteTable(
                sheet, row, "PHY / Ethernet devices",
                new[] { "RefDes" },
                facts.EthernetRefs.Select(r => new[] { r }));
        }

        sheet.Columns(1, 8).AdjustToContents(1, Math.Min(row, 200));
        sheet.Column(1).Width = Math.Max(sheet.Column(1).Width, 18);
    }

    private static int WriteTable(
        IXLWorksheet sheet,
        int row,
        string title,
        string[] headers,
        IEnumerable<string[]> data)
    {
        sheet.Cell(row, 1).Value = title;
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 13;
        row++;

        for (var column = 0; column < headers.Length; column++)
        {
            var cell = sheet.Cell(row, column + 1);
            cell.Value = headers[column];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.LightGray;
        }
        row++;

        var count = 0;
        foreach (var values in data)
        {
            for (var column = 0; column < values.Length; column++)
            {
                ReportText.Set(sheet.Cell(row, column + 1), values[column]);
            }
            row++;
            count++;
        }

        if (count == 0)
        {
            sheet.Cell(row, 1).Value = "(none)";
            row++;
        }

        return row + 1;
    }

    private static string Join(IEnumerable<string> values)
    {
        var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        return list.Count == 0 ? string.Empty : string.Join(", ", list);
    }
}
