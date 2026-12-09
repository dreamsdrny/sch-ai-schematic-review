namespace SchAi.Core.Models;

public sealed class ChecklistItem
{
    public int Row { get; set; }
    public string Category { get; set; } = string.Empty;
    public int Number { get; set; }
    public string Grade { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string ExistingNote { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayContent => System.Text.RegularExpressions.Regex.Replace(Content.Trim(), @"[^\S\r\n]+", " ");
    [System.Text.Json.Serialization.JsonIgnore]
    public string GradeLabel => IsMandatory ? "规定" :
        Grade.Contains("Recommend", StringComparison.OrdinalIgnoreCase) || Grade.Contains("推荐") ? "推荐" :
        Grade.Contains("Remind", StringComparison.OrdinalIgnoreCase) || Grade.Contains("提示") ? "提示" : Grade.Trim();
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsMandatory => Grade.Contains("Mandatory", StringComparison.OrdinalIgnoreCase) ||
                               Grade.Contains("规定", StringComparison.OrdinalIgnoreCase);
}

public sealed class ChecklistResult
{
    public ChecklistItem Item { get; set; } = new();
    public CheckStatus Status { get; set; } = CheckStatus.Unknown;
    public string RuleId { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public FindingSeverity Severity { get; set; } = FindingSeverity.Info;
    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusLabel => Status switch
    {
        CheckStatus.Pass => "通过 / OK",
        CheckStatus.Fail => "不通过 / NG",
        CheckStatus.Warning => "警告 / 待核对",
        CheckStatus.Review => "待工程师复核",
        CheckStatus.NotApplicable => "不适用 / NA",
        CheckStatus.Manual => "需人工检查",
        _ => "数据不足"
    };
}

public sealed class ChecklistRunResult
{
    public string SchemaVersion { get; set; } = "schai/checklist-result/1.0";
    public string DesignId { get; set; } = string.Empty;
    public string DesignName { get; set; } = string.Empty;
    public string ChecklistTemplate { get; set; } = string.Empty;
    public string ReportPath { get; set; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public string EngineVersion { get; set; } = "0.3.0";
    public string TemplateProfile { get; set; } = ChecklistProfiles.Unrecognized;
    public ChecklistSummary Summary { get; set; } = new();
    public List<ChecklistResult> Items { get; set; } = new();
}

public sealed class ChecklistSummary
{
    public int Total { get; set; }
    public int Pass { get; set; }
    public int Fail { get; set; }
    public int Warning { get; set; }
    public int Review { get; set; }
    public int NotApplicable { get; set; }
    public int Unknown { get; set; }
    public int Manual { get; set; }
}

public sealed class ChecklistTemplateInfo
{
    public string WorksheetName { get; set; } = "check list";
    public string ProfileId { get; set; } = ChecklistProfiles.Unrecognized;
    public string ProjectName { get; set; } = string.Empty;
    public string ProjectPhase { get; set; } = string.Empty;
    public string ReviewMembers { get; set; } = string.Empty;
    public DateTime? ReviewDate { get; set; }
    public List<ChecklistItem> Items { get; set; } = new();
}
