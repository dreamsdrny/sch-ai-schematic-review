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

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, ".venv", "Scripts", "python.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return "python.exe";
    }

    public static string LocateParserRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("SCHAI_PARSER_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) &&
            Directory.Exists(Path.Combine(fromEnvironment, "schai_parser")))
        {
            return fromEnvironment;
        }

        var packaged = Path.Combine(AppContext.BaseDirectory, "parser");
        if (Directory.Exists(Path.Combine(packaged, "schai_parser")))
        {
            return packaged;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "SCH-AI.Parser");
            if (Directory.Exists(Path.Combine(candidate, "schai_parser")))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return packaged;
    }

    public static bool IsPythonAvailable(string executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        if (File.Exists(executable))
        {
            return true;
        }

        if (Path.IsPathRooted(executable))
        {
            return false;
        }

        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return searchPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory.Trim(), executable))
            .Any(File.Exists);
    }
}
