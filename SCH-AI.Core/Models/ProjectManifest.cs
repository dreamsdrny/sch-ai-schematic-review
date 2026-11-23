namespace SchAi.Core.Models;

public sealed class ProjectManifest
{
    public string SchemaVersion { get; set; } = "schai/project/1.0";
    public string ProjectId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<string> DesignIds { get; set; } = new();
}
