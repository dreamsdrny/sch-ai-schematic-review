using ClosedXML.Excel;
using SchAi.Core.Models;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class ImpedanceReportTests
{
    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".xls")]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void Report_ExportsAnnotationRequirementConditionsAndUnassignedNotes(string extension)
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-impedance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var template = ChecklistRevA13Tests.TemplatePath();
            var info = new ChecklistTemplateReader().Read(template);
            var design = new DesignModel();
            var analysis = new AnalysisResult();
            var checklist = new ChecklistEvaluator().Evaluate(design, analysis, info, template);
            var highspeed = new HighSpeedReport
            {
                RuleSource = "project-rules.json",
                Nets = { new HighSpeedNet { Net = "SERDES_P", NetId = "n1", AnnotatedImpedance = "80Ohm",
                    ExpectedImpedance = "80Ω ±10%", ImpedanceCheck = "Match", Topology = "Differential",
                    SignalRateMbps = 2000, RateCheck = "Annotated", CheckRule = "PROJECT-80",
                    CheckConditions = "Differential; 1–6Gbps; project datasheet", CheckEvidence = "drawing note page1" } },
                UnassignedAnnotations = { new SchematicAnnotation { Text = "100 Ohm differential impedance", Page = "P2", Source = "cadence-comment" } }
            };
            var output = Path.Combine(root, "report" + extension);
            new ChecklistReportWriter().Write(template, output, "p", "r", design, analysis, checklist, highSpeed: highspeed);
            using var result = ChecklistWorkbook.Open(output);
            var sheet = result.Worksheet("SCH-AI Impedance");
            Assert.Equal("80Ohm", sheet.Cell(5, 7).GetString());
            Assert.Equal("80Ω ±10%", sheet.Cell(5, 9).GetString());
            Assert.Equal("Match", sheet.Cell(5, 10).GetString());
            Assert.Contains(sheet.CellsUsed(), c => c.GetString() == "100 Ohm differential impedance");
            Assert.Contains("PCB 实测", sheet.Cell(1, 1).GetString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(3, "Unknown", "Conflict")]
    [InlineData(84, "Conflict", "Annotated")]
    public void A13_ConflictsAreWarningsNotChecklistPass(int number, string impedance, string rate)
    {
        var template = new ChecklistTemplateInfo { ProfileId = ChecklistProfiles.RevA13,
            Items = { new ChecklistItem { Row = number + 3, Number = number, Content = "test requirement" } } };
        var design = new DesignModel { Components = { new ComponentModel() }, Pins = { new PinModel() }, Nets = { new NetModel() } };
        var highspeed = new HighSpeedReport { Nets = { new HighSpeedNet { Net = "N1", IsHighSpeed = true,
            ImpedanceCheck = impedance, RateCheck = rate, AnnotatedImpedance = "80Ohm", ExpectedImpedance = "100Ω" } } };
        var result = new ChecklistEvaluator().Evaluate(design, new AnalysisResult(), template, "template.xlsx", highSpeed: highspeed);
        Assert.Equal(CheckStatus.Warning, result.Items[0].Status);
        Assert.Equal(0, result.Summary.Pass);
        Assert.Contains("80Ohm", number == 84 ? result.Items[0].Evidence : highspeed.Nets[0].AnnotatedImpedance);
    }
}
