using ClosedXML.Excel;
using SchAi.Core.Models;
using SchAi.Data.Storage;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class FactsAndReportTests
{
    [Fact]
    public void DesignFacts_DeserializesParserCamelCaseJson()
    {
        const string json = """
        {
          "schemaVersion": "schai/facts/1.0",
          "designId": "d1",
          "powerRails": [
            { "net": "VDD_3V3", "voltage": "3V3", "sourceRefs": [], "loadIcs": ["U1"],
              "decouplingCaps": ["C1"], "otherRefs": [], "pinCount": 3, "page": "P1" }
          ],
          "connectors": [ { "refDes": "J1", "value": "CONN", "pinCount": 4, "gndPins": 1,
            "nets": ["GND"], "highSpeedNets": ["USB_DP"], "unconnectedPins": ["4"], "page": "P1" } ],
          "clocks": [],
          "protection": [],
          "resets": [ { "net": "RST_N", "drivers": [], "receivers": ["U1"], "pullUp": ["R1"],
            "pullDown": [], "seriesResistors": [], "capsToGnd": [], "page": "P1" } ],
          "jtagPins": [ { "refDes": "U1", "pinNumber": "10", "pinName": "TDI", "net": "", "pull": "", "page": "P1" } ],
          "testPoints": [ { "refDes": "TP1", "net": "SIG", "nearGroundTp": "TP2", "page": "P1" } ],
          "differentialPairs": [ { "base": "USB", "positive": "USB_DP", "negative": "USB_DN", "page": "P1" } ],
          "ddrRefs": [],
          "ethernetRefs": [],
          "summary": { "powerRailCount": 1 }
        }
        """;

        var facts = JsonFileStore.Read<DesignFacts>(WriteTemp(json));

        Assert.NotNull(facts);
        Assert.Equal("VDD_3V3", facts!.PowerRails[0].Net);
        Assert.Equal(new[] { "C1" }, facts.PowerRails[0].DecouplingCaps);
        Assert.Equal("J1", facts.Connectors[0].RefDes);
        Assert.Equal(new[] { "R1" }, facts.Resets[0].PullUp);
        Assert.Equal("TDI", facts.JtagPins[0].PinName);
        Assert.Equal("TP2", facts.TestPoints[0].NearGroundTp);
        Assert.Equal("USB_DP", facts.DifferentialPairs[0].Positive);
    }

    private static string WriteTemp(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-facts-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void HighSpeedReport_DeserializesParserCamelCaseJson()
    {
        const string json = """
        {
          "schemaVersion": "schai/highspeed/1.0",
          "designId": "d1",
          "clockMhzThreshold": 50.0,
          "dataMbpsThreshold": 100.0,
          "summary": { "highSpeedCount": 3, "differentialPairCount": 1, "impedanceControlCount": 2, "reviewCount": 1 },
          "classCounts": { "RGMII": 2, "Ethernet MDI (BASE-T1)": 2 },
          "nets": [
            {
              "net": "ETH_OUT_P", "signalClass": "Ethernet MDI (BASE-T1)", "topology": "Differential",
              "rateHint": "100M/1Gbps", "clockMhz": null, "confidence": "High", "isHighSpeed": true,
              "matchedBy": ["name:Ethernet MDI (BASE-T1)", "diff-pair"],
              "targetImpedance": "100Ω", "impedanceTolerance": "±15%", "impedanceControl": true,
              "lengthMatchGroup": "ETH_OUT", "skewSpec": "对内 ≤ 5 mil",
              "terminations": [ { "refDes": "R1", "value": "22R", "kind": "series", "netA": "A", "netB": "B", "page": "P1" } ],
              "endpoints": [ { "refDes": "U1", "pinNumber": "1", "pinName": "MDI_P", "pinType": "Passive", "partType": "Communication_IC", "page": "P1" } ],
              "pages": ["P1"], "evidence": "name:...", "source": "derived", "notes": ""
            }
          ]
        }
        """;

        var report = JsonFileStore.Read<HighSpeedReport>(WriteTemp(json));

        Assert.NotNull(report);
        Assert.Equal(2, report!.Summary["impedanceControlCount"]);
        Assert.Equal(2, report.ClassCounts["Ethernet MDI (BASE-T1)"]);
        var net = report.Nets[0];
        Assert.Equal("Ethernet MDI (BASE-T1)", net.SignalClass);
        Assert.True(net.ImpedanceControl);
        Assert.True(net.IsHighSpeed);
        Assert.Equal("ETH_OUT", net.LengthMatchGroup);
        Assert.Equal("R1", net.Terminations[0].RefDes);
        Assert.Equal("U1", net.Endpoints[0].RefDes);
    }

    [Fact]
    public void Evaluator_FlagsFloatingJtagPinFromFacts()
    {
        var design = TestDesign();
        var analysis = new AnalysisResult { DesignId = "d" };
        var template = new ChecklistTemplateInfo
        {
            ProfileId = ChecklistProfiles.Legacy,
            Items =
            {
                new ChecklistItem { Row = 86, Number = 83, Category = "DFT", Grade = "Mandatory", Content = "JTAG" }
            }
        };
        var facts = new DesignFacts
        {
            JtagPins =
            {
                new FactJtagPin { RefDes = "U1", PinNumber = "10", PinName = "TDI", Net = "" }
            }
        };

        var result = new ChecklistEvaluator().Evaluate(design, analysis, template, "t.xlsx", facts);

        Assert.Equal(CheckStatus.Warning, result.Items[0].Status);
        Assert.Contains("U1", result.Items[0].Evidence);
    }

    [Fact]
    public void Evaluator_TestPointItemIsReviewWithEvidence()
    {
        var design = TestDesign();
        var analysis = new AnalysisResult { DesignId = "d" };
        var template = new ChecklistTemplateInfo
        {
            ProfileId = ChecklistProfiles.Legacy,
            Items =
            {
                new ChecklistItem { Row = 88, Number = 85, Category = "Test point", Grade = "Recommend", Content = "TP" }
            }
        };
        var facts = new DesignFacts
        {
            TestPoints = { new FactTestPoint { RefDes = "TP1", Net = "SIGNAL", NearGroundTp = "TP2" } }
        };

        var result = new ChecklistEvaluator().Evaluate(design, analysis, template, "t.xlsx", facts);

        Assert.Equal(CheckStatus.Review, result.Items[0].Status);
        Assert.Contains("TP1", result.Items[0].Evidence);
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void ReportWriter_FillsHeaderAndAddsFactsSheet()
    {
        var templatePath = FindTemplate();
        Assert.NotNull(templatePath);

        var template = new ChecklistTemplateReader().Read(templatePath!);
        var design = new DesignModel
        {
            DesignId = "demo",
            Name = "Demo",
            Summary = new DesignSummary { ComponentCount = 2, NetCount = 1, IcCount = 1 }
        };
        var analysis = new AnalysisResult
        {
            DesignId = "demo",
            Findings =
            {
                new CheckFinding
                {
                    RuleId = "NET-001",
                    Title = "单引脚网络",
                    Status = CheckStatus.Warning,
                    Severity = FindingSeverity.Medium,
                    Message = "N1"
                }
            }
        };
        var facts = new DesignFacts
        {
            PowerRails =
            {
                new FactPowerRail { Net = "VDD_3V3", Voltage = "3V3", LoadIcs = { "U1" }, DecouplingCaps = { "C1" } }
            }
        };
        var checklist = new ChecklistEvaluator().Evaluate(design, analysis, template, templatePath!, facts);

        var output = Path.Combine(Path.GetTempPath(), "schai-report-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            new ChecklistReportWriter().Write(
                templatePath!, output, "MyProject", "tester", design, analysis, checklist, facts);

            using var workbook = new XLWorkbook(output);
            var sheet = workbook.Worksheet("check list");
            Assert.Equal("MyProject", sheet.Cell(1, 3).GetString());
            Assert.Equal("tester", sheet.Cell(2, 3).GetString());
            Assert.False(string.IsNullOrWhiteSpace(sheet.Cell(2, 6).GetString()));
            Assert.Contains(workbook.Worksheets, ws => ws.Name == "SCH-AI Facts");
        }
        finally
        {
            if (File.Exists(output))
            {
                File.Delete(output);
            }
        }
    }

    private static DesignModel TestDesign() => new()
    {
        DesignId = "d", Name = "d",
        Components = { new ComponentModel { RefDes = "U1" } },
        Pins = { new PinModel { RefDes = "U1" } },
        Nets = { new NetModel { Name = "SIG" } }
    };

    private static string? FindTemplate()
    {
        var fileName = "Schematic Design Check List_ReV1.0.xlsx";
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "Data", "Templates", "Checklist", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }
}
