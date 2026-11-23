namespace SchAi.Data.Workspace;

public sealed class WorkspaceOptions
{
    public string RootPath { get; set; } = DefaultRootPath;

    public static string DefaultRootPath => Environment.GetEnvironmentVariable("SCHAI_WORKSPACE") is { Length: > 0 } root
        ? Path.GetFullPath(root)
        : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "SCH-AI-Workspaces");
}
