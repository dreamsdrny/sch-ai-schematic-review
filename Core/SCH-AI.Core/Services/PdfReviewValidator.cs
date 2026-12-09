using SchAi.Core.Models;

namespace SchAi.Core.Services;

public static class PdfReviewValidator
{
    public static readonly string[] Kinds = ["component", "pin", "wire", "junction", "crossing", "crossPage", "label", "annotation", "marker"];
    public static void Validate(PdfReviewDocument document)
    {
        if (document.SchemaVersion != "schai/pdf-review/1.0" || document.Pages.Count == 0)
            throw new InvalidDataException("PDF 草稿版本或页面不合法。");
        if (document.Pages.Any(p => p is null) || document.Candidates.Any(p => p is null))
            throw new InvalidDataException("页面或候选不能为 null。");
        if (document.Pages.Select(p => p.Number).Distinct().Count() != document.Pages.Count ||
            document.Candidates.Select(p => p.Id).Distinct().Count() != document.Candidates.Count)
            throw new InvalidDataException("页面编号或候选 ID 重复。");
        var pages = document.Pages.ToDictionary(p => p.Number);
        foreach (var page in pages.Values)
            if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) || page.Width <= 0 || page.Height <= 0)
                throw new InvalidDataException("PDF 页面尺寸无效。");
        foreach (var c in document.Candidates)
        {
            if (!Kinds.Contains(c.Kind) || c.Decision is not ("Accepted" or "Rejected" or "Pending"))
                throw new InvalidDataException($"{c.Id}: Kind/Decision 不合法，请修正。");
            if (!pages.TryGetValue(c.Page, out var page) || c.Bbox is null || c.Bbox.Count != 4 ||
                c.Bbox.Any(v => !double.IsFinite(v)) || c.Bbox[0] > c.Bbox[2] || c.Bbox[1] > c.Bbox[3])
                throw new InvalidDataException($"{c.Id}: 页码或 bbox 无效。");
            if (!double.IsFinite(c.X) || !double.IsFinite(c.Y) || c.X < -3 || c.Y < -3 || c.X > page.Width + 3 || c.Y > page.Height + 3)
                throw new InvalidDataException($"{c.Id}: 坐标无效。");
            if (c.Kind == "wire" && (!double.IsFinite(c.X2) || !double.IsFinite(c.Y2) ||
                c.X2 < -3 || c.Y2 < -3 || c.X2 > page.Width + 3 || c.Y2 > page.Height + 3 ||
                Math.Sqrt(Math.Pow(c.X2 - c.X, 2) + Math.Pow(c.Y2 - c.Y, 2)) < .5))
                throw new InvalidDataException($"{c.Id}: 导线终点/长度无效。");
            if (document.Completed && c.Decision == "Accepted")
            {
                if (c.Kind == "pin" && (string.IsNullOrWhiteSpace(c.PinNumber) ||
                    !document.Candidates.Any(p => p.Id == c.ComponentId && p.Kind == "component" && p.Decision == "Accepted" && p.Page == c.Page)))
                    throw new InvalidDataException($"{c.Id}: 已批准引脚缺编号或对应器件。");
                if (c.Kind == "crossPage" && !new[] { c.ComponentId, c.TargetId }.All(id => document.Candidates.Any(p =>
                    p.Id == id && p.Kind == "label" && p.Decision == "Accepted")))
                    throw new InvalidDataException($"{c.Id}: 跨页关系缺少已批准标签。");
            }
        }
    }
}
