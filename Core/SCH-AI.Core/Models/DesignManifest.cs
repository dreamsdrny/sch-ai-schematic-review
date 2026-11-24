namespace SchAi.Core.Models;

public sealed class DesignManifest
{
    public string SchemaVersion { get; set; } = "schai/design/1.0";
    public string DesignId { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string SourceFileName { get; set; } = string.Empty;
    public string SourcePath { get; set; } = string.Empty;
    public string SourceHash { get; set; } = string.Empty;
    public string SourceKind { get; set; } = string.Empty;
    public string? ResolvedDsnPath { get; set; }
    public long SourceSize { get; set; }
    public string CadenceVersion { get; set; } = "17.4";
    public DateTimeOffset ImportedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Status { get; set; } = "Imported";
    public string? LastError { get; set; }
    public List<DesignRunInfo> Runs { get; set; } = new();
}

public sealed class DesignRunInfo
{
    public string RunId { get; set; } = string.Empty;
    public DateTimeOffset StartedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedUtc { get; set; }
    public string Status { get; set; } = "Running";
    public string ExtractDirectory { get; set; } = string.Empty;
    public string ModelDirectory { get; set; } = string.Empty;
    public string ChecksDirectory { get; set; } = string.Empty;
    public string? Error { get; set; }
    public DesignSummary? Summary { get; set; }
}
