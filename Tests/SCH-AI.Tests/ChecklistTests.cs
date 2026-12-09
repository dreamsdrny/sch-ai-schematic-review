using SchAi.Core.Models;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class ChecklistTests
{
    [Fact]
    public void Evaluator_MarksKnownNetworkProblemAsWarning()
    {
        var design = new DesignModel
        {
            DesignId = "test",
            Name = "test",
            Components = { new ComponentModel { RefDes = "U1" } },
            Pins = { new PinModel { RefDes = "U1" } },
            Nets = { new NetModel { Name = "N1" } },
            Summary = new DesignSummary { NetCount = 1 }
        };
        var analysis = new AnalysisResult
        {
            DesignId = "test",
            Findings =
            {
                new CheckFinding
                {
                    RuleId = "NET-001",
                    Title = "单引脚网络",
                    Status = CheckStatus.Warning,
                    Severity = FindingSeverity.Medium,
                    Message = "N1 只有一个引脚"
                }
            }
        };
        var template = new ChecklistTemplateInfo
        {
            ProfileId = ChecklistProfiles.Legacy,
            Items =
            {
                new ChecklistItem
                {
                    Row = 4,
                    Number = 1,
                    Category = "General",
                    Grade = "Mandatory",
                    Content = "Net connectivity"
                }
            }
        };

        var result = new ChecklistEvaluator().Evaluate(design, analysis, template, "test.xlsx");

        Assert.Single(result.Items);
        Assert.Equal(CheckStatus.Warning, result.Items[0].Status);
        Assert.Equal(1, result.Summary.Warning);
    }

    [Fact]
    public void Evaluator_DoesNotDefaultUnknownRuleToPass()
    {
        var design = new DesignModel { DesignId = "test", Name = "test" };
        var analysis = new AnalysisResult { DesignId = "test" };
        var template = new ChecklistTemplateInfo
        {
            ProfileId = ChecklistProfiles.Legacy,
            Items =
            {
                new ChecklistItem
                {
                    Row = 5,
                    Number = 2,
                    Category = "General",
                    Grade = "Mandatory",
                    Content = "Interface voltage level"
                }
            }
        };

        var result = new ChecklistEvaluator().Evaluate(design, analysis, template, "test.xlsx");

        Assert.Equal(CheckStatus.Unknown, result.Items[0].Status);
        Assert.Equal(0, result.Summary.Pass);
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void TemplateReader_ReadsAllItemsFromRepositoryTemplate()
    {
        var template = FindTemplate();
        Assert.NotNull(template);

        var info = new ChecklistTemplateReader().Read(template!);

        Assert.Equal(86, info.Items.Count);
        Assert.Contains(info.Items, item => item.Number == 1);
        Assert.Contains(info.Items, item => item.Number == 86);
    }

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
