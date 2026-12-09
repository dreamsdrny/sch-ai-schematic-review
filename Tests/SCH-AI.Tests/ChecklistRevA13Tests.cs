using ClosedXML.Excel;
using SchAi.Core.Models;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

[Trait("Category", "RequiresChecklistTemplate")]
public sealed class ChecklistRevA13Tests
{
    internal static string TemplatePath(string name = ChecklistProfiles.RevA13FileName)
    {
        return SchAi.Core.Services.ApplicationPaths.FindChecklistTemplate(name) ?? throw new FileNotFoundException(name);
    }

    private static DesignModel Design() => new()
    {
        DesignId = "test", Name = "test",
        Components = { new ComponentModel { RefDes = "U1", IsIc = true } },
        Pins = { new PinModel { RefDes = "U1", NetId = "SIG", NetName = "SIG" } },
        Nets = { new NetModel { Id = "SIG", Name = "SIG", DisplayName = "SIG" } }
    };

    private static ChecklistResult Evaluate(int number, DesignFacts? facts = null,
        DesignModel? design = null, HighSpeedReport? highSpeed = null)
    {
        var template = new ChecklistTemplateReader().Read(TemplatePath());
        template.Items = template.Items.Where(i => i.Number == number).ToList();
        return Assert.Single(new ChecklistEvaluator().Evaluate(design ?? Design(),
            new AnalysisResult(), template, TemplatePath(), facts, highSpeed).Items);
    }

    [Fact]
    public void Reader_RecognizesBothProfilesAndA13Has102Items()
    {
        var reader = new ChecklistTemplateReader();
        var a13 = reader.Read(TemplatePath());
        Assert.Equal(ChecklistProfiles.RevA13, a13.ProfileId);
        Assert.Equal(102, a13.Items.Count);
        Assert.Equal("复位信号 Reset Signal", a13.Items.Single(i => i.Number == 78).Category);
        Assert.Equal(ChecklistProfiles.Legacy, reader.Read(TemplatePath(ChecklistProfiles.LegacyFileName)).ProfileId);
    }

    [Fact]
    public void Profile_RejectsChangedRequirementsEvenWithSameItemCount()
    {
        var template = new ChecklistTemplateReader().Read(TemplatePath());
        template.Items[0].Content += " changed requirement";
        Assert.Equal(ChecklistProfiles.Unrecognized, ChecklistProfiles.Identify(template.Items));
        template.ProfileId = ChecklistProfiles.Unrecognized;
        var run = new ChecklistEvaluator().Evaluate(Design(), new AnalysisResult(), template, "custom.xlsx");
        Assert.All(run.Items, r => Assert.Equal(CheckStatus.Manual, r.Status));
    }

    [Fact]
    public void A13_DoesNotApplyOldNumberRulesToNewItems()
    {
        Assert.Contains("电源树", Evaluate(12).Note);
        Assert.Equal(CheckStatus.Manual, Evaluate(14).Status);
        Assert.Equal(CheckStatus.Manual, Evaluate(46).Status);
        Assert.Contains("仿真", Evaluate(84).Note);
        Assert.Equal(CheckStatus.Manual, Evaluate(102).Status);
        var jtag = Evaluate(98, new DesignFacts
        {
            JtagPins = { new FactJtagPin { RefDes = "U1", PinNumber = "10", PinName = "TDI" } }
        });
        Assert.Equal(CheckStatus.Warning, jtag.Status);
        Assert.Equal("CL-A13-098", jtag.RuleId);
    }

    [Fact]
    public void A13_AllItemsHaveNotesAndSummaryCountsBalance()
    {
        var template = new ChecklistTemplateReader().Read(TemplatePath());
        var result = new ChecklistEvaluator().Evaluate(Design(), new AnalysisResult(), template, TemplatePath());
        Assert.Equal(102, result.Items.Count);
        Assert.All(result.Items, r => Assert.False(string.IsNullOrWhiteSpace(r.Note)));
        Assert.Equal(0, result.Summary.Pass);
        Assert.Equal(0, result.Summary.NotApplicable);
        var s = result.Summary;
        Assert.Equal(s.Total, s.Pass + s.Fail + s.Warning + s.Review + s.Unknown + s.Manual + s.NotApplicable);
    }

    [Fact]
    public void A13_GridAndDrcItemDoesNotPassWithoutNativeEvidence()
    {
        Assert.Equal(CheckStatus.Review, Evaluate(1).Status);
        Assert.Contains("DRC", Evaluate(1).Note);
    }

    [Fact]
    public void EmptyModelCannotPassOrBeMarkedNotApplicable()
    {
        var template = new ChecklistTemplateReader().Read(TemplatePath(ChecklistProfiles.LegacyFileName));
        var result = new ChecklistEvaluator().Evaluate(new DesignModel(), new AnalysisResult(), template, "template.xlsx");
        Assert.DoesNotContain(result.Items, r => r.Status == CheckStatus.Pass || r.Status == CheckStatus.NotApplicable);
    }

    [Fact]
    public void Reset_OpenDrainRequiresPullUpNotJustPullDown()
    {
        var result = Evaluate(78, new DesignFacts
        {
            Resets = { new FactReset { Net = "RESET_N", PullDown = { "R1" } } }
        });
        Assert.Equal(CheckStatus.Warning, result.Status);
        Assert.Contains("RESET_N", result.Evidence);
    }

    [Fact]
    public void Reset_FanoutAnd10nFCapAreChecked()
    {
        var facts = new DesignFacts
        {
            Resets = { new FactReset { Net = "RESET_N", Receivers = { "U1", "U2", "U3", "U4", "U5" }, CapsToGnd = { "C1" } } }
        };
        Assert.Equal(CheckStatus.Warning, Evaluate(81, facts).Status);
        Assert.Equal(CheckStatus.Warning, Evaluate(82, facts).Status);
        var design = Design();
        design.Components.Add(new ComponentModel { RefDes = "C1", Value = "10nF" });
        Assert.Equal(CheckStatus.Review, Evaluate(82, facts, design).Status);
        design.Components.Last().Value = "103";
        Assert.Equal(CheckStatus.Review, Evaluate(82, facts, design).Status);
        design.Components.Last().Value = "104";
        Assert.Equal(CheckStatus.Warning, Evaluate(82, facts, design).Status);
    }

    [Theory]
    [InlineData("22R", CheckStatus.Review)]
    [InlineData("33", CheckStatus.Review)]
    [InlineData("0R", CheckStatus.Warning)]
    public void Rgmii_ChecksRequiredSeriesResistance(string value, CheckStatus expected)
    {
        var hs = new HighSpeedReport
        {
            Nets = { new HighSpeedNet { Net = "RGMII_TXD0", SignalClass = "RGMII", Terminations =
                { new HsTermination { RefDes = "R1", Kind = "series", Value = value } } } }
        };
        Assert.Equal(expected, Evaluate(72, highSpeed: hs).Status);
    }

    [Fact]
    public void Connector_NonHighSpeedNetsNeedTestPoints_ClockPointsFlagged()
    {
        var facts = new DesignFacts
        {
            Connectors = { new FactConnector { RefDes = "J1", Nets = { "SIG", "USB_DP" }, HighSpeedNets = { "USB_DP" } } },
            Clocks = { new FactClock { RefDes = "Y1", OutputNets = { "CLK" } } },
            TestPoints = { new FactTestPoint { RefDes = "TP1", Net = "CLK" } }
        };
        var result = Evaluate(100, facts);
        Assert.Equal(CheckStatus.Warning, result.Status);
        Assert.Contains("SIG", result.Evidence);
        Assert.DoesNotContain("USB_DP", result.Evidence);
        Assert.Equal(CheckStatus.Warning, Evaluate(101, facts).Status);
    }

    [Fact]
    public void Connector_FloatingGroundPinIsFlagged()
    {
        var design = Design();
        design.Pins.Add(new PinModel { RefDes = "J1", Number = "2", Name = "GND" });
        var facts = new DesignFacts
        {
            Connectors = { new FactConnector { RefDes = "J1", HighSpeedNets = { "USB_DP" } } }
        };
        var result = Evaluate(59, facts, design);
        Assert.Equal(CheckStatus.Warning, result.Status);
        Assert.Contains("J1.2", result.Evidence);
    }

    [Theory]
    [InlineData("100k", false)]
    [InlineData("100K0", false)]
    [InlineData("100K1", true)]
    [InlineData("1M", true)]
    [InlineData("10m", false)]
    [InlineData("R100", false)]
    [InlineData("unknown", false)]
    public void HighResistance_ParsesValuesAndFlagsOnlyAbove100k(string value, bool warning)
    {
        var design = Design();
        design.Components.Add(new ComponentModel { RefDes = "R1", Value = value });
        var result = Evaluate(92, design: design);
        Assert.Equal(warning ? CheckStatus.Warning : CheckStatus.Unknown, result.Status);
        Assert.NotEqual(CheckStatus.Pass, result.Status);
    }

    [Fact]
    public void Msl_MissingPropertyWarns_PresentPropertyStillNeedsProcessReview()
    {
        var design = Design();
        Assert.Equal(CheckStatus.Warning, Evaluate(96, design: design).Status);
        design.Components[0].Properties["MSL"] = "3";
        Assert.Equal(CheckStatus.Review, Evaluate(96, design: design).Status);
    }

    [Fact]
    public void Reader_RejectsMissingWorksheetAndDuplicateNumbers()
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-invalid-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            using (var book = new XLWorkbook())
            {
                book.AddWorksheet("other");
                book.SaveAs(path);
            }
            Assert.Throws<InvalidDataException>(() => new ChecklistTemplateReader().Read(path));
            using (var book = new XLWorkbook(TemplatePath()))
            {
                book.Worksheet("check list").Cell("B5").Value = 1;
                book.SaveAs(path);
            }
            Assert.Throws<InvalidDataException>(() => new ChecklistTemplateReader().Read(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Report_PreservesValidationOriginalSummaryAndHumanSignOff()
    {
        var dir = Path.Combine(Path.GetTempPath(), "schai-a13-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var templatePath = Path.Combine(dir, "template.xlsx");
        var output = Path.Combine(dir, "filled.xlsx");
        try
        {
            using (var book = new XLWorkbook(TemplatePath()))
            {
                var sheet = book.Worksheet("check list");
                sheet.Cell("G4").Value = "human checker";
                sheet.Cell("H4").Value = "human approver";
                sheet.Cell("F4").Value = "existing note";
                book.SaveAs(templatePath);
            }
            var template = new ChecklistTemplateReader().Read(templatePath);
            var design = Design();
            var analysis = new AnalysisResult();
            var run = new ChecklistEvaluator().Evaluate(design, analysis, template, templatePath);
            // Exercise all three validated outputs and unresolved states independently of the engine.
            run.Items[1].Status = CheckStatus.Pass;
            run.Items[2].Status = CheckStatus.Fail;
            run.Items[3].Status = CheckStatus.NotApplicable;
            new ChecklistReportWriter().Write(templatePath, output, "Project", "reviewer", design, analysis, run);
            using var result = new XLWorkbook(output);
            var filled = result.Worksheet("check list");
            Assert.Equal("", filled.Cell("E4").GetString());
            Assert.Equal("OK", filled.Cell("E5").GetString());
            Assert.Equal("NG", filled.Cell("E6").GetString());
            Assert.Equal("NA", filled.Cell("E7").GetString());
            Assert.Equal("", filled.Cell("G4").GetString());
            Assert.Equal("OK", filled.Cell("G5").GetString());
            Assert.Equal("", filled.Cell("G6").GetString());
            Assert.Equal("", filled.Cell("G7").GetString());
            Assert.Equal("human approver", filled.Cell("H4").GetString());
            Assert.Contains("existing note", filled.Cell("F4").GetString());
            Assert.Contains("Review", filled.Cell("F4").GetString());
            Assert.Contains("OK,NG,NA", filled.Cell("E4").GetDataValidation().Value);
            Assert.Contains(result.Worksheets, w => w.Name == "summary");
            Assert.Equal(103, result.Worksheet("SCH-AI Checklist").LastRowUsed()!.RowNumber());
            Assert.Contains(result.Worksheets, w => w.Name == "SCH-AI Facts");
            using var original = new XLWorkbook(TemplatePath());
            Assert.Equal("OK", original.Worksheet("check list").Cell("E4").GetString());
        }
        finally
        {
            File.Delete(output);
            File.Delete(templatePath);
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void Writer_RejectsOverwritingTemplateAndMismatchedRows()
    {
        var path = TemplatePath();
        var template = new ChecklistTemplateReader().Read(path);
        var run = new ChecklistEvaluator().Evaluate(Design(), new AnalysisResult(), template, path);
        var writer = new ChecklistReportWriter();
        Assert.Throws<InvalidOperationException>(() => writer.Write(path, path, "p", "r", Design(), new AnalysisResult(), run));
        run.Items[0].Item.Row = 999;
        Assert.Throws<InvalidDataException>(() => writer.Write(path, path + "-unused.xlsx", "p", "r", Design(), new AnalysisResult(), run));
    }
}
