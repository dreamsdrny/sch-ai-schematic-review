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

public sealed class AnalysisRunResult
{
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

    public async Task<AnalysisRunResult> RunAsync(
        string projectId,
        DesignManifest design,
        AnalysisRunOptions options,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = new AnalysisRunResult();
        var resume = options.ResumePdfRunId is not null && design.SourceKind.Equals("Pdf", StringComparison.OrdinalIgnoreCase);
        var run = resume
            ? _workspace.LoadDesign(projectId, design.DesignId).Runs.First(r => r.RunId == options.ResumePdfRunId &&
                r.Status is "NeedsReview" or "ReviewFailed")
            : _workspace.CreateRun(projectId, design.DesignId);
        result.Run = run;

        try
        {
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
                var output = Path.GetFullPath(options.ReportOutputPath);
                if (Path.GetExtension(output).ToLowerInvariant() is not (".xlsx" or ".xls"))
                    throw new NotSupportedException("报告格式必须为 .xlsx 或 .xls。");
                if (new[] { design.SourcePath, options.ChecklistTemplatePath, design.ResolvedDsnPath }
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Any(p => Path.GetFullPath(p!).Equals(output, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("报告不能覆盖原理图或检查表模板。");
            }
            var isPspice = design.SourceKind.Equals("Sch", StringComparison.OrdinalIgnoreCase);
            var isPdf = design.SourceKind.Equals("Pdf", StringComparison.OrdinalIgnoreCase);
            var source = new DesignSource(
                design.SourcePath,
                Enum.TryParse<DesignFileKind>(design.SourceKind, out var kind)
                    ? kind
                    : DesignFileKind.Unsupported,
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
            if (!extraction.Success)
            {
                result.Error = extraction.Error ??
                    (isPspice ? "PSpice .sch extraction failed." : "Capture extraction failed.");
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "ExtractFailed", result.Error);
                progress?.Report("[ERROR] " + result.Error);
                return result;
            }

            if (isPdf)
            {
                var reviewPath = Path.Combine(run.ExtractDirectory, "pdf-review.json");
                progress?.Report("PDF 候选已提取，等待人工确认；未批准关系不会进入网表。");
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "NeedsReview");
                if (options.ReviewPdfAsync is null || !await options.ReviewPdfAsync(reviewPath, cancellationToken))
                {
                    result.Error = $"PDF 尚未人工确认，未生成检查报告。候选与预览保存在 {reviewPath}";
                    return result;
                }
                extraction = await _pdf.ApplyReviewAsync(source, run.ExtractDirectory, reviewPath, cancellationToken);
                if (!extraction.Success)
                {
                    result.Error = extraction.Error;
                    _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "ReviewFailed", result.Error);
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

            if (!parse.Success)
            {
                result.Error = parse.Error ?? "Python parser failed.";
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "ParseFailed", result.Error);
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
                _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "ParseFailed", result.Error);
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
                await Task.Run(() => _reportWriter.Write(
                    templatePath, reportPath, project.Name, options.ReviewMembers,
                    designModel, analysis, checklist, facts,
                    isPdf ? JsonFileStore.Read<PdfReviewDocument>(Path.Combine(run.ExtractDirectory, "pdf-review.json")) : null,
                    highspeed), cancellationToken);

                checklist.ReportPath = reportPath;
                JsonFileStore.Write(Path.Combine(run.ChecksDirectory, "checklist-results.json"), checklist);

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
                "Completed",
                null,
                designModel.Summary);
            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            _workspace.CompleteRun(projectId, design.DesignId, run.RunId, "Failed", ex.Message);
            progress?.Report("[ERROR] " + ex);
            return result;
        }
    }

    private static int Count(ExtractionResult extraction, string key) =>
        extraction.Counts.TryGetValue(key, out var value) ? value : 0;
}



