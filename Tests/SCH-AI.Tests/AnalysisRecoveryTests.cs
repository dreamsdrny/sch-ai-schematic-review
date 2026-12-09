using SchAi.Application;
using SchAi.Core.Models;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;

namespace SchAi.Tests;

public sealed class AnalysisRecoveryTests
{
    [Fact]
    public async Task MissingResumeRunReturnsBusinessErrorInsteadOfThrowing()
    {
        await InWorkspace(async (workspace, project, design) =>
        {
            var result = await new SchematicAnalysisService(workspace).RunAsync(project.ProjectId, design,
                new AnalysisRunOptions { ResumePdfRunId = "missing" });
            Assert.False(result.Success);
            Assert.Equal(AnalysisOutcome.Failed, result.Outcome);
            Assert.Contains("草稿", result.Error);
            Assert.Null(result.Run);
        });
    }

    [Fact]
    public async Task DraftSaveIsNotAnErrorAndSameRunCanResume()
    {
        await InWorkspace(async (workspace, project, design) =>
        {
            var run = workspace.CreateRun(project.ProjectId, design.DesignId);
            JsonFileStore.Write(Path.Combine(run.ExtractDirectory, "pdf-review.json"),
                new PdfReviewDocument { SourceHash = design.SourceHash.ToUpperInvariant() });
            workspace.CompleteRun(project.ProjectId, design.DesignId, run.RunId, "NeedsReview");
            var service = new SchematicAnalysisService(workspace);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var result = await service.RunAsync(project.ProjectId, design, new AnalysisRunOptions
                { ResumePdfRunId = run.RunId, ReviewPdfAsync = (_, _) => Task.FromResult(false) });
                Assert.Equal(AnalysisOutcome.DraftSaved, result.Outcome);
                Assert.Null(result.Error);
                Assert.Null(result.ReportPath);
                Assert.Equal("NeedsReview", workspace.LoadDesign(project.ProjectId, design.DesignId).Runs.Last().Status);
            }
            Assert.Equal(2, workspace.LoadDesign(project.ProjectId, design.DesignId).Runs.Count);
        });
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("path")]
    public async Task InvalidResumeDoesNotOpenReviewAndRemainsRecoverable(string failure)
    {
        await InWorkspace(async (workspace, project, design) =>
        {
            var run = workspace.CreateRun(project.ProjectId, design.DesignId);
            JsonFileStore.Write(Path.Combine(run.ExtractDirectory, "pdf-review.json"),
                new PdfReviewDocument { SourceHash = failure == "hash" ? "wrong" : design.SourceHash });
            workspace.CompleteRun(project.ProjectId, design.DesignId, run.RunId, "NeedsReview");
            if (failure == "path")
                JsonFileStore.Update<DesignManifest>(workspace.GetDesignPaths(project.ProjectId, design.DesignId).DesignManifestPath,
                    d => d.Runs.Last().ModelDirectory = Path.GetTempPath());
            var called = false;
            var result = await new SchematicAnalysisService(workspace).RunAsync(project.ProjectId, design,
                new AnalysisRunOptions { ResumePdfRunId = run.RunId, ReviewPdfAsync = (_, _) => { called = true; return Task.FromResult(false); } });
            Assert.False(called);
            Assert.Equal(AnalysisOutcome.Failed, result.Outcome);
            if (failure == "path")
                Assert.Throws<InvalidDataException>(() => workspace.LoadDesign(project.ProjectId, design.DesignId));
            else
                Assert.Equal("ReviewFailed", workspace.LoadDesign(project.ProjectId, design.DesignId).Runs.Last().Status);
        });
    }

    [Fact]
    public async Task PreCancelledAnalysisDoesNotCreateRunningRecord()
    {
        await InWorkspace(async (workspace, project, design) =>
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var result = await new SchematicAnalysisService(workspace).RunAsync(project.ProjectId, design,
                new AnalysisRunOptions(), cancellationToken: cancellation.Token);
            Assert.Equal(AnalysisOutcome.Cancelled, result.Outcome);
            Assert.Single(workspace.LoadDesign(project.ProjectId, design.DesignId).Runs);
        });
    }

    private static async Task InWorkspace(Func<WorkspaceManager, ProjectManifest, DesignManifest, Task> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "demo.pdf");
            File.WriteAllText(source, "%PDF-1.7\nreview fixture");
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = Path.Combine(directory, "workspace") });
            var project = workspace.CreateProject("recovery");
            var design = await workspace.ImportDesignAsync(project.ProjectId, source);
            await test(workspace, project, design);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, true);
        }
    }
}
