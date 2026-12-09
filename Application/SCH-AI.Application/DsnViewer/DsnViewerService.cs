using System.IO;
using SchAi.Adapter.Capture;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;

namespace SchAi.Application.DsnViewer;

public sealed class DsnViewerOpenResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public DsnViewerDocument? Document { get; set; }

    /// <summary>Extraction that satisfied the request: "reuse" or "new".</summary>
    public string Source { get; set; } = string.Empty;
}

/// <summary>
/// Opens OrCAD Capture designs (.dsn/.opj/.dsh) for read-only viewing.
/// Reuses any matching workspace extraction; otherwise runs the Cadence Tcl
/// extraction into a fresh run directory. Source files are never modified.
/// </summary>
public sealed class DsnViewerService
{
    private readonly WorkspaceManager _workspace;
    private readonly CaptureTclAdapter _capture;
    private readonly CadenceOptions _cadence;

    public DsnViewerService(WorkspaceManager workspace, CadenceOptions? cadenceOptions = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _cadence = cadenceOptions ?? new CadenceOptions();
        _capture = new CaptureTclAdapter(_cadence);
    }

    public Task<DsnViewerOpenResult> OpenAsync(
        string designPath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => OpenCore(designPath, progress, cancellationToken), cancellationToken);

    private DsnViewerOpenResult OpenCore(
        string designPath,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var result = new DsnViewerOpenResult();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var detected = DesignFileDetector.Detect(designPath);
            if (detected.Kind is not (DesignFileKind.Dsn or DesignFileKind.Opj or DesignFileKind.Dsh))
            {
                result.Error = detected.Kind == DesignFileKind.Sch
                    ? "PSpice .sch 不属于 OrCAD Capture 数据库，浏览器无法打开；请选择 .dsn/.opj/.dsh。"
                    : "请选择 .dsn / .opj / .dsh 原理图文件。";
                return result;
            }

            var hashSource = detected.Kind == DesignFileKind.Opj && detected.ResolvedDsnPath is not null
                ? detected.ResolvedDsnPath
                : detected.FilePath;
            var hash = FileHasher.ComputeSha256(hashSource);

            progress?.Report("[DSN] 正在查找已有提取数据 ...");
            var existing = FindExistingExtraction(hash, preferGeometry: true) ??
                FindExistingExtraction(hash, preferGeometry: false);
            if (existing is not null)
            {
                progress?.Report($"[DSN] 复用已有提取: {existing}");
                var document = DsnExtractionReader.Read(existing);
                document.SourceFile = detected.FilePath;
                ApplyDisplayNames(document, detected);
                result.Success = true;
                result.Document = document;
                result.Source = "reuse";
                return result;
            }

            if (!_cadence.IsValid)
            {
                result.Error =
                    "未找到 Cadence Capture Tcl 环境，且工作区中没有该设计的提取数据。请安装 Cadence SPB（或设置 CDS_INST_DIR）后重试；已分析过的设计可直接复用提取结果。" +
                    $" InstallRoot={_cadence.InstallRoot}";
                return result;
            }

            var extracted = ExtractForViewing(detected, hash, progress, cancellationToken);
            if (extracted is null)
            {
                result.Error = "提取失败，请查看运行日志（提取目录内 process.log）。";
                return result;
            }

            var view = DsnExtractionReader.Read(extracted);
            view.SourceFile = detected.FilePath;
            ApplyDisplayNames(view, detected);
            result.Success = true;
            result.Document = view;
            result.Source = "new";
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>The Tcl design.json reports the resolved .dsn path as the design name; keep a clean display name.</summary>
    private static void ApplyDisplayNames(DsnViewerDocument document, DesignSource detected)
    {
        var name = document.DesignName;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains('/') ||
            string.Equals(name, document.SourceFile, StringComparison.OrdinalIgnoreCase))
        {
            document.DesignName = detected.DesignBaseName;
        }
    }

    public DsnViewerDocument? ReadFromExtraction(string extractDirectory)
    {
        try
        {
            return DsnExtractionReader.Read(extractDirectory);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? FindExistingExtraction(string sourceHash, bool preferGeometry)
    {
        string? best = null;
        var bestTime = DateTimeOffset.MinValue;
        foreach (var project in _workspace.ListProjects())
        {
            foreach (var design in _workspace.ListDesigns(project.ProjectId))
            {
                if (!string.Equals(design.SourceHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var run in design.Runs)
                {
                    if (run.RunId == "raw" || string.IsNullOrEmpty(run.ExtractDirectory) ||
                        !Directory.Exists(run.ExtractDirectory))
                    {
                        continue;
                    }

                    var marker = Path.Combine(run.ExtractDirectory, preferGeometry ? "graphics.jsonl" : "components.jsonl");
                    if (!File.Exists(marker))
                    {
                        continue;
                    }

                    var time = run.CompletedUtc ?? run.StartedUtc;
                    if (time >= bestTime)
                    {
                        bestTime = time;
                        best = run.ExtractDirectory;
                    }
                }
            }
        }

        return best;
    }

    private string? ExtractForViewing(
        DesignSource detected,
        string sourceHash,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var projectId = WorkspacePaths.BuildProjectId(Path.GetFileNameWithoutExtension(detected.FilePath));
        var project = _workspace.ListProjects().FirstOrDefault(p => p.ProjectId == projectId);
        if (project is null)
        {
            project = _workspace.CreateProject(Path.GetFileNameWithoutExtension(detected.FilePath));
        }

        var design = _workspace.ListDesigns(project.ProjectId)
            .FirstOrDefault(d => string.Equals(d.SourceHash, sourceHash, StringComparison.OrdinalIgnoreCase));
        design ??= _workspace.ImportDesignAsync(project.ProjectId, detected.FilePath, cancellationToken)
            .GetAwaiter().GetResult();
        if (string.IsNullOrEmpty(design.ResolvedDsnPath) || !File.Exists(design.ResolvedDsnPath))
        {
            CompleteViewerRun(project.ProjectId, design.DesignId, null, RunStatus.ExtractFailed,
                "No .dsn was resolved for viewing.");
            return null;
        }

        var run = _workspace.CreateRun(project.ProjectId, design.DesignId);
        progress?.Report($"[DSN] Capture Tcl 提取 {detected.FileName} ...");
        var source = new DesignSource(
            design.SourcePath,
            detected.Kind,
            design.ResolvedDsnPath,
            detected.FileSize,
            sourceHash);
        var extraction = _capture.ExtractAsync(source, run.ExtractDirectory, cancellationToken)
            .GetAwaiter().GetResult();
        if (!extraction.Success)
        {
            CompleteViewerRun(project.ProjectId, design.DesignId, run.RunId, RunStatus.ExtractFailed,
                extraction.Error ?? "Capture extraction failed.");
            progress?.Report("[DSN][ERROR] " + (extraction.Error ?? "Capture extraction failed."));
            return null;
        }

        CompleteViewerRun(project.ProjectId, design.DesignId, run.RunId, RunStatus.Completed, null,
            new DesignSummary
            {
                PageCount = extraction.Counts.GetValueOrDefault("pageCount"),
                ComponentCount = extraction.Counts.GetValueOrDefault("componentCount"),
                PinCount = extraction.Counts.GetValueOrDefault("pinCount"),
                NetCount = extraction.Counts.GetValueOrDefault("netCount")
            });
        progress?.Report($"[DSN] 提取完成: pages={extraction.Counts.GetValueOrDefault("pageCount")}, " +
            $"components={extraction.Counts.GetValueOrDefault("componentCount")}");
        return run.ExtractDirectory;
    }

    private void CompleteViewerRun(
        string projectId,
        string designId,
        string? runId,
        string status,
        string? error,
        DesignSummary? summary = null)
    {
        try
        {
            if (runId is null)
            {
                // Record the failure on the design manifest itself when no run exists yet.
                _workspace.CompleteRun(projectId, designId, "raw", status, error);
                return;
            }
            _workspace.CompleteRun(projectId, designId, runId, status, error, summary);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("DSN 浏览器运行状态", ex);
        }
    }
}
