using System.IO;
using System.Text.Json;

namespace SchAi.Application.DsnViewer;

/// <summary>
/// Builds a viewer document from raw Capture extraction artifacts
/// (pages/components/pins/nets/graphics JSONL). Read-only: extraction files are never modified.
/// </summary>
public static class DsnExtractionReader
{
    /// <summary>Wire endpoints must lie within this distance of a part bounding box to count as pins.</summary>
    private const double PinSnapMargin = 25;

    /// <summary>Symbol body is inset from the bounding box so pin stubs remain visible.</summary>
    private const double BodyInset = 25;

    public static DsnViewerDocument Read(string extractDirectory)
    {
        if (string.IsNullOrWhiteSpace(extractDirectory) || !Directory.Exists(extractDirectory))
        {
            throw new DirectoryNotFoundException("提取目录不存在: " + extractDirectory);
        }

        var document = new DsnViewerDocument { ExtractDirectory = Path.GetFullPath(extractDirectory) };
        ReadDesignHeader(document);
        var pages = ReadPages(document);
        var partsByKey = ReadParts(document);
        ReadPins(document, partsByKey);
        var graphicsPath = Path.Combine(extractDirectory, "graphics.jsonl");
        document.GeometryAvailable = File.Exists(graphicsPath);
        if (document.GeometryAvailable)
        {
            ReadGraphics(document, graphicsPath);
            DerivePinPositions(document);
        }
        else
        {
            SynthesizePartBounds(document);
        }

        ReadNets(document);
        ComputePinStubs(document);
        foreach (var page in pages)
        {
            page.ContentBounds = ComputeContentBounds(document, page);
            if (page.Width <= 0)
            {
                page.Width = page.ContentBounds.IsValid ? page.ContentBounds.Width + 400 : 2000;
            }
            if (page.Height <= 0)
            {
                page.Height = page.ContentBounds.IsValid ? page.ContentBounds.Height + 400 : 1500;
            }
        }

        return document;
    }

    private static void ReadDesignHeader(DsnViewerDocument document)
    {
        var path = Path.Combine(document.ExtractDirectory, "design.json");
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using var root = JsonDocument.Parse(File.ReadAllText(path));
            var design = root.RootElement;
            document.DesignName = GetString(design, "name") ?? string.Empty;
            document.SourceFile = GetString(design, "sourceFile") ?? string.Empty;
            document.CadenceVersion = GetString(design, "cadenceVersion") ?? document.CadenceVersion;
            if (design.TryGetProperty("generatedAt", out var generated) &&
                DateTimeOffset.TryParse(generated.GetString(), out var parsed))
            {
                document.GeneratedAt = parsed;
            }
        }
        catch (JsonException)
        {
            // Header is informational only; keep defaults.
        }
    }

    private static List<DsnViewerPage> ReadPages(DsnViewerDocument document)
    {
        var rawPages = ReadJsonl(Path.Combine(document.ExtractDirectory, "pages.jsonl")).ToList();
        var result = new List<DsnViewerPage>();
        foreach (var page in rawPages)
        {
            var model = new DsnViewerPage
            {
                Name = GetString(page, "name") ?? GetString(page, "pageKey") ?? string.Empty,
                Number = GetInt(page, "number"),
                PartCount = GetInt(page, "partCount"),
                WireCount = GetInt(page, "wireCount"),
                NetCount = GetInt(page, "netCount")
            };
            if (string.IsNullOrEmpty(model.Name))
            {
                continue;
            }

            double unitsPerInch = GetDouble(page, "docUnitsPerInch", 100);
            document.DocUnitsPerInch = unitsPerInch;
            model.DocUnitsPerInch = unitsPerInch;
            var rawWidth = GetDouble(page, "pageWidthRaw", 0);
            var rawHeight = GetDouble(page, "pageHeightRaw", 0);
            var isMetric = GetBool(page, "isMetric");
            if (rawWidth > 0)
            {
                // Raw page size is 1/1000 of the paper unit (mil or micrometre).
                model.Width = isMetric ? rawWidth * unitsPerInch / 25400.0 : rawWidth * unitsPerInch / 1000.0;
                model.Height = isMetric ? rawHeight * unitsPerInch / 25400.0 : rawHeight * unitsPerInch / 1000.0;
            }

            model.TitlePageName = GetString(page, "titlePageName") ?? string.Empty;
            model.TitlePageNumber = GetInt(page, "titlePageNumber");
            model.TitleDesignName = GetString(page, "titleDesignName") ?? string.Empty;
            model.TitleSchematicName = GetString(page, "titleSchematicName") ?? string.Empty;
            model.TitlePageSize = GetString(page, "titlePageSize") ?? string.Empty;
            model.PageModifyDate = GetLong(page, "pageModifyDate");
            model.PageCreateDate = GetLong(page, "pageCreateDate");
            model.HorizontalLabelCount = GetInt(page, "horizontalLabelCount");
            model.VerticalLabelCount = GetInt(page, "verticalLabelCount");
            model.HorizontalLabelsAreChars = GetBool(page, "horizontalLabelIsChar");
            model.VerticalLabelsAreChars = GetBool(page, "verticalLabelIsChar");
            model.HasTitle = !string.IsNullOrEmpty(model.TitlePageName) || !string.IsNullOrEmpty(model.TitleDesignName);
            if (!string.IsNullOrEmpty(model.TitleSchematicName))
            {
                document.SchematicName = model.TitleSchematicName;
            }
            result.Add(model);
        }

        document.Pages.AddRange(result);
        return result;
    }

    private static Dictionary<string, List<DsnViewerPart>> ReadParts(DsnViewerDocument document)
    {
        // Records sharing one componentKey (multi-gate parts placed several times) are
        // kept in file order so the pins can be distributed back to the right gate.
        var byKey = new Dictionary<string, List<DsnViewerPart>>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in ReadJsonl(Path.Combine(document.ExtractDirectory, "components.jsonl")))
        {
            var model = new DsnViewerPart
            {
                Key = GetString(part, "componentKey") ?? string.Empty,
                RefDes = GetString(part, "refDes") ?? string.Empty,
                Value = GetString(part, "value") ?? string.Empty,
                PartNumber = GetString(part, "partNumber") ?? string.Empty,
                Footprint = GetString(part, "footprint") ?? string.Empty,
                Description = GetString(part, "description") ?? string.Empty,
                PartType = GetString(part, "partType") ?? string.Empty,
                SourcePart = GetString(part, "sourcePart") ?? string.Empty,
                Page = GetString(part, "page") ?? string.Empty,
                PinCount = GetInt(part, "pinCount"),
                IsIc = GetBool(part, "isIc"),
                LocationX = GetDouble(part, "locationX", 0),
                LocationY = GetDouble(part, "locationY", 0),
                Rotation = GetInt(part, "rotation"),
                Mirrored = GetBool(part, "mirrored")
            };
            if (part.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in properties.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        model.Properties[property.Name] = property.Value.GetString() ?? string.Empty;
                    }
                }
            }

            var x1 = GetDouble(part, "bboxX1", double.NaN);
            var y1 = GetDouble(part, "bboxY1", double.NaN);
            var x2 = GetDouble(part, "bboxX2", double.NaN);
            var y2 = GetDouble(part, "bboxY2", double.NaN);
            if (double.IsFinite(x1) && double.IsFinite(y1) && double.IsFinite(x2) && double.IsFinite(y2))
            {
                model.Bounds = new DsnViewerBounds(
                    Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
                model.HasBounds = true;
            }

            document.Parts.Add(model);
            if (!byKey.TryGetValue(model.Key, out var records))
            {
                byKey[model.Key] = records = new List<DsnViewerPart>();
            }
            records.Add(model);
        }

        document.Parts.Sort((a, b) =>
        {
            var page = string.Compare(a.Page, b.Page, StringComparison.OrdinalIgnoreCase);
            return page != 0 ? page : string.Compare(a.RefDes, b.RefDes, StringComparison.OrdinalIgnoreCase);
        });
        return byKey;
    }

    private static void ReadPins(DsnViewerDocument document, Dictionary<string, List<DsnViewerPart>> partsByKey)
    {
        var pinsByKey = new Dictionary<string, List<DsnViewerPin>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pin in ReadJsonl(Path.Combine(document.ExtractDirectory, "pins.jsonl")))
        {
            var partKey = GetString(pin, "componentKey") ?? string.Empty;
            var model = new DsnViewerPin
            {
                PartKey = partKey,
                RefDes = GetString(pin, "refDes") ?? string.Empty,
                Page = GetString(pin, "page") ?? string.Empty,
                Number = GetString(pin, "pinNumber") ?? string.Empty,
                Name = GetString(pin, "pinName") ?? string.Empty,
                TypeCode = GetInt(pin, "pinTypeCode"),
                PinIndex = GetInt(pin, "pinIndex"),
                NetKey = GetString(pin, "netKey") ?? string.Empty,
                NetName = GetString(pin, "netName") ?? string.Empty,
                IsNoConnect = GetBool(pin, "isNoConnect")
            };
            if (!pinsByKey.TryGetValue(partKey, out var list))
            {
                pinsByKey[partKey] = list = new List<DsnViewerPin>();
            }
            list.Add(model);
        }

        foreach (var (partKey, pins) in pinsByKey)
        {
            if (!partsByKey.TryGetValue(partKey, out var records) || records.Count == 0)
            {
                continue;
            }

            if (records.Count == 1)
            {
                records[0].Pins.AddRange(pins);
                continue;
            }

            // The extractor writes one contiguous pin block per placed gate, each block
            // restarting at pinIndex 0; use those restarts to attribute pins per gate.
            var blocks = SplitPinBlocks(pins);
            if (blocks.Count == records.Count)
            {
                for (var i = 0; i < records.Count; i++)
                {
                    records[i].Pins.AddRange(blocks[i]);
                }
            }
            else
            {
                // Ambiguous (e.g., some gates have no pins): merge onto the first record.
                records[0].Pins.AddRange(pins);
            }
        }
    }

    private static List<List<DsnViewerPin>> SplitPinBlocks(List<DsnViewerPin> pins)
    {
        var blocks = new List<List<DsnViewerPin>>();
        List<DsnViewerPin>? current = null;
        foreach (var pin in pins)
        {
            if (current is null || pin.PinIndex == 0)
            {
                current = new List<DsnViewerPin>();
                blocks.Add(current);
            }

            current.Add(pin);
        }

        return blocks;
    }

    /// <summary>
    /// Derives each pin's page position by matching pin nets to wire endpoints and
    /// power/ground symbol locations that touch the part's bounding box. Rotated and
    /// mirrored parts need no transform knowledge this way; the net topology carries
    /// the position. Unmatched pins keep a null position.
    /// </summary>
    private static void DerivePinPositions(DsnViewerDocument document)
    {
        foreach (var pageGroup in document.Parts.GroupBy(p => p.Page, StringComparer.OrdinalIgnoreCase))
        {
            var pageName = pageGroup.Key;
            // Connection candidates: wire endpoints (first/last vertex only; bends are not
            // connection points) and global symbols, each with its net name.
            var candidates = new List<(DsnPoint Point, string NetName, bool Used)>();
            foreach (var wire in document.Wires)
            {
                if (!string.Equals(wire.Page, pageName, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(wire.NetName))
                {
                    continue;
                }

                foreach (var point in DsnViewerDocument.WireEndpoints(wire))
                {
                    candidates.Add((point, wire.NetName, false));
                }
            }

            foreach (var global in document.Globals)
            {
                if (!string.Equals(global.Page, pageName, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(global.NetName))
                {
                    continue;
                }

                candidates.Add((global.Location, global.NetName, false));
            }

            if (candidates.Count == 0)
            {
                continue;
            }

            foreach (var part in pageGroup)
            {
                if (!part.HasBounds || part.Pins.Count == 0)
                {
                    continue;
                }

                var bounds = part.Bounds;
                var near = new List<int>();
                for (var i = 0; i < candidates.Count; i++)
                {
                    if (Within(bounds, candidates[i].Point, PinSnapMargin))
                    {
                        near.Add(i);
                    }
                }

                if (near.Count == 0)
                {
                    continue;
                }

                foreach (var pin in part.Pins)
                {
                    if (string.IsNullOrEmpty(pin.NetName) || pin.IsNoConnect)
                    {
                        continue;
                    }

                    // Prefer the closest unused candidate whose net matches the pin's net.
                    var best = -1;
                    var bestDistance = double.MaxValue;
                    foreach (var index in near)
                    {
                        if (candidates[index].Used ||
                            !string.Equals(candidates[index].NetName, pin.NetName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var distance = DistanceSq(candidates[index].Point, bounds);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = index;
                        }
                    }

                    if (best >= 0)
                    {
                        candidates[best] = (candidates[best].Point, candidates[best].NetName, true);
                        pin.Position = candidates[best].Point;
                    }
                }
            }
        }
    }

    private static double DistanceSq(DsnPoint point, DsnViewerBounds bounds)
    {
        var cx = (bounds.MinX + bounds.MaxX) / 2;
        var cy = (bounds.MinY + bounds.MaxY) / 2;
        var dx = point.X - cx;
        var dy = point.Y - cy;
        return dx * dx + dy * dy;
    }

    private static void ReadGraphics(DsnViewerDocument document, string graphicsPath)
    {
        foreach (var item in ReadJsonl(graphicsPath))
        {
            var kind = GetString(item, "kind");
            var page = GetString(item, "page") ?? string.Empty;
            switch (kind)
            {
                case "wire":
                    var wire = new DsnViewerWire
                    {
                        Page = page,
                        NetKey = GetString(item, "netKey") ?? string.Empty,
                        NetName = GetString(item, "netName") ?? string.Empty,
                        IsBus = GetBool(item, "isBus")
                    };
                    if (item.TryGetProperty("points", out var points) && points.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var point in points.EnumerateArray())
                        {
                            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 2)
                            {
                                continue;
                            }
                            wire.Points.Add(new DsnPoint(
                                point[0].GetDouble(),
                                point[1].GetDouble()));
                        }
                    }

                    if (wire.Points.Count >= 2)
                    {
                        document.Wires.Add(wire);
                    }
                    break;
                case "junction":
                    document.Junctions.Add(new DsnViewerJunction
                    {
                        Page = page,
                        Location = new DsnPoint(GetDouble(item, "x", 0), GetDouble(item, "y", 0))
                    });
                    break;
                case "alias":
                    document.Labels.Add(new DsnViewerLabel
                    {
                        Page = page,
                        Name = GetString(item, "name") ?? string.Empty,
                        DisplayName = GetString(item, "displayName") ?? GetString(item, "name") ?? string.Empty,
                        NetKey = GetString(item, "netKey") ?? string.Empty,
                        Location = new DsnPoint(GetDouble(item, "x", 0), GetDouble(item, "y", 0)),
                        Rotation = GetInt(item, "rotation")
                    });
                    break;
                case "global":
                    document.Globals.Add(new DsnViewerGlobal
                    {
                        Page = page,
                        Name = GetString(item, "name") ?? string.Empty,
                        NetName = GetString(item, "netName") ?? string.Empty,
                        Location = new DsnPoint(GetDouble(item, "x", 0), GetDouble(item, "y", 0)),
                        Rotation = GetInt(item, "rotation"),
                        Mirrored = GetBool(item, "mirror")
                    });
                    break;
                case "offpage":
                    document.OffPages.Add(new DsnViewerOffPage
                    {
                        Page = page,
                        Name = GetString(item, "name") ?? string.Empty,
                        Location = new DsnPoint(GetDouble(item, "x", 0), GetDouble(item, "y", 0)),
                        Rotation = GetInt(item, "rotation"),
                        Mirrored = GetBool(item, "mirror")
                    });
                    break;
                case "busentry":
                    document.BusEntries.Add(new DsnViewerBusEntry
                    {
                        Page = page,
                        Start = new DsnPoint(GetDouble(item, "x1", 0), GetDouble(item, "y1", 0)),
                        End = new DsnPoint(GetDouble(item, "x2", 0), GetDouble(item, "y2", 0))
                    });
                    break;
                case "cg-text":
                case "cg-line":
                case "cg-box":
                case "cg-ellipse":
                case "cg-arc":
                case "cg-poly":
                    var graphic = new DsnViewerCommentGraphic
                    {
                        Page = page,
                        Kind = kind["cg-".Length..],
                        Text = GetString(item, "text") ?? string.Empty,
                        Rotation = GetInt(item, "rotation"),
                        X1 = GetDouble(item, "x1", GetDouble(item, "x", 0)),
                        Y1 = GetDouble(item, "y1", GetDouble(item, "y", 0)),
                        X2 = GetDouble(item, "x2", 0),
                        Y2 = GetDouble(item, "y2", 0),
                        Closed = GetBool(item, "closed")
                    };
                    if (item.TryGetProperty("points", out var cgPoints) && cgPoints.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var point in cgPoints.EnumerateArray())
                        {
                            if (point.ValueKind == JsonValueKind.Array && point.GetArrayLength() >= 2)
                            {
                                graphic.Points.Add(new DsnPoint(point[0].GetDouble(), point[1].GetDouble()));
                            }
                        }
                    }

                    if (item.TryGetProperty("bbox", out var cgBox) && cgBox.ValueKind == JsonValueKind.Array &&
                        cgBox.GetArrayLength() >= 4)
                    {
                        var bx1 = cgBox[0].GetDouble();
                        var by1 = cgBox[1].GetDouble();
                        var bx2 = cgBox[2].GetDouble();
                        var by2 = cgBox[3].GetDouble();
                        graphic.Bounds = new DsnViewerBounds(
                            Math.Min(bx1, bx2), Math.Min(by1, by2), Math.Max(bx1, bx2), Math.Max(by1, by2));
                    }

                    document.CommentGraphics.Add(graphic);
                    break;
            }
        }
    }

    private static void ReadNets(DsnViewerDocument document)
    {
        foreach (var net in ReadJsonl(Path.Combine(document.ExtractDirectory, "nets.jsonl")))
        {
            var model = new DsnViewerNet
            {
                NetKey = GetString(net, "netKey") ?? string.Empty,
                DisplayName = GetString(net, "displayName") ?? GetString(net, "netName") ??
                    GetString(net, "name") ?? string.Empty,
                Page = GetString(net, "page") ?? string.Empty,
                IsPower = GetBool(net, "isPower"),
                IsGround = GetBool(net, "isGround")
            };
            if (net.TryGetProperty("members", out var members) && members.ValueKind == JsonValueKind.Array)
            {
                foreach (var member in members.EnumerateArray())
                {
                    model.Members.Add(new DsnViewerNetMember
                    {
                        RefDes = GetString(member, "refDes") ?? string.Empty,
                        PinNumber = GetString(member, "pinNumber") ?? string.Empty,
                        PinName = GetString(member, "pinName") ?? string.Empty,
                        PinType = GetString(member, "pinType") ?? string.Empty,
                        Page = GetString(member, "page") ?? string.Empty
                    });
                }
            }

            if (net.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in properties.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        model.Properties[property.Name] = property.Value.GetString() ?? string.Empty;
                    }
                }
            }

            document.Nets.Add(model);
        }
    }

    /// <summary>Fallback for extractions without geometry: approximate symbol boxes from pin counts.</summary>
    private static void SynthesizePartBounds(DsnViewerDocument document)
    {
        foreach (var part in document.Parts)
        {
            if (part.HasBounds)
            {
                continue;
            }

            var pins = Math.Max(2, part.PinCount);
            var width = Math.Max(120, 40 + Math.Min(pins, 20) * 20);
            var height = Math.Max(100, 40 + Math.Min(pins / 2, 16) * 30);
            part.Bounds = new DsnViewerBounds(
                part.LocationX - width / 2,
                part.LocationY - height / 2,
                part.LocationX + width / 2,
                part.LocationY + height / 2);
            part.HasBounds = true;
        }
    }

    private static void ComputePinStubs(DsnViewerDocument document)
    {
        if (!document.GeometryAvailable)
        {
            return;
        }

        var partsByPage = document.Parts
            .GroupBy(p => p.Page, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var wireGroup in document.Wires.GroupBy(w => w.Page, StringComparer.OrdinalIgnoreCase))
        {
            if (!partsByPage.TryGetValue(wireGroup.Key, out var parts))
            {
                continue;
            }

            var endpoints = wireGroup.SelectMany(DsnViewerDocument.WireEndpoints).ToList();
            foreach (var part in parts)
            {
                if (!part.HasBounds)
                {
                    continue;
                }

                var bounds = part.Bounds;
                var body = Inset(bounds, BodyInset);
                foreach (var point in endpoints)
                {
                    if (!Within(bounds, point, PinSnapMargin))
                    {
                        continue;
                    }

                    var anchor = ClampToRect(body, point);
                    if (Math.Abs(anchor.X - point.X) + Math.Abs(anchor.Y - point.Y) > 1)
                    {
                        document.PinStubs.Add(new DsnViewerPinStub
                        {
                            Page = wireGroup.Key,
                            PartKey = part.Key,
                            Start = point,
                            End = anchor
                        });
                    }
                }
            }
        }
    }

    private static DsnViewerBounds Inset(DsnViewerBounds bounds, double inset)
    {
        var horizontal = Math.Max(0, Math.Min(inset, bounds.Width / 4));
        var vertical = Math.Max(0, Math.Min(inset, bounds.Height / 4));
        return new DsnViewerBounds(
            bounds.MinX + horizontal,
            bounds.MinY + vertical,
            bounds.MaxX - horizontal,
            bounds.MaxY - vertical);
    }

    private static bool Within(DsnViewerBounds bounds, DsnPoint point, double margin) =>
        point.X >= bounds.MinX - margin && point.X <= bounds.MaxX + margin &&
        point.Y >= bounds.MinY - margin && point.Y <= bounds.MaxY + margin;

    private static DsnPoint ClampToRect(DsnViewerBounds rect, DsnPoint point) => new(
        Math.Clamp(point.X, rect.MinX, rect.MaxX),
        Math.Clamp(point.Y, rect.MinY, rect.MaxY));

    private static DsnViewerBounds ComputeContentBounds(DsnViewerDocument document, DsnViewerPage page)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        void Include(DsnPoint point)
        {
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        void IncludeRect(DsnViewerBounds bounds)
        {
            if (!bounds.IsValid)
            {
                return;
            }
            Include(new DsnPoint(bounds.MinX, bounds.MinY));
            Include(new DsnPoint(bounds.MaxX, bounds.MaxY));
        }

        foreach (var part in document.Parts)
        {
            if (string.Equals(part.Page, page.Name, StringComparison.OrdinalIgnoreCase))
            {
                IncludeRect(part.Bounds);
            }
        }

        foreach (var wire in document.Wires)
        {
            if (string.Equals(wire.Page, page.Name, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var point in wire.Points)
                {
                    Include(point);
                }
            }
        }

        foreach (var label in document.Labels.Where(l => string.Equals(l.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Include(label.Location);
        }

        foreach (var global in document.Globals.Where(g => string.Equals(g.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Include(global.Location);
        }

        foreach (var offPage in document.OffPages.Where(o => string.Equals(o.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Include(offPage.Location);
        }

        foreach (var junction in document.Junctions.Where(j => string.Equals(j.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Include(junction.Location);
        }

        foreach (var busEntry in document.BusEntries.Where(b => string.Equals(b.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            Include(busEntry.Start);
            Include(busEntry.End);
        }

        foreach (var graphic in document.CommentGraphics.Where(cg =>
            string.Equals(cg.Page, page.Name, StringComparison.OrdinalIgnoreCase)))
        {
            if (graphic.Points.Count > 0)
            {
                foreach (var point in graphic.Points)
                {
                    Include(point);
                }
            }
            else
            {
                Include(new DsnPoint(graphic.X1, graphic.Y1));
                if (graphic.Kind != "text")
                {
                    Include(new DsnPoint(graphic.X2, graphic.Y2));
                }
            }

            if (graphic.Bounds is { } graphicBounds)
            {
                Include(new DsnPoint(graphicBounds.MinX, graphicBounds.MinY));
                Include(new DsnPoint(graphicBounds.MaxX, graphicBounds.MaxY));
            }
        }

        return minX == double.MaxValue ? new DsnViewerBounds(0, 0, 0, 0) : new DsnViewerBounds(minX, minY, maxX, maxY);
    }

    private static IEnumerable<JsonElement> ReadJsonl(string path)
    {
        if (!File.Exists(path))
        {
            yield break;
        }

        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            JsonElement element;
            try
            {
                using var document = JsonDocument.Parse(trimmed);
                element = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }

            if (element.ValueKind == JsonValueKind.Object)
            {
                yield return element;
            }
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int GetInt(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value))
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Number:
                    return value.TryGetInt32(out var result) ? result : (int)value.GetDouble();
                case JsonValueKind.String:
                    return int.TryParse(value.GetString(), out var text) ? text : 0;
            }
        }

        return 0;
    }

    private static double GetDouble(JsonElement element, string name, double fallback)
    {
        if (element.TryGetProperty(name, out var value))
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Number:
                    return value.GetDouble();
                case JsonValueKind.String when double.TryParse(value.GetString(), out var text):
                    return text;
            }
        }

        return fallback;
    }

    private static long GetLong(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value))
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Number:
                    return value.TryGetInt64(out var result) ? result : (long)value.GetDouble();
                case JsonValueKind.String when long.TryParse(value.GetString(), out var text):
                    return text;
            }
        }

        return 0;
    }

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false
        };
}
