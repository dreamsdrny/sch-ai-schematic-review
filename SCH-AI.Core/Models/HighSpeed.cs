namespace SchAi.Core.Models;

public sealed class HighSpeedReport
{
    public string SchemaVersion { get; set; } = "schai/highspeed/1.0";
    public string DesignId { get; set; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public double ClockMhzThreshold { get; set; } = 50.0;
    public double DataMbpsThreshold { get; set; } = 100.0;
    public Dictionary<string, int> Summary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> ClassCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<HighSpeedNet> Nets { get; set; } = new();
}

public sealed class HighSpeedNet
{
    public string Net { get; set; } = string.Empty;
    public string SignalClass { get; set; } = string.Empty;
    public string Topology { get; set; } = string.Empty;
    public string RateHint { get; set; } = string.Empty;
    public double? ClockMhz { get; set; }
    public string Confidence { get; set; } = "Low";
    public bool IsHighSpeed { get; set; }
    public List<string> MatchedBy { get; set; } = new();
    public string TargetImpedance { get; set; } = string.Empty;
    public string ImpedanceTolerance { get; set; } = string.Empty;
    public bool ImpedanceControl { get; set; }
    public string LengthMatchGroup { get; set; } = string.Empty;
    public string SkewSpec { get; set; } = string.Empty;
    public List<HsTermination> Terminations { get; set; } = new();
    public List<HsEndpoint> Endpoints { get; set; } = new();
    public List<string> Pages { get; set; } = new();
    public string Evidence { get; set; } = string.Empty;
    public string Source { get; set; } = "derived";
    public string Notes { get; set; } = string.Empty;
}

public sealed class HsTermination
{
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string NetA { get; set; } = string.Empty;
    public string NetB { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}

public sealed class HsEndpoint
{
    public string RefDes { get; set; } = string.Empty;
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string PinType { get; set; } = string.Empty;
    public string PartType { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}
