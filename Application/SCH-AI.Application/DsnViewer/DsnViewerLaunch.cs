using SchAi.Core.Models;
using SchAi.Core.Services;

namespace SchAi.Application.DsnViewer;

/// <summary>
/// Launch helpers: opening a design directly from the command line or a file drop,
/// e.g. `SchAi.Desktop.exe board.dsn` or Explorer's "Open with".
/// </summary>
public static class DsnViewerLaunch
{
    /// <summary>Returns the first existing supported design file path in the arguments.</summary>
    public static string? FindDesignArgument(IEnumerable<string>? args)
    {
        if (args is null)
        {
            return null;
        }

        foreach (var raw in args)
        {
            var path = (raw ?? string.Empty).Trim().Trim('"');
            if (path.Length == 0 || !File.Exists(path))
            {
                continue;
            }

            if (DesignFileDetector.DetectKind(path).IsSupported())
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>Kind the OrCAD-style viewer can open directly (.dsn/.opj/.dsh).</summary>
    public static bool IsViewerOpenable(DesignFileKind kind) =>
        kind is DesignFileKind.Dsn or DesignFileKind.Opj or DesignFileKind.Dsh;
}
