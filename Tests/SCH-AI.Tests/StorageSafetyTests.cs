using SchAi.Core.Models;
using SchAi.Data.Storage;
using SchAi.Data.Workspace;

namespace SchAi.Tests;

public sealed class StorageSafetyTests
{
    [Fact]
    public async Task CancelledOrInvalidWritePreservesPreviousJson()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "data.json");
            JsonFileStore.Write(path, new[] { "original" });
            var before = File.ReadAllBytes(path);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => JsonFileStore.WriteAsync(path, new[] { "replacement" }, cancelled.Token));
            Assert.Throws<ArgumentException>(() => JsonFileStore.Write(path, double.NaN));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ConcurrentUpdatesKeepAllChangesAndReadersSeeCompleteJson()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "data.json");
            JsonFileStore.Write(path, new ProjectManifest());
            await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
            {
                JsonFileStore.Update<ProjectManifest>(path, p => p.DesignIds.Add(i.ToString()));
                Assert.NotNull(JsonFileStore.Read<ProjectManifest>(path));
            })));
            Assert.Equal(40, JsonFileStore.Read<ProjectManifest>(path)!.DesignIds.Distinct().Count());
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..")]
    [InlineData("C:\\outside")]
    [InlineData("a/b")]
    public void WorkspaceRejectsUnsafeIds(string id)
    {
        Assert.Throws<ArgumentException>(() => new WorkspacePaths(Path.GetTempPath(), id));
    }

    [Fact]
    public async Task ConcurrentRunCreationAndProjectCreationDoNotLoseHistory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = Path.Combine(directory, "workspace") });
            var projects = Enumerable.Range(0, 5).Select(_ => workspace.CreateProject("same name")).ToList();
            Assert.Equal(5, projects.Select(p => p.ProjectId).Distinct().Count());
            var source = Path.Combine(directory, "demo.sch");
            File.WriteAllText(source, "*version 6.0\n@parts\n");
            var design = await workspace.ImportDesignAsync(projects[0].ProjectId, source);
            var runs = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
                workspace.CreateRun(projects[0].ProjectId, design.DesignId))));
            Assert.Equal(20, runs.Select(r => r.RunId).Distinct().Count());
            Assert.Equal(21, workspace.LoadDesign(projects[0].ProjectId, design.DesignId).Runs.Count);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CorruptProjectDoesNotHideHealthyProjects()
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-storage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = directory });
            var healthy = workspace.CreateProject("healthy");
            var broken = workspace.CreateProject("broken");
            File.WriteAllText(workspace.GetProjectPaths(broken.ProjectId).ProjectManifestPath, "{");
            Assert.Equal(healthy.ProjectId, Assert.Single(workspace.ListProjects()).ProjectId);
        }
        finally { Directory.Delete(directory, true); }
    }
}
