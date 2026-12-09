namespace SchAi.Application;

public static class ReportPathValidator
{
    public static string Validate(string output, params string?[] protectedPaths)
    {
        var full = Path.GetFullPath(output);
        if (Path.GetExtension(full).ToLowerInvariant() is not (".xlsx" or ".xls"))
            throw new NotSupportedException("报告保存格式应为 .xlsx 或 .xls。");
        if (protectedPaths.Where(p => !string.IsNullOrWhiteSpace(p)).Any(p =>
            Path.GetFullPath(p!).Equals(full, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("报告不能覆盖原理图、模板或历史归档报告，请另存为新文件。");
        if (File.Exists(full)) throw new IOException("报告路径已存在，请使用新文件名，不能覆盖历史报告。");
        return full;
    }
}
