using System.Text.RegularExpressions;
using SchAi.Core.Services;

namespace SchAi.Data.Workspace;

public sealed partial class WorkspacePaths
{
    public WorkspacePaths(
        string rootPath,
        string? projectId = null,
        string? designId = null,
        string? runId = null)
    {
        RootPath = Path.GetFullPath(rootPath);
        foreach (var segment in new[] { projectId, designId, runId })
            if (segment is not null && (segment.Length > 180 || segment is "." or ".." || segment != SanitizeSegment(segment) ||
                Path.IsPathRooted(segment) || Regex.IsMatch(segment, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)", RegexOptions.IgnoreCase)))
                throw new ArgumentException("工作区 ID 必须是安全的单个目录名称。");
        ProjectId = projectId;
        DesignId = designId;
        RunId = runId;
    }

    public string RootPath { get; }
    public string? ProjectId { get; }
    public string? DesignId { get; }
    public string? RunId { get; }

    private string Safe(params string[] segments) => PathBoundary.RequireWithin(RootPath, Path.Combine(segments));
    public string ProjectsRoot => Safe(RootPath, "projects");
    public string ProjectRoot => ProjectId is null
        ? ProjectsRoot
        : Safe(ProjectsRoot, ProjectId);
    public string ProjectManifestPath => Safe(ProjectRoot, "project.json");
    public string ProjectDesignsRoot => Safe(ProjectRoot, "designs");
    public string ProjectLogsRoot => Safe(ProjectRoot, "logs");

    public string DesignRoot => DesignId is null
        ? ProjectDesignsRoot
        : Safe(ProjectDesignsRoot, DesignId);
    public string DesignManifestPath => Safe(DesignRoot, "design.json");
    public string RawRoot => Safe(DesignRoot, "raw");
    public string ExtractRoot => RunId is null
        ? Safe(DesignRoot, "extract")
        : Safe(DesignRoot, "extract", RunId);
    public string ModelRoot => RunId is null
        ? Safe(DesignRoot, "model")
        : Safe(DesignRoot, "model", RunId);
    public string ChecksRoot => RunId is null
        ? Safe(DesignRoot, "checks")
        : Safe(DesignRoot, "checks", RunId);
    public string ExportsRoot => Safe(DesignRoot, "exports");

    public string DesignJsonPath => Safe(ModelRoot, "design.json");
    public string AnalysisJsonPath => Safe(ModelRoot, "analysis.json");
    public string ChecklistResultJsonPath => Safe(ChecksRoot, "checklist-results.json");

    public void EnsureRoot() => Directory.CreateDirectory(RootPath);

    public void EnsureProject()
    {
        EnsureRoot();
        Directory.CreateDirectory(ProjectRoot);
        Directory.CreateDirectory(ProjectDesignsRoot);
        Directory.CreateDirectory(ProjectLogsRoot);
    }

    public void EnsureDesign()
    {
        EnsureProject();
        Directory.CreateDirectory(DesignRoot);
        Directory.CreateDirectory(RawRoot);
        Directory.CreateDirectory(Path.Combine(DesignRoot, "extract"));
        Directory.CreateDirectory(Path.Combine(DesignRoot, "model"));
        Directory.CreateDirectory(Path.Combine(DesignRoot, "checks"));
        Directory.CreateDirectory(ExportsRoot);
    }

    public void EnsureRun()
    {
        EnsureDesign();
        Directory.CreateDirectory(ExtractRoot);
        Directory.CreateDirectory(ModelRoot);
        Directory.CreateDirectory(ChecksRoot);
    }

    public static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unnamed";
        }

        var cleaned = InvalidCharsRegex().Replace(value.Trim(), "_");
        cleaned = MultiUnderscoreRegex().Replace(cleaned, "_").Trim('_', '.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "unnamed" : cleaned;
    }

    public static string BuildProjectId(string name)
    {
        var slug = SanitizeSegment(name).ToLowerInvariant();
        if (slug.Length > 100) slug = slug[..100];
        return $"{slug}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
    }

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")]
    private static partial Regex InvalidCharsRegex();

    [GeneratedRegex(@"_+")]
    private static partial Regex MultiUnderscoreRegex();
}
