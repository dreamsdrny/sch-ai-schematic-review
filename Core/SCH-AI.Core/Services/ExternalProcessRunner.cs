using System.Diagnostics;
using System.Text;

namespace SchAi.Core.Services;

public enum ProcessOutcome { Completed, Cancelled, TimedOut, Failed }

public sealed class ExternalProcessResult
{
    public ProcessOutcome Outcome { get; set; } = ProcessOutcome.Failed;
    public int ExitCode { get; set; } = -1;
    public string StdOut { get; set; } = string.Empty;
    public string StdErr { get; set; } = string.Empty;
    public string? Error { get; set; }
    public bool Success => Outcome == ProcessOutcome.Completed && ExitCode == 0;
}

/// <summary>One owner for process lifetime, cancellation, bounded output and cleanup.</summary>
public sealed class ExternalProcessRunner
{
    public const int OutputLimit = 1024 * 1024;

    public async Task<ExternalProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var result = new ExternalProcessResult();
        using var process = new Process { StartInfo = info };
        var stdout = new BoundedOutput();
        var stderr = new BoundedOutput();
        Task outputTask = Task.CompletedTask, errorTask = Task.CompletedTask;
        var started = false;
        ProcessJob? job = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
            info.UseShellExecute = false;
            info.RedirectStandardOutput = info.RedirectStandardError = true;
            started = process.Start();
            if (!started) throw new InvalidOperationException("外部进程未启动。");
            outputTask = DrainAsync(process.StandardOutput, stdout);
            errorTask = DrainAsync(process.StandardError, stderr);
            job = new ProcessJob(process);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                result.Outcome = cancellationToken.IsCancellationRequested ? ProcessOutcome.Cancelled : ProcessOutcome.Completed;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = cancellationToken.IsCancellationRequested ? ProcessOutcome.Cancelled : ProcessOutcome.TimedOut;
                await TerminateAsync(process).ConfigureAwait(false);
                job.Dispose();
            }
            result.ExitCode = process.HasExited ? process.ExitCode : -1;
            result.Error = result.Outcome switch
            {
                ProcessOutcome.Cancelled => "外部任务已取消。",
                ProcessOutcome.TimedOut => $"外部任务超时（{timeout.TotalSeconds:g} 秒）。",
                _ => null
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result.Outcome = ProcessOutcome.Cancelled;
            result.Error = "外部任务已取消。";
        }
        catch (Exception ex)
        {
            result.Outcome = ProcessOutcome.Failed;
            result.Error = ex.ToString();
        }
        finally
        {
            if (started)
            {
                try { await TerminateAsync(process).ConfigureAwait(false); }
                catch (Exception ex) { result.Outcome = ProcessOutcome.Failed; result.Error += "\n进程清理失败: " + ex; }
                job?.Dispose();
                try { await Task.WhenAll(outputTask, errorTask).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    if (result.Outcome == ProcessOutcome.Completed) result.Outcome = ProcessOutcome.Failed;
                    result.Error += "\n输出收集失败: " + ex;
                    process.StandardOutput.Dispose();
                    process.StandardError.Dispose();
                    // Observe drain errors even when inherited child pipes never reached EOF.
                    _ = Task.WhenAll(outputTask, errorTask).ContinueWith(t => _ = t.Exception,
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }
            }
            result.StdOut = stdout.Text;
            result.StdErr = stderr.Text;
            if (result.Outcome == ProcessOutcome.Completed && result.ExitCode != 0)
                result.Error = $"外部进程退出码 {result.ExitCode}: {result.StdErr}";
        }
        return result;
    }

    private static async Task TerminateAsync(Process process)
    {
        try { if (!process.HasExited) await ProcessTree.KillAsync(process).ConfigureAwait(false); }
        catch (InvalidOperationException) when (process.HasExited) { }
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
    }

    private static async Task DrainAsync(StreamReader reader, BoundedOutput output)
    {
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            output.Append(buffer, count);
    }

    private sealed class BoundedOutput
    {
        private readonly StringBuilder _text = new();
        private bool _truncated;
        public void Append(char[] buffer, int count)
        {
            lock (_text)
            {
                _text.Append(buffer, 0, count);
                if (_text.Length > OutputLimit) { _text.Remove(0, _text.Length - OutputLimit); _truncated = true; }
            }
        }
        public string Text { get { lock (_text) return (_truncated ? "[输出已截断，仅保留末尾 1Mi 字符]\n" : "") + _text; } }
    }
}
