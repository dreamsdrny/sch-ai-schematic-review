using ClosedXML.Excel;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;

namespace SchAi.Reports.Checklist;

/// <summary>Read real BIFF .xls files without Excel, keeping the original file read-only.</summary>
public static class ChecklistWorkbook
{
    public const string InputFilter = "Excel 检查表 (*.xlsx;*.xls;*.xltx)|*.xlsx;*.xls;*.xltx|Excel 工作簿 (*.xlsx)|*.xlsx|Excel 97-2003 (*.xls)|*.xls|Excel 模板 (*.xltx)|*.xltx";
    public const string OutputFilter = "Excel 工作簿 (*.xlsx)|*.xlsx|Excel 97-2003 (*.xls)|*.xls";
    public const string LegacyNotice = "旧版 .xls 会转换后填写：保留单元格、公式、常用格式、合并区域及列表验证；宏、图片、图表、富文本、批注、超链接、条件格式、冻结窗格、非列表验证和特殊打印设置不保证保留。建议导出 .xlsx。";

    public static XLWorkbook Open(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".xlsx" or ".xltx") return new XLWorkbook(path);
        if (extension != ".xls") throw new NotSupportedException("检查表支持 .xlsx、.xls、.xltx。请将其他格式另存为这些格式后使用。");
        using var stream = File.OpenRead(path);
        var source = WorkbookFactory.Create(stream);
        using var sourceLifetime = new WorkbookLifetime(source);
        var converted = new XSSFWorkbook();
        using var convertedLifetime = new WorkbookLifetime(converted);
        Copy(source, converted);
        // Regression confirms ClosedXML SaveAs reuses this input stream. Keep it
        // reachable through the workbook; no external file handle is retained.
        var buffer = new MemoryStream();
        converted.Write(buffer, true);
        buffer.Position = 0;
        try { return new XLWorkbook(buffer); }
        catch { buffer.Dispose(); throw; }
    }

    public static void Save(XLWorkbook workbook, string path, CancellationToken cancellationToken = default)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".schai-" + Guid.NewGuid().ToString("N") + Path.GetExtension(path));
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCore(workbook, temporary);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void SaveCore(XLWorkbook workbook, string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".xlsx")
        {
            workbook.SaveAs(path);
            return;
        }
        if (extension != ".xls") throw new NotSupportedException("报告输出支持 .xlsx 或 .xls，请选择正确的扩展名。");
        using var buffer = new MemoryStream();
        workbook.SaveAs(buffer);
        buffer.Position = 0;
        var source = WorkbookFactory.Create(buffer);
        using var sourceLifetime = new WorkbookLifetime(source);
        var converted = new HSSFWorkbook();
        using var convertedLifetime = new WorkbookLifetime(converted);
        Copy(source, converted);
        using var output = File.Create(path);
        converted.Write(output);
    }

    private static void Copy(IWorkbook source, IWorkbook target)
    {
        var styles = new Dictionary<short, ICellStyle>();
        var fonts = new Dictionary<int, IFont>();
        for (var index = 0; index < source.NumberOfSheets; index++)
        {
            var original = source.GetSheetAt(index);
            if (target is HSSFWorkbook && original.LastRowNum >= 65536)
                throw new InvalidDataException(".xls 最多支持 65536 行，请改为导出 .xlsx。");
            var sheet = target.CreateSheet(original.SheetName);
            sheet.DefaultColumnWidth = original.DefaultColumnWidth;
            sheet.DefaultRowHeight = original.DefaultRowHeight;
            sheet.DisplayGridlines = original.DisplayGridlines;
            var lastColumn = 0;
            foreach (IRow row in original)
            {
                var newRow = sheet.CreateRow(row.RowNum);
                newRow.Height = row.Height;
                newRow.ZeroHeight = row.ZeroHeight;
                foreach (ICell cell in row)
                {
                    if (target is HSSFWorkbook && cell.ColumnIndex >= 256)
                        throw new InvalidDataException(".xls 最多支持 256 列，请改为导出 .xlsx。");
                    lastColumn = Math.Max(lastColumn, cell.ColumnIndex);
                    var newCell = newRow.CreateCell(cell.ColumnIndex);
                    switch (cell.CellType)
                    {
                        case CellType.String: newCell.SetCellValue(cell.StringCellValue); break;
                        case CellType.Numeric: newCell.SetCellValue(cell.NumericCellValue); break;
                        case CellType.Boolean: newCell.SetCellValue(cell.BooleanCellValue); break;
                        case CellType.Formula: newCell.SetCellFormula(cell.CellFormula); break;
                        case CellType.Error: newCell.SetCellErrorValue(cell.ErrorCellValue); break;
                    }
                    var originalStyle = cell.CellStyle;
                    if (!styles.TryGetValue(originalStyle.Index, out var style))
                    {
                        style = CopyStyle(source, target, originalStyle, fonts);
                        styles[originalStyle.Index] = style;
                    }
                    newCell.CellStyle = style;
                }
            }
            for (var col = 0; col <= lastColumn; col++)
            {
                sheet.SetColumnWidth(col, original.GetColumnWidth(col));
                sheet.SetColumnHidden(col, original.IsColumnHidden(col));
            }
            for (var merge = 0; merge < original.NumMergedRegions; merge++)
            {
                var region = original.GetMergedRegion(merge);
                sheet.AddMergedRegion(new CellRangeAddress(region.FirstRow, region.LastRow, region.FirstColumn, region.LastColumn));
            }
            foreach (var validation in original.GetDataValidations())
            {
                var constraint = validation.ValidationConstraint;
                if (constraint.GetValidationType() != ValidationType.LIST) continue;
                var helper = sheet.GetDataValidationHelper();
                var list = constraint.ExplicitListValues;
                var newConstraint = list is { Length: > 0 }
                    ? helper.CreateExplicitListConstraint(list)
                    : helper.CreateFormulaListConstraint(constraint.Formula1);
                var newValidation = helper.CreateValidation(newConstraint, validation.Regions);
                newValidation.EmptyCellAllowed = validation.EmptyCellAllowed;
                newValidation.ShowErrorBox = validation.ShowErrorBox;
                newValidation.SuppressDropDownArrow = validation.SuppressDropDownArrow;
                sheet.AddValidationData(newValidation);
            }
            sheet.PrintSetup.Landscape = original.PrintSetup.Landscape;
            sheet.PrintSetup.PaperSize = original.PrintSetup.PaperSize;
        }
        for (var index = 0; index < source.NumberOfNames; index++)
        {
            var original = source.GetNameAt(index);
            if (original.NameName.StartsWith("_xlnm.", StringComparison.OrdinalIgnoreCase)) continue;
            var name = target.CreateName();
            name.SheetIndex = original.SheetIndex;
            name.NameName = original.NameName;
            name.RefersToFormula = original.RefersToFormula;
        }
        target.SetActiveSheet(source.ActiveSheetIndex);
    }

    private static ICellStyle CopyStyle(IWorkbook source, IWorkbook target, ICellStyle original, Dictionary<int, IFont> fonts)
    {
        var style = target.CreateCellStyle();
        style.Alignment = original.Alignment;
        style.VerticalAlignment = original.VerticalAlignment;
        style.WrapText = original.WrapText;
        style.ShrinkToFit = original.ShrinkToFit;
        style.Rotation = original.Rotation;
        style.Indention = original.Indention;
        style.IsLocked = original.IsLocked;
        style.IsHidden = original.IsHidden;
        style.BorderTop = original.BorderTop;
        style.BorderBottom = original.BorderBottom;
        style.BorderLeft = original.BorderLeft;
        style.BorderRight = original.BorderRight;
        style.FillPattern = original.FillPattern;
        style.FillForegroundColor = ConvertColor(source, target, original.FillForegroundColor,
            (original as XSSFCellStyle)?.FillForegroundXSSFColor);
        style.FillBackgroundColor = ConvertColor(source, target, original.FillBackgroundColor,
            (original as XSSFCellStyle)?.FillBackgroundXSSFColor);
        if (source is HSSFWorkbook hssf && style is XSSFCellStyle xssf)
        {
            var color = hssf.GetCustomPalette().GetColor(original.FillForegroundColor)?.GetTriplet();
            if (color is not null) xssf.SetFillForegroundColor(RgbColor(color));
            color = hssf.GetCustomPalette().GetColor(original.FillBackgroundColor)?.GetTriplet();
            if (color is not null) xssf.SetFillBackgroundColor(RgbColor(color));
        }
        style.TopBorderColor = ConvertColor(source, target, original.TopBorderColor, null);
        style.BottomBorderColor = ConvertColor(source, target, original.BottomBorderColor, null);
        style.LeftBorderColor = ConvertColor(source, target, original.LeftBorderColor, null);
        style.RightBorderColor = ConvertColor(source, target, original.RightBorderColor, null);
        style.DataFormat = target.CreateDataFormat().GetFormat(original.GetDataFormatString() ?? "General");
        if (!fonts.TryGetValue(original.FontIndex, out var font))
        {
            var oldFont = source.GetFontAt(original.FontIndex);
            font = target.CreateFont();
            font.FontName = oldFont.FontName;
            font.FontHeight = oldFont.FontHeight;
            font.IsBold = oldFont.IsBold;
            font.IsItalic = oldFont.IsItalic;
            font.IsStrikeout = oldFont.IsStrikeout;
            font.Underline = oldFont.Underline;
            font.TypeOffset = oldFont.TypeOffset;
            font.Color = ConvertColor(source, target, oldFont.Color, (oldFont as XSSFFont)?.GetXSSFColor());
            fonts[original.FontIndex] = font;
        }
        style.SetFont(font);
        return style;
    }

    private static short ConvertColor(IWorkbook source, IWorkbook target, short indexed, XSSFColor? color)
    {
        if (target is not HSSFWorkbook hssf) return indexed;
        var rgb = color?.RGB;
        if (rgb is { Length: >= 3 })
            return hssf.GetCustomPalette().FindSimilarColor(rgb[^3], rgb[^2], rgb[^1]).Indexed;
        return indexed;
    }

    private static XSSFColor RgbColor(byte[] triplet)
    {
        var color = new XSSFColor();
        color.SetRgb(triplet);
        return color;
    }
}
