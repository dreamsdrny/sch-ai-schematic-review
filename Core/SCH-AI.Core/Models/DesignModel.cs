namespace SchAi.Core.Models;

public sealed class DesignModel
{
    public List<Dictionary<string, System.Text.Json.JsonElement>> ExtractionErrors { get; set; } = new();
    public List<SchematicAnnotation> Annotations { get; set; } = new();
    public string SourceKind { get; set; } = string.Empty;
    public string ExtractionConfidence { get; set; } = string.Empty;
    public bool HumanReviewed { get; set; }
    public int PendingReviewCount { get; set; }
    public string Reviewer { get; set; } = string.Empty;
    public DateTimeOffset? ReviewedUtc { get; set; }
    public string SchemaVersion { get; set; } = "sch-data/1.0";
    public string DesignId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string SourceHash { get; set; } = string.Empty;
    public string CadenceVersion { get; set; } = "17.4";
    public string ExtractorVersion { get; set; } = "0.1.0";
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public DesignSummary Summary { get; set; } = new();
    public List<PageModel> Pages { get; set; } = new();
    public List<ComponentModel> Components { get; set; } = new();
    public List<PinModel> Pins { get; set; } = new();
    public List<NetModel> Nets { get; set; } = new();
}

public sealed class SchematicAnnotation
{
    public string Text { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public List<string> NetNames { get; set; } = new();
    public bool HumanReviewed { get; set; }
    public string Evidence { get; set; } = string.Empty;
}

public sealed class DesignSummary
{
    public int PageCount { get; set; }
    public int ComponentCount { get; set; }
    public int PinCount { get; set; }
    public int NetCount { get; set; }
    public int IcCount { get; set; }
    public int SinglePinNetCount { get; set; }
    public int UnconnectedPinCount { get; set; }
    public int UnnamedNetCount { get; set; }
}

public sealed class PageModel
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Number { get; set; }
    public int PartCount { get; set; }
    public int WireCount { get; set; }
    public int NetCount { get; set; }
}

public sealed class ComponentModel
{
    public string Id { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public string Footprint { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string PartType { get; set; } = string.Empty;
    public string SourceLibrary { get; set; } = string.Empty;
    public string SourcePart { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public string OccurrencePath { get; set; } = string.Empty;
    public int PinCount { get; set; }
    public bool IsIc { get; set; }
    public int LocationX { get; set; }
    public int LocationY { get; set; }
    public int Rotation { get; set; }
    public bool IsMirrored { get; set; }
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PinModel
{
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Id { get; set; } = string.Empty;
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int TypeCode { get; set; }
    public string NetId { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public bool IsNoConnect { get; set; }
    public bool IsPower { get; set; }
    public bool IsGround { get; set; }
}

public sealed class NetModel
{
    public List<string> Pages { get; set; } = new();
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public bool IsPower { get; set; }
    public bool IsGround { get; set; }
    public int PinCount { get; set; }
    public List<string> Aliases { get; set; } = new();
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<NetMemberModel> Members { get; set; } = new();
    public bool IsHighSpeed { get; set; }
    public string SignalClass { get; set; } = string.Empty;
    public string Topology { get; set; } = string.Empty;
    public string TargetImpedance { get; set; } = string.Empty;
    public bool ImpedanceControl { get; set; }
    public string LengthMatchGroup { get; set; } = string.Empty;
}

public sealed class NetMemberModel
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string PinId { get; set; } = string.Empty;
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string PinType { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}
