using SchAi.Adapter.Capture;
using SchAi.Application.DsnViewer;
using SchAi.Core.Services;
using SchAi.Data.Workspace;

namespace SchAi.Tests;

public sealed class DsnViewerTests
{
    [Fact]
    public void Reader_ParsesGeometryExtraction()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "design.json",
                """
                {"schemaVersion":"sch-data/raw/1.0","name":"DEMO","sourceFile":"demo.dsn","cadenceVersion":"17.4","generatedAt":"2026-12-09T10:00:00+08:00","pageCount":1,"componentCount":2,"pinCount":4,"netCount":1}
                """);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"PAGE1","name":"PAGE1","number":1,"partCount":2,"wireCount":2,"netCount":1,"pageWidthRaw":420000,"pageHeightRaw":297000,"isMetric":true,"docUnitsPerInch":100.0,"titlePageName":"PAGE1","titlePageNumber":3,"titleDesignName":"DEMO","titleSchematicName":"SCHEMATIC1","titlePageSize":"A3","pageModifyDate":1792465640,"pageCreateDate":1652321108,"horizontalLabelCount":5,"verticalLabelCount":4,"horizontalLabelIsChar":false,"verticalLabelIsChar":true}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"PAGE1|R1|R1","refDes":"R1","value":"10k","partNumber":"PN1","footprint":"R0402","description":"","partType":"RES","sourceLibrary":"LIB.OLB","sourcePart":"R.Normal","page":"PAGE1","occurrencePath":"R1","pinCount":2,"isIc":false,"locationX":100,"locationY":200,"rotation":0,"mirrored":false,"bboxX1":100,"bboxY1":200,"bboxX2":160,"bboxY2":250,"properties":{"Value":"10k","Voltage":"50V"}}
                {"componentKey":"PAGE1|U1|U1","refDes":"U1","value":"MCU","partNumber":"PN2","footprint":"QFP","description":"","partType":"IC","sourceLibrary":"LIB.OLB","sourcePart":"U.Normal","page":"PAGE1","occurrencePath":"U1","pinCount":32,"isIc":true,"locationX":400,"locationY":300,"rotation":0,"mirrored":false,"bboxX1":350,"bboxY1":250,"bboxX2":450,"bboxY2":350,"properties":{}}
                """);
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"PAGE1|R1|R1|1|A|0","componentKey":"PAGE1|R1|R1","refDes":"R1","page":"PAGE1","pinIndex":0,"pinNumber":"1","pinName":"A","pinTypeCode":4,"pinType":"TYPE_4","netKey":"net_1","netName":"N1","isNoConnect":false}
                {"pinKey":"PAGE1|R1|R1|2|B|1","componentKey":"PAGE1|R1|R1","refDes":"R1","page":"PAGE1","pinIndex":1,"pinNumber":"2","pinName":"B","pinTypeCode":4,"pinType":"TYPE_4","netKey":"net_2","netName":"N2","isNoConnect":false}
                {"pinKey":"PAGE1|U1|U1|1|CLKI|0","componentKey":"PAGE1|U1|U1","refDes":"U1","page":"PAGE1","pinIndex":0,"pinNumber":"1","pinName":"CLKI","pinTypeCode":1,"pinType":"TYPE_1","netKey":"","netName":"","isNoConnect":false}
                {"pinKey":"PAGE1|U1|U1|2|VDD|1","componentKey":"PAGE1|U1|U1","refDes":"U1","page":"PAGE1","pinIndex":1,"pinNumber":"2","pinName":"VDD","pinTypeCode":7,"pinType":"TYPE_7","netKey":"net_3","netName":"N3","isNoConnect":false}
                """);
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"wire","page":"PAGE1","points":[[60,200],[100,200]],"netKey":"net_1","netName":"N1","lineWidth":3,"lineStyle":5,"isBus":false}
                {"kind":"wire","page":"PAGE1","points":[[160,250],[200,250]],"netKey":"net_2","netName":"N2","lineWidth":3,"lineStyle":5,"isBus":false}
                {"kind":"wire","page":"PAGE1","points":[[300,100],[500,100],[500,90]],"netKey":"net_2","netName":"CLK","lineWidth":3,"lineStyle":5,"isBus":true}
                {"kind":"junction","page":"PAGE1","x":80,"y":200}
                {"kind":"alias","page":"PAGE1","name":"N1","displayName":"N1","netKey":"net_1","x":70,"y":220,"rotation":0}
                {"kind":"global","page":"PAGE1","name":"GND","netName":"GND","x":160,"y":260,"rotation":0,"mirror":false}
                {"kind":"offpage","page":"PAGE1","name":"CLK_OUT","x":520,"y":100,"rotation":0,"mirror":true}
                {"kind":"busentry","page":"PAGE1","x1":300,"y1":100,"x2":310,"y2":90}
                {"kind":"cg-text","page":"PAGE1","text":"Note: verify 3V3 rail before power-on","x":600,"y":400,"rotation":0}
                {"kind":"cg-line","page":"PAGE1","x1":580,"y1":390,"x2":700,"y2":390}
                {"kind":"cg-box","page":"PAGE1","x1":570,"y1":370,"x2":760,"y2":420}
                {"kind":"cg-poly","page":"PAGE1","closed":false,"points":[[100,600],[140,600],[140,650]]}
                {"kind":"cg-arc","page":"PAGE1","x1":800,"y1":500,"x2":900,"y2":500,"bbox":[800,450,900,550]}
                """);
            WriteAllText(extract, "nets.jsonl",
                """
                {"netKey":"net_1","sourceNetId":1,"name":"","netName":"N1","displayName":"N1","page":"PAGE1","aliases":["N1"],"properties":{"Net Name":"N1","ID":"1"},"isPower":false,"isGround":false,"pinCount":2,"members":[{"componentKey":"PAGE1|R1|R1","refDes":"R1","pinNumber":"1","pinName":"1","pinTypeCode":4,"pinType":"TYPE_4","isNoConnect":false,"page":"PAGE1"},{"componentKey":"PAGE1|U1|U1","refDes":"U1","pinNumber":"2","pinName":"2","pinTypeCode":4,"pinType":"TYPE_4","isNoConnect":false,"page":"PAGE1"}]}
                """);

            var document = DsnExtractionReader.Read(extract);

            Assert.Equal("DEMO", document.DesignName);
            Assert.True(document.GeometryAvailable);
            Assert.Equal("SCHEMATIC1", document.SchematicName);
            var page = Assert.Single(document.Pages);
            // A3 metric: 420000 um -> 16.535 inch -> 1653.5 units at 100 units/inch.
            Assert.InRange(page.Width, 1653.0, 1654.1);
            Assert.InRange(page.Height, 1169.0, 1170.1);
            Assert.Equal("A3", page.TitlePageSize);
            Assert.Equal(3, page.TitlePageNumber);
            Assert.True(page.HasTitle);
            Assert.Equal(5, page.HorizontalLabelCount);
            Assert.Equal(4, page.VerticalLabelCount);
            Assert.False(page.HorizontalLabelsAreChars);
            Assert.True(page.VerticalLabelsAreChars);
            Assert.Equal(1792465640, page.PageModifyDate);

            Assert.Equal(2, document.Parts.Count);
            var r1 = document.Parts.Single(p => p.RefDes == "R1");
            Assert.True(r1.HasBounds);
            Assert.Equal(100, r1.Bounds.MinX);
            Assert.Equal(250, r1.Bounds.MaxY);
            Assert.Equal("10k", r1.Properties["Value"]);
            Assert.Equal("50V", r1.Properties["Voltage"]);
            Assert.Equal(2, r1.Pins.Count);
            var u1 = document.Parts.Single(p => p.RefDes == "U1");
            Assert.Equal(2, u1.Pins.Count);
            Assert.Equal("CLKI", u1.Pins[0].Name);
            Assert.Equal(1, u1.Pins[0].TypeCode);

            // Pin positions are derived by matching pin nets to wire endpoints on the symbol.
            var pinA = r1.Pins.Single(p => p.Number == "1");
            Assert.NotNull(pinA.Position);
            Assert.Equal(new DsnPoint(100, 200), pinA.Position!.Value);
            var pinB = r1.Pins.Single(p => p.Number == "2");
            Assert.NotNull(pinB.Position);
            Assert.Equal(new DsnPoint(160, 250), pinB.Position!.Value);
            Assert.All(u1.Pins, pin => Assert.Null(pin.Position));

            Assert.Equal(3, document.Wires.Count);
            var bus = document.Wires.Single(w => w.IsBus);
            Assert.Equal(3, bus.Points.Count);
            Assert.Equal("CLK", bus.NetName);
            var n1 = document.Wires.First(w => w.NetName == "N1");
            Assert.Equal(new DsnPoint(60, 200), n1.Points[0]);
            Assert.Equal(new DsnPoint(100, 200), n1.Points[1]);

            Assert.Single(document.Junctions);
            Assert.Single(document.Labels);
            var global = Assert.Single(document.Globals);
            Assert.Equal("GND", global.NetName);
            Assert.False(global.Mirrored);
            var offPage = Assert.Single(document.OffPages);
            Assert.True(offPage.Mirrored);
            var busEntry = Assert.Single(document.BusEntries);
            Assert.Equal(new DsnPoint(300, 100), busEntry.Start);
            Assert.Equal(new DsnPoint(310, 90), busEntry.End);

            // Comment graphics: freehand annotations with page coordinates.
            Assert.Equal(5, document.CommentGraphics.Count);
            var note = document.CommentGraphics.Single(cg => cg.Kind == "text");
            Assert.Equal("Note: verify 3V3 rail before power-on", note.Text);
            Assert.Equal(600, note.X1);
            Assert.Equal(400, note.Y1);
            var noteLine = document.CommentGraphics.Single(cg => cg.Kind == "line");
            Assert.Equal(580, noteLine.X1);
            Assert.Equal(700, noteLine.X2);
            var noteBox = document.CommentGraphics.Single(cg => cg.Kind == "box");
            Assert.Equal(570, noteBox.X1);
            Assert.Equal(420, noteBox.Y2);
            var notePoly = document.CommentGraphics.Single(cg => cg.Kind == "poly");
            Assert.False(notePoly.Closed);
            Assert.Equal(3, notePoly.Points.Count);
            Assert.Equal(new DsnPoint(140, 650), notePoly.Points[2]);
            var noteArc = document.CommentGraphics.Single(cg => cg.Kind == "arc");
            Assert.NotNull(noteArc.Bounds);
            Assert.Equal(800, noteArc.Bounds!.Value.MinX);
            Assert.Equal(550, noteArc.Bounds!.Value.MaxY);

            var net = Assert.Single(document.Nets);
            Assert.Equal(2, net.Members.Count);
            Assert.Equal("N1", net.Properties["Net Name"]);

            // Wire endpoints on the R1 bounding box produce pin stubs pointing inward.
            var r1Stubs = document.PinStubs.Where(s => s.PartKey == r1.Key).ToList();
            Assert.NotEmpty(r1Stubs);
            Assert.All(r1Stubs, stub =>
            {
                Assert.True(stub.End.X > 100 || stub.End.Y > 200, "stub must point toward the body");
            });

            // Highlighting a net resolves every wire sharing the net key.
            Assert.Single(document.NetWires("net_1"));
            Assert.Equal(2, document.NetWires("net_2").Count);

            // Content bounds cover wires, parts, labels and comment graphics.
            Assert.True(page.ContentBounds.IsValid);
            Assert.Equal(60, page.ContentBounds.MinX);
            Assert.Equal(900, page.ContentBounds.MaxX);
            Assert.Equal(650, page.ContentBounds.MaxY);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_PinsWithoutGeometryKeepNullPositions()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"PAGE1","name":"PAGE1","number":1,"partCount":1,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"PAGE1|U1|U1","refDes":"U1","value":"MCU","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"","page":"PAGE1","occurrencePath":"U1","pinCount":16,"isIc":true,"locationX":100,"locationY":100,"rotation":0,"mirrored":false}
                """);
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"PAGE1|U1|U1|1|VCC|0","componentKey":"PAGE1|U1|U1","refDes":"U1","page":"PAGE1","pinIndex":0,"pinNumber":"1","pinName":"VCC","pinTypeCode":7,"pinType":"TYPE_7","netKey":"net_9","netName":"VCC","isNoConnect":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            Assert.False(document.GeometryAvailable);
            var part = Assert.Single(document.Parts);
            var pin = Assert.Single(part.Pins);
            Assert.Null(pin.Position);
            Assert.Equal("VCC", pin.NetName);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_GlobalLocationProvidesPowerPinPosition()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"PAGE1","name":"PAGE1","number":1,"partCount":1,"wireCount":0,"netCount":0,"pageWidthRaw":20200,"pageHeightRaw":15200,"isMetric":false,"docUnitsPerInch":100.0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"PAGE1|U1|U1","refDes":"U1","value":"MCU","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"PAGE1","occurrencePath":"U1","pinCount":2,"isIc":true,"locationX":100,"locationY":100,"rotation":2,"mirrored":true,"bboxX1":70,"bboxY1":70,"bboxX2":130,"bboxY2":130,"properties":{}}
                """);
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"PAGE1|U1|U1|1|VCC|0","componentKey":"PAGE1|U1|U1","refDes":"U1","page":"PAGE1","pinIndex":0,"pinNumber":"1","pinName":"VCC","pinTypeCode":7,"pinType":"TYPE_7","netKey":"net_9","netName":"VCC","isNoConnect":false}
                {"pinKey":"PAGE1|U1|U1|2|GND|1","componentKey":"PAGE1|U1|U1","refDes":"U1","page":"PAGE1","pinIndex":1,"pinNumber":"2","pinName":"GND","pinTypeCode":7,"pinType":"TYPE_7","netKey":"net_10","netName":"GND","isNoConnect":false}
                """);
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"global","page":"PAGE1","name":"VCC","netName":"VCC","x":100,"y":60,"rotation":0,"mirror":false}
                {"kind":"global","page":"PAGE1","name":"GND","netName":"GND","x":100,"y":140,"rotation":0,"mirror":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            // Rotated and mirrored parts still get pin positions from net topology:
            // the VCC pin resolves to the power symbol above the symbol, GND below it.
            var part = Assert.Single(document.Parts);
            var vcc = part.Pins.Single(p => p.NetName == "VCC");
            var gnd = part.Pins.Single(p => p.NetName == "GND");
            Assert.NotNull(vcc.Position);
            Assert.NotNull(gnd.Position);
            Assert.Equal(new DsnPoint(100, 60), vcc.Position!.Value);
            Assert.Equal(new DsnPoint(100, 140), gnd.Position!.Value);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Search_FindsPartsByPropertyAcrossPages()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":1,"wireCount":0,"netCount":0}
                {"pageKey":"P2","name":"P2","number":2,"partCount":1,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"P1|C1|C1","refDes":"C1","value":"100nF","partNumber":"MPN-X","footprint":"C0402","description":"MLCC cap","partType":"CER_CAP","sourceLibrary":"LIB.OLB","sourcePart":"CAP.Normal","page":"P1","pinCount":2,"isIc":false,"locationX":0,"locationY":0,"rotation":0,"mirrored":false,"properties":{"Voltage":"50V"}}
                {"componentKey":"P2|C2|C2","refDes":"C2","value":"100nF","partNumber":"MPN-Y","footprint":"C0603","description":"MLCC cap","partType":"CER_CAP","sourceLibrary":"LIB.OLB","sourcePart":"CAP.Normal","page":"P2","pinCount":2,"isIc":false,"locationX":0,"locationY":0,"rotation":0,"mirrored":false,"properties":{}}
                """);
            WriteAllText(extract, "nets.jsonl",
                """
                {"netKey":"net_1","name":"","netName":"VDD","displayName":"VDD","page":"P1","aliases":[],"properties":{},"isPower":true,"isGround":false,"pinCount":1,"members":[{"refDes":"C1","pinNumber":"1","pinName":"1","pinType":"TYPE_4","page":"P1"}]}
                """);
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"offpage","page":"P1","name":"CLK","x":100,"y":100,"rotation":0,"mirror":false}
                {"kind":"offpage","page":"P2","name":"CLK","x":200,"y":100,"rotation":0,"mirror":true}
                """);

            var document = DsnExtractionReader.Read(extract);

            // Property search across pages: both 100nF caps are found.
            var byValue = DsnViewerSearch.Search(document, "100nF");
            Assert.Equal(2, byValue.Count(r => r.Kind == "part"));
            Assert.Contains(byValue, r => r.Page == "P1");
            Assert.Contains(byValue, r => r.Page == "P2");
            Assert.All(byValue.Where(r => r.Kind == "part"), r => Assert.Contains("100nF", r.Detail));

            // Property value search (part properties dictionary).
            var byProperty = DsnViewerSearch.Search(document, "50V");
            Assert.Single(byProperty, r => r.Kind == "part" && r.Name == "C1");

            // Part-number search with page numbers resolved.
            var byPartNumber = DsnViewerSearch.Search(document, "MPN-X");
            var row = Assert.Single(byPartNumber);
            Assert.Equal(1, row.PageNumber);

            // Net and off-page rows are included too.
            var all = DsnViewerSearch.Search(document, "CLK");
            Assert.Equal(2, all.Count(r => r.Kind == "offpage"));
            Assert.Equal("→ 2", all.First(r => r.Kind == "offpage" && r.Page == "P1").Detail);
            Assert.Equal("→ 1", all.First(r => r.Kind == "offpage" && r.Page == "P2").Detail);

            // Empty query returns nothing.
            Assert.Empty(DsnViewerSearch.Search(document, "  "));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void OffPage_CounterpartsAndIntersheetPages()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":0,"wireCount":0,"netCount":0}
                {"pageKey":"P2","name":"P2","number":2,"partCount":0,"wireCount":0,"netCount":0}
                {"pageKey":"P3","name":"P3","number":3,"partCount":0,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"offpage","page":"P1","name":"CLK","x":100,"y":100,"rotation":0,"mirror":false}
                {"kind":"offpage","page":"P2","name":"CLK","x":200,"y":100,"rotation":0,"mirror":true}
                {"kind":"offpage","page":"P3","name":"CLK","x":300,"y":100,"rotation":0,"mirror":false}
                {"kind":"offpage","page":"P1","name":"LONE","x":400,"y":100,"rotation":0,"mirror":false}
                """);
            WriteAllText(extract, "nets.jsonl",
                """
                {"netKey":"net_1","name":"","netName":"CLK","displayName":"CLK","page":"P1","aliases":[],"properties":{},"isPower":false,"isGround":false,"pinCount":2,"members":[{"refDes":"U1","pinNumber":"1","pinName":"CLK","pinType":"TYPE_1","page":"P1"},{"refDes":"U2","pinNumber":"5","pinName":"CLKI","pinType":"TYPE_1","page":"P2"}]}
                """);

            var document = DsnExtractionReader.Read(extract);

            // Counterparts exclude the current page and keep design order.
            var fromP1 = document.FindOffPageCounterparts("CLK", "P1");
            Assert.Equal(2, fromP1.Count);
            Assert.Equal("P2", fromP1[0].OffPage.Page);
            Assert.Equal(2, fromP1[0].Page.Number);
            Assert.Equal("P3", fromP1[1].OffPage.Page);

            // Intersheet reference numbers are sorted page numbers without the current page.
            Assert.Equal(new[] { 2, 3 }, document.IntersheetPageNumbers("CLK", "P1"));
            Assert.Equal(new[] { 1, 3 }, document.IntersheetPageNumbers("CLK", "P2"));
            Assert.Empty(document.IntersheetPageNumbers("LONE", "P1"));

            // FirstPageOfNet prefers a page that carries the net's wires.
            Assert.Equal("P1", document.FirstPageOfNet("net_1"));
            Assert.Null(document.FirstPageOfNet("net_missing"));

            // WiresNear matches endpoints within tolerance.
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"offpage","page":"P1","name":"CLK","x":100,"y":100,"rotation":0,"mirror":false}
                {"kind":"wire","page":"P1","points":[[100,100],[160,100]],"netKey":"net_1","netName":"CLK","lineWidth":3,"lineStyle":5,"isBus":false}
                """);
            var reloaded = DsnExtractionReader.Read(extract);
            var near = reloaded.WiresNear("P1", new DsnPoint(100, 100), 40);
            Assert.Single(near);
            Assert.Equal("CLK", near[0].NetName);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_MultiGatePinsDistributeToTheirGate()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":3,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":2,"isIc":true,"locationX":100,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":80,"bboxY1":80,"bboxX2":120,"bboxY2":120,"properties":{}}
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":2,"isIc":true,"locationX":300,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":280,"bboxY1":80,"bboxX2":320,"bboxY2":120,"properties":{}}
                {"componentKey":"P1|R1|R1","refDes":"R1","value":"1k","partNumber":"","footprint":"","description":"","partType":"RES","sourceLibrary":"","sourcePart":"R.Normal","page":"P1","pinCount":2,"isIc":false,"locationX":500,"locationY":500,"rotation":0,"mirrored":false,"bboxX1":480,"bboxY1":480,"bboxX2":520,"bboxY2":520,"properties":{}}
                """);
            // Two contiguous pin blocks (each restarts at pinIndex 0) for the two gates.
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"P1|U6|U6|1|A|0","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":0,"pinNumber":"1","pinName":"A","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_1","netName":"N1","isNoConnect":false}
                {"pinKey":"P1|U6|U6|2|B|1","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":1,"pinNumber":"2","pinName":"B","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_2","netName":"N2","isNoConnect":false}
                {"pinKey":"P1|U6|U6|5|C|0","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":0,"pinNumber":"5","pinName":"C","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_3","netName":"N3","isNoConnect":false}
                {"pinKey":"P1|U6|U6|6|D|1","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":1,"pinNumber":"6","pinName":"D","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_4","netName":"N4","isNoConnect":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            // Both gates render as separate symbols; each gate owns its own pin block.
            // The part list is sorted by page/refdes (ties are unordered), so match gates
            // by their placement position instead of list order.
            Assert.Equal(3, document.Parts.Count);
            var gates = document.Parts.Where(p => p.RefDes == "U6").ToList();
            Assert.Equal(2, gates.Count);
            var firstGate = gates.Single(p => p.LocationX < 200);
            var secondGate = gates.Single(p => p.LocationX > 200);
            Assert.Equal(new[] { "1", "2" }, firstGate.Pins.Select(p => p.Number).ToArray());
            Assert.Equal(new[] { "5", "6" }, secondGate.Pins.Select(p => p.Number).ToArray());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_MultiGateAmbiguousPinsMergeOntoFirstRecord()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":2,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":1,"isIc":true,"locationX":100,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":80,"bboxY1":80,"bboxX2":120,"bboxY2":120,"properties":{}}
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":1,"isIc":true,"locationX":300,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":280,"bboxY1":80,"bboxX2":320,"bboxY2":120,"properties":{}}
                """);
            // One block only (e.g., one gate has no pins): pins fall back to the first record.
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"P1|U6|U6|1|A|0","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":0,"pinNumber":"1","pinName":"A","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_1","netName":"N1","isNoConnect":false}
                {"pinKey":"P1|U6|U6|2|B|1","componentKey":"P1|U6|U6","refDes":"U6","page":"P1","pinIndex":1,"pinNumber":"2","pinName":"B","pinTypeCode":1,"pinType":"TYPE_1","netKey":"net_2","netName":"N2","isNoConnect":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            var gates = document.Parts.Where(p => p.RefDes == "U6").ToList();
            Assert.Equal(2, gates.Count);
            var withPins = gates.Single(p => p.Pins.Count > 0);
            var withoutPins = gates.Single(p => p.Pins.Count == 0);
            Assert.Equal(2, withPins.Pins.Count);
            Assert.Equal(100, withPins.LocationX);   // parse order: first record owns the block
            Assert.Equal(300, withoutPins.LocationX);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Launch_FindsDesignArgumentAmongFiles()
    {
        var root = CreateTempDirectory();
        try
        {
            var dsn = Path.Combine(root, "board.dsn");
            File.WriteAllText(dsn, "x");
            var opj = Path.Combine(root, "board.opj");
            File.WriteAllText(opj, "x");
            var text = Path.Combine(root, "notes.txt");
            File.WriteAllText(text, "x");
            var missing = Path.Combine(root, "absent.dsn");

            Assert.Null(DsnViewerLaunch.FindDesignArgument(null));
            Assert.Null(DsnViewerLaunch.FindDesignArgument(new[] { "--flag", missing, text }));
            // Quotes and mixed flags are tolerated; the first existing design wins.
            Assert.Equal(dsn, DsnViewerLaunch.FindDesignArgument(new[] { "--flag", '"' + dsn + '"', opj }));
            Assert.Equal(opj, DsnViewerLaunch.FindDesignArgument(new[] { opj, dsn }));
            Assert.True(DsnViewerLaunch.IsViewerOpenable(DesignFileDetector.DetectKind(dsn)));
            Assert.False(DsnViewerLaunch.IsViewerOpenable(DesignFileDetector.DetectKind(text)));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_IgnoresWireBendsWhenAnchoringPins()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":1,"wireCount":1,"netCount":1}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"P1|R1|R1","refDes":"R1","value":"10k","partNumber":"","footprint":"","description":"","partType":"RES","sourceLibrary":"","sourcePart":"R.Normal","page":"P1","occurrencePath":"R1","pinCount":2,"isIc":false,"locationX":100,"locationY":200,"rotation":0,"mirrored":false,"bboxX1":100,"bboxY1":200,"bboxX2":160,"bboxY2":250,"properties":{}}
                """);
            WriteAllText(extract, "pins.jsonl",
                """
                {"pinKey":"P1|R1|R1|1|A|0","componentKey":"P1|R1|R1","refDes":"R1","page":"P1","pinIndex":0,"pinNumber":"1","pinName":"A","pinTypeCode":4,"pinType":"TYPE_4","netKey":"net_1","netName":"N1","isNoConnect":false}
                """);
            // The bend at (105,225) sits inside the part bbox but is not a connection point;
            // only the last vertex (160,250) is a real pin connection.
            WriteAllText(extract, "graphics.jsonl",
                """
                {"kind":"wire","page":"P1","points":[[50,225],[105,225],[160,250]],"netKey":"net_1","netName":"N1","lineWidth":3,"lineStyle":5,"isBus":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            var part = Assert.Single(document.Parts);
            var pin = Assert.Single(part.Pins);
            Assert.NotNull(pin.Position);
            Assert.Equal(new DsnPoint(160, 250), pin.Position!.Value);
            // Exactly one stub: from the true endpoint into the body. The bend must not
            // produce a stub of its own.
            var stub = Assert.Single(document.PinStubs.Where(s => s.PartKey == part.Key));
            Assert.Equal(new DsnPoint(160, 250), stub.Start);
            // WiresNear also only matches real endpoints.
            Assert.Single(document.WiresNear("P1", new DsnPoint(160, 250), 10));
            Assert.Empty(document.WiresNear("P1", new DsnPoint(105, 225), 5));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Search_MergesMultiGateInstances()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":2,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"74LVC08","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":4,"isIc":true,"locationX":100,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":80,"bboxY1":80,"bboxX2":120,"bboxY2":120,"properties":{}}
                {"componentKey":"P1|U6|U6","refDes":"U6","value":"SN74LVC08","partNumber":"74LVC08","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"U.Normal","page":"P1","occurrencePath":"U6","pinCount":4,"isIc":true,"locationX":300,"locationY":100,"rotation":0,"mirrored":false,"bboxX1":280,"bboxY1":80,"bboxX2":320,"bboxY2":120,"properties":{}}
                """);

            var document = DsnExtractionReader.Read(extract);
            var results = DsnViewerSearch.Search(document, "U6");

            // Look-alike duplicates collapse into one row with an instance count.
            var row = Assert.Single(results, r => r.Kind == "part");
            Assert.Equal("U6", row.Name);
            Assert.Equal(2, row.InstanceCount);
            Assert.Contains("×2", row.Detail);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Search_TruncatesAtMaxResults()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":305,"wireCount":0,"netCount":0}
                """);
            var components = new System.Text.StringBuilder();
            for (var i = 1; i <= 305; i++)
            {
                components.AppendLine(
                    $"{{\"componentKey\":\"P1|R{i}|R{i}\",\"refDes\":\"R{i}\",\"value\":\"10k\",\"partNumber\":\"\",\"footprint\":\"\",\"description\":\"\",\"partType\":\"RES\",\"sourceLibrary\":\"\",\"sourcePart\":\"R.Normal\",\"page\":\"P1\",\"occurrencePath\":\"R{i}\",\"pinCount\":2,\"isIc\":false,\"locationX\":{i},\"locationY\":100,\"rotation\":0,\"mirrored\":false,\"bboxX1\":{i},\"bboxY1\":100,\"bboxX2\":{i + 10},\"bboxY2\":120,\"properties\":{{}}}}");
            }
            WriteAllText(extract, "components.jsonl", components.ToString());

            var document = DsnExtractionReader.Read(extract);
            var results = DsnViewerSearch.Search(document, "10k");

            // The result list is capped; the viewer shows the "300+" truncation hint.
            Assert.Equal(DsnViewerSearch.MaxResults, results.Count);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_KeepsPerPageDocUnits()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"P1","name":"P1","number":1,"partCount":0,"wireCount":0,"netCount":0,"pageWidthRaw":20200,"pageHeightRaw":15200,"isMetric":false,"docUnitsPerInch":100.0}
                {"pageKey":"P2","name":"P2","number":2,"partCount":0,"wireCount":0,"netCount":0,"pageWidthRaw":420000,"pageHeightRaw":297000,"isMetric":true,"docUnitsPerInch":100.0}
                """);

            var document = DsnExtractionReader.Read(extract);

            Assert.Equal(2, document.Pages.Count);
            Assert.All(document.Pages, p => Assert.Equal(100, p.DocUnitsPerInch));
            Assert.InRange(document.Pages[0].Width, 2019.0, 2020.1);   // imperial: 20200 mil -> 2020 units
            Assert.InRange(document.Pages[1].Width, 1653.0, 1654.1);   // metric A3: 420000 um -> 1653.5 units
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void Reader_FallsBackForLegacyExtractionWithoutGeometry()
    {
        var root = CreateTempDirectory();
        try
        {
            var extract = Path.Combine(root, "extract");
            Directory.CreateDirectory(extract);
            WriteAllText(extract, "pages.jsonl",
                """
                {"pageKey":"PAGE1","name":"PAGE1","number":1,"partCount":1,"wireCount":0,"netCount":0}
                """);
            WriteAllText(extract, "components.jsonl",
                """
                {"componentKey":"PAGE1|U1|U1","refDes":"U1","value":"MCU","partNumber":"","footprint":"","description":"","partType":"IC","sourceLibrary":"","sourcePart":"","page":"PAGE1","occurrencePath":"U1","pinCount":16,"isIc":true,"locationX":100,"locationY":100,"rotation":0,"mirrored":false}
                """);

            var document = DsnExtractionReader.Read(extract);

            Assert.False(document.GeometryAvailable);
            Assert.Empty(document.Wires);
            Assert.Empty(document.PinStubs);
            Assert.Empty(document.BusEntries);
            var part = Assert.Single(document.Parts);
            Assert.True(part.HasBounds);
            // Synthesized bounds are centred on the part location.
            Assert.InRange(part.Bounds.MinX, -100, 100);
            Assert.InRange(part.Bounds.MaxX, 100, 300);
            var page = Assert.Single(document.Pages);
            Assert.True(page.Width > 0);
            Assert.True(page.Height > 0);
            Assert.True(page.ContentBounds.IsValid);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task Service_ReusesMatchingWorkspaceExtractionWithoutCadence()
    {
        var root = CreateTempDirectory();
        try
        {
            var workspaceRoot = Path.Combine(root, "workspace");
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = workspaceRoot });
            var project = workspace.CreateProject("viewer-demo");
            var dsnPath = Path.Combine(root, "demo.dsn");
            await File.WriteAllTextAsync(dsnPath, "dummy-design");

            var design = await workspace.ImportDesignAsync(project.ProjectId, dsnPath);
            var run = workspace.CreateRun(project.ProjectId, design.DesignId);
            WriteAllText(run.ExtractDirectory, "components.jsonl",
                """
                {"componentKey":"PAGE1|U1|U1","refDes":"U1","value":"MCU","page":"PAGE1","pinCount":8,"isIc":true,"locationX":10,"locationY":10,"rotation":0,"mirrored":false,"bboxX1":0,"bboxY1":0,"bboxX2":20,"bboxY2":20,"properties":{}}
                """);
            WriteAllText(run.ExtractDirectory, "pages.jsonl",
                """
                {"pageKey":"PAGE1","name":"PAGE1","number":1,"partCount":1,"wireCount":0,"netCount":0,"pageWidthRaw":20200,"pageHeightRaw":15200,"isMetric":false,"docUnitsPerInch":100.0}
                """);

            // Even with an unusable Cadence root the open must succeed via reuse.
            var service = new DsnViewerService(workspace, new CadenceOptions { InstallRoot = Path.Combine(root, "no-cadence") });
            var result = await service.OpenAsync(dsnPath);

            Assert.True(result.Success, result.Error);
            Assert.Equal("reuse", result.Source);
            Assert.NotNull(result.Document);
            Assert.Single(result.Document!.Parts);
            Assert.Equal(dsnPath, result.Document.SourceFile);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task Service_RequiresCadenceWhenNothingToReuse()
    {
        var root = CreateTempDirectory();
        try
        {
            var workspaceRoot = Path.Combine(root, "workspace");
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = workspaceRoot });
            var dsnPath = Path.Combine(root, "fresh.dsn");
            await File.WriteAllTextAsync(dsnPath, "dummy-design");

            var service = new DsnViewerService(workspace, new CadenceOptions { InstallRoot = Path.Combine(root, "no-cadence") });
            var result = await service.OpenAsync(dsnPath);

            Assert.False(result.Success);
            Assert.Null(result.Document);
            Assert.Contains("Cadence", result.Error);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task Service_RejectsUnsupportedKinds()
    {
        var root = CreateTempDirectory();
        try
        {
            var workspaceRoot = Path.Combine(root, "workspace");
            var workspace = new WorkspaceManager(new WorkspaceOptions { RootPath = workspaceRoot });
            var schPath = Path.Combine(root, "design.sch");
            await File.WriteAllTextAsync(schPath, "*PSpice");
            var service = new DsnViewerService(workspace, new CadenceOptions { InstallRoot = Path.Combine(root, "no-cadence") });

            var result = await service.OpenAsync(schPath);

            Assert.False(result.Success);
            Assert.Contains(".sch", result.Error);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static void WriteAllText(string directory, string fileName, string content) =>
        File.WriteAllText(Path.Combine(directory, fileName), content.ReplaceLineEndings("\n"));

    private static string CreateTempDirectory() =>
        Directory.CreateTempSubdirectory("schai-dsnviewer-").FullName;

    private static void Cleanup(string root)
    {
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(root, true);
    }
}
