namespace SchAi.Adapter.Capture;

public sealed class CadenceOptions
{
    public string InstallRoot { get; set; } = DetectInstallRoot();
    public string TclScriptPath { get; set; } = LocateTclScript();
    public int TimeoutSeconds { get; set; } = 900;

    public string TclShPath => Path.Combine(InstallRoot, "tools", "bin", "tclsh.exe");
    public string DboDllPath => Path.Combine(InstallRoot, "tools", "bin", "orDb_Dll_Tcl64.dll");

    public bool IsValid =>
        File.Exists(TclShPath) &&
        File.Exists(DboDllPath) &&
        File.Exists(TclScriptPath);

    public static string DetectInstallRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("CDS_INST_DIR");
        if (IsCadenceRoot(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment!);
        }

        var roots = new List<string>();
        var defaultRoot = @"C:\Cadence";
        if (Directory.Exists(defaultRoot))
        {
            roots.AddRange(Directory.GetDirectories(defaultRoot, "SPB_*"));
        }

        return roots
            .OrderByDescending(GetVersionScore)
            .FirstOrDefault(IsCadenceRoot)
            ?? defaultRoot;
    }

    public static string LocateTclScript()
    {
        var outputCandidate = Path.Combine(AppContext.BaseDirectory, "Scripts", "extract_design.tcl");
        if (File.Exists(outputCandidate))
        {
            return outputCandidate;
        }

        var sourceCandidate = Path.Combine(
            Environment.CurrentDirectory,
            "SCH-AI.Adapter",
            "Scripts",
            "extract_design.tcl");
        if (File.Exists(sourceCandidate))
        {
            return sourceCandidate;
        }

        return outputCandidate;
    }

    public static bool IsCadenceRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        return File.Exists(Path.Combine(path, "tools", "bin", "tclsh.exe")) &&
               File.Exists(Path.Combine(path, "tools", "bin", "orDb_Dll_Tcl64.dll"));
    }

    private static int GetVersionScore(string path)
    {
        var name = Path.GetFileName(path);
        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && int.TryParse(parts[1].Replace(".", string.Empty), out var score)
            ? score
            : 0;
    }
}
