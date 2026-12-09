using System.Diagnostics;
using System.Text.Json;
using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Adapter.Capture;

public sealed class PspiceSchExtractor
{
    private readonly PythonParserOptions _options;

    public PspiceSchExtractor(PythonParserOptions? options = null)
    {
        _options = options ?? new PythonParserOptions();
    }

    public async Task<ExtractionResult> ExtractAsync(
        DesignSource source,
        string extractDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = new ExtractionResult { ExtractDirectory = extractDirectory };
        if (!_options.IsValid)
        {
            result.Error = "Python parser environment was not found. " +
                           $"Python={_options.PythonExecutable}, ParserRoot={_options.ParserRoot}";
            return result;
        }

        if (source.Kind != DesignFileKind.Sch || string.IsNullOrWhiteSpace(source.ResolvedDsnPath))
        {
            result.Error = "The selected file is not a PSpice .sch schematic.";
            return result;
        }

        Directory.CreateDirectory(extractDirectory);
        var logPath = Path.Combine(extractDirectory, "process.log");
        result.LogPath = logPath;

        var startInfo = new ProcessStartInfo
        {
            FileName = _options.PythonExecutable,
            WorkingDirectory = _options.ParserRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in new[]
                 {
                     "-m", "schai_parser.pspice_sch",
                     "--input", source.ResolvedDsnPath,
                     "--out", extractDirectory,
                     "--name", source.DesignBaseName
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["PYTHONPATH"] = _options.ParserRoot;
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessArtifacts.Prepare(extractDirectory, "summary.json");
            var execution = await new ExternalProcessRunner().RunAsync(startInfo,
                TimeSpan.FromSeconds(Math.Max(30, _options.TimeoutSeconds)), cancellationToken).ConfigureAwait(false);
            result.ExitCode = execution.ExitCode;
            result.StdOut = execution.StdOut;
            result.StdErr = execution.StdErr;
            result.Error = execution.Error;
            DiagnosticLog.WriteProcess(logPath, execution);

            var summaryPath = Path.Combine(extractDirectory, "summary.json");
            result.Success = execution.Success && File.Exists(summaryPath);
            if (File.Exists(summaryPath))
            {
                result.Counts = ReadSummary(summaryPath);
            }

            if (!result.Success && string.IsNullOrWhiteSpace(result.Error))
            {
                result.Error = string.IsNullOrWhiteSpace(result.StdErr)
                    ? "PSpice .sch extraction failed. See process.log."
                    : result.StdErr.Trim();
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            DiagnosticLog.Write("PSpice 提取", ex);
            try
            {
                File.WriteAllText(logPath, BuildLog(result));
            }
            catch
            {
                // Logging must not hide the original failure.
            }
        }

        return result;
    }

    private static Dictionary<string, int> ReadSummary(string summaryPath)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using var document = JsonDocument.Parse(File.ReadAllText(summaryPath));
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.TryGetInt32(out var value))
                {
                    counts[property.Name] = value;
                }
            }
        return counts;
    }

    private static string BuildLog(ExtractionResult result) =>
        $"""
         ExitCode: {result.ExitCode}
         Success: {result.Success}
         Error: {result.Error}

         --- STDOUT ---
         {result.StdOut}

         --- STDERR ---
         {result.StdErr}
         """;
}
