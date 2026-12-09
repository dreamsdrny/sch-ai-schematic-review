using SchAi.Adapter.Capture;
using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Tests;

public sealed class PdfExtractorTests
{
    [Theory]
    [InlineData("{", false)]
    [InlineData("{\"pageCount\":1}", true)]
    public async Task InvalidSummaryCannotReturnSuccess(string summary, bool expected)
    {
        await WithParser($"from pathlib import Path\nimport sys\np=Path(sys.argv[sys.argv.index('--out')+1])\np.joinpath('summary.json').write_text({System.Text.Json.JsonSerializer.Serialize(summary)})\n",
            async (extractor, source, output) =>
            {
                var result = await extractor.ExtractAsync(source, output);
                Assert.Equal(expected, result.Success);
                if (expected) { Assert.Null(result.Error); Assert.Equal(1, result.Counts["pageCount"]); }
                else Assert.NotNull(result.Error);
            });
    }

    [Fact]
    public async Task CancellationReturnsFailureAndCollectedProcessOutput()
    {
        await WithParser("import time\nprint('started', flush=True)\ntime.sleep(30)\n",
            async (extractor, source, output) =>
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                var result = await extractor.ExtractAsync(source, output, cancellation.Token);
                Assert.False(result.Success);
                Assert.Contains("取消", result.Error);
                Assert.True(File.Exists(result.LogPath));
            });
    }

    [Fact]
    public async Task StaleSummaryCannotProveSuccessfulExtraction()
    {
        await WithParser("print('no outputs')\n", async (extractor, source, output) =>
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "summary.json"), "{\"pageCount\":99}");
            var result = await extractor.ExtractAsync(source, output);
            Assert.False(result.Success);
            Assert.Empty(result.Counts);
        });
    }

    private static async Task WithParser(string script, Func<PdfSchematicExtractor, DesignSource, string, Task> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "schai-extractor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "schai_parser"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "schai_parser", "__init__.py"), "");
            File.WriteAllText(Path.Combine(directory, "schai_parser", "pdf_schematic.py"), script);
            var input = Path.Combine(directory, "input.pdf");
            File.WriteAllText(input, "%PDF-1.7\n");
            var options = new PythonParserOptions { ParserRoot = directory };
            Assert.True(options.IsValid, "These integration tests require the project Python environment.");
            var extractor = new PdfSchematicExtractor(options);
            await test(extractor, new DesignSource(input, DesignFileKind.Pdf, input, 9, "hash"), Path.Combine(directory, "output"));
        }
        finally { Directory.Delete(directory, true); }
    }
}
