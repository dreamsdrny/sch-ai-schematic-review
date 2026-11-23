using ClosedXML.Excel;
using SchAi.Core.Models;

namespace SchAi.Reports.Checklist;

public sealed class ChecklistTemplateReader
{
    public ChecklistTemplateInfo Read(string templatePath)
    {
        using var workbook = ChecklistWorkbook.Open(templatePath);
        var worksheet = workbook.Worksheets.FirstOrDefault(ws =>
            ws.Name.Replace("_", " ").Trim().Equals("check list", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("检查表缺少 'check list' 工作表。请使用支持的原理图检查表模板。");
        var info = new ChecklistTemplateInfo
        {
            WorksheetName = worksheet.Name,
            ProjectName = worksheet.Cell(1, 3).GetString().Trim(),
            ProjectPhase = worksheet.Cell(1, 6).GetString().Trim(),
            ReviewMembers = worksheet.Cell(2, 3).GetString().Trim()
        };

        var reviewDateText = worksheet.Cell(2, 6).GetString().Trim();
        if (DateTime.TryParse(reviewDateText, out var reviewDate))
        {
            info.ReviewDate = reviewDate;
        }

        var lastCategory = string.Empty;
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 3;
        for (var row = 4; row <= lastRow; row++)
        {
            var category = worksheet.Cell(row, 1).GetString().Trim();
            if (!string.IsNullOrWhiteSpace(category))
            {
                lastCategory = category.Replace("\r", " ").Replace("\n", " ").Trim();
            }

            var numberText = worksheet.Cell(row, 2).GetString().Trim();
            if (!int.TryParse(numberText, out var number) || number <= 0)
            {
                continue;
            }

            var content = worksheet.Cell(row, 4).GetString().Trim();
            if (string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            info.Items.Add(new ChecklistItem
            {
                Row = row,
                Category = lastCategory,
                Number = number,
                Grade = worksheet.Cell(row, 3).GetString().Trim(),
                Content = content,
                ExistingNote = worksheet.Cell(row, 6).GetString().Trim()
            });
        }

        if (info.Items.Count == 0)
        {
            throw new InvalidDataException("检查表没有可读取的条目：应在 B 列填写编号、D 列填写检查内容。");
        }
        if (info.Items.GroupBy(i => i.Number).Any(g => g.Count() > 1))
        {
            throw new InvalidDataException("检查表存在重复编号，无法安全映射检查规则。");
        }

        info.ProfileId = ChecklistProfiles.Identify(info.Items);
        return info;
    }
}
