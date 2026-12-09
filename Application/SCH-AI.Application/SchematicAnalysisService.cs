using System.IO;
using SchAi.Adapter.Capture;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Application;

public sealed class AnalysisRunOptions
{
    public Func<string, CancellationToken, Task<bool>>? ReviewPdfAsync { get; set; }
    public string? ResumePdfRunId { get; set; }
    public string? ImpedanceRulesPath { get; set; }
    public string? ChecklistTemplatePath { get; set; }
    public string ReviewMembers { get; set; } = Environment.UserName;
    public string? ReportOutputPath { get; set; }
}

public enum AnalysisOutcome { Failed, Completed, DraftSaved, Cancelled }

public sealed class AnalysisRunResult
{
    public AnalysisOutcome Outcome { get; set; } = AnalysisOutcome.Failed;
    public bool Success { get; set; }
    public string? Error { get; set; }
    public DesignModel? Design { get; set; }
    public AnalysisResult? Analysis { get; set; }
    public DesignFacts? Facts { get; set; }
    public HighSpeedReport? HighSpeed { get; set; }
    public ChecklistRunResult? Checklist { get; set; }
    public string? ReportPath { get; set; }
    public DesignRunInfo? Run { get; set; }
}

public sealed class SchematicAnalysisService
{
    private readonly WorkspaceManager _workspace;
    private readonly CaptureTclAdapter _capture;
    private readonly PspiceSchExtractor _pspice;
    private readonly PdfSchematicExtractor _pdf;
    private readonly PythonParserRunner _parser;
    private readonly ChecklistTemplateReader _templateReader;
    private readonly ChecklistEvaluator _evaluator;
    private readonly ChecklistReportWriter _reportWriter;

    public SchematicAnalysisService(
        WorkspaceManager workspace,
        CadenceOptions? cadenceOptions = null,
        PythonParserOptions? parserOptions = null)
    {
        _workspace = workspace;
        var pythonOptions = parserOptions ?? new PythonParserOptions();
        _capture = new CaptureTclAdapter(cadenceOptions);
        _pspice = new PspiceSchExtractor(pythonOptions);
        _pdf = new PdfSchematicExtractor(pythonOptions);
        _parser = new PythonParserRunner(pythonOptions);
        _templateReader = new ChecklistTemplateReader();
        _evaluator = new ChecklistEvaluator();
        _reportWriter = new ChecklistReportWriter();
    }

    public Task<AnalysisRunResult> RunAsync(
        string projectId,
        DesignManifest design,
        AnalysisRunOptions options,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RunCoreAsync(projectId, design, options, progress, cancellationToken));

    private async Task<AnalysisRunResult> RunCoreAsync(
        string projectId,
        DesignManifest design,
        AnalysisRunOptions options,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = new AnalysisRunResult();
        var isPdf = string.Equals(design.SourceKind, "Pdf", StringComparison.OrdinalIgnoreCase);
        var resume = options.ResumePdfRunId is not null && isPdf;
        DesignRunInfo? run = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            design = _workspace.LoadDesign(projectId, design.DesignId);
            run = resume
                ? _workspace.LoadDesign(projectId, design.DesignId).Runs.FirstOrDefault(r => r.RunId == options.ResumePdfRunId &&
                    RunStatus.IsReviewable(r.Status))
                    ?? throw new InvalidOperationException("PDF 确认草稿不存在或状态已变化，请重新选择草稿或重新提取。")
                : _workspace.CreateRun(projectId, design.DesignId);
            result.Run = run;
            var expectedPaths = _workspace.GetRunPaths(projectId, design.DesignId, run.RunId);
            foreach (var pair in new[] { (run.ExtractDirectory, expectedPaths.ExtractRoot),
                         (run.ModelDirectory, expectedPaths.ModelRoot), (run.ChecksDirectory, expectedPaths.ChecksRoot) })
                if (!Path.GetFullPath(pair.Item1).Equals(Path.GetFullPath(pair.Item2), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("运行清单路径不属于当前工作区，已拒绝读写。");
            if (!Enum.TryParse<DesignFileKind>(design.SourceKind, true, out var kind) || !kind.IsSupported())
                throw new NotSupportedException("不支持的原理图类型。");
            using var sourceLease = design.ResolvedDsnPath is null ? null : new FileStream(design.ResolvedDsnPath,
                FileMode.Open, FileAccess.Read, FileShare.Read);
            if (design.ResolvedDsnPath is not null && !string.Equals(design.SourceHash,
                    await FileHasher.ComputeSha256Async(design.ResolvedDsnPath, cancellationToken), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("归档原理图 SHA256 与清单不一致，已停止分析。");
            if (resume)
            {
                var reviewPath = Path.Combine(run.ExtractDirectory, "pdf-review.json");
                // Hash must be checked even when an older editable draft requires GUI repair.
                using var reviewJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(reviewPath));
                var reviewHash = reviewJson.RootElement.GetProperty("sourceHash").GetString();
                if (!string.Equals(reviewHash, design.SourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("PDF 草稿与原理图 SHA256 不匹配，请重新提取。");
            }
            string? rulesSnapshot = null;
            if (!string.IsNullOrWhiteSpace(options.ImpedanceRulesPath))
            {
                if (!File.Exists(options.ImpedanceRulesPath))
                    throw new FileNotFoundException("阻抗/速率规则文件不存在，请重新选择。", options.ImpedanceRulesPath);
                rulesSnapshot = Path.Combine(run.ExtractDirectory, "impedance-rules.json");
                if (!Path.GetFullPath(options.ImpedanceRulesPath).Equals(Path.GetFullPath(rulesSnapshot), StringComparison.OrdinalIgnoreCase))
                    File.Copy(options.ImpedanceRulesPath, rulesSnapshot, overwrite: true);
                progress?.Report("项目阻抗规则已归档: " + rulesSnapshot);
            }
            ChecklistTemplateInfo? template = null;
            if (!string.IsNullOrWhiteSpace(options.ChecklistTemplatePath))
            {
                template = await Task.Run(() => _templateReader.Read(options.ChecklistTemplatePath), cancellationToken);
                progress?.Report($"Checklist profile: {template.ProfileId}, items={template.Items.Count}");
                if (Path.GetExtension(options.ChecklistTemplatePath).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                    progress?.Report(ChecklistWorkbook.LegacyNotice);
            }
            if (!string.IsNullOrWhiteSpace(options.ReportOutputPath))
            {
                ReportPathValidator.Validate(options.ReportOutputPath, new[] { design.SourcePath, options.ChecklistTemplatePath, design.ResolvedDsnPath }
                    .Concat(ReportHistory.Paths(_workspace.GetProjectPaths(projectId).ProjectRoot)).ToArray());
            }
            var isPspice = design.SourceKind.Equals("Sch", StringComparison.OrdinalIgnoreCase);
            var source = new DesignSource(
                design.SourcePath,
                kind,
                design.ResolvedDsnPath,
                design.SourceSize,
                design.SourceHash);

            progress?.Report(isPdf ? $"[1/4] PDF 文字/矢量/OCR 与连线候选提取 {design.SourceFileName} ..." : isPspice
                ? $"[1/4] PSpice .sch extracting {design.SourceFileName} ..."
                : $"[1/4] Capture Tcl extracting {design.SourceFileName} ...");

            var extraction = resume
                ? new ExtractionResult { Success = true, ExtractDirectory = run.ExtractDirectory }
                : isPdf
                ? await _pdf.ExtractAsync(source, run.ExtractDirectory, cancellationToken)
                : isPspice
                ? await _pspice.ExtractAsync(source, run.ExtractDirectory, cancellationToken)
                : await _capture.ExtractAsync(source, run.ExtractDirectory, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!extraction.Success)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Error = extraction.Error ??
                    (isPspice ? "PSpice .sch extraction failed." : "Capture extraction failed.");
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, RunStatus.ExtractFailed, result.Error);
                progress?.Report("[ERROR] " + result.Error);
                return result;
            }

            if (isPdf)
            {
                var reviewPath = Path.Combine(run.ExtractDirectory, "pdf-review.json");
                progress?.Report("PDF 候选已提取，等待人工确认；未批准关系不会进入网表。");
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, RunStatus.NeedsReview);
                if (options.ReviewPdfAsync is null || !await options.ReviewPdfAsync(reviewPath, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Outcome = AnalysisOutcome.DraftSaved;
                    progress?.Report($"PDF 草稿已保留，未生成检查报告。可下次继续确认: {reviewPath}");
                    return result;
                }
                extraction = await _pdf.ApplyReviewAsync(source, run.ExtractDirectory, reviewPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!extraction.Success)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Error = extraction.Error;
                    _workspace.CompleteRun(projectId, design.DesignId, run.RunId, RunStatus.ReviewFailed, result.Error);
                    return result;
                }
            }

            progress?.Report(
                $"[2/4] Extracted pages={Count(extraction, "pageCount")}, " +
                $"components={Count(extraction, "componentCount")}, " +
                $"pins={Count(extraction, "pinCount")}, nets={Count(extraction, "netCount")}.");

            var parse = await _parser.RunAsync(
                run.ExtractDirectory,
                run.ModelDirectory,
                design.DesignId,
                design.SourceHash,
                design.SourcePath,
                design.DisplayName,
                cancellationToken, rulesSnapshot);
            cancellationToken.ThrowIfCancellationRequested();

            if (!parse.Success)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Error = parse.Error ?? "Python parser failed.";
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, isPdf ? RunStatus.ReviewFailed : RunStatus.ParseFailed, result.Error);
                progress?.Report("[ERROR] " + result.Error);
                return result;
            }

            var designModel = JsonFileStore.Read<DesignModel>(Path.Combine(run.ModelDirectory, "design.json"));
            var analysis = JsonFileStore.Read<AnalysisResult>(Path.Combine(run.ModelDirectory, "analysis.json"));
            var facts = JsonFileStore.Read<DesignFacts>(Path.Combine(run.ModelDirectory, "facts.json"))
                        ?? new DesignFacts();
            var highspeed = JsonFileStore.Read<HighSpeedReport>(Path.Combine(run.ModelDirectory, "highspeed.json"));
            if (designModel is null || analysis is null)
            {
                result.Error = "Parser output is missing design.json or analysis.json.";
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, isPdf ? RunStatus.ReviewFailed : RunStatus.ParseFailed, result.Error);
                progress?.Report("[ERROR] " + result.Error);
                return result;
            }

            result.Design = designModel;
            result.Analysis = analysis;
            result.Facts = facts;
            result.HighSpeed = highspeed;

            progress?.Report(
                $"[3/4] Model: pages={designModel.Summary.PageCount}, " +
                $"components={designModel.Summary.ComponentCount}, " +
                $"pins={designModel.Summary.PinCount}, nets={designModel.Summary.NetCount}, " +
                $"ICs={designModel.Summary.IcCount}, findings={analysis.Findings.Count}.");

            if (template is not null)
            {
                progress?.Report("[4/4] Evaluating checklist and writing Excel report ...");
                var templatePath = options.ChecklistTemplatePath!;
                var project = _workspace.LoadProject(projectId);
                var checklist = _evaluator.Evaluate(
                    designModel,
                    analysis,
                    template,
                    templatePath,
                    facts, highspeed);

                Directory.CreateDirectory(run.ChecksDirectory);

                var reportPath = string.IsNullOrWhiteSpace(options.ReportOutputPath)
                    ? Path.Combine(run.ChecksDirectory, Path.GetFileNameWithoutExtension(options.ChecklistTemplatePath) + "-filled.xlsx")
                    : Path.GetFullPath(options.ReportOutputPath);
                if (reportPath.Equals(Path.GetFullPath(design.SourcePath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("报告不能覆盖原理图源文件。");
                await Task.Run(() => ReportCommitter.Commit(reportPath, Path.Combine(run.ChecksDirectory, "checklist-results.json"), checklist,
                    staged => _reportWriter.Write(templatePath, staged, project.Name, options.ReviewMembers,
                    designModel, analysis, checklist, facts,
                    isPdf ? JsonFileStore.Read<PdfReviewDocument>(Path.Combine(run.ExtractDirectory, "pdf-review.json")) : null,
                    highspeed, cancellationToken), cancellationToken), cancellationToken);

                result.Checklist = checklist;
                result.ReportPath = reportPath;
                progress?.Report(
                    $"[4/4] Checklist written: {reportPath} " +
                    $"(Pass={checklist.Summary.Pass}, Fail={checklist.Summary.Fail}, " +
                    $"Warning={checklist.Summary.Warning}, Review={checklist.Summary.Review}, " +
                    $"Unknown={checklist.Summary.Unknown}, Manual={checklist.Summary.Manual}).");
            }
            else
            {
                progress?.Report("[4/4] Checklist template not provided; skipped Excel report.");
            }

            _workspace.CompleteRun(
                projectId,
                design.DesignId,
                run.RunId,
                RunStatus.Completed,
                null,
                designModel.Summary);
            result.Success = true;
            result.Outcome = AnalysisOutcome.Completed;
            return result;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write("分析编排", ex);
            var cancelled = ex is OperationCanceledException;
            result.Outcome = cancelled ? AnalysisOutcome.Cancelled : AnalysisOutcome.Failed;
            result.Error = ex.Message;
            if (run is not null)
            {
                var status = isPdf && File.Exists(Path.Combine(run.ExtractDirectory, "pdf-review.json"))
                    ? RunStatus.ReviewFailed : cancelled ? RunStatus.Cancelled : RunStatus.Failed;
                try { _workspace.CompleteRun(projectId, design.DesignId, run.RunId, status, ex.Message); }
                catch (Exception stateError) { progress?.Report("[ERROR] 保存运行状态失败: " + stateError); }
            }
            progress?.Report("[ERROR] " + ex);
            return result;
        }
    }

    private static int Count(ExtractionResult extraction, string key) =>
        extraction.Counts.TryGetValue(key, out var value) ? value : 0;
}



