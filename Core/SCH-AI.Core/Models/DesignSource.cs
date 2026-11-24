namespace SchAi.Core.Models;

public sealed record DesignSource(
    string FilePath,
    DesignFileKind Kind,
    string? ResolvedDsnPath,
    long FileSize,
    string Sha256)
{
    public string FileName => Path.GetFileName(FilePath);

    public string DesignBaseName => Path.GetFileNameWithoutExtension(FilePath);

    public bool CanExtract => !string.IsNullOrWhiteSpace(ResolvedDsnPath) &&
                              File.Exists(ResolvedDsnPath);
}
