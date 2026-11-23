using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;

namespace SchAi.Data.Workspace;

public sealed class WorkspaceManager
{
    public WorkspaceManager(WorkspaceOptions? options = null)
    {
        Options = options ?? new WorkspaceOptions();
    }

    public WorkspaceOptions Options { get; }

    public WorkspacePaths GetProjectPaths(string projectId) =>
        new(Options.RootPath, projectId);

    public WorkspacePaths GetDesignPaths(string projectId, string designId) =>
        new(Options.RootPath, projectId, designId);

    public WorkspacePaths GetRunPaths(string projectId, string designId, string runId) =>
        new(Options.RootPath, projectId, designId, runId);

    public ProjectManifest CreateProject(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Project name is required.", nameof(name));
        }

        var projectId = WorkspacePaths.BuildProjectId(name);
        var paths = GetProjectPaths(projectId);
        paths.EnsureProject();

        var manifest = new ProjectManifest
        {
            ProjectId = projectId,
            Name = name.Trim(),
            CreatedUtc = DateTimeOffset.UtcNow,
            UpdatedUtc = DateTimeOffset.UtcNow
        };
        JsonFileStore.Write(paths.ProjectManifestPath, manifest);
        return manifest;
    }

    public ProjectManifest LoadProject(string projectId)
    {
        var paths = GetProjectPaths(projectId);
        return JsonFileStore.Read<ProjectManifest>(paths.ProjectManifestPath)
               ?? throw new FileNotFoundException("Project manifest not found.", paths.ProjectManifestPath);
    }

    public IReadOnlyList<ProjectManifest> ListProjects()
    {
        var root = new WorkspacePaths(Options.RootPath).ProjectsRoot;
        if (!Directory.Exists(root))
        {
            return Array.Empty<ProjectManifest>();
        }

        var projects = new List<ProjectManifest>();
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var manifestPath = Path.Combine(directory, "project.json");
            var manifest = JsonFileStore.Read<ProjectManifest>(manifestPath);
            if (manifest is not null)
            {
                projects.Add(manifest);
            }
        }

        return projects.OrderByDescending(p => p.UpdatedUtc).ToList();
    }

    public async Task<DesignManifest> ImportDesignAsync(
        string projectId,
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        var project = LoadProject(projectId);
        var detected = DesignFileDetector.Detect(sourceFilePath);
        if (!detected.Kind.IsSupported())
        {
            throw new NotSupportedException(
                $"Unsupported design file type: {Path.GetExtension(sourceFilePath)}. " +
                "Supported types: .dsn, .sch, .opj, .dsh (verified Capture database only).");
        }

        var hashSource = detected.Kind == DesignFileKind.Opj && detected.ResolvedDsnPath is not null
            ? detected.ResolvedDsnPath
            : detected.FilePath;
        var hash = await FileHasher.ComputeSha256Async(hashSource, cancellationToken);
        var designId = hash[..16];
        var paths = GetDesignPaths(projectId, designId);
        paths.EnsureDesign();

        var existing = JsonFileStore.Read<DesignManifest>(paths.DesignManifestPath);
        if (existing is not null)
        {
            EnsureProjectReference(project, designId);
            return existing;
        }

        var rawSourcePath = CopyToRaw(paths.RawRoot, detected.FilePath);
        string? rawDsnPath = null;

        if (detected.Kind == DesignFileKind.Opj && detected.ResolvedDsnPath is not null)
        {
            rawDsnPath = CopyToRaw(paths.RawRoot, detected.ResolvedDsnPath);
        }
        else if (detected.Kind is DesignFileKind.Dsn or DesignFileKind.Sch or DesignFileKind.Dsh)
        {
            rawDsnPath = rawSourcePath;
        }

        if (detected.Kind == DesignFileKind.Dsh)
        {
            // The Capture API expects .dsn; only rename an archived, signature-verified copy, never the source.
            rawDsnPath = CopyToRaw(paths.RawRoot, detected.FilePath, Path.GetFileNameWithoutExtension(detected.FilePath) + ".dsn");
        }

        var manifest = new DesignManifest
        {
            DesignId = designId,
            ProjectId = projectId,
            DisplayName = detected.DesignBaseName,
            SourceFileName = detected.FileName,
            SourcePath = detected.FilePath,
            SourceHash = hash,
            SourceKind = detected.Kind.ToString(),
            ResolvedDsnPath = rawDsnPath,
            SourceSize = detected.FileSize,
            ImportedUtc = DateTimeOffset.UtcNow,
            Status = rawDsnPath is null ? "NeedsDsn" : "Imported",
            LastError = rawDsnPath is null
                ? "No .dsn was found for this .opj project. Select the .dsn file directly."
                : null
        };
        manifest.Runs.Add(new DesignRunInfo
        {
            RunId = "raw",
            Status = "NotStarted",
            ExtractDirectory = paths.ExtractRoot,
            ModelDirectory = paths.ModelRoot,
            ChecksDirectory = paths.ChecksRoot
        });

        JsonFileStore.Write(paths.DesignManifestPath, manifest);
        EnsureProjectReference(project, designId);
        return manifest;
    }

    public DesignRunInfo CreateRun(string projectId, string designId)
    {
        var paths = GetDesignPaths(projectId, designId);
        var manifest = JsonFileStore.Read<DesignManifest>(paths.DesignManifestPath)
                       ?? throw new FileNotFoundException("Design manifest not found.", paths.DesignManifestPath);

        var baseRunId = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var runId = baseRunId;
        var suffix = 1;
        while (manifest.Runs.Any(r => string.Equals(r.RunId, runId, StringComparison.OrdinalIgnoreCase)))
        {
            runId = $"{baseRunId}-{suffix++}";
        }

        var run = new DesignRunInfo
        {
            RunId = runId,
            Status = "Running",
            ExtractDirectory = paths.ExtractRoot,
            ModelDirectory = paths.ModelRoot,
            ChecksDirectory = paths.ChecksRoot
        };

        Directory.CreateDirectory(paths.ExtractRoot);
        Directory.CreateDirectory(paths.ModelRoot);
        Directory.CreateDirectory(paths.ChecksRoot);

        manifest.Runs.Add(run);
        manifest.Status = "Running";
        manifest.LastError = null;
        JsonFileStore.Write(paths.DesignManifestPath, manifest);
        return run;
    }

    public void CompleteRun(
        string projectId,
        string designId,
        string runId,
        string status,
        string? error = null,
        DesignSummary? summary = null)
    {
        var paths = GetDesignPaths(projectId, designId);
        var manifest = JsonFileStore.Read<DesignManifest>(paths.DesignManifestPath);
        if (manifest is null)
        {
            return;
        }

        var run = manifest.Runs.FirstOrDefault(r =>
            string.Equals(r.RunId, runId, StringComparison.OrdinalIgnoreCase));
        if (run is not null)
        {
            run.Status = status;
            run.CompletedUtc = DateTimeOffset.UtcNow;
            run.Error = error;
            run.Summary = summary;
        }

        manifest.Status = status;
        manifest.LastError = error;
        JsonFileStore.Write(paths.DesignManifestPath, manifest);
    }

    public DesignManifest LoadDesign(string projectId, string designId)
    {
        var paths = GetDesignPaths(projectId, designId);
        return JsonFileStore.Read<DesignManifest>(paths.DesignManifestPath)
               ?? throw new FileNotFoundException("Design manifest not found.", paths.DesignManifestPath);
    }

    public IReadOnlyList<DesignManifest> ListDesigns(string projectId)
    {
        var project = LoadProject(projectId);
        var paths = GetProjectPaths(projectId);
        var designs = new List<DesignManifest>();
        foreach (var designId in project.DesignIds)
        {
            var manifest = JsonFileStore.Read<DesignManifest>(
                Path.Combine(paths.ProjectDesignsRoot, designId, "design.json"));
            if (manifest is not null)
            {
                designs.Add(manifest);
            }
        }

        return designs;
    }

    private void EnsureProjectReference(ProjectManifest project, string designId)
    {
        if (!project.DesignIds.Contains(designId, StringComparer.OrdinalIgnoreCase))
        {
            project.DesignIds.Add(designId);
        }

        project.UpdatedUtc = DateTimeOffset.UtcNow;
        var paths = GetProjectPaths(project.ProjectId);
        JsonFileStore.Write(paths.ProjectManifestPath, project);
    }

    private static string CopyToRaw(string rawRoot, string sourcePath, string? targetName = null)
    {
        Directory.CreateDirectory(rawRoot);
        var targetPath = Path.Combine(rawRoot, targetName ?? Path.GetFileName(sourcePath));
        var sourceInfo = new FileInfo(sourcePath);
        var targetInfo = new FileInfo(targetPath);

        if (targetInfo.Exists && targetInfo.IsReadOnly)
        {
            File.SetAttributes(targetPath, targetInfo.Attributes & ~FileAttributes.ReadOnly);
        }

        if (!targetInfo.Exists || targetInfo.Length != sourceInfo.Length)
        {
            File.Copy(sourcePath, targetPath, overwrite: true);
        }

        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);
        return targetPath;
    }
}


