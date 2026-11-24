using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;
using SchAi.Engine.Checklist;
using SchAi.Reports.Checklist;

namespace SchAi.Tests;

public sealed class PdfSupportTests
{
    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".xls")]
    public void PdfReport_PreservesInputAndExportsReviewAuditWithoutOk(string extension)
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-pdf-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var templatePath = Path.Combine(root, "template.xlsx");
            using (var templateWorkbook = new XLWorkbook())
            {
                var sheet = templateWorkbook.AddWorksheet("check list");
                sheet.Cell(4, 2).Value = 1;
                sheet.Cell(4, 4).Value = "Net connectivity";
                sheet.Cell(4, 5).Value = "OK";
                sheet.Cell(4, 7).Value = "human check";
                templateWorkbook.SaveAs(templatePath);
            }
            var original = File.ReadAllBytes(templatePath);
            var template = new ChecklistTemplateReader().Read(templatePath);
            var design = new DesignModel { SourceKind = "Pdf", HumanReviewed = true, ExtractionConfidence = "Low", Reviewer = "engineer", PendingReviewCount = 1 };
            var analysis = new AnalysisResult();
            var result = new ChecklistEvaluator().Evaluate(design, analysis, template, templatePath);
            var review = new PdfReviewDocument
            {
                Reviewer = "engineer", SourceHash = "test-hash", Completed = true,
                Candidates = { new PdfReviewCandidate { Id = "pin1", Page = 1, Kind = "pin", Decision = "Accepted", X = 10, Y = 20 },
                    new PdfReviewCandidate { Id = "wire2", Page = 1, Kind = "wire", Decision = "Pending" } }
            };
            var output = Path.Combine(root, "report" + extension);
            new ChecklistReportWriter().Write(templatePath, output, "PDF test", "engineer", design, analysis, result, pdfReview: review);
            using var workbook = ChecklistWorkbook.Open(output);
            Assert.Equal(string.Empty, workbook.Worksheet("check list").Cell(4, 5).GetString());
            Assert.Equal(string.Empty, workbook.Worksheet("check list").Cell(4, 7).GetString());
            Assert.Contains("PDF", workbook.Worksheet("check list").Cell(4, 6).GetString());
            Assert.Equal("Accepted", workbook.Worksheet("SCH-AI PDF Review").Cell(5, 4).GetString());
            Assert.Equal("Pending", workbook.Worksheet("SCH-AI PDF Review").Cell(6, 4).GetString());
            Assert.Equal(original, File.ReadAllBytes(templatePath));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PdfImport_VerifiesSignatureArchivesReadOnlyAndIsolatesRuns()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-pdf-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "schematic.PDF");
            await File.WriteAllTextAsync(source, "not a PDF");
            Assert.Throws<NotSupportedException>(() => DesignFileDetector.Detect(source));
            await File.WriteAllBytesAsync(source, Encoding.ASCII.GetBytes("%PDF-1.7\nfixture"));
            var original = await File.ReadAllBytesAsync(source);
            var detected = DesignFileDetector.Detect(source);
            Assert.Equal(DesignFileKind.Pdf, detected.Kind);
            Assert.True(detected.Kind.IsSupported());
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = Path.Combine(root, "workspace") });
            var project = workspace.CreateProject("PDF test");
            var design = await workspace.ImportDesignAsync(project.ProjectId, source);
            Assert.Equal("Pdf", design.SourceKind);
            Assert.Equal("Imported", design.Status);
            Assert.EndsWith(".PDF", design.ResolvedDsnPath);
            Assert.True(new FileInfo(design.ResolvedDsnPath!).IsReadOnly);
            Assert.Equal(original, await File.ReadAllBytesAsync(source));
            var first = workspace.CreateRun(project.ProjectId, design.DesignId);
            var second = workspace.CreateRun(project.ProjectId, design.DesignId);
            Assert.NotEqual(first.ExtractDirectory, second.ExtractDirectory);
            Assert.EndsWith(first.RunId, first.ExtractDirectory);
            Assert.EndsWith(second.RunId, second.ModelDirectory);
            Assert.True(Directory.Exists(first.ChecksDirectory));
            workspace.CompleteRun(project.ProjectId, design.DesignId, first.RunId, "NeedsReview");
            Assert.Contains(workspace.LoadDesign(project.ProjectId, design.DesignId).Runs, r => r.Status == "NeedsReview");
        }
        finally
        {
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(false, CheckStatus.Unknown)]
    [InlineData(true, CheckStatus.Review)]
    public void PdfChecklist_NeverPassesPartialGraph(bool reviewed, CheckStatus expected)
    {
        var design = new DesignModel
        {
            SourceKind = "Pdf", HumanReviewed = reviewed, ExtractionConfidence = "Low", PendingReviewCount = 2,
            Components = { new ComponentModel { RefDes = "U1" } },
            Pins = { new PinModel { RefDes = "U1" } }, Nets = { new NetModel { Name = "N1" } }
        };
        var template = new ChecklistTemplateInfo
        {
            ProfileId = ChecklistProfiles.Legacy,
            Items = { new ChecklistItem { Row = 4, Number = 1, Content = "Net connectivity" } }
        };
        var result = new ChecklistEvaluator().Evaluate(design, new AnalysisResult(), template, "template.xlsx");
        Assert.Equal(expected, result.Items[0].Status);
        Assert.Contains("PDF", result.Items[0].Note);
        Assert.Equal(0, result.Summary.Pass);
        Assert.Equal(0, result.Summary.Fail);
        Assert.Equal(0, result.Summary.NotApplicable);
    }

    [Fact]
    public void PdfReviewSerialization_RoundTripsGeometryWithoutDiscardingExtensionData()
    {
        const string json = """
            {"schemaVersion":"schai/pdf-review/1.0","pages":[{"number":1,"name":"PDF-1","segments":[{"a":[10,20],"b":[30,20]}],"words":[{"text":"U1"}]}],
             "candidates":[{"id":"wire-1","page":1,"kind":"wire","decision":"Pending","x":10,"y":20,"x2":30,"y2":20,"segmentIndex":0,"bodyBox":null}]}
            """;
        var review = JsonSerializer.Deserialize<PdfReviewDocument>(json, JsonFileStore.Options)!;
        review.Candidates[0].Decision = "Accepted";
        var rewritten = JsonSerializer.Serialize(review, JsonFileStore.Options);
        using var document = JsonDocument.Parse(rewritten);
        Assert.Equal(10, document.RootElement.GetProperty("pages")[0].GetProperty("segments")[0].GetProperty("a")[0].GetInt32());
        Assert.Equal(0, document.RootElement.GetProperty("candidates")[0].GetProperty("segmentIndex").GetInt32());
        Assert.Equal(30, document.RootElement.GetProperty("candidates")[0].GetProperty("x2").GetDouble());
        Assert.Equal("Accepted", document.RootElement.GetProperty("candidates")[0].GetProperty("decision").GetString());
    }
}
