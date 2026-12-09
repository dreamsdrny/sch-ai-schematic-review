using System.Globalization;
using System.Text.RegularExpressions;

namespace SchAi.Core.Services;

/// <summary>Parses schematic values into ohms or farads without guessing ambiguous units.</summary>
public static class ComponentValueParser
{
    public static bool TryParse(string? text, bool capacitor, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().Replace("μ", "u").Replace("µ", "u").Replace("Ω", "Ω");
        var explicitUnit = Regex.IsMatch(text, capacitor ? "(?i)F$" : "(?i)(ohms?|Ω)$");
        text = Regex.Replace(text, capacitor ? "(?i)F$" : "(?i)(ohms?|Ω)$", "").Trim();

        if (capacitor && !explicitUnit && Regex.IsMatch(text, @"^\d{3}$"))
        {
            // Three-digit capacitor marking: two significant digits, multiplier in pF.
            value = int.Parse(text[..2], CultureInfo.InvariantCulture) * Math.Pow(10, text[2] - '0') * 1e-12;
            return true;
        }

        var match = Regex.Match(text, @"^(?<n>\d+(?:\.\d+)?|)(?<space>\s*)(?<u>[RrKkMmGgPpNnUu]?)(?<tail>\d*)$");
        if (!match.Success) return false;
        var number = match.Groups["n"].Value;
        var unit = match.Groups["u"].Value;
        var tail = match.Groups["tail"].Value;
        if (tail.Length > 0)
        {
            if (unit.Length == 0 || number.Contains('.') || match.Groups["space"].Length > 0) return false;
            number = (number.Length == 0 ? "0" : number) + "." + tail;
        }
        if (capacitor && unit.Length == 0 && !explicitUnit) return false;
        if (!double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)) return false;

        var factor = unit switch
        {
            "p" or "P" when capacitor => 1e-12,
            "n" or "N" when capacitor => 1e-9,
            "u" or "U" when capacitor => 1e-6,
            "m" => 1e-3,
            "M" when !capacitor => 1e6,
            "k" or "K" when !capacitor => 1e3,
            "g" or "G" when !capacitor => 1e9,
            "r" or "R" when !capacitor => 1,
            "" => 1,
            _ => double.NaN
        };
        value = parsed * factor;
        return double.IsFinite(value) && value >= 0;
    }
}
