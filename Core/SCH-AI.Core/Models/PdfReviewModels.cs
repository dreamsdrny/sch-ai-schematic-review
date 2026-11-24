using System.Text.Json;
using System.Text.Json.Serialization;

namespace SchAi.Core.Models;

public sealed class PdfReviewDocument
{
    public string SchemaVersion { get; set; } = "schai/pdf-review/1.0";
    public string SourceHash { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Completed { get; set; }
    public string Reviewer { get; set; } = string.Empty;
    public DateTimeOffset? ReviewedUtc { get; set; }
    public List<PdfReviewPage> Pages { get; set; } = new();
    public List<PdfReviewCandidate> Candidates { get; set; } = new();
}

public sealed class PdfReviewPage
{
    public int Number { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string PreviewPath { get; set; } = string.Empty;
    public double Width { get; set; }
    public double Height { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Geometry { get; set; } = new();
}

public sealed class PdfReviewCandidate
{
    public string Id { get; set; } = string.Empty;
    public int Page { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Decision { get; set; } = "Pending";
    public string Confidence { get; set; } = "Low";
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public string ComponentId { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public int TargetPage { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public List<double> Bbox { get; set; } = new();
    public string Reason { get; set; } = string.Empty;
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Extra { get; set; } = new();
}
