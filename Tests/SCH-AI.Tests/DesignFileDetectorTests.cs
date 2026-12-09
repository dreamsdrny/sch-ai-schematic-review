using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Tests;

public sealed class DesignFileDetectorTests
{
    [Fact]
    public void DetectKind_RecognizesSupportedExtensions()
    {
        Assert.Equal(DesignFileKind.Dsn, DesignFileDetector.DetectKind("a.DSN"));
        Assert.Equal(DesignFileKind.Sch, DesignFileDetector.DetectKind("a.sch"));
        Assert.Equal(DesignFileKind.Opj, DesignFileDetector.DetectKind("a.opj"));
        Assert.Equal(DesignFileKind.Dsh, DesignFileDetector.DetectKind("a.DSH"));
        Assert.Equal(DesignFileKind.Unsupported, DesignFileDetector.DetectKind("a.txt"));
    }

    [Fact]
    public async Task Dsh_RequiresCaptureSignatureAndArchivesDsnCopyWithoutChangingSource()
    {
        var root = CreateTempDirectory();
        try
        {
            var path = Path.Combine(root, "design.dsh");
            File.WriteAllText(path, "not a Capture design");
            Assert.Throws<NotSupportedException>(() => DesignFileDetector.Detect(path));
            byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
            File.WriteAllBytes(path, ole.Concat(System.Text.Encoding.ASCII.GetBytes("OrCAD Windows Design")).ToArray());
            var before = File.ReadAllBytes(path);
            Assert.True(DesignFileDetector.HasCaptureSignature(path));
            var workspace = new SchAi.Data.Workspace.WorkspaceManager(new SchAi.Data.Workspace.WorkspaceOptions
            {
                RootPath = Path.Combine(root, "workspace")
            });
            var project = workspace.CreateProject("dsh");
            var design = await workspace.ImportDesignAsync(project.ProjectId, path);
            Assert.Equal("Dsh", design.SourceKind);
            Assert.EndsWith(".dsn", design.ResolvedDsnPath);
            Assert.Equal(before, File.ReadAllBytes(design.ResolvedDsnPath!));
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.True(new FileInfo(design.ResolvedDsnPath!).IsReadOnly);
            // Only remove read-only attributes on this test's own archived copies.
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ResolveDsnFromOpj_FindsQuotedRelativeReference()
    {
        var root = CreateTempDirectory();
        try
        {
            var dsnPath = Path.Combine(root, "demo.DSN");
            File.WriteAllText(dsnPath, "dummy");
            var opjPath = Path.Combine(root, "demo.opj");
            File.WriteAllText(opjPath, "(ExpressProject \"demo\" (File \".\\demo.DSN\"))");

            var resolved = DesignFileDetector.ResolveDsnFromOpj(opjPath);

            Assert.NotNull(resolved);
            Assert.Equal(
                Path.GetFullPath(dsnPath),
                Path.GetFullPath(resolved!),
                ignoreCase: true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolveDsnFromOpj_DoesNotInferSameNameWithoutReference()
    {
        var root = CreateTempDirectory();
        try
        {
            var dsnPath = Path.Combine(root, "project.dsn");
            File.WriteAllText(dsnPath, "dummy");
            var opjPath = Path.Combine(root, "project.opj");
            File.WriteAllText(opjPath, "no reference");

            var resolved = DesignFileDetector.ResolveDsnFromOpj(opjPath);

            Assert.Null(resolved);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
