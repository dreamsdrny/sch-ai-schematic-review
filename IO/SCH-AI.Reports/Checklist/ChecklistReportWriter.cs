using ClosedXML.Excel;
using SchAi.Core.Models;

namespace SchAi.Reports.Checklist;

public sealed class ChecklistReportWriter
{
    public string Write(
        string templatePath,
        string outputPath,
        string projectName,
        string reviewMembers,
        DesignModel design,
        AnalysisResult analysis,
        ChecklistRunResult checklist,
        DesignFacts? facts = null,
        PdfReviewDocument? pdfReview = null,
        HighSpeedReport? highSpeed = null,
        CancellationToken cancellationToken = default)
    {
        facts ??= new DesignFacts();

        if (Path.GetFullPath(templatePath).Equals(Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("输出文件不能覆盖检查表模板，请另存为新的 .xlsx 或 .xls 文件。");
        }
        var template = new ChecklistTemplateReader().Read(templatePath);
        if (checklist.Items.Count != template.Items.Count ||
            checklist.Items.Select(result => result.Item.Row).Distinct().Count() != checklist.Items.Count ||
            checklist.Items.Any(result =>
                !template.Items.Any(item => item.Row == result.Item.Row && item.Number == result.Item.Number &&
                    item.Content == result.Item.Content)))
        {
            throw new InvalidDataException("检查结果与当前模板条目不一致，请重新生成检查表，避免填写错行。");
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var workbook = ChecklistWorkbook.Open(templatePath);
        var worksheet = workbook.Worksheet(template.WorksheetName);

        WriteHeader(worksheet, projectName, reviewMembers, design);

        foreach (var item in checklist.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = item.Item.Row;
            var statusCell = worksheet.Cell(row, 5);
            // Keep the template's OK/NG/NA validation. Unverified items must not retain prefilled OK.
            statusCell.Value = item.Status switch
            {
                CheckStatus.Pass => "OK",
                CheckStatus.Fail => "NG",
                CheckStatus.NotApplicable => "NA",
                _ => string.Empty
            };
            statusCell.Style.Font.Bold = true;
            statusCell.Style.Fill.BackgroundColor = StatusColor(item.Status);

            var noteCell = worksheet.Cell(row, 6);
            var existing = noteCell.GetString().Trim();
            // Replace generated segments only; do not accumulate previous runs' machine notes.
            existing = System.Text.RegularExpressions.Regex.Replace(existing,
                @"(?ms)^\[SCH-AI BEGIN\].*?^\[SCH-AI END\]\s*", string.Empty).Trim();
            var legacy = existing.IndexOf("[SCH-AI ", StringComparison.Ordinal);
            if (legacy >= 0)
            {
                // Legacy multi-line blocks had no terminator; preserve original separately.
                var archive = workbook.Worksheets.FirstOrDefault(w => w.Name == "SCH-AI Prior Notes") ?? workbook.AddWorksheet("SCH-AI Prior Notes");
                var archiveRow = (archive.LastRowUsed()?.RowNumber() ?? 0) + 1;
                archive.Cell(archiveRow, 1).Value = row;
                ReportText.Set(archive.Cell(archiveRow, 2), existing);
                existing = existing[..legacy].Trim();
            }
            var payload = ReportText.Fit(BuildNote(item));
            if (payload.Length > 30000) payload = payload[..30000] + "…（内容截断，完整记录见 JSON）";
            var note = $"[SCH-AI BEGIN]\n[SCH-AI {item.RuleId} | {StatusText(item.Status)}] " + payload + "\n[SCH-AI END]";
            if (!string.IsNullOrWhiteSpace(note))
            {
                if (string.IsNullOrWhiteSpace(existing) ||
                    string.Equals(existing, "NA", StringComparison.OrdinalIgnoreCase))
                {
                    ReportText.Set(noteCell, note);
                }
                else
                {
                    ReportText.Set(noteCell, existing + Environment.NewLine + note);
                }
            }

            noteCell.Style.Alignment.WrapText = true;
            // Check is a verified-result mark, not an execution mark or approval signature.
            // Clear template marks on unresolved/failed/NA items to prevent stale OK.
            var checkCell = worksheet.Cell(row, 7);
            checkCell.Value = item.Status == CheckStatus.Pass ? "OK" : string.Empty;
            checkCell.Style.Font.Bold = item.Status == CheckStatus.Pass;
            checkCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            checkCell.Style.Fill.BackgroundColor = item.Status == CheckStatus.Pass
                ? XLColor.LightGreen : XLColor.NoColor;
            // H (Approved) remains untouched: approval must be supplied by a human.
        }

        AddSummarySheet(workbook, projectName, reviewMembers, design, analysis, checklist, facts);
        AddChecklistSheet(workbook, checklist);
        FactsSheetWriter.Write(workbook, facts);
        if (highSpeed is not null) ImpedanceSheetWriter.Write(workbook, highSpeed);
        if (design.SourceKind.Equals("Pdf", StringComparison.OrdinalIgnoreCase) && pdfReview is not null)
            AddPdfReviewSheet(workbook, pdfReview);

        worksheet.Column(5).Width = Math.Max(worksheet.Column(5).Width, 18);
        worksheet.Column(6).Width = Math.Max(worksheet.Column(6).Width, 45);
        worksheet.Column(7).Width = Math.Max(worksheet.Column(7).Width, 26);
        worksheet.Column(8).Width = Math.Max(worksheet.Column(8).Width, 24);

        ChecklistWorkbook.Save(workbook, outputPath, cancellationToken);
        return outputPath;
    }

    private static void WriteHeader(
        IXLWorksheet worksheet,
        string projectName,
        string reviewMembers,
        DesignModel design)
    {
        var project = string.IsNullOrWhiteSpace(projectName) ? design.Name : projectName;
        ReportText.Set(worksheet.Cell(1, 3), project); // C1
        ReportText.Set(worksheet.Cell(2, 3), reviewMembers); // C2
        worksheet.Cell(2, 6).Value = DateTime.Now.ToString("yyyy-MM-dd"); // F2 评审日期 Review date
    }

    private static string BuildNote(ChecklistResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Evidence))
        {
            return result.Note + " 证据: " + result.Evidence;
        }

        return result.Note;
    }

    private static void AddSummarySheet(
        XLWorkbook workbook,
        string projectName,
        string reviewMembers,
        DesignModel design,
        AnalysisResult analysis,
        ChecklistRunResult checklist,
        DesignFacts facts)
    {
        if (workbook.Worksheets.Any(ws => ws.Name == "SCH-AI Summary"))
        {
            workbook.Worksheets.Delete("SCH-AI Summary");
        }

        var sheet = workbook.Worksheets.Add("SCH-AI Summary");
        sheet.Cell(1, 1).Value = "SCH-AI Schematic Analysis Summary";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 16;

        var rows = new (string Label, string Value)[]
        {
            ("Project", projectName),
            ("Design", design.Name),
            ("Design ID", design.DesignId),
            ("Source file", design.SourceFile),
            ("Source hash", design.SourceHash),
            ("Source kind", design.SourceKind),
            ("Extraction confidence", design.ExtractionConfidence),
            ("Human reviewed", design.HumanReviewed.ToString()),
            ("Pending PDF candidates", design.PendingReviewCount.ToString()),
            ("PDF reviewer", design.Reviewer),
            ("PDF reviewed at", design.ReviewedUtc?.ToString("O") ?? string.Empty),
            ("Cadence version", design.CadenceVersion),
            ("Generated at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
            ("Review members", reviewMembers),
            ("Template profile", checklist.TemplateProfile),
            ("Engine version", checklist.EngineVersion),
            ("Result convention", "E: OK=验证通过; NG=明确不通过; NA=已确认不适用; 空白=待复核/数据不足/人工检查。G Check: 仅 Pass 填 OK，其余留空（不表示已批准）。H Approved 由人工签核。"),
            ("Pages", design.Summary.PageCount.ToString()),
            ("Components", design.Summary.ComponentCount.ToString()),
            ("Pins", design.Summary.PinCount.ToString()),
            ("Nets", design.Summary.NetCount.ToString()),
            ("ICs", design.Summary.IcCount.ToString()),
            ("Single-pin nets", design.Summary.SinglePinNetCount.ToString()),
            ("Unconnected pins", design.Summary.UnconnectedPinCount.ToString()),
            ("Power rails", facts.PowerRails.Count.ToString()),
            ("Connectors", facts.Connectors.Count.ToString()),
            ("Clocks", facts.Clocks.Count.ToString()),
            ("Protection devices", facts.Protection.Count.ToString()),
            ("Reset nets", facts.Resets.Count.ToString()),
            ("JTAG pins", facts.JtagPins.Count.ToString()),
            ("Test points", facts.TestPoints.Count.ToString()),
            ("Differential pairs", facts.DifferentialPairs.Count.ToString()),
            ("Checklist total", checklist.Summary.Total.ToString()),
            ("Pass", checklist.Summary.Pass.ToString()),
            ("Fail", checklist.Summary.Fail.ToString()),
            ("Warning", checklist.Summary.Warning.ToString()),
            ("Review", checklist.Summary.Review.ToString()),
            ("Not applicable", checklist.Summary.NotApplicable.ToString()),
            ("Unknown", checklist.Summary.Unknown.ToString()),
            ("Manual", checklist.Summary.Manual.ToString())
        };

        var row = 3;
        foreach (var (label, value) in rows)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            ReportText.Set(sheet.Cell(row, 2), value);
            row++;
        }

        row++;
        sheet.Cell(row, 1).Value = $"Findings（显示前 {Math.Min(500, analysis.Findings.Count)} / 共 {analysis.Findings.Count} 条；完整内容见 analysis.json）";
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 14;
        row++;

        var headers = new[] { "Rule", "Status", "Severity", "Title", "Message", "Evidence", "Page" };
        for (var column = 0; column < headers.Length; column++)
        {
            sheet.Cell(row, column + 1).Value = headers[column];
            sheet.Cell(row, column + 1).Style.Font.Bold = true;
        }
        row++;

        foreach (var finding in analysis.Findings.Take(500))
        {
            ReportText.Set(sheet.Cell(row, 1), finding.RuleId);
            sheet.Cell(row, 2).Value = finding.Status.ToString();
            sheet.Cell(row, 3).Value = finding.Severity.ToString();
            ReportText.Set(sheet.Cell(row, 4), finding.Title);
            ReportText.Set(sheet.Cell(row, 5), finding.Message);
            ReportText.Set(sheet.Cell(row, 6), finding.Evidence);
            ReportText.Set(sheet.Cell(row, 7), finding.Page);
            row++;
        }

        sheet.Column(1).Width = 26;
        sheet.Column(2).Width = 42;
        sheet.Column(3).Width = 14;
        sheet.Column(4).Width = 26;
        sheet.Column(5).Width = 60;
        sheet.Column(6).Width = 80;
        sheet.Column(7).Width = 24;
    }

    private static void AddChecklistSheet(XLWorkbook workbook, ChecklistRunResult checklist)
    {
        const string name = "SCH-AI Checklist";
        if (workbook.Worksheets.Any(ws => ws.Name == name)) workbook.Worksheets.Delete(name);
        var sheet = workbook.Worksheets.Add(name);
        var headers = new[] { "No.", "Template row", "Category", "Grade", "Requirement", "Status", "Rule", "Note", "Evidence" };
        for (var col = 0; col < headers.Length; col++)
        {
            sheet.Cell(1, col + 1).Value = headers[col];
            sheet.Cell(1, col + 1).Style.Font.Bold = true;
            sheet.Cell(1, col + 1).Style.Fill.BackgroundColor = XLColor.LightGray;
        }
        var row = 2;
        foreach (var result in checklist.Items)
        {
            sheet.Cell(row, 1).Value = result.Item.Number;
            sheet.Cell(row, 2).Value = result.Item.Row;
            ReportText.Set(sheet.Cell(row, 3), result.Item.Category);
            ReportText.Set(sheet.Cell(row, 4), result.Item.Grade);
            ReportText.Set(sheet.Cell(row, 5), result.Item.Content);
            sheet.Cell(row, 6).Value = StatusText(result.Status);
            sheet.Cell(row, 6).Style.Fill.BackgroundColor = StatusColor(result.Status);
            ReportText.Set(sheet.Cell(row, 7), result.RuleId);
            ReportText.Set(sheet.Cell(row, 8), result.Note);
            ReportText.Set(sheet.Cell(row, 9), result.Evidence);
            row++;
        }
        sheet.Columns(1, 2).Width = 12;
        sheet.Columns(3, 4).Width = 22;
        sheet.Column(5).Width = 65;
        sheet.Column(6).Width = 24;
        sheet.Column(7).Width = 22;
        sheet.Columns(8, 9).Width = 70;
        sheet.Range(1, 1, row - 1, 9).Style.Alignment.WrapText = true;
        sheet.Range(1, 1, row - 1, 9).SetAutoFilter();
        sheet.SheetView.FreezeRows(1);
    }

    private static void AddPdfReviewSheet(XLWorkbook workbook, PdfReviewDocument review)
    {
        const string name = "SCH-AI PDF Review";
        if (workbook.Worksheets.Any(ws => ws.Name == name)) workbook.Worksheets.Delete(name);
        var sheet = workbook.Worksheets.Add(name);
        sheet.Cell(1, 1).Value = "PDF 人工确认记录：仅 Accepted 参与局部网表；不是原生完整网表。最多显示 5000 项，完整记录见工作区 pdf-review.json。";
        ReportText.Set(sheet.Cell(2, 1), $"Reviewer: {review.Reviewer} | Reviewed UTC: {review.ReviewedUtc:O} | Source SHA256: {review.SourceHash}");
        var headers = new[] { "ID", "Page", "Kind", "Decision", "Confidence", "RefDes", "Value", "Pin", "Pin name", "Net name", "Component/start ID", "Target ID", "X", "Y", "X2", "Y2", "Reason" };
        for (var col = 0; col < headers.Length; col++)
        {
            sheet.Cell(4, col + 1).Value = headers[col];
            sheet.Cell(4, col + 1).Style.Font.Bold = true;
        }
        var row = 5;
        foreach (var item in review.Candidates.Take(5000))
        {
            var values = new[] { item.Id, item.Page.ToString(), item.Kind, item.Decision, item.Confidence,
                item.RefDes, item.Value, item.PinNumber, item.PinName, item.NetName, item.ComponentId, item.TargetId,
                item.X.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Y.ToString(System.Globalization.CultureInfo.InvariantCulture),
                item.X2.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Y2.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Reason };
            for (var col = 0; col < values.Length; col++) ReportText.Set(sheet.Cell(row, col + 1), values[col]);
            row++;
        }
        sheet.Columns(1, 16).Width = 20;
        sheet.Column(17).Width = 65;
        sheet.Range(4, 1, Math.Max(4, row - 1), 17).Style.Alignment.WrapText = true;
        sheet.SheetView.FreezeRows(4);
    }

    private static string StatusText(CheckStatus status) => status switch
    {
        CheckStatus.Pass => "Pass 通过",
        CheckStatus.Fail => "Fail 不通过",
        CheckStatus.Warning => "Warning 警告",
        CheckStatus.Review => "Review 需复核",
        CheckStatus.NotApplicable => "NA 不适用",
        CheckStatus.Manual => "Manual 人工",
        _ => "Unknown 数据不足"
    };

    private static XLColor StatusColor(CheckStatus status) => status switch
    {
        CheckStatus.Pass => XLColor.LightGreen,
        CheckStatus.Fail => XLColor.LightPink,
        CheckStatus.Warning => XLColor.LightSalmon,
        CheckStatus.Review => XLColor.LightYellow,
        CheckStatus.NotApplicable => XLColor.LightGray,
        CheckStatus.Manual => XLColor.LightBlue,
        _ => XLColor.Gainsboro
    };
}
