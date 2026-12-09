namespace SchAi.Core.Models;

public sealed class DesignFacts
{
    public string SchemaVersion { get; set; } = "schai/facts/1.0";
    public string DesignId { get; set; } = string.Empty;
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<FactPowerRail> PowerRails { get; set; } = new();
    public List<FactConnector> Connectors { get; set; } = new();
    public List<FactClock> Clocks { get; set; } = new();
    public List<FactComponent> Protection { get; set; } = new();
    public List<FactReset> Resets { get; set; } = new();
    public List<FactJtagPin> JtagPins { get; set; } = new();
    public List<FactTestPoint> TestPoints { get; set; } = new();
    public List<FactDiffPair> DifferentialPairs { get; set; } = new();
    public List<string> DdrRefs { get; set; } = new();
    public List<string> EthernetRefs { get; set; } = new();
    public Dictionary<string, int> Summary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class FactPowerRail
{
    public string NetId { get; set; } = string.Empty;
    public string Net { get; set; } = string.Empty;
    public string Voltage { get; set; } = string.Empty;
    public List<string> SourceRefs { get; set; } = new();
    public List<string> LoadIcs { get; set; } = new();
    public List<string> DecouplingCaps { get; set; } = new();
    public List<string> OtherRefs { get; set; } = new();
    public int PinCount { get; set; }
    public string Page { get; set; } = string.Empty;
}

public sealed class FactComponent
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public List<string> Nets { get; set; } = new();
    public string Page { get; set; } = string.Empty;
}

public sealed class FactConnector
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public int PinCount { get; set; }
    public int GndPins { get; set; }
    public List<string> Nets { get; set; } = new();
    public List<string> HighSpeedNets { get; set; } = new();
    public List<string> UnconnectedPins { get; set; } = new();
    public string Page { get; set; } = string.Empty;
}

public sealed class FactClock
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public List<string> OutputNets { get; set; } = new();
    public List<string> LoadCaps { get; set; } = new();
    public List<string> TargetRefs { get; set; } = new();
    public string Page { get; set; } = string.Empty;
}

public sealed class FactReset
{
    public string NetId { get; set; } = string.Empty;
    public string Net { get; set; } = string.Empty;
    public List<string> Drivers { get; set; } = new();
    public List<string> Receivers { get; set; } = new();
    public List<string> PullUp { get; set; } = new();
    public List<string> PullDown { get; set; } = new();
    public List<string> SeriesResistors { get; set; } = new();
    public List<string> CapsToGnd { get; set; } = new();
    public string Page { get; set; } = string.Empty;
}

public sealed class FactJtagPin
{
    public string ComponentId { get; set; } = string.Empty;
    public string PinId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string Net { get; set; } = string.Empty;
    public string Pull { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}

public sealed class FactTestPoint
{
    public string ComponentId { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Net { get; set; } = string.Empty;
    public string NearGroundTp { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}

public sealed class FactDiffPair
{
    public string PositiveId { get; set; } = string.Empty;
    public string NegativeId { get; set; } = string.Empty;
    public string Base { get; set; } = string.Empty;
    public string Positive { get; set; } = string.Empty;
    public string Negative { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}
