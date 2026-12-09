namespace SchAi.Application.DsnViewer;

/// <summary>One row of the schematic viewer's find results.</summary>
public sealed class DsnSearchResult
{
    /// <summary>part / net / offpage</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Localized kind label, filled by the UI layer (器件/网络/跨页).</summary>
    public string KindText { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public int PageNumber { get; set; }

    /// <summary>Navigable target: DsnViewerPart, DsnViewerNet or DsnViewerOffPage.</summary>
    public object Target { get; set; } = new();

    /// <summary>Number of placed instances sharing this part key (multi-gate parts).</summary>
    public int InstanceCount { get; set; } = 1;

    public bool IsExact { get; set; }
}

/// <summary>
/// Read-only search across parts, nets and off-page connectors. Property values
/// (Value/Part Number/Footprint/Description and every extracted property) are
/// matched as substrings, so queries like "100nF" or an MPN list every instance.
/// </summary>
public static class DsnViewerSearch
{
    /// <summary>Maximum number of result rows returned per query; counts above this are truncated.</summary>
    public const int MaxResults = 300;

    public static List<DsnSearchResult> Search(DsnViewerDocument document, string query)
    {
        var results = new List<DsnSearchResult>();
        if (document is null || string.IsNullOrWhiteSpace(query))
        {
            return results;
        }

        var needle = query.Trim();
        // Placements sharing one componentKey (multi-gate parts) are merged into a
        // single result row with an instance count, so "U6" does not list look-alike rows.
        foreach (var group in document.Parts.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var part = group.First();
            var exact = string.Equals(part.RefDes, needle, StringComparison.OrdinalIgnoreCase);
            var hit = exact ||
                      Contains(part.Value, needle) ||
                      Contains(part.PartNumber, needle) ||
                      Contains(part.Footprint, needle) ||
                      Contains(part.Description, needle) ||
                      Contains(part.PartType, needle) ||
                      Contains(part.SourcePart, needle);
            if (!hit)
            {
                foreach (var value in part.Properties.Values)
                {
                    if (Contains(value, needle))
                    {
                        hit = true;
                        break;
                    }
                }
            }

            if (hit)
            {
                var instances = group.Count();
                results.Add(new DsnSearchResult
                {
                    Kind = "part",
                    Name = part.RefDes,
                    Detail = BuildPartDetail(part) + (instances > 1 ? $" ×{instances}" : string.Empty),
                    Page = part.Page,
                    PageNumber = PageNumber(document, part.Page),
                    Target = part,
                    InstanceCount = instances,
                    IsExact = exact
                });
            }
        }

        foreach (var net in document.Nets)
        {
            if (!Contains(net.DisplayName, needle))
            {
                continue;
            }

            var exact = string.Equals(net.DisplayName, needle, StringComparison.OrdinalIgnoreCase);
            results.Add(new DsnSearchResult
            {
                Kind = "net",
                Name = net.DisplayName,
                Detail = $"{net.Members.Count} pins{(net.IsPower ? " · PWR" : string.Empty)}{(net.IsGround ? " · GND" : string.Empty)}",
                Page = document.Wires.FirstOrDefault(w =>
                    string.Equals(w.NetKey, net.NetKey, StringComparison.OrdinalIgnoreCase))?.Page ?? net.Page,
                PageNumber = PageNumber(document, net.Page),
                Target = net,
                IsExact = exact
            });
        }

        foreach (var offPage in document.OffPages)
        {
            if (!Contains(offPage.Name, needle))
            {
                continue;
            }

            results.Add(new DsnSearchResult
            {
                Kind = "offpage",
                Name = offPage.Name,
                Detail = OffPageCounterpartText(document, offPage),
                Page = offPage.Page,
                PageNumber = PageNumber(document, offPage.Page),
                Target = offPage,
                IsExact = string.Equals(offPage.Name, needle, StringComparison.OrdinalIgnoreCase)
            });
        }

        // Best matches first: exact refdes/net names, then parts, nets, off-pages.
        return results
            .OrderByDescending(r => r.IsExact)
            .ThenBy(r => KindOrder(r.Kind))
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxResults)
            .ToList();
    }

    private static int KindOrder(string kind) => kind switch
    {
        "part" => 0,
        "net" => 1,
        _ => 2
    };

    private static int PageNumber(DsnViewerDocument document, string pageName)
    {
        var page = document.Pages.FirstOrDefault(p =>
            string.Equals(p.Name, pageName, StringComparison.OrdinalIgnoreCase));
        return page?.Number ?? 0;
    }

    internal static string BuildPartDetail(DsnViewerPart part) =>
        string.Join(" · ", new[]
        {
            part.Value,
            string.IsNullOrEmpty(part.PartNumber) ? null : part.PartNumber,
            string.IsNullOrEmpty(part.Footprint) ? null : part.Footprint,
            string.IsNullOrEmpty(part.PartType) ? null : part.PartType
        }.Where(text => !string.IsNullOrEmpty(text)));

    internal static string OffPageCounterpartText(DsnViewerDocument document, DsnViewerOffPage offPage)
    {
        var pages = document.IntersheetPageNumbers(offPage.Name, offPage.Page);
        return pages.Count == 0
            ? "→ -"
            : "→ " + string.Join(",", pages);
    }

    private static bool Contains(string? value, string needle) =>
        value?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
}
