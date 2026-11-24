namespace SchAi.Core.Models;

public enum DesignFileKind
{
    Unsupported = 0,
    Dsn = 1,
    Sch = 2,
    Opj = 3,
    Dsh = 4,
    Pdf = 5
}

public static class DesignFileKindExtensions
{
    public static string ToDisplayName(this DesignFileKind kind) => kind switch
    {
        DesignFileKind.Dsn => "OrCAD Capture Design (.dsn)",
        DesignFileKind.Sch => "PSpice Schematic (.sch)",
        DesignFileKind.Opj => "OrCAD Capture Project (.opj)",
        DesignFileKind.Dsh => "Capture 内容识别 (.dsh)",
        DesignFileKind.Pdf => "PDF 原理图（识别后人工确认）",
        _ => "Unsupported"
    };

    public static bool IsSupported(this DesignFileKind kind) =>
        kind is DesignFileKind.Dsn or DesignFileKind.Sch or DesignFileKind.Opj or DesignFileKind.Dsh or DesignFileKind.Pdf;
}
