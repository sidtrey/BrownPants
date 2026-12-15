using System.Text;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using BrownPants.Cli;
using BrownPants.Cli.Analysis;

namespace BrownPants.Tests;

public sealed class ChartThemeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "brownpants-chart-theme-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void ChartThemeCatalog_ProvidesDeterministicAccessiblePalettes()
    {
        Assert.Equal(["blue-water", "default", "high-contrast"], ChartThemeCatalog.All.Select(theme => theme.Name));
        Assert.All(ChartThemeCatalog.All, theme =>
        {
            Assert.Equal(1, theme.SchemaVersion);
            Assert.True(theme.HasAccessibleTextContrast, $"Theme '{theme.Name}' does not meet 4.5:1 text contrast.");
            Assert.True(theme.HasAccessibleConnectorContrast, $"Theme '{theme.Name}' does not meet 3:1 connector contrast.");
            Assert.True(theme.HasAccessibleShapeContrast, $"Theme '{theme.Name}' does not meet 3:1 shape-outline contrast.");
            Assert.Equal(7, theme.Shapes.Count);
        });

        Assert.True(ChartThemeCatalog.TryGet("DEFAULT", out var defaultTheme));
        Assert.Equal("#223146", defaultTheme.Text.ToHex());
        Assert.Equal("#fff5d6", defaultTheme.Shape(LocalFlowchartNodeShape.Decision).Fill.ToHex());
        Assert.False(ChartThemeCatalog.TryGet("unknown", out _));
    }

    [Fact]
    public void ChartThemeParser_ParsesCompleteCustomThemeAndChecksContrast()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");

        var theme = ChartThemeParser.Parse(File.ReadAllBytes(fixture), "blue-water.json");

        Assert.Equal("Blue Water", theme.Name);
        Assert.Equal(1, theme.SchemaVersion);
        Assert.Equal("#eaf6fa", theme.Canvas.ToHex());
        Assert.Equal("#cde8f5", theme.Shape(LocalFlowchartNodeShape.Decision).Fill.ToHex());
        Assert.Equal(10, theme.Shapes.Count);
        Assert.Equal("#d8ebf2", theme.Shape(LocalFlowchartNodeShape.Hexagon).Fill.ToHex());
        Assert.Equal("#d1e8ee", theme.Shape(LocalFlowchartNodeShape.Triangle).Fill.ToHex());
        Assert.Equal("#dcedf3", theme.Shape(LocalFlowchartNodeShape.Trapezoid).Fill.ToHex());
        Assert.True(theme.HasAccessibleTextContrast);
        Assert.True(theme.HasAccessibleShapeContrast);
    }

    [Fact]
    public void ChartThemeParser_OldSchemaV1ThemeFallsBackToProcessForExtendedShapes()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        var json = JsonNode.Parse(File.ReadAllBytes(fixture)!)!;
        var shapes = json["shapes"]!.AsObject();
        shapes.Remove("hexagon");
        shapes.Remove("triangle");
        shapes.Remove("trapezoid");

        var theme = ChartThemeParser.Parse(Encoding.UTF8.GetBytes(json.ToJsonString()), "legacy-theme.json");

        Assert.Equal(7, theme.Shapes.Count);
        Assert.Equal(theme.Shape(LocalFlowchartNodeShape.Process), theme.Shape(LocalFlowchartNodeShape.Hexagon));
        Assert.Equal(theme.Shape(LocalFlowchartNodeShape.Process), theme.Shape(LocalFlowchartNodeShape.Triangle));
        Assert.Equal(theme.Shape(LocalFlowchartNodeShape.Process), theme.Shape(LocalFlowchartNodeShape.Trapezoid));
    }

    [Fact]
    public void ChartThemeParser_RejectsOversizedOrInvalidUtf8()
    {
        var oversized = new byte[ChartThemeParser.MaximumThemeBytes + 1];
        var sizeError = Assert.Throws<LocalFlowchartFormatException>(() =>
            ChartThemeParser.Parse(oversized, "large-theme.json"));
        Assert.Contains("byte limit", sizeError.Message, StringComparison.Ordinal);

        var encodingError = Assert.Throws<LocalFlowchartFormatException>(() =>
            ChartThemeParser.Parse([0xff, 0xfe], "invalid-encoding.json"));
        Assert.Contains("valid UTF-8 JSON", encodingError.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "schemaVersion must be the integer 1")]
    [InlineData("\"name\": \"Blue Water\",", "\"name\": \"Blue Water\", \"extra\": 1,", "unknown property")]
    [InlineData("\"name\": \"Blue Water\",", "\"name\": \"Blue Water\", \"name\": \"Duplicate\",", "duplicate property")]
    [InlineData("\"connector\": \"#28758C\"", "\"connector\": \"red\"", "must use #RRGGBB")]
    [InlineData("\"connector\": \"#28758C\"", "\"connector\": \"#EAF6FA\"", "3:1 contrast against canvas")]
    [InlineData("\"fill\": \"#CDEFE3\", \"stroke\": \"#1F6475\"", "\"fill\": \"#CDEFE3\", \"stroke\": \"#CDEFE3\"", "3:1 contrast against shapes.start.fill")]
    [InlineData("\"text\": \"#16323D\"", "\"text\": \"#FFFFFF\"", "at least 4.5:1 contrast")]
    public void ChartThemeParser_RejectsInvalidSchemaAndLowContrast(string oldValue, string newValue, string expectedMessage)
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        var json = File.ReadAllText(fixture).Replace(oldValue, newValue, StringComparison.Ordinal);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            ChartThemeParser.Parse(Encoding.UTF8.GetBytes(json), "invalid-theme.json"));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChartThemeParser_RejectsConnectorThatBlendsIntoTargetShapeFill()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        var theme = JsonNode.Parse(File.ReadAllText(fixture))!.AsObject();
        theme["canvas"] = "#000000";
        theme["text"] = "#FFFFFF";
        foreach (var shape in theme["shapes"]!.AsObject().Select(entry => entry.Value!.AsObject()))
        {
            shape["fill"] = "#28758C";
            shape["stroke"] = "#FFFFFF";
        }

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            ChartThemeParser.Parse(Encoding.UTF8.GetBytes(theme.ToJsonString()), "low-arrow-contrast.json"));

        Assert.Contains("connector color must have at least 3:1 contrast against shapes.start.fill", exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChartThemeParser_RejectsShapeStrokeThatBlendsIntoCanvas()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        var theme = JsonNode.Parse(File.ReadAllText(fixture))!.AsObject();
        theme["canvas"] = "#FFFFFF";
        theme["text"] = "#FFFFFF";
        foreach (var shape in theme["shapes"]!.AsObject().Select(entry => entry.Value!.AsObject()))
        {
            shape["fill"] = "#000000";
            shape["stroke"] = "#FFFFFF";
        }

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            ChartThemeParser.Parse(Encoding.UTF8.GetBytes(theme.ToJsonString()), "low-shape-outline-contrast.json"));

        Assert.Contains("shapes.start.stroke must have at least 3:1 contrast against canvas", exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagram_BuiltInThemeStylesPngAndEditableXmlWithoutChangingGraphGeometry()
    {
        Directory.CreateDirectory(_root);
        Write("input.md", """
            ```brownpants-flow
            flowchart ThemeCheck
            node start start "Begin"
            node decide decision "Ready?"
            node process process "Run task"
            edge start -> decide
            edge decide -> process label "yes"
            ```
            """);

        var plain = Run("input.md", "plain.png");
        var themed = Run("input.md", "blue.png", "--theme", "blue-water");
        Assert.Equal(0, plain.ExitCode);
        Assert.Equal(0, themed.ExitCode);

        var plainXml = XDocument.Load(Path.Combine(_root, "plain.drawio"));
        var blueXml = XDocument.Load(Path.Combine(_root, "blue.drawio"));
        Assert.Equal("#eaf6fa", (string?)blueXml.Descendants("mxGraphModel").Single().Attribute("background"));
        var blueRoot = blueXml.Descendants("root").Single();
        var decision = blueRoot.Elements("mxCell").Single(cell => (string?)cell.Attribute("value") == "Ready?");
        Assert.Equal("#cde8f5", StyleValue((string?)decision.Attribute("style"), "fillColor"));
        Assert.Equal("#16323d", StyleValue((string?)decision.Attribute("style"), "fontColor"));
        Assert.All(blueRoot.Elements("mxCell").Where(cell => (string?)cell.Attribute("edge") == "1"), edge =>
            Assert.Equal("#28758c", StyleValue((string?)edge.Attribute("style"), "strokeColor")));
        Assert.Equal(GraphGeometry(plainXml), GraphGeometry(blueXml));
        var bluePixels = PngPixels(File.ReadAllBytes(Path.Combine(_root, "blue.png"))).ToHashSet();
        Assert.Contains(((byte)234, (byte)246, (byte)250), bluePixels);
        Assert.Contains(((byte)205, (byte)232, (byte)245), bluePixels);
        Assert.Contains(((byte)40, (byte)117, (byte)140), bluePixels);
        Assert.NotEqual(File.ReadAllBytes(Path.Combine(_root, "plain.png")), File.ReadAllBytes(Path.Combine(_root, "blue.png")));

        var repeated = Run("input.md", "blue-repeat.png", "--theme", "blue-water");
        Assert.Equal(0, repeated.ExitCode);
        Assert.Equal(File.ReadAllBytes(Path.Combine(_root, "blue.png")), File.ReadAllBytes(Path.Combine(_root, "blue-repeat.png")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(_root, "blue.drawio")), File.ReadAllBytes(Path.Combine(_root, "blue-repeat.drawio")));
    }

    [Theory]
    [InlineData("default", "#f7f9fc")]
    [InlineData("blue-water", "#eaf6fa")]
    [InlineData("high-contrast", "#ffffff")]
    public void Diagram_EachNamedThemeUsesItsDeclaredCanvas(string themeName, string expectedCanvas)
    {
        Directory.CreateDirectory(_root);
        Write("input.md", """
            ```brownpants-flow
            flowchart Palette
            node start start "Begin"
            node end end "Done"
            edge start -> end
            ```
            """);

        var result = Run("input.md", "named.png", "--theme", themeName);

        Assert.True(result.ExitCode == 0, result.Error);
        var xml = XDocument.Load(Path.Combine(_root, "named.drawio"));
        Assert.Equal(expectedCanvas, (string?)xml.Descendants("mxGraphModel").Single().Attribute("background"));
        var expectedRgb = (Convert.ToByte(expectedCanvas.Substring(1, 2), 16),
            Convert.ToByte(expectedCanvas.Substring(3, 2), 16), Convert.ToByte(expectedCanvas.Substring(5, 2), 16));
        Assert.Contains(PngPixels(File.ReadAllBytes(Path.Combine(_root, "named.png"))), pixel => pixel == expectedRgb);
    }

    [Fact]
    public void Diagram_CustomThemeFileIsRepositoryLocalAndInvalidSelectionWritesNothing()
    {
        Directory.CreateDirectory(_root);
        Write("input.md", """
            ```brownpants-flow
            flowchart CustomTheme
            node start start "Begin"
            node h hexagon "Hexagon"
            node t triangle "Triangle"
            node z trapezoid "Trapezoid"
            node finish end "Done"
            edge start -> h
            edge h -> t
            edge t -> z
            edge z -> finish
            ```
            """);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        Write("themes/team.json", File.ReadAllText(fixture));

        var valid = Run("input.md", "custom.png", "--theme-file", "themes/team.json");
        Assert.Equal(0, valid.ExitCode);
        var themedXml = XDocument.Load(Path.Combine(_root, "custom.drawio"));
        Assert.Equal("#eaf6fa", (string?)themedXml.Descendants("mxGraphModel").Single().Attribute("background"));
        foreach (var (label, fill) in new[]
        {
            ("Hexagon", "#d8ebf2"), ("Triangle", "#d1e8ee"), ("Trapezoid", "#dcedf3")
        })
            Assert.Equal(fill, StyleValue((string?)themedXml.Descendants("mxCell")
                .Single(cell => (string?)cell.Attribute("value") == label).Attribute("style"), "fillColor"));
        var renderedPixels = PngPixels(File.ReadAllBytes(Path.Combine(_root, "custom.png")));
        foreach (var fill in new[] { "#d8ebf2", "#d1e8ee", "#dcedf3" })
            Assert.Contains(ParseRgb(fill), renderedPixels);

        var escaped = Run("input.md", "escaped.png", "--theme-file", "../outside.json");
        Assert.NotEqual(0, escaped.ExitCode);
        Assert.Contains("escapes the selected repository", escaped.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "escaped.png")));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.drawio")));

        var conflicting = Run("input.md", "conflicting.png", "--theme", "blue-water", "--theme-file", "themes/team.json");
        Assert.NotEqual(0, conflicting.ExitCode);
        Assert.Contains("either --theme or --theme-file", conflicting.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "conflicting.png")));

        Write("themes/invalid.json", "{\"schemaVersion\": 2}");
        var invalid = Run("input.md", "invalid.png", "--theme-file", "themes/invalid.json");
        Assert.NotEqual(0, invalid.ExitCode);
        Assert.Contains("schemaVersion must be the integer 1", invalid.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "invalid.png")));
        Assert.False(File.Exists(Path.Combine(_root, "invalid.drawio")));

        var oversizedThemePath = Path.Combine(_root, "themes", "large.json");
        File.WriteAllBytes(oversizedThemePath, new byte[ChartThemeParser.MaximumThemeBytes + 1]);
        var oversized = Run("input.md", "large.png", "--theme-file", "themes/large.json");
        Assert.NotEqual(0, oversized.ExitCode);
        Assert.Contains("byte limit", oversized.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "large.png")));
    }

    [Fact]
    public void Diagram_ThemeAppliesExtendedShapeRolesToImportedDrawio()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="hex" value="Hexagon" style="shape=hexagon;whiteSpace=wrap;html=0;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1"><mxGeometry x="0" y="0" width="160" height="100" as="geometry"/></mxCell>
            <mxCell id="tri" value="Triangle" style="shape=triangle;whiteSpace=wrap;html=0;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1"><mxGeometry x="220" y="0" width="320" height="160" as="geometry"/></mxCell>
            <mxCell id="trap" value="Trapezoid" style="shape=trapezoid;whiteSpace=wrap;html=0;fillColor=#ffffff;strokeColor=#000000;" vertex="1" parent="1"><mxGeometry x="600" y="0" width="240" height="100" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "extended-shapes.drawio");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        var theme = ChartThemeParser.Parse(File.ReadAllBytes(fixture), "blue-water.json");
        var png = LocalFlowchartPngRenderer.RenderLayout(layout, theme: theme);
        using var xmlStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, xmlStream, theme);
        var sidecar = XDocument.Load(new MemoryStream(xmlStream.ToArray()));

        foreach (var (cellId, expectedFill) in new[]
        {
            ("hex", "#d8ebf2"), ("tri", "#d1e8ee"), ("trap", "#dcedf3")
        })
        {
            var cell = sidecar.Descendants("mxCell").Single(item => (string?)item.Attribute("id") == cellId);
            Assert.Equal(expectedFill, StyleValue((string?)cell.Attribute("style"), "fillColor"));
            Assert.Contains(ParseRgb(expectedFill), PngPixels(png));
        }
    }

    [Fact]
    public void Diagram_ThemesSupportedDrawioImportAndPreservesGeometryWaypointsAndOtherStyleKeys()
    {
        Directory.CreateDirectory(_root);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DrawioCompatibility", "waypoints-page.drawio");
        File.Copy(fixture, Path.Combine(_root, "input.drawio"));

        var original = Run("input.drawio", "original.drawio", "--input-format", "drawio", "--format", "drawio");
        var themed = Run("input.drawio", "themed.png", "--input-format", "drawio", "--theme", "blue-water");
        Assert.Equal(0, original.ExitCode);
        Assert.Equal(0, themed.ExitCode);

        var originalXml = XDocument.Load(Path.Combine(_root, "original.drawio"));
        var themedXml = XDocument.Load(Path.Combine(_root, "themed.drawio"));
        Assert.Equal(GraphGeometry(originalXml), GraphGeometry(themedXml));
        var graphModel = themedXml.Descendants("mxGraphModel").Single();
        Assert.Equal("#eaf6fa", (string?)graphModel.Attribute("background"));
        var root = graphModel.Element("root")!;
        var node = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "left");
        Assert.StartsWith("rounded=", (string?)node.Attribute("style"));
        Assert.Equal("#ffffff", StyleValue((string?)node.Attribute("style"), "fillColor"));
        var edge = root.Elements("mxCell").Single(cell => (string?)cell.Attribute("id") == "route");
        Assert.StartsWith("edgeStyle=orthogonalEdgeStyle", (string?)edge.Attribute("style"));
        Assert.Equal("#28758c", StyleValue((string?)edge.Attribute("style"), "strokeColor"));
        Assert.Equal(new (string? X, string? Y)[] { ("250", "110"), ("250", "430") }, edge.Element("mxGeometry")!
            .Elements("Array").Elements("mxPoint")
            .Select(point => ((string?)point.Attribute("x"), (string?)point.Attribute("y"))).ToArray());
    }

    [Fact]
    public void Diagram_CliUsesImportedPageBackgroundUntilThemeIsSelected()
    {
        Directory.CreateDirectory(_root);
        Write("input.drawio", """
            <mxfile><diagram id="theme" name="Theme"><mxGraphModel pageWidth="400" pageHeight="300" background="#123456"><root>
              <mxCell id="0"/><mxCell id="1" parent="0"/>
              <mxCell id="node" value="N" style="rounded=0;shadow=0;fillColor=#FF0000;strokeColor=#000000;fontColor=#FFFFFF;" vertex="1" parent="1"><mxGeometry x="40" y="40" width="120" height="60" as="geometry"/></mxCell>
            </root></mxGraphModel></diagram></mxfile>
            """);

        var original = Run("input.drawio", "original.png", "--input-format", "drawio");
        var themed = Run("input.drawio", "themed.png", "--input-format", "drawio", "--theme", "blue-water");

        Assert.Equal(0, original.ExitCode);
        Assert.Equal(0, themed.ExitCode);
        var originalPixels = PngPixels(File.ReadAllBytes(Path.Combine(_root, "original.png"))).ToHashSet();
        var themedPixels = PngPixels(File.ReadAllBytes(Path.Combine(_root, "themed.png"))).ToHashSet();
        Assert.Contains(((byte)18, (byte)52, (byte)86), originalPixels);
        Assert.Contains(((byte)255, (byte)0, (byte)0), originalPixels);
        Assert.DoesNotContain(((byte)18, (byte)52, (byte)86), themedPixels);
        Assert.Contains(((byte)234, (byte)246, (byte)250), themedPixels);
        Assert.Contains(((byte)255, (byte)255, (byte)255), themedPixels);
        Assert.DoesNotContain(((byte)255, (byte)0, (byte)0), themedPixels);
    }

    [Fact]
    public void Diagram_ExplicitThemeOverridesImportedColorsInPngWhileOmittedThemePreservesThem()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "N", 1, 0,
            ImportedStyle: "rounded=0;shadow=0;fillColor=#FF0000;strokeColor=#0000FF;fontColor=#00FF00;");
        var edge = new LocalFlowchartEdge("node", "node", "edge", 2, 0,
            ImportedStyle: "strokeColor=#FF0000;fontColor=#00FF00;labelBackgroundColor=#0000FF;endArrow=block;endFillColor=#00FFFF;endStrokeColor=#FF00FF;");
        var layout = new LocalFlowchartLayout(240, 160, 0,
            [new LocalFlowchartLayoutNode(node, 40, 40, 120, 60, ["N"], 0)],
            [new LocalFlowchartLayoutEdge(edge, [new(40, 130), new(220, 130)], 130, 130, 80, 28, ["edge"])],
            LocalFlowchartDirection.TopDown);
        Assert.True(ChartThemeCatalog.TryGet("blue-water", out var theme));

        var originalPixels = PngPixels(LocalFlowchartPngRenderer.RenderLayout(layout));
        var themedPixels = PngPixels(LocalFlowchartPngRenderer.RenderLayout(layout, theme));

        Assert.Contains(((byte)255, (byte)0, (byte)0), originalPixels);
        Assert.Contains(((byte)0, (byte)0, (byte)255), originalPixels);
        Assert.Contains(((byte)0, (byte)255, (byte)0), originalPixels);
        Assert.Contains(((byte)0, (byte)255, (byte)255), originalPixels);
        Assert.Contains(((byte)255, (byte)0, (byte)255), originalPixels);
        Assert.Contains(((byte)255, (byte)255, (byte)255), themedPixels);
        Assert.Contains(((byte)31, (byte)100, (byte)117), themedPixels);
        Assert.Contains(((byte)22, (byte)50, (byte)61), themedPixels);
        Assert.Contains(((byte)40, (byte)117, (byte)140), themedPixels);
        Assert.DoesNotContain(((byte)255, (byte)0, (byte)0), themedPixels);
        Assert.DoesNotContain(((byte)0, (byte)0, (byte)255), themedPixels);
        Assert.DoesNotContain(((byte)0, (byte)255, (byte)0), themedPixels);
        Assert.DoesNotContain(((byte)0, (byte)255, (byte)255), themedPixels);
        Assert.DoesNotContain(((byte)255, (byte)0, (byte)255), themedPixels);

        var document = new LocalFlowchartDocument("themed-marker-colors", "themed-marker-colors.drawio", [node], [edge]);
        using var sidecarStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, sidecarStream, theme);
        var sidecar = XDocument.Load(new MemoryStream(sidecarStream.ToArray()));
        var edgeStyle = (string)sidecar.Descendants("mxCell").Single(cell => (string?)cell.Attribute("edge") == "1")
            .Attribute("style")!;
        Assert.Equal(theme.Connector.ToHex(), StyleValue(edgeStyle, "endFillColor"));
        Assert.Equal(theme.Connector.ToHex(), StyleValue(edgeStyle, "endStrokeColor"));
    }

    [Fact]
    public void Diagram_ExplicitThemePreservesImportedNoneColorsInPngAndEditableXml()
    {
        const string xml = """
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="source" value="Source" style="rounded=0;shadow=0;fillColor=none;strokeColor=none;" vertex="1" parent="1"><mxGeometry x="20" y="20" width="160" height="60" as="geometry"/></mxCell>
            <mxCell id="target" value="Target" style="rounded=0;shadow=0;fillColor=none;strokeColor=none;" vertex="1" parent="1"><mxGeometry x="240" y="20" width="160" height="60" as="geometry"/></mxCell>
            <mxCell id="edge" style="strokeColor=none;endArrow=block;" edge="1" parent="1" source="source" target="target"><mxGeometry relative="1" as="geometry"/></mxCell>
            </root></mxGraphModel>
            """;
        var document = LocalFlowchartDrawioParser.Parse(Encoding.UTF8.GetBytes(xml), "none-colors.drawio");
        var layout = LocalFlowchartLayoutEngine.Create(document);
        Assert.True(ChartThemeCatalog.TryGet("blue-water", out var theme));

        var pixels = PngPixels(LocalFlowchartPngRenderer.RenderLayout(layout, theme)).ToHashSet();
        using var xmlStream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(document, layout, xmlStream, theme);
        var sidecar = XDocument.Load(new MemoryStream(xmlStream.ToArray()));
        var sourceStyle = (string)sidecar.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "source").Attribute("style")!;
        var edgeStyle = (string)sidecar.Descendants("mxCell").Single(cell => (string?)cell.Attribute("id") == "edge").Attribute("style")!;

        Assert.Equal("none", StyleValue(sourceStyle, "fillColor"));
        Assert.Equal("none", StyleValue(sourceStyle, "strokeColor"));
        Assert.Equal("none", StyleValue(edgeStyle, "strokeColor"));
        Assert.DoesNotContain($"fillColor={theme.Shape(LocalFlowchartNodeShape.Process).Fill.ToHex()}", sourceStyle,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ParseRgb(theme.Shape(LocalFlowchartNodeShape.Process).Fill.ToHex()), pixels);
        Assert.DoesNotContain(ParseRgb(theme.Connector.ToHex()), pixels);
    }

    [Fact]
    public void Diagram_ImportedPageBackgroundIsPreservedUnlessThemeOverridesIt()
    {
        var node = new LocalFlowchartNode("node", LocalFlowchartNodeShape.Process, "N", 1, 0,
            ImportedGeometry: new LocalFlowchartImportedGeometry(0, 0, 120, 60),
            ImportedStyle: "rounded=0;shadow=0;");
        var document = new LocalFlowchartDocument("background", "background.drawio", [node], [],
            ImportedBackground: "#123456");
        Assert.True(ChartThemeCatalog.TryGet("blue-water", out var theme));

        var plainPixels = PngPixels(LocalFlowchartPngRenderer.Render(document)).ToHashSet();
        var tiledPixels = PngPixels(LocalFlowchartPngRenderer.RenderTiles(document, 256, 0).Single().Png).ToHashSet();
        var themedPixels = PngPixels(LocalFlowchartPngRenderer.Render(document, theme: theme)).ToHashSet();

        Assert.Contains(((byte)18, (byte)52, (byte)86), plainPixels);
        Assert.Contains(((byte)18, (byte)52, (byte)86), tiledPixels);
        Assert.DoesNotContain(((byte)18, (byte)52, (byte)86), themedPixels);
        Assert.Contains(((byte)234, (byte)246, (byte)250), themedPixels);
    }

    [Fact]
    public void Diagram_CustomThemeIsSharedByEveryTiledPngAndEditableSource()
    {
        Directory.CreateDirectory(_root);
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "tiled-release-pipeline.md");
        File.Copy(fixture, Path.Combine(_root, "pipeline.md"));
        var themeFixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
        Directory.CreateDirectory(Path.Combine(_root, "themes"));
        File.Copy(themeFixture, Path.Combine(_root, "themes", "team.json"));

        var result = Run("pipeline.md", "release/pipeline.png", "--theme-file", "themes/team.json",
            "--tile-size", "1800", "--overlap", "128");

        Assert.True(result.ExitCode == 0, result.Error);
        var manifestPath = Path.Combine(_root, "release", "pipeline", "pipeline.tiles.json");
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var entries = manifest.RootElement.GetProperty("tiles").EnumerateArray().ToArray();
        Assert.Equal(4, entries.Length);
        foreach (var entry in entries)
        {
            var imagePath = Path.Combine(_root, entry.GetProperty("image").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            var xmlPath = Path.Combine(_root, entry.GetProperty("editableSource").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            Assert.Contains(PngPixels(File.ReadAllBytes(imagePath)), pixel => pixel == ((byte)234, (byte)246, (byte)250));
            var xml = XDocument.Load(xmlPath);
            Assert.Equal("#eaf6fa", (string?)xml.Descendants("mxGraphModel").Single().Attribute("background"));
            var tileNodeCount = xml.Descendants("mxCell").Count(cell => (string?)cell.Attribute("vertex") == "1");
            Assert.InRange(tileNodeCount, 1, 27);
            _ = LocalFlowchartDrawioParser.Parse(File.ReadAllBytes(xmlPath), xmlPath);
        }
    }

    [Fact]
    public void Diagram_OmittedThemeMatchesExplicitDefaultBytes()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalFlowcharts", "compact-release-check.md");
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "compact-release-check.md"), File.ReadAllText(fixture));
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = Program.Run(["diagram", _root, "compact-release-check.md", "--output", "compact-release-check.png"], output, error);

        Assert.True(exitCode == 0, error.ToString());
        var explicitDefaultOutput = new StringWriter();
        var explicitDefaultError = new StringWriter();
        var explicitDefaultExitCode = Program.Run(
            ["diagram", _root, "compact-release-check.md", "--output", "explicit-default.png", "--theme", "default"],
            explicitDefaultOutput, explicitDefaultError);

        Assert.True(explicitDefaultExitCode == 0, explicitDefaultError.ToString());
        Assert.Equal(File.ReadAllBytes(Path.Combine(_root, "compact-release-check.png")),
            File.ReadAllBytes(Path.Combine(_root, "explicit-default.png")));
        Assert.Equal(File.ReadAllBytes(Path.Combine(_root, "compact-release-check.drawio")),
            File.ReadAllBytes(Path.Combine(_root, "explicit-default.drawio")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private (int ExitCode, string Output, string Error) Run(string source, string destination, params string[] options)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var args = new[] { "diagram", _root, source, "--output", destination }.Concat(options).ToArray();
        return (Program.Run(args, output, error), output.ToString(), error.ToString());
    }

    private void Write(string path, string content)
    {
        var fullPath = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private static string GraphGeometry(XDocument document) => string.Join('|',
        document.Descendants("mxCell").Where(cell => (string?)cell.Attribute("vertex") == "1")
            .OrderBy(cell => (string?)cell.Attribute("id"), StringComparer.Ordinal)
            .Select(cell => $"{cell.Attribute("id")?.Value}:{cell.Element("mxGeometry")?.Attribute("x")?.Value},{cell.Element("mxGeometry")?.Attribute("y")?.Value},{cell.Element("mxGeometry")?.Attribute("width")?.Value},{cell.Element("mxGeometry")?.Attribute("height")?.Value}")
        .Concat(document.Descendants("mxCell").Where(cell => (string?)cell.Attribute("edge") == "1")
            .OrderBy(cell => (string?)cell.Attribute("id"), StringComparer.Ordinal)
            .Select(cell => $"{cell.Attribute("id")?.Value}:{cell.Attribute("source")?.Value}->{cell.Attribute("target")?.Value}")));

    private static string? StyleValue(string? style, string key) => style?.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2)).Where(parts => parts.Length == 2 && parts[0] == key)
        .Select(parts => parts[1]).SingleOrDefault();

    private static IEnumerable<(byte Red, byte Green, byte Blue)> PngPixels(byte[] png)
    {
        var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        using var compressed = new MemoryStream();
        var offset = 8;
        while (offset < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            var kind = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (kind == "IDAT") compressed.Write(png, offset + 8, length);
            offset += 12 + length;
            if (kind == "IEND") break;
        }
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var rowLength = checked(width * 3 + 1);
        var scanlines = new byte[checked(rowLength * height)];
        zlib.ReadExactly(scanlines);
        for (var y = 0; y < height; y++)
        {
            var row = y * rowLength;
            if (scanlines[row] != 0) throw new InvalidDataException("Expected unfiltered BrownPants PNG scanlines.");
            for (var x = 0; x < width; x++)
            {
                var pixel = row + 1 + x * 3;
                yield return (scanlines[pixel], scanlines[pixel + 1], scanlines[pixel + 2]);
            }
        }
    }

    private static (byte Red, byte Green, byte Blue) ParseRgb(string hex) =>
        (Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16),
            Convert.ToByte(hex.Substring(5, 2), 16));
}
