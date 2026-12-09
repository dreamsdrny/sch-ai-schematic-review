namespace SchAi.Application.DsnViewer;

/// <summary>A point in DBO document units (typically 1 unit = 1/100 inch).</summary>
public readonly record struct DsnPoint(double X, double Y);

/// <summary>Read-only view of an OrCAD Capture design, built from extraction artifacts.</summary>
public sealed class DsnViewerDocument
{
    public string DesignName { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string SchematicName { get; set; } = string.Empty;
    public string ExtractDirectory { get; set; } = string.Empty;
    public string CadenceVersion { get; set; } = "17.4";
    public DateTimeOffset GeneratedAt { get; set; }

    /// <summary>True when graphics.jsonl geometry (wires/labels/junctions) is available.</summary>
    public bool GeometryAvailable { get; set; }

    public double DocUnitsPerInch { get; set; } = 100;

    public List<DsnViewerPage> Pages { get; } = new();
    public List<DsnViewerPart> Parts { get; } = new();
    public List<DsnViewerWire> Wires { get; } = new();
    public List<DsnViewerLabel> Labels { get; } = new();
    public List<DsnViewerGlobal> Globals { get; } = new();
    public List<DsnViewerOffPage> OffPages { get; } = new();
    public List<DsnViewerBusEntry> BusEntries { get; } = new();
    public List<DsnViewerJunction> Junctions { get; } = new();
    public List<DsnViewerCommentGraphic> CommentGraphics { get; } = new();
    public List<DsnViewerNet> Nets { get; } = new();
    public List<DsnViewerPinStub> PinStubs { get; } = new();

    public DsnViewerPage? FindPage(string name) =>
        Pages.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public DsnViewerPart? FindPart(string key) =>
        Parts.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    public DsnViewerPart? FindPartByRefDes(string refDes, string? page = null) =>
        Parts.FirstOrDefault(p => string.Equals(p.RefDes, refDes, StringComparison.OrdinalIgnoreCase) &&
            (page is null || string.Equals(p.Page, page, StringComparison.OrdinalIgnoreCase)));

    public IEnumerable<DsnViewerPart> PartsOnPage(string pageName) =>
        Parts.Where(p => string.Equals(p.Page, pageName, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<DsnViewerWire> WiresOnPage(string pageName) =>
        Wires.Where(w => string.Equals(w.Page, pageName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Wires sharing a net key across every page, used for net highlighting.</summary>
    public IReadOnlyList<DsnViewerWire> NetWires(string netKey) =>
        Wires.Where(w => !string.IsNullOrEmpty(netKey) &&
            string.Equals(w.NetKey, netKey, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Off-page connectors with the same name on other pages (cross-page tracing).</summary>
    public IReadOnlyList<(DsnViewerPage Page, DsnViewerOffPage OffPage)> FindOffPageCounterparts(
        string name, string currentPage) =>
        OffPages
            .Where(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(o.Page, currentPage, StringComparison.OrdinalIgnoreCase))
            .Select(o => (Pages.FirstOrDefault(p =>
                string.Equals(p.Name, o.Page, StringComparison.OrdinalIgnoreCase)) ?? new DsnViewerPage
            {
                Name = o.Page
            }, o))
            .ToList();

    /// <summary>Sorted page numbers where the same-named connector exists (intersheet reference).</summary>
    public IReadOnlyList<int> IntersheetPageNumbers(string name, string currentPage)
    {
        var pageNames = OffPages
            .Where(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(o.Page, currentPage, StringComparison.OrdinalIgnoreCase))
            .Select(o => o.Page)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p, p => Pages.FirstOrDefault(page =>
                string.Equals(page.Name, p, StringComparison.OrdinalIgnoreCase))?.Number ?? 0, StringComparer.OrdinalIgnoreCase);
        return pageNames.Values.Where(n => n > 0).OrderBy(n => n).ToList();
    }

    private Dictionary<string, string>? _firstNetPageCache;

    /// <summary>First page (in design order) where the net has wires; falls back to a member's page.
    /// Built once by a single pass over all wires; the document is read-only after loading.</summary>
    public string? FirstPageOfNet(string netKey)
    {
        if (string.IsNullOrEmpty(netKey))
        {
            return null;
        }

        if (_firstNetPageCache is null)
        {
            var pageOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Pages.Count; i++)
            {
                pageOrder[Pages[i].Name] = i;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wire in Wires)
            {
                if (string.IsNullOrEmpty(wire.NetKey) ||
                    !pageOrder.TryGetValue(wire.Page, out var wirePageIndex))
                {
                    continue;
                }

                if (!map.TryGetValue(wire.NetKey, out var current) ||
                    (pageOrder.TryGetValue(current, out var currentIndex) && wirePageIndex < currentIndex))
                {
                    map[wire.NetKey] = wire.Page;
                }
            }

            _firstNetPageCache = map;
        }

        if (_firstNetPageCache.TryGetValue(netKey, out var page))
        {
            return page;
        }

        return Nets.FirstOrDefault(n => string.Equals(n.NetKey, netKey, StringComparison.OrdinalIgnoreCase))
            ?.Members.FirstOrDefault()?.Page;
    }

    /// <summary>Connection points of a wire polyline: only the first and last vertices are
    /// real connection points; middle vertices are bends and must not be treated as pins.</summary>
    public static IEnumerable<DsnPoint> WireEndpoints(DsnViewerWire wire)
    {
        if (wire.Points.Count == 0)
        {
            yield break;
        }

        yield return wire.Points[0];
        if (wire.Points.Count > 1 &&
            (wire.Points[^1].X != wire.Points[0].X || wire.Points[^1].Y != wire.Points[0].Y))
        {
            yield return wire.Points[^1];
        }
    }

    /// <summary>Wires whose first or last vertex is within tolerance of a point, e.g. at an off-page connector.</summary>
    public IReadOnlyList<DsnViewerWire> WiresNear(string pageName, DsnPoint point, double tolerance) =>
        Wires.Where(w => string.Equals(w.Page, pageName, StringComparison.OrdinalIgnoreCase) &&
            WireEndpoints(w).Any(p => Math.Abs(p.X - point.X) <= tolerance && Math.Abs(p.Y - point.Y) <= tolerance)).ToList();
}

public sealed class DsnViewerPage
{
    public string Name { get; set; } = string.Empty;
    public int Number { get; set; }
    public int PartCount { get; set; }
    public int WireCount { get; set; }
    public int NetCount { get; set; }

    /// <summary>Page size in DBO coordinates; synthesized from content when unavailable.</summary>
    public double Width { get; set; }
    public double Height { get; set; }

    public bool HasTitle { get; set; }
    public string TitlePageName { get; set; } = string.Empty;
    public int TitlePageNumber { get; set; }
    public string TitleDesignName { get; set; } = string.Empty;
    public string TitleSchematicName { get; set; } = string.Empty;
    public string TitlePageSize { get; set; } = string.Empty;
    public long PageModifyDate { get; set; }
    public long PageCreateDate { get; set; }

    /// <summary>Border grid reference labels (OrCAD A/B/C + 1/2/3); 0 = not exported.</summary>
    public int HorizontalLabelCount { get; set; }
    public int VerticalLabelCount { get; set; }
    public bool HorizontalLabelsAreChars { get; set; }
    public bool VerticalLabelsAreChars { get; set; }

    /// <summary>Document units per inch for this page's coordinates (status-bar readout).</summary>
    public double DocUnitsPerInch { get; set; } = 100;

    /// <summary>Bounds of all page content in DBO coordinates (y not flipped).</summary>
    public DsnViewerBounds ContentBounds { get; set; } = new(0, 0, 0, 0);
}

public readonly record struct DsnViewerBounds(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public bool IsValid => MaxX >= MinX && MaxY >= MinY && (MaxX > MinX || MaxY > MinY);
}

public sealed class DsnViewerPart
{
    public string Key { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public string Footprint { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string PartType { get; set; } = string.Empty;
    public string SourcePart { get; set; } = string.Empty;
    public string SourceLibrary { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public int PinCount { get; set; }
    public bool IsIc { get; set; }
    public double LocationX { get; set; }
    public double LocationY { get; set; }
    public int Rotation { get; set; }
    public bool Mirrored { get; set; }

    /// <summary>Symbol bounding box on the page; synthesized when the extraction lacks one.</summary>
    public DsnViewerBounds Bounds { get; set; }
    public bool HasBounds { get; set; }
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DsnViewerPin> Pins { get; } = new();
}

/// <summary>One pin of a placed part with its derived page position, when resolvable.</summary>
public sealed class DsnViewerPin
{
    public string PartKey { get; set; } = string.Empty;
    public string RefDes { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int TypeCode { get; set; }
    public int PinIndex { get; set; }
    public string NetKey { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public bool IsNoConnect { get; set; }

    /// <summary>Connection point on the page in DBO coordinates; null when not derivable.</summary>
    public DsnPoint? Position { get; set; }
}

public sealed class DsnViewerWire
{
    public string Page { get; set; } = string.Empty;
    public List<DsnPoint> Points { get; } = new();
    public string NetKey { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public bool IsBus { get; set; }
}

/// <summary>Short pin line drawn from a wire endpoint toward the symbol body.</summary>
public sealed class DsnViewerPinStub
{
    public string Page { get; set; } = string.Empty;
    public string PartKey { get; set; } = string.Empty;
    public DsnPoint Start { get; set; }
    public DsnPoint End { get; set; }
}

public sealed class DsnViewerLabel
{
    public string Page { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string NetKey { get; set; } = string.Empty;
    public DsnPoint Location { get; set; }
    public int Rotation { get; set; }
}

public sealed class DsnViewerGlobal
{
    public string Page { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string NetName { get; set; } = string.Empty;
    public DsnPoint Location { get; set; }
    public int Rotation { get; set; }
    public bool Mirrored { get; set; }
}

public sealed class DsnViewerOffPage
{
    public string Page { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DsnPoint Location { get; set; }
    public int Rotation { get; set; }
    public bool Mirrored { get; set; }
}

/// <summary>Diagonal tap between a scalar wire and a bus wire.</summary>
public sealed class DsnViewerBusEntry
{
    public string Page { get; set; } = string.Empty;
    public DsnPoint Start { get; set; }
    public DsnPoint End { get; set; }
}

/// <summary>A freehand annotation the designer placed on the page (OrCAD comment graphics).</summary>
public sealed class DsnViewerCommentGraphic
{
    public string Page { get; set; } = string.Empty;

    /// <summary>text / line / box / ellipse / arc / poly</summary>
    public string Kind { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public int Rotation { get; set; }
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public bool Closed { get; set; }
    public List<DsnPoint> Points { get; } = new();

    /// <summary>Optional bounding box (arcs): improves arc/ellipse reconstruction.</summary>
    public DsnViewerBounds? Bounds { get; set; }
}

public sealed class DsnViewerJunction
{
    public string Page { get; set; } = string.Empty;
    public DsnPoint Location { get; set; }
}

public sealed class DsnViewerNet
{
    public string NetKey { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public bool IsPower { get; set; }
    public bool IsGround { get; set; }
    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<DsnViewerNetMember> Members { get; } = new();
}

public sealed class DsnViewerNetMember
{
    public string RefDes { get; set; } = string.Empty;
    public string PinNumber { get; set; } = string.Empty;
    public string PinName { get; set; } = string.Empty;
    public string PinType { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
}
