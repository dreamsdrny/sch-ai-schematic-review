using SchAi.Core.Models;
using SchAi.Core.Services;
using SchAi.Desktop.Layout;

namespace SchAi.Tests;

public sealed class LayoutAndPathsTests
{
    [Theory]
    [InlineData(1536, 816)]
    [InlineData(1366, 728)]
    [InlineData(1920, 1040)]
    [InlineData(768, 408)]
    [InlineData(640, 360)]
    [InlineData(3840, 2100)]
    public void InitialWindowUsesLessThanHalfOfWorkArea(double width, double height)
    {
        var size = CompactWindowLayout.Calculate(width, height);
        Assert.True(size.Width * size.Height <= width * height * 0.5);
        Assert.InRange(size.Width, 1, width);
        Assert.InRange(size.Height, 1, height);
    }

    [Fact]
    [Trait("Category", "RequiresChecklistTemplate")]
    public void FunctionalResourcePathsResolveAfterReorganization()
    {
        Assert.True(File.Exists(ApplicationPaths.FindChecklistTemplate(ChecklistProfiles.RevA13FileName)));
        Assert.True(File.Exists(ApplicationPaths.FindExtractionScript()));
        Assert.True(Directory.Exists(Path.Combine(ApplicationPaths.FindParserRoot()!, "schai_parser")));
    }
}
