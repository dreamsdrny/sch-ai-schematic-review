using System.Diagnostics;
using System.Text.Json;

namespace SchAi.Core.Services;

public sealed class ParserResult
{
    public bool Success { get; set; }
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = string.Empty;
    public string StdErr { get; set; } = string.Empty;
    public string? Error { get; set; }
    public string? ModelPath { get; set; }
    public string? AnalysisPath { get; set; }
    public Dictionary<string, object?> Summary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PythonParserRunner
{
    private readonly PythonParserOptions _options;

    public PythonParserRunner(PythonParserOptions? options = null)
    {
        _options = options ?? new PythonParserOptions();
    }

    public async Task<ParserResult> RunAsync(
        string rawDirectory,
        string outputDirectory,
        string designId,
        string sourceHash,
        string sourceFile,
        string displayName,
        CancellationToken cancellationToken = default,
        string? impedanceRulesPath = null)
    {
        var result = new ParserResult();
        if (!_options.IsValid)
        {
            result.Error = "Python parser environment was not found. " +
                           $"Python={_options.PythonExecutable}, ParserRoot={_options.ParserRoot}";
            return result;
        }

        Directory.CreateDirectory(outputDirectory);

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
                     "-m", "schai_parser",
                     "--raw", rawDirectory,
                     "--out", outputDirectory,
                     "--design-id", designId,
                     "--source-hash", sourceHash,
                     "--source-file", sourceFile,
                     "--name", displayName
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["PYTHONPATH"] = _options.ParserRoot;
        if (!string.IsNullOrWhiteSpace(impedanceRulesPath))
        {
            startInfo.ArgumentList.Add("--impedance-rules");
            startInfo.ArgumentList.Add(Path.GetFullPath(impedanceRulesPath));
        }
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessArtifacts.Prepare(outputDirectory, "design.json", "analysis.json");
            var execution = await new ExternalProcessRunner().RunAsync(startInfo,
                TimeSpan.FromSeconds(Math.Max(30, _options.TimeoutSeconds)), cancellationToken).ConfigureAwait(false);
            result.ExitCode = execution.ExitCode;
            result.StdOut = execution.StdOut;
            result.StdErr = execution.StdErr;
            result.Error = execution.Error;
            DiagnosticLog.WriteProcess(Path.Combine(outputDirectory, "parser-process.log"), execution);

            var modelPath = Path.Combine(outputDirectory, "design.json");
            var analysisPath = Path.Combine(outputDirectory, "analysis.json");
            result.ModelPath = File.Exists(modelPath) ? modelPath : null;
            result.AnalysisPath = File.Exists(analysisPath) ? analysisPath : null;
            result.Success = execution.Success &&
                             result.ModelPath is not null &&
                             result.AnalysisPath is not null;

            if (!result.Success && string.IsNullOrWhiteSpace(result.Error))
            {
                result.Error = string.IsNullOrWhiteSpace(result.StdErr)
                    ? "Python parser failed. See stderr."
                    : result.StdErr.Trim();
            }

            if (result.Success)
            {
                result.Summary = ParseSummary(result.StdOut);
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            DiagnosticLog.Write("Python parser", ex);
        }

        return result;
    }

    private static Dictionary<string, object?> ParseSummary(string stdout)
    {
        var summary = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    summary[property.Name] = property.Value.ValueKind switch
                    {
                        JsonValueKind.Number when property.Value.TryGetInt64(out var number) => number,
                        JsonValueKind.String => property.Value.GetString(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => property.Value.ToString()
                    };
                }
            }
            catch
            {
                // Non-JSON progress lines are ignored.
            }
        }

        return summary;
    }
}
