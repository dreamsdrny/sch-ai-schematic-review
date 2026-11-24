namespace SchAi.Desktop.Layout;

/// <summary>Initial outer window area is at most 45% of the monitor work area (including title bar).</summary>
public static class CompactWindowLayout
{
    public static (double Width, double Height) Calculate(double workWidth, double workHeight)
    {
        if (!double.IsFinite(workWidth) || !double.IsFinite(workHeight) || workWidth <= 0 || workHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(workWidth));
        const double aspect = 1.5;
        var height = Math.Min(640, Math.Sqrt(workWidth * workHeight * 0.45 / aspect));
        var width = Math.Min(960, height * aspect);
        var fit = Math.Min(1, Math.Min(workWidth * 0.9 / width, workHeight * 0.9 / height));
        return (width * fit, height * fit);
    }
}
