using System.Diagnostics;
using SchAi.Core.Services;

namespace SchAi.Tests;

public sealed class ExternalProcessRunnerTests
{
    private static ProcessStartInfo Python(string code)
    {
        var info = new ProcessStartInfo(PythonParserOptions.LocatePython()) { CreateNoWindow = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(code);
        return info;
    }

    [Fact]
    public async Task CapturesOutputAndNonZeroExit()
    {
        var result = await new ExternalProcessRunner().RunAsync(Python("import sys; print('out'); print('err', file=sys.stderr); sys.exit(3)"), TimeSpan.FromSeconds(5));
        Assert.Equal(3, result.ExitCode);
        Assert.False(result.Success);
        Assert.Contains("out", result.StdOut);
        Assert.Contains("err", result.StdErr);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DistinguishesCancelFromTimeoutAndKillsChildTree(bool cancel)
    {
        var path = Path.Combine(Path.GetTempPath(), "schai-child-" + Guid.NewGuid().ToString("N"));
        try
        {
            var code = $"import subprocess,sys,time\np=subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)'])\nopen({System.Text.Json.JsonSerializer.Serialize(path)},'w').write(str(p.pid))\ntime.sleep(30)";
            using var cancellation = new CancellationTokenSource();
            if (cancel) cancellation.CancelAfter(2000);
            var result = await new ExternalProcessRunner().RunAsync(Python(code),
                TimeSpan.FromMilliseconds(cancel ? 10000 : 2000), cancellation.Token);
            Assert.True(result.Outcome == (cancel ? ProcessOutcome.Cancelled : ProcessOutcome.TimedOut), result.Error);
            Assert.False(result.Success);
            Assert.True(File.Exists(path));
            var pid = int.Parse(File.ReadAllText(path));
            try { using var child = Process.GetProcessById(pid); Assert.True(child.HasExited); }
            catch (ArgumentException) { /* Already reaped. */ }
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task PreCancelledDoesNotStartAndOutputIsBounded()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await new ExternalProcessRunner().RunAsync(Python("raise Exception('should not execute')"), TimeSpan.FromSeconds(5), cancellation.Token);
        Assert.Equal(ProcessOutcome.Cancelled, result.Outcome);
        Assert.Equal(-1, result.ExitCode);
        result = await new ExternalProcessRunner().RunAsync(Python("print('x'*2000000); print('TAIL')"), TimeSpan.FromSeconds(5));
        Assert.True(result.Success);
        Assert.True(result.StdOut.Length < ExternalProcessRunner.OutputLimit + 100);
        Assert.Contains("TAIL", result.StdOut);
        Assert.Contains("截断", result.StdOut);
    }
}
