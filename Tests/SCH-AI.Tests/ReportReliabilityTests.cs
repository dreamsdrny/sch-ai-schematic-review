using ClosedXML.Excel;
using SchAi.Application;
using SchAi.Core.Models;
using SchAi.Data.Storage;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class ReportReliabilityTests
{
    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".xls")]
    public void LongTextIsMarkedAndSavedAsTextNotFormula(string extension)
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "report" + extension);
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("Sheet1");
                ReportText.Set(sheet.Cell("A1"), new string('中', 40000));
                ReportText.Set(sheet.Cell("A2"), "=HYPERLINK(\"https://example.invalid\")");
                ChecklistWorkbook.Save(workbook, path);
            }
            using var saved = ChecklistWorkbook.Open(path);
            Assert.True(saved.Worksheet(1).Cell("A1").GetString().Length <= ReportText.CellLimit);
            Assert.Contains("已截断", saved.Worksheet(1).Cell("A1").GetString());
            Assert.False(saved.Worksheet(1).Cell("A2").HasFormula);
            Assert.StartsWith("=HYPERLINK", saved.Worksheet(1).Cell("A2").GetString());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public async Task ReExportLeavesOriginalRunJsonUntouchedAndCreatesIndependentRecord()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var original = Path.Combine(directory, "checklist-results.json");
            var initial = new ChecklistRunResult { ReportPath = "original-report.xlsx" };
            JsonFileStore.Write(original, initial);
            var before = File.ReadAllBytes(original);
            var design = new DesignModel { DesignId = "test", Name = "test" };
            var run = new DesignRunInfo { ChecksDirectory = directory };
            var path = Path.Combine(directory, "export.xlsx");
            await ReportExportService.ExportAsync(ChecklistRevA13Tests.TemplatePath(), path, "p", "r", design,
                new AnalysisResult(), run, null, null);
            Assert.Equal(before, File.ReadAllBytes(original));
            var record = Assert.Single(Directory.GetFiles(directory, "checklist-export-*.json"));
            Assert.Equal(path, JsonFileStore.Read<ChecklistRunResult>(record)!.ReportPath);
            await Assert.ThrowsAsync<InvalidOperationException>(() => ReportExportService.ExportAsync(
                ChecklistRevA13Tests.TemplatePath(), path, "p", "r", design, new AnalysisResult(), run, null, null));
            var originalPath = Path.Combine(directory, "original-report.xlsx");
            JsonFileStore.Write(original, new ChecklistRunResult { ReportPath = originalPath });
            await Assert.ThrowsAsync<InvalidOperationException>(() => ReportExportService.ExportAsync(
                ChecklistRevA13Tests.TemplatePath(), originalPath, "p", "r", design, new AnalysisResult(), run, null, null));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportExportService.ExportAsync(
                ChecklistRevA13Tests.TemplatePath(), path, "p", "r", design, new AnalysisResult(), run, null, null, cancelled.Token));
            Assert.Single(Directory.GetFiles(directory, "checklist-export-*.json"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void CancelledSavePreservesExistingTarget()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "report.xlsx");
            var before = new byte[] { 1, 2, 3 };
            File.WriteAllBytes(path, before);
            using var workbook = new XLWorkbook();
            workbook.AddWorksheet("sheet");
            using var token = new CancellationTokenSource();
            token.Cancel();
            Assert.Throws<OperationCanceledException>(() => ChecklistWorkbook.Save(workbook, path, token.Token));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }
}
