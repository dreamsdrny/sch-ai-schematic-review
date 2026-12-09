using SchAi.Core.Services;

namespace SchAi.Tests;

public sealed class ComponentValueParserTests
{
    [Theory]
    [InlineData("10m", false, 0.01)]
    [InlineData("10mΩ", false, 0.01)]
    [InlineData("10M", false, 10000000)]
    [InlineData("R100", false, 0.1)]
    [InlineData("4R7", false, 4.7)]
    [InlineData("100K1", false, 100100)]
    [InlineData("33", false, 33)]
    [InlineData("104", false, 104)] // Schematic VALUE is not necessarily a resistor marking.
    [InlineData("103", true, 1e-8)]
    [InlineData("104", true, 1e-7)]
    [InlineData("100", true, 1e-11)]
    [InlineData("10nF", true, 1e-8)]
    [InlineData("0.01uF", true, 1e-8)]
    [InlineData("4n7", true, 4.7e-9)]
    [InlineData("1F", true, 1)]
    public void ParsesSupportedValues(string text, bool capacitor, double expected)
    {
        Assert.True(ComponentValueParser.TryParse(text, capacitor, out var actual));
        Assert.True(Math.Abs(actual - expected) <= Math.Max(1e-15, Math.Abs(expected) * 1e-12));
    }

    [Theory]
    [InlineData("10", true)]
    [InlineData("0.1", true)]
    [InlineData("1000", true)]
    [InlineData("1M", true)]
    [InlineData("1.2R3", false)]
    [InlineData("-10", false)]
    [InlineData("NaN", false)]
    [InlineData("", false)]
    [InlineData(null, true)]
    public void RejectsAmbiguousOrInvalidValues(string? text, bool capacitor)
    {
        Assert.False(ComponentValueParser.TryParse(text, capacitor, out _));
    }
}
