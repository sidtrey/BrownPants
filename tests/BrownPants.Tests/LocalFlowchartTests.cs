using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using BrownPants.Cli;
using BrownPants.Cli.Analysis;

namespace BrownPants.Tests;

public sealed class LocalFlowchartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "brownpants-flowchart-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void DrawioParser_AcceptsSupportedCorpusAndRejectsUnsafeOrUnmodeledDocuments()
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DrawioCompatibility");
        foreach (var name in new[] { "plain-basic.drawio", "legacy-model.drawio", "compressed-page.drawio", "waypoints-page.drawio" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(fixtures, name));
            var document = LocalFlowchartDrawioParser.Parse(bytes, name);
            Assert.NotEmpty(document.Nodes);
        }

        foreach (var name in new[] { "multiple-pages.drawio", "unsupported-custom-shape.drawio", "unsafe-doctype.drawio" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(fixtures, name));
            var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartDrawioParser.Parse(bytes, name));
            Assert.Contains(name, exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DrawioNodeStrokeWidth_ChangesPngOutlineAndIsRangeValidated()
    {
        static LocalFlowchartDocument Parse(string width, string shape = "rectangle", string fill = "#FFFFFF") =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes($"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="shape={shape};rounded=0;fillColor={fill};strokeColor=#FF0000;strokeWidth={width};" vertex="1" parent="1"><mxGeometry x="40" y="40" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """), "stroke-width.drawio");

        var thinLayout = LocalFlowchartLayoutEngine.Create(Parse("1"));
        var thickLayout = LocalFlowchartLayoutEngine.Create(Parse("9"));
        var thinPng = LocalFlowchartPngRenderer.RenderLayout(thinLayout);
        var thickPng = LocalFlowchartPngRenderer.RenderLayout(thickLayout);
        var thinNode = Assert.Single(thinLayout.Nodes);
        var thickNode = Assert.Single(thickLayout.Nodes);
        var centerX = thinNode.X + thinNode.Width / 2;

        Assert.True(ReadPngPixel(thinPng, centerX, thinNode.Y) == (255, 0, 0),
            $"node=({thinNode.X},{thinNode.Y},{thinNode.Width},{thinNode.Height}), style={thinNode.Node.ImportedStyle}");
        Assert.Equal((255, 255, 255), ReadPngPixel(thinPng, centerX, thinNode.Y + 5));
        Assert.Equal((255, 0, 0), ReadPngPixel(thickPng, thickNode.X + thickNode.Width / 2, thickNode.Y + 5));

        var ellipseLayout = LocalFlowchartLayoutEngine.Create(Parse("9", "ellipse", "none"));
        var ellipseNode = Assert.Single(ellipseLayout.Nodes);
        var ellipsePng = LocalFlowchartPngRenderer.RenderLayout(ellipseLayout);
        Assert.Equal((255, 0, 0), ReadPngPixel(ellipsePng,
            ellipseNode.X + ellipseNode.Width / 2, ellipseNode.Y + 3));
        var ellipsePixels = DecodePngPixels(ellipsePng);
        var ellipseCenterX = ellipseNode.X + ellipseNode.Width / 2;
        var ellipseCenterY = ellipseNode.Y + ellipseNode.Height / 2;
        var verticalStroke = Enumerable.Range(ellipseCenterY - 12, 25).Count(y => IsRed(ellipseCenterX, y));
        var horizontalStroke = Enumerable.Range(ellipseCenterX - 12, 25).Count(x => IsRed(x, ellipseCenterY));
        Assert.Equal(verticalStroke, horizontalStroke);
        Assert.Throws<LocalFlowchartFormatException>(() => Parse("64.1"));

        bool IsRed(int x, int y)
        {
            var index = (y * ellipsePixels.Width + x) * 3;
            return ellipsePixels.Pixels[index] == 255 && ellipsePixels.Pixels[index + 1] == 0
                && ellipsePixels.Pixels[index + 2] == 0;
        }
    }

    [Fact]
    public void DrawioStrokeOpacity_FadesConnectorAndMarkersButKeepsLabelVisible()
    {
        static byte[] Render(string strokeOpacity, string arrow) =>
            LocalFlowchartPngRenderer.RenderLayout(LocalFlowchartLayoutEngine.Create(
                LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes($"""
                <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
                <mxCell id="a" value="A" style="shape=rectangle;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="80" height="50" as="geometry"/></mxCell>
                <mxCell id="b" value="B" style="shape=rectangle;" vertex="1" parent="1"><mxGeometry x="240" y="0" width="80" height="50" as="geometry"/></mxCell>
                <mxCell id="e" value="VISIBLE" style="strokeColor=#FF0000;fontColor=#0000FF;strokeOpacity={strokeOpacity};endArrow={arrow};" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
                </root></mxGraphModel>
                """), "stroke-opacity.drawio")));

        var hiddenWithArrow = Render("0", "block");
        var hiddenWithoutArrow = Render("0", "none");
        var visibleStroke = Render("100", "block");

        Assert.Equal(hiddenWithoutArrow, hiddenWithArrow);
        Assert.NotEqual(visibleStroke, hiddenWithArrow);
    }

    [Fact]
    public void Diagram_TileIncludesWideNodeOutlineFromAdjacentTile()
    {
        var node = new LocalFlowchartNode("decision", LocalFlowchartNodeShape.Decision, "", 1, 0,
            ImportedStyle: "fillColor=none;strokeColor=#FF0000;strokeWidth=64;");
        var layout = new LocalFlowchartLayout(512, 256, 0,
            [new(node, 256, 64, 100, 100, [], 0)], [], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal((255, 0, 0), ReadPngPixel(tile.Png, 240, 114));
    }

    [Fact]
    public void Diagram_TileIncludesWideConnectorStrokeFromOutsideTile()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;strokeWidth=1000;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(256, 800, 0, [],
            [new(edge, [new(40, 600), new(216, 600)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal((255, 0, 0), ReadPngPixel(tile.Png, 128, 200));
    }

    [Fact]
    public void Diagram_FilledCloudDoesNotDrawASecondInnerOutline()
    {
        var node = new LocalFlowchartLayoutNode(
            new("cloud", LocalFlowchartNodeShape.Cloud, "", 1, 0,
                ImportedStyle: "shape=cloud;fillColor=#FFFFFF;strokeColor=#FF0000;shadow=0;strokeWidth=3;"),
            40, 40, 120, 80, [""], 0);
        var layout = new LocalFlowchartLayout(200, 160, 0, [node], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((255, 255, 255), ReadPngPixel(png, 53, 86));
    }

    [Fact]
    public void Diagram_UnfilledCloudStrokeWidthRendersWithoutRepeatedContours()
    {
        static int CountOutlinePixels(int thickness)
        {
            var node = new LocalFlowchartLayoutNode(
                new("cloud", LocalFlowchartNodeShape.Cloud, "", 1, 0,
                    ImportedStyle: $"shape=cloud;fillColor=none;strokeColor=#FF0000;shadow=0;strokeWidth={thickness};"),
                40, 40, 120, 80, [""], 0);
            var layout = new LocalFlowchartLayout(200, 160, 0, [node], [], LocalFlowchartDirection.TopDown);
            var decoded = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
            var count = 0;
            for (var index = 0; index < decoded.Pixels.Length; index += 3)
                if (decoded.Pixels[index] == 255 && decoded.Pixels[index + 1] == 0
                    && decoded.Pixels[index + 2] == 0) count++;
            return count;
        }

        Assert.True(CountOutlinePixels(9) > CountOutlinePixels(1));
    }

    [Fact]
    public void Layout_RejectsProcessLabelThatCannotFitInsideWideImportedBorder()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "ABC", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 80, 120),
            ImportedStyle: "rounded=0;strokeWidth=20;align=left;verticalAlign=top;spacing=0;");
        var document = new LocalFlowchartDocument("wide-border", "wide-border.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its shape", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_ProcessTextUsesImportedBorderInsetForAlignment()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "A", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 160, 100),
            ImportedStyle: "rounded=0;strokeWidth=20;align=left;verticalAlign=top;spacing=0;fillColor=#FFFFFF;strokeColor=#FF0000;fontColor=#000000;");
        var layout = LocalFlowchartLayoutEngine.Create(
            new LocalFlowchartDocument("wide-border-label", "wide-border-label.drawio", [node], []));
        var layoutNode = Assert.Single(layout.Nodes);
        var pixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var textPixels = new List<int>();
        for (var y = layoutNode.Y + 20; y < layoutNode.Y + 40; y++)
        for (var x = layoutNode.X; x < layoutNode.X + 80; x++)
        {
            var index = (y * pixels.Width + x) * 3;
            if (pixels.Pixels[index] == 0 && pixels.Pixels[index + 1] == 0 && pixels.Pixels[index + 2] == 0)
                textPixels.Add(x);
        }

        Assert.NotEmpty(textPixels);
        Assert.All(textPixels, x => Assert.True(x >= layoutNode.X + 20));
    }

    [Fact]
    public void Diagram_DecisionTextUsesImportedBorderInsetForAlignment()
    {
        var node = new LocalFlowchartNode("decision", LocalFlowchartNodeShape.Decision, "A", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 160, 100),
            ImportedStyle: "strokeWidth=20;align=left;verticalAlign=middle;spacing=51;fillColor=#FFFFFF;strokeColor=#FF0000;fontColor=#000000;");
        var layout = LocalFlowchartLayoutEngine.Create(
            new LocalFlowchartDocument("wide-border-decision", "wide-border-decision.drawio", [node], []));
        var layoutNode = Assert.Single(layout.Nodes);
        var pixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var textPixels = new List<int>();
        for (var y = layoutNode.Y + 40; y < layoutNode.Y + 60; y++)
        for (var x = layoutNode.X; x < layoutNode.X + 80; x++)
        {
            var index = (y * pixels.Width + x) * 3;
            if (pixels.Pixels[index] == 0 && pixels.Pixels[index + 1] == 0 && pixels.Pixels[index + 2] == 0)
                textPixels.Add(x);
        }

        Assert.NotEmpty(textPixels);
        Assert.All(textPixels, x => Assert.True(x >= layoutNode.X + 71));
    }

    [Fact]
    public void Layout_DoesNotReserveInvisibleImportedStrokeWidthForText()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "ABC", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 220, 180),
            ImportedStyle: "rounded=0;strokeColor=none;strokeWidth=64;align=left;verticalAlign=top;spacing=0;fillColor=#FFFFFF;fontColor=#000000;");
        var layout = LocalFlowchartLayoutEngine.Create(
            new LocalFlowchartDocument("no-stroke", "no-stroke.drawio", [node], []));
        var layoutNode = Assert.Single(layout.Nodes);
        var pixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var hasTextNearLeftEdge = false;
        for (var y = layoutNode.Y + 3; y < layoutNode.Y + 18; y++)
        for (var x = layoutNode.X; x < layoutNode.X + 20; x++)
        {
            var index = (y * pixels.Width + x) * 3;
            if (pixels.Pixels[index] == 0 && pixels.Pixels[index + 1] == 0 && pixels.Pixels[index + 2] == 0)
                hasTextNearLeftEdge = true;
        }

        Assert.True(hasTextNearLeftEdge);
    }

    [Theory]
    [InlineData("Triangle", 75)]
    [InlineData("Trapezoid", 35)]
    [InlineData("InputOutput", 15)]
    [InlineData("Start", 5)]
    [InlineData("Hexagon", 0)]
    [InlineData("Cloud", 50)]
    public void Diagram_NonRectangularTextReservesImportedStrokeInset(string shapeName, int spacing)
    {
        var node = new LocalFlowchartNode("shape", Enum.Parse<LocalFlowchartNodeShape>(shapeName), "A", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 220, 180),
            ImportedStyle: $"strokeWidth=20;align=left;verticalAlign=middle;spacing={spacing};fillColor=#FFFFFF;strokeColor=#FF0000;fontColor=#000000;shadow=0;");
        var layout = LocalFlowchartLayoutEngine.Create(
            new LocalFlowchartDocument("border-inset", "border-inset.drawio", [node], []));
        var layoutNode = Assert.Single(layout.Nodes);
        var pixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var textPixels = new List<int>();
        for (var y = layoutNode.Y + 80; y < layoutNode.Y + 100; y++)
        for (var x = layoutNode.X; x < layoutNode.X + 120; x++)
        {
            var index = (y * pixels.Width + x) * 3;
            if (pixels.Pixels[index] == 0 && pixels.Pixels[index + 1] == 0 && pixels.Pixels[index + 2] == 0)
                textPixels.Add(x);
        }

        Assert.NotEmpty(textPixels);
        Assert.All(textPixels, x => Assert.True(x >= layoutNode.X + spacing + 20));
    }

    [Fact]
    public void Diagram_ImportsDrawioToPngAndRoundTripsSupportedIdentityStyleAndGeometry()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DrawioCompatibility", "plain-basic.drawio");
        Write("input.drawio", File.ReadAllText(fixture));

        var result = Run("input.drawio", "out/import.png", "--input-format", "drawio");

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(_root, "out", "import.png")));
        var pngSidecar = XDocument.Load(Path.Combine(_root, "out", "import.drawio"));
        var root = pngSidecar.Descendants("root").Single();
        var start = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "start");
        Assert.Equal("Start", (string?)start.Attribute("value"));
        Assert.Equal("ellipse;whiteSpace=wrap;html=0;", (string?)start.Attribute("style"));
        Assert.Equal("40", (string?)start.Element("mxGeometry")?.Attribute("x"));
        Assert.Equal("60", (string?)start.Element("mxGeometry")?.Attribute("y"));
        Assert.Equal("120", (string?)start.Element("mxGeometry")?.Attribute("width"));
        Assert.Equal("60", (string?)start.Element("mxGeometry")?.Attribute("height"));
        var importedEdge = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "edge1");
        Assert.Equal("start", (string?)importedEdge.Attribute("source"));
        Assert.Equal("process", (string?)importedEdge.Attribute("target"));
        Assert.Equal("edgeStyle=orthogonalEdgeStyle;endArrow=block;html=0;", (string?)importedEdge.Attribute("style"));

        var selfOverwrite = Run("input.drawio", "input.drawio", "--input-format", "drawio", "--format", "drawio", "--overwrite");
        Assert.NotEqual(0, selfOverwrite.ExitCode);
        Assert.Contains("cannot overwrite", selfOverwrite.Error, StringComparison.OrdinalIgnoreCase);

        var sourceBytes = File.ReadAllBytes(Path.Combine(_root, "input.drawio"));
        var sidecarOverwrite = Run("input.drawio", "input.png", "--input-format", "drawio", "--overwrite");
        Assert.NotEqual(0, sidecarOverwrite.ExitCode);
        Assert.Contains("sidecar cannot overwrite", sidecarOverwrite.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sourceBytes, File.ReadAllBytes(Path.Combine(_root, "input.drawio")));
        Assert.False(File.Exists(Path.Combine(_root, "input.png")));
    }

    [Fact]
    public void Diagram_DrawioImportReportsLowContrastStylesUnlessThemeOverridesThem()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;fillColor=#ff0000;strokeColor=#ff0000;fontColor=#ff0000;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="80" height="40" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;fillColor=#ff0000;strokeColor=#ff0000;fontColor=#ff0000;" vertex="1" parent="1"><mxGeometry x="240" y="240" width="80" height="40" as="geometry"/></mxCell>
            <mxCell id="e" value="Review" style="strokeColor=#ff0000;endArrow=block;fontColor=#ff0000;labelBackgroundColor=#ff0000;" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        Write("input.drawio", xml);

        var importedColors = Run("input.drawio", "out/imported.drawio", "--input-format", "drawio", "--format", "drawio");
        var themeOverride = Run("input.drawio", "out/themed.drawio", "--input-format", "drawio", "--format", "drawio",
            "--theme", "high-contrast");

        Assert.Equal(0, importedColors.ExitCode);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", importedColors.Output, StringComparison.Ordinal);
        Assert.Contains("Layout diagnostic [low-contrast-node-style]", importedColors.Output, StringComparison.Ordinal);
        Assert.Contains("Layout diagnostic [low-contrast-edge-label]", importedColors.Output, StringComparison.Ordinal);
        Assert.Equal(0, themeOverride.ExitCode);
        Assert.DoesNotContain("low-contrast-connector", themeOverride.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("low-contrast-node-style", themeOverride.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("low-contrast-edge-label", themeOverride.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_ImportedNoneEdgeStyleUsesOneStraightFlowSegment()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="80" height="40" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="240" width="80" height="40" as="geometry"/></mxCell>
            <mxCell id="e" value="Continue" style="edgeStyle=noneEdgeStyle;endArrow=block;labelBackgroundColor=none;" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "straight-edge.drawio");

        var edge = Assert.Single(LocalFlowchartLayoutEngine.Create(document).Edges);

        Assert.Equal(2, edge.Route.Count);
        Assert.NotEqual(edge.Route[0].X, edge.Route[1].X);
        Assert.NotEqual(edge.Route[0].Y, edge.Route[1].Y);
        var start = edge.Route[0];
        var end = edge.Route[1];
        var dx = (double)end.X - start.X;
        var dy = (double)end.Y - start.Y;
        var labelDistance = Math.Abs(dy * edge.LabelX - dx * edge.LabelY + end.X * (double)start.Y - end.Y * (double)start.X)
            / Math.Sqrt(dx * dx + dy * dy);
        var routeLength = Math.Sqrt(dx * dx + dy * dy);
        var normalLabelRadius = Math.Abs(dy / routeLength) * edge.LabelWidth / 2d
            + Math.Abs(dx / routeLength) * edge.LabelHeight / 2d;
        Assert.True(labelDistance >= normalLabelRadius + 6,
            $"Expected edge label to follow the diagonal connector; it is {labelDistance:F1}px away at ({edge.LabelX},{edge.LabelY}) with bounds {edge.LabelWidth}x{edge.LabelHeight}.");
    }

    [Fact]
    public void Diagram_ImportedPerimeterSpacingOffsetsOnlyConfiguredConnectorEndpoints()
    {
        const string header = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="80" height="40" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="240" width="80" height="40" as="geometry"/></mxCell>
            """;
        const string footer = """
            </root></mxGraphModel>
            """;

        LocalFlowchartDocument Parse(string style)
        {
            var xml = $"{header}<mxCell id=\"e\" value=\"\" style=\"{style}\" edge=\"1\" parent=\"1\" source=\"a\" target=\"b\"><mxGeometry relative=\"1\" as=\"geometry\"/></mxCell>{footer}";
            return LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "perimeter-spacing.drawio");
        }

        var baselineDocument = Parse("edgeStyle=noneEdgeStyle;");
        var baselineLayout = LocalFlowchartLayoutEngine.Create(baselineDocument);
        var spacedDocument = Parse("edgeStyle=noneEdgeStyle;sourcePerimeterSpacing=10;targetPerimeterSpacing=20;");
        var spacedLayout = LocalFlowchartLayoutEngine.Create(spacedDocument);
        var baseline = Assert.Single(baselineLayout.Edges).Route;
        var spaced = Assert.Single(spacedLayout.Edges).Route;

        Assert.Equal(2, spaced.Count);
        Assert.InRange(Distance(baseline[0], spaced[0]), 9, 11);
        Assert.InRange(Distance(baseline[^1], spaced[^1]), 19, 21);

        using var sidecarStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(spacedDocument, spacedLayout, sidecarStream);
        var sidecar = XDocument.Load(new MemoryStream(sidecarStream.ToArray()));
        var preservedStyle = (string)sidecar.Descendants("mxCell").Single(cell => (string?)cell.Attribute("edge") == "1")
            .Attribute("style")!;
        Assert.Equal("edgeStyle=noneEdgeStyle;sourcePerimeterSpacing=10;targetPerimeterSpacing=20;", preservedStyle);

        var inherited = Assert.Single(LocalFlowchartLayoutEngine.Create(
            Parse("edgeStyle=noneEdgeStyle;perimeterSpacing=12;sourcePerimeterSpacing=0;")).Edges).Route;
        Assert.InRange(Distance(baseline[0], inherited[0]), 0, 1);
        Assert.InRange(Distance(baseline[^1], inherited[^1]), 11, 13);

        static double Distance(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second)
        {
            var dx = second.X - first.X;
            var dy = second.Y - first.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    [Fact]
    public void Diagram_TiledDrawioImportCannotOverwriteBundleSources()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DrawioCompatibility", "plain-basic.drawio");
        var xml = File.ReadAllText(fixture);
        Write("bundles/master/master.drawio", xml);
        Write("bundles/tiles/tiles-x0000000-y0000000.drawio", xml);
        var masterBytes = File.ReadAllBytes(Path.Combine(_root, "bundles", "master", "master.drawio"));
        var tileBytes = File.ReadAllBytes(Path.Combine(_root, "bundles", "tiles", "tiles-x0000000-y0000000.drawio"));

        var masterCollision = Run("bundles/master/master.drawio", "bundles/master.png", "--input-format", "drawio",
            "--tile-size", "256", "--overlap", "0", "--overwrite");
        var tileCollision = Run("bundles/tiles/tiles-x0000000-y0000000.drawio", "bundles/tiles.png", "--input-format", "drawio",
            "--tile-size", "256", "--overlap", "0", "--overwrite");

        Assert.NotEqual(0, masterCollision.ExitCode);
        Assert.Contains("cannot overwrite", masterCollision.Error, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(0, tileCollision.ExitCode);
        Assert.Contains("cannot overwrite", tileCollision.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(masterBytes, File.ReadAllBytes(Path.Combine(_root, "bundles", "master", "master.drawio")));
        Assert.Equal(tileBytes, File.ReadAllBytes(Path.Combine(_root, "bundles", "tiles", "tiles-x0000000-y0000000.drawio")));
        Assert.False(Directory.Exists(Path.Combine(_root, "bundles", "master")) && Directory.GetFiles(
            Path.Combine(_root, "bundles", "master")).Any(path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
        Assert.False(Directory.Exists(Path.Combine(_root, "bundles", "tiles")) && Directory.GetFiles(
            Path.Combine(_root, "bundles", "tiles")).Any(path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void DrawioParser_RejectsUnknownShapeInsteadOfSilentlyChangingItsMeaning()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="x" value="Custom" style="shape=mxgraph.custom.server;" vertex="1" parent="1">
            <mxGeometry x="1" y="1" width="120" height="60" as="geometry"/></mxCell></root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "custom.drawio"));

        Assert.Contains("unsupported shape", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DrawioParser_AcceptsRendererEdgeStyleAndBoundedOffPageCoordinates()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="rounded=0;whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;" vertex="1" parent="1"><mxGeometry x="-96" y="-32" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="rounded=0;whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;" vertex="1" parent="1"><mxGeometry x="160" y="64" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="route" value="" style="edgeStyle=orthogonalEdgeStyle;rounded=0;orthogonalLoop=1;jettySize=auto;html=0;endArrow=block;endFill=1;dashed=1;dashPattern=8 4;opacity=75;strokeColor=#FF0000;strokeWidth=7;fontStyle=7;" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "tile.drawio");

        Assert.Equal(-96, document.Nodes.Single(node => node.ImportedCellId == "source").ImportedGeometry?.X);
        Assert.Equal(-32, document.Nodes.Single(node => node.ImportedCellId == "source").ImportedGeometry?.Y);
        Assert.Equal("edgeStyle=orthogonalEdgeStyle;rounded=0;orthogonalLoop=1;jettySize=auto;html=0;endArrow=block;endFill=1;dashed=1;dashPattern=8 4;opacity=75;strokeColor=#FF0000;strokeWidth=7;fontStyle=7;",
            document.Edges.Single().ImportedStyle);
    }

    [Fact]
    public void DrawioParser_PreservesBoundedConnectorJumpStyle()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" vertex="1" parent="1"><mxGeometry x="0" y="0" width="40" height="40" as="geometry"/></mxCell>
            <mxCell id="b" value="B" vertex="1" parent="1"><mxGeometry x="100" y="0" width="40" height="40" as="geometry"/></mxCell>
            <mxCell id="e" style="jumpStyle=arc;jumpSize=12;jumpLayers=0;dashed=1;dashPattern=8 4;" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "jumps.drawio");

        Assert.Equal("jumpStyle=arc;jumpSize=12;jumpLayers=0;dashed=1;dashPattern=8 4;", Assert.Single(document.Edges).ImportedStyle);
    }

    [Theory]
    [InlineData("gap", 70, 50, 0, 0, 255)]
    [InlineData("arc", 76, 50, 255, 0, 0)]
    [InlineData("sharp", 76, 50, 255, 0, 0)]
    [InlineData("line", 76, 50, 255, 0, 0)]
    public void Diagram_ImportedConnectorJumpClarifiesCrossing(string mode, int sampleX, int sampleY,
        byte expectedRed, byte expectedGreen, byte expectedBlue)
    {
        var jumper = new LocalFlowchartEdge("top", "bottom", null, 1, 0,
            ImportedStyle: $"jumpStyle={mode};jumpSize=8;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var crossing = new LocalFlowchartEdge("left", "right", null, 2, 1,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new(jumper, [new(70, 20), new(70, 100)], 0, 0, 0, 0, []),
            new(crossing, [new(20, 50), new(120, 50)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)expectedRed, (byte)expectedGreen, (byte)expectedBlue),
            ReadPngPixel(png, sampleX, sampleY));
    }

    [Fact]
    public void Diagram_DashedGapJumpLeavesCrossingVisible()
    {
        var jumper = new LocalFlowchartEdge("top", "bottom", null, 1, 0,
            ImportedStyle: "jumpStyle=gap;jumpSize=8;dashed=1;dashPattern=8 4;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var crossing = new LocalFlowchartEdge("left", "right", null, 2, 1,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new(jumper, [new(70, 20), new(70, 100)], 0, 0, 0, 0, []),
            new(crossing, [new(20, 50), new(120, 50)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 70, 50));
    }

    [Fact]
    public void Diagram_TwoGapJumpRoutesKeepTheLowerIndexedRouteAtCrossing()
    {
        var horizontal = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "jumpStyle=gap;jumpSize=8;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var vertical = new LocalFlowchartEdge("top", "bottom", null, 2, 1,
            ImportedStyle: "jumpStyle=gap;jumpSize=8;strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new(horizontal, [new(20, 50), new(120, 50)], 0, 0, 0, 0, []),
            new(vertical, [new(70, 20), new(70, 100)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 70, 50));
    }

    [Fact]
    public void Layout_JumpRenderingReportsAndSkipsExcessSegmentPairWork()
    {
        var edges = Enumerable.Range(0, 1_500).Select(index =>
            new LocalFlowchartLayoutEdge(
                new($"source-{index}", $"target-{index}", null, index + 1, index,
                    ImportedStyle: "jumpStyle=gap;"),
                [new(10, 50), new(110, 50)], 0, 0, 0, 0, [])).ToArray();
        var layout = new LocalFlowchartLayout(140, 100, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseJumpRenderingLimit(layout));

        Assert.Equal("connector-jumps-analysis-limit", diagnostic.Code);
        Assert.Contains("2,000,000 segment-pair checks", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_JumpRenderingAnalysisLimitKeepsPlainRouteAppearance()
    {
        var jumper = new LocalFlowchartEdge("top", "bottom", null, 1, 0,
            ImportedStyle: "jumpStyle=arc;jumpSize=8;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var crossing = new LocalFlowchartEdge("left", "right", null, 2, 1,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new(jumper, [new(70, 20), new(70, 100)], 0, 0, 0, 0, []),
            new(crossing, [new(20, 50), new(120, 50)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown,
            [new("connector-jumps-analysis-limit", "jump rendering skipped")]);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 76, 50));
    }

    [Fact]
    public void Diagram_OverlappingArcJumpsMergeIntoOneBridge()
    {
        var jumper = new LocalFlowchartEdge("top", "bottom", null, 1, 0,
            ImportedStyle: "jumpStyle=arc;jumpSize=8;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var firstCrossing = new LocalFlowchartEdge("left-a", "right-a", null, 2, 1,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var secondCrossing = new LocalFlowchartEdge("left-b", "right-b", null, 3, 2,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new(jumper, [new(70, 20), new(70, 100)], 0, 0, 0, 0, []),
            new(firstCrossing, [new(20, 48), new(120, 48)], 0, 0, 0, 0, []),
            new(secondCrossing, [new(20, 58), new(120, 58)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 76, 53));
        Assert.Equal((ChartThemeCatalog.Default.Canvas.Red, ChartThemeCatalog.Default.Canvas.Green,
            ChartThemeCatalog.Default.Canvas.Blue), ReadPngPixel(png, 70, 53));
    }

    [Fact]
    public void DrawioWriter_PreservesEdgeLabelFontStyleOnRoundTrip()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="0" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="edge" value="Approve" style="fontStyle=7;endArrow=none;" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "edge-font-style.drawio");
        var layout = new LocalFlowchartLayout(400, 128, 0,
            [new(document.Nodes[0], 20, 20, 120, 60, ["Source"], 0),
                new(document.Nodes[1], 260, 20, 120, 60, ["Target"], 1)],
            [new(document.Edges[0], [new(140, 50), new(260, 50)], 200, 64, 100, 30, ["Approve"])],
            LocalFlowchartDirection.TopDown);
        using var output = new MemoryStream();

        LocalFlowchartDrawioWriter.Write(document, layout, output);
        var roundTripped = LocalFlowchartDrawioParser.Parse(output.ToArray(), "round-trip.drawio");

        Assert.Equal("fontStyle=7;endArrow=none;", Assert.Single(roundTripped.Edges).ImportedStyle);
    }

    [Fact]
    public void DrawioParserAndWriterPreserveRelativeEdgeLabelPositionAndOffset()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="200" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="edge" value="Approve" edge="1" parent="1" source="source" target="target"><mxGeometry x="-0.5" y="12" relative="1" as="geometry"><mxPoint x="-10" y="6" as="offset"/></mxGeometry></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "edge-label-position.drawio");
        var expectedPosition = new LocalFlowchartImportedLabelPosition(-0.5, 12, -10, 6, true, true);

        Assert.Equal(expectedPosition, Assert.Single(document.Edges).ImportedLabelPosition);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var positionedEdge = Assert.Single(layout.Edges);
        Assert.Equal(LocalFlowchartLayoutEngine.ImportedLabelCandidate(positionedEdge.Route,
            positionedEdge.LabelWidth, positionedEdge.LabelHeight, expectedPosition),
            new LocalFlowchartLayoutPoint(positionedEdge.LabelX, positionedEdge.LabelY));
        using var output = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, output);
        var roundTripped = LocalFlowchartDrawioParser.Parse(output.ToArray(), "edge-label-position-roundtrip.drawio");

        Assert.Equal(expectedPosition, Assert.Single(roundTripped.Edges).ImportedLabelPosition);
    }

    [Fact]
    public void DrawioParserRejectsOutOfRangeRelativeEdgeLabelPosition()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="label" edge="1" parent="1" source="a" target="b"><mxGeometry x="2" relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "edge-label-out-of-range.drawio"));

        Assert.Contains("geometry x", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AbsoluteEdgeLabelOffsetIsMeasuredFromTheEdgeCenter()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(0, 0), new LocalFlowchartLayoutPoint(100, 0) };
        var position = new LocalFlowchartImportedLabelPosition(0.8, 40, -5, 7, IsRelative: false, HasOffset: true);

        var candidate = LocalFlowchartLayoutEngine.ImportedLabelCandidate(route, 20, 10, position);

        Assert.Equal(new LocalFlowchartLayoutPoint(55, 12), candidate);
    }

    [Fact]
    public void DrawioParserAndWriterPreserveAbsoluteEdgeLabelOffset()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="200" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="edge" value="Approve" edge="1" parent="1" source="source" target="target"><mxGeometry x="0.8" y="40" relative="0" as="geometry"><mxPoint x="-5" y="7" as="offset"/></mxGeometry></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "absolute-label-offset.drawio");
        var expected = new LocalFlowchartImportedLabelPosition(0.8, 40, -5, 7, false, true);
        Assert.Equal(expected, Assert.Single(document.Edges).ImportedLabelPosition);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var positionedEdge = Assert.Single(layout.Edges);
        Assert.NotEqual(expected, positionedEdge.LabelPosition);
        using var output = new MemoryStream();

        LocalFlowchartDrawioWriter.Write(document, layout, output);
        var roundTripped = LocalFlowchartDrawioParser.Parse(output.ToArray(), "absolute-label-offset-roundtrip.drawio");

        Assert.Equal(positionedEdge.LabelPosition, Assert.Single(roundTripped.Edges).ImportedLabelPosition);
        var roundTrippedLayout = LocalFlowchartLayoutEngine.Create(roundTripped);
        Assert.Equal(positionedEdge.LabelX, Assert.Single(roundTrippedLayout.Edges).LabelX);
    }

    [Fact]
    public void DrawioWriterExportsRelocatedEdgeLabelPosition()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="ellipse;" vertex="1" parent="1"><mxGeometry x="240" y="200" width="120" height="60" as="geometry"/></mxCell>
            <mxCell id="edge" value="Approve" edge="1" parent="1" source="source" target="target"><mxGeometry x="-1" y="0" relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "relocated-label.drawio");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var edge = Assert.Single(layout.Edges);
        Assert.NotEqual(document.Edges[0].ImportedLabelPosition, edge.LabelPosition);
        using var output = new MemoryStream();

        LocalFlowchartDrawioWriter.Write(document, layout, output);
        var roundTripped = LocalFlowchartDrawioParser.Parse(output.ToArray(), "relocated-label-roundtrip.drawio");
        var roundTrippedLayout = LocalFlowchartLayoutEngine.Create(roundTripped);

        Assert.Equal(edge.LabelX, Assert.Single(roundTrippedLayout.Edges).LabelX);
        Assert.Equal(edge.LabelY, Assert.Single(roundTrippedLayout.Edges).LabelY);
    }

    [Fact]
    public void DrawioParser_ResolvesStyledEndpointsForLargeGraphs()
    {
        const int nodeCount = 5_000;
        var xml = new StringBuilder("<mxGraphModel><root><mxCell id=\"0\"/><mxCell id=\"1\" parent=\"0\"/>");
        for (var index = 0; index < nodeCount; index++)
        {
            xml.Append("<mxCell id=\"n").Append(index).Append("\" value=\"N").Append(index)
                .Append("\" style=\"ellipse;\" vertex=\"1\" parent=\"1\"><mxGeometry x=\"")
                .Append(index * 100).Append("\" y=\"100\" width=\"120\" height=\"60\" as=\"geometry\"/></mxCell>");
        }
        for (var index = 0; index < nodeCount - 1; index++)
        {
            xml.Append("<mxCell id=\"e").Append(index)
                .Append("\" value=\"\" style=\"edgeStyle=orthogonalEdgeStyle;exitX=0.5;exitY=1;entryX=0.5;entryY=0;\" edge=\"1\" parent=\"1\" source=\"n")
                .Append(index).Append("\" target=\"n").Append(index + 1)
                .Append("\"><mxGeometry relative=\"1\" as=\"geometry\"/></mxCell>");
        }
        xml.Append("</root></mxGraphModel>");

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml.ToString()), "large.drawio");

        Assert.Equal(nodeCount, document.Nodes.Count);
        Assert.Equal(nodeCount - 1, document.Edges.Count);
        Assert.Equal(new LocalFlowchartImportedWaypoint(60, 160), document.Edges[0].ImportedExitPoint);
        Assert.Equal(new LocalFlowchartImportedWaypoint(160, 100), document.Edges[0].ImportedEntryPoint);
        Assert.Equal(new LocalFlowchartImportedWaypoint((nodeCount - 2) * 100 + 60, 160), document.Edges[^1].ImportedExitPoint);
        Assert.Equal(new LocalFlowchartImportedWaypoint((nodeCount - 1) * 100 + 60, 100), document.Edges[^1].ImportedEntryPoint);
    }

    [Fact]
    public void DrawioParser_RejectsOffPageCoordinatesBeyondLogicalBounds()
    {
        var outOfBounds = -LocalFlowchartLayoutEngine.MaximumLogicalDimension - 1;
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="{outOfBounds}" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "out-of-bounds.drawio"));

        Assert.Contains("out-of-bounds.drawio", exception.Message, StringComparison.Ordinal);
        Assert.Contains("must be an integer between", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_PreservesNegativeVertexCoordinatesForCroppedPages()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="-10" y="20" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="20" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "negative-vertex.drawio");

        Assert.Equal(-10, document.Nodes[0].ImportedGeometry!.X);
    }

    [Fact]
    public void DrawioParser_PreservesNegativeEdgeWaypointsForClippedRoutes()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="20" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="20" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"><Array as="points"><mxPoint x="-10" y="30" as="point"/></Array></mxGeometry></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "negative-waypoint.drawio");

        Assert.Equal(-10, Assert.Single(document.Edges).ImportedWaypoints!.Single().X);
    }

    [Fact]
    public void DrawioParser_RejectsUnknownEdgeRoutingStyles()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" style="edgeStyle=javascript;" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "unknown-edge-style.drawio"));

        Assert.Contains("unsupported or unsafe style", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("exitX=0.5;", "both exitX and exitY")]
    [InlineData("exitY=0.5;", "both exitX and exitY")]
    [InlineData("entryX=0.5;", "both entryX and entryY")]
    [InlineData("entryY=0.5;", "both entryX and entryY")]
    public void DrawioParser_RejectsIncompleteEdgeConnectionPoints(string style, string expectedMessage)
    {
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" style="{style}" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "partial-connection-point.drawio"));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("endArrow=notARealMarker;")]
    [InlineData("startArrow=notARealMarker;")]
    public void DrawioParser_RejectsUnknownArrowMarkers(string arrowStyle)
    {
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" style="{arrowStyle}" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "unknown-arrow-marker.drawio"));

        Assert.Contains("unsupported or unsafe style", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_AcceptsAndPreservesDocumentedArrowMarkers()
    {
        var markers = new[]
        {
            "none", "classic", "classicThin", "block", "blockThin", "open", "openThin", "oval",
            "diamond", "diamondThin", "box", "halfCircle", "circle", "circlePlus", "cross",
            "baseDash", "doubleBlock", "dash", "async", "openAsync", "manyOptional", "ERone", "ERmany",
            "ERmandOne", "ERoneToMany", "ERzeroToMany", "ERzeroToOne"
        };
        var edgeCells = string.Join(Environment.NewLine, markers.Select((marker, index) =>
            $"<mxCell id=\"e{index}\" value=\"\" style=\"{(index % 2 == 0 ? "endArrow" : "startArrow")}={marker};\" edge=\"1\" parent=\"1\" source=\"a\" target=\"b\"><mxGeometry relative=\"1\" as=\"geometry\"/></mxCell>"));
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            {edgeCells}
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "arrow-markers.drawio");

        Assert.Equal(markers.Length, document.Edges.Count);
        Assert.Equal(markers.Select((marker, index) => $"{(index % 2 == 0 ? "endArrow" : "startArrow")}={marker};"),
            document.Edges.Select(edge => edge.ImportedStyle));
        foreach (var edge in document.Edges)
        {
            var singleEdge = new LocalFlowchartDocument("arrow-marker", "arrow-marker.drawio",
                document.Nodes, [edge]);
            var layout = LocalFlowchartLayoutEngine.Create(singleEdge);
            var rendered = DecodePngPixels(LocalFlowchartPngRenderer.Render(singleEdge));
            var noMarker = DecodePngPixels(LocalFlowchartPngRenderer.Render(singleEdge with
            {
                Edges = [edge with { ImportedStyle = "endArrow=none;startArrow=none;" }]
            }));
            Assert.Equal(rendered.Width, noMarker.Width);
            Assert.Equal(rendered.Height, noMarker.Height);
            var markerAtStart = edge.ImportedStyle!.StartsWith("startArrow=", StringComparison.Ordinal);
            var tip = markerAtStart ? layout.Edges.Single().Route[0] : layout.Edges.Single().Route[^1];
            var markerChangesPixels = false;
            for (var y = Math.Max(0, tip.Y - 40); y <= Math.Min(rendered.Height - 1, tip.Y + 40); y++)
            for (var x = Math.Max(0, tip.X - 40); x <= Math.Min(rendered.Width - 1, tip.X + 40); x++)
            {
                var offset = (y * rendered.Width + x) * 3;
                if (rendered.Pixels[offset] == noMarker.Pixels[offset]
                    && rendered.Pixels[offset + 1] == noMarker.Pixels[offset + 1]
                    && rendered.Pixels[offset + 2] == noMarker.Pixels[offset + 2]) continue;
                markerChangesPixels = true;
                break;
            }
            Assert.Equal(edge.ImportedStyle != "endArrow=none;", markerChangesPixels);
        }
    }

    [Fact]
    public void DrawioParser_AcceptsAndPreservesArrowMarkerSizes()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" style="startArrow=block;startSize=8;endArrow=classic;endSize=32;endFillColor=#FF0000;endStrokeColor=#0000FF;" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "arrow-sizes.drawio");

        Assert.Equal("startArrow=block;startSize=8;endArrow=classic;endSize=32;endFillColor=#FF0000;endStrokeColor=#0000FF;",
            Assert.Single(document.Edges).ImportedStyle);
    }

    [Theory]
    [InlineData("endFill=2;")]
    [InlineData("rounded=yes;")]
    [InlineData("dashed=true;")]
    [InlineData("jettySize=large;")]
    [InlineData("strokeWidth=NaN;")]
    [InlineData("opacity=101;")]
    [InlineData("strokeOpacity=101;")]
    [InlineData("startSize=0;")]
    [InlineData("endSize=129;")]
    [InlineData("endFillColor=none;")]
    [InlineData("startStrokeColor=not-a-color;")]
    [InlineData("sourcePerimeterSpacing=-1;")]
    [InlineData("targetPerimeterSpacing=1001;")]
    [InlineData("fontStyle=8;")]
    [InlineData("dashPattern=8 0;")]
    [InlineData("dashPattern=8 nope;")]
    [InlineData("dashPattern=1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17;")]
    [InlineData("html=2;")]
    public void DrawioParser_RejectsMalformedEdgeStyleValues(string edgeStyle)
    {
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="a" value="A" style="ellipse;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="b" value="B" style="ellipse;" vertex="1" parent="1"><mxGeometry x="200" y="0" width="100" height="60" as="geometry"/></mxCell>
            <mxCell id="e" value="" style="{edgeStyle}" edge="1" parent="1" source="a" target="b"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "invalid-edge-style.drawio"));

        Assert.Contains("unsupported or unsafe style", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rounded=yes;")]
    [InlineData("shadow=2;")]
    [InlineData("html=2;")]
    [InlineData("whiteSpace=maybe;")]
    [InlineData("fontStyle=8;")]
    [InlineData("align=justify;")]
    [InlineData("verticalAlign=baseline;")]
    [InlineData("spacing=-1;")]
    [InlineData("arcSize=NaN;")]
    [InlineData("arcSize=50.1;")]
    [InlineData("absoluteArcSize=2;")]
    [InlineData("roundedPerimeter=yes;")]
    [InlineData("opacity=101;")]
    [InlineData("opacity=-1;")]
    [InlineData("opacity=NaN;")]
    [InlineData("perimeter=madeUpPerimeter;")]
    public void DrawioParser_RejectsMalformedVertexStyleValues(string vertexStyle)
    {
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="shape=rect;{vertexStyle}" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "invalid-vertex-style.drawio"));

        Assert.Contains("invalid-vertex-style.drawio", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_AcceptsAndPreservesVertexOpacity()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="shape=rect;opacity=35.5;fillColor=#FF0000;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "vertex-opacity.drawio");

        Assert.Equal("shape=rect;opacity=35.5;fillColor=#FF0000;", Assert.Single(document.Nodes).ImportedStyle);
    }

    [Fact]
    public void DrawioParser_AcceptsAndPreservesAbsoluteArcSize()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="shape=rect;rounded=1;roundedPerimeter=1;absoluteArcSize=1;arcSize=80;fillColor=#FF0000;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "absolute-arc.drawio");

        Assert.Equal("shape=rect;rounded=1;roundedPerimeter=1;absoluteArcSize=1;arcSize=80;fillColor=#FF0000;",
            Assert.Single(document.Nodes).ImportedStyle);
        Assert.Single(LocalFlowchartLayoutEngine.Create(document).Nodes);
    }

    [Fact]
    public void DrawioParser_RejectsPerimeterThatDoesNotMatchModeledShape()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="shape=ellipse;perimeter=rectanglePerimeter;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "mismatched-perimeter.drawio"));

        Assert.Contains("perimeter 'rectanglePerimeter' does not match shape 'ellipse'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_AcceptsAndPreservesHexagonShapeAndPerimeter()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Hex" style="shape=hexagon;perimeter=hexagonPerimeter2;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="160" height="80" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "hexagon.drawio");

        Assert.Equal(LocalFlowchartNodeShape.Hexagon, Assert.Single(document.Nodes).Shape);
        Assert.True(LocalFlowchartPngRenderer.Render(document).Length > 8);
        var native = LocalFlowchartParser.Parse("""
            ```brownpants-flow
            flowchart hex
            node step hexagon "Six sides"
            ```
            """, "hexagon.md");
        var written = XDocument.Load(new MemoryStream(LocalFlowchartDrawioWriter.Write(native)));
        Assert.Contains("shape=hexagon", (string?)written.Descendants("mxCell")
            .Single(cell => (string?)cell.Attribute("vertex") == "1").Attribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_AcceptsTriangleShapeAndMatchingPerimeter()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="T" style="shape=triangle;perimeter=trianglePerimeter;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="160" height="120" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "triangle.drawio");

        Assert.Equal(LocalFlowchartNodeShape.Triangle, Assert.Single(document.Nodes).Shape);
        Assert.True(LocalFlowchartPngRenderer.Render(document).Length > 8);
        var native = LocalFlowchartParser.Parse("""
            ```brownpants-flow
            flowchart triangle
            node step triangle "Triangle"
            ```
            """, "triangle.md");
        var written = XDocument.Load(new MemoryStream(LocalFlowchartDrawioWriter.Write(native)));
        Assert.Contains("trianglePerimeter", (string?)written.Descendants("mxCell")
            .Single(cell => (string?)cell.Attribute("vertex") == "1").Attribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_AcceptsTrapezoidShapeAndMatchingPerimeter()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Trap" style="shape=trapezoid;perimeter=trapezoidPerimeter;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="160" height="100" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "trapezoid.drawio");

        Assert.Equal(LocalFlowchartNodeShape.Trapezoid, Assert.Single(document.Nodes).Shape);
        Assert.True(LocalFlowchartPngRenderer.Render(document).Length > 8);
        var native = LocalFlowchartParser.Parse("""
            ```brownpants-flow
            flowchart trapezoid
            node step trapezoid "Manual input"
            ```
            """, "trapezoid.md");
        var written = XDocument.Load(new MemoryStream(LocalFlowchartDrawioWriter.Write(native)));
        Assert.Contains("trapezoidPerimeter", (string?)written.Descendants("mxCell")
            .Single(cell => (string?)cell.Attribute("vertex") == "1").Attribute("style"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shape=ellipse;rhombus;")]
    [InlineData("shape=rect;ellipse;")]
    [InlineData("ellipse=1;")]
    [InlineData("ellipse;rhombus;")]
    public void DrawioParser_RejectsConflictingOrMalformedShapeDeclarations(string style)
    {
        var xml = $"""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="node" value="Node" style="{style}" vertex="1" parent="1"><mxGeometry x="0" y="0" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "conflicting-shape.drawio"));

        Assert.Contains("conflicting or malformed shape declarations", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_PreservesImportedPageBoundsAndOrthogonalWaypoints()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DrawioCompatibility", "waypoints-page.drawio");
        Write("input.drawio", File.ReadAllText(fixture));

        var result = Run("input.drawio", "out/roundtrip.drawio", "--input-format", "drawio", "--format", "drawio");

        Assert.Equal(0, result.ExitCode);
        var xml = XDocument.Load(Path.Combine(_root, "out", "roundtrip.drawio"));
        var model = xml.Descendants("mxGraphModel").Single();
        Assert.Equal("900", (string?)model.Attribute("pageWidth"));
        Assert.Equal("700", (string?)model.Attribute("pageHeight"));
        var root = model.Element("root")!;
        var vertex = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "left");
        Assert.Equal("#E8F1FA", ExtractStyle((string?)vertex.Attribute("style"), "fillColor"));
        var edge = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "route");
        var points = edge.Element("mxGeometry")!.Elements("Array").Elements("mxPoint")
            .Select(point => ((string?)point.Attribute("x"), (string?)point.Attribute("y"))).ToArray();
        Assert.Equal(new (string? X, string? Y)[] { ("250", "110"), ("250", "430") }, points);
        Assert.Equal("Approval", (string?)xml.Descendants("diagram").Single().Attribute("name"));
    }

    private static string? ExtractStyle(string? style, string key) => style?.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(item => item.Split('=', 2)).Where(parts => parts.Length == 2 && parts[0] == key)
        .Select(parts => parts[1]).SingleOrDefault();

    [Fact]
    public void Diagram_RepresentativeLayoutHasNoNodeOrLabelOverlap()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "access-review.md");
        var document = LocalFlowchartParser.Parse(File.ReadAllText(fixture), "access-review.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);

        AssertNodeBoundsDoNotOverlap(layout);
        AssertEdgesAvoidUnrelatedNodes(layout);
        Assert.InRange(CountEdgeCrossings(layout), 0, layout.Edges.Count);
        Assert.Contains(LocalFlowchartLayoutEngine.DiagnoseEndpointMarkerOverlaps(layout),
            diagnostic => diagnostic.Code == "endpoint-arrow-overlaps");
        foreach (var node in layout.Nodes)
        {
            var maxTextWidth = node.LabelLines.Max(line => line.Length * 16);
            Assert.True(maxTextWidth <= node.Width - 24, $"Label for {node.Node.Id} exceeds node width.");
            Assert.True(node.LabelLines.Count * 20 <= node.Height - 16, $"Label for {node.Node.Id} exceeds node height.");
        }
    }

    [Fact]
    public void Diagram_CompactReleaseCheckRemainsReadableAtItsDocumentedDisplaySize()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "compact-release-check.md");
        var source = File.ReadAllText(fixture);
        var document = LocalFlowchartParser.Parse(source, "compact-release-check.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        Write("compact-release-check.md", source);

        var mainEntry = Assert.Single(layout.Edges, edge => edge.Edge.FromId == "start" && edge.Edge.ToId == "tests");
        var retryEntry = Assert.Single(layout.Edges, edge => edge.Edge.FromId == "fix" && edge.Edge.ToId == "tests");
        Assert.NotEqual(mainEntry.Route[^1], retryEntry.Route[^1]);

        AssertNodeBoundsDoNotOverlap(layout);
        AssertEdgeLabelBoundsDoNotOverlap(layout);
        Assert.All(layout.Nodes, node => Assert.DoesNotContain("...", node.Node.Label, StringComparison.Ordinal));
        foreach (var node in layout.Nodes)
        {
            Assert.True(node.LabelLines.Max(line => line.Length * 16) <= node.Width - 24,
                $"Label for {node.Node.Id} does not fit its compact shape.");
            Assert.True(node.LabelLines.Count * 20 <= node.Height - 16,
                $"Label for {node.Node.Id} does not fit vertically in its compact shape.");
        }
        var result = Run("compact-release-check.md", "compact/release-check.png");

        Assert.True(result.ExitCode == 0, result.Error);
        var pngPath = Path.Combine(_root, "compact", "release-check.png");
        var png = File.ReadAllBytes(pngPath);
        var width = (int)ReadBigEndian(png, 16);
        var height = (int)ReadBigEndian(png, 20);
        Assert.InRange(width, 1, 1200);
        Assert.InRange(height, 1, 1250);
        Assert.True(File.Exists(Path.Combine(_root, "compact", "release-check.drawio")));
    }

    [Fact]
    public void Layout_ConvergingBackEdgesPreferDistinctTargetPorts()
    {
        const int inboundCount = 40;
        var nodes = new[]
            {
                new LocalFlowchartNode("start", LocalFlowchartNodeShape.Start, "Start", 1, 0)
            }
            .Concat(Enumerable.Range(1, inboundCount).Select(index => new LocalFlowchartNode($"n{index}",
                LocalFlowchartNodeShape.Process, $"Step {index}", index + 1, index)))
            .ToArray();
        var edges = Enumerable.Range(0, inboundCount).Select(index => new LocalFlowchartEdge(
                index == 0 ? "start" : $"n{index}", $"n{index + 1}", null, inboundCount + index + 1, index))
            .Concat(Enumerable.Range(1, inboundCount).Select(index => new LocalFlowchartEdge($"n{index}",
                "start", null, inboundCount * 2 + index, inboundCount + index - 1)))
            .ToArray();
        var layout = LocalFlowchartLayoutEngine.Create(new LocalFlowchartDocument("converging-back-edges",
            "converging-back-edges.md", nodes, edges));

        var backEdgePorts = layout.Edges.Where(edge => edge.Edge.ToId == "start")
            .Select(edge => edge.Route[^1]).ToArray();
        var backEdges = layout.Edges.Where(edge => edge.Edge.ToId == "start").ToArray();

        Assert.Equal(inboundCount, backEdgePorts.Length);
        Assert.True(backEdgePorts.Length == backEdgePorts.Distinct().Count(),
            string.Join("; ", backEdges.Select(edge => $"{edge.Edge.FromId}: {edge.Route[^1].X},{edge.Route[^1].Y}")));
        Assert.Equal(0, CountEdgeCrossings(layout));
        Assert.DoesNotContain(layout.Diagnostics ?? [], diagnostic => diagnostic.Code == "endpoint-arrow-overlaps");
        for (var firstIndex = 0; firstIndex < backEdges.Length; firstIndex++)
        for (var secondIndex = firstIndex + 1; secondIndex < backEdges.Length; secondIndex++)
        {
            Assert.False(LocalFlowchartLayoutEngine.EndpointMarkersOverlap(backEdges[firstIndex].Route,
                backEdges[firstIndex].Edge.ImportedStyle, backEdges[secondIndex], layout.Node("start")),
                $"Arrowheads {backEdges[firstIndex].Edge.FromId} at ({backEdges[firstIndex].Route[^1].X},{backEdges[firstIndex].Route[^1].Y}) "
                + $"and {backEdges[secondIndex].Edge.FromId} at ({backEdges[secondIndex].Route[^1].X},{backEdges[secondIndex].Route[^1].Y}) overlap.");
        }
    }

    [Fact]
    public void Layout_ReportsArrowheadOverlapsBeyondTargetPortCapacity()
    {
        const int inboundCount = 50;
        var nodes = new[]
            {
                new LocalFlowchartNode("start", LocalFlowchartNodeShape.Start, "Start", 1, 0)
            }
            .Concat(Enumerable.Range(1, inboundCount).Select(index => new LocalFlowchartNode($"n{index}",
                LocalFlowchartNodeShape.Process, $"Step {index}", index + 1, index)))
            .ToArray();
        var edges = Enumerable.Range(0, inboundCount).Select(index => new LocalFlowchartEdge(
                index == 0 ? "start" : $"n{index}", $"n{index + 1}", null, inboundCount + index + 1, index))
            .Concat(Enumerable.Range(1, inboundCount).Select(index => new LocalFlowchartEdge($"n{index}",
                "start", null, inboundCount * 2 + index, inboundCount + index - 1)))
            .ToArray();
        var layout = LocalFlowchartLayoutEngine.Create(new LocalFlowchartDocument("over-capacity-back-edges",
            "over-capacity-back-edges.md", nodes, edges));

        Assert.Contains(layout.Diagnostics ?? [], diagnostic => diagnostic.Code == "endpoint-arrow-overlaps");
    }

    [Fact]
    public void Diagram_ReleasePipelineShowcaseHasOrderedTilesAndContinuityOverlap()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "tiled-release-pipeline.md");
        var source = File.ReadAllText(fixture);
        var document = LocalFlowchartParser.Parse(source, "tiled-release-pipeline.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        Write("tiled-release-pipeline.md", source);

        Assert.Equal(0, CountEdgeCrossings(layout));
        Assert.DoesNotContain(layout.Diagnostics ?? [], diagnostic => diagnostic.Code == "connector-crossings");
        Assert.Contains(layout.Diagnostics ?? [], diagnostic => diagnostic.Code == "connector-overlaps");
        AssertEdgeLabelBoundsDoNotOverlap(layout);

        const int tileSize = 1800;
        const int overlap = 128;
        var result = Run("tiled-release-pipeline.md", "showcase/release-pipeline.png", "--tile-size", tileSize.ToString(), "--overlap", overlap.ToString());

        Assert.True(result.ExitCode == 0, result.Error);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(_root, "showcase", "release-pipeline", "release-pipeline.tiles.json")));
        var root = manifest.RootElement;
        var tiles = root.GetProperty("tiles").EnumerateArray().ToArray();
        Assert.True(root.GetProperty("canvasHeight").GetInt32() > tileSize * 3);
        Assert.Equal(4, tiles.Length);
        Assert.Equal(Enumerable.Range(1, tiles.Length), tiles.Select(tile => tile.GetProperty("order").GetInt32()));
        var orderedPositions = tiles.Select(tile => (Row: tile.GetProperty("row").GetInt32(), Column: tile.GetProperty("column").GetInt32())).ToArray();
        Assert.Equal(orderedPositions.OrderBy(position => position.Row).ThenBy(position => position.Column), orderedPositions);
        Assert.All(tiles, tile =>
        {
            Assert.InRange(tile.GetProperty("width").GetInt32(), 1, tileSize);
            Assert.InRange(tile.GetProperty("height").GetInt32(), 1, tileSize);
            Assert.True(File.Exists(Path.Combine(_root, tile.GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(File.Exists(Path.Combine(_root, tile.GetProperty("editableSource").GetString()!.Replace('/', Path.DirectorySeparatorChar))));
        });
        var rows = tiles.GroupBy(tile => tile.GetProperty("row").GetInt32());
        foreach (var row in rows)
        {
            var rowTiles = row.OrderBy(tile => tile.GetProperty("column").GetInt32()).ToArray();
            for (var index = 1; index < rowTiles.Length; index++)
            {
                Assert.Equal(overlap, rowTiles[index - 1].GetProperty("x").GetInt32()
                    + rowTiles[index - 1].GetProperty("width").GetInt32() - rowTiles[index].GetProperty("x").GetInt32());
                Assert.Equal(overlap, rowTiles[index].GetProperty("overlapWithLeft").GetInt32());
            }
        }
        var columns = tiles.GroupBy(tile => tile.GetProperty("column").GetInt32());
        foreach (var column in columns)
        {
            var columnTiles = column.OrderBy(tile => tile.GetProperty("row").GetInt32()).ToArray();
            for (var index = 1; index < columnTiles.Length; index++)
            {
                Assert.Equal(overlap, columnTiles[index - 1].GetProperty("y").GetInt32()
                    + columnTiles[index - 1].GetProperty("height").GetInt32() - columnTiles[index].GetProperty("y").GetInt32());
                Assert.Equal(overlap, columnTiles[index].GetProperty("overlapWithTop").GetInt32());
            }
        }
    }

    [Fact]
    public void Layout_RanksDeclaredFlowForwardAndLeavesCycleReturnAsBackEdge()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "access-review.md");
        var document = LocalFlowchartParser.Parse(File.ReadAllText(fixture), "access-review.md");

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.True(layout.Node("register").Rank < layout.Node("risk").Rank);
        Assert.True(layout.Node("manual").Rank < layout.Node("grant").Rank);
        Assert.True(layout.Node("retry").Rank > layout.Node("parse").Rank);
        Assert.Contains(layout.Edges, edge => edge.Edge.FromId == "retry" && edge.Edge.ToId == "parse");
        AssertEdgesAvoidUnrelatedNodes(layout);
        Assert.True(CountEdgeCrossings(layout) == 0,
            string.Join(Environment.NewLine, layout.Edges
                .Where(edge => edge.Edge.FromId is "risk" or "manual" && edge.Edge.ToId == "grant")
                .Select(edge => $"{edge.Edge.FromId}->{edge.Edge.ToId}: {string.Join(" ", edge.Route.Select(point => $"({point.X},{point.Y})"))}")));

        var leftToRight = LocalFlowchartLayoutEngine.Create(document,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        Assert.Equal(document.Edges.Count, leftToRight.Edges.Count);
        Assert.Equal(
            document.Edges.OrderBy(edge => edge.Order)
                .Select(edge => (edge.FromId, edge.ToId, edge.Label, edge.Order)),
            leftToRight.Edges.OrderBy(edge => edge.Edge.Order)
                .Select(edge => (edge.Edge.FromId, edge.Edge.ToId, edge.Edge.Label, edge.Edge.Order)));
        Assert.Equal(0, CountEdgeCrossings(leftToRight));
        AssertEdgesAvoidUnrelatedNodes(leftToRight);
        AssertEdgeLabelBoundsDoNotOverlap(leftToRight);
    }

    [Fact]
    public void Layout_ReportsRemainingConnectorCrossingsAndPreservesEdges()
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0),
                [new(0, 100), new(200, 100)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(100, 0), new(100, 200)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostics = LocalFlowchartLayoutEngine.DiagnoseCrossings(layout);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("connector-crossings", diagnostic.Code);
        Assert.Contains("1 connector pair", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("a->b with c->d at canvas (100, 100)", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(2, layout.Edges.Count);
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout with { Diagnostics = diagnostics }, output);
        Assert.Contains("Layout diagnostic [connector-crossings]", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_DoesNotReportConnectorCrossingsClearedByImportedJumpStyle()
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0,
                ImportedStyle: "jumpStyle=arc;jumpSize=8;"),
                [new(100, 0), new(100, 200)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(0, 100), new(200, 100)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [], edges, LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));
    }

    [Fact]
    public void Layout_StillReportsCrossingWhenImportedJumpCannotFitSegment()
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0,
                ImportedStyle: "jumpStyle=arc;jumpSize=8;"),
                [new(100, 0), new(100, 12)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(0, 6), new(200, 6)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 40, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Equal("connector-crossings", diagnostic.Code);
    }

    [Fact]
    public void Diagram_DecimalJumpSizeMatchesRenderedAndDiagnosedCrossing()
    {
        var jumper = new LocalFlowchartEdge("top", "bottom", null, 1, 0,
            ImportedStyle: "jumpStyle=arc;jumpSize=1.5;strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var crossing = new LocalFlowchartEdge("left", "right", null, 2, 1,
            ImportedStyle: "strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(100, 40, 0, [],
        [
            new(jumper, [new(50, 0), new(50, 20)], 0, 0, 0, 0, []),
            new(crossing, [new(20, 2), new(80, 2)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));
        Assert.Equal(((byte)255, (byte)0, (byte)0),
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(layout), 52, 2));
    }

    [Theory]
    [InlineData("opacity=0;")]
    [InlineData("strokeOpacity=0;")]
    [InlineData("strokeColor=none;")]
    public void Layout_IgnoresInvisibleConnectorsWhenDiagnosingCrossings(string hiddenStyle)
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("a", "b", null, 1, 0),
                [new(0, 100), new(200, 100)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("c", "d", null, 2, 1, ImportedStyle: hiddenStyle),
                [new(100, 0), new(100, 200)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [], edges, LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));
    }

    [Fact]
    public void Layout_ReportsOverlappingIncomingArrowheads()
    {
        var target = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("first", "target", null, 2, 0), [new(0, 140), new(100, 140)],
                0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("second", "target", null, 3, 1), [new(20, 140), new(100, 140)],
                0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [target], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [target.Node.Id] = target
            });

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseEndpointMarkerOverlaps(layout));

        Assert.Equal("endpoint-arrow-overlaps", diagnostic.Code);
        Assert.Contains("first->target (target) with second->target (target)", diagnostic.Message,
            StringComparison.Ordinal);
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout with { Diagnostics = [diagnostic] }, output);
        Assert.Contains("Layout diagnostic [endpoint-arrow-overlaps]", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagram_OverlappingEndpointArrowheadsDoNotStackInPng(bool atStart)
    {
        var nodeId = atStart ? "source" : "target";
        var target = new LocalFlowchartLayoutNode(
            new(nodeId, LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var startStyle = atStart ? "endArrow=none;startArrow=block;" : null;
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new(atStart ? "source" : "first", atStart ? "first" : "target", null, 2, 0,
                ImportedStyle: startStyle), atStart ? [new(100, 140), new(200, 140)] : [new(0, 140), new(100, 140)],
                0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new(atStart ? "source" : "second", atStart ? "second" : "target", null, 3, 1,
                ImportedStyle: startStyle), atStart ? [new(100, 140), new(220, 140)] : [new(20, 140), new(100, 140)],
                0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [target], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [nodeId] = target
            });
        var rendered = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var oneArrowReference = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout with
        {
            Edges = [edges[0], edges[1] with { Edge = edges[1].Edge with
                { ImportedStyle = atStart ? "endArrow=none;startArrow=none;" : "endArrow=none;" } }]
        }));

        for (var y = target.Y; y < target.Y + target.Height; y++)
        {
            var start = (y * rendered.Width + target.X) * 3;
            var length = target.Width * 3;
            Assert.True(oneArrowReference.Pixels.AsSpan(start, length).SequenceEqual(
                rendered.Pixels.AsSpan(start, length)),
                $"Overlapping incoming markers were stacked inside the target at row {y}.");
        }
    }

    [Fact]
    public void Diagram_OverlappingEndpointArrowheadsUseClearRouteCues()
    {
        var target = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("upper", "target", null, 2, 0), [new(150, 0), new(150, 100)],
                0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("left", "target", null, 3, 1), [new(0, 100), new(150, 100)],
                0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 220, 0, [target], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [target.Node.Id] = target
            });
        var renderedPng = LocalFlowchartPngRenderer.RenderLayout(layout);
        var rendered = DecodePngPixels(renderedPng);
        var noArrow = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout with
        {
            Edges = edges.Select(edge => edge with { Edge = edge.Edge with { ImportedStyle = "endArrow=none;" } }).ToArray()
        }));

        for (var y = target.Y; y < target.Y + target.Height; y++)
        {
            var start = (y * rendered.Width + target.X) * 3;
            Assert.True(noArrow.Pixels.AsSpan(start, target.Width * 3)
                .SequenceEqual(rendered.Pixels.AsSpan(start, target.Width * 3)),
                $"Endpoint arrowheads remained stacked inside the target at row {y}.");
        }
        Assert.True(RegionDiffers(140, 40, 20, 20), "The vertical route has no visible direction cue.");
        Assert.True(RegionDiffers(65, 90, 20, 20), "The horizontal route has no visible direction cue.");

        bool RegionDiffers(int left, int top, int width, int height)
        {
            for (var y = top; y < top + height; y++)
            for (var x = left; x < left + width; x++)
            {
                var pixel = (y * rendered.Width + x) * 3;
                if (!noArrow.Pixels.AsSpan(pixel, 3).SequenceEqual(rendered.Pixels.AsSpan(pixel, 3))) return true;
            }
            return false;
        }
    }

    [Fact]
    public void Diagram_EndpointOverlapDoesNotSuppressUnrelatedArrowAtSameNode()
    {
        var target = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var layout = new LocalFlowchartLayout(240, 240, 0, [target],
        [
            new(new("upper", "target", null, 2, 0), [new(150, 0), new(150, 100)], 0, 0, 0, 0, []),
            new(new("left", "target", null, 3, 1), [new(0, 100), new(150, 100)], 0, 0, 0, 0, []),
            new(new("lower", "target", null, 4, 2), [new(0, 140), new(100, 140)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
        {
            [target.Node.Id] = target
        });

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 89, 146));
    }

    [Theory]
    [InlineData("opacity=0;")]
    [InlineData("strokeColor=none;")]
    public void Layout_DoesNotReportOverlapsForInvisibleArrowheads(string style)
    {
        var target = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("first", "target", null, 2, 0, ImportedStyle: style),
                [new(0, 140), new(100, 140)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("second", "target", null, 3, 1, ImportedStyle: style),
                [new(20, 140), new(100, 140)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [target], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [target.Node.Id] = target
            });

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseEndpointMarkerOverlaps(layout));
    }

    [Fact]
    public void LayoutDiagnostics_DoesNotWarnAboutHiddenArrowOverlapWhenThemeIsApplied()
    {
        var target = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "Target", 1, 0), 100, 100, 100, 80, ["Target"], 0);
        var style = "strokeColor=none;";
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("first", "target", null, 2, 0, ImportedStyle: style),
                [new(0, 140), new(100, 140)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("second", "target", null, 3, 1, ImportedStyle: style),
                [new(20, 140), new(100, 140)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [target], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [target.Node.Id] = target
            });
        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseEndpointMarkerOverlaps(layout));

        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout with { Diagnostics = [] }, output,
            ChartThemeCatalog.Default);

        Assert.DoesNotContain("endpoint-arrow-overlaps", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsOverlappingOutgoingStartArrowheads()
    {
        var source = new LocalFlowchartLayoutNode(
            new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0), 100, 100, 100, 80, ["Source"], 0);
        var style = "endArrow=none;startArrow=block;";
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("source", "first", null, 2, 0, ImportedStyle: style),
                [new(100, 140), new(200, 140)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("source", "second", null, 3, 1, ImportedStyle: style),
                [new(100, 140), new(220, 140)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(240, 240, 0, [source], edges,
            LocalFlowchartDirection.TopDown, NodeIndex: new Dictionary<string, LocalFlowchartLayoutNode>
            {
                [source.Node.Id] = source
            });

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseEndpointMarkerOverlaps(layout));

        Assert.Equal("endpoint-arrow-overlaps", diagnostic.Code);
        Assert.Contains("source->first (source) with source->second (source)", diagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsConnectorsThatCrossUnrelatedNodeInteriors()
    {
        var nodes = new[]
        {
            new LocalFlowchartLayoutNode(new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0), 0, 0, 40, 40, ["Source"], 0),
            new LocalFlowchartLayoutNode(new("blocker", LocalFlowchartNodeShape.Process, "Blocker", 2, 1), 80, 80, 40, 40, ["Blocker"], 1),
            new LocalFlowchartLayoutNode(new("target", LocalFlowchartNodeShape.Process, "Target", 3, 2), 180, 180, 40, 40, ["Target"], 2)
        };
        var edge = new LocalFlowchartLayoutEdge(new("source", "target", null, 4, 0),
            [new(40, 40), new(180, 180)], 0, 0, 0, 0, []);
        var layout = new LocalFlowchartLayout(240, 240, 0, nodes, [edge], LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseConnectorNodeOverlaps(layout));

        Assert.Equal("connector-node-overlaps", diagnostic.Code);
        Assert.Contains("source->target crosses node blocker", diagnostic.Message, StringComparison.Ordinal);
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout with { Diagnostics = [diagnostic] }, output);
        Assert.Contains("Layout diagnostic [connector-node-overlaps]", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("opacity=0;")]
    [InlineData("strokeColor=none;")]
    public void Layout_IgnoresInvisibleConnectorsWhenDiagnosingNodeOverlaps(string hiddenStyle)
    {
        var nodes = new[]
        {
            new LocalFlowchartLayoutNode(new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0), 0, 0, 40, 40, ["Source"], 0),
            new LocalFlowchartLayoutNode(new("blocker", LocalFlowchartNodeShape.Process, "Blocker", 2, 1), 80, 80, 40, 40, ["Blocker"], 1),
            new LocalFlowchartLayoutNode(new("target", LocalFlowchartNodeShape.Process, "Target", 3, 2), 180, 180, 40, 40, ["Target"], 2)
        };
        var edge = new LocalFlowchartLayoutEdge(new("source", "target", null, 4, 0, ImportedStyle: hiddenStyle),
            [new(40, 40), new(180, 180)], 0, 0, 0, 0, []);
        var layout = new LocalFlowchartLayout(240, 240, 0, nodes, [edge], LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseConnectorNodeOverlaps(layout));
    }

    [Fact]
    public void Layout_DoesNotReportConnectorInEmptyTriangleCornerAsNodeOverlap()
    {
        var triangle = new LocalFlowchartLayoutNode(
            new("blocker", LocalFlowchartNodeShape.Triangle, "Blocker", 1, 0), 80, 80, 40, 40, ["Blocker"], 0);
        var edge = new LocalFlowchartLayoutEdge(new("source", "target", null, 2, 0),
            [new(80, 80), new(90, 80)], 0, 0, 0, 0, []);
        var layout = new LocalFlowchartLayout(160, 160, 0, [triangle], [edge], LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseConnectorNodeOverlaps(layout));
    }

    [Fact]
    public void Layout_ReportsImportedRoutingStylesThatPngNormalizes()
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("a", LocalFlowchartNodeShape.Process, "A", 1, 0),
            new LocalFlowchartNode("b", LocalFlowchartNodeShape.Process, "B", 2, 1)
        };
        var normalized = new LocalFlowchartDocument("route-style", "route-style.drawio", nodes,
            [new("a", "b", null, 3, 0, ImportedStyle: "edgeStyle=entityRelationEdgeStyle;endArrow=ERone;")]);

        var layout = LocalFlowchartLayoutEngine.Create(normalized);
        var diagnostic = Assert.Single(layout.Diagnostics!, item => item.Code == "imported-edge-routing-normalized");
        Assert.Contains("entityRelationEdgeStyle", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("BrownPants' orthogonal router was used", diagnostic.Message, StringComparison.Ordinal);
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout, output);
        Assert.Contains("Layout diagnostic [imported-edge-routing-normalized]", output.ToString(), StringComparison.Ordinal);

        var waypointDefined = normalized with
        {
            Edges = [normalized.Edges[0] with { ImportedWaypoints = [new(200, 120)] }]
        };
        Assert.DoesNotContain(LocalFlowchartLayoutEngine.Create(waypointDefined).Diagnostics!,
            item => item.Code == "imported-edge-routing-normalized");
    }

    [Theory]
    [InlineData("opacity=0;")]
    [InlineData("strokeColor=none;")]
    public void Layout_DoesNotWarnAboutRoutingNormalizationForHiddenConnectors(string hiddenStyle)
    {
        var document = new LocalFlowchartDocument("hidden-route-style", "hidden-route-style.drawio",
            [new("a", LocalFlowchartNodeShape.Process, "A", 1, 0),
             new("b", LocalFlowchartNodeShape.Process, "B", 2, 1)],
            [new("a", "b", null, 3, 0,
                ImportedStyle: $"edgeStyle=entityRelationEdgeStyle;{hiddenStyle}")]);

        Assert.DoesNotContain(LocalFlowchartLayoutEngine.Create(document).Diagnostics!,
            item => item.Code == "imported-edge-routing-normalized");
    }

    [Fact]
    public void LayoutDiagnostics_ReportsLowContrastImportedConnectorsUnlessThemeOverridesThem()
    {
        var document = new LocalFlowchartDocument("contrast", "contrast.drawio",
            [new("a", LocalFlowchartNodeShape.Process, "A", 1, 0),
             new("b", LocalFlowchartNodeShape.Process, "B", 2, 1)],
            [new("a", "b", null, 3, 0, ImportedStyle: "strokeColor=#f7f9fc;endArrow=block;")]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var output = new StringWriter();

        LocalFlowchartCommand.WriteLayoutDiagnostics(layout, output, importedBackground: document.ImportedBackground,
            importedDiagram: true);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("a->b", output.ToString(), StringComparison.Ordinal);

        output.GetStringBuilder().Clear();
        Assert.True(ChartThemeCatalog.TryGet("high-contrast", out var highContrast));
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout, output, highContrast);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);

        var inheritedColorDocument = document with
        {
            ImportedBackground = "#65758a",
            Edges = [document.Edges[0] with { ImportedStyle = "endArrow=block;" }]
        };
        output.GetStringBuilder().Clear();
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(inheritedColorDocument), output,
            importedBackground: inheritedColorDocument.ImportedBackground, importedDiagram: true);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", output.ToString(), StringComparison.Ordinal);

        var unstyledImportedDocument = inheritedColorDocument with
        {
            Edges = [document.Edges[0] with { ImportedStyle = null }]
        };
        output.GetStringBuilder().Clear();
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(unstyledImportedDocument), output,
            importedBackground: unstyledImportedDocument.ImportedBackground, importedDiagram: true);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", output.ToString(), StringComparison.Ordinal);

        var invisibleDocument = document with
        {
            Edges = [document.Edges[0] with { ImportedStyle = "strokeColor=#f7f9fc;opacity=0;" }]
        };
        output.GetStringBuilder().Clear();
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(invisibleDocument), output);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);

        var strokeInvisibleDocument = document with
        {
            Edges = [document.Edges[0] with { ImportedStyle = "strokeColor=#f7f9fc;strokeOpacity=0;" }]
        };
        output.GetStringBuilder().Clear();
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(strokeInvisibleDocument), output);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutDiagnostics_AppliesConnectorOpacityBeforeContrastThreshold()
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("a", LocalFlowchartNodeShape.Process, "A", 1, 0),
            new LocalFlowchartNode("b", LocalFlowchartNodeShape.Process, "B", 2, 1)
        };
        var output = new StringWriter();

        foreach (var (opacity, shouldWarn) in new[] { (20, true), (50, false) })
        {
            var document = new LocalFlowchartDocument("contrast-opacity", "contrast-opacity.drawio", nodes,
                [new("a", "b", null, 3, 0, ImportedStyle: $"strokeColor=#000000;opacity={opacity};")],
                ImportedBackground: "#ffffff");
            output.GetStringBuilder().Clear();

            LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(document), output,
                importedBackground: document.ImportedBackground, importedDiagram: true);

            Assert.Equal(shouldWarn, output.ToString().Contains("low-contrast-connector", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void LayoutDiagnostics_ReportsLowContrastArrowheadsAgainstEndpointFills()
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("a", LocalFlowchartNodeShape.Process, "A", 1, 0,
                ImportedStyle: "fillColor=#ff0000;"),
            new LocalFlowchartNode("b", LocalFlowchartNodeShape.Process, "B", 2, 1,
                ImportedStyle: "fillColor=#ff0000;")
        };
        var edge = new LocalFlowchartEdge("a", "b", null, 3, 0,
            ImportedStyle: "strokeColor=#ff0000;");
        var document = new LocalFlowchartDocument("endpoint-contrast", "endpoint-contrast.drawio", nodes, [edge],
            ImportedBackground: "#ffffff");
        var output = new StringWriter();

        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(document), output,
            importedBackground: document.ImportedBackground, importedDiagram: true);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", output.ToString(), StringComparison.Ordinal);

        output.GetStringBuilder().Clear();
        var customMarkerColorDocument = document with
        {
            Edges = [edge with
            {
                ImportedStyle = "strokeColor=#101010;endArrow=block;endFillColor=#ff0000;endStrokeColor=#101010;"
            }]
        };
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(customMarkerColorDocument),
            output, importedBackground: "#ffffff", importedDiagram: true);
        Assert.Contains("Layout diagnostic [low-contrast-connector]", output.ToString(), StringComparison.Ordinal);
        output.GetStringBuilder().Clear();
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(customMarkerColorDocument),
            output, ChartThemeCatalog.Default);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);

        foreach (var openMarker in new[] { "open", "openThin" })
        {
            output.GetStringBuilder().Clear();
            var openMarkerColorDocument = document with
            {
                Edges = [edge with
                {
                    ImportedStyle = $"strokeColor=#101010;endArrow={openMarker};endFillColor=#ff0000;endStrokeColor=#101010;"
                }]
            };
            LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(openMarkerColorDocument), output,
                importedBackground: "#ffffff", importedDiagram: true);
            Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);
        }

        output.GetStringBuilder().Clear();
        var noArrowDocument = document with
        {
            Edges = [edge with { ImportedStyle = "strokeColor=#ff0000;endArrow=none;" }]
        };
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(noArrowDocument), output,
            importedBackground: noArrowDocument.ImportedBackground, importedDiagram: true);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);

        output.GetStringBuilder().Clear();
        var transparentTargetDocument = document with
        {
            Nodes = [nodes[0], nodes[1] with { ImportedStyle = "fillColor=#ff0000;opacity=0;" }]
        };
        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(transparentTargetDocument), output,
            importedBackground: transparentTargetDocument.ImportedBackground, importedDiagram: true);
        Assert.DoesNotContain("low-contrast-connector", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutDiagnostics_ReportsImportedNodeTextAndOutlineContrast()
    {
        var document = new LocalFlowchartDocument("node-contrast", "node-contrast.drawio",
            [new("dark", LocalFlowchartNodeShape.Process, "Dark", 1, 0,
                 ImportedStyle: "fillColor=#000000;strokeColor=#000000;fontColor=#000000;"),
             new("light", LocalFlowchartNodeShape.Process, "Light", 2, 1,
                 ImportedStyle: "fillColor=#ffffff;strokeColor=#000000;fontColor=#ffffff;"),
             new("default-font", LocalFlowchartNodeShape.Process, "Readable", 3, 2,
                 ImportedStyle: "fillColor=#ffffff;strokeColor=#000000;fontColor=none;")],
            [], ImportedBackground: "#ffffff");
        var output = new StringWriter();

        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(document), output,
            importedBackground: document.ImportedBackground, importedDiagram: true);

        Assert.Contains("Layout diagnostic [low-contrast-node-style]", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("2 imported node label(s)", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 imported outline(s)", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("dark ('Dark')", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("light ('Light')", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LayoutDiagnostics_ReportsLowContrastImportedEdgeLabels()
    {
        var document = new LocalFlowchartDocument("edge-label-contrast", "edge-label-contrast.drawio",
            [new("a", LocalFlowchartNodeShape.Process, "A", 1, 0),
                new("b", LocalFlowchartNodeShape.Process, "B", 2, 1),
                new("c", LocalFlowchartNodeShape.Process, "C", 3, 2),
                new("d", LocalFlowchartNodeShape.Process, "D", 4, 3)],
            [new("a", "b", "Low", 5, 0, ImportedStyle: "fontColor=#777777;labelBackgroundColor=#888888;endArrow=none;"),
                new("b", "c", "Default", 6, 1, ImportedStyle: "fontColor=none;labelBackgroundColor=none;endArrow=none;"),
                new("c", "d", "Hidden", 7, 2, ImportedStyle: "fontColor=#ffffff;labelBackgroundColor=#ffffff;opacity=0;endArrow=none;")],
            ImportedBackground: "#ffffff");
        var output = new StringWriter();

        LocalFlowchartCommand.WriteLayoutDiagnostics(LocalFlowchartLayoutEngine.Create(document), output,
            importedBackground: document.ImportedBackground, importedDiagram: true);

        Assert.Contains("Layout diagnostic [low-contrast-edge-label]", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 imported edge label(s)", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("a->b ('Low')", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Renderer_NoneFontColorUsesDefaultTextInkInsteadOfNodeFill()
    {
        var document = new LocalFlowchartDocument("font-none", "font-none.drawio",
            [new("node", LocalFlowchartNodeShape.Process, "Readable", 1, 0,
                ImportedStyle: "fillColor=#ff0000;strokeColor=#000000;fontColor=none;")], []);
        var inherited = LocalFlowchartPngRenderer.Render(document);
        var fillColoredText = LocalFlowchartPngRenderer.Render(document with
        {
            Nodes = [document.Nodes[0] with { ImportedStyle = "fillColor=#ff0000;strokeColor=#000000;fontColor=#ff0000;" }]
        });

        Assert.False(inherited.SequenceEqual(fillColoredText));
    }

    [Fact]
    public void Layout_DiagnosesDecisionBranchesThatAreMissingOrNotDistinguishable()
    {
        var decision = new LocalFlowchartLayoutNode(
            new("check", LocalFlowchartNodeShape.Decision, "Ready?", 1, 0), 100, 80, 220, 100, ["Ready?"], 0);
        var targetA = new LocalFlowchartLayoutNode(
            new("a", LocalFlowchartNodeShape.Process, "A", 2, 1), 40, 240, 140, 80, ["A"], 1);
        var targetB = new LocalFlowchartLayoutNode(
            new("b", LocalFlowchartNodeShape.Process, "B", 3, 2), 240, 240, 140, 80, ["B"], 1);
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("check", "a", "yes", 4, 0), [], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("check", "b", null, 5, 1), [], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(420, 360, 0, [decision, targetA, targetB], edges,
            LocalFlowchartDirection.TopDown);

        var diagnostics = LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(layout);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == "unlabeled-decision-branch");
        var document = new LocalFlowchartDocument("ambiguous", "ambiguous.md",
            [decision.Node, targetA.Node, targetB.Node], edges.Select(edge => edge.Edge).ToArray());
        var generatedLayout = LocalFlowchartLayoutEngine.Create(document);
        Assert.Contains(generatedLayout.Diagnostics ?? [],
            diagnostic => diagnostic.Code == "unlabeled-decision-branch");
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(generatedLayout, output);
        Assert.Contains("Layout diagnostic [unlabeled-decision-branch]", output.ToString(), StringComparison.Ordinal);

        var duplicateLabels = layout with
        {
            Edges = [edges[0] with { Edge = edges[0].Edge with { Label = "yes" } },
                edges[1] with { Edge = edges[1].Edge with { Label = " YES " } },
                edges[0] with { Edge = edges[0].Edge with { Label = "no" } },
                edges[1] with { Edge = edges[1].Edge with { Label = " NO " } }]
        };
        var duplicateDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(duplicateLabels),
            diagnostic => diagnostic.Code == "duplicate-decision-branch-label");
        Assert.Contains("'no'", duplicateDiagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'yes'", duplicateDiagnostic.Message, StringComparison.OrdinalIgnoreCase);

        var manyDuplicateEdges = Enumerable.Range(0, 8).SelectMany(index => new[]
        {
            new LocalFlowchartLayoutEdge(new("check", $"a{index}", $"choice{index}", 6 + index, index * 2), [], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("check", $"b{index}", $"CHOICE{index}", 6 + index, index * 2 + 1), [], 0, 0, 0, 0, [])
        }).ToArray();
        var boundedDuplicateDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(
            layout with { Edges = manyDuplicateEdges }), diagnostic => diagnostic.Code == "duplicate-decision-branch-label");
        Assert.Contains("'choice4'", boundedDuplicateDiagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'choice5'", boundedDuplicateDiagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("3 further repeated occurrence(s)", boundedDuplicateDiagnostic.Message, StringComparison.Ordinal);

        var missingBranches = layout with { Edges = [] };
        var missingBranchDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(missingBranches));
        Assert.Equal("decision-without-branches", missingBranchDiagnostic.Code);
        Assert.Contains("no visible outgoing branch", missingBranchDiagnostic.Message, StringComparison.Ordinal);

        var singleBranch = layout with { Edges = [edges[0] with { Edge = edges[0].Edge with { Label = "yes" } }] };
        var singleBranchDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(singleBranch));
        Assert.Equal("decision-with-single-branch", singleBranchDiagnostic.Code);
        Assert.Contains("only one visible outgoing branch", singleBranchDiagnostic.Message, StringComparison.Ordinal);
        var singleBranchOutput = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(singleBranch with { Diagnostics = [singleBranchDiagnostic] }, singleBranchOutput);
        Assert.Contains("Layout diagnostic [decision-with-single-branch]", singleBranchOutput.ToString(), StringComparison.Ordinal);

        var labeledMultiway = layout with
        {
            Edges = [edges[0], edges[1] with { Edge = edges[1].Edge with { Label = "no" } },
                edges[1] with { Edge = edges[1].Edge with { ToId = "a", Label = "retry" } }]
        };
        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(labeledMultiway));
    }

    [Theory]
    [InlineData("opacity=0;")]
    [InlineData("strokeColor=none;")]
    public void Layout_DoesNotCountInvisibleDecisionBranches(string hiddenStyle)
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("check", LocalFlowchartNodeShape.Decision, "Ready?", 1, 0),
            new LocalFlowchartNode("yes", LocalFlowchartNodeShape.Process, "Continue", 2, 1),
            new LocalFlowchartNode("no", LocalFlowchartNodeShape.Process, "Stop", 3, 2)
        };
        var document = new LocalFlowchartDocument("hidden-decision-branch", "hidden.drawio", nodes,
        [
            new("check", "yes", "yes", 4, 0),
            new("check", "no", "no", 5, 1, ImportedStyle: hiddenStyle)
        ]);

        var diagnostics = LocalFlowchartLayoutEngine.Create(document).Diagnostics ?? [];

        var diagnostic = Assert.Single(diagnostics, item => item.Code == "decision-with-single-branch");
        Assert.Contains("only one visible outgoing branch", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_WarnsWhenImportedConnectorsDisableBothArrowheads()
    {
        var document = new LocalFlowchartDocument("unmarked", "unmarked.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1)],
            [new("source", "target", null, 3, 0, ImportedStyle: "endArrow=none;startArrow=none;")]);

        var layout = LocalFlowchartLayoutEngine.Create(document);
        var diagnostic = Assert.Single(layout.Diagnostics!, item => item.Code == "unmarked-connector-direction");
        Assert.Contains("direction may be unclear", diagnostic.Message, StringComparison.Ordinal);
        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout, output);
        Assert.Contains("Layout diagnostic [unmarked-connector-direction]", output.ToString(), StringComparison.Ordinal);

        var endArrowOnly = document with
        {
            Edges = [document.Edges[0] with { ImportedStyle = "startArrow=none;" }]
        };
        Assert.DoesNotContain(LocalFlowchartLayoutEngine.Create(endArrowOnly).Diagnostics!,
            item => item.Code == "unmarked-connector-direction");
    }

    [Theory]
    [InlineData("endArrow=none;startArrow=none;opacity=0;")]
    [InlineData("endArrow=none;startArrow=none;strokeColor=none;")]
    public void Layout_DoesNotWarnAboutDirectionOnInvisibleUnmarkedConnectors(string style)
    {
        var document = new LocalFlowchartDocument("unmarked", "unmarked.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1)],
            [new("source", "target", null, 3, 0, ImportedStyle: style)]);

        Assert.DoesNotContain(LocalFlowchartLayoutEngine.Create(document).Diagnostics!,
            item => item.Code == "unmarked-connector-direction");
    }

    [Fact]
    public void LayoutDiagnostics_DoesNotWarnAboutHiddenUnmarkedConnectorWhenThemeIsApplied()
    {
        var document = new LocalFlowchartDocument("unmarked", "unmarked.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1)],
            [new("source", "target", null, 3, 0,
                ImportedStyle: "endArrow=none;startArrow=none;strokeColor=none;")]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        Assert.DoesNotContain(layout.Diagnostics!, item => item.Code == "unmarked-connector-direction");

        var output = new StringWriter();
        LocalFlowchartCommand.WriteLayoutDiagnostics(layout, output, ChartThemeCatalog.Default);

        Assert.DoesNotContain("unmarked-connector-direction", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("endArrow=None;startArrow=NONE;")]
    [InlineData("endArrow=NONE;")]
    public void Layout_WarnsWhenImportedArrowheadNoneValueUsesDifferentCasing(string style)
    {
        var document = new LocalFlowchartDocument("unmarked", "unmarked.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1)],
            [new("source", "target", null, 3, 0, ImportedStyle: style)]);

        Assert.Contains(LocalFlowchartLayoutEngine.Create(document).Diagnostics!,
            item => item.Code == "unmarked-connector-direction");
    }

    [Fact]
    public void Layout_DecisionBranchDiagnosticsIndexLargeSparseGraphsOnce()
    {
        const int decisionCount = 5_000;
        var nodes = new List<LocalFlowchartLayoutNode>(decisionCount * 3);
        var edges = new List<LocalFlowchartLayoutEdge>(decisionCount * 2);
        for (var index = 0; index < decisionCount; index++)
        {
            var decisionId = $"d{index}";
            var firstTarget = $"a{index}";
            var secondTarget = $"b{index}";
            nodes.Add(new(new(decisionId, LocalFlowchartNodeShape.Decision, "Check?", index + 1, index),
                0, 0, 100, 60, ["Check?"], 0));
            nodes.Add(new(new(firstTarget, LocalFlowchartNodeShape.Process, "Yes path", 0, nodes.Count),
                0, 0, 100, 60, ["Yes path"], 1));
            nodes.Add(new(new(secondTarget, LocalFlowchartNodeShape.Process, "No path", 0, nodes.Count),
                0, 0, 100, 60, ["No path"], 1));
            edges.Add(new(new(decisionId, firstTarget, "yes", index + 1, edges.Count), [], 0, 0, 0, 0, []));
            edges.Add(new(new(decisionId, secondTarget, "no", index + 1, edges.Count), [], 0, 0, 0, 0, []));
        }
        var layout = new LocalFlowchartLayout(1, 1, 0, nodes, edges, LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseDecisionBranches(layout));
    }

    [Fact]
    public void Layout_ReportsDiagonalCrossingsButIgnoresEndpointTouches()
    {
        var crossingEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0),
                [new(0, 0), new(100, 100)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(0, 100), new(100, 0)], 0, 0, 0, 0, [])
        };
        var crossingLayout = new LocalFlowchartLayout(120, 120, 0, [], crossingEdges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(crossingLayout));

        Assert.Contains("a->b with c->d at canvas (50, 50)", diagnostic.Message, StringComparison.Ordinal);

        var touchingEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0),
                [new(0, 0), new(50, 50)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(50, 50), new(100, 0)], 0, 0, 0, 0, [])
        };
        var touchingLayout = new LocalFlowchartLayout(120, 120, 0, [], touchingEdges, LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseCrossings(touchingLayout));

        var largeEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("left", "right", null, 1, 0),
                [new(-1_900_000_000, -1_900_000_000), new(1_900_000_000, 1_900_000_000)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("top", "bottom", null, 2, 1),
                [new(-1_900_000_000, 1_900_000_000), new(1_900_000_000, -1_900_000_000)], 0, 0, 0, 0, [])
        };
        var largeLayout = new LocalFlowchartLayout(100, 100, 0, [], largeEdges, LocalFlowchartDirection.TopDown);

        var largeDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(largeLayout));

        Assert.Contains("at canvas (0, 0)", largeDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsCollinearConnectorOverlapsButIgnoresPointTouches()
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("a", "b", null, 1, 0),
                [new(10, 20), new(110, 20)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("c", "d", null, 2, 1),
                [new(60, 20), new(140, 20)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(160, 80, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Equal("connector-overlaps", diagnostic.Code);
        Assert.Contains("share a positive-length route segment", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("a->b with c->d at canvas (85, 20)", diagnostic.Message, StringComparison.Ordinal);

        var crossingAndOverlapEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("left", "bottom", null, 1, 0),
                [new(0, 0), new(100, 0), new(100, 100)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("upper", "right", null, 2, 1),
                [new(50, 0), new(150, 0), new(150, 50), new(80, 50)], 0, 0, 0, 0, [])
        };
        var crossingAndOverlapLayout = new LocalFlowchartLayout(180, 120, 0, [], crossingAndOverlapEdges,
            LocalFlowchartDirection.TopDown);

        Assert.Equal(["connector-crossings", "connector-overlaps"],
            LocalFlowchartLayoutEngine.DiagnoseCrossings(crossingAndOverlapLayout).Select(item => item.Code));

        var diagonalEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("wide", "end", null, 1, 0),
                [new(-1_900_000_000, -1_900_000_000), new(1_900_000_000, 1_900_000_000)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("narrow", "end2", null, 2, 1),
                [new(-1_000_000_000, -1_000_000_000), new(1_000_000_000, 1_000_000_000)], 0, 0, 0, 0, [])
        };
        var diagonalLayout = new LocalFlowchartLayout(100, 100, 0, [], diagonalEdges, LocalFlowchartDirection.TopDown);

        var diagonalDiagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(diagonalLayout));

        Assert.Equal("connector-overlaps", diagonalDiagnostic.Code);
        Assert.Contains("wide->end with narrow->end2 at canvas (0, 0)", diagonalDiagnostic.Message, StringComparison.Ordinal);

        var touchingEdges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("left", "middle", null, 1, 0),
                [new(10, 20), new(60, 20)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("middle", "right", null, 2, 1),
                [new(60, 20), new(110, 20)], 0, 0, 0, 0, [])
        };
        var touchingLayout = new LocalFlowchartLayout(120, 80, 0, [], touchingEdges, LocalFlowchartDirection.TopDown);

        Assert.Empty(LocalFlowchartLayoutEngine.DiagnoseCrossings(touchingLayout));
    }

    [Fact]
    public void Layout_ReportsCrossingsBetweenEdgesThatShareASource()
    {
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("source", "lower", null, 1, 0),
                [new(0, 0), new(100, 0), new(100, 100)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new LocalFlowchartEdge("source", "right", null, 2, 1),
                [new(0, 0), new(50, 0), new(50, 50), new(150, 50)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(180, 120, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Contains("source->lower with source->right at canvas (100, 50)", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsWhenCrossingAnalysisExceedsItsBound()
    {
        var edges = Enumerable.Range(0, LocalFlowchartLayoutEngine.MaximumCrossingAnalysisEdges + 1)
            .Select(index => new LocalFlowchartLayoutEdge(new LocalFlowchartEdge($"a{index}", $"b{index}", null, index + 1, index),
                [new(0, index), new(1, index)], 0, 0, 0, 0, []))
            .ToArray();
        var layout = new LocalFlowchartLayout(100, edges.Length + 10, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Equal("crossing-analysis-limit", diagnostic.Code);
        Assert.Contains("20,000 edges", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("crossing and overlap analysis was skipped", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsWhenSegmentPairAnalysisExceedsItsBound()
    {
        var route = Enumerable.Range(0, 20)
            .Select(index => new LocalFlowchartLayoutPoint(index % 2 == 0 ? 0 : 100, index))
            .ToArray();
        var edges = Enumerable.Range(0, 100)
            .Select(index => new LocalFlowchartLayoutEdge(
                new LocalFlowchartEdge($"source{index}", $"target{index}", null, index + 1, index),
                route, 0, 0, 0, 0, []))
            .ToArray();
        var layout = new LocalFlowchartLayout(120, 40, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Equal("crossing-analysis-limit", diagnostic.Code);
        Assert.Contains("2,000,000 segment-pair checks", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ReportsWhenLargeEdgeIndexQueriesExceedTheirBound()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(0, 0), new LocalFlowchartLayoutPoint(100_000, 100_000) };
        var edges = Enumerable.Range(0, 1_500)
            .Select(index => new LocalFlowchartLayoutEdge(
                new LocalFlowchartEdge($"source{index}", $"target{index}", null, index + 1, index),
                route, 0, 0, 0, 0, []))
            .ToArray();
        var layout = new LocalFlowchartLayout(100_100, 100_100, 0, [], edges, LocalFlowchartDirection.TopDown);

        var diagnostic = Assert.Single(LocalFlowchartLayoutEngine.DiagnoseCrossings(layout));

        Assert.Equal("crossing-analysis-limit", diagnostic.Code);
        Assert.Contains("2,000,000 spatial-index edge-query operations", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AccumulatesAutomaticPlacementExtentsWithoutIntOverflow()
    {
        var extent = LocalFlowchartLayoutEngine.ComputeLinearExtent(Enumerable.Repeat(2_608, 1_000_000), 56);

        Assert.Equal(2_663_999_944L, extent);
        Assert.True(extent > LocalFlowchartLayoutEngine.MaximumLogicalDimension);
    }

    [Fact]
    public void Layout_RejectsLaneMarginsThatExceedCanvasLimitWithoutIntOverflow()
    {
        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartLayoutEngine.ComputeLaneMargin(48, int.MaxValue, "many-edges.md"));

        Assert.Contains("calculated canvas dimensions exceed", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_MidpointDoesNotOverflowForLargeImportedCoordinates()
    {
        Assert.Equal(1_500_000_000, LocalFlowchartLayoutEngine.Midpoint(1_400_000_000, 1_600_000_000));
        Assert.Equal(-1_500_000_000, LocalFlowchartLayoutEngine.Midpoint(-1_600_000_000, -1_400_000_000));
        Assert.Equal(7_730_941_128L, LocalFlowchartLayoutEngine.ManhattanLength(
            new(1_932_735_282, 1_932_735_282), new(-1_932_735_282, -1_932_735_282)));
    }

    [Fact]
    public void Layout_TerminalRouteMidpointsHandleSignedCoordinateSpans()
    {
        var vertical = LocalFlowchartLayoutEngine.FindDirectTerminalRoute(
            new(1_900_000_000, -1_900_000_000), new(1_900_000_000, 1_900_000_000), [], [], "source", "target", vertical: true);
        var horizontal = LocalFlowchartLayoutEngine.FindDirectTerminalRoute(
            new(-1_900_000_000, 1_900_000_000), new(1_900_000_000, 1_900_000_000), [], [], "source", "target", vertical: false);

        Assert.NotNull(vertical);
        Assert.NotNull(horizontal);
        Assert.Equal(0, vertical![1].Y);
        Assert.Equal(0, vertical[2].Y);
        Assert.Equal(0, horizontal![1].X);
        Assert.Equal(0, horizontal[2].X);
    }

    [Fact]
    public void Layout_ComputesAdjacentRouteChannelsAcrossSignedCoordinateSpans()
    {
        var verticalDocument = new LocalFlowchartDocument("wide-vertical", "wide-vertical.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(100, -1_900_000_000, 200, 100)),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(400, 1_900_000_000, 200, 100))],
            [new("source", "target", null, 3, 0)]);
        var horizontalDocument = new LocalFlowchartDocument("wide-horizontal", "wide-horizontal.drawio",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(-1_900_000_000, 100, 200, 100)),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(1_900_000_000, 400, 200, 100))],
            [new("source", "target", null, 3, 0)]);

        var vertical = LocalFlowchartLayoutEngine.Create(verticalDocument);
        var horizontal = LocalFlowchartLayoutEngine.Create(horizontalDocument,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));

        Assert.Equal(50, vertical.Edges.Single().Route[1].Y);
        Assert.Equal(100, horizontal.Edges.Single().Route[1].X);
    }

    [Fact]
    public void Layout_DiagonalImportedRoutesAreCheckedAgainstShapeAndLabelBounds()
    {
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsRectangle(new(0, 0), new(100, 100), 45, 45, 55, 55));
        Assert.False(LocalFlowchartLayoutEngine.SegmentIntersectsRectangle(new(0, 0), new(100, 100), 10, 80, 20, 90));
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsRectangle(new(100, 0), new(0, 100), 45, 45, 55, 55));
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsRectangle(new(-20, 50), new(10, 50), 0, 40, 10, 60));
    }

    [Fact]
    public void Layout_WrapsLongNodeAndEdgeLabelsAndKeepsTheirBoundsClear()
    {
        var longNodeLabel = "A long service responsibility that must remain readable and complete across multiple wrapped lines";
        var nodes = new[]
        {
            new LocalFlowchartNode("source", LocalFlowchartNodeShape.Start, "Request received", 1, 0),
            new LocalFlowchartNode("approve", LocalFlowchartNodeShape.Decision, longNodeLabel, 2, 1),
            new LocalFlowchartNode("reject", LocalFlowchartNodeShape.Process, "Reject request", 3, 2),
            new LocalFlowchartNode("accept", LocalFlowchartNodeShape.End, "Approve request", 4, 3)
        };
        var edges = new[]
        {
            new LocalFlowchartEdge("source", "approve", "Check ownership, permissions, and policy before approval", 5, 0),
            new LocalFlowchartEdge("approve", "reject", "Policy failed; record the reason and notify the request owner", 6, 1),
            new LocalFlowchartEdge("approve", "accept", "All required checks passed; grant the smallest required access", 7, 2)
        };
        var document = new LocalFlowchartDocument("label-stress", "labels.md", nodes, edges);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        AssertNodeBoundsDoNotOverlap(layout);
        Assert.All(layout.Nodes, node =>
        {
            Assert.True(node.LabelLines.Max(line => line.Length) * 16 <= node.Width - 24);
            Assert.True(node.LabelLines.Count * 20 <= node.Height - 16);
        });
        Assert.Contains(layout.Nodes.Single(node => node.Node.Id == "approve").LabelLines, line => line.Length < longNodeLabel.Length);
        Assert.All(layout.Edges.Where(edge => edge.Edge.Label is not null), edge => Assert.True(edge.LabelLines.Count > 1));
        AssertEdgeLabelBoundsDoNotOverlap(layout);
    }

    [Fact]
    public void Layout_RejectsImportedGeometryThatCannotFitItsFullLabel()
    {
        var node = new LocalFlowchartNode("n", LocalFlowchartNodeShape.Process, "A label that cannot fit", 12, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(20, 20, 60, 40));
        var document = new LocalFlowchartDocument("unfit", "source.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its shape", exception.Message, StringComparison.Ordinal);
        Assert.Contains("source.drawio:12", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_RejectsImportedDecisionLabelThatOnlyFitsItsBoundingRectangle()
    {
        var node = new LocalFlowchartNode("decision", LocalFlowchartNodeShape.Decision, "ABCDEF", 7, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60));
        var document = new LocalFlowchartDocument("diamond-label", "decision.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its decision shape", exception.Message, StringComparison.Ordinal);
        Assert.Contains("decision.drawio:7", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AcceptsImportedDecisionLabelThatFitsTheDiamondInterior()
    {
        var node = new LocalFlowchartNode("decision", LocalFlowchartNodeShape.Decision, "ABCDEF", 7, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 160, 100));
        var document = new LocalFlowchartDocument("diamond-label", "decision.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCDEF", layout.Nodes.Single().Node.Label);
    }

    [Fact]
    public void Layout_RejectsImportedInputOutputLabelThatOnlyFitsItsBoundingRectangle()
    {
        var node = new LocalFlowchartNode("data", LocalFlowchartNodeShape.InputOutput, "ABCDEF", 9, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60));
        var document = new LocalFlowchartDocument("parallelogram-label", "data.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its input/output shape", exception.Message, StringComparison.Ordinal);
        Assert.Contains("data.drawio:9", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AcceptsImportedInputOutputLabelThatFitsTheParallelogramInterior()
    {
        var node = new LocalFlowchartNode("data", LocalFlowchartNodeShape.InputOutput, "ABCD", 9, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60));
        var document = new LocalFlowchartDocument("parallelogram-label", "data.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCD", layout.Nodes.Single().Node.Label);
    }

    [Fact]
    public void Layout_RejectsImportedTerminalLabelThatOnlyFitsItsBoundingRectangle()
    {
        var node = new LocalFlowchartNode("start", LocalFlowchartNodeShape.Start, "ABCD\nEFGH", 11, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 100, 60));
        var document = new LocalFlowchartDocument("ellipse-label", "start.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its terminal shape", exception.Message, StringComparison.Ordinal);
        Assert.Contains("start.drawio:11", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AcceptsImportedTerminalLabelThatFitsTheEllipseInterior()
    {
        var node = new LocalFlowchartNode("end", LocalFlowchartNodeShape.End, "ABCD", 11, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 100, 60));
        var document = new LocalFlowchartDocument("ellipse-label", "end.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCD", layout.Nodes.Single().Node.Label);
    }

    [Fact]
    public void Layout_RejectsImportedCloudLabelPanelThatExceedsCloudSilhouette()
    {
        var node = new LocalFlowchartNode("cloud", LocalFlowchartNodeShape.Cloud, "ABCD", 13, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60));
        var document = new LocalFlowchartDocument("cloud-label", "cloud.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("cannot fit inside its cloud shape", exception.Message, StringComparison.Ordinal);
        Assert.Contains("cloud.drawio:13", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_AcceptsImportedCloudLabelPanelWithinNodeBounds()
    {
        var node = new LocalFlowchartNode("cloud", LocalFlowchartNodeShape.Cloud, "ABCD", 13, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 240, 108));
        var document = new LocalFlowchartDocument("cloud-label", "cloud.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCD", layout.Nodes.Single().Node.Label);
    }

    [Fact]
    public void Layout_AcceptsImportedProcessLabelAfterApplyingBorderInset()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "ABCD", 15, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60),
            ImportedStyle: "rounded=0;align=left;spacing=0;");
        var document = new LocalFlowchartDocument("process-label", "process.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCD", Assert.Single(layout.Nodes).Node.Label);
    }

    [Fact]
    public void Layout_AcceptsImportedProcessLabelInsideRoundedBorder()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "ABCD", 15, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60),
            ImportedStyle: "rounded=1;align=left;spacing=8;");
        var document = new LocalFlowchartDocument("process-label", "process.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal("ABCD", layout.Nodes.Single().Node.Label);
    }

    [Fact]
    public void Layout_RejectsEdgeLabelWhenImportedRouteIsEntirelyOutsideCanvas()
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("source", LocalFlowchartNodeShape.Process, "Source", 1, 0,
                ImportedGeometry: new LocalFlowchartImportedGeometry(100, 100, 200, 100)),
            new LocalFlowchartNode("target", LocalFlowchartNodeShape.Process, "Target", 2, 1,
                ImportedGeometry: new LocalFlowchartImportedGeometry(500, 500, 200, 100))
        };
        var edge = new LocalFlowchartEdge("source", "target", "label", 3, 0,
            ImportedWaypoints: [new(100, int.MinValue), new(2_000, int.MinValue)]);
        var document = new LocalFlowchartDocument("minimum-waypoint-label", "minimum.drawio", nodes, [edge]);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("edge label 'label' cannot fit", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_RejectsLabelBoundsThatWouldOverflowSignedCoordinates()
    {
        Assert.False(LocalFlowchartLayoutEngine.TryGetLabelBounds(int.MinValue, int.MinValue, 46, 40,
            out _, out _, out _, out _));
        Assert.False(LocalFlowchartLayoutEngine.TryGetLabelBounds(int.MaxValue, int.MaxValue, 46, 40,
            out _, out _, out _, out _));
        Assert.True(LocalFlowchartLayoutEngine.TryGetLabelBounds(100, 100, 46, 40,
            out var left, out var top, out var right, out var bottom));
        Assert.Equal((77, 80, 123, 120), (left, top, right, bottom));
    }

    [Fact]
    public void Layout_RejectsImportedNodeExtentThatExceedsCanvasLimitWithoutOverflow()
    {
        var node = new LocalFlowchartNode("n", LocalFlowchartNodeShape.Process, "Node", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(1_900_000_000, 0, 1_900_000_000, 100));
        var document = new LocalFlowchartDocument("oversized-extent", "large.drawio", [node], []);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(document));

        Assert.Contains("calculated canvas dimensions exceed", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_ComputesSelfLoopAnchorForWideImportedNodeWithoutOverflow()
    {
        var wide = new LocalFlowchartNode("wide", LocalFlowchartNodeShape.Process, "Wide", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(-1_900_000_000, 0, 1_900_000_000, 100));
        var visible = new LocalFlowchartNode("visible", LocalFlowchartNodeShape.Process, "Visible", 2, 1,
            ImportedGeometry: new LocalFlowchartImportedGeometry(100, 200, 200, 100));
        var document = new LocalFlowchartDocument("wide-loop", "wide-loop.drawio", [wide, visible],
            [new("wide", "wide", null, 3, 0)]);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal(-475_000_000, layout.Edges.Single().Route[0].X);
    }

    [Fact]
    public void Diagram_DetailsStayInEditableTooltipsWithoutCrowdingVisibleLabels()
    {
        const string withDetails = """
            ```brownpants-flow
            flowchart details
            node entry start "Request received" details "The old adapter validates the request before the workflow begins."
            node finish end "Complete"
            edge entry -> finish label "accepted" details "The request passed the legacy policy and persistence checks."
            ```
            """;
        const string withoutDetails = """
            ```brownpants-flow
            flowchart details
            node entry start "Request received"
            node finish end "Complete"
            edge entry -> finish label "accepted"
            ```
            """;
        var detailedDocument = LocalFlowchartParser.Parse(withDetails, "details.md");
        var plainDocument = LocalFlowchartParser.Parse(withoutDetails, "plain.md");

        var detailedLayout = LocalFlowchartLayoutEngine.Create(detailedDocument);
        var plainLayout = LocalFlowchartLayoutEngine.Create(plainDocument);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(LocalFlowchartDrawioWriter.Write(detailedDocument)));

        Assert.Equal((plainLayout.Width, plainLayout.Height), (detailedLayout.Width, detailedLayout.Height));
        Assert.Contains("The old adapter validates", xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("value") == "Request received").Attribute("tooltip")?.Value);
        Assert.Contains("The request passed", xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("value") == "accepted").Attribute("tooltip")?.Value);
    }

    [Fact]
    public void DrawioWriter_StreamsTheSameDeterministicXmlAndLeavesDestinationOpen()
    {
        var document = new LocalFlowchartDocument("stream-check", "flow.md",
            [new LocalFlowchartNode("start", LocalFlowchartNodeShape.Start, "Start", 1, 0),
             new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "Process", 2, 1),
             new LocalFlowchartNode("finish", LocalFlowchartNodeShape.End, "Finish", 3, 2)],
            [new LocalFlowchartEdge("start", "process", null, 4, 0),
             new LocalFlowchartEdge("process", "finish", null, 5, 1)]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        using var destination = new MemoryStream();

        LocalFlowchartDrawioWriter.Write(document, layout, destination);

        Assert.True(destination.CanWrite);
        Assert.Equal(LocalFlowchartDrawioWriter.Write(document), destination.ToArray());
        var root = XDocument.Parse(Encoding.UTF8.GetString(destination.ToArray())).Descendants("root").Single();
        var processStyle = (string?)root.Elements("mxCell").Single(cell => (string?)cell.Attribute("value") == "Process")
            .Attribute("style");
        Assert.Contains("rounded=1;", processStyle, StringComparison.Ordinal);
        Assert.Contains("shadow=1;", processStyle, StringComparison.Ordinal);
        var processNode = layout.Nodes.Single(node => node.Node.Label == "Process");
        var arcSize = double.Parse(ExtractStyle(processStyle, "arcSize")!, CultureInfo.InvariantCulture);
        Assert.Equal(14, (int)Math.Round(Math.Min(processNode.Width, processNode.Height) * arcSize / 100));
        Assert.Contains("shadow=1;", (string?)root.Elements("mxCell")
            .Single(cell => (string?)cell.Attribute("value") == "Start").Attribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioWriter_PreservesComputedReturnRoutesInEditableXml()
    {
        const string source = """
            ```brownpants-flow
            flowchart routes
            node start start "Start"
            node review process "Review"
            node finish end "Finish"
            edge start -> review
            edge review -> finish
            edge finish -> start label "retry"
            ```
            """;
        var document = LocalFlowchartParser.Parse(source, "routes.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var routedEdge = layout.Edges.Single(edge => edge.Edge.FromId == "finish");
        var expected = routedEdge.Route.Skip(1).SkipLast(1)
            .Select(point => ((string?)point.X.ToString(CultureInfo.InvariantCulture), (string?)point.Y.ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        Assert.NotEmpty(expected);

        using var firstOutput = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, firstOutput);
        using var output = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, output);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        var edgeCell = xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == $"e{routedEdge.Edge.Order + 1}");
        var actual = edgeCell.Element("mxGeometry")!.Elements("Array").Elements("mxPoint")
            .Select(point => ((string?)point.Attribute("x"), (string?)point.Attribute("y"))).ToArray();

        Assert.Equal(expected, actual);
        Assert.Equal(firstOutput.ToArray(), output.ToArray());
        var targetNode = document.Nodes.Single(node => node.Id == routedEdge.Edge.ToId);
        Assert.Equal($"n{targetNode.Order + 1}", (string?)edgeCell.Attribute("target"));
    }

    [Fact]
    public void Parser_ReportsActionableLimitsForVisibleLabelsAndTooltipDetails()
    {
        var longLabel = $"```brownpants-flow\nflowchart limits\nnode item process \"{new string('x', 81)}\"\n```";
        var longDetails = $"```brownpants-flow\nflowchart limits\nnode item process \"Short\" details \"{new string('x', 1001)}\"\n```";

        var labelError = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartParser.Parse(longLabel, "labels.md"));
        var detailsError = Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartParser.Parse(longDetails, "details.md"));

        Assert.Contains("at most 80 characters", labelError.Message, StringComparison.Ordinal);
        Assert.Contains("at most 1000 characters", detailsError.Message, StringComparison.Ordinal);

        var acceptedEmojiDetails = string.Concat(Enumerable.Repeat("🚀", LocalFlowchartParser.MaximumDetailsLength));
        var acceptedUnicode = $"~~~brownpants-flow\nflowchart unicodeDetails\nnode item process \"Short\" details \"{acceptedEmojiDetails}\"\n~~~";
        var parsed = LocalFlowchartParser.Parse(acceptedUnicode, "unicode-details.md");
        Assert.Equal(acceptedEmojiDetails, parsed.Nodes.Single().Details);

        var rejectedEmojiDetails = string.Concat(Enumerable.Repeat("🚀", LocalFlowchartParser.MaximumDetailsLength + 1));
        var rejectedUnicode = $"~~~brownpants-flow\nflowchart unicodeDetails\nnode item process \"Short\" details \"{rejectedEmojiDetails}\"\n~~~";
        var unicodeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartParser.Parse(rejectedUnicode, "unicode-details.md"));
        Assert.Contains("at most 1000 characters", unicodeError.Message, StringComparison.Ordinal);

        var malformedUnicode = new string('\ud800', 1);
        var malformedLabel = $"~~~brownpants-flow\nflowchart invalidUnicode\nnode item process \"{malformedUnicode}\"\n~~~";
        var malformedDetails = $"~~~brownpants-flow\nflowchart invalidUnicode\nnode item process \"Short\" details \"{malformedUnicode}\"\n~~~";
        var malformedLabelError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartParser.Parse(malformedLabel, "malformed-label.md"));
        var malformedDetailsError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartParser.Parse(malformedDetails, "malformed-details.md"));
        Assert.Contains("valid Unicode scalar values", malformedLabelError.Message, StringComparison.Ordinal);
        Assert.Contains("valid Unicode scalar values", malformedDetailsError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_RendersLongLabelsWithMatchingXmlAndReservedEdgeBounds()
    {
        const string source = """
            ```brownpants-flow
            flowchart review
            node start start "Request received"
            node check decision "Verify ownership and required access policy"
            node done end "Complete"
            edge start -> check label "Inspect the current owner and requested permissions"
            edge check -> done label "All checks passed; record the approval"
            ```
            """;
        Write("docs/long-labels.md", source);

        var result = Run("docs/long-labels.md", "out/long-labels.png");

        Assert.Equal(0, result.ExitCode);
        var png = File.ReadAllBytes(Path.Combine(_root, "out", "long-labels.png"));
        var xml = XDocument.Load(Path.Combine(_root, "out", "long-labels.drawio"));
        var document = LocalFlowchartParser.Parse(source, "docs/long-labels.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        Assert.Equal((uint)layout.Width, ReadBigEndian(png, 16));
        Assert.Equal((uint)layout.Height, ReadBigEndian(png, 20));
        Assert.Contains(xml.Descendants("mxCell"), cell => (string?)cell.Attribute("value") == "Inspect the current owner and requested permissions");
        Assert.Contains(xml.Descendants("mxCell"), cell => (string?)cell.Attribute("value") == "All checks passed; record the approval");
        AssertEdgeLabelBoundsDoNotOverlap(layout);
    }

    [Fact]
    public void Diagram_DirectionAndProfileOptionsAreExplicitAndExplainTheResult()
    {
        Write("docs/flow.md", Fixture);
        var result = Run("docs/flow.md", "out/flow.png", "--direction", "left-to-right", "--profile", "software");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("This chart shows 4 workflow steps and 4 connections.", result.Output);
        Assert.Contains("not observed runtime behavior", result.Output);
        var png = File.ReadAllBytes(Path.Combine(_root, "out", "flow.png"));
        var document = LocalFlowchartParser.Parse(Fixture, "docs/flow.md");
        var expectedLayout = LocalFlowchartLayoutEngine.Create(document,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        Assert.Equal((uint)expectedLayout.Width, ReadBigEndian(png, 16));
        Assert.Equal((uint)expectedLayout.Height, ReadBigEndian(png, 20));
        var xml = XDocument.Load(Path.Combine(_root, "out", "flow.drawio"));
        var reviewCell = xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("value") == "Approved?");
        var reviewGeometry = reviewCell.Element("mxGeometry")!;
        Assert.Equal(expectedLayout.Node("review").X.ToString(), (string?)reviewGeometry.Attribute("x"));
        Assert.Equal(expectedLayout.Node("review").Y.ToString(), (string?)reviewGeometry.Attribute("y"));
        Assert.Equal(2, Run("docs/flow.md", "out/bad.png", "--profile", "unknown").ExitCode);
    }

    [Fact]
    public void Diagram_HelpDocumentsQuotedTextEscapes()
    {
        using var output = new StringWriter();

        LocalFlowchartCommand.WriteHelp(output);

        Assert.Contains(@"use \n for line breaks, \"" for quotation marks, and \\ for literal backslashes", output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void CallerChart_RequiresSemanticOptInAndWritesLocalPngWithEditableSource()
    {
        Write("Demo.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write("src/Core.cs", "namespace Demo; public class Core { public void Save() { } }");
        Write("src/Service.cs", "namespace Demo; public class Service { public void Run(Core core) { core.Save(); } }");
        Write("tests/CoreTests.cs", "namespace Demo; public class CoreTests { public void Saves(Core core, Service service) { service.Run(core); } }");
        var args = new[] { "chart", "callers", _root, "--source", "src/Core.cs", "--method", "global::Demo.Core.Save()", "--output", "out/callers.png" };

        var optInError = new StringWriter();
        Assert.Equal(2, Program.Run(args, TextWriter.Null, optInError));
        Assert.Contains("explicit --semantic", optInError.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "callers.png")));

        var output = new StringWriter();
        var error = new StringWriter();
        var result = Program.Run(args.Append("--semantic").ToArray(), output, error);

        Assert.True(result == 0, error.ToString());
        Assert.Contains("1 direct and 1 transitive callers", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("test-path candidate", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_root, "out", "callers.png")));
        var xml = XDocument.Load(Path.Combine(_root, "out", "callers.drawio"));
        Assert.Contains(xml.Descendants().Attributes().Select(attribute => attribute.Value), value =>
            value.Contains("Test candidate:", StringComparison.Ordinal));
        Assert.Contains(xml.Descendants().Attributes("tooltip").Select(attribute => attribute.Value), value =>
            value.Contains("Source: src/Service.cs:1", StringComparison.Ordinal)
            && value.Contains("Target: global::Demo.Core.Save()", StringComparison.Ordinal));
    }

    [Fact]
    public void CallerChart_DistinguishesCallSitesOnTheSameSourceLineByColumn()
    {
        Write("Demo.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write("src/Core.cs", "namespace Demo; public class Core { public void Save() { } }");
        // Keep the long Unicode path while staying below 255 UTF-8 bytes per component.
        var segment = string.Concat(Enumerable.Repeat("😀", 45));
        var longSourcePath = $"src/{segment}/{segment}.cs";
        Write(longSourcePath, "namespace Demo; public class Service { public void Run(Core core) { core.Save(); core.Save(); } }");
        var output = new StringWriter();
        var error = new StringWriter();

        var result = Program.Run(["chart", "callers", _root, "--source", "src/Core.cs", "--method",
            "global::Demo.Core.Save()", "--semantic", "--output", "out/callers.png"], output, error);

        Assert.True(result == 0, error.ToString());
        var xml = XDocument.Load(Path.Combine(_root, "out", "callers.drawio"));
        var callSites = xml.Descendants("mxCell").Where(cell => ((string?)cell.Attribute("value"))?.StartsWith("Call site:", StringComparison.Ordinal) == true)
            .Select(cell => (string)cell.Attribute("value")!).ToArray();
        Assert.Equal(2, callSites.Length);
        Assert.Equal(2, callSites.Distinct(StringComparer.Ordinal).Count());
        Assert.All(callSites, label => Assert.Contains(":1:", label, StringComparison.Ordinal));
        Assert.All(callSites, label => Assert.InRange(label.Length, 1, LocalFlowchartParser.MaximumLabelLength));
        Assert.All(callSites, label => Assert.DoesNotContain("\uFFFD", label, StringComparison.Ordinal));
        var callSiteTooltips = xml.Descendants("mxCell")
            .Where(cell => ((string?)cell.Attribute("value"))?.StartsWith("Call site:", StringComparison.Ordinal) == true)
            .Select(cell => (string?)cell.Attribute("tooltip"))
            .Where(tooltip => tooltip?.Contains(longSourcePath, StringComparison.Ordinal) == true)
            .Select(tooltip => tooltip!).ToArray();
        Assert.Equal(2, callSiteTooltips.Length);
        Assert.Equal(2, callSiteTooltips.Distinct(StringComparer.Ordinal).Count());
        Assert.All(callSiteTooltips, tooltip => Assert.Contains(":1:", tooltip, StringComparison.Ordinal));
    }

    [Fact]
    public void Diagram_InputOutputAndParallelEdgesAreRetained()
    {
        const string source = """
            ```brownpants-flow
            flowchart symbols
            node begin start "Begin"
            node input input-output "Read input"
            node finish end "Done"
            edge begin -> input label "file"
            edge begin -> input label "message"
            edge input -> finish
            ```
            """;
        var document = LocalFlowchartParser.Parse(source, "symbols.md");
        Assert.Equal(LocalFlowchartNodeShape.InputOutput, document.Nodes[1].Shape);
        Assert.Equal(3, document.Edges.Count);
        Assert.Equal(3, LocalFlowchartLayoutEngine.Create(document).Edges.Count);
    }

    [Fact]
    public void Diagram_NonAsciiLabelsRenderSafelyAndRemainExactInEditableXml()
    {
        const string source = "```brownpants-flow\nflowchart unicode\nnode start start \"Review Ω\"\nnode done end \"Готово\"\nedge start -> done label \"café\"\n```";
        Write("docs/unicode.md", source);

        var result = Run("docs/unicode.md", "out/unicode.png");

        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("mxfile", XDocument.Load(Path.Combine(_root, "out", "unicode.drawio")).Root!.Name.LocalName);
        var xml = File.ReadAllText(Path.Combine(_root, "out", "unicode.drawio"));
        Assert.Contains("Review Ω", xml, StringComparison.Ordinal);
        Assert.Contains("Готово", xml, StringComparison.Ordinal);
        Assert.Contains("café", xml, StringComparison.Ordinal);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(_root, "out", "unicode.png")), 12, 4));
    }
    [Fact]
    public void Diagram_OrganizationAndBrainstormFamiliesPreserveOnlyDeclaredTrees()
    {
        const string organization = """
            ```brownpants-org
            organization support
            person director "Service Director"
            person qa "Quality Assurance"
            person dev "Development Team"
            reports director -> qa
            reports director -> dev
            ```
            """;
        const string brainstorm = """
            ```brownpants-brainstorm
            brainstorm handoff
            idea root "Safer releases"
            idea qa "Better QA handoff"
            idea build "Link release to build"
            idea sample "Provide test examples"
            branch root -> qa
            branch root -> build
            branch qa -> sample
            ```
            """;
        var orgDocument = LocalFlowchartParser.Parse(organization, "org.md");
        var ideaDocument = LocalFlowchartParser.Parse(brainstorm, "ideas.md");
        Assert.Equal(LocalFlowchartKind.Organization, orgDocument.Kind);
        Assert.All(orgDocument.Nodes, node => Assert.Equal(LocalFlowchartNodeShape.Person, node.Shape));
        Assert.Equal(LocalFlowchartKind.Brainstorm, ideaDocument.Kind);
        Assert.All(ideaDocument.Nodes, node => Assert.Equal(LocalFlowchartNodeShape.Cloud, node.Shape));
        Assert.Equal(3, ideaDocument.Edges.Count);

        Write("docs/org.md", organization);
        var orgResult = Run("docs/org.md", "out/org.png");
        Assert.True(orgResult.ExitCode == 0, orgResult.Error);
        Assert.Contains("3 people and 2 reporting links", orgResult.Output);
        Write("docs/ideas.md", brainstorm);
        var ideaResult = Run("docs/ideas.md", "out/ideas.drawio", "--format", "drawio");
        Assert.True(ideaResult.ExitCode == 0, ideaResult.Error);
        Assert.Contains("groups 4 ideas into 3 branches", ideaResult.Output);
        Assert.Contains("cloud", File.ReadAllText(Path.Combine(_root, "out", "ideas.drawio")), StringComparison.Ordinal);

        const string invalid = """
            ```brownpants-org
            organization broken
            person ceo "Director"
            person one "Team One"
            person two "Team Two"
            person child "Shared Team"
            reports ceo -> one
            reports ceo -> two
            reports one -> child
            reports two -> child
            ```
            """;
        Write("docs/invalid-org.md", invalid);
        var rejected = Run("docs/invalid-org.md", "out/invalid.png");
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Contains("more than one manager", rejected.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parser_DecodesEscapedQuotesAndBackslashesAcrossChartFamilies()
    {
        const string flow = """
            ```brownpants-flow
            flowchart escaped
            node start start "Read \"legacy\" path \\archive" details "Keep \"quoted\" data and \\ paths."
            node finish end "Literal \\n sequence"
            edge start -> finish label "use \"safe\" mode" details "Source says \\ready and \"done\"."
            ```
            """;
        const string organization = """
            ```brownpants-org
            organization escaped
            person lead "Director of \"R&D\" \\ North" details "Owns \"R&D\" and \\archive."
            person member "Team member"
            reports lead -> member label "Engineering" details "Owns \"platform\" work."
            ```
            """;
        const string brainstorm = """
            ```brownpants-brainstorm
            brainstorm escaped
            idea root "Question: \"why?\"" details "Explore \"why\" before \\archive."
            idea child "Path \\ root"
            branch root -> child label "Investigate" details "Check \"why\" first."
            ```
            """;

        var flowDocument = LocalFlowchartParser.Parse(flow, "flow.md");
        var orgDocument = LocalFlowchartParser.Parse(organization, "org.md");
        var brainstormDocument = LocalFlowchartParser.Parse(brainstorm, "brainstorm.md");

        Assert.Equal("Read \"legacy\" path \\archive", flowDocument.Nodes[0].Label);
        Assert.Equal("Keep \"quoted\" data and \\ paths.", flowDocument.Nodes[0].Details);
        Assert.Equal("Literal \\n sequence", flowDocument.Nodes[1].Label);
        Assert.Equal("use \"safe\" mode", flowDocument.Edges[0].Label);
        Assert.Equal("Source says \\ready and \"done\".", flowDocument.Edges[0].Details);
        Assert.Equal("Director of \"R&D\" \\ North", orgDocument.Nodes[0].Label);
        Assert.Equal("Owns \"R&D\" and \\archive.", orgDocument.Nodes[0].Details);
        Assert.Equal("Engineering", orgDocument.Edges[0].Label);
        Assert.Equal("Owns \"platform\" work.", orgDocument.Edges[0].Details);
        Assert.Equal("Question: \"why?\"", brainstormDocument.Nodes[0].Label);
        Assert.Equal("Explore \"why\" before \\archive.", brainstormDocument.Nodes[0].Details);
        Assert.Equal("Path \\ root", brainstormDocument.Nodes[1].Label);
        Assert.Equal("Investigate", brainstormDocument.Edges[0].Label);
        Assert.Equal("Check \"why\" first.", brainstormDocument.Edges[0].Details);

        var orgLayout = LocalFlowchartLayoutEngine.Create(orgDocument);
        using var orgStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(orgDocument, orgLayout, orgStream);
        var orgXml = XDocument.Parse(Encoding.UTF8.GetString(orgStream.ToArray()));
        Assert.Equal(orgDocument.Nodes[0].Details,
            (string?)orgXml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "n1").Attribute("tooltip"));
        var orgEdge = orgXml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "e1");
        Assert.Equal(orgDocument.Edges[0].Label, (string?)orgEdge.Attribute("value"));
        Assert.Equal(orgDocument.Edges[0].Details, (string?)orgEdge.Attribute("tooltip"));
        var brainstormLayout = LocalFlowchartLayoutEngine.Create(brainstormDocument);
        using var brainstormStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(brainstormDocument, brainstormLayout, brainstormStream);
        var brainstormXml = XDocument.Parse(Encoding.UTF8.GetString(brainstormStream.ToArray()));
        Assert.Equal(brainstormDocument.Nodes[0].Details,
            (string?)brainstormXml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "n1").Attribute("tooltip"));
        var brainstormEdge = brainstormXml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "e1");
        Assert.Equal(brainstormDocument.Edges[0].Label, (string?)brainstormEdge.Attribute("value"));
        Assert.Equal(brainstormDocument.Edges[0].Details, (string?)brainstormEdge.Attribute("tooltip"));

        Write("docs/escaped.md", flow);
        var render = Run("docs/escaped.md", "out/escaped.png");
        Assert.True(render.ExitCode == 0, render.Error);
        var xml = XDocument.Load(Path.Combine(_root, "out", "escaped.drawio"));
        Assert.Contains(flowDocument.Nodes[0].Label, xml.Descendants("mxCell").Select(cell => (string?)cell.Attribute("value")));
        Assert.Contains(flowDocument.Nodes[0].Details, xml.Descendants("mxCell").Select(cell => (string?)cell.Attribute("tooltip")));

        const string unsupportedEscape = """
            ~~~brownpants-flow
            flowchart invalidEscape
            node start start "Bad \q escape"
            ~~~
            """;
        var escapeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartParser.Parse(unsupportedEscape, "invalid-escape.md"));
        Assert.Contains("supports only the \\n, \\\", and \\\\ escapes", escapeError.Message, StringComparison.Ordinal);
        Assert.Contains("invalid-escape.md:3", escapeError.Message, StringComparison.Ordinal);

        const string unsupportedTreeEscape = """
            ~~~brownpants-org
            organization invalidEscape
            person lead "Bad \q escape"
            ~~~
            """;
        var treeEscapeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartParser.Parse(unsupportedTreeEscape, "invalid-tree-escape.md"));
        Assert.Contains("supports only the \\n, \\\", and \\\\ escapes", treeEscapeError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_EscapedNewlinesCreateIntentionalMultilineLabelsAndTooltips()
    {
        const string source = """
            ~~~brownpants-flow
            flowchart multiline
            node start start "Request\n\nreceived" details "Validate the request\nbefore continuing."
            node finish end "Complete"
            edge start -> finish label "approved\nwith evidence" details "Record decision\nand owner."
            ~~~
            """;
        var document = LocalFlowchartParser.Parse(source, "multiline.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal(["Request", "", "received"], layout.Node("start").LabelLines);
        Assert.Equal(2 * 20 + 20, layout.Edges.Single().LabelHeight);
        Assert.Equal(["approved", "with evidence"], layout.Edges.Single().LabelLines);

        Write("docs/multiline.md", source);
        var result = Run("docs/multiline.md", "out/multiline.png");
        Assert.True(result.ExitCode == 0, result.Error);
        var xml = XDocument.Load(Path.Combine(_root, "out", "multiline.drawio"));
        var startCell = xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "n1");
        var edgeCell = xml.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "e1");
        Assert.Equal("Request\n\nreceived", (string?)startCell.Attribute("value"));
        Assert.Equal("Validate the request\nbefore continuing.", (string?)startCell.Attribute("tooltip"));
        Assert.Equal("approved\nwith evidence", (string?)edgeCell.Attribute("value"));
        Assert.Equal("Record decision\nand owner.", (string?)edgeCell.Attribute("tooltip"));

        const string organization = """
            ~~~brownpants-org
            organization multiline
            person lead "Operations\nLead"
            person member "Team Member"
            reports lead -> member
            ~~~
            """;
        Assert.Equal("Operations\nLead", LocalFlowchartParser.Parse(organization, "org.md").Nodes[0].Label);
    }

    [Fact]
    public void DrawioParser_PreservesMultilineLabelsAndTooltipsThroughRenderRoundTrip()
    {
        const string source = """
            <mxfile><diagram id="multiline" name="Multiline"><mxGraphModel><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="source" value="Read&#xa;request" tooltip="Check&#xa;permissions" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="100" y="100" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="target" value="Complete" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="400" y="400" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="edge" value="approved&#xa;with evidence" tooltip="Record&#xa;owner" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel></diagram></mxfile>
            """;

        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(source), "multiline.drawio");
        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal(["Read", "request"], layout.Node("n0").LabelLines);
        Assert.Equal("Check\npermissions", layout.Node("n0").Node.Details);
        Assert.Equal(["approved", "with evidence"], layout.Edges.Single().LabelLines);
        Assert.Equal("Record\nowner", layout.Edges.Single().Edge.Details);

        using var stream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, stream);
        var roundTrip = LocalFlowchartDrawioParser.Parse(stream.ToArray(), "round-trip.drawio");
        Assert.Equal("Read\nrequest", roundTrip.Nodes[0].Label);
        Assert.Equal("Check\npermissions", roundTrip.Nodes[0].Details);
        Assert.Equal("approved\nwith evidence", roundTrip.Edges[0].Label);
        Assert.Equal("Record\nowner", roundTrip.Edges[0].Details);

        var tabInTooltip = source.Replace("Check&#xa;permissions", "Check&#x9;permissions", StringComparison.Ordinal);
        var tooltipError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(tabInTooltip), "tab-tooltip.drawio"));
        Assert.Contains("tooltip contains unsupported control characters", tooltipError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawioParser_CountsImportedTooltipLimitsByUnicodeScalar()
    {
        static string CreateDiagram(string vertexTooltip, string edgeTooltip) => $"""
            <mxGraphModel><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="source" value="Source" tooltip="{vertexTooltip}" style="rounded=0;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="target" value="Target" style="rounded=0;" vertex="1" parent="1"><mxGeometry x="300" y="300" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="edge" value="Continue" tooltip="{edgeTooltip}" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;

        var accepted = string.Concat(Enumerable.Repeat("🚀", LocalFlowchartParser.MaximumImportedTooltipLength));
        var rejected = string.Concat(Enumerable.Repeat("🚀", LocalFlowchartParser.MaximumImportedTooltipLength + 1));
        var acceptedDocument = LocalFlowchartDrawioParser.Parse(
            Encoding.UTF8.GetBytes(CreateDiagram(accepted, accepted)), "accepted-tooltip.drawio");
        Assert.Equal(accepted, acceptedDocument.Nodes[0].Details);
        Assert.Equal(accepted, acceptedDocument.Edges[0].Details);
        var acceptedLayout = LocalFlowchartLayoutEngine.Create(acceptedDocument);
        using var output = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(acceptedDocument, acceptedLayout, output);
        var roundTrip = LocalFlowchartDrawioParser.Parse(output.ToArray(), "accepted-tooltip-round-trip.drawio");
        Assert.Equal(accepted, roundTrip.Nodes[0].Details);
        Assert.Equal(accepted, roundTrip.Edges[0].Details);

        var vertexError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(CreateDiagram(rejected, "Short")), "long-vertex-tooltip.drawio"));
        var edgeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(CreateDiagram("Short", rejected)), "long-edge-tooltip.drawio"));
        Assert.Contains("vertex 'source' has an oversized tooltip", vertexError.Message, StringComparison.Ordinal);
        Assert.Contains("edge 'edge' has an oversized tooltip", edgeError.Message, StringComparison.Ordinal);
    }
    private static void AssertEdgesAvoidUnrelatedNodes(LocalFlowchartLayout layout)
    {
        foreach (var edge in layout.Edges)
        foreach (var node in layout.Nodes.Where(node => node.Node.Id != edge.Edge.FromId && node.Node.Id != edge.Edge.ToId))
        foreach (var (start, end) in edge.Route.Zip(edge.Route.Skip(1)))
        {
            var horizontalHit = start.Y == end.Y && start.Y > node.Y && start.Y < node.Y + node.Height
                && Math.Max(start.X, end.X) > node.X && Math.Min(start.X, end.X) < node.X + node.Width;
            var verticalHit = start.X == end.X && start.X > node.X && start.X < node.X + node.Width
                && Math.Max(start.Y, end.Y) > node.Y && Math.Min(start.Y, end.Y) < node.Y + node.Height;
            Assert.False(horizontalHit || verticalHit,
                $"Edge {edge.Edge.FromId} -> {edge.Edge.ToId} crosses unrelated node {node.Node.Id} at ({node.X},{node.Y},{node.Width},{node.Height}); route: {string.Join(" ", edge.Route.Select(point => $"{point.X},{point.Y}"))}.");
        }
    }

    private static int CountEdgeCrossings(LocalFlowchartLayout layout)
    {
        var crossings = 0;
        for (var firstIndex = 0; firstIndex < layout.Edges.Count; firstIndex++)
        for (var secondIndex = firstIndex + 1; secondIndex < layout.Edges.Count; secondIndex++)
        {
            var first = layout.Edges[firstIndex];
            var second = layout.Edges[secondIndex];
            foreach (var (a, b) in first.Route.Zip(first.Route.Skip(1)))
            foreach (var (c, d) in second.Route.Zip(second.Route.Skip(1)))
            {
                var horizontalVertical = a.Y == b.Y && c.X == d.X
                    && c.X > Math.Min(a.X, b.X) && c.X < Math.Max(a.X, b.X)
                    && a.Y > Math.Min(c.Y, d.Y) && a.Y < Math.Max(c.Y, d.Y);
                var verticalHorizontal = a.X == b.X && c.Y == d.Y
                    && a.X > Math.Min(c.X, d.X) && a.X < Math.Max(c.X, d.X)
                    && c.Y > Math.Min(a.Y, b.Y) && c.Y < Math.Max(a.Y, b.Y);
                if (horizontalVertical || verticalHorizontal) crossings++;
            }
        }
        return crossings;
    }
    private static void AssertNodeBoundsDoNotOverlap(LocalFlowchartLayout layout)
    {
        for (var firstIndex = 0; firstIndex < layout.Nodes.Count; firstIndex++)
        for (var secondIndex = firstIndex + 1; secondIndex < layout.Nodes.Count; secondIndex++)
        {
            var first = layout.Nodes[firstIndex];
            var second = layout.Nodes[secondIndex];
            var overlaps = first.X < second.X + second.Width && second.X < first.X + first.Width
                && first.Y < second.Y + second.Height && second.Y < first.Y + first.Height;
            Assert.False(overlaps, $"Nodes {first.Node.Id} and {second.Node.Id} overlap.");
        }
    }

    private static void AssertEdgeLabelBoundsDoNotOverlap(LocalFlowchartLayout layout)
    {
        var labeled = layout.Edges.Where(edge => edge.Edge.Label is not null).ToArray();
        foreach (var edge in labeled)
        {
            var rect = EdgeLabelRect(edge);
            Assert.True(rect.Left >= 0 && rect.Top >= 0 && rect.Right <= layout.Width && rect.Bottom <= layout.Height,
                $"Edge label '{edge.Edge.Label}' extends beyond the canvas.");
            Assert.DoesNotContain(layout.Nodes, node => RectanglesOverlap(rect.Left, rect.Top, rect.Right, rect.Bottom,
                node.X, node.Y, node.X + node.Width, node.Y + node.Height));
            foreach (var other in layout.Edges.Where(other => other.Edge.Order != edge.Edge.Order))
            foreach (var (start, end) in other.Route.Zip(other.Route.Skip(1)))
                Assert.False(SegmentIntersectsRect(start, end, rect.Left, rect.Top, rect.Right, rect.Bottom),
                    $"Edge label '{edge.Edge.Label}' covers unrelated connector {other.Edge.Order}.");
        }
        for (var first = 0; first < labeled.Length; first++)
        for (var second = first + 1; second < labeled.Length; second++)
        {
            var a = EdgeLabelRect(labeled[first]);
            var b = EdgeLabelRect(labeled[second]);
            Assert.False(RectanglesOverlap(a.Left, a.Top, a.Right, a.Bottom, b.Left, b.Top, b.Right, b.Bottom),
                $"Edge labels '{labeled[first].Edge.Label}' and '{labeled[second].Edge.Label}' overlap.");
        }
    }

    private static (int Left, int Top, int Right, int Bottom) EdgeLabelRect(LocalFlowchartLayoutEdge edge) =>
        (edge.LabelX - edge.LabelWidth / 2, edge.LabelY - edge.LabelHeight / 2,
            edge.LabelX + (edge.LabelWidth + 1) / 2, edge.LabelY + (edge.LabelHeight + 1) / 2);

    private static bool RectanglesOverlap(int leftA, int topA, int rightA, int bottomA,
        int leftB, int topB, int rightB, int bottomB) =>
        leftA < rightB && rightA > leftB && topA < bottomB && bottomA > topB;

    private static bool SegmentIntersectsRect(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second,
        int left, int top, int right, int bottom) => first.Y == second.Y
        ? first.Y >= top && first.Y <= bottom && Math.Max(Math.Min(first.X, second.X), left) <= Math.Min(Math.Max(first.X, second.X), right)
        : first.X >= left && first.X <= right && Math.Max(Math.Min(first.Y, second.Y), top) <= Math.Min(Math.Max(first.Y, second.Y), bottom);

    [Theory]
    [InlineData("Start")]
    [InlineData("Process")]
    [InlineData("Decision")]
    [InlineData("InputOutput")]
    [InlineData("Person")]
    [InlineData("Cloud")]
    [InlineData("End")]
    public void Diagram_ArrowheadTipsRemainVisibleAtTargetShapePerimeter(string targetShapeName)
    {
        var targetShape = Enum.Parse<LocalFlowchartNodeShape>(targetShapeName);
        var document = new LocalFlowchartDocument("arrowhead", "arrowhead.md",
            [new("source", LocalFlowchartNodeShape.Start, "Begin", 1, 0),
                new("target", targetShape, "Continue", 2, 1)],
            [new("source", "target", null, 3, 0)]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var tip = layout.Edges.Single().Route[^1];
        var target = layout.Node("target");
        var png = LocalFlowchartPngRenderer.Render(document);
        var pixel = ReadPngPixel(png, tip.X, tip.Y);
        var directionalWing = ReadPngPixel(png, tip.X + 6, tip.Y - 11);

        Assert.True(pixel == DefaultConnectorRgb,
            $"Expected arrowhead ink at route tip ({tip.X},{tip.Y}) for target bounds " +
            $"({target.X},{target.Y},{target.Width},{target.Height}) on {targetShape}; actual pixel {pixel}.");
        Assert.Equal(DefaultConnectorRgb, directionalWing);
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X + 10, tip.Y - 17));
    }

    [Fact]
    public void Diagram_LeftToRightArrowheadHasVisibleDirectionalWing()
    {
        var document = new LocalFlowchartDocument("arrowhead-horizontal", "arrowhead-horizontal.md",
            [new("source", LocalFlowchartNodeShape.Start, "Begin", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Continue", 2, 1)],
            [new("source", "target", null, 3, 0)]);
        var options = new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight);
        var layout = LocalFlowchartLayoutEngine.Create(document, options);
        var tip = layout.Edges.Single().Route[^1];
        var png = LocalFlowchartPngRenderer.Render(document, options);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X, tip.Y));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X - 11, tip.Y + 6));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X - 17, tip.Y + 10));
    }

    [Theory]
    [InlineData(false, 242)]
    [InlineData(true, 258)]
    public void Diagram_LongUnlabeledRouteShowsMidpointDirectionCue(bool reverse, int wingX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(460, 128)
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 250, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, 123));
    }

    [Fact]
    public void Diagram_LongRouteOmitsMidpointCueWhenItWouldOverlapAnotherConnector()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new(460, 128) };
        var crossingRoute = new[] { new LocalFlowchartLayoutPoint(250, 80), new(250, 176) };
        var edges = new[]
        {
            new LocalFlowchartLayoutEdge(new("source", "target", null, 1, 0), route, 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("crossing-source", "crossing-target", null, 2, 1), crossingRoute,
                0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [], edges, LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        var canvas = ChartThemeCatalog.Default.Canvas;
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 242, 123));
    }

    [Fact]
    public void Diagram_OpposingOverlappingRoutesOmitConflictingMidpointCues()
    {
        var routes = new[]
        {
            new LocalFlowchartLayoutEdge(new("source-a", "target-a", null, 1, 0),
                [new(40, 128), new(460, 128)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(new("source-b", "target-b", null, 2, 1),
                [new(460, 128), new(40, 128)], 0, 0, 0, 0, [])
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [], routes, LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 242, 123));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 258, 123));
    }

    [Fact]
    public void Diagram_ImportedPartiallyOverlappingBranchesOmitMidpointCues()
    {
        var xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="repeat" value="Repeat" style="cloud;html=0;" vertex="1" parent="1"><mxGeometry x="356" y="296" width="384" height="108" as="geometry"/></mxCell>
            <mxCell id="trace" value="Trace" style="cloud;html=0;" vertex="1" parent="1"><mxGeometry x="796" y="296" width="416" height="108" as="geometry"/></mxCell>
            <mxCell id="impact" value="Impact" style="cloud;html=0;" vertex="1" parent="1"><mxGeometry x="48" y="544" width="448" height="108" as="geometry"/></mxCell>
            <mxCell id="criteria" value="Criteria" style="cloud;html=0;" vertex="1" parent="1"><mxGeometry x="552" y="544" width="448" height="108" as="geometry"/></mxCell>
            <mxCell id="trace-impact" value="" style="endArrow=block;" edge="1" parent="1" source="trace" target="impact"><mxGeometry relative="1" as="geometry"><Array as="points"><mxPoint x="1004" y="474" as="point"/><mxPoint x="272" y="474" as="point"/></Array></mxGeometry></mxCell>
            <mxCell id="repeat-criteria" value="" style="endArrow=block;" edge="1" parent="1" source="repeat" target="criteria"><mxGeometry relative="1" as="geometry"><Array as="points"><mxPoint x="548" y="474" as="point"/><mxPoint x="776" y="474" as="point"/></Array></mxGeometry></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "overlapping-branches.drawio");
        var options = new LocalFlowchartLayoutOptions(LocalFlowchartDirection.TopDown);
        var layout = LocalFlowchartLayoutEngine.Create(document, options);
        var png = LocalFlowchartPngRenderer.Render(document, options);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 646, 469));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 654, 469));
        Assert.Contains(layout.Edges, edge => edge.Edge.ImportedCellId == "trace-impact");
        Assert.Contains(layout.Edges, edge => edge.Edge.ImportedCellId == "repeat-criteria");
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 650, 474));
    }

    [Theory]
    [InlineData(false, 110)]
    [InlineData(true, 90)]
    public void Diagram_MediumRouteShowsMidpointDirectionCue(bool reverse, int tipX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(20, 64),
            new LocalFlowchartLayoutPoint(200, 64)
        };
        var layout = new LocalFlowchartLayout(220, 128, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tipX, 64));
    }

    [Theory]
    [InlineData(false, 72)]
    [InlineData(true, 88)]
    public void Diagram_MediumShortRouteShowsMidpointDirectionCue(bool reverse, int wingX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(20, 64),
            new LocalFlowchartLayoutPoint(140, 64)
        };
        var layout = new LocalFlowchartLayout(160, 128, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 80, 64));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, 59));
    }

    [Theory]
    [InlineData(false, 52)]
    [InlineData(true, 68)]
    public void Diagram_ShortUnlabeledRouteShowsMidpointDirectionCue(bool reverse, int wingX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var layout = new LocalFlowchartLayout(120, 128, 0, [],
            [new LocalFlowchartLayoutEdge(edge,
                [new(10, 64), new(110, 64)], 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 60, 64));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, 59));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagram_LongRouteOfShortSegmentsShowsMidpointDirectionCue(bool reverse)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 40), new LocalFlowchartLayoutPoint(64, 40),
            new LocalFlowchartLayoutPoint(64, 64), new LocalFlowchartLayoutPoint(88, 64),
            new LocalFlowchartLayoutPoint(88, 88), new LocalFlowchartLayoutPoint(112, 88),
            new LocalFlowchartLayoutPoint(112, 112), new LocalFlowchartLayoutPoint(136, 112),
            new LocalFlowchartLayoutPoint(136, 136)
        };
        var layout = new LocalFlowchartLayout(192, 176, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 52, 40));
    }

    [Theory]
    [InlineData(false, 72)]
    [InlineData(true, 88)]
    public void Diagram_LongStraightRouteSplitByCollinearWaypointsShowsDirectionCue(bool reverse, int wingX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = Enumerable.Range(0, 11)
            .Select(index => new LocalFlowchartLayoutPoint(20 + index * 12, 64)).ToArray();
        var layout = new LocalFlowchartLayout(160, 128, 0, [],
            [new(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, 59));
    }

    [Theory]
    [InlineData(false, 92)]
    [InlineData(true, 108)]
    public void Diagram_LongBentUnlabeledRouteShowsMidpointDirectionCue(bool reverse, int wingX)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 64),
            new LocalFlowchartLayoutPoint(160, 64),
            new LocalFlowchartLayoutPoint(160, 128),
            new LocalFlowchartLayoutPoint(280, 128)
        };
        var layout = new LocalFlowchartLayout(320, 192, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 100, 64));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, 59));
    }

    [Fact]
    public void Diagram_BidirectionalLongRouteDoesNotShowOneWayMidpointCue()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=block;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(460, 128)
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 250, 120));
    }

    [Fact]
    public void Diagram_LongLabeledRoutePlacesDirectionCueAwayFromLabel()
    {
        var edge = new LocalFlowchartEdge("source", "target", "continue", 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 64),
            new LocalFlowchartLayoutPoint(160, 64),
            new LocalFlowchartLayoutPoint(160, 128),
            new LocalFlowchartLayoutPoint(280, 128)
        };
        var labelLines = new[] { "continue" };
        var layout = new LocalFlowchartLayout(320, 192, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 100, 64, 80, 28, labelLines)],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 212, 123));
    }

    [Fact]
    public void Diagram_LongImportedRoutePlacesDirectionCueAwayFromOtherNodes()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 64),
            new LocalFlowchartLayoutPoint(160, 64),
            new LocalFlowchartLayoutPoint(160, 128),
            new LocalFlowchartLayoutPoint(280, 128)
        };
        var obstacle = new LocalFlowchartLayoutNode(
            new("obstacle", LocalFlowchartNodeShape.Process, "Obstacle", 1, 0),
            80, 40, 40, 48, [], 0);
        var layout = new LocalFlowchartLayout(320, 192, 0, [obstacle],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.NotEqual(DefaultConnectorRgb, ReadPngPixel(png, 100, 59));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 212, 123));
    }

    [Theory]
    [InlineData(false, 80, 76)]
    [InlineData(true, 100, 76)]
    public void Diagram_LongRoutePlacesDirectionCueInEmptyDiamondCorner(bool reverse, int cuePixelX, int cuePixelY)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: reverse ? "endArrow=none;startArrow=block;" : null);
        var obstacle = new LocalFlowchartLayoutNode(
            new("obstacle", LocalFlowchartNodeShape.Decision, "", 1, 0), 90, 90, 40, 40, [], 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 80),
            new LocalFlowchartLayoutPoint(140, 80),
            new LocalFlowchartLayoutPoint(140, 140),
            new LocalFlowchartLayoutPoint(200, 140)
        };
        var layout = new LocalFlowchartLayout(260, 200, 0, [obstacle],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, cuePixelX, cuePixelY));
    }

    [Fact]
    public void Diagram_LongDiagonalRouteShowsDirectionCue()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 40),
            new LocalFlowchartLayoutPoint(140, 140),
            new LocalFlowchartLayoutPoint(140, 190),
            new LocalFlowchartLayoutPoint(200, 190)
        };
        var layout = new LocalFlowchartLayout(260, 240, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 76, 84));
    }

    [Theory]
    [InlineData("endArrow=block;", true)]
    [InlineData("endArrow=open;", false)]
    [InlineData("endArrow=block;endFill=0;", false)]
    [InlineData("endArrow=none;startArrow=open;", false)]
    [InlineData("endArrow=none;startArrow=block;startFill=0;", false)]
    public void Diagram_LongRouteDirectionCuePreservesImportedMarkerFill(
        string style, bool expectInteriorInk)
    {
        var edge = new LocalFlowchartEdge("source", "target", "continue", 1, 0, ImportedStyle: style);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 64),
            new LocalFlowchartLayoutPoint(160, 64),
            new LocalFlowchartLayoutPoint(160, 128),
            new LocalFlowchartLayoutPoint(280, 128)
        };
        var layout = new LocalFlowchartLayout(320, 192, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 100, 64, 80, 28, ["continue"])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var reverse = style.Contains("startArrow=", StringComparison.Ordinal);
        var pixel = ReadPngPixel(png, reverse ? 232 : 210, reverse ? 125 : 124);

        if (expectInteriorInk) Assert.Equal(DefaultConnectorRgb, pixel);
        else Assert.NotEqual(DefaultConnectorRgb, pixel);
    }

    [Fact]
    public void Diagram_LongRouteWithShortSegmentsStillGetsDirectionCue()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = Enumerable.Range(0, 11)
            .Select(index => new LocalFlowchartLayoutPoint(100 + index * 20, 128))
            .ToArray();
        var layout = new LocalFlowchartLayout(400, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 282, 124));
    }

    [Fact]
    public void Diagram_RoundedShortSegmentsDoNotPlaceDirectionCueOffTheRenderedRoute()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "rounded=1;endArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 40), new(64, 40), new(64, 64), new(88, 64),
            new(88, 88), new(112, 88), new(112, 112), new(136, 112), new(136, 136)
        };
        var layout = new LocalFlowchartLayout(192, 176, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        var canvas = ChartThemeCatalog.Default.Canvas;
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 44, 35));
    }

    [Fact]
    public void Diagram_TileOmitsMidpointCueWhenItWouldBeClippedAtTileBoundary()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=none;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(460, 128)
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(tile.Png, 242, 123));
    }

    [Fact]
    public void Diagram_TileShowsReverseContinuationCueForStartArrowOnlyEdge()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=none;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(460, 128)
        };
        var layout = new LocalFlowchartLayout(500, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(256, 0, 244, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 5, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 11, 124));
    }

    [Fact]
    public void Diagram_TileShowsContinuationCueAtEachExitOfLoopingRoute()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(50, 128), new(300, 128), new(300, 200),
            new(50, 200), new(50, 230), new(300, 230)
        };
        var layout = new LocalFlowchartLayout(400, 300, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 244, 124));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 230));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 244, 226));
    }

    [Fact]
    public void Diagram_TileShowsIntermediateContinuationWhenLoopReturnsToEndpointInsideTile()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(50, 128), new(300, 128), new(300, 200),
            new(50, 200), new(50, 230), new(250, 230)
        };
        var layout = new LocalFlowchartLayout(400, 300, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 244, 124));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 230));
    }

    [Fact]
    public void Diagram_ReverseTileLoopShowsContinuationAtReverseExit()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=none;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(50, 128), new(300, 128), new(300, 200),
            new(50, 200), new(50, 230), new(300, 230)
        };
        var layout = new LocalFlowchartLayout(400, 300, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 200));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 244, 196));
    }

    [Theory]
    [InlineData(-100, 128, 200, 128, 5, 128, 11, 124)]
    [InlineData(356, 128, 56, 128, 250, 128, 244, 124)]
    [InlineData(128, -100, 128, 200, 128, 5, 124, 11)]
    [InlineData(128, 356, 128, 56, 128, 250, 124, 244)]
    public void Diagram_ReverseContinuationCueFollowsEveryCardinalTileDirection(
        int sourceX, int sourceY, int targetX, int targetY, int tipX, int tipY, int wingX, int wingY)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=none;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(sourceX, sourceY),
            new LocalFlowchartLayoutPoint(targetX, targetY)
        };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, tipX, tipY));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, wingX, wingY));
    }

    [Theory]
    [InlineData(56, 128, 356, 128, 250, 128, 244, 124)]
    [InlineData(200, 128, -100, 128, 5, 128, 11, 124)]
    [InlineData(128, 56, 128, 356, 128, 250, 124, 244)]
    [InlineData(128, 200, 128, -100, 128, 5, 124, 11)]
    public void Diagram_ForwardContinuationCueFollowsEveryCardinalTileDirection(
        int sourceX, int sourceY, int targetX, int targetY, int tipX, int tipY, int wingX, int wingY)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(sourceX, sourceY),
            new LocalFlowchartLayoutPoint(targetX, targetY)
        };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, tipX, tipY));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, wingX, wingY));
    }

    [Fact]
    public void Diagram_BidirectionalEdgeShowsBothContinuationDirectionsInsideTile()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=block;startArrow=block;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(760, 128)
        };
        var layout = new LocalFlowchartLayout(800, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(256, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 5, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 250, 128));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("openThin")]
    public void Diagram_TileContinuationPreservesImportedOpenArrowMarker(string arrowType)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: $"endArrow={arrowType};");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(760, 128)
        };
        var layout = new LocalFlowchartLayout(800, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(256, 0, 256, 256));
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(tile.Png, 237, 124));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 251, 128));
    }

    [Fact]
    public void Diagram_DiagonalTileContinuationArrowFollowsRouteTangent()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 40),
            new LocalFlowchartLayoutPoint(400, 400)
        };
        var layout = new LocalFlowchartLayout(512, 512, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 251, 251));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 238, 244));
    }

    [Theory]
    [InlineData(false, 0, 1, 1, 0)]
    [InlineData(false, 0, -1, 1, 0)]
    [InlineData(false, 1, 0, 0, 1)]
    [InlineData(false, -1, 0, 0, 1)]
    [InlineData(true, 0, 1, 1, 0)]
    [InlineData(true, 0, -1, 1, 0)]
    [InlineData(true, 1, 0, 0, 1)]
    [InlineData(true, -1, 0, 0, 1)]
    public void Diagram_ArrowheadDirectionalWingFollowsEveryCardinalRoute(
        bool startArrow, int directionX, int directionY, int normalX, int normalY)
    {
        const int tipX = 128;
        const int tipY = 128;
        var tip = new LocalFlowchartLayoutPoint(tipX, tipY);
        var behind = new LocalFlowchartLayoutPoint(tipX - directionX * 60, tipY - directionY * 60);
        var route = startArrow ? new[] { tip, behind } : new[] { behind, tip };
        var style = startArrow ? "endArrow=none;startArrow=block;" : null;
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var wingX = tipX - directionX * 21 + normalX * 12;
        var wingY = tipY - directionY * 21 + normalY * 12;

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, wingX, wingY));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tipX, tipY));
    }

    [Fact]
    public void Diagram_ImportedArrowStylesRenderOnlyTheirDeclaredDirection()
    {
        var source = """
            <mxfile><diagram id="arrows" name="Arrows"><mxGraphModel pageWidth="400" pageHeight="500"><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="source" value="Source" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="100" y="100" width="140" height="80" as="geometry"/></mxCell>
              <mxCell id="target" value="Target" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="100" y="300" width="140" height="80" as="geometry"/></mxCell>
              <mxCell id="edge" value="" style="endArrow=none;startArrow=block;" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel></diagram></mxfile>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(source), "arrows.drawio");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var route = layout.Edges.Single().Route;
        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var background = ChartThemeCatalog.Default.Canvas;
        using var sidecarStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, sidecarStream);
        sidecarStream.Position = 0;
        var sidecar = XDocument.Load(sidecarStream);

        Assert.Equal("endArrow=none;startArrow=block;", layout.Edges.Single().Edge.ImportedStyle);
        Assert.Equal("endArrow=none;startArrow=block;",
            (string?)sidecar.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "edge").Attribute("style"));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, route[0].X + 10, route[0].Y + 17));
        Assert.Equal((background.Red, background.Green, background.Blue),
            ReadPngPixel(png, route[^1].X + 10, route[^1].Y - 17));
    }

    [Theory]
    [InlineData("endArrow=block;", true)]
    [InlineData("endArrow=open;", false)]
    [InlineData("endArrow=diamond;", true)]
    [InlineData("endArrow=diamond;endFill=0;", false)]
    public void Diagram_ImportedArrowMarkersRenderTheirDeclaredFillGeometry(string style, bool expectInteriorInk)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        var pixel = ReadPngPixel(png, 185, 122);
        if (expectInteriorInk) Assert.Equal(DefaultConnectorRgb, pixel);
        else Assert.NotEqual(DefaultConnectorRgb, pixel);
    }

    [Fact]
    public void Diagram_HalfCircleMarkerHasDistinctGeometryFromCircle()
    {
        static byte[] Render(string marker)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"endArrow={marker};");
            var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
            var layout = new LocalFlowchartLayout(256, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        Assert.NotEqual(Render("circle"), Render("halfCircle"));
    }

    [Theory]
    [InlineData("block", "blockThin")]
    [InlineData("classic", "classicThin")]
    [InlineData("open", "openThin")]
    [InlineData("diamond", "diamondThin")]
    public void Diagram_ThinArrowMarkersRenderNarrowerThanRegularVariants(string regular, string thin)
    {
        static byte[] Render(string marker)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"endArrow={marker};");
            var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
            var layout = new LocalFlowchartLayout(256, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        Assert.NotEqual(Render(regular), Render(thin));
    }

    [Fact]
    public void Diagram_ThinOpenArrowRetainsOpenMarkerGeometry()
    {
        static byte[] Render(string marker)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"endArrow={marker};");
            var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
            var layout = new LocalFlowchartLayout(256, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(Render("blockThin"), 185, 132));
        Assert.NotEqual(DefaultConnectorRgb, ReadPngPixel(Render("openThin"), 185, 132));
    }

    [Theory]
    [InlineData("endArrow=block;endSize=8;", "endArrow=block;endSize=48;", false)]
    [InlineData("startArrow=block;startSize=8;", "startArrow=block;startSize=48;", true)]
    public void Diagram_ImportedArrowSizeChangesRenderedEndpointMarker(string smallStyle, string largeStyle,
        bool atStart)
    {
        static (int Width, int Height, byte[] Pixels) Render(string style)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
            var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(240, 128) };
            var layout = new LocalFlowchartLayout(280, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        }

        var small = Render(smallStyle);
        var large = Render(largeStyle);
        var fromX = atStart ? 40 : 180;
        var toX = atStart ? 100 : 240;
        var largeMarkerInk = CountInk(large, fromX, 100, toX, 156);
        var smallMarkerInk = CountInk(small, fromX, 100, toX, 156);

        Assert.True(largeMarkerInk > smallMarkerInk,
            $"Expected the larger imported marker to add ink ({largeMarkerInk} vs {smallMarkerInk}).");

        static int CountInk((int Width, int Height, byte[] Pixels) image, int left, int top, int right, int bottom)
        {
            var color = DefaultConnectorRgb;
            var count = 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var offset = (y * image.Width + x) * 3;
                if (image.Pixels[offset] == color.Red && image.Pixels[offset + 1] == color.Green
                    && image.Pixels[offset + 2] == color.Blue)
                    count++;
            }
            return count;
        }
    }

    [Fact]
    public void Diagram_ImportedArrowMarkerColorsRenderAndExplicitThemeOverridesThem()
    {
        const string style = "strokeColor=#101010;endArrow=block;endFillColor=#FF0000;endStrokeColor=#0000FF;";
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(240, 128) };
        var layout = new LocalFlowchartLayout(280, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var importedPixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        Assert.True(CountColor(importedPixels, (255, 0, 0), 200, 80, 240, 176) > 0,
            "The marker fill color should be visible inside the arrowhead.");
        Assert.True(CountColor(importedPixels, (0, 0, 255), 200, 80, 240, 176) > 0,
            "The marker outline color should be visible on the arrowhead boundary.");

        Assert.True(ChartThemeCatalog.TryGet("high-contrast", out var theme));
        var themedPixels = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout, theme: theme));
        Assert.Equal(0, CountColor(themedPixels, (255, 0, 0), 200, 80, 240, 176));
        Assert.Equal(0, CountColor(themedPixels, (0, 0, 255), 200, 80, 240, 176));

        static int CountColor((int Width, int Height, byte[] Pixels) image,
            (byte Red, byte Green, byte Blue) color, int left, int top, int right, int bottom)
        {
            var count = 0;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var offset = (y * image.Width + x) * 3;
                if (image.Pixels[offset] == color.Red && image.Pixels[offset + 1] == color.Green
                    && image.Pixels[offset + 2] == color.Blue)
                    count++;
            }
            return count;
        }
    }

    [Fact]
    public void Diagram_ClassicArrowKeepsItsRecessedNotch()
    {
        static byte[] Render(string marker)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"endArrow={marker};");
            var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
            var layout = new LocalFlowchartLayout(256, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var canvas = ChartThemeCatalog.Default.Canvas;
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(Render("block"), 178, 124));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(Render("classic"), 178, 124));
    }

    [Fact]
    public void Diagram_CrossingShortRouteGetsAnAdditionalClearDirectionCue()
    {
        var flow = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var crossing = new LocalFlowchartEdge("other-source", "other-target", null, 1, 1);
        LocalFlowchartLayoutPoint[] flowRoute =
        [
            new LocalFlowchartLayoutPoint(40, 128),
            .. Enumerable.Repeat(new LocalFlowchartLayoutPoint(55, 128), 198),
            new LocalFlowchartLayoutPoint(135, 128)
        ];
        var otherRoute = new[]
        {
            new LocalFlowchartLayoutPoint(50, 80),
            new LocalFlowchartLayoutPoint(50, 180)
        };
        var singleRoute = new LocalFlowchartLayout(200, 200, 0, [],
            [new(flow, flowRoute, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var crossingLayout = singleRoute with
        {
            Edges = [singleRoute.Edges[0], new(crossing, otherRoute, 0, 0, 0, 0, [])]
        };
        var canvas = ChartThemeCatalog.Default.Canvas;
        var plainPixel = ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(singleRoute), 80, 124);
        var crossingPixel = ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(crossingLayout), 80, 124);

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), plainPixel);
        Assert.Equal(DefaultConnectorRgb, crossingPixel);
    }

    [Fact]
    public void Diagram_ImportedStrokeColorAndWidthApplyToConnectorAndArrowhead()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;strokeWidth=7;endArrow=block;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((255, 0, 0), ReadPngPixel(png, 100, 125));
        Assert.Equal((255, 0, 0), ReadPngPixel(png, 200, 128));
    }

    [Fact]
    public void Diagram_WideOrthogonalStrokeUsesExactRectangleBounds()
    {
        var canvasColor = ChartThemeCatalog.Default.Canvas;
        var canvasRgb = (canvasColor.Red, canvasColor.Green, canvasColor.Blue);
        static byte[] Render(params LocalFlowchartLayoutPoint[] route)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: "strokeColor=#ff0000;strokeWidth=100;endArrow=none;");
            var layout = new LocalFlowchartLayout(300, 200, 0, [],
                [new(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var horizontal = Render(new(60, 75), new(210, 75));
        Assert.Equal((255, 0, 0), ReadPngPixel(horizontal, 10, 75));
        Assert.Equal((255, 0, 0), ReadPngPixel(horizontal, 259, 75));
        Assert.Equal(canvasRgb, ReadPngPixel(horizontal, 9, 75));
        Assert.Equal(canvasRgb, ReadPngPixel(horizontal, 260, 75));
        Assert.Equal(canvasRgb, ReadPngPixel(horizontal, 150, 24));
        Assert.Equal((255, 0, 0), ReadPngPixel(horizontal, 150, 124));
        Assert.Equal(canvasRgb, ReadPngPixel(horizontal, 150, 125));

        var vertical = Render(new(150, 60), new(150, 140));
        Assert.Equal((255, 0, 0), ReadPngPixel(vertical, 100, 100));
        Assert.Equal((255, 0, 0), ReadPngPixel(vertical, 199, 100));
        Assert.Equal(canvasRgb, ReadPngPixel(vertical, 99, 100));
        Assert.Equal(canvasRgb, ReadPngPixel(vertical, 200, 100));
        Assert.Equal(canvasRgb, ReadPngPixel(vertical, 150, 9));
        Assert.Equal((255, 0, 0), ReadPngPixel(vertical, 150, 189));
        Assert.Equal(canvasRgb, ReadPngPixel(vertical, 150, 190));
    }

    [Fact]
    public void Diagram_WideDiagonalStrokeUsesConstantWidthRasterFill()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#ff0000;strokeWidth=40;endArrow=none;");
        var layout = new LocalFlowchartLayout(200, 200, 0, [],
            [new(edge, [new(40, 40), new(160, 160)], 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvasColor = ChartThemeCatalog.Default.Canvas;
        var canvasRgb = (canvasColor.Red, canvasColor.Green, canvasColor.Blue);

        Assert.Equal((255, 0, 0), ReadPngPixel(png, 100, 100));
        Assert.Equal((255, 0, 0), ReadPngPixel(png, 100, 125));
        Assert.Equal(canvasRgb, ReadPngPixel(png, 100, 130));
    }

    [Fact]
    public void Diagram_WideDiagonalStrokeMatchesItsTiledCrop()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#ff0000;strokeWidth=40;endArrow=none;");
        var layout = new LocalFlowchartLayout(512, 256, 0, [],
            [new(edge, [new(30, 20), new(480, 230)], 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var full = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var tile = DecodePngPixels(LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(200, 0, 256, 256)).Png);

        Assert.Equal((256, 256), (tile.Width, tile.Height));
        for (var y = 0; y < tile.Height; y++)
        for (var x = 0; x < tile.Width; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var fullPixel = full.Pixels[(y * full.Width + x + 200) * 3 + channel];
            var tilePixel = tile.Pixels[(y * tile.Width + x) * 3 + channel];
            Assert.True(fullPixel == tilePixel,
                $"Pixel ({x},{y}), channel {channel} differs: full={fullPixel}, tile={tilePixel}.");
        }
    }

    [Fact]
    public void Diagram_ThinDiagonalStrokeMatchesItsTiledCrop()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#ff0000;strokeWidth=3;endArrow=none;");
        var layout = new LocalFlowchartLayout(512, 256, 0, [],
            [new(edge, [new(30, 20), new(480, 230)], 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var full = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var tile = DecodePngPixels(LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(200, 0, 256, 256)).Png);

        for (var y = 0; y < tile.Height; y++)
        for (var x = 0; x < tile.Width; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var fullPixel = full.Pixels[(y * full.Width + x + 200) * 3 + channel];
            var tilePixel = tile.Pixels[(y * tile.Width + x) * 3 + channel];
            Assert.True(fullPixel == tilePixel,
                $"Pixel ({x},{y}), channel {channel} differs: full={fullPixel}, tile={tilePixel}.");
        }

        var verticalTile = DecodePngPixels(LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(0, 80, 512, 176)).Png);
        Assert.Equal((512, 176), (verticalTile.Width, verticalTile.Height));
        for (var y = 0; y < verticalTile.Height; y++)
        for (var x = 0; x < verticalTile.Width; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var fullPixel = full.Pixels[((y + 80) * full.Width + x) * 3 + channel];
            var tilePixel = verticalTile.Pixels[(y * verticalTile.Width + x) * 3 + channel];
            Assert.True(fullPixel == tilePixel,
                $"Vertical crop pixel ({x},{y}), channel {channel} differs: full={fullPixel}, tile={tilePixel}.");
        }
    }

    [Theory]
    [InlineData(30, 20, 480, 230)]
    [InlineData(30, 230, 480, 20)]
    [InlineData(480, 20, 30, 230)]
    [InlineData(480, 230, 30, 20)]
    public void Diagram_TranslucentWideDiagonalMatchesTiledCropInEveryDirection(
        int startX, int startY, int endX, int endY)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#ff0000;strokeWidth=40;opacity=50;endArrow=none;");
        var layout = new LocalFlowchartLayout(512, 256, 0, [],
            [new(edge, [new(startX, startY), new(endX, endY)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);
        var full = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var tile = DecodePngPixels(LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(200, 0, 256, 256)).Png);

        for (var y = 0; y < tile.Height; y++)
        for (var x = 0; x < tile.Width; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var fullPixel = full.Pixels[(y * full.Width + x + 200) * 3 + channel];
            var tilePixel = tile.Pixels[(y * tile.Width + x) * 3 + channel];
            Assert.True(fullPixel == tilePixel,
                $"Route ({startX},{startY}) to ({endX},{endY}) differs at ({x},{y}), channel {channel}: full={fullPixel}, tile={tilePixel}.");
        }
    }

    [Fact]
    public void Diagram_ImportedStrokeWidthControlsOpenArrowOutline()
    {
        static byte[] Render(int strokeWidth)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"strokeColor=#FF0000;strokeWidth={strokeWidth};endArrow=open;");
            var layout = new LocalFlowchartLayout(256, 256, 0, [],
                [new LocalFlowchartLayoutEdge(edge,
                    [new(40, 128), new(200, 128)], 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var thin = Render(3);
        var thick = Render(7);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(thin, 187, 140));
        Assert.Equal((255, 0, 0), ReadPngPixel(thick, 187, 140));
    }

    [Fact]
    public void Diagram_DiagonalOpenArrowHonorsImportedStrokeWidth()
    {
        static (int Width, int Height, byte[] Pixels) Render(int strokeWidth)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"strokeColor=#ff0000;strokeWidth={strokeWidth};endArrow=open;");
            var layout = new LocalFlowchartLayout(220, 220, 0, [],
                [new(edge, [new(40, 40), new(160, 160)], 0, 0, 0, 0, [])],
                LocalFlowchartDirection.TopDown);
            return DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        }

        var narrow = Render(3);
        var wide = Render(7);
        var narrowArrowPixels = 0;
        var wideArrowPixels = 0;
        for (var y = 130; y < 162; y++)
        for (var x = 125; x < 162; x++)
        {
            var narrowIndex = (y * narrow.Width + x) * 3;
            var wideIndex = (y * wide.Width + x) * 3;
            if (narrow.Pixels[narrowIndex] == 255 && narrow.Pixels[narrowIndex + 1] == 0) narrowArrowPixels++;
            if (wide.Pixels[wideIndex] == 255 && wide.Pixels[wideIndex + 1] == 0) wideArrowPixels++;
        }

        Assert.True(wideArrowPixels > narrowArrowPixels,
            $"Expected a 7-pixel diagonal open marker to cover more pixels than the 3-pixel marker; narrow={narrowArrowPixels}, wide={wideArrowPixels}.");
    }

    [Fact]
    public void Diagram_ImportedRoundedConnectorRoundsOrthogonalBends()
    {
        static byte[] Render(bool rounded)
        {
            var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
                ImportedStyle: $"rounded={(rounded ? 1 : 0)};endArrow=none;");
            var route = new[] { new LocalFlowchartLayoutPoint(40, 40), new(120, 40), new(120, 120) };
            var layout = new LocalFlowchartLayout(180, 160, 0, [],
                [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var square = Render(rounded: false);
        var curved = Render(rounded: true);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(square, 120, 40));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(curved, 120, 40));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(curved, 117, 43));
    }

    [Fact]
    public void Diagram_ImportedNoneStrokeColorOmitsLineAndArrowhead()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=none;endArrow=block;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 100, 128));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 200, 128));
    }

    [Fact]
    public void Diagram_ImportedNodeFillStrokeAndFontColorsRenderIndependently()
    {
        var node = new LocalFlowchartNode("custom", LocalFlowchartNodeShape.Process, "A", 1, 0,
            ImportedStyle: "fillColor=#00FF00;strokeColor=#0000FF;fontColor=#FF0000;");
        var layout = new LocalFlowchartLayout(200, 128, 0,
            [new LocalFlowchartLayoutNode(node, 40, 32, 120, 60, ["A"], 0)], [],
            LocalFlowchartDirection.TopDown);

        var (width, _, pixels) = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        (byte Red, byte Green, byte Blue) Pixel(int x, int y)
        {
            var index = (y * width + x) * 3;
            return (pixels[index], pixels[index + 1], pixels[index + 2]);
        }

        Assert.Equal((0, 255, 0), Pixel(60, 62));
        Assert.Equal((0, 0, 255), Pixel(100, 32));
        Assert.Contains(Enumerable.Range(52, 20).SelectMany(y => Enumerable.Range(40, 120)
            .Select(x => Pixel(x, y))), pixel => pixel == (255, 0, 0));
    }

    [Fact]
    public void Diagram_ImportedNodeFontStyleAndAlignmentAffectRenderedText()
    {
        static byte[] Render(string? importedStyle)
        {
            var node = new LocalFlowchartNode("custom", LocalFlowchartNodeShape.Process, "BrownPants", 1, 0,
                ImportedStyle: importedStyle);
            var layout = new LocalFlowchartLayout(240, 128, 0,
                [new LocalFlowchartLayoutNode(node, 40, 32, 160, 60, ["BrownPants"], 0)], [],
                LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var regular = Render(null);
        Assert.NotEqual(regular, Render("fontStyle=7;"));
        Assert.NotEqual(regular, Render("align=left;verticalAlign=top;spacing=8;"));
    }

    [Fact]
    public void Diagram_RightAlignedBoldItalicTextStaysInsideNodeBounds()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "A", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;fontStyle=3;align=right;spacing=0;");
        var layout = new LocalFlowchartLayout(80, 64, 0,
            [new LocalFlowchartLayoutNode(node, 20, 10, 40, 40, ["A"], 0)], [],
            LocalFlowchartDirection.TopDown);
        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvas = ChartThemeCatalog.Default.Canvas;
        var canvasPixel = (canvas.Red, canvas.Green, canvas.Blue);

        for (var y = 0; y < 64; y++)
        for (var x = 60; x < 64; x++)
            Assert.Equal(canvasPixel, ReadPngPixel(png, x, y));
    }

    [Fact]
    public void Diagram_ImportedRoundedAndShadowStylesControlShapeAppearance()
    {
        static byte[] Render(string style)
        {
            var node = new LocalFlowchartNode("custom", LocalFlowchartNodeShape.Process, "", 1, 0,
                ImportedStyle: style);
            var layout = new LocalFlowchartLayout(180, 128, 0,
                [new LocalFlowchartLayoutNode(node, 20, 20, 100, 60, [], 0)], [],
                LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var squareNoShadow = Render("rounded=0;shadow=0;");
        var importedDefaults = Render("whiteSpace=wrap;html=0;");
        var roundedShadow = Render("rounded=1;shadow=1;");
        var border = ChartThemeCatalog.Default.Shape(LocalFlowchartNodeShape.Process).Stroke;
        var shadow = ChartThemeCatalog.Default.Shadow;
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((border.Red, border.Green, border.Blue), ReadPngPixel(squareNoShadow, 20, 20));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(roundedShadow, 20, 20));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(squareNoShadow, 90, 83));
        Assert.Equal((shadow.Red, shadow.Green, shadow.Blue), ReadPngPixel(roundedShadow, 90, 83));
        Assert.Equal(squareNoShadow, importedDefaults);
    }

    [Fact]
    public void Diagram_NarrowInputOutputShapeKeepsItsInsetPolygonInsideTheNode()
    {
        var node = new LocalFlowchartNode("data", LocalFlowchartNodeShape.InputOutput, "", 1, 0,
            ImportedStyle: "shadow=0;");
        var layout = new LocalFlowchartLayout(80, 80, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 20, 40, [], 0)], [],
            LocalFlowchartDirection.TopDown);
        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var fill = ChartThemeCatalog.Default.Shape(LocalFlowchartNodeShape.InputOutput).Fill;

        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(png, 30, 40));
        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(png, 31, 24));
    }

    [Fact]
    public void Diagram_SmallPersonShapeClampsItsCornerRadiusAndInsetStripe()
    {
        var node = new LocalFlowchartNode("person", LocalFlowchartNodeShape.Person, "", 1, 0,
            ImportedStyle: "shadow=0;fillColor=#00FF00;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(64, 64, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 10, 12, [], 0)], [],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 25, 26));
    }

    [Fact]
    public void Diagram_SmallRoundedProcessClampsItsInnerCornerRadius()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=1;shadow=0;fillColor=#00FF00;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(64, 64, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 12, 14, [], 0)], [],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)0, (byte)255, (byte)0), ReadPngPixel(png, 26, 27));
    }

    [Fact]
    public void Diagram_TinyDecisionInsetStaysWithinTheNodeBounds()
    {
        var node = new LocalFlowchartNode("decision", LocalFlowchartNodeShape.Decision, "", 1, 0,
            ImportedStyle: "shadow=0;fillColor=#FF0000;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(64, 64, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 2, 12, [], 0)], [],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 23, 26));
    }

    [Fact]
    public void Diagram_ImportedArcSizeControlsRoundedRectangleRadius()
    {
        static byte[] Render(string style)
        {
            var node = new LocalFlowchartNode("custom", LocalFlowchartNodeShape.Process, "", 1, 0,
                ImportedStyle: style);
            var layout = new LocalFlowchartLayout(180, 128, 0,
                [new LocalFlowchartLayoutNode(node, 20, 20, 100, 60, [], 0)], [],
                LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        var defaultRadius = Render("rounded=1;shadow=0;");
        var zeroArcSize = Render("rounded=1;arcSize=0;shadow=0;");
        var tinyArcSize = Render("rounded=1;arcSize=1;shadow=0;");
        var fractionalArcSize = Render("rounded=1;arcSize=15.5;shadow=0;");
        var roundedArcSize = Render("rounded=1;arcSize=16;shadow=0;");
        var absoluteArcSize = Render("rounded=1;absoluteArcSize=1;arcSize=20;shadow=0;");
        var defaultAbsoluteArcSize = Render("rounded=1;absoluteArcSize=1;shadow=0;");
        var largeRadius = Render("rounded=1;arcSize=50;shadow=0;");
        var canvas = ChartThemeCatalog.Default.Canvas;
        var border = ChartThemeCatalog.Default.Shape(LocalFlowchartNodeShape.Process).Stroke;
        var fill = ChartThemeCatalog.Default.Shape(LocalFlowchartNodeShape.Process).Fill;

        Assert.NotEqual(defaultRadius, zeroArcSize);
        Assert.NotEqual(fractionalArcSize, roundedArcSize);
        Assert.NotEqual(absoluteArcSize, defaultAbsoluteArcSize);
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(largeRadius, 30, 21));
        Assert.Equal((border.Red, border.Green, border.Blue), ReadPngPixel(defaultRadius, 30, 21));
        Assert.Equal((border.Red, border.Green, border.Blue), ReadPngPixel(zeroArcSize, 30, 21));
        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(zeroArcSize, 23, 23));
        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(tinyArcSize, 23, 23));
        Assert.NotEqual((fill.Red, fill.Green, fill.Blue), ReadPngPixel(defaultRadius, 23, 23));
        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(fractionalArcSize, 25, 25));
        Assert.NotEqual((fill.Red, fill.Green, fill.Blue), ReadPngPixel(roundedArcSize, 25, 25));
        Assert.NotEqual((fill.Red, fill.Green, fill.Blue), ReadPngPixel(absoluteArcSize, 25, 25));
        Assert.Equal((fill.Red, fill.Green, fill.Blue), ReadPngPixel(defaultAbsoluteArcSize, 25, 25));
    }

    [Fact]
    public void Diagram_ImportedSquareProcessStyleFillsAndOutlinesTheWholeRectangle()
    {
        var node = new LocalFlowchartNode("square", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;fillColor=#ffffff;strokeColor=#000000;");
        var layout = new LocalFlowchartLayout(140, 100, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 100, 60, [], 0)], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((255, 255, 255), ReadPngPixel(png, 60, 50));
        Assert.Equal((0, 0, 0), ReadPngPixel(png, 20, 50));
        Assert.Equal((0, 0, 0), ReadPngPixel(png, 119, 50));
    }

    [Fact]
    public void Diagram_TinyRadiusUnfilledProcessKeepsItsInteriorClear()
    {
        var node = new LocalFlowchartNode("outline", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=1;arcSize=1;shadow=0;fillColor=none;strokeColor=#000000;");
        var layout = new LocalFlowchartLayout(140, 100, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 100, 60, [], 0)], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 60, 50));
        Assert.Equal((0, 0, 0), ReadPngPixel(png, 20, 50));
    }

    [Fact]
    public void Layout_UsesImportedArcSizeForProcessTextClearance()
    {
        var node = new LocalFlowchartNode("process", LocalFlowchartNodeShape.Process, "A", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(20, 20, 100, 60),
            ImportedStyle: "rounded=1;arcSize=1;fillColor=none;strokeColor=#000000;"
                + "align=left;verticalAlign=top;spacing=3;");
        var document = new LocalFlowchartDocument("arc-label", "arc-label.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Single(layout.Nodes);
    }

    [Fact]
    public void Diagram_ImportedOpacityBlendsStrokeAndArrowheadAgainstCanvas()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;opacity=50;endArrow=block;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var expected = ((byte)251, (byte)125, (byte)126);

        Assert.Equal(expected, ReadPngPixel(png, 100, 128));
        Assert.Equal(expected, ReadPngPixel(png, 180, 128));
        Assert.Equal(expected, ReadPngPixel(png, 200, 128));
        Assert.NotEqual((canvas.Red, canvas.Green, canvas.Blue), expected);
    }

    [Fact]
    public void Diagram_ImportedVertexOpacityBlendsFillWithCanvas()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;opacity=50;fillColor=#FF0000;strokeColor=none;");
        var layout = new LocalFlowchartLayout(100, 80, 0,
            [new LocalFlowchartLayoutNode(node, 20, 10, 60, 60, [], 0)], [], LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)251, (byte)125, (byte)126), ReadPngPixel(png, 50, 40));
        Assert.NotEqual((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 50, 40));
    }

    [Fact]
    public void Diagram_ImportedVertexOpacityBlendsLabelOutsideNodeBounds()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process,
            "MMMMMMMMMM", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;opacity=50;fillColor=#FF0000;strokeColor=none;align=left;verticalAlign=top;spacing=0;");
        var layout = new LocalFlowchartLayout(220, 100, 0,
            [new LocalFlowchartLayoutNode(node, 50, 10, 60, 60, [node.Label], 0)], [],
            LocalFlowchartDirection.TopDown);
        var theme = ChartThemeCatalog.Default;
        var blendedText = ((byte)Math.Round((theme.Canvas.Red + theme.Text.Red) / 2d, MidpointRounding.AwayFromZero),
            (byte)Math.Round((theme.Canvas.Green + theme.Text.Green) / 2d, MidpointRounding.AwayFromZero),
            (byte)Math.Round((theme.Canvas.Blue + theme.Text.Blue) / 2d, MidpointRounding.AwayFromZero));

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Contains(Enumerable.Range(115, 100).SelectMany(x => Enumerable.Range(10, 24)
                .Select(y => ReadPngPixel(png, x, y))), pixel => pixel == blendedText);
    }

    [Fact]
    public void Diagram_ImportedVertexOpacityCompositesOverConnectorBeneathIt()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;opacity=50;fillColor=#00FF00;strokeColor=none;");
        var edge = new LocalFlowchartEdge("left", "right", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 100, 0,
            [new LocalFlowchartLayoutNode(node, 40, 30, 60, 60, [], 0)],
            [new LocalFlowchartLayoutEdge(edge, [new(20, 60), new(120, 60)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)128, (byte)0), ReadPngPixel(png, 70, 60));
    }

    [Fact]
    public void Diagram_ZeroOpacityVertexLeavesConnectorBeneathItVisible()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;opacity=0;fillColor=#00FF00;strokeColor=#0000FF;");
        var edge = new LocalFlowchartEdge("left", "right", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 100, 0,
            [new LocalFlowchartLayoutNode(node, 40, 30, 60, 60, [], 0)],
            [new LocalFlowchartLayoutEdge(edge, [new(20, 60), new(120, 60)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 70, 60));
    }

    [Fact]
    public void Diagram_HexagonNodeRendersItsFillAndSlantedBorder()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Hexagon, "", 1, 0,
            ImportedStyle: "shadow=0;fillColor=#FF0000;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(120, 100, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 80, 60, [], 0)], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 60, 50));
        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 21, 50));
    }

    [Fact]
    public void Diagram_TriangleNodeRendersItsFillAndPointedBorder()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Triangle, "", 1, 0,
            ImportedStyle: "shadow=0;fillColor=#FF0000;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(120, 100, 0,
            [new LocalFlowchartLayoutNode(node, 20, 10, 80, 80, [], 0)], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 60, 60));
        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 60, 11));
    }

    [Fact]
    public void Diagram_TrapezoidNodeRendersItsInsetTopAndFill()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Trapezoid, "", 1, 0,
            ImportedStyle: "shadow=0;fillColor=#FF0000;strokeColor=#0000FF;");
        var layout = new LocalFlowchartLayout(120, 100, 0,
            [new LocalFlowchartLayoutNode(node, 20, 20, 80, 60, [], 0)], [], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 60, 50));
        Assert.Equal(((byte)0, (byte)0, (byte)255), ReadPngPixel(png, 31, 50));
    }

    [Theory]
    [InlineData("InputOutput", 90, 210)]
    [InlineData("Hexagon", 100, 200)]
    [InlineData("Triangle", 75, 225)]
    [InlineData("Cloud", 92, 208)]
    [InlineData("Trapezoid", 90, 210)]
    public void Layout_NonRectangularNodeConnectorsStartAtVisibleShapeBoundary(
        string sourceShapeName, int expectedSourceX, int expectedTargetX)
    {
        var sourceShape = Enum.Parse<LocalFlowchartNodeShape>(sourceShapeName);
        var source = new LocalFlowchartNode("source", sourceShape, "A", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 100, 100));
        var target = new LocalFlowchartNode("target", sourceShape, "B", 2, 1,
            ImportedGeometry: new LocalFlowchartImportedGeometry(200, 0, 100, 100));
        var edge = new LocalFlowchartEdge("source", "target", null, 3, 0);
        var document = new LocalFlowchartDocument("boundary", "boundary.md", [source, target], [edge]);

        var layout = LocalFlowchartLayoutEngine.Create(document,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));

        Assert.True(layout.Edges[0].Route[0] == new LocalFlowchartLayoutPoint(expectedSourceX, 50),
            $"Shape {sourceShapeName} produced route {string.Join(";", layout.Edges[0].Route)}");
        Assert.Equal(new LocalFlowchartLayoutPoint(expectedTargetX, 50), layout.Edges[0].Route[^1]);
    }

    [Theory]
    [InlineData("Process", null, 97)]
    [InlineData("Person", null, 96)]
    [InlineData("Process", "rounded=1;arcSize=40;", 100)]
    [InlineData("Process", "rounded=1;arcSize=40;roundedPerimeter=0;", 100)]
    [InlineData("Process", "rounded=1;arcSize=40;roundedPerimeter=1;", 79)]
    public void Layout_ConnectorAttachmentHonorsRoundedPerimeterStyle(
        string shapeName, string? importedStyle, int expectedX)
    {
        var shape = Enum.Parse<LocalFlowchartNodeShape>(shapeName);
        var node = new LocalFlowchartNode("node", shape, "", 1, 0, ImportedStyle: importedStyle);
        var layoutNode = new LocalFlowchartLayoutNode(node, 0, 0, 100, 100, [], 0);

        var endpoint = LocalFlowchartLayoutEngine.ShapeBoundaryPoint(layoutNode, new(100, 5), new(150, 5));

        Assert.Equal(new LocalFlowchartLayoutPoint(expectedX, 5), endpoint);
    }

    [Fact]
    public void Layout_RoundedPerimeterDoesNotChangeVisibleNodeSilhouette()
    {
        var node = new LocalFlowchartLayoutNode(
            new LocalFlowchartNode("rounded", LocalFlowchartNodeShape.Process, "", 1, 0,
                ImportedStyle: "rounded=1;arcSize=40;roundedPerimeter=0;"),
            0, 0, 100, 100, [], 0);

        Assert.False(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(new(1, 1), new(1, 1), node));
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(new(50, 50), new(50, 50), node));
    }

    [Theory]
    [InlineData("Triangle")]
    [InlineData("Decision")]
    [InlineData("Start")]
    [InlineData("Hexagon")]
    public void Layout_RouteAvoidanceUsesNodeSilhouette(string shapeName)
    {
        var node = new LocalFlowchartLayoutNode(
            new LocalFlowchartNode("obstacle", Enum.Parse<LocalFlowchartNodeShape>(shapeName), "", 1, 0),
            0, 0, 100, 100, [], 0);

        Assert.False(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(new(0, 0), new(0, 0), node, 4));
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(new(40, 50), new(60, 50), node, 4));
    }

    [Fact]
    public void Layout_NodeSilhouetteChecksStayBoundedForVeryLongOrthogonalRoutes()
    {
        const int dimension = 100_000_000;
        var node = new LocalFlowchartLayoutNode(
            new("obstacle", LocalFlowchartNodeShape.Triangle, "", 1, 0),
            0, 0, dimension, dimension, [], 0);

        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(
            new(0, dimension / 2), new(dimension, dimension / 2), node));
        Assert.False(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(
            new(0, 0), new(1_000, 0), node));
        Assert.True(LocalFlowchartLayoutEngine.SegmentIntersectsNodeShape(
            new(0, 0), new(0, dimension), node));
    }

    [Fact]
    public void Diagram_ZeroOpacityCrossingEdgeAndLabelDoNotEraseVisibleRoute()
    {
        var visible = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var invisible = new LocalFlowchartEdge("top", "bottom", "hidden", 2, 0,
            ImportedStyle: "opacity=0;strokeColor=#0000FF;labelBackgroundColor=#00FF00;endArrow=block;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new LocalFlowchartLayoutEdge(visible, [new(20, 60), new(120, 60)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(invisible, [new(70, 20), new(70, 100)], 70, 60, 40, 20, ["hidden"])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)255, (byte)0, (byte)0), ReadPngPixel(png, 70, 60));
    }

    [Theory]
    [InlineData("Start", false)]
    [InlineData("Start", true)]
    [InlineData("Process", false)]
    [InlineData("Process", true)]
    [InlineData("Decision", false)]
    [InlineData("Decision", true)]
    [InlineData("InputOutput", false)]
    [InlineData("InputOutput", true)]
    [InlineData("Person", false)]
    [InlineData("Person", true)]
    [InlineData("Cloud", false)]
    [InlineData("Cloud", true)]
    [InlineData("Hexagon", false)]
    [InlineData("Hexagon", true)]
    [InlineData("Triangle", false)]
    [InlineData("Triangle", true)]
    [InlineData("Trapezoid", false)]
    [InlineData("Trapezoid", true)]
    [InlineData("End", false)]
    [InlineData("End", true)]
    public void Diagram_TransparentImportedNodeFillShowsConnectorUnderlay(string shapeName, bool overrideTheme)
    {
        var node = new LocalFlowchartLayoutNode(
            new("transparent", Enum.Parse<LocalFlowchartNodeShape>(shapeName), "", 1, 0,
                ImportedStyle: "fillColor=none;strokeColor=#000000;rounded=0;shadow=0;"),
            40, 40, 80, 60, [""], 0);
        var edge = new LocalFlowchartEdge("source", "target", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(160, 120, 0, [node],
            [new(edge, [new(20, 70), new(140, 70)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout,
            overrideTheme ? ChartThemeCatalog.Default : null);

        var expectedEdge = overrideTheme ? ChartThemeCatalog.Default.Connector : new ChartColor(255, 0, 0);
        Assert.Equal((expectedEdge.Red, expectedEdge.Green, expectedEdge.Blue), ReadPngPixel(png, 80, 70));
    }

    [Fact]
    public void Diagram_TranslucentCrossingEdgeBlendsWithExistingConnector()
    {
        var horizontal = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var vertical = new LocalFlowchartEdge("top", "bottom", null, 2, 0,
            ImportedStyle: "opacity=50;strokeColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new LocalFlowchartLayoutEdge(horizontal, [new(20, 50), new(120, 50)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(vertical, [new(70, 20), new(70, 100)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)0, (byte)128), ReadPngPixel(png, 70, 50));
    }

    [Theory]
    [InlineData(false, 50)]
    [InlineData(true, 54)]
    [InlineData(true, 53)]
    public void Diagram_TranslucentArrowheadDoesNotReblendItsConnectorAtCrossing(bool dashed, int crossingY)
    {
        var horizontal = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var vertical = new LocalFlowchartEdge("top", "bottom", null, 2, 0,
            ImportedStyle: $"opacity=50;strokeColor=#0000FF;endArrow=block;{(dashed ? "dashed=1;dashPattern=8 4;" : string.Empty)}");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new LocalFlowchartLayoutEdge(horizontal, [new(20, crossingY), new(120, crossingY)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(vertical, [new(70, 20), new(70, 60)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)0, (byte)128), ReadPngPixel(png, 70, crossingY));
    }

    [Fact]
    public void Diagram_TranslucentArrowheadRemainsVisibleAboveLaterConnector()
    {
        var arrow = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "opacity=50;strokeColor=#0000FF;endArrow=block;");
        var crossing = new LocalFlowchartEdge("top", "bottom", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(120, 100, 0, [],
        [
            new LocalFlowchartLayoutEdge(arrow, [new(20, 50), new(70, 50)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(crossing, [new(69, 20), new(69, 80)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)0, (byte)128), ReadPngPixel(png, 69, 50));
    }

    [Fact]
    public void Diagram_TranslucentEdgeLabelBackgroundBlendsWithExistingConnector()
    {
        var route = new LocalFlowchartEdge("left", "right", null, 1, 0,
            ImportedStyle: "strokeColor=#FF0000;endArrow=none;startArrow=none;");
        var label = new LocalFlowchartEdge("top", "bottom", "label", 2, 0,
            ImportedStyle: "opacity=50;strokeColor=none;labelBackgroundColor=#0000FF;endArrow=none;startArrow=none;");
        var layout = new LocalFlowchartLayout(140, 120, 0, [],
        [
            new LocalFlowchartLayoutEdge(route, [new(20, 60), new(120, 60)], 0, 0, 0, 0, []),
            new LocalFlowchartLayoutEdge(label, [new(70, 20), new(70, 100)], 70, 60, 24, 20, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)0, (byte)128), ReadPngPixel(png, 70, 60));
    }

    [Fact]
    public void Diagram_ImportedTranslucentArrowheadBlendsWithTheNodeUnderIt()
    {
        var node = new LocalFlowchartNode("target", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;fillColor=#00FF00;strokeColor=#0000FF;");
        var edge = new LocalFlowchartEdge("source", "target", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;opacity=50;endArrow=block;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0,
            [new LocalFlowchartLayoutNode(node, 180, 100, 80, 56, [], 1)],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)128, (byte)0), ReadPngPixel(png, 200, 128));
    }

    [Fact]
    public void Diagram_TranslucentOpenArrowTipBlendsWithNodeOnlyOnce()
    {
        var node = new LocalFlowchartNode("target", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;fillColor=#00FF00;strokeColor=#0000FF;");
        var edge = new LocalFlowchartEdge("source", "target", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;opacity=50;endArrow=open;");
        var layout = new LocalFlowchartLayout(256, 256, 0,
            [new LocalFlowchartLayoutNode(node, 180, 100, 80, 56, [], 1)],
            [new LocalFlowchartLayoutEdge(edge, [new(40, 128), new(200, 128)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)128, (byte)128, (byte)0), ReadPngPixel(png, 200, 128));
    }

    [Fact]
    public void Diagram_TranslucentArrowDoesNotMistakeMatchingNodeFillForItsConnectorStroke()
    {
        var canvas = ChartThemeCatalog.Default.Canvas;
        static byte Half(byte channel) => (byte)Math.Round(channel / 2d, MidpointRounding.AwayFromZero);
        var matchingRed = (byte)Math.Round((255 + canvas.Red) / 2d, MidpointRounding.AwayFromZero);
        var matchingGreen = Half(canvas.Green);
        var matchingBlue = Half(canvas.Blue);
        var matchingFill = $"#{matchingRed:X2}{matchingGreen:X2}{matchingBlue:X2}";
        var node = new LocalFlowchartNode("target", LocalFlowchartNodeShape.Process, "", 1, 0,
            ImportedStyle: $"rounded=0;shadow=0;fillColor={matchingFill};strokeColor=#0000FF;");
        var edge = new LocalFlowchartEdge("source", "target", null, 2, 0,
            ImportedStyle: "strokeColor=#FF0000;opacity=50;endArrow=block;");
        var layout = new LocalFlowchartLayout(256, 256, 0,
            [new LocalFlowchartLayoutNode(node, 180, 100, 80, 56, [], 1)],
            [new LocalFlowchartLayoutEdge(edge, [new(40, 128), new(200, 128)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(((byte)Math.Round((255 + matchingRed) / 2d, MidpointRounding.AwayFromZero),
            Half(matchingGreen), Half(matchingBlue)), ReadPngPixel(png, 200, 128));
    }

    [Fact]
    public void Diagram_ImportedDashPatternRendersAlternatingInkAndGaps()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "dashed=1;dashPattern=8 8;endArrow=none;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 128), new LocalFlowchartLayoutPoint(200, 128) };
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 44, 128));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 52, 128));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 60, 128));
    }

    [Fact]
    public void Diagram_ImportedDashPatternContinuesAcrossRouteBends()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "dashed=1;dashPattern=8 8;endArrow=none;");
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(40, 128),
            new LocalFlowchartLayoutPoint(50, 128),
            new LocalFlowchartLayoutPoint(50, 138)
        };
        var layout = new LocalFlowchartLayout(100, 180, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var canvas = ChartThemeCatalog.Default.Canvas;

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 50, 130));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 50, 137));
    }

    [Fact]
    public void Diagram_RoundedDashedRouteMatchesItsTiledCrop()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "rounded=1;dashed=1;dashPattern=8 8;endArrow=none;");
        var route = new[] { new LocalFlowchartLayoutPoint(40, 40), new(120, 40), new(120, 140) };
        var layout = new LocalFlowchartLayout(180, 180, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var full = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var tile = DecodePngPixels(LocalFlowchartPngRenderer.RenderTile(layout,
            new LocalFlowchartPngRenderer.TileRegion(80, 0, 100, 180)).Png);

        Assert.Equal((100, 180), (tile.Width, tile.Height));
        for (var y = 0; y < tile.Height; y++)
        for (var x = 0; x < tile.Width; x++)
        for (var channel = 0; channel < 3; channel++)
        {
            var fullPixel = full.Pixels[(y * full.Width + x + 80) * 3 + channel];
            var tilePixel = tile.Pixels[(y * tile.Width + x) * 3 + channel];
            Assert.True(fullPixel == tilePixel,
                $"Pixel ({x},{y}), channel {channel} differs: full={fullPixel}, tile={tilePixel}.");
        }
    }

    [Fact]
    public void Diagram_ImportedEdgeLabelColorsRenderInPng()
    {
        var edge = new LocalFlowchartEdge("source", "target", "A", 1, 0,
            ImportedStyle: "fontColor=#FF0000;labelBackgroundColor=#00FF00;endArrow=none;");
        var route = new[] { new LocalFlowchartLayoutPoint(20, 64), new LocalFlowchartLayoutPoint(180, 64) };
        var layout = new LocalFlowchartLayout(200, 128, 0, [],
            [new LocalFlowchartLayoutEdge(edge, route, 100, 64, 60, 28, ["A"])],
            LocalFlowchartDirection.TopDown);

        var (width, _, pixels) = DecodePngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        (byte Red, byte Green, byte Blue) Pixel(int x, int y)
        {
            var index = (y * width + x) * 3;
            return (pixels[index], pixels[index + 1], pixels[index + 2]);
        }

        Assert.Equal((0, 255, 0), Pixel(75, 64));
        Assert.Contains(Enumerable.Range(50, 28).SelectMany(y => Enumerable.Range(70, 60)
            .Select(x => Pixel(x, y))), pixel => pixel == (255, 0, 0));
    }

    [Theory]
    [InlineData("fontStyle=1;")]
    [InlineData("fontStyle=2;")]
    [InlineData("fontStyle=4;")]
    public void Diagram_ImportedEdgeLabelFontStyleAffectsRasterText(string style)
    {
        static byte[] Render(string? importedStyle)
        {
            var edge = new LocalFlowchartEdge("source", "target", "A", 1, 0,
                ImportedStyle: $"{importedStyle}endArrow=none;");
            var layout = new LocalFlowchartLayout(200, 128, 0, [],
                [new LocalFlowchartLayoutEdge(edge, [new(20, 64), new(180, 64)], 100, 64, 60, 28, ["A"])],
                LocalFlowchartDirection.TopDown);
            return LocalFlowchartPngRenderer.RenderLayout(layout);
        }

        Assert.NotEqual(Render(null), Render(style));
    }

    [Fact]
    public void Diagram_EdgeLabelsRenderAboveLaterCrossingConnectors()
    {
        var layout = new LocalFlowchartLayout(200, 128, 0, [],
        [
            new LocalFlowchartLayoutEdge(new("a", "b", "flow", 1, 0),
                [new(20, 64), new(180, 64)], 100, 64, 100, 28, ["flow"]),
            new LocalFlowchartLayoutEdge(new("c", "d", null, 2, 1),
                [new(20, 64), new(180, 64)], 0, 0, 0, 0, [])
        ], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var labelBackground = ChartThemeCatalog.Default.EdgeLabelBackground;

        Assert.Equal((labelBackground.Red, labelBackground.Green, labelBackground.Blue), ReadPngPixel(png, 60, 64));
    }

    [Fact]
    public void Layout_EdgeLabelClearanceIncludesUnrelatedConnectorStrokeWidth()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(20, 120), new LocalFlowchartLayoutPoint(180, 120) };
        var regular = new LocalFlowchartLayoutEdge(new("a", "b", null, 1, 0), route,
            0, 0, 0, 0, []);
        var thick = regular with
        {
            Edge = regular.Edge with { ImportedStyle = "strokeWidth=100;endArrow=none;" }
        };

        Assert.True(LocalFlowchartLayoutEngine.LabelAvoidsConnectorRoute(regular, 90, 90, 110, 110));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsConnectorRoute(thick, 90, 90, 110, 110));
    }

    [Fact]
    public void Layout_EdgeLabelAvoidsAnotherConnectorsEndpointArrowhead()
    {
        var labelEdge = new LocalFlowchartLayoutEdge(new("label-source", "label-target", "Continue", 1, 0,
                ImportedStyle: "endArrow=none;"), [new(20, 100), new(180, 100)], 120, 70, 40, 20, ["Continue"]);
        var arrowEdge = new LocalFlowchartLayoutEdge(new("arrow-source", "arrow-target", null, 2, 1),
            [new(20, 50), new(100, 50)], 0, 0, 0, 0, []);
        var edges = new[] { labelEdge, arrowEdge };
        var layout = new LocalFlowchartLayout(200, 128, 0, [], edges, LocalFlowchartDirection.TopDown);
        var obstacles = new LocalFlowchartSpatialIndex(layout);

        Assert.True(LocalFlowchartLayoutEngine.LabelAvoidsConnectorRoute(arrowEdge, 100, 60, 140, 80));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(arrowEdge, 100, 60, 140, 80));
        Assert.False(LocalFlowchartLayoutEngine.LabelFits(120, 70, labelEdge, 0, edges, [], obstacles,
            new LocalFlowchartLabelBoundsIndex(), 200, 128));
    }

    [Fact]
    public void Layout_RoundedConnectorClearanceMatchesRenderedCornerGeometry()
    {
        var route = new[]
        {
            new LocalFlowchartLayoutPoint(100, 100),
            new LocalFlowchartLayoutPoint(200, 100),
            new LocalFlowchartLayoutPoint(200, 200)
        };
        var sharp = new LocalFlowchartLayoutEdge(new("a", "b", null, 1, 0), route,
            0, 0, 0, 0, []);
        var rounded = sharp with { Edge = sharp.Edge with { ImportedStyle = "rounded=1;" } };

        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsConnectorRoute(sharp, 202, 96, 206, 99));
        Assert.True(LocalFlowchartLayoutEngine.LabelAvoidsConnectorRoute(rounded, 202, 96, 206, 99));
    }

    [Fact]
    public void Layout_TransparentEdgeLabelCannotFallBackOverItsOwnConnector()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(20, 64), new LocalFlowchartLayoutPoint(180, 64) };
        var transparent = new LocalFlowchartLayoutEdge(
            new("a", "b", "label", 1, 0, ImportedStyle: "labelBackgroundColor=none;"), route,
            100, 64, 60, 28, ["label"]);
        var opaque = transparent with
        {
            Edge = transparent.Edge with { ImportedStyle = "labelBackgroundColor=#ffffff;" }
        };
        var layout = new LocalFlowchartLayout(200, 128, 0, [], [transparent], LocalFlowchartDirection.TopDown);
        var index = new LocalFlowchartSpatialIndex(layout);
        var placed = new LocalFlowchartLabelBoundsIndex();

        Assert.False(LocalFlowchartLayoutEngine.LabelFits(100, 64, transparent, 0, [transparent], [], index, placed, 200, 128));
        Assert.True(LocalFlowchartLayoutEngine.LabelFits(100, 64, opaque, 0, [opaque], [], index, placed, 200, 128));
    }

    [Fact]
    public void Layout_UnfilledCloudUsesTextBoundsWithoutRequiringALabelPanel()
    {
        var node = new LocalFlowchartNode("cloud", LocalFlowchartNodeShape.Cloud, "ABCD", 1, 0,
            ImportedGeometry: new(100, 100, 140, 100),
            ImportedStyle: "shape=cloud;perimeter=cloudPerimeter;fillColor=none;strokeColor=#000000;");
        var document = new LocalFlowchartDocument("cloud-label", "cloud-label.drawio", [node], []);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Single(layout.Nodes);
        var filled = document with
        {
            Nodes = [node with { ImportedStyle = "shape=cloud;perimeter=cloudPerimeter;fillColor=#ffffff;strokeColor=#000000;" }]
        };
        Assert.Throws<LocalFlowchartFormatException>(() => LocalFlowchartLayoutEngine.Create(filled));
    }

    [Fact]
    public void Diagram_EdgeLabelsRenderAboveEndpointArrowheads()
    {
        var edge = new LocalFlowchartEdge("a", "b", "ok", 1, 0);
        var layout = new LocalFlowchartLayout(200, 128, 0, [],
            [new LocalFlowchartLayoutEdge(edge, [new(20, 64), new(180, 64)], 160, 64, 100, 28, ["ok"])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var labelBackground = ChartThemeCatalog.Default.EdgeLabelBackground;

        Assert.Equal((labelBackground.Red, labelBackground.Green, labelBackground.Blue), ReadPngPixel(png, 180, 64));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("#ffffff")]
    public void Diagram_NoneEdgeLabelFontColorUsesDefaultTextColor(string backgroundColor)
    {
        var edge = new LocalFlowchartEdge("a", "b", "label", 1, 0,
            ImportedStyle: $"labelBackgroundColor={backgroundColor};endArrow=none;");
        var withDefaultFont = new LocalFlowchartLayout(240, 128, 0, [],
            [new(edge, [new(20, 64), new(220, 64)], 120, 64, 80, 28, ["label"])],
            LocalFlowchartDirection.TopDown);
        var withNoneFont = withDefaultFont with
        {
            Edges = [withDefaultFont.Edges[0] with
            {
                Edge = edge with { ImportedStyle = $"fontColor=none;labelBackgroundColor={backgroundColor};endArrow=none;" }
            }]
        };

        Assert.Equal(LocalFlowchartPngRenderer.RenderLayout(withDefaultFont),
            LocalFlowchartPngRenderer.RenderLayout(withNoneFont));
    }

    [Fact]
    public void Layout_EdgeLabelPlacementKeepsEndpointArrowheadBoundsClear()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(20, 64), new LocalFlowchartLayoutPoint(180, 64) };
        var endArrow = new LocalFlowchartLayoutEdge(new("a", "b", "ok", 1, 0), route,
            160, 64, 60, 28, ["ok"]);
        var startArrow = endArrow with
        {
            Edge = endArrow.Edge with { ImportedStyle = "endArrow=none;startArrow=block;" }
        };

        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(endArrow, 150, 50, 210, 78));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(startArrow, -10, 50, 50, 78));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(endArrow, 150, 60, 154, 64));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(startArrow, 46, 60, 50, 64));
        Assert.True(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(endArrow, 80, 50, 140, 78));
    }

    [Fact]
    public void Layout_EdgeLabelClearanceIncludesCirclePlusArrowExtension()
    {
        var endArrow = new LocalFlowchartLayoutEdge(new("a", "b", "label", 1, 0,
            ImportedStyle: "endArrow=circlePlus;"),
            [new(0, 100), new(100, 100)], 0, 0, 0, 0, []);
        var startArrow = endArrow with
        {
            Edge = endArrow.Edge with { ImportedStyle = "endArrow=none;startArrow=circlePlus;" },
            Route = [new(100, 100), new(200, 100)]
        };

        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(endArrow, 55, 95, 60, 105));
        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(startArrow, 140, 95, 150, 105));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Layout_EdgeLabelClearanceIncludesImportedArrowStrokeWidth(bool atStart)
    {
        var route = new[] { new LocalFlowchartLayoutPoint(20, 64), new LocalFlowchartLayoutPoint(180, 64) };
        var style = atStart
            ? "endArrow=none;startArrow=open;strokeWidth=80;"
            : "endArrow=open;strokeWidth=80;";
        var edge = new LocalFlowchartLayoutEdge(new("a", "b", "label", 1, 0, ImportedStyle: style), route,
            100, 64, 40, 24, ["label"]);
        var (left, right) = atStart ? (60, 80) : (120, 140);

        Assert.False(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(edge, left, 58, right, 70));
        Assert.True(LocalFlowchartLayoutEngine.LabelAvoidsEndpointArrowheads(edge, 95, 58, 105, 70));
    }

    [Fact]
    public void Layout_LabelCandidatesSearchBeyondNinetySixPixels()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(100, 100), new LocalFlowchartLayoutPoint(500, 100) };

        var candidates = LocalFlowchartLayoutEngine.LabelCandidates(route, 80, 24, 300, preferOffRoute: false);

        Assert.Contains(candidates, point => point.X > 396 || point.X < 204);
    }

    [Fact]
    public void Layout_LabelCandidateSearchRemainsBoundedForLongImportedSegments()
    {
        var route = new[] { new LocalFlowchartLayoutPoint(100, 100), new LocalFlowchartLayoutPoint(1_000_000_100, 100) };

        var candidates = LocalFlowchartLayoutEngine.LabelCandidates(route, 80, 24, 1_000_000_000, preferOffRoute: false)
            .ToArray();

        Assert.Contains(candidates, point => point.X > 500_000);
        Assert.True(candidates.Length < 1_200, $"Generated {candidates.Length} label candidates for one segment.");
    }

    [Fact]
    public void Diagram_ArrowDirectionSkipsDuplicateImportedTargetWaypoints()
    {
        var document = new LocalFlowchartDocument("duplicate-target", "duplicate-target.drawio",
            [new("source", LocalFlowchartNodeShape.Start, "Begin", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Continue", 2, 1)],
            [new("source", "target", null, 3, 0)]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var edge = layout.Edges.Single();
        var tip = edge.Route[^1];
        var routeWithDuplicateTip = edge.Route.Append(tip).ToArray();
        var duplicateLayout = layout with { Edges = [edge with { Route = routeWithDuplicateTip }] };

        Assert.Equal(edge.Route[^2], LocalFlowchartPngRenderer.FindPreviousDistinctPoint(routeWithDuplicateTip));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(
            LocalFlowchartPngRenderer.RenderLayout(duplicateLayout), tip.X + 6, tip.Y - 11));
    }

    [Fact]
    public void Diagram_ArrowheadFollowsDiagonalImportedRouteSegment()
    {
        var document = new LocalFlowchartDocument("diagonal-arrow", "diagonal-arrow.drawio",
            [new("source", LocalFlowchartNodeShape.Start, "Begin", 1, 0),
                new("target", LocalFlowchartNodeShape.Process, "Continue", 2, 1)],
            [new("source", "target", null, 3, 0)]);
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var edge = layout.Edges.Single();
        var tip = edge.Route[^1];
        var route = edge.Route.ToArray();
        route[^2] = new LocalFlowchartLayoutPoint(tip.X - 100, tip.Y - 100);
        var diagonalLayout = layout with { Edges = [edge with { Route = route }] };
        var png = LocalFlowchartPngRenderer.RenderLayout(diagonalLayout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X, tip.Y));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, tip.X - 12, tip.Y - 4));
    }

    [Fact]
    public void Diagram_ShortEndpointArrowStaysOnItsFinalSegment()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var layout = new LocalFlowchartLayout(200, 150, 0, [],
            [new(edge, [new(100, 100), new(140, 100), new(140, 106)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, 137, 101));
        var canvas = ChartThemeCatalog.Default.Canvas;
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 140, 94));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagram_ShortEndpointArrowGetsDirectionCueOnLongClearSegment(bool atStart)
    {
        LocalFlowchartLayoutPoint[] route = atStart
            ? new[] { new LocalFlowchartLayoutPoint(100, 100), new(100, 106), new(140, 106) }
            : [new(100, 100), new(140, 100), new(140, 106)];
        var style = atStart ? "endArrow=none;startArrow=block;" : null;
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
        var layout = new LocalFlowchartLayout(200, 150, 0, [],
            [new(edge, route, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var cuePixel = atStart ? (128, 102) : (112, 96);

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(png, cuePixel.Item1, cuePixel.Item2));
    }

    [Fact]
    public void Diagram_OverlappingEndpointArrowsGetAdditionalDirectionCues()
    {
        var firstEdge = new LocalFlowchartEdge("first", "target", null, 1, 0);
        var firstRoute = new[]
        {
            new LocalFlowchartLayoutPoint(20, 50), new(80, 50), new(80, 80)
        };
        var targetNode = new LocalFlowchartLayoutNode(
            new("target", LocalFlowchartNodeShape.Process, "", 1, 0), 80, 80, 20, 20, [], 0);
        var singleEdge = new LocalFlowchartLayout(120, 110, 0, [targetNode],
            [new(firstEdge, firstRoute, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var overlappingEdge = new LocalFlowchartEdge("second", "target", null, 2, 1);
        var overlapping = singleEdge with
        {
            Edges =
            [
                new(firstEdge, firstRoute, 0, 0, 0, 0, []),
                new(overlappingEdge,
                    [new(30, 80), new(80, 80)], 0, 0, 0, 0, [])
            ]
        };
        var hiddenEdge = overlappingEdge with { ImportedStyle = "strokeColor=none;" };
        var hiddenOverlap = singleEdge with
        {
            Edges =
            [
                new(firstEdge, firstRoute, 0, 0, 0, 0, []),
                new(hiddenEdge, [new(30, 80), new(80, 80)], 0, 0, 0, 0, [])
            ]
        };

        var canvas = ChartThemeCatalog.Default.Canvas;
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue),
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(singleEdge), 42, 46));
        Assert.Equal(DefaultConnectorRgb,
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(overlapping), 42, 46));
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue),
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(hiddenOverlap), 42, 46));
        Assert.Equal(ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(singleEdge, ChartThemeCatalog.Default), 42, 46),
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(hiddenOverlap, ChartThemeCatalog.Default), 42, 46));

        var startStyle = "endArrow=none;startArrow=block;";
        var firstStartEdge = new LocalFlowchartEdge("source", "first", null, 1, 0, ImportedStyle: startStyle);
        var firstStartRoute = new[]
        {
            new LocalFlowchartLayoutPoint(80, 70), new(80, 50), new(20, 50)
        };
        var sourceNode = new LocalFlowchartLayoutNode(
            new("source", LocalFlowchartNodeShape.Process, "", 1, 0), 70, 70, 20, 20, [], 0);
        var singleStart = new LocalFlowchartLayout(120, 110, 0, [sourceNode],
            [new(firstStartEdge, firstStartRoute, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var secondStartEdge = new LocalFlowchartEdge("source", "second", null, 2, 1, ImportedStyle: startStyle);
        var overlappingStart = singleStart with
        {
            Edges =
            [
                new(firstStartEdge, firstStartRoute, 0, 0, 0, 0, []),
                new(secondStartEdge, [new(80, 70), new(80, 50), new(100, 50)], 0, 0, 0, 0, [])
            ]
        };
        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue),
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(singleStart), 42, 46));
        Assert.Equal(DefaultConnectorRgb,
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(overlappingStart), 42, 46));
    }

    [Theory]
    [InlineData("oval")]
    [InlineData("circle")]
    [InlineData("halfCircle")]
    [InlineData("circlePlus")]
    [InlineData("cross")]
    [InlineData("box")]
    [InlineData("baseDash")]
    [InlineData("dash")]
    [InlineData("ERone")]
    [InlineData("ERmany")]
    [InlineData("ERmandOne")]
    [InlineData("ERoneToMany")]
    [InlineData("ERzeroToMany")]
    [InlineData("ERzeroToOne")]
    public void Diagram_NondirectionalEndpointMarkerGetsDirectionalSecondaryCue(string marker)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: $"endArrow={marker};");
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new(edge, [new(40, 128), new(200, 128)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        Assert.Equal(DefaultConnectorRgb,
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(layout), 110, 123));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagram_ShortNondirectionalEndpointMarkerGetsDirectionalSecondaryCue(bool atStart)
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: atStart ? "endArrow=none;startArrow=circle;" : "endArrow=circle;");
        var layout = new LocalFlowchartLayout(140, 150, 0, [],
            [new(edge, [new(40, 75), new(100, 75)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        Assert.Equal(DefaultConnectorRgb,
            ReadPngPixel(LocalFlowchartPngRenderer.RenderLayout(layout), atStart ? 80 : 60, 70));
    }

    [Fact]
    public void Diagram_WideSecondaryArrowCueAvoidsNearbyNodeUsingStrokeBounds()
    {
        var node = new LocalFlowchartLayoutNode(
            new("obstacle", LocalFlowchartNodeShape.Start, "", 1, 0), 40, 70, 20, 20, [], 0);
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0,
            ImportedStyle: "endArrow=open;strokeWidth=50;");
        var layout = new LocalFlowchartLayout(120, 160, 0, [node],
            [new(edge, [new(20, 100), new(80, 100), new(80, 106)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var png = LocalFlowchartPngRenderer.RenderLayout(layout);
        var canvas = ChartThemeCatalog.Default.Canvas;

        Assert.Equal((canvas.Red, canvas.Green, canvas.Blue), ReadPngPixel(png, 34, 65));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagram_ArrowheadUsesFullStraightApproachAcrossCollinearWaypoints(bool atStart)
    {
        var style = atStart ? "endArrow=none;startArrow=block;" : null;
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0, ImportedStyle: style);
        var straightRoute = new[] { new LocalFlowchartLayoutPoint(100, 100), new(140, 100) };
        var splitRoute = new[] { new LocalFlowchartLayoutPoint(100, 100), new(139, 100), new(140, 100) };
        var straight = new LocalFlowchartLayout(200, 150, 0, [],
            [new(edge, straightRoute, 0, 0, 0, 0, [])], LocalFlowchartDirection.TopDown);
        var split = straight with { Edges = [new(edge, splitRoute, 0, 0, 0, 0, [])] };

        Assert.Equal(LocalFlowchartPngRenderer.RenderLayout(straight), LocalFlowchartPngRenderer.RenderLayout(split));
    }

    [Fact]
    public void Diagram_TileRendererClipsExtremeDiagonalRouteToTile()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var layout = new LocalFlowchartLayout(256, 256, 0, [],
            [new(edge, [new(-1_900_000_000, -1_900_000_000), new(1_900_000_000, 1_900_000_000)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.TopDown);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout, new(0, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 128, 128));
    }

    [Fact]
    public void Diagram_TileRouteFragmentShowsDirectionTowardOffTileTarget()
    {
        var document = new LocalFlowchartDocument("tile-direction", "tile-direction.md",
            [new("source", LocalFlowchartNodeShape.Process, "Source", 1, 0,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(100, 100, 140, 80)),
                new("target", LocalFlowchartNodeShape.Process, "Target", 2, 1,
                    ImportedGeometry: new LocalFlowchartImportedGeometry(3_000, 100, 140, 80))],
            [new("source", "target", null, 3, 0)]);
        var layout = LocalFlowchartLayoutEngine.Create(document,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        var tile = LocalFlowchartPngRenderer.RenderTile(layout, new(500, 0, 256, 300));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 234, 150));

        var undirectedDocument = document with
        {
            Edges = [document.Edges[0] with { ImportedStyle = "endArrow=none;startArrow=block;" }]
        };
        var undirectedLayout = LocalFlowchartLayoutEngine.Create(undirectedDocument,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        var undirectedTile = LocalFlowchartPngRenderer.RenderTile(undirectedLayout, new(500, 0, 256, 300));
        var background = ChartThemeCatalog.Default.Canvas;
        Assert.Equal((background.Red, background.Green, background.Blue), ReadPngPixel(undirectedTile.Png, 234, 150));

        var nearTargetDocument = document with
        {
            Nodes = [document.Nodes[0], document.Nodes[1] with
            {
                ImportedGeometry = new LocalFlowchartImportedGeometry(770, 100, 140, 80)
            }]
        };
        var nearTargetLayout = LocalFlowchartLayoutEngine.Create(nearTargetDocument,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        var nearTargetTile = LocalFlowchartPngRenderer.RenderTile(nearTargetLayout, new(500, 0, 256, 300));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(nearTargetTile.Png, 240, 146));

        var justOffTileDocument = document with
        {
            Nodes = [document.Nodes[0], document.Nodes[1] with
            {
                ImportedGeometry = new LocalFlowchartImportedGeometry(777, 100, 140, 80)
            }]
        };
        var justOffTileLayout = LocalFlowchartLayoutEngine.Create(justOffTileDocument,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        var justOffTile = LocalFlowchartPngRenderer.RenderTile(justOffTileLayout, new(500, 0, 256, 300));
        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(justOffTile.Png, 240, 146));
    }

    [Fact]
    public void Diagram_TiledShortRouteFragmentShowsScaledDirectionCue()
    {
        var edge = new LocalFlowchartEdge("source", "target", null, 1, 0);
        var layout = new LocalFlowchartLayout(4_000, 256, 0, [],
            [new(edge, [new(936, 140), new(3_000, 140)], 0, 0, 0, 0, [])],
            LocalFlowchartDirection.LeftToRight);

        var tile = LocalFlowchartPngRenderer.RenderTile(layout, new(700, 0, 256, 256));

        Assert.Equal(DefaultConnectorRgb, ReadPngPixel(tile.Png, 237, 148));
    }

    [Fact]
    public void Diagram_PngUnicodeFallbackFoldsAccentsAndKeepsUnsupportedGlyphsBounded()
    {
        Assert.Equal("Ae?B", new string(LocalFlowchartPngRenderer.RenderableCharacters("Aé😀B").ToArray()));
        Assert.Equal("cafe", new string(LocalFlowchartPngRenderer.RenderableCharacters("café").ToArray()));
        Assert.Equal("cafe", new string(LocalFlowchartPngRenderer.RenderableCharacters("cafe\u0301").ToArray()));
        Assert.Equal(16, LocalFlowchartPngRenderer.RenderedTextWidth("é"));
        Assert.Equal(16, LocalFlowchartPngRenderer.RenderedTextWidth("e\u0301"));
        Assert.Equal("?", new string(LocalFlowchartPngRenderer.RenderableCharacters("\u0001").ToArray()));
        Assert.Equal(16, LocalFlowchartPngRenderer.RenderedTextWidth("😀"));
        Assert.Equal(32, LocalFlowchartPngRenderer.RenderedTextWidth("AB"));

        var composedDocument = new LocalFlowchartDocument("accent-equivalence", "accent.md",
            [new("source", LocalFlowchartNodeShape.Process, "café", 1, 0),
                new("target", LocalFlowchartNodeShape.End, "Done", 2, 1)],
            [new("source", "target", "café", 3, 0)]);
        var decomposedDocument = composedDocument with
        {
            Nodes = [composedDocument.Nodes[0] with { Label = "cafe\u0301" }, composedDocument.Nodes[1]],
            Edges = [composedDocument.Edges[0] with { Label = "cafe\u0301" }]
        };
        var composedLayout = LocalFlowchartLayoutEngine.Create(composedDocument);
        var decomposedLayout = LocalFlowchartLayoutEngine.Create(decomposedDocument);
        Assert.Equal((composedLayout.Width, composedLayout.Height,
            composedLayout.Node("source").Width, composedLayout.Node("source").Height),
            (decomposedLayout.Width, decomposedLayout.Height,
                decomposedLayout.Node("source").Width, decomposedLayout.Node("source").Height));
        Assert.Equal(LocalFlowchartPngRenderer.RenderLayout(composedLayout),
            LocalFlowchartPngRenderer.RenderLayout(decomposedLayout));
    }

    [Fact]
    public void Layout_WrapsUnicodeWordsWithoutSplittingSurrogatesOrCombiningClusters()
    {
        var label = "A" + string.Concat(Enumerable.Repeat("😀", 24));
        var expectedGlyphCount = label.EnumerateRunes().Count();
        var document = new LocalFlowchartDocument("unicode-wrap", "unicode-wrap.md",
            [new("source", LocalFlowchartNodeShape.Process, label, 1, 0),
                new("target", LocalFlowchartNodeShape.End, "Done", 2, 1)],
            [new("source", "target", label, 3, 0)]);

        var layout = LocalFlowchartLayoutEngine.Create(document);
        var nodeLines = layout.Node("source").LabelLines;
        var edgeLines = layout.Edges.Single().LabelLines;

        Assert.True(nodeLines.Count > 1);
        Assert.True(edgeLines.Count > 1);
        Assert.Equal(expectedGlyphCount, nodeLines.Sum(line => LocalFlowchartPngRenderer.RenderedTextWidth(line) / 16));
        Assert.Equal(expectedGlyphCount, edgeLines.Sum(line => LocalFlowchartPngRenderer.RenderedTextWidth(line) / 16));
        Assert.All(nodeLines.Concat(edgeLines), line =>
        {
            Assert.False(char.IsHighSurrogate(line[^1]));
            Assert.False(char.IsLowSurrogate(line[0]));
        });

        var combiningWord = new string('a', 21) + "e\u0301" + "zz";
        var combiningDocument = new LocalFlowchartDocument("combining-wrap", "combining-wrap.md",
            [new("source", LocalFlowchartNodeShape.Process, combiningWord, 1, 0)], []);
        var combiningLines = LocalFlowchartLayoutEngine.Create(combiningDocument).Nodes.Single().LabelLines;
        Assert.Equal(2, combiningLines.Count);
        Assert.EndsWith("e\u0301", combiningLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_WrapsLongIdentifierLabelsAtWordBoundaries()
    {
        const string label = "Diagram_ArrowheadTipsRemainVisibleAtTargetShapePerimeter";
        var document = new LocalFlowchartDocument("identifier-wrap", "identifier-wrap.md",
            [new("source", LocalFlowchartNodeShape.Process, label, 1, 0)], []);

        var lines = LocalFlowchartLayoutEngine.Create(document).Nodes.Single().LabelLines;

        Assert.Equal(["Diagram_ArrowheadTips", "RemainVisibleAtTarget", "ShapePerimeter"], lines);
        Assert.Equal(label, string.Concat(lines));
    }

    [Fact]
    public void Layout_MeasuresSupplementaryUnicodeByRenderedGlyphCount()
    {
        var nodeLabel = string.Concat(Enumerable.Repeat("😀", 22));
        var edgeLabel = string.Concat(Enumerable.Repeat("😀", 24));
        var document = new LocalFlowchartDocument("unicode-width", "unicode-width.md",
            [new("source", LocalFlowchartNodeShape.Process, nodeLabel, 1, 0),
                new("target", LocalFlowchartNodeShape.End, "Done", 2, 1)],
            [new("source", "target", edgeLabel, 3, 0)]);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Single(layout.Node("source").LabelLines);
        Assert.Equal(22 * 16 + 56, layout.Node("source").Width);
        Assert.Single(layout.Edges.Single().LabelLines);
        Assert.Equal(24 * 16 + 30, layout.Edges.Single().LabelWidth);
    }

    [Fact]
    public void Layout_ReservesWrappedLabelWidthForReturnLaneClearance()
    {
        var longLabel = new string('x', LocalFlowchartParser.MaximumLabelLength);
        var document = new LocalFlowchartDocument("return-label-width", "return-label-width.md",
            [new("first", LocalFlowchartNodeShape.Start, "First", 1, 0),
                new("second", LocalFlowchartNodeShape.Process, "Second", 2, 1),
                new("third", LocalFlowchartNodeShape.End, "Third", 3, 2)],
            [new("first", "second", null, 4, 0), new("second", "third", null, 5, 1),
                new("third", "first", longLabel, 6, 2)]);

        var layout = LocalFlowchartLayoutEngine.Create(document);
        var returnEdge = Assert.Single(layout.Edges, edge => edge.Edge.Label is not null);

        Assert.Equal(24 * 16 + 30, returnEdge.LabelWidth);
        Assert.InRange(layout.Width, 1, 1_400);
    }

    [Fact]
    public void Diagram_VisibleLabelLimitCountsUnicodeScalarsInBothInputFormats()
    {
        var label = string.Concat(Enumerable.Repeat("😀", 41));
        Assert.True(label.Length > LocalFlowchartParser.MaximumLabelLength);
        Assert.Equal(41, label.EnumerateRunes().Count());
        var markdown = $"```brownpants-flow\nflowchart unicode-limit\nnode item process \"{label}\"\n```";

        var markdownDocument = LocalFlowchartParser.Parse(markdown, "unicode-limit.md");
        var markdownLayout = LocalFlowchartLayoutEngine.Create(markdownDocument);

        Assert.Equal(label, markdownDocument.Nodes.Single().Label);
        Assert.Equal(2, markdownLayout.Nodes.Single().LabelLines.Count);

        var drawio = $"""
            <mxfile><diagram id="unicode" name="Unicode"><mxGraphModel><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="item" value="{label}" style="rounded=0;whiteSpace=wrap;html=0;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="800" height="100" as="geometry"/></mxCell>
            </root></mxGraphModel></diagram></mxfile>
            """;
        var drawioDocument = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(drawio), "unicode-limit.drawio");

        Assert.Equal(label, drawioDocument.Nodes.Single().Label);
        Assert.Equal(2, LocalFlowchartLayoutEngine.Create(drawioDocument).Nodes.Single().LabelLines.Count);

        var oversizedLabel = string.Concat(Enumerable.Repeat("😀", LocalFlowchartParser.MaximumLabelLength + 1));
        var oversizedVertex = drawio.Replace($"value=\"{label}\"", $"value=\"{oversizedLabel}\"", StringComparison.Ordinal);
        var vertexError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(oversizedVertex), "oversized-vertex.drawio"));
        Assert.Contains("empty, oversized, or unsupported label", vertexError.Message, StringComparison.Ordinal);

        var edgeDrawio = $"""
            <mxGraphModel><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="source" value="Source" style="rounded=0;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="target" value="Target" style="rounded=0;" vertex="1" parent="1"><mxGeometry x="300" y="300" width="200" height="100" as="geometry"/></mxCell>
              <mxCell id="edge" value="{oversizedLabel}" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var edgeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(edgeDrawio), "oversized-edge.drawio"));
        Assert.Contains("oversized or unsupported label", edgeError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagram_DefaultPngIsValidBoundedAndByteDeterministic()
    {
        Write("docs/flow.md", Fixture);
        var first = Run("docs/flow.md", "out/flow.png");
        Assert.Equal(0, first.ExitCode);
        Assert.Empty(first.Error);
        var firstBytes = File.ReadAllBytes(Path.Combine(_root, "out", "flow.png"));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, firstBytes[..8]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(firstBytes, 12, 4));
        var width = ReadBigEndian(firstBytes, 16);
        var height = ReadBigEndian(firstBytes, 20);
        Assert.InRange(width, 1u, 4096u);
        Assert.InRange(height, 1u, 4096u);
        Assert.True((long)width * height <= 16_000_000);
        Assert.Equal("IEND", Encoding.ASCII.GetString(firstBytes, firstBytes.Length - 8, 4));
        var idat = new MemoryStream();
        var chunkTypes = new List<string>();
        for (var offset = 8; offset < firstBytes.Length;)
        {
            var length = checked((int)ReadBigEndian(firstBytes, offset));
            var type = Encoding.ASCII.GetString(firstBytes, offset + 4, 4);
            var data = firstBytes.AsSpan(offset + 8, length);
            var crcOffset = offset + 8 + length;
            Assert.Equal(ReadBigEndian(firstBytes, crcOffset), ComputeCrc(firstBytes.AsSpan(offset + 4, length + 4)));
            chunkTypes.Add(type);
            if (type == "IDAT") idat.Write(data);
            offset = crcOffset + 4;
        }
        Assert.Equal(new[] { "IHDR", "IDAT", "IEND" }, chunkTypes);
        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        using var pixels = new MemoryStream();
        zlib.CopyTo(pixels);
        Assert.Equal((long)height * (width * 3L + 1), pixels.Length);
        Assert.All(Enumerable.Range(0, checked((int)height)), row => Assert.Equal(0, pixels.GetBuffer()[row * (checked((int)width) * 3 + 1)]));
        Assert.Contains((byte)34, pixels.GetBuffer());

        Assert.Equal(0, Run("docs/flow.md", "out/again.png").ExitCode);
        Assert.Equal(firstBytes, File.ReadAllBytes(Path.Combine(_root, "out", "again.png")));
        var xml = File.ReadAllBytes(Path.Combine(_root, "out", "flow.drawio"));
        Assert.Equal(xml, File.ReadAllBytes(Path.Combine(_root, "out", "again.drawio")));
        Assert.Equal("mxfile", XDocument.Load(Path.Combine(_root, "out", "flow.drawio")).Root!.Name.LocalName);
    }
    [Fact]
    public void Diagram_ExistingXmlSidecarPreventsPartialPngCreation()
    {
        Write("docs/flow.md", Fixture);
        Write("out/flow.drawio", "keep existing XML");
        var result = Run("docs/flow.md", "out/flow.png");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("already exists", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keep existing XML", File.ReadAllText(Path.Combine(_root, "out", "flow.drawio")));
        Assert.False(File.Exists(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_OverwriteReplacesPngAndEditableSidecarTogether()
    {
        Write("docs/flow.md", Fixture);
        Write("out/flow.png", "old image");
        Write("out/flow.drawio", "old source");

        var result = Run("docs/flow.md", "out/flow.png", "--overwrite");

        Assert.Equal(0, result.ExitCode);
        Assert.NotEqual("old image", File.ReadAllText(Path.Combine(_root, "out", "flow.png")));
        Assert.NotEqual("old source", File.ReadAllText(Path.Combine(_root, "out", "flow.drawio")));
        Assert.Equal("mxfile", XDocument.Load(Path.Combine(_root, "out", "flow.drawio")).Root!.Name.LocalName);
    }

    [Fact]
    public void Diagram_FailedTiledOverwriteRestoresEarlierTilesAndManifest()
    {
        if (!OperatingSystem.IsWindows()) return;

        Write("docs/flow.md", Fixture);
        var initial = Run("docs/flow.md", "tiles/flow.png", "--tile-size", "256", "--overlap", "16");
        Assert.Equal(0, initial.ExitCode);
        var bundleDirectory = Path.Combine(_root, "tiles", "flow");
        var manifestPath = Path.Combine(bundleDirectory, "flow.tiles.json");
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var tileEntries = manifest.RootElement.GetProperty("tiles").EnumerateArray().ToArray();
        Assert.True(tileEntries.Length > 1, "The fixture must create more than one tile for this rollback test.");
        var firstImagePath = Path.Combine(_root, tileEntries[0].GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        var firstImageBefore = File.ReadAllBytes(firstImagePath);
        var manifestBefore = File.ReadAllBytes(manifestPath);
        var masterPath = Path.Combine(bundleDirectory, "flow.drawio");
        var masterBefore = File.ReadAllBytes(masterPath);
        int exitCode;
        using (var masterLock = new FileStream(masterPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            exitCode = Run("docs/flow.md", "tiles/flow.png", "--tile-size", "256", "--overlap", "16", "--overwrite").ExitCode;

        Assert.NotEqual(0, exitCode);
        Assert.Equal(firstImageBefore, File.ReadAllBytes(firstImagePath));
        Assert.Equal(manifestBefore, File.ReadAllBytes(manifestPath));
        Assert.Equal(masterBefore, File.ReadAllBytes(masterPath));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "tiles"), ".brownpants-tiles-*"));
    }

    [Theory]
    [InlineData("{ \"tiles\": [")]
    [InlineData("{ \"tiles\": [1] }")]
    [InlineData("{ \"tiles\": [], \"tiles\": [] }")]
    [InlineData("{ \"tiles\": [{ \"image\": \"flow-x0000000-y0000000.png\", \"editableSource\": \"flow-x0000000-y0000000.drawio\", \"editableSource\": null }] }")]
    public void Diagram_InvalidPreviousTileManifestStopsOverwriteBeforeChangingBundle(string malformedManifest)
    {
        Write("docs/flow.md", Fixture);
        var initial = Run("docs/flow.md", "tiles/flow.png", "--tile-size", "256", "--overlap", "16");
        Assert.Equal(0, initial.ExitCode);
        var bundleDirectory = Path.Combine(_root, "tiles", "flow");
        var manifestPath = Path.Combine(bundleDirectory, "flow.tiles.json");
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var imageRelativePath = manifest.RootElement.GetProperty("tiles")[0].GetProperty("image").GetString()!;
        var imagePath = Path.Combine(_root, imageRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var imageBefore = File.ReadAllBytes(imagePath);
        File.WriteAllText(manifestPath, malformedManifest);

        var overwrite = Run("docs/flow.md", "tiles/flow.png", "--tile-size", "256", "--overlap", "16", "--overwrite");

        Assert.NotEqual(0, overwrite.ExitCode);
        Assert.Equal(malformedManifest, File.ReadAllText(manifestPath));
        Assert.Equal(imageBefore, File.ReadAllBytes(imagePath));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "tiles"), ".brownpants-tiles-*"));
    }

    [Fact]
    public void Diagram_LargeTiledOverwriteStreamsManifestAcrossBufferBoundaries()
    {
        const int nodeCount = 600;
        var source = new StringBuilder()
            .AppendLine("```brownpants-flow")
            .AppendLine("flowchart LargeBundle")
            .AppendJoin('\n', Enumerable.Range(0, nodeCount)
                .Select(index => $"node n{index} process \"Step {index}\""))
            .AppendLine()
            .AppendJoin('\n', Enumerable.Range(0, nodeCount - 1)
                .Select(index => $"edge n{index} -> n{index + 1}"))
            .AppendLine()
            .AppendLine("```")
            .ToString();
        Write("docs/large.md", source);

        var initial = Run("docs/large.md", "tiles/large.png", "--tile-size", "256", "--overlap", "16");
        Assert.True(initial.ExitCode == 0, initial.Error);
        var manifestPath = Path.Combine(_root, "tiles", "large", "large.tiles.json");
        var manifestBefore = File.ReadAllBytes(manifestPath);
        Assert.True(manifestBefore.Length > 64 * 1024,
            $"The generated manifest ({manifestBefore.Length} bytes) must span multiple parser buffers.");

        var overwrite = Run("docs/large.md", "tiles/large.png", "--tile-size", "256", "--overlap", "16", "--overwrite");

        Assert.True(overwrite.ExitCode == 0, overwrite.Error);
        Assert.Equal(manifestBefore, File.ReadAllBytes(manifestPath));
    }

    [Fact]
    public void Diagram_FailedSidecarReplacementRestoresPreviouslyReplacedPng()
    {
        if (!OperatingSystem.IsWindows()) return;

        Write("docs/flow.md", Fixture);
        Write("out/flow.png", "old image");
        Write("out/flow.drawio", "old source");
        var imagePath = Path.Combine(_root, "out", "flow.png");
        var sourcePath = Path.Combine(_root, "out", "flow.drawio");
        int exitCode;
        using (var sourceLock = new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            exitCode = Run("docs/flow.md", "out/flow.png", "--overwrite").ExitCode;

        Assert.NotEqual(0, exitCode);
        Assert.Equal("old image", File.ReadAllText(imagePath));
        Assert.Equal("old source", File.ReadAllText(sourcePath));
    }

    [Fact]
    public void Diagram_PngPixelsChangeWhenAnyNodeEdgeLabelOrRelationshipChanges()
    {
        Write("docs/flow.md", Fixture);
        Assert.Equal(0, Run("docs/flow.md", "out/base.png").ExitCode);
        var baseline = File.ReadAllBytes(Path.Combine(_root, "out", "base.png"));
        var variants = new[]
        {
            Fixture.Replace("Start request", "Start process", StringComparison.Ordinal),
            Fixture.Replace("Approved?", "Rejected?", StringComparison.Ordinal),
            Fixture.Replace("Grant access", "Grant account", StringComparison.Ordinal),
            Fixture.Replace("Show rejection", "Show guidance", StringComparison.Ordinal),
            Fixture.Replace("label \"yes\"", "label \"accept\"", StringComparison.Ordinal),
            Fixture.Replace("label \"no\"", "label \"reject\"", StringComparison.Ordinal),
            Fixture.Replace("label \"verify\"", "label \"again\"", StringComparison.Ordinal),
            Fixture.Replace("edge start -> review", "edge start -> deny", StringComparison.Ordinal),
            Fixture.Replace("node grant process", "node grant decision", StringComparison.Ordinal)
        };

        for (var index = 0; index < variants.Length; index++)
        {
            Write("docs/flow.md", variants[index]);
            var path = $"out/variant-{index}.png";
            Assert.Equal(0, Run("docs/flow.md", path).ExitCode);
            Assert.True(!baseline.SequenceEqual(File.ReadAllBytes(Path.Combine(_root, path))), $"Rendered pixels did not change for variant {index}.");
        }
    }

    [Fact]
    public void Diagram_DrawioIsWellFormedEscapedAndContainsEveryNodeAndEdge()
    {
        Write("docs/flow.md", Fixture.Replace("Grant access", "Grant & review <group>", StringComparison.Ordinal));

        var result = Run("docs/flow.md", "out/flow.drawio", "--format", "drawio");

        Assert.Equal(0, result.ExitCode);
        var document = XDocument.Load(Path.Combine(_root, "out", "flow.drawio"));
        Assert.Equal("mxfile", document.Root!.Name.LocalName);
        Assert.Equal(new[] { "Start request", "Approved?", "Grant & review <group>", "Show rejection" },
            document.Descendants("mxCell").Where(cell => (string?)cell.Attribute("vertex") == "1")
                .Select(cell => (string?)cell.Attribute("value")));
        Assert.Contains(document.Descendants("mxCell"), cell =>
            cell.Attribute("value")?.Value == "Grant & review <group>");
        Assert.Equal(4, document.Descendants("mxCell").Count(cell => (string?)cell.Attribute("vertex") == "1"));
        Assert.Equal(4, document.Descendants("mxCell").Count(cell => (string?)cell.Attribute("edge") == "1"));
        Assert.Contains(document.Descendants("mxCell"), cell => cell.Attribute("value")?.Value == "yes");
        Assert.Contains(document.Descendants("mxCell"), cell => cell.Attribute("value")?.Value == "no");
        Assert.Contains(document.Descendants("mxCell"), cell => cell.Attribute("value")?.Value == "verify");
        Assert.DoesNotContain(document.Descendants(), element =>
            element.Name.LocalName is "script" or "img" or "a"
            || element.Attributes().Any(attribute => attribute.Name.LocalName is "href" or "src"));
        Assert.DoesNotContain("https://", File.ReadAllText(Path.Combine(_root, "out", "flow.drawio")), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(File.ReadAllBytes(Path.Combine(_root, "out", "flow.drawio")),
            ReadAfterRun("docs/flow.md", "out/repeat.drawio", "--format", "drawio"));
    }

    [Fact]
    public void Diagram_PreservesDisconnectedComponentsAndRootlessCycles()
    {
        Write("docs/flow.md", """
            ```brownpants-flow
            flowchart islands
            node first start "First"
            node cyclea process "Cycle A"
            node cycleb process "Cycle B"
            node last end "Last"
            edge cyclea -> cycleb
            edge cycleb -> cyclea
            ```
            """);

        var result = Run("docs/flow.md", "out/islands.drawio", "--format", "drawio");

        Assert.Equal(0, result.ExitCode);
        var document = XDocument.Load(Path.Combine(_root, "out", "islands.drawio"));
        Assert.Equal(4, document.Descendants("mxCell").Count(cell => (string?)cell.Attribute("vertex") == "1"));
        Assert.Equal(2, document.Descendants("mxCell").Count(cell => (string?)cell.Attribute("edge") == "1"));
    }

    [Fact]
    public void Layout_KeepsDenseBranchesCyclesParallelEdgesLoopsAndDisconnectedPathsClear()
    {
        var nodes = new[]
        {
            new LocalFlowchartNode("a", LocalFlowchartNodeShape.Start, "Begin", 1, 0),
            new LocalFlowchartNode("b", LocalFlowchartNodeShape.Decision, "Check one", 2, 1),
            new LocalFlowchartNode("c", LocalFlowchartNodeShape.Decision, "Check two", 3, 2),
            new LocalFlowchartNode("d", LocalFlowchartNodeShape.Process, "Combine", 4, 3),
            new LocalFlowchartNode("e", LocalFlowchartNodeShape.End, "Finish", 5, 4),
            new LocalFlowchartNode("f", LocalFlowchartNodeShape.Process, "Extra review", 6, 5),
            new LocalFlowchartNode("x", LocalFlowchartNodeShape.Start, "Other path", 7, 6),
            new LocalFlowchartNode("y", LocalFlowchartNodeShape.End, "Other finish", 8, 7)
        };
        var edges = new[]
        {
            new LocalFlowchartEdge("a", "b", "first", 9, 0),
            new LocalFlowchartEdge("a", "c", "second", 10, 1),
            new LocalFlowchartEdge("b", "d", "route one", 11, 2),
            new LocalFlowchartEdge("b", "d", "route two", 12, 3),
            new LocalFlowchartEdge("c", "d", null, 13, 4),
            new LocalFlowchartEdge("d", "b", "review again", 14, 5),
            new LocalFlowchartEdge("c", "c", "repeat", 15, 6),
            new LocalFlowchartEdge("d", "f", null, 16, 7),
            new LocalFlowchartEdge("f", "e", null, 17, 8),
            new LocalFlowchartEdge("a", "e", "direct", 18, 9),
            new LocalFlowchartEdge("x", "y", null, 19, 10)
        };
        var document = new LocalFlowchartDocument("geometry", "geometry.md", nodes, edges);
        var layout = LocalFlowchartLayoutEngine.Create(document);

        AssertNodeBoundsDoNotOverlap(layout);
        AssertEdgesAvoidUnrelatedNodes(layout);
        Assert.Equal(edges.Length, layout.Edges.Count);
        Assert.Contains(layout.Edges, edge => edge.Edge.FromId == "c" && edge.Edge.ToId == "c");
        Assert.Contains(layout.Edges, edge => edge.Edge.FromId == "a" && edge.Edge.ToId == "e");
        Assert.Equal(2, layout.Edges.Count(edge => edge.Edge.FromId == "b" && edge.Edge.ToId == "d"));
        var parallel = layout.Edges.Where(edge => edge.Edge.FromId == "b" && edge.Edge.ToId == "d")
            .Select(edge => string.Join(" ", edge.Route.Select(point => $"({point.X},{point.Y})"))).ToArray();
        Assert.NotEqual(parallel[0], parallel[1]);

        var horizontalLayout = LocalFlowchartLayoutEngine.Create(document,
            new LocalFlowchartLayoutOptions(LocalFlowchartDirection.LeftToRight));
        AssertNodeBoundsDoNotOverlap(horizontalLayout);
        AssertEdgesAvoidUnrelatedNodes(horizontalLayout);
        Assert.Equal(edges.Length, horizontalLayout.Edges.Count);
        parallel = horizontalLayout.Edges.Where(edge => edge.Edge.FromId == "b" && edge.Edge.ToId == "d")
            .Select(edge => string.Join(" ", edge.Route.Select(point => $"({point.X},{point.Y})"))).ToArray();
        Assert.NotEqual(parallel[0], parallel[1]);
    }

    [Theory]
    [InlineData("# no flow block", "not found")]
    [InlineData("```brownpants-flow\nflowchart a\n```\n```brownpants-flow\nflowchart b\n```", "exactly one")]
    [InlineData("```brownpants-flow\nflowchart a\nnode start start \"Start\"\nedge start -> missing\n```", "not declared")]
    [InlineData("```brownpants-flow\nflowchart a\nnode start start \"Start\"\nnode start end \"Again\"\n```", "duplicate node")]
    [InlineData("```brownpants-flow\nflowchart a\nnode start start \"Start\"\nnode done end \"Done\"\nedge start -> done\nedge start -> done\n```", "duplicate edge")]
    [InlineData("```brownpants-flow\nflowchart a\nnode start start \"Start\"\nnode done end \"D\u0001ne\"\n```", "control characters")]
    [InlineData("```brownpants-flow\nflowchart a\nnode start start \"Start\"\nunsupported start --> done\n```", "unsupported flowchart syntax")]
    public void Diagram_InvalidInputReportsSourceAndDoesNotCreateOutput(string markdown, string message)
    {
        Write("docs/flow.md", markdown);

        var result = Run("docs/flow.md", "out/flow.png");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("docs/flow.md", result.Error, StringComparison.Ordinal);
        Assert.Contains(message, result.Error, StringComparison.OrdinalIgnoreCase);
        if (message == "unsupported flowchart syntax")
            Assert.Contains("docs/flow.md:4:", result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_IgnoresFlowBlocksInsideOtherMarkdownCodeFences()
    {
        Write("docs/example.md", "````markdown\n" + Fixture + "\n````\n");

        var result = Run("docs/example.md", "out/flow.png");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("not found", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_ReportsMissingInputWithoutCreatingOutput()
    {
        Directory.CreateDirectory(_root);

        var result = Run("missing.md", "out/flow.png");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("missing.md", result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_RejectsInputAndOutputEscapes()
    {
        Write("flow.md", Fixture);
        var outside = Path.Combine(Path.GetDirectoryName(_root)!, "outside-flow.md");
        File.WriteAllText(outside, Fixture);
        try
        {
            var sourceEscape = Program.Run(new[] { "diagram", _root, "../outside-flow.md", "--output", "out.png" }, TextWriter.Null, new StringWriter());
            var output = new StringWriter();
            var outputEscape = Program.Run(new[] { "diagram", _root, "flow.md", "--output", "../outside.png" }, output, new StringWriter());

            Assert.NotEqual(0, sourceEscape);
            Assert.NotEqual(0, outputEscape);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_root)!, "outside.png")));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void Diagram_InvalidInputDoesNotChangeAnExistingOutputEvenWithOverwrite()
    {
        Write("docs/flow.md", "```brownpants-flow\nflowchart incomplete\nnode start start \"Start\"\nedge start -> missing\n```");
        Write("out/flow.png", "keep the previous file");

        var result = Run("docs/flow.md", "out/flow.png", "--overwrite");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Equal("keep the previous file", File.ReadAllText(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_RejectsInputAndOutputPathsThroughSymbolicLinksWhenSupported()
    {
        Write("real/flow.md", Fixture);
        Write("real-output/keep.txt", "keep");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "linked-source"), Path.Combine(_root, "real"));
            Directory.CreateSymbolicLink(Path.Combine(_root, "linked-output"), Path.Combine(_root, "real-output"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or ArgumentException)
        {
            return;
        }

        var source = Run("linked-source/flow.md", "out/source.png");
        var output = Run("real/flow.md", "linked-output/flow.png");

        Assert.NotEqual(0, source.ExitCode);
        Assert.NotEqual(0, output.ExitCode);
        Assert.False(File.Exists(Path.Combine(_root, "real-output", "flow.png")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(_root, "real-output", "keep.txt")));
    }

    [Fact]
    public void Diagram_RequiresExplicitOverwriteAndReplacesOnlySelectedOutput()
    {
        Write("docs/flow.md", Fixture);
        Write("out/flow.png", "keep this output");

        var conflict = Run("docs/flow.md", "out/flow.png");
        Assert.NotEqual(0, conflict.ExitCode);
        Assert.Contains("--overwrite", conflict.Error, StringComparison.Ordinal);
        Assert.Equal("keep this output", File.ReadAllText(Path.Combine(_root, "out", "flow.png")));

        var overwrite = Run("docs/flow.md", "out/flow.png", "--overwrite");
        Assert.Equal(0, overwrite.ExitCode);
        Assert.NotEqual("keep this output", File.ReadAllText(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_TiledGridCoversBothCanvasDimensionsWithDeterministicOverlap()
    {
        var source = new StringBuilder("```brownpants-flow\nflowchart grid\n");
        for (var rank = 0; rank < 8; rank++)
        for (var column = 0; column < 10; column++)
            source.AppendLine($"node n{rank:D2}{column:D2} process \"Step {rank}-{column}\"");
        for (var rank = 0; rank < 7; rank++)
        for (var column = 0; column < 10; column++)
        {
            source.AppendLine($"edge n{rank:D2}{column:D2} -> n{rank + 1:D2}{column:D2}");
            source.AppendLine($"edge n{rank:D2}{column:D2} -> n{rank + 1:D2}{(column + 1) % 10:D2}");
        }
        source.AppendLine("```");
        Write("grid.md", source.ToString());

        var result = Run("grid.md", "tiles/grid.png", "--tile-size", "768", "--overlap", "96");

        Assert.True(result.ExitCode == 0, result.Error);
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, "tiles", "grid", "grid.tiles.json")));
        var root = manifest.RootElement;
        var canvasWidth = root.GetProperty("canvasWidth").GetInt32();
        var canvasHeight = root.GetProperty("canvasHeight").GetInt32();
        var entries = root.GetProperty("tiles").EnumerateArray().ToArray();
        Assert.True(canvasWidth > 768);
        Assert.True(canvasHeight > 768);
        var rows = entries.Select(entry => entry.GetProperty("row").GetInt32()).Distinct().ToArray();
        var columns = entries.Select(entry => entry.GetProperty("column").GetInt32()).Distinct().ToArray();
        Assert.True(rows.Length > 1);
        Assert.True(columns.Length > 1);
        Assert.Equal("tiles/grid/grid-x0000000-y0000000.png", entries[0].GetProperty("image").GetString());
        Assert.Equal("tiles/grid/grid-x0000672-y0000000.png", entries[1].GetProperty("image").GetString());
        Assert.Equal(rows.Length * columns.Length, entries.Length);
        Assert.Equal(entries.Length, entries.Select(entry =>
            (entry.GetProperty("row").GetInt32(), entry.GetProperty("column").GetInt32())).Distinct().Count());
        foreach (var entry in entries)
        {
            var x = entry.GetProperty("x").GetInt32();
            var y = entry.GetProperty("y").GetInt32();
            var width = entry.GetProperty("width").GetInt32();
            var height = entry.GetProperty("height").GetInt32();
            Assert.InRange(x, 0, canvasWidth - 1);
            Assert.InRange(y, 0, canvasHeight - 1);
            Assert.True(x + width <= canvasWidth);
            Assert.True(y + height <= canvasHeight);
            Assert.True(width <= 768 && height <= 768);
            Assert.Equal(entry.GetProperty("column").GetInt32() == 1 ? 0 : 96,
                entry.GetProperty("overlapWithLeft").GetInt32());
            Assert.Equal(entry.GetProperty("row").GetInt32() == 1 ? 0 : 96,
                entry.GetProperty("overlapWithTop").GetInt32());
        }
        foreach (var row in rows)
        {
            var rowEntries = entries.Where(entry => entry.GetProperty("row").GetInt32() == row)
                .OrderBy(entry => entry.GetProperty("column").GetInt32()).ToArray();
            for (var index = 1; index < rowEntries.Length; index++)
                Assert.Equal(96, rowEntries[index - 1].GetProperty("x").GetInt32()
                    + rowEntries[index - 1].GetProperty("width").GetInt32() - rowEntries[index].GetProperty("x").GetInt32());
        }
        foreach (var column in columns)
        {
            var columnEntries = entries.Where(entry => entry.GetProperty("column").GetInt32() == column)
                .OrderBy(entry => entry.GetProperty("row").GetInt32()).ToArray();
            for (var index = 1; index < columnEntries.Length; index++)
                Assert.Equal(96, columnEntries[index - 1].GetProperty("y").GetInt32()
                    + columnEntries[index - 1].GetProperty("height").GetInt32() - columnEntries[index].GetProperty("y").GetInt32());
        }

        var protectedSidecar = Path.Combine(_root, "blocked", "grid", "grid-x0000672-y0000000.drawio");
        Directory.CreateDirectory(Path.GetDirectoryName(protectedSidecar)!);
        File.WriteAllText(protectedSidecar, "preserve");
        var blocked = Run("grid.md", "blocked/grid.png", "--tile-size", "768", "--overlap", "96");
        Assert.NotEqual(0, blocked.ExitCode);
        Assert.Equal("preserve", File.ReadAllText(protectedSidecar));
        Assert.False(File.Exists(Path.Combine(_root, "blocked", "grid", "grid-x0000000-y0000000.png")));
        Assert.False(File.Exists(Path.Combine(_root, "blocked", "grid", "grid.tiles.json")));

        var protectedMaster = Path.Combine(_root, "blocked-master", "grid", "grid.drawio");
        Directory.CreateDirectory(Path.GetDirectoryName(protectedMaster)!);
        File.WriteAllText(protectedMaster, "preserve master");
        var blockedMaster = Run("grid.md", "blocked-master/grid.png", "--tile-size", "768", "--overlap", "96");
        Assert.NotEqual(0, blockedMaster.ExitCode);
        Assert.Equal("preserve master", File.ReadAllText(protectedMaster));
        Assert.False(File.Exists(Path.Combine(_root, "blocked-master", "grid", "grid-x0000000-y0000000.png")));
        Assert.False(File.Exists(Path.Combine(_root, "blocked-master", "grid", "grid.tiles.json")));
    }

    [Fact]
    public void Diagram_LayoutsOneThousandNodesWithinTheDeclaredGraphLimit()
    {
        var source = new StringBuilder("```brownpants-flow\nflowchart thousand\n");
        for (var index = 0; index < 1000; index++)
            source.AppendLine($"node n{index} process \"Service {index}\"");
        source.AppendLine("```");
        var document = LocalFlowchartParser.Parse(source.ToString(), "thousand.md");

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal(1000, layout.Nodes.Count);
        AssertNodeBoundsDoNotOverlap(layout);
        Assert.True(layout.Width > 4096);
    }

    [Fact]
    public void CallerChart_TiledOutputUsesDedicatedBundleDirectory()
    {
        var nodes = Enumerable.Range(0, 8)
            .Select(index => new LocalFlowchartNode($"n{index}", LocalFlowchartNodeShape.Process, $"Call site {index}", index + 1, index))
            .ToArray();
        var edges = Enumerable.Range(0, nodes.Length - 1)
            .Select(index => new LocalFlowchartEdge(nodes[index].Id, nodes[index + 1].Id, null, index + 1, index))
            .ToArray();
        var document = new LocalFlowchartDocument("callers", "callers.cs", nodes, edges);
        var output = new StringWriter();
        var error = new StringWriter();
        Directory.CreateDirectory(_root);

        var exitCode = LocalFlowchartCommand.WriteGeneratedDocument(_root, "callers.png", "png", document,
            LocalFlowchartDirection.TopDown, 256, 32, false, "summary", output, error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        Assert.True(File.Exists(Path.Combine(_root, "callers", "callers.tiles.json")));
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_root, "callers", "callers.tiles.json")));
        Assert.All(manifest.RootElement.GetProperty("tiles").EnumerateArray(), tile =>
        {
            Assert.StartsWith("callers/", tile.GetProperty("image").GetString(), StringComparison.Ordinal);
            Assert.StartsWith("callers/", tile.GetProperty("editableSource").GetString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Diagram_LayoutsLongSparseGraphWithoutRepeatedWholeGraphScans()
    {
        const int nodeCount = 25_000;
        var nodes = Enumerable.Range(0, nodeCount)
            .Select(index => new LocalFlowchartNode($"n{index}", LocalFlowchartNodeShape.Process,
                $"Step {index}", index + 1, index))
            .ToArray();
        var edges = Enumerable.Range(0, nodeCount - 1)
            .Select(index => new LocalFlowchartEdge($"n{index}", $"n{index + 1}", null, index + 1, index))
            .ToArray();
        var document = new LocalFlowchartDocument("sparse-chain", "chain.md", nodes, edges);

        var layout = LocalFlowchartLayoutEngine.Create(document);

        Assert.Equal(nodeCount, layout.Nodes.Count);
        Assert.Equal(nodeCount - 1, layout.Edges.Count);
        Assert.Equal(0, layout.Node("n0").Rank);
        Assert.Equal(nodeCount - 1, layout.Node($"n{nodeCount - 1}").Rank);
        Assert.True(layout.Height < 5_000_000);

        var spatialIndex = new LocalFlowchartSpatialIndex(layout);
        var lastTileY = layout.Height - 256;
        Assert.InRange(spatialIndex.NodesIntersecting(0, lastTileY, layout.Width, 256).Length, 1, 10);
        Assert.InRange(spatialIndex.EdgesIntersecting(0, lastTileY, layout.Width, 256).Length, 1, 12);
    }

    [Fact]
    public void SpatialIndex_ReturnsEveryPaddedNodeAndEdgeThatIntersectsEachTile()
    {
        var document = LocalFlowchartParser.Parse(Fixture, "fixture.md");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var index = new LocalFlowchartSpatialIndex(layout);
        const int padding = 64;

        foreach (var tile in LocalFlowchartPngRenderer.EnumerateTileRegions(layout, 256, 32))
        {
            var left = tile.X;
            var top = tile.Y;
            var right = tile.X + tile.Width;
            var bottom = tile.Y + tile.Height;
            var expectedNodes = layout.Nodes.Select((node, nodeIndex) => (node, nodeIndex))
                .Where(item => item.node.X - padding <= right && item.node.X + item.node.Width + padding >= left
                    && item.node.Y - padding <= bottom && item.node.Y + item.node.Height + padding >= top)
                .Select(item => item.nodeIndex).ToArray();
            var expectedEdges = layout.Edges.Select((edge, edgeIndex) => (edge, edgeIndex))
                .Where(item =>
                {
                    var minX = item.edge.Route.Min(point => point.X);
                    var minY = item.edge.Route.Min(point => point.Y);
                    var maxX = item.edge.Route.Max(point => point.X);
                    var maxY = item.edge.Route.Max(point => point.Y);
                    if (item.edge.Edge.Label is not null)
                    {
                        minX = Math.Min(minX, item.edge.LabelX - item.edge.LabelWidth / 2);
                        maxX = Math.Max(maxX, item.edge.LabelX + (item.edge.LabelWidth + 1) / 2);
                        minY = Math.Min(minY, item.edge.LabelY - item.edge.LabelHeight / 2);
                        maxY = Math.Max(maxY, item.edge.LabelY + (item.edge.LabelHeight + 1) / 2);
                    }
                    return minX - padding <= right && maxX + padding >= left
                        && minY - padding <= bottom && maxY + padding >= top;
                }).Select(item => item.edgeIndex).ToArray();

            Assert.Equal(expectedNodes, index.NodesIntersecting(tile.X, tile.Y, tile.Width, tile.Height));
            Assert.Equal(expectedEdges, index.EdgesIntersecting(tile.X, tile.Y, tile.Width, tile.Height));
        }
    }

    [Fact]
    public void SpatialIndex_EdgeOnlyModeSkipsNodeIndexing()
    {
        var node = new LocalFlowchartLayoutNode(
            new("node", LocalFlowchartNodeShape.Process, "Node", 1, 0), 0, 0, 100, 60, ["Node"], 0);
        var edge = new LocalFlowchartLayoutEdge(new("a", "b", null, 2, 0), [new(20, 30), new(180, 30)],
            0, 0, 0, 0, []);
        var layout = new LocalFlowchartLayout(220, 100, 0, [node], [edge], LocalFlowchartDirection.TopDown);

        var index = new LocalFlowchartSpatialIndex(layout, includeNodes: false);

        Assert.Empty(index.NodesIntersecting(0, 0, 220, 100));
        Assert.Equal([0], index.EdgesIntersecting(0, 0, 220, 100));
    }

    [Fact]
    public void Diagram_RendersLargeSinglePngBeyondOldDimensionCap()
    {
        const int nodeCount = 64;
        var nodes = Enumerable.Range(0, nodeCount)
            .Select(index => new LocalFlowchartNode($"n{index}", LocalFlowchartNodeShape.Process,
                $"Step {index}", index + 1, index))
            .ToArray();
        var document = new LocalFlowchartDocument("wide-chart", "wide.md", nodes, []);
        var layout = LocalFlowchartLayoutEngine.Create(document);

        var png = LocalFlowchartPngRenderer.Render(document);

        Assert.True(layout.Width > 4096);
        Assert.Equal((uint)layout.Width, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal((uint)layout.Height, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
    }

    [Fact]
    public void Renderer_ReservesTenPercentBelowPngAndRgbArrayLimits()
    {
        Assert.Equal((int)(int.MaxValue * 9L / 10), LocalFlowchartLayoutEngine.MaximumLogicalDimension);
        Assert.Equal((Array.MaxLength / 3L) * 9 / 10, LocalFlowchartPngRenderer.MaximumSingleRasterPixels);
        Assert.True(LocalFlowchartPngRenderer.FitsSingleRaster(1,
            (int)LocalFlowchartPngRenderer.MaximumSingleRasterPixels));
        Assert.False(LocalFlowchartPngRenderer.FitsSingleRaster(1,
            (int)LocalFlowchartPngRenderer.MaximumSingleRasterPixels + 1));
    }

    [Fact]
    public void Renderer_EnumeratesMoreThanOneThousandTilesWithoutBufferingThem()
    {
        var layout = new LocalFlowchartLayout(20_000, 20_000, 0, [], [], LocalFlowchartDirection.TopDown);

        var firstBatch = LocalFlowchartPngRenderer.EnumerateTileRegions(layout, 256, 0).Take(1025).ToArray();

        Assert.Equal(1025, firstBatch.Length);
        Assert.Equal((0, 0), (firstBatch[0].X, firstBatch[0].Y));
        Assert.True(firstBatch[^1].X > 0 || firstBatch[^1].Y > 0);
    }

    [Fact]
    public void Diagram_SelectsTilingOnlyWhenRequestedOrRequiredByRasterCapacity()
    {
        var fitsSingleImage = new LocalFlowchartLayout(1000, 1000, 0, [], [], LocalFlowchartDirection.TopDown);
        var exceedsSingleImage = new LocalFlowchartLayout(
            (int)LocalFlowchartPngRenderer.MaximumSingleRasterPixels, 2, 0, [], [], LocalFlowchartDirection.TopDown);

        Assert.False(LocalFlowchartCommand.RequiresTiling("png", null, fitsSingleImage));
        Assert.True(LocalFlowchartCommand.RequiresTiling("png", null, exceedsSingleImage));
        Assert.True(LocalFlowchartCommand.RequiresTiling("png", 1024, fitsSingleImage));
        Assert.False(LocalFlowchartCommand.RequiresTiling("drawio", null, exceedsSingleImage));
    }

    [Fact]
    public void Diagram_RejectsMismatchedFormatAndExtension()
    {
        Write("docs/flow.md", Fixture);

        var result = Run("docs/flow.md", "out/flow.png", "--format", "drawio");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("extension", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "out", "flow.png")));
    }

    [Fact]
    public void Diagram_EnforcesSourceSizeAndAcceptsExpandedGraphLimits()
    {
        Directory.CreateDirectory(_root);
        using (var largeSource = File.Create(Path.Combine(_root, "large.md")))
            largeSource.SetLength(LocalFlowchartParser.MaximumSourceBytes + 1L);
        Assert.NotEqual(0, Run("large.md", "large.png").ExitCode);
        Assert.False(File.Exists(Path.Combine(_root, "large.png")));

        var expandedNodes = new StringBuilder("```brownpants-flow\nflowchart limit\n");
        for (var i = 0; i < 1001; i++) expandedNodes.AppendLine($"node n{i} process \"Node {i}\"");
        expandedNodes.AppendLine("```");
        var parsedNodes = LocalFlowchartParser.Parse(expandedNodes.ToString(), "nodes.md");
        Assert.Equal(1001, parsedNodes.Nodes.Count);

        var expandedEdges = new StringBuilder("```brownpants-flow\nflowchart limit\n");
        for (var i = 0; i < 101; i++) expandedEdges.AppendLine($"node n{i} process \"Node {i}\"");
        for (var source = 0; source < 101; source++)
        for (var target = 0; target < 101; target++)
            if (source != target) expandedEdges.AppendLine($"edge n{source} -> n{target}");
        expandedEdges.AppendLine("```");
        var parsedEdges = LocalFlowchartParser.Parse(expandedEdges.ToString(), "edges.md");
        Assert.Equal(10_100, parsedEdges.Edges.Count);

        var deepGraph = new StringBuilder("```brownpants-flow\nflowchart canvas\n");
        for (var i = 0; i < 80; i++) deepGraph.AppendLine($"node n{i} process \"Node {i}\"");
        for (var i = 0; i < 79; i++) deepGraph.AppendLine($"edge n{i} -> n{i + 1}");
        deepGraph.AppendLine($"edge n79 -> n0 label \"retry\" details \"{new string('D', LocalFlowchartParser.MaximumDetailsLength)}\"");
        deepGraph.AppendLine("```");
        Write("canvas.md", deepGraph.ToString());
        var singlePng = Run("canvas.md", "canvas.png");
        Assert.Equal(0, singlePng.ExitCode);
        Assert.True(File.Exists(Path.Combine(_root, "canvas.png")));

        var tiled = Run("canvas.md", "tiles/canvas.png", "--tile-size", "768", "--overlap", "96");
        Assert.True(tiled.ExitCode == 0, tiled.Error);
        Assert.Contains("PNG tiles with tile-local editable XML sidecars", tiled.Output);
        var manifestPath = Path.Combine(_root, "tiles", "canvas", "canvas.tiles.json");
        var manifestBytes = File.ReadAllBytes(manifestPath);
        using var manifest = System.Text.Json.JsonDocument.Parse(manifestBytes);
        var root = manifest.RootElement;
        var completeSourceRelative = root.GetProperty("editableSource").GetString()!;
        Assert.Equal("tiles/canvas/canvas.drawio", completeSourceRelative);
        var completeSourcePath = Path.Combine(_root, completeSourceRelative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(completeSourcePath));
        var completeSourceBytes = File.ReadAllBytes(completeSourcePath);
        var completeDocument = XDocument.Load(completeSourcePath);
        Assert.Equal(80, completeDocument.Descendants("mxCell").Count(cell => (string?)cell.Attribute("vertex") == "1"));
        Assert.Equal(80, completeDocument.Descendants("mxCell").Count(cell => (string?)cell.Attribute("edge") == "1"));
        var canvasHeight = root.GetProperty("canvasHeight").GetInt32();
        var entries = root.GetProperty("tiles").EnumerateArray().ToArray();
        Assert.True(canvasHeight > 4096);
        Assert.True(entries.Length > 1);
        Assert.Equal(96, root.GetProperty("requestedOverlap").GetInt32());
        Assert.Equal(Enumerable.Range(1, entries.Length), entries.Select(entry => entry.GetProperty("order").GetInt32()));
        Assert.Equal(Enumerable.Range(1, entries.Length), entries.Select(entry => entry.GetProperty("row").GetInt32()));
        var tileXmlBytes = 0L;
        var retainedClippedLabel = false;
        Assert.All(entries, entry =>
        {
            var image = entry.GetProperty("image").GetString()!;
            var editable = entry.GetProperty("editableSource").GetString()!;
            var imageBytes = File.ReadAllBytes(Path.Combine(_root, image.Replace('/', Path.DirectorySeparatorChar)));
            Assert.InRange(ReadBigEndian(imageBytes, 16), 1u, 768u);
            Assert.InRange(ReadBigEndian(imageBytes, 20), 1u, 768u);
            var editablePath = Path.Combine(_root, editable.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(editablePath));
            tileXmlBytes += new FileInfo(editablePath).Length;
            var tileDocument = XDocument.Load(editablePath);
            var graphModel = tileDocument.Descendants("mxGraphModel").Single();
            Assert.Equal(entry.GetProperty("width").GetInt32().ToString(CultureInfo.InvariantCulture),
                (string?)graphModel.Attribute("pageWidth"));
            Assert.Equal(entry.GetProperty("height").GetInt32().ToString(CultureInfo.InvariantCulture),
                (string?)graphModel.Attribute("pageHeight"));
            var cells = tileDocument.Descendants("mxCell").ToArray();
            var cellIds = cells.Select(cell => (string?)cell.Attribute("id")).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
            foreach (var edge in cells.Where(cell => (string?)cell.Attribute("edge") == "1"))
            {
                Assert.Contains((string?)edge.Attribute("source"), cellIds);
                Assert.Contains((string?)edge.Attribute("target"), cellIds);
            }
            var importedTile = LocalFlowchartDrawioParser.Parse(File.ReadAllBytes(editablePath), editable);
            var importedLayout = LocalFlowchartLayoutEngine.Create(importedTile);
            AssertEdgesAvoidUnrelatedNodes(importedLayout);
            Assert.DoesNotContain(importedLayout.Diagnostics ?? Array.Empty<LocalFlowchartLayoutDiagnostic>(),
                diagnostic => diagnostic.Code == "connector-crossings");
            Assert.Equal(importedTile.Edges.Count, importedLayout.Edges.Count);
            for (var edgeIndex = 0; edgeIndex < importedTile.Edges.Count; edgeIndex++)
            {
                var exitPoint = Assert.IsType<LocalFlowchartImportedWaypoint>(importedTile.Edges[edgeIndex].ImportedExitPoint);
                var entryPoint = Assert.IsType<LocalFlowchartImportedWaypoint>(importedTile.Edges[edgeIndex].ImportedEntryPoint);
                var expectedRoute = new[] { new LocalFlowchartLayoutPoint(exitPoint.X, exitPoint.Y) }
                    .Concat((importedTile.Edges[edgeIndex].ImportedWaypoints ?? Array.Empty<LocalFlowchartImportedWaypoint>())
                        .Select(point => new LocalFlowchartLayoutPoint(point.X, point.Y)))
                    .Append(new LocalFlowchartLayoutPoint(entryPoint.X, entryPoint.Y));
                Assert.Equal(expectedRoute, importedLayout.Edges[edgeIndex].Route);
            }
            retainedClippedLabel |= importedTile.Edges.Any(edge => edge.Label is null
                && edge.Details?.Contains("Original connector label: retry", StringComparison.Ordinal) == true);
            Assert.All(importedTile.Edges.Where(edge => edge.Details?.Contains(
                    "Original connector label: retry", StringComparison.Ordinal) == true), edge =>
                Assert.True(edge.Details!.Length <= LocalFlowchartParser.MaximumImportedTooltipLength));
        });
        Assert.True(retainedClippedLabel, "A connector label outside its tile should remain available in its XML tooltip.");
        Assert.True(tileXmlBytes < completeSourceBytes.Length * 5L,
            $"Tile-local XML ({tileXmlBytes} bytes) should stay bounded against one full source ({completeSourceBytes.Length} bytes).");
        for (var index = 1; index < entries.Length; index++)
        {
            var prior = entries[index - 1];
            var current = entries[index];
            Assert.Equal(96, prior.GetProperty("y").GetInt32() + prior.GetProperty("height").GetInt32() - current.GetProperty("y").GetInt32());
            Assert.Equal(96, current.GetProperty("overlapWithTop").GetInt32());
        }
        var firstTilePath = Path.Combine(_root, entries[0].GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        var firstTileBytes = File.ReadAllBytes(firstTilePath);
        var firstEditablePath = Path.Combine(_root, entries[0].GetProperty("editableSource").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        var firstEditableBytes = File.ReadAllBytes(firstEditablePath);
        var unrelated = Path.Combine(_root, "tiles", "canvas", "review-notes.txt");
        File.WriteAllText(unrelated, "keep this user file");
        var repeated = Run("canvas.md", "tiles/canvas.png", "--tile-size", "768", "--overlap", "96", "--overwrite");
        Assert.True(repeated.ExitCode == 0, repeated.Error);
        Assert.Equal(manifestBytes, File.ReadAllBytes(manifestPath));
        Assert.Equal(firstTileBytes, File.ReadAllBytes(firstTilePath));
        Assert.Equal(firstEditableBytes, File.ReadAllBytes(firstEditablePath));
        Assert.Equal(completeSourceBytes, File.ReadAllBytes(completeSourcePath));
        Assert.Equal("keep this user file", File.ReadAllText(unrelated));

        var staleImage = Path.Combine(_root, entries[^1].GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        var staleXml = Path.Combine(_root, entries[^1].GetProperty("editableSource").GetString()!.Replace('/', Path.DirectorySeparatorChar));
        Write("canvas.md", "```brownpants-flow\nflowchart smaller\nnode only process \"One step\"\n```\n");
        var smaller = Run("canvas.md", "tiles/canvas.png", "--tile-size", "768", "--overlap", "96", "--overwrite");
        Assert.True(smaller.ExitCode == 0, smaller.Error);
        using var smallerManifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        Assert.Single(smallerManifest.RootElement.GetProperty("tiles").EnumerateArray());
        Assert.False(File.Exists(staleImage));
        Assert.False(File.Exists(staleXml));
        Assert.True(File.Exists(completeSourcePath));
        var smallerFullSource = XDocument.Load(completeSourcePath);
        Assert.Single(smallerFullSource.Descendants("mxCell"), cell => (string?)cell.Attribute("vertex") == "1");
        Assert.Equal("keep this user file", File.ReadAllText(unrelated));
    }

    [Fact]
    public void Diagram_HelpDocumentsFormatAndSecurityBoundaries()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, Program.Run(new[] { "diagram", "--help" }, output, error));

        Assert.Contains("brownpants-flow", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("--format png|drawio", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("no network", output.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connector crossings", output.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(error.ToString());
    }

    private (int ExitCode, string Output, string Error) Run(string source, string destination, params string[] options)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var args = new[] { "diagram", _root, source, "--output", destination }.Concat(options).ToArray();
        return (Program.Run(args, output, error), output.ToString(), error.ToString());
    }

    private byte[] ReadAfterRun(string source, string destination, params string[] options)
    {
        var result = Run(source, destination, options);
        Assert.Equal(0, result.ExitCode);
        return File.ReadAllBytes(Path.Combine(_root, destination.Replace('/', Path.DirectorySeparatorChar)));
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static uint ReadBigEndian(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));

    private static (byte Red, byte Green, byte Blue) DefaultConnectorRgb
    {
        get
        {
            var color = ChartThemeCatalog.Default.Connector;
            return (color.Red, color.Green, color.Blue);
        }
    }

    private static (byte Red, byte Green, byte Blue) ReadPngPixel(byte[] png, int x, int y)
    {
        var width = checked((int)ReadBigEndian(png, 16));
        var height = checked((int)ReadBigEndian(png, 20));
        Assert.InRange(x, 0, width - 1);
        Assert.InRange(y, 0, height - 1);
        using var compressed = new MemoryStream();
        for (var offset = 8; offset < png.Length;)
        {
            var length = checked((int)ReadBigEndian(png, offset));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT") compressed.Write(png, offset + 8, length);
            offset += length + 12;
            if (type == "IEND") break;
        }
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var rowLength = checked(width * 3 + 1);
        var row = new byte[rowLength];
        for (var rowIndex = 0; rowIndex <= y; rowIndex++)
            Assert.Equal(rowLength, zlib.ReadAtLeast(row, rowLength, throwOnEndOfStream: true));
        Assert.Equal(0, row[0]);
        var pixel = 1 + x * 3;
        return (row[pixel], row[pixel + 1], row[pixel + 2]);
    }

    private static (int Width, int Height, byte[] Pixels) DecodePngPixels(byte[] png)
    {
        var width = checked((int)ReadBigEndian(png, 16));
        var height = checked((int)ReadBigEndian(png, 20));
        using var compressed = new MemoryStream();
        for (var offset = 8; offset < png.Length;)
        {
            var length = checked((int)ReadBigEndian(png, offset));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IDAT") compressed.Write(png, offset + 8, length);
            offset += length + 12;
            if (type == "IEND") break;
        }
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        var scanlines = raw.ToArray();
        var rowLength = checked(width * 3 + 1);
        Assert.Equal(checked(rowLength * height), scanlines.Length);
        var pixels = new byte[checked(width * height * 3)];
        for (var y = 0; y < height; y++)
        {
            var source = y * rowLength;
            Assert.Equal(0, scanlines[source]);
            Buffer.BlockCopy(scanlines, source + 1, pixels, y * width * 3, width * 3);
        }
        return (width, height, pixels);
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xffffffffu;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private const string Fixture = """
        # Approval flow

        ```brownpants-flow
        flowchart approvals
        node start start "Start request"
        node review decision "Approved?"
        node grant process "Grant access"
        node deny end "Show rejection"
        edge start -> review
        edge review -> grant label "yes"
        edge review -> deny label "no"
        edge grant -> review label "verify"
        ```
        """;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
