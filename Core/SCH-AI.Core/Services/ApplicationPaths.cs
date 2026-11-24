namespace SchAi.Core.Services;

/// <summary>Resolves packaged resources and source-tree resources without depending on the launch directory.</summary>
public static class ApplicationPaths
{
    public static string? FindChecklistTemplate(string fileName) => FindFile(
        Path.Combine("Data", "Templates", "Checklist", fileName),
        Path.Combine("Checklist", fileName));

    public static string? FindParserRoot() => AncestorDirectories().SelectMany(root => new[]
    {
        Path.Combine(root, "IO", "Parser"),
        Path.Combine(root, "IO", "SCH-AI.Parser"),
        Path.Combine(root, "parser"),
        Path.Combine(root, "SCH-AI.Parser")
    }).FirstOrDefault(path => Directory.Exists(Path.Combine(path, "schai_parser")));

    public static string? FindExtractionScript() => FindFile(
        Path.Combine("IO", "Scripts", "extract_design.tcl"),
        Path.Combine("IO", "SCH-AI.Adapter", "Scripts", "extract_design.tcl"),
        Path.Combine("Scripts", "extract_design.tcl"),
        Path.Combine("SCH-AI.Adapter", "Scripts", "extract_design.tcl"));

    public static string? FindFile(params string[] relativePaths) => AncestorDirectories()
        .SelectMany(root => relativePaths.Select(path => Path.Combine(root, path)))
        .FirstOrDefault(File.Exists);

    private static IEnumerable<string> AncestorDirectories()
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var current = new DirectoryInfo(start); current is not null; current = current.Parent)
                if (visited.Add(current.FullName)) yield return current.FullName;
        }
    }
}
