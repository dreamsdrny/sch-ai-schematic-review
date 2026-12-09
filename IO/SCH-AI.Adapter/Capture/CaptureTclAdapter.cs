using System.Diagnostics;
using System.Text.Json;
using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Adapter.Capture;

public sealed class CaptureTclAdapter
{
    private readonly CadenceOptions _options;

    public CaptureTclAdapter(CadenceOptions? options = null)
    {
        _options = options ?? new CadenceOptions();
    }

    public async Task<ExtractionResult> ExtractAsync(
        DesignSource source,
        string extractDirectory,
        CancellationToken cancellationToken = default)
    {
        var result = new ExtractionResult
        {
            ExtractDirectory = extractDirectory
        };

        if (!_options.IsValid)
        {
            result.Error = BuildEnvironmentError();
            return result;
        }

        if (source.Kind is not (DesignFileKind.Dsn or DesignFileKind.Dsh or DesignFileKind.Opj))
        {
            result.Error =
                "PSpice .sch files are not supported by the OrCAD Capture Tcl database. " +
                "Use the .dsn design, the .opj project, or export a netlist for .sch analysis.";
            return result;
        }

        if (!source.CanExtract || string.IsNullOrWhiteSpace(source.ResolvedDsnPath))
        {
            result.Error = source.Kind == DesignFileKind.Opj
                ? "No .dsn file was resolved from the .opj project. Select the .dsn file directly."
                : "This file cannot be opened by the Capture Tcl adapter.";
            return result;
        }

        Directory.CreateDirectory(extractDirectory);
        var logPath = Path.Combine(extractDirectory, "process.log");
        result.LogPath = logPath;

        var arguments = new List<string>
        {
            _options.TclScriptPath,
            "--dsn", source.ResolvedDsnPath,
            "--out", extractDirectory,
            "--dll", _options.DboDllPath,
            "--cadence", _options.InstallRoot
        };

        var startInfo = new ProcessStartInfo
        {
            FileName = _options.TclShPath,
            WorkingDirectory = extractDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["CDS_INST_DIR"] = _options.InstallRoot;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessArtifacts.Prepare(extractDirectory, "summary.json", "design.json", "pages.jsonl", "components.jsonl", "pins.jsonl", "nets.jsonl", "errors.jsonl", "annotations.jsonl", "graphics.jsonl");
            var execution = await new ExternalProcessRunner().RunAsync(startInfo,
                TimeSpan.FromSeconds(Math.Max(30, _options.TimeoutSeconds)), cancellationToken).ConfigureAwait(false);
            result.ExitCode = execution.ExitCode;
            result.StdOut = execution.StdOut;
            result.StdErr = execution.StdErr;
            result.Error = execution.Error;
            DiagnosticLog.WriteProcess(logPath, execution);

            var summaryPath = Path.Combine(extractDirectory, "summary.json");
            result.Success = execution.Success && new[] { "summary.json", "design.json", "pages.jsonl",
                "components.jsonl", "pins.jsonl", "nets.jsonl", "errors.jsonl" }.All(n => File.Exists(Path.Combine(extractDirectory, n)));

            if (File.Exists(summaryPath))
            {
                result.Counts = ReadSummary(summaryPath);
                if (result.Counts.GetValueOrDefault("pageCount") <= 0) result.Success = false;
            }

            if (!result.Success && string.IsNullOrWhiteSpace(result.Error))
            {
                result.Error = string.IsNullOrWhiteSpace(result.StdErr)
                    ? "Capture Tcl extraction failed. See process.log."
                    : result.StdErr.Trim();
            }
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            DiagnosticLog.Write("Capture 提取", ex);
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

    private string BuildEnvironmentError()
    {
        return "Cadence Capture Tcl environment was not found. " +
               $"InstallRoot={_options.InstallRoot}, " +
               $"tclsh={_options.TclShPath}, " +
               $"dboDll={_options.DboDllPath}, " +
               $"script={_options.TclScriptPath}";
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

    private static string BuildLog(ExtractionResult result)
    {
        return $"""
               ExitCode: {result.ExitCode}
               Success: {result.Success}
               Error: {result.Error}

               --- STDOUT ---
               {result.StdOut}

               --- STDERR ---
               {result.StdErr}
               """;
    }
}
