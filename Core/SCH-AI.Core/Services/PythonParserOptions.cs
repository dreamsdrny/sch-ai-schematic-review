namespace SchAi.Core.Services;

public sealed class PythonParserOptions
{
    public string PythonExecutable { get; set; } = LocatePython();
    public string ParserRoot { get; set; } = LocateParserRoot();
    public int TimeoutSeconds { get; set; } = 300;

    public bool IsValid =>
        IsPythonAvailable(PythonExecutable) &&
        Directory.Exists(Path.Combine(ParserRoot, "schai_parser"));

    public static string LocatePython()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("SCHAI_PYTHON");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        var packaged = Path.Combine(AppContext.BaseDirectory, "Python", "python.exe");
        if (File.Exists(packaged)) return packaged;
        var root = Environment.GetEnvironmentVariable("SCHAI_SOURCE_ROOT");
#if DEBUG
        root ??= ApplicationPaths.FindSourceRoot();
#endif
        if (!string.IsNullOrWhiteSpace(root))
        {
            var candidate = Path.Combine(root, ".venv", "Scripts", "python.exe");
            if (File.Exists(candidate)) return candidate;
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim(), "python.exe"))
            .FirstOrDefault(path => !path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            ?? "python.exe";
    }

    public static string LocateParserRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("SCHAI_PARSER_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) &&
            Directory.Exists(Path.Combine(fromEnvironment, "schai_parser")))
        {
            return fromEnvironment;
        }

        return ApplicationPaths.FindParserRoot() ?? Path.Combine(AppContext.BaseDirectory, "IO", "Parser");
    }

    public static bool IsPythonAvailable(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        if (Path.IsPathRooted(executable) && File.Exists(executable))
        {
            return !executable.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase);
        }

        if (Path.IsPathRooted(executable))
        {
            return false;
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return searchPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim(), executable))
            .Any(path => !path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) && File.Exists(path));
    }
}
