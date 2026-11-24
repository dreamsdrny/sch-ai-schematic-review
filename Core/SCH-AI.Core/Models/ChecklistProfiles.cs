using System.Security.Cryptography;
using System.Text;

namespace SchAi.Core.Models;

public static class ChecklistProfiles
{
    public const string Legacy = "schematic-1.0";
    public const string RevA13 = "schematic-A1.3";
    public const string Unrecognized = "unrecognized";
    public const string RevA13FileName = "S-870_000XXX Schematic Design Check List_Rev A1.3.xlsx";
    public const string LegacyFileName = "Schematic Design Check List_ReV1.0.xlsx";

    // Match the actual numbered requirements, not a filename or just the item count.
    // Whitespace/format-only edits are allowed; changed requirements require a new profile.
    public static string Identify(IEnumerable<ChecklistItem> items)
    {
        var text = string.Join("\n", items.OrderBy(i => i.Number).Select(i =>
            $"{i.Number}:" + new string(i.Content.Where(c => !char.IsWhiteSpace(c)).ToArray())));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return hash switch
        {
            "03FA1B32C1DB210B6332453CA59E34ABF4A35C5E5FE053B2A7DC74BCDEF7A16A" => Legacy,
            "C0561154261F008771196D0B883AB936CD26E1C519CD1C1E8ED768077C079CC8" => RevA13,
            _ => Unrecognized
        };
    }
}
