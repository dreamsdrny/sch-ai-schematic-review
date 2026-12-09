namespace SchAi.Core.Services;

public static class DiagnosticLog
{
    private static readonly object Gate = new();
    public static void Write(string context, Exception exception) => Write(context + "\n" + exception);

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SCH-AI", "logs");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "errors-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".log"),
                    $"[{DateTimeOffset.UtcNow:O}] {message}{Environment.NewLine}");
            }
        }
        catch { /* Diagnostics must not mask the original failure. */ }
    }

    public static void WriteProcess(string path, ExternalProcessResult result)
    {
        var text = $"Outcome: {result.Outcome}\nExitCode: {result.ExitCode}\nError: {result.Error}\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}";
        try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); File.WriteAllText(path, text); }
        catch (Exception ex) { Write("保存进程日志失败: " + path, ex); }
        if (!result.Success) Write(text);
    }
}
