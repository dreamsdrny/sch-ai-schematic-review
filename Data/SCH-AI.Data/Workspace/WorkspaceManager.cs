using System.Collections.Concurrent;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;

namespace SchAi.Data.Workspace;

public sealed class WorkspaceManager
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ImportGates = new(StringComparer.OrdinalIgnoreCase);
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
        var manifest = JsonFileStore.Read<ProjectManifest>(paths.ProjectManifestPath)
                       ?? throw new FileNotFoundException("Project manifest not found.", paths.ProjectManifestPath);
        if (manifest.ProjectId != projectId) throw new InvalidDataException("项目清单 ID 与目录不一致。");
        return manifest;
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
            try
            {
                var manifest = LoadProject(Path.GetFileName(directory));
                if (manifest is not null) projects.Add(manifest);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or ArgumentException)
            { DiagnosticLog.Write("Cannot read " + manifestPath, ex); }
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
                "Supported types: .dsn, .sch, .opj, .pdf, .dsh (verified Capture database only).");
        }

        var hashSource = detected.Kind == DesignFileKind.Opj && detected.ResolvedDsnPath is not null
            ? detected.ResolvedDsnPath
            : detected.FilePath;
        var staging = PathBoundary.RequireWithin(Options.RootPath, Path.Combine(Options.RootPath, ".staging"));
        await using var snapshot = await SourceSnapshot.CreateAsync(hashSource, staging, cancellationToken);
        if (detected.Kind == DesignFileKind.Dsh && !DesignFileDetector.HasCaptureSignature(snapshot.Path))
            throw new InvalidDataException("导入快照不再是有效 Capture 文件，请重试。");
        if (detected.Kind == DesignFileKind.Pdf)
        {
            using var stream = File.OpenRead(snapshot.Path);
            var header = new byte[(int)Math.Min(stream.Length, 1024)];
            stream.ReadExactly(header);
            if (header.AsSpan().IndexOf("%PDF-"u8) < 0) throw new InvalidDataException("导入快照没有 PDF 签名。");
        }
        var hash = snapshot.Sha256;
        var designId = hash[..16];
        var paths = GetDesignPaths(projectId, designId);
        var importGate = ImportGates.GetOrAdd(paths.DesignManifestPath, _ => new SemaphoreSlim(1, 1));
        await importGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        using var importLease = InterprocessFileLock.Acquire(paths.DesignManifestPath + ".import", cancellationToken);
        paths.EnsureDesign();

        var existing = File.Exists(paths.DesignManifestPath) ? LoadDesign(projectId, designId) : null;
        if (existing is not null)
        {
            if (existing.ResolvedDsnPath is not null &&
                !hash.Equals(await FileHasher.ComputeSha256Async(existing.ResolvedDsnPath, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("归档原理图 SHA256 与清单不一致，请保留工作区并重新导入到新项目。");
            EnsureProjectReference(project, designId);
            return existing;
        }

        string rawSourcePath;
        if (detected.FilePath.Equals(hashSource, StringComparison.OrdinalIgnoreCase))
            rawSourcePath = CopyToRaw(paths.RawRoot, snapshot.Path, detected.FileName);
        else
        {
            await using var opjSnapshot = await SourceSnapshot.CreateAsync(detected.FilePath, staging, cancellationToken);
            rawSourcePath = CopyToRaw(paths.RawRoot, opjSnapshot.Path, detected.FileName);
        }
        string? rawDsnPath = null;

        if (detected.Kind == DesignFileKind.Opj && detected.ResolvedDsnPath is not null)
        {
            rawDsnPath = CopyToRaw(paths.RawRoot, snapshot.Path, Path.GetFileName(detected.ResolvedDsnPath));
        }
        else if (detected.Kind is DesignFileKind.Dsn or DesignFileKind.Sch or DesignFileKind.Dsh or DesignFileKind.Pdf)
        {
            rawDsnPath = rawSourcePath;
        }

        if (detected.Kind == DesignFileKind.Dsh)
        {
            // The Capture API expects .dsn; only rename an archived, signature-verified copy, never the source.
            rawDsnPath = CopyToRaw(paths.RawRoot, snapshot.Path, Path.GetFileNameWithoutExtension(detected.FilePath) + ".dsn");
        }

        if (rawDsnPath is not null && !hash.Equals(await FileHasher.ComputeSha256Async(rawDsnPath, cancellationToken), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("原理图在导入期间发生变化，请重新导入。");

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
            SourceSize = snapshot.Size,
            ImportedUtc = DateTimeOffset.UtcNow,
            Status = rawDsnPath is null ? RunStatus.NeedsDsn : RunStatus.Imported,
            LastError = rawDsnPath is null
                ? "No .dsn was found for this .opj project. Select the .dsn file directly."
                : null
        };
        manifest.Runs.Add(new DesignRunInfo
        {
            RunId = "raw",
            Status = RunStatus.NotStarted,
            ExtractDirectory = paths.ExtractRoot,
            ModelDirectory = paths.ModelRoot,
            ChecksDirectory = paths.ChecksRoot
        });

        JsonFileStore.Write(paths.DesignManifestPath, manifest);
        EnsureProjectReference(project, designId);
        return manifest;
        }
        finally { importGate.Release(); }
    }

    public DesignRunInfo CreateRun(string projectId, string designId)
    {
        var paths = GetDesignPaths(projectId, designId);
        DesignRunInfo? run = null;
        JsonFileStore.Update<DesignManifest>(paths.DesignManifestPath, manifest =>
        {
            var baseRunId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
            var runId = baseRunId;
            var suffix = 1;
            while (manifest.Runs.Any(r => string.Equals(r.RunId, runId, StringComparison.OrdinalIgnoreCase)))
            {
                runId = $"{baseRunId}-{suffix++}";
            }

            var runPaths = GetRunPaths(projectId, designId, runId);
            runPaths.EnsureRun();

            run = new DesignRunInfo
            {
                RunId = runId,
                Status = RunStatus.Running,
                ExtractDirectory = runPaths.ExtractRoot,
                ModelDirectory = runPaths.ModelRoot,
                ChecksDirectory = runPaths.ChecksRoot
            };

            manifest.Runs.Add(run);
            manifest.Status = RunStatus.Running;
            manifest.LastError = null;
        });
        return run!;
    }

    public void CompleteRun(
        string projectId,
        string designId,
        string runId,
        string status,
        string? error = null,
        DesignSummary? summary = null)
    {
        if (!RunStatus.IsKnown(status)) throw new ArgumentException("非法运行状态。", nameof(status));
        var paths = GetDesignPaths(projectId, designId);
        JsonFileStore.Update<DesignManifest>(paths.DesignManifestPath, manifest =>
        {
            var run = manifest.Runs.FirstOrDefault(r =>
                string.Equals(r.RunId, runId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("运行记录不存在，无法更新状态。");
            run.Status = status;
            run.CompletedUtc = RunStatus.IsReviewable(status) ? null : DateTimeOffset.UtcNow;
            run.Error = error;
            run.Summary = summary;

            manifest.Status = manifest.Runs.Any(r => r.Status == RunStatus.Running) ? RunStatus.Running : status;
            manifest.LastError = error;
        });
    }

    public DesignManifest LoadDesign(string projectId, string designId)
    {
        var paths = GetDesignPaths(projectId, designId);
        var manifest = JsonFileStore.Read<DesignManifest>(paths.DesignManifestPath)
                       ?? throw new FileNotFoundException("Design manifest not found.", paths.DesignManifestPath);
        if (manifest.DesignId != designId || manifest.ProjectId != projectId) throw new InvalidDataException("设计清单 ID 与目录不一致。");
        manifest.SourceHash = manifest.SourceHash.ToLowerInvariant();
        if (manifest.ResolvedDsnPath is not null) PathBoundary.RequireWithin(paths.RawRoot, manifest.ResolvedDsnPath);
        foreach (var run in manifest.Runs)
        {
            var expected = run.RunId == "raw" ? paths : GetRunPaths(projectId, designId, run.RunId);
            foreach (var pair in new[] { (run.ExtractDirectory, expected.ExtractRoot), (run.ModelDirectory, expected.ModelRoot), (run.ChecksDirectory, expected.ChecksRoot) })
            {
                var full = PathBoundary.RequireWithin(Options.RootPath, pair.Item1);
                if (!full.Equals(Path.GetFullPath(pair.Item2), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("运行清单路径与工作区目录不一致。");
            }
        }
        return manifest;
    }

    public IReadOnlyList<DesignManifest> ListDesigns(string projectId)
    {
        var project = LoadProject(projectId);
        var paths = GetProjectPaths(projectId);
        var designs = new List<DesignManifest>();
        foreach (var designId in project.DesignIds)
        {
            try
            {
                var manifest = LoadDesign(projectId, designId);
                designs.Add(manifest);
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or ArgumentException)
            { DiagnosticLog.Write("Cannot read design " + designId, ex); }
        }

        return designs;
    }

    private void EnsureProjectReference(ProjectManifest project, string designId)
    {
        var paths = GetProjectPaths(project.ProjectId);
        JsonFileStore.Update<ProjectManifest>(paths.ProjectManifestPath, current =>
        {
            if (!current.DesignIds.Contains(designId, StringComparer.OrdinalIgnoreCase)) current.DesignIds.Add(designId);
            current.UpdatedUtc = DateTimeOffset.UtcNow;
        });
    }

    private static string CopyToRaw(string rawRoot, string sourcePath, string? targetName = null)
    {
        Directory.CreateDirectory(rawRoot);
        var targetPath = PathBoundary.RequireWithin(rawRoot, Path.Combine(rawRoot, targetName ?? Path.GetFileName(sourcePath)));
        var sourceInfo = new FileInfo(sourcePath);
        var targetInfo = new FileInfo(targetPath);

        if (!targetInfo.Exists || targetInfo.Length != sourceInfo.Length ||
            !FileHasher.ComputeSha256(targetPath).Equals(FileHasher.ComputeSha256(sourcePath), StringComparison.OrdinalIgnoreCase))
        {
            var temporary = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(sourcePath, temporary);
                if (targetInfo.Exists && targetInfo.IsReadOnly)
                    File.SetAttributes(targetPath, targetInfo.Attributes & ~FileAttributes.ReadOnly);
                File.Move(temporary, targetPath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        File.SetAttributes(targetPath, File.GetAttributes(targetPath) | FileAttributes.ReadOnly);
        return targetPath;
    }
}


