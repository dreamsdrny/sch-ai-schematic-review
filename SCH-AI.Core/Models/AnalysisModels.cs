namespace SchAi.Core.Models;

public enum CheckStatus
{
    Pass = 0,
    Fail = 1,
    Warning = 2,
    Review = 3,
    NotApplicable = 4,
    Unknown = 5,
    Manual = 6
}

public enum FindingSeverity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4
}

public sealed class AnalysisResult
{
    public string SchemaVersion { get; set; } = "schai/analysis/1.0";
    public string DesignId { get; set; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public DesignSummary Summary { get; set; } = new();
    public List<CheckFinding> Findings { get; set; } = new();
    public List<IcRelation> IcRelations { get; set; } = new();
}

public sealed class CheckFinding
{
    public string RuleId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public CheckStatus Status { get; set; } = CheckStatus.Unknown;
    public FindingSeverity Severity { get; set; } = FindingSeverity.Info;
    public string Message { get; set; } = string.Empty;
    public string Evidence { get; set; } = string.Empty;
    public string? ComponentId { get; set; }
    public string? NetId { get; set; }
    public string? PinId { get; set; }
    public string? Page { get; set; }
}

public sealed class IcRelation
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public int PinCount { get; set; }
    public List<IcPinRelation> Pins { get; set; } = new();
}

public sealed class IcPinRelation
{
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string PinType { get; set; } = string.Empty;
    public string NetId { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public bool IsPower { get; set; }
    public bool IsGround { get; set; }
    public List<NetMemberModel> ConnectedComponents { get; set; } = new();
    public List<string> DecouplingCapacitors { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string DecouplingText => string.Join(", ", DecouplingCapacitors);
}
