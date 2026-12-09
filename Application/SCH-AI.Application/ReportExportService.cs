using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Application;

public static class ReportExportService
{
    public static Task<ChecklistRunResult> ExportAsync(string templatePath, string outputPath, string projectName,
        string reviewers, DesignModel design, AnalysisResult analysis, DesignRunInfo run,
        DesignFacts? facts, HighSpeedReport? highSpeed, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var original = JsonFileStore.Read<ChecklistRunResult>(Path.Combine(run.ChecksDirectory, "checklist-results.json"));
        var history = Directory.Exists(run.ChecksDirectory)
            ? Directory.GetFiles(run.ChecksDirectory, "checklist-export-*.json")
                .Select(p => JsonFileStore.Read<ChecklistRunResult>(p)?.ReportPath).ToArray() : Array.Empty<string?>();
        ReportPathValidator.Validate(outputPath, new[] { templatePath, design.SourceFile, original?.ReportPath }.Concat(history).ToArray());
        var template = new ChecklistTemplateReader().Read(templatePath);
        var evaluated = new ChecklistEvaluator().Evaluate(design, analysis, template, templatePath, facts, highSpeed);
        var export = PathBoundary.RequireWithin(run.ChecksDirectory,
            Path.Combine(run.ChecksDirectory, "checklist-export-" + Guid.NewGuid().ToString("N") + ".json"));
        ReportCommitter.Commit(outputPath, export, evaluated, staged => new ChecklistReportWriter().Write(templatePath,
            staged, projectName, reviewers, design, analysis, evaluated, facts,
            design.SourceKind == "Pdf" ? JsonFileStore.Read<PdfReviewDocument>(Path.Combine(run.ExtractDirectory, "pdf-review.json")) : null,
            highSpeed, cancellationToken), cancellationToken);
        return evaluated;
    });
}
