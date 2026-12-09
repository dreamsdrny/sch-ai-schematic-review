using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;

namespace SchAi.Tests;

public sealed class InputBoundaryTests
{
    [Theory]
    [InlineData("{\"schemaVersion\":\"sch-data/2.0\"}")]
    [InlineData("{\"components\":null}")]
    [InlineData("{\"sourceHash\":null}")]
    [InlineData("{\"SchemaVersion\":\"sch-data/2.0\"}")]
    [InlineData("{\"schemaVersion\":\"sch-data/1.0\",\"SchemaVersion\":\"sch-data/2.0\"}")]
    public void InvalidModelContractIsRejected(string json) => Assert.Throws<InvalidDataException>(() => JsonContract.Validate<DesignModel>(json));

    [Theory]
    [InlineData("{\"findings\":[{\"status\":\"Typo\"}]}")]
    [InlineData("{\"findings\":[{\"severity\":\"Typo\"}]}")]
    public void InvalidEnumsAreRejected(string json) => Assert.Throws<InvalidDataException>(() => JsonContract.Validate<AnalysisResult>(json));

    [Theory]
    [InlineData("{\"candidates\":[{\"bbox\":null}]}")]
    [InlineData("{\"candidates\":[{\"bbox\":[0,1,2]}]}")]
    [InlineData("{\"candidates\":[{\"decision\":\"Typo\"}]}")]
    public void InvalidReviewIsRejected(string json) => Assert.Throws<InvalidDataException>(() => JsonContract.Validate<PdfReviewDocument>(json));

    [Fact]
    public async Task SnapshotHashMatchesCopiedBytesAndCancellationLeavesNoTemporaryFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source.sch");
            File.WriteAllText(source, "*version 6.0\n");
            await using (var snapshot = await SourceSnapshot.CreateAsync(source, root, default))
            {
                Assert.Equal(FileHasher.ComputeSha256(snapshot.Path), snapshot.Sha256);
                Assert.Equal(new FileInfo(source).Length, snapshot.Size);
                File.WriteAllText(source, "*version 6.1\n");
                Assert.NotEqual(FileHasher.ComputeSha256(source), snapshot.Sha256);
            }
            using var token = new CancellationTokenSource();
            token.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SourceSnapshot.CreateAsync(source, root, token.Token));
            Assert.Single(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PrefixSiblingAndReservedIdsAreRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "workspace");
        Assert.Throws<InvalidDataException>(() => PathBoundary.RequireWithin(root, root + "-outside\\file.json"));
        Assert.Throws<ArgumentException>(() => new WorkspacePaths(root, "CON"));
    }

    [Fact]
    public void ResourcesDoNotFollowCurrentDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-untrusted-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "IO", "Parser", "schai_parser"));
        var original = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = root;
            Assert.DoesNotContain(root, ApplicationPaths.FindParserRoot()!);
        }
        finally { Environment.CurrentDirectory = original; Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ConcurrentImportPreservesExistingRunAndRejectsSameLengthArchiveTampering()
    {
        var root = Path.Combine(Path.GetTempPath(), "schai-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "demo.sch");
            File.WriteAllText(source, "*version 6.0\n@parts\n");
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = Path.Combine(root, "workspace") });
            var project = workspace.CreateProject("test");
            var imports = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => workspace.ImportDesignAsync(project.ProjectId, source)));
            Assert.Single(imports.Select(d => d.DesignId).Distinct());
            Assert.Single(workspace.LoadProject(project.ProjectId).DesignIds);
            var design = imports[0];
            workspace.CreateRun(project.ProjectId, design.DesignId);
            await workspace.ImportDesignAsync(project.ProjectId, source);
            Assert.Equal(2, workspace.LoadDesign(project.ProjectId, design.DesignId).Runs.Count);
            File.SetAttributes(design.ResolvedDsnPath!, FileAttributes.Normal);
            File.WriteAllText(design.ResolvedDsnPath!, "*version 6.1\n@parts\n");
            await Assert.ThrowsAsync<InvalidDataException>(() => workspace.ImportDesignAsync(project.ProjectId, source));
        }
        finally
        {
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
