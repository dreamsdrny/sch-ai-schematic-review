using System.Text.Json;
using SchAi.Core.Models;

namespace SchAi.Core.Services;

/// <summary>Validate present contract fields; defaults keep older 1.0 files compatible.</summary>
public static class JsonContract
{
    public static void Validate<T>(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var expected = typeof(T).Name switch
        {
            nameof(ProjectManifest) => "schai/project/1.0", nameof(DesignManifest) => "schai/design/1.0",
            nameof(DesignModel) => "sch-data/1.0", nameof(AnalysisResult) => "schai/analysis/1.0",
            nameof(DesignFacts) => "schai/facts/1.0", nameof(HighSpeedReport) => "schai/highspeed/1.0",
            nameof(PdfReviewDocument) => "schai/pdf-review/1.0", nameof(ChecklistRunResult) => "schai/checklist-result/1.0",
            _ => null
        };
        if (expected is null) return;
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("JSON 顶层必须为对象。");
        ValidateElement(document.RootElement, typeof(T) == typeof(PdfReviewDocument));
        foreach (var property in document.RootElement.EnumerateObject())
            if (property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase) && property.Value.GetString() != expected)
                throw new InvalidDataException("不支持的 JSON schemaVersion: " + property.Value);
    }

    private static void ValidateElement(JsonElement element, bool review)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) ValidateElement(item, review);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("JSON 字段重复: " + property.Name);
                var value = property.Value;
                // Contracts are camelCase; matching is case-insensitive like the C# serializer.
                var name = property.Name.Length == 0 ? "" : char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
                if (value.ValueKind == JsonValueKind.Null && name is
                    ("schemaVersion" or "sourceHash" or "sourceKind" or "sourceFile" or "sourcePath" or "designId" or "projectId" or "runId" or
                     "name" or "refDes" or "displayName" or "value" or "properties" or "pages" or "nets" or "pins" or "components" or
                     "runs" or "designIds" or "findings" or "candidates" or "items" or "status" or "severity" or "bbox" or "kind" or "decision" or
                     "extractDirectory" or "modelDirectory" or "checksDirectory"))
                    throw new InvalidDataException("JSON 字段不能为 null: " + property.Name);
                if (name == "status" && (value.ValueKind != JsonValueKind.String ||
                    !RunStatus.IsKnown(value.GetString()!) && !(Enum.TryParse<CheckStatus>(value.GetString(), out var status) && Enum.IsDefined(status))))
                    throw new InvalidDataException("非法状态: " + value);
                if (name == "severity" && (value.ValueKind != JsonValueKind.String ||
                    !(Enum.TryParse<FindingSeverity>(value.GetString(), out var severity) && Enum.IsDefined(severity)))) throw new InvalidDataException("非法严重度: " + value);
                if (name is "x" or "y" or "x2" or "y2" or "width" or "height" &&
                    (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number)))
                    throw new InvalidDataException("非法坐标: " + property.Name);
                if (name == "bbox" && (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4 ||
                    value.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var n) || !double.IsFinite(n))))
                    throw new InvalidDataException("bbox 必须包含四个有限坐标。");
                if (name == "decision" && value.GetString() is not ("Accepted" or "Rejected" or "Pending"))
                    throw new InvalidDataException("非法 PDF Decision。");
                if (review && name == "kind" && value.GetString() is not ("component" or "pin" or "wire" or "junction" or
                    "crossing" or "crossPage" or "label" or "annotation" or "marker"))
                    throw new InvalidDataException("非法 Kind。");
                // User CAD properties are free text, not contract field names.
                if (name is not ("properties" or "summary" or "classCounts")) ValidateElement(value, review);
            }
        }
    }
}
