using ClosedXML.Excel;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using SchAi.Core.Models;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class ChecklistFormatTests
{
    [Theory]
    [InlineData(".xls", ".xlsx")]
    [InlineData(".xls", ".xls")]
    [InlineData(".xlsx", ".xls")]
    [InlineData(".xltx", ".xlsx")]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void TemplateFormats_ReadAndFillAll102Items(string inputExtension, string outputExtension)
    {
        var dir = Path.Combine(Path.GetTempPath(), "schai-formats-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "input" + inputExtension);
        var output = Path.Combine(dir, "filled" + outputExtension);
        try
        {
            using (var workbook = new XLWorkbook(ChecklistRevA13Tests.TemplatePath()))
            {
                var sheet = workbook.Worksheet("check list");
                sheet.Cell("G4").Value = "人工检查";
                sheet.Cell("H4").Value = "人工批准";
                workbook.Worksheet("summary").Cell("E20").FormulaA1 = "1+2";
                if (inputExtension == ".xls") ChecklistWorkbook.Save(workbook, input);
                else if (inputExtension == ".xltx") workbook.SaveAs(input, true, true);
                else workbook.SaveAs(input);
            }
            var before = File.ReadAllBytes(input);
            var template = new ChecklistTemplateReader().Read(input);
            Assert.Equal(ChecklistProfiles.RevA13, template.ProfileId);
            Assert.Equal(102, template.Items.Count);
            var design = new DesignModel
            {
                DesignId = "formats", Name = "test",
                Components = { new ComponentModel { RefDes = "U1" } },
                Pins = { new PinModel { RefDes = "U1" } },
                Nets = { new NetModel { Name = "SIG" } }
            };
            var analysis = new AnalysisResult();
            var result = new ChecklistEvaluator().Evaluate(design, analysis, template, input);
            var returned = new ChecklistReportWriter().Write(input, output, "项目名称", "张三", design, analysis, result);
            Assert.Equal(output, returned);
            using var filled = ChecklistWorkbook.Open(output);
            var checks = filled.Worksheet("check list");
            Assert.Equal("项目名称", checks.Cell("C1").GetString());
            Assert.Equal("张三", checks.Cell("C2").GetString());
            Assert.Equal("", checks.Cell("E4").GetString());
            Assert.Contains("DRC", checks.Cell("F4").GetString());
            Assert.Equal("", checks.Cell("G4").GetString());
            Assert.All(result.Items, item => Assert.Equal(item.Status == CheckStatus.Pass ? "OK" : "",
                checks.Cell(item.Item.Row, 7).GetString()));
            Assert.Equal("人工批准", checks.Cell("H4").GetString());
            Assert.Contains("OK,NG,NA", checks.Cell("E4").GetDataValidation().Value);
            Assert.Contains(checks.MergedRanges, r => r.RangeAddress.ToString() == "C1:D1");
            Assert.Equal("1+2", filled.Worksheet("summary").Cell("E20").FormulaA1);
            Assert.Equal(103, filled.Worksheet("SCH-AI Checklist").LastRowUsed()!.RowNumber());
            Assert.Equal(before, File.ReadAllBytes(input));
            if (outputExtension == ".xls")
            {
                using var stream = File.OpenRead(output);
                var actual = new HSSFWorkbook(stream);
                using var lifetime = new WorkbookLifetime(actual);
                Assert.Equal("项目名称", actual.GetSheet("check list").GetRow(0).GetCell(2).StringCellValue);
            }
        }
        finally
        {
            if (File.Exists(input)) File.Delete(input);
            if (File.Exists(output)) File.Delete(output);
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void Workbook_RejectsUnsupportedInputAndOutputFormats()
    {
        Assert.Throws<NotSupportedException>(() => ChecklistWorkbook.Open("example.csv"));
        using var book = new XLWorkbook();
        book.AddWorksheet("Sheet1");
        Assert.Throws<NotSupportedException>(() => ChecklistWorkbook.Save(book, "example.csv"));
    }

    [Fact]
    public void FailedLegacySavePreservesExistingOutput()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-atomic-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var output = Path.Combine(directory, "report.xls");
            var original = new byte[] { 1, 2, 3, 4 };
            File.WriteAllBytes(output, original);
            using var workbook = new XLWorkbook();
            workbook.AddWorksheet("too many rows").Cell(65537, 1).Value = "limit";
            Assert.Throws<InvalidDataException>(() => ChecklistWorkbook.Save(workbook, output));
            Assert.Equal(original, File.ReadAllBytes(output));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }
}
