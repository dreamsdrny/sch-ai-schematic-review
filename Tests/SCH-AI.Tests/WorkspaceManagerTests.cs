using SchAi.Core.Models;
using SchAi.Data.Workspace;

namespace SchAi.Tests;

public sealed class WorkspaceManagerTests
{
    [Fact]
    public async Task ImportDesign_CreatesProjectAndDesignFolders()
    {
        var root = CreateTempDirectory();
        try
        {
            var sourceDirectory = Path.Combine(root, "source");
            Directory.CreateDirectory(sourceDirectory);
            var sourcePath = Path.Combine(sourceDirectory, "demo.dsn");
            await File.WriteAllBytesAsync(sourcePath, new byte[] { 1, 2, 3, 4, 5 });

            var workspace = new WorkspaceManager(new WorkspaceOptions
            {
                RootPath = Path.Combine(root, "workspace")
            });
            var project = workspace.CreateProject("Demo Project");
            var design = await workspace.ImportDesignAsync(project.ProjectId, sourcePath);
            var paths = workspace.GetDesignPaths(project.ProjectId, design.DesignId);

            Assert.True(File.Exists(paths.ProjectManifestPath));
            Assert.True(File.Exists(paths.DesignManifestPath));
            Assert.True(Directory.Exists(paths.RawRoot));
            Assert.True(Directory.Exists(paths.ExtractRoot));
            Assert.True(Directory.Exists(paths.ModelRoot));
            Assert.True(Directory.Exists(paths.ChecksRoot));
            Assert.True(Directory.Exists(paths.ExportsRoot));
            Assert.True(File.Exists(design.ResolvedDsnPath));
            Assert.Equal(16, design.DesignId.Length);
            Assert.Equal("Imported", design.Status);
            Assert.True((File.GetAttributes(design.ResolvedDsnPath!) & FileAttributes.ReadOnly) != 0);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    [Fact]
    public async Task ImportSch_MarksDesignAsImported()
    {
        var root = CreateTempDirectory();
        try
        {
            var sourcePath = Path.Combine(root, "demo.sch");
            await File.WriteAllTextAsync(sourcePath, "*version 6.0\n@parts\n");

            var workspace = new WorkspaceManager(new WorkspaceOptions
            {
                RootPath = Path.Combine(root, "workspace")
            });
            var project = workspace.CreateProject("PSpice Project");
            var design = await workspace.ImportDesignAsync(project.ProjectId, sourcePath);

            Assert.Equal("Imported", design.Status);
            Assert.Equal("Sch", design.SourceKind);
            Assert.NotNull(design.ResolvedDsnPath);
            Assert.EndsWith(".sch", design.ResolvedDsnPath!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteTempDirectory(root);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
