using System.Diagnostics;
using System.Text.Json;
using SchAi.Core.Models;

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

        if (source.Kind == DesignFileKind.Sch)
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

        using var process = new Process { StartInfo = startInfo };
        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stdout.AppendLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                stderr.AppendLine(e.Data);
            }
        };

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, _options.TimeoutSeconds)));

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                result.Error = $"Capture Tcl extraction timed out after {_options.TimeoutSeconds} seconds.";
            }

            result.ExitCode = process.HasExited ? process.ExitCode : -1;
            result.StdOut = stdout.ToString();
            result.StdErr = stderr.ToString();

            File.WriteAllText(logPath, BuildLog(result));

            var summaryPath = Path.Combine(extractDirectory, "summary.json");
            var designPath = Path.Combine(extractDirectory, "design.json");
            result.Success = result.ExitCode == 0 &&
                             (File.Exists(summaryPath) || File.Exists(designPath));

            if (File.Exists(summaryPath))
            {
                result.Counts = ReadSummary(summaryPath);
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
            result.Error = ex.Message;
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
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(summaryPath));
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.TryGetInt32(out var value))
                {
                    counts[property.Name] = value;
                }
            }
        }
        catch
        {
            // A malformed summary should not fail the extraction result.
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
