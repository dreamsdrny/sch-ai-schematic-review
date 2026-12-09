using SchAi.Application;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;
using SchAi.Reports.Checklist;

if (args.Length != 4) throw new ArgumentException("Usage: <source> <new-artifacts-directory> <python-exe> <parser-root>");
var source = Path.GetFullPath(args[0]);
var artifacts = Path.GetFullPath(args[1]);
if (Directory.Exists(artifacts)) throw new IOException("Smoke tests require a new artifacts directory.");
Directory.CreateDirectory(artifacts);
var before = FileHasher.ComputeSha256(source);
var template = ApplicationPaths.FindChecklistTemplate(ChecklistProfiles.RevA13FileName) ?? throw new FileNotFoundException("Checklist template");
var templateHash = FileHasher.ComputeSha256(template);
var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = Path.Combine(artifacts, "workspace") });
var project = workspace.CreateProject("Smoke test");
var design = await workspace.ImportDesignAsync(project.ProjectId, source);
var service = new SchematicAnalysisService(workspace, parserOptions: new PythonParserOptions
{ PythonExecutable = args[2], ParserRoot = args[3] });
var result = await service.RunAsync(project.ProjectId, design, new AnalysisRunOptions
{ ChecklistTemplatePath = template, ReportOutputPath = Path.Combine(artifacts, "report.xlsx") });
if (design.SourceKind == "Pdf")
{
    if (result.Outcome != AnalysisOutcome.DraftSaved || result.ReportPath is not null)
        throw new InvalidDataException(result.Error ?? "Unreviewed PDF must not generate report");
}
else
{
    if (!result.Success || result.Checklist?.Items.Count != 102) throw new InvalidDataException(result.Error ?? "Missing report items");
    using var report = ChecklistWorkbook.Open(result.ReportPath!);
    if (report.Worksheet("SCH-AI Checklist").LastRowUsed()!.RowNumber() != 103) throw new InvalidDataException("Report rows");
    var netIds = result.Design!.Nets.Select(n => n.Id).ToHashSet();
    var componentIds = result.Design.Components.Select(c => c.Id).ToHashSet();
    foreach (var finding in result.Analysis!.Findings)
        if (finding.NetId is not null && !netIds.Contains(finding.NetId) ||
            finding.ComponentId is not null && !componentIds.Contains(finding.ComponentId)) throw new InvalidDataException("Invalid finding ID");
    var initialJson = Path.Combine(result.Run!.ChecksDirectory, "checklist-results.json");
    var initialHash = FileHasher.ComputeSha256(initialJson);
    await ReportExportService.ExportAsync(template, Path.Combine(artifacts, "re-export.xls"), project.Name, "smoke",
        result.Design, result.Analysis, result.Run, result.Facts, result.HighSpeed);
    if (FileHasher.ComputeSha256(initialJson) != initialHash) throw new InvalidDataException("Re-export changed original history");
}
if (FileHasher.ComputeSha256(source) != before || FileHasher.ComputeSha256(template) != templateHash)
    throw new InvalidDataException("Input bytes changed");
JsonFileStore.Write(Path.Combine(artifacts, "summary.json"), new
{ success = true, source, outcome = result.Outcome.ToString(), report = result.ReportPath, sourceHash = before,
  templateHash, summary = result.Design?.Summary, checklistCount = result.Checklist?.Items.Count,
  notes = "Separate workspace; xlsx report and xls re-export; input/hash/history/ID checks" });
Console.WriteLine($"Smoke passed: {source} ({result.Outcome})");
