using SchAi.Core.Models;
using SchAi.Data.Storage;

namespace SchAi.Application;

public static class ReportHistory
{
    public static string?[] Paths(string projectRoot)
    {
        if (!Directory.Exists(projectRoot)) return [];
        return Directory.EnumerateFiles(projectRoot,"checklist*.json",SearchOption.AllDirectories)
            .Where(p => Path.GetFileName(p)=="checklist-results.json" || Path.GetFileName(p).StartsWith("checklist-export-",StringComparison.Ordinal))
            .Select(p => JsonFileStore.Read<ChecklistRunResult>(p)?.ReportPath).ToArray();
    }
}
