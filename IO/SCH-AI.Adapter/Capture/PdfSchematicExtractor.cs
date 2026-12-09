using System.Diagnostics;
using System.Text.Json;
using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Adapter.Capture;

public sealed class PdfSchematicExtractor
{
    private readonly PythonParserOptions _options;
    public PdfSchematicExtractor(PythonParserOptions? options = null) => _options = options ?? new();

    public Task<ExtractionResult> ExtractAsync(DesignSource source, string directory,
        CancellationToken cancellationToken = default) => RunAsync(source, directory, null, cancellationToken);

    public Task<ExtractionResult> ApplyReviewAsync(DesignSource source, string directory, string reviewPath,
        CancellationToken cancellationToken = default) => RunAsync(source, directory, reviewPath, cancellationToken);

    private async Task<ExtractionResult> RunAsync(DesignSource source, string directory, string? reviewPath,
        CancellationToken cancellationToken)
    {
        var result = new ExtractionResult { ExtractDirectory = directory };
        if (!_options.IsValid)
        {
            result.Error = "PDF 提取需要 Python 及 parser 环境，请安装 parser/requirements.txt。";
            return result;
        }
        if (source.Kind != DesignFileKind.Pdf || !source.CanExtract)
        {
            result.Error = "请选择有效的 PDF 原理图。";
            return result;
        }
        Directory.CreateDirectory(directory);
        result.LogPath = Path.Combine(directory, reviewPath is null ? "process.log" : "review-process.log");
        var info = new ProcessStartInfo
        {
            FileName = _options.PythonExecutable, WorkingDirectory = _options.ParserRoot,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-m", "schai_parser.pdf_schematic", "--input", source.ResolvedDsnPath!,
                     "--out", directory, "--name", source.DesignBaseName }) info.ArgumentList.Add(arg);
        if (reviewPath is not null)
        {
            info.ArgumentList.Add("--apply-review");
            info.ArgumentList.Add(reviewPath);
        }
        info.Environment["PYTHONPATH"] = _options.ParserRoot;
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessArtifacts.Prepare(directory, "summary.json");
            var execution = await new ExternalProcessRunner().RunAsync(info,
                TimeSpan.FromSeconds(Math.Max(30, _options.TimeoutSeconds)), cancellationToken).ConfigureAwait(false);
            result.StdOut = execution.StdOut;
            result.StdErr = execution.StdErr;
            result.ExitCode = execution.ExitCode;
            result.Error = execution.Error;
            DiagnosticLog.WriteProcess(result.LogPath, execution);
            var summary = Path.Combine(directory, "summary.json");
            result.Success = execution.Success && File.Exists(summary);
            if (result.Success)
            {
                using var json = JsonDocument.Parse(await File.ReadAllTextAsync(summary, cancellationToken));
                foreach (var entry in json.RootElement.EnumerateObject())
                    if (entry.Value.TryGetInt32(out var count)) result.Counts[entry.Name] = count;
            }
            else result.Error ??= string.IsNullOrWhiteSpace(result.StdErr) ? "PDF 提取失败，请看 process.log。" : result.StdErr.Trim();
        }
        catch (Exception ex) { result.Success = false; result.Error = ex.Message; DiagnosticLog.Write("PDF 提取", ex); }
        try { await File.WriteAllTextAsync(result.LogPath, $"ExitCode: {result.ExitCode}\nError: {result.Error}\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}"); }
        catch { /* Do not mask the extraction failure with a log failure. */ }
        return result;
    }
}
