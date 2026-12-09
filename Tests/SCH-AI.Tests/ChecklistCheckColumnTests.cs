using ClosedXML.Excel;
using SchAi.Core.Models;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class ChecklistCheckColumnTests
{
    [Theory]
    [InlineData(".xlsx", ".xlsx")]
    [InlineData(".xlsx", ".xls")]
    [InlineData(".xls", ".xlsx")]
    [InlineData(".xls", ".xls")]
    public void CheckColumn_OnlyPassIsOkAndApprovalIsUntouched(string inputExtension, string outputExtension)
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-check-column-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "template" + inputExtension);
            var output = Path.Combine(root, "report" + outputExtension);
            var statuses = Enum.GetValues<CheckStatus>();
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("check_list");
                sheet.Cell("G3").Value = "Check";
                sheet.Cell("H3").Value = "Approved";
                for (var i = 0; i < statuses.Length; i++)
                {
                    sheet.Cell(i + 4, 2).Value = i + 1;
                    sheet.Cell(i + 4, 4).Value = $"Test requirement {i + 1}";
                    sheet.Cell(i + 4, 7).Value = "OK";
                    sheet.Cell(i + 4, 7).Style.Fill.BackgroundColor = XLColor.LightGreen;
                    sheet.Cell(i + 4, 8).Value = $"human approval {i + 1}";
                }
                ChecklistWorkbook.Save(workbook, input);
            }
            var before = File.ReadAllBytes(input);
            var template = new ChecklistTemplateReader().Read(input);
            // Exercise the writer's full state mapping, not synthetic engine approval.
            var run = new ChecklistRunResult
            {
                Items = template.Items.Select((item, i) => new ChecklistResult
                {
                    Item = item, Status = statuses[i], RuleId = "TEST", Note = "State mapping test only"
                }).ToList()
            };
            new ChecklistReportWriter().Write(input, output, "test", "reviewer", new DesignModel(), new AnalysisResult(), run);
            using var result = ChecklistWorkbook.Open(output);
            var checks = result.Worksheet("check_list");
            for (var i = 0; i < statuses.Length; i++)
            {
                Assert.Equal(statuses[i] == CheckStatus.Pass ? "OK" : "", checks.Cell(i + 4, 7).GetString());
                Assert.Equal($"human approval {i + 1}", checks.Cell(i + 4, 8).GetString());
            }
            Assert.Equal("Check", checks.Cell("G3").GetString());
            Assert.Equal("Approved", checks.Cell("H3").GetString());
            Assert.Equal(before, File.ReadAllBytes(input));
            Assert.Contains(result.Worksheet("SCH-AI Summary").CellsUsed(), cell => cell.GetString().Contains("G Check: 仅 Pass 填 OK"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void ExistingLegacyPass_ProducesCheckOkWithoutChangingEngineRules()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-legacy-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = ChecklistRevA13Tests.TemplatePath(ChecklistProfiles.LegacyFileName);
            var template = new ChecklistTemplateReader().Read(input);
            var design = new DesignModel
            {
                Components = { new ComponentModel { RefDes = "U1" } },
                Pins = { new PinModel { RefDes = "U1" } }, Nets = { new NetModel { Name = "SIG" } }
            };
            var analysis = new AnalysisResult();
            var run = new ChecklistEvaluator().Evaluate(design, analysis, template, input);
            var pass = Assert.Single(run.Items, r => r.Item.Number == 1);
            Assert.Equal(CheckStatus.Pass, pass.Status);
            var output = Path.Combine(root, "report.xlsx");
            new ChecklistReportWriter().Write(input, output, "test", "reviewer", design, analysis, run);
            using var workbook = ChecklistWorkbook.Open(output);
            Assert.Equal("OK", workbook.Worksheet(template.WorksheetName).Cell(pass.Item.Row, 7).GetString());
        }
        finally { Directory.Delete(root, true); }
    }
}
