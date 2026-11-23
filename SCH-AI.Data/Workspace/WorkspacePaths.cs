using System.Text.RegularExpressions;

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
        ProjectId = projectId;
        DesignId = designId;
        RunId = runId;
    }

    public string RootPath { get; }
    public string? ProjectId { get; }
    public string? DesignId { get; }
    public string? RunId { get; }

    public string ProjectsRoot => Path.Combine(RootPath, "projects");
    public string ProjectRoot => ProjectId is null
        ? ProjectsRoot
        : Path.Combine(ProjectsRoot, ProjectId);
    public string ProjectManifestPath => Path.Combine(ProjectRoot, "project.json");
    public string ProjectDesignsRoot => Path.Combine(ProjectRoot, "designs");
    public string ProjectLogsRoot => Path.Combine(ProjectRoot, "logs");

    public string DesignRoot => DesignId is null
        ? ProjectDesignsRoot
        : Path.Combine(ProjectDesignsRoot, DesignId);
    public string DesignManifestPath => Path.Combine(DesignRoot, "design.json");
    public string RawRoot => Path.Combine(DesignRoot, "raw");
    public string ExtractRoot => RunId is null
        ? Path.Combine(DesignRoot, "extract")
        : Path.Combine(DesignRoot, "extract", RunId);
    public string ModelRoot => RunId is null
        ? Path.Combine(DesignRoot, "model")
        : Path.Combine(DesignRoot, "model", RunId);
    public string ChecksRoot => RunId is null
        ? Path.Combine(DesignRoot, "checks")
        : Path.Combine(DesignRoot, "checks", RunId);
    public string ExportsRoot => Path.Combine(DesignRoot, "exports");

    public string DesignJsonPath => Path.Combine(ModelRoot, "design.json");
    public string AnalysisJsonPath => Path.Combine(ModelRoot, "analysis.json");
    public string ChecklistResultJsonPath => Path.Combine(ChecksRoot, "checklist-results.json");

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
        return $"{slug}-{DateTime.Now:yyyyMMdd-HHmmss}";
    }

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]")]
    private static partial Regex InvalidCharsRegex();

    [GeneratedRegex(@"_+")]
    private static partial Regex MultiUnderscoreRegex();
}
