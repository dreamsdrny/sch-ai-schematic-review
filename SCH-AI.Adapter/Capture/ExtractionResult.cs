namespace SchAi.Adapter.Capture;

public sealed class ExtractionResult
{
    public bool Success { get; set; }
    public int ExitCode { get; set; }
    public string ExtractDirectory { get; set; } = string.Empty;
    public string? LogPath { get; set; }
    public string StdOut { get; set; } = string.Empty;
    public string StdErr { get; set; } = string.Empty;
    public string? Error { get; set; }
    public Dictionary<string, int> Counts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
