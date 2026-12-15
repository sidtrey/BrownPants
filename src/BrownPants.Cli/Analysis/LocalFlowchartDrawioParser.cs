using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BrownPants.Cli.Analysis;

internal static class LocalFlowchartDrawioParser
{
    private const int MaximumInflatedDiagramBytes = 128 * 1024 * 1024;
    private static readonly HashSet<string> SupportedArrowTypes = new(StringComparer.Ordinal)
    {
        "none", "classic", "classicThin", "block", "blockThin", "open", "openThin", "oval",
        "diamond", "diamondThin", "box", "halfCircle", "circle", "circlePlus", "cross",
        "baseDash", "doubleBlock", "dash", "async", "openAsync", "manyOptional", "ERone", "ERmany",
        "ERmandOne", "ERoneToMany", "ERzeroToMany", "ERzeroToOne"
    };

    internal static LocalFlowchartDocument Parse(ReadOnlyMemory<byte> bytes, string sourcePath)
    {
        if (bytes.Length > LocalFlowchartParser.MaximumSourceBytes)
            throw Error(sourcePath, $"input exceeds the {LocalFlowchartParser.MaximumSourceBytes}-byte limit");

        XDocument xml;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = LocalFlowchartParser.MaximumSourceBytes,
                MaxCharactersFromEntities = 0,
                IgnoreComments = true,
                IgnoreWhitespace = true
            };
            using var stream = new MemoryStream(bytes.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, settings);
            xml = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException exception)
        {
            throw Error(sourcePath, $"invalid or unsafe XML: {exception.Message}");
        }

        var root = xml.Root ?? throw Error(sourcePath, "document has no root element");
        XElement model;
        string diagramId;
        string? pageName = null;
        if (root.Name == "mxGraphModel")
        {
            model = root;
            diagramId = Path.GetFileNameWithoutExtension(sourcePath);
        }
        else if (root.Name == "mxfile")
        {
            RejectUnknownAttributes(root, ["host", "agent", "version", "type", "modified", "etag", "compressed"], sourcePath, "mxfile");
            if (root.Elements().Any(element => element.Name != "diagram"))
                throw Error(sourcePath, "mxfile contains an unsupported element");
            var pages = root.Elements("diagram").ToArray();
            if (pages.Length != 1)
                throw Error(sourcePath, $"expected exactly one diagram page; found {pages.Length}");
            var page = pages[0];
            RejectUnknownAttributes(page, ["id", "name"], sourcePath, "diagram page");
            diagramId = (string?)page.Attribute("id") ?? Path.GetFileNameWithoutExtension(sourcePath);
            pageName = (string?)page.Attribute("name");
            var pageElements = page.Elements().ToArray();
            if (pageElements.Length == 0)
                model = DecodeCompressedPage(page, sourcePath);
            else if (pageElements.Length == 1 && pageElements[0].Name == "mxGraphModel")
                model = pageElements[0];
            else
                throw Error(sourcePath, "diagram page has unsupported child elements");
        }
        else
        {
            throw Error(sourcePath, $"unsupported root element <{root.Name.LocalName}>; expected <mxfile> or <mxGraphModel>");
        }

        if (model.Elements().Any(element => element.Name != "root"))
            throw Error(sourcePath, "mxGraphModel contains an unsupported child element");
        RejectUnknownAttributes(model, ["dx", "dy", "grid", "gridSize", "guides", "tooltips", "connect", "arrows", "fold", "page", "pageScale", "pageWidth", "pageHeight", "math", "shadow", "background"], sourcePath, "mxGraphModel");
        var importedBackground = (string?)model.Attribute("background");
        if (importedBackground is not null && (importedBackground.Length != 7 || importedBackground[0] != '#'
            || importedBackground.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0))
            throw Error(sourcePath, "mxGraphModel background must use #RRGGBB hex format");
        var graphRoot = model.Element("root") ?? throw Error(sourcePath, "mxGraphModel has no root cell container");
        if (graphRoot.Elements().Any(element => element.Name != "mxCell"))
            throw Error(sourcePath, "user objects, embedded shapes, and non-cell root elements are unsupported");

        var cells = graphRoot.Elements("mxCell").ToArray();
        if (cells.Length > LocalFlowchartParser.MaximumNodes + LocalFlowchartParser.MaximumEdges + 2)
            throw Error(sourcePath, "cell count exceeds the supported node and edge limits");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cell in cells)
        {
            RejectUnknownAttributes(cell, ["id", "value", "style", "tooltip", "vertex", "edge", "parent", "source", "target"], sourcePath, "mxCell");
            var id = (string?)cell.Attribute("id");
            if (string.IsNullOrEmpty(id) || !ids.Add(id))
                throw Error(sourcePath, "cell IDs must be non-empty and unique");
            if (id is "__proto__" or "constructor" or "prototype")
                throw Error(sourcePath, $"cell ID '{id}' is reserved");
        }
        if (!cells.Any(cell => (string?)cell.Attribute("id") == "0")
            || !cells.Any(cell => (string?)cell.Attribute("id") == "1" && (string?)cell.Attribute("parent") == "0"))
            throw Error(sourcePath, "mxGraphModel must contain root cell 0 and default layer cell 1");

        var nodeCells = new List<(XElement Cell, string Id, LocalFlowchartNodeShape Shape, string Label, int X, int Y, int Width, int Height)>();
        var edgeCells = new List<XElement>();
        foreach (var cell in cells.Where(cell => (string?)cell.Attribute("id") is not ("0" or "1")))
        {
            if ((string?)cell.Attribute("vertex") == "1" && (string?)cell.Attribute("edge") != "1")
            {
                if ((string?)cell.Attribute("parent") != "1")
                    throw Error(sourcePath, "nested or non-default layers are not supported");
                RejectExternalFeatures(cell, sourcePath);
                var label = (string?)cell.Attribute("value") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(label)
                    || LocalFlowchartParser.ExceedsUnicodeScalarLimit(label, LocalFlowchartParser.MaximumLabelLength)
                    || label.Any(character => char.IsControl(character) && character != '\n'))
                    throw Error(sourcePath, $"cell '{(string?)cell.Attribute("id")}' has an empty, oversized, or unsupported label");
                var tooltip = (string?)cell.Attribute("tooltip");
                if (LocalFlowchartParser.ExceedsUnicodeScalarLimit(tooltip, LocalFlowchartParser.MaximumImportedTooltipLength))
                    throw Error(sourcePath, $"vertex '{(string?)cell.Attribute("id")}' has an oversized tooltip");
                if (HasUnsupportedControlCharacters(tooltip))
                    throw Error(sourcePath, $"vertex '{(string?)cell.Attribute("id")}' tooltip contains unsupported control characters");
                var geometries = cell.Elements().ToArray();
                if (geometries.Length != 1) throw Error(sourcePath, $"vertex '{(string?)cell.Attribute("id")}' must contain exactly one geometry");
                var geometry = geometries[0];
                RejectUnknownAttributes(geometry, ["x", "y", "width", "height", "as"], sourcePath, "vertex geometry");
                if (geometry.Name != "mxGeometry" || (string?)geometry.Attribute("as") != "geometry" || geometry.HasElements)
                    throw Error(sourcePath, $"vertex '{(string?)cell.Attribute("id")}' has unsupported geometry");
                var shape = ParseShape((string?)cell.Attribute("style"), sourcePath, (string?)cell.Attribute("id") ?? "?");
                nodeCells.Add((cell, (string)cell.Attribute("id")!, shape, label,
                    ReadCoordinate(geometry, "x", sourcePath), ReadCoordinate(geometry, "y", sourcePath),
                    ReadDimension(geometry, "width", sourcePath), ReadDimension(geometry, "height", sourcePath)));
                if (nodeCells.Count > LocalFlowchartParser.MaximumNodes)
                    throw Error(sourcePath, $"node count exceeds {LocalFlowchartParser.MaximumNodes}");
            }
            else if ((string?)cell.Attribute("edge") == "1" && (string?)cell.Attribute("vertex") != "1")
            {
                if ((string?)cell.Attribute("parent") != "1")
                    throw Error(sourcePath, "nested or non-default layers are not supported");
                RejectExternalFeatures(cell, sourcePath);
                edgeCells.Add(cell);
                if (edgeCells.Count > LocalFlowchartParser.MaximumEdges)
                    throw Error(sourcePath, $"edge count exceeds {LocalFlowchartParser.MaximumEdges}");
            }
            else
            {
                throw Error(sourcePath, $"cell '{(string?)cell.Attribute("id")}' is not a supported vertex or edge");
            }
        }
        if (nodeCells.Count == 0) throw Error(sourcePath, "diagram must contain at least one vertex");

        var nodeIds = nodeCells.Select((item, index) => (item.Id, InternalId: $"n{index}"))
            .ToDictionary(item => item.Id, item => item.InternalId, StringComparer.Ordinal);
        var nodeCellsById = nodeCells.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var nodes = nodeCells.Select((item, index) => new LocalFlowchartNode(nodeIds[item.Id], item.Shape, item.Label, 0, index,
            (string?)item.Cell.Attribute("tooltip"), new LocalFlowchartImportedGeometry(item.X, item.Y, item.Width, item.Height), item.Id,
            (string?)item.Cell.Attribute("style"))).ToArray();
        var edges = new List<LocalFlowchartEdge>(edgeCells.Count);
        foreach (var cell in edgeCells)
        {
            var id = (string)cell.Attribute("id")!;
            var geometries = cell.Elements().ToArray();
            if (geometries.Length != 1 || geometries[0].Name != "mxGeometry"
                || (string?)geometries[0].Attribute("as") != "geometry")
                throw Error(sourcePath, $"edge '{id}' has unsupported geometry");
            var geometry = geometries[0];
            RejectUnknownAttributes(geometry, ["x", "y", "relative", "as"], sourcePath, "edge geometry");
            var relativeText = (string?)geometry.Attribute("relative");
            if (relativeText is not (null or "0" or "1"))
                throw Error(sourcePath, $"edge '{id}' has an invalid label-position relative value");
            var relative = relativeText == "1";
            var labelX = ReadLabelCoordinate(geometry, "x", sourcePath, relative ? -1 : -LocalFlowchartLayoutEngine.MaximumLogicalDimension,
                relative ? 1 : LocalFlowchartLayoutEngine.MaximumLogicalDimension);
            var labelY = ReadLabelCoordinate(geometry, "y", sourcePath,
                -LocalFlowchartLayoutEngine.MaximumLogicalDimension, LocalFlowchartLayoutEngine.MaximumLogicalDimension);
            var geometryChildren = geometry.Elements().ToArray();
            var pointArrays = geometryChildren.Where(element => element.Name == "Array").ToArray();
            var offsets = geometryChildren.Where(element => element.Name == "mxPoint"
                && (string?)element.Attribute("as") == "offset").ToArray();
            if (pointArrays.Length > 1 || offsets.Length > 1 || geometryChildren.Length != pointArrays.Length + offsets.Length
                || pointArrays.Any(array => (string?)array.Attribute("as") != "points"))
                throw Error(sourcePath, $"edge '{id}' has unsupported geometry children");
            var hasOffset = offsets.Length == 1;
            var offsetX = 0d;
            var offsetY = 0d;
            if (hasOffset)
            {
                RejectUnknownAttributes(offsets[0], ["x", "y", "as"], sourcePath, "edge label offset");
                offsetX = ReadLabelCoordinate(offsets[0], "x", sourcePath,
                    -LocalFlowchartLayoutEngine.MaximumLogicalDimension, LocalFlowchartLayoutEngine.MaximumLogicalDimension);
                offsetY = ReadLabelCoordinate(offsets[0], "y", sourcePath,
                    -LocalFlowchartLayoutEngine.MaximumLogicalDimension, LocalFlowchartLayoutEngine.MaximumLogicalDimension);
            }
            var labelPosition = geometry.Attribute("x") is not null || geometry.Attribute("y") is not null || hasOffset
                ? new LocalFlowchartImportedLabelPosition(labelX, labelY, offsetX, offsetY, relative, hasOffset)
                : null;
            var waypoints = new List<LocalFlowchartImportedWaypoint>();
            if (pointArrays.Length == 1)
            {
                foreach (var point in pointArrays[0].Elements())
                {
                    if (point.Name != "mxPoint" || (string?)point.Attribute("as") != "point")
                        throw Error(sourcePath, $"edge '{id}' has unsupported waypoint data");
                    RejectUnknownAttributes(point, ["x", "y", "as"], sourcePath, "edge waypoint");
                    if (waypoints.Count == 10000) throw Error(sourcePath, $"edge '{id}' exceeds 10,000 waypoints");
                    waypoints.Add(new LocalFlowchartImportedWaypoint(ReadCoordinate(point, "x", sourcePath),
                        ReadCoordinate(point, "y", sourcePath)));
                }
            }
            var from = (string?)cell.Attribute("source");
            var to = (string?)cell.Attribute("target");
            if (from is null || to is null || !nodeIds.TryGetValue(from, out var fromId) || !nodeIds.TryGetValue(to, out var toId))
                throw Error(sourcePath, $"edge '{id}' must connect two supported vertices");
            var label = (string?)cell.Attribute("value");
            if (string.IsNullOrWhiteSpace(label)) label = null;
            if (label is not null && (LocalFlowchartParser.ExceedsUnicodeScalarLimit(label, LocalFlowchartParser.MaximumLabelLength)
                    || label.Any(character => char.IsControl(character) && character != '\n')))
                throw Error(sourcePath, $"edge '{id}' has an oversized or unsupported label");
            var tooltip = (string?)cell.Attribute("tooltip");
            if (LocalFlowchartParser.ExceedsUnicodeScalarLimit(tooltip, LocalFlowchartParser.MaximumImportedTooltipLength))
                throw Error(sourcePath, $"edge '{id}' has an oversized tooltip");
            if (HasUnsupportedControlCharacters(tooltip))
                throw Error(sourcePath, $"edge '{id}' tooltip contains unsupported control characters");
            var edgeStyle = (string?)cell.Attribute("style");
            var parsedEdgeStyle = ValidateEdgeStyle(edgeStyle, sourcePath, id);
            var sourceCell = nodeCellsById[from];
            var targetCell = nodeCellsById[to];
            var styledSourcePoint = ReadStyleConnectionPoint(parsedEdgeStyle, "exit", sourceCell, sourcePath, id);
            var styledTargetPoint = ReadStyleConnectionPoint(parsedEdgeStyle, "entry", targetCell, sourcePath, id);
            edges.Add(new LocalFlowchartEdge(fromId, toId, label, 0, edges.Count, id,
                (string?)cell.Attribute("tooltip"), edgeStyle, waypoints, styledSourcePoint, styledTargetPoint,
                labelPosition));
        }
        var pageWidth = ReadOptionalDimension(model, "pageWidth", sourcePath);
        var pageHeight = ReadOptionalDimension(model, "pageHeight", sourcePath);
        var pageGeometry = pageWidth is not null && pageHeight is not null
            ? new LocalFlowchartImportedPageGeometry(pageWidth.Value, pageHeight.Value) : null;
        return new LocalFlowchartDocument(SafeDiagramId(diagramId), sourcePath, nodes, edges,
            ImportedPageGeometry: pageGeometry, ImportedPageName: pageName, ImportedBackground: importedBackground);
    }

    private static LocalFlowchartNodeShape ParseShape(string? style, string sourcePath, string id)
    {
        var values = ParseStyle(style, sourcePath, id);
        if (values.Keys.Any(key => key is not ("ellipse" or "rhombus" or "parallelogram" or "cloud" or "rounded" or "whiteSpace" or "html"
            or "fillColor" or "strokeColor" or "strokeWidth" or "fontColor" or "fontStyle" or "align" or "verticalAlign" or "spacing" or "shadow" or "opacity"
            or "perimeter" or "shape" or "arcSize" or "absoluteArcSize" or "roundedPerimeter")))
            throw Error(sourcePath, $"vertex '{id}' uses unsupported style features");
        if (values.TryGetValue("shape", out var declaredShape)
            && declaredShape is not ("rectangle" or "rect" or "rhombus" or "parallelogram" or "ellipse" or "cloud" or "hexagon" or "triangle" or "trapezoid"))
            throw Error(sourcePath, $"vertex '{id}' uses unsupported shape '{declaredShape}'");
        var legacyShapeTokens = new[] { "ellipse", "rhombus", "parallelogram", "cloud" }
            .Where(values.ContainsKey).ToArray();
        if (legacyShapeTokens.Any(key => values[key].Length != 0)
            || legacyShapeTokens.Length > 1
            || declaredShape is not null && legacyShapeTokens.Any(key => !LegacyShapeMatches(declaredShape, key)))
            throw Error(sourcePath, $"vertex '{id}' has conflicting or malformed shape declarations");
        if (values.TryGetValue("perimeter", out var declaredPerimeter))
        {
            var effectiveShape = declaredShape ?? legacyShapeTokens.FirstOrDefault() ?? "rectangle";
            var expectedPerimeter = effectiveShape switch
            {
                "rectangle" or "rect" => "rectanglePerimeter",
                "ellipse" => "ellipsePerimeter",
                "rhombus" => "rhombusPerimeter",
                "parallelogram" => "parallelogramPerimeter",
                "hexagon" => "hexagonPerimeter2",
                "triangle" => "trianglePerimeter",
                "trapezoid" => "trapezoidPerimeter",
                "cloud" => "cloudPerimeter",
                _ => null
            };
            if (expectedPerimeter is not null && declaredPerimeter != expectedPerimeter)
                throw Error(sourcePath, $"vertex '{id}' perimeter '{declaredPerimeter}' does not match shape '{effectiveShape}'");
        }
        if (values.TryGetValue("html", out var html) && html != "0")
            throw Error(sourcePath, $"vertex '{id}' uses an unsupported html style value; HTML labels are unsupported");
        if (new[] { "rounded", "shadow", "absoluteArcSize", "roundedPerimeter" }.Any(key => values.TryGetValue(key, out var flag)
                && flag is not ("0" or "1")))
            throw Error(sourcePath, $"vertex '{id}' uses unsupported or unsafe style features");
        if (values.TryGetValue("whiteSpace", out var whiteSpace) && whiteSpace is not ("wrap" or "nowrap")
            || values.TryGetValue("fontStyle", out var fontStyle) && fontStyle is not ("0" or "1" or "2" or "3" or "4" or "5" or "6" or "7")
            || values.TryGetValue("align", out var align) && align is not ("left" or "center" or "right")
            || values.TryGetValue("verticalAlign", out var verticalAlign) && verticalAlign is not ("top" or "middle" or "bottom")
            || values.TryGetValue("spacing", out var spacing) && !IsDecimalWithin(spacing, 0m, LocalFlowchartLayoutEngine.MaximumLogicalDimension)
            || values.TryGetValue("strokeWidth", out var strokeWidth)
                && !IsDecimalWithin(strokeWidth, 0.01m, LocalFlowchartLayoutEngine.MaximumImportedNodeStrokeWidth)
            || values.TryGetValue("arcSize", out var arcSize)
                && !IsDecimalWithin(arcSize, 0m, values.GetValueOrDefault("absoluteArcSize") == "1"
                    ? LocalFlowchartLayoutEngine.MaximumLogicalDimension : 50m)
            || values.TryGetValue("opacity", out var opacity) && !IsDecimalWithin(opacity, 0m, 100m)
            || values.TryGetValue("perimeter", out var perimeter) && perimeter is not (
                "rectanglePerimeter" or "ellipsePerimeter" or "rhombusPerimeter" or "trianglePerimeter" or "hexagonPerimeter2"
                or "parallelogramPerimeter" or "trapezoidPerimeter" or "calloutPerimeter" or "backbonePerimeter"
                or "centerPerimeter" or "stepPerimeter" or "cloudPerimeter"))
            throw Error(sourcePath, $"vertex '{id}' uses unsupported or unsafe style features");
        foreach (var colorKey in new[] { "fillColor", "strokeColor", "fontColor" })
            if (values.TryGetValue(colorKey, out var color) && color is not ("none" or "default")
                && !System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                throw Error(sourcePath, $"vertex '{id}' has an unsupported {colorKey} value");
        var resolvedShape = declaredShape ?? legacyShapeTokens.FirstOrDefault() ?? "rectangle";
        if (resolvedShape == "rhombus") return LocalFlowchartNodeShape.Decision;
        if (resolvedShape == "parallelogram") return LocalFlowchartNodeShape.InputOutput;
        if (resolvedShape == "ellipse") return LocalFlowchartNodeShape.Start;
        if (resolvedShape == "cloud") return LocalFlowchartNodeShape.Cloud;
        if (resolvedShape == "hexagon") return LocalFlowchartNodeShape.Hexagon;
        if (resolvedShape == "triangle") return LocalFlowchartNodeShape.Triangle;
        if (resolvedShape == "trapezoid") return LocalFlowchartNodeShape.Trapezoid;
        return LocalFlowchartNodeShape.Process;
    }

    private static bool LegacyShapeMatches(string declaredShape, string legacyShape) => declaredShape == legacyShape;

    private static Dictionary<string, string> ParseStyle(string? style, string sourcePath, string id)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in (style ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = item.IndexOf('=');
            var key = separator < 0 ? item : item[..separator];
            var value = separator < 0 ? string.Empty : item[(separator + 1)..];
            if (key.Length == 0 || value.Any(character => !(char.IsAsciiLetterOrDigit(character)
                    || character is '#' or '.' or '_' or '-' or '%'
                    || key == "dashPattern" && character == ' '))
                || !values.TryAdd(key, value))
                throw Error(sourcePath, $"cell '{id}' has malformed or ambiguous style data");
        }
        return values;
    }

    private static IReadOnlyDictionary<string, string> ValidateEdgeStyle(string? style, string sourcePath, string id)
    {
        var values = ParseStyle(style, sourcePath, id);
        var supportedEdgeStyles = new HashSet<string>(StringComparer.Ordinal)
        {
            "orthogonalEdgeStyle", "noneEdgeStyle", "elbowEdgeStyle", "entityRelationEdgeStyle",
            "isometricEdgeStyle", "segmentEdgeStyle", "sideToSideEdgeStyle", "topToBottomEdgeStyle"
        };
        var supported = new HashSet<string>(StringComparer.Ordinal)
        {
            "edgeStyle", "rounded", "orthogonalLoop", "jettySize", "html", "endArrow", "endFill", "startArrow", "startFill",
            "strokeColor", "fontColor", "fontStyle", "labelBackgroundColor", "strokeWidth", "dashed", "dashPattern", "opacity",
            "startSize", "endSize", "startFillColor", "endFillColor", "startStrokeColor", "endStrokeColor",
            "perimeterSpacing", "sourcePerimeterSpacing", "targetPerimeterSpacing",
            "strokeOpacity", "jumpStyle", "jumpSize", "jumpLayers",
            "exitX", "exitY", "entryX", "entryY"
        };
        if (values.Keys.Any(key => !supported.Contains(key))
            || values.TryGetValue("edgeStyle", out var edgeStyle) && !supportedEdgeStyles.Contains(edgeStyle)
            || values.TryGetValue("html", out var html) && html != "0"
            || new[] { "rounded", "orthogonalLoop", "endFill", "startFill", "dashed" }
                .Any(key => values.TryGetValue(key, out var flag) && flag is not ("0" or "1"))
            || values.TryGetValue("jettySize", out var jettySize) && jettySize != "auto"
                && !IsDecimalWithin(jettySize, 0m, LocalFlowchartLayoutEngine.MaximumLogicalDimension)
            || values.TryGetValue("strokeWidth", out var strokeWidth)
                && !IsDecimalWithin(strokeWidth, 0.01m, LocalFlowchartLayoutEngine.MaximumImportedConnectorStrokeWidth)
            || new[] { "startSize", "endSize" }.Any(key => values.TryGetValue(key, out var markerSize)
                && !IsDecimalWithin(markerSize, 1m, LocalFlowchartLayoutEngine.MaximumImportedArrowSize))
            || new[] { "perimeterSpacing", "sourcePerimeterSpacing", "targetPerimeterSpacing" }
                .Any(key => values.TryGetValue(key, out var spacing)
                    && !IsDecimalWithin(spacing, 0m, LocalFlowchartLayoutEngine.MaximumImportedEndpointSpacing))
            || values.TryGetValue("fontStyle", out var fontStyle) && fontStyle is not ("0" or "1" or "2" or "3" or "4" or "5" or "6" or "7")
            || values.TryGetValue("opacity", out var opacity) && !IsDecimalWithin(opacity, 0m, 100m)
            || values.TryGetValue("strokeOpacity", out var strokeOpacity) && !IsDecimalWithin(strokeOpacity, 0m, 100m)
            || values.TryGetValue("jumpStyle", out var jumpStyle) && jumpStyle is not ("arc" or "gap" or "sharp" or "line")
            || values.TryGetValue("jumpSize", out var jumpSize) && !IsDecimalWithin(jumpSize, 1m, 64m)
            || values.TryGetValue("jumpLayers", out var jumpLayers) && jumpLayers is not ("0" or "1")
            || values.TryGetValue("dashPattern", out var dashPattern) && !IsValidDashPattern(dashPattern)
            || new[] { "endArrow", "startArrow" }.Any(key => values.TryGetValue(key, out var arrowType)
                && !SupportedArrowTypes.Contains(arrowType))
            || new[] { "exitX", "exitY", "entryX", "entryY" }.Any(key => values.TryGetValue(key, out var coordinate)
                && (!decimal.TryParse(coordinate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var fraction)
                    || fraction is < 0m or > 1m))
            || new[] { "strokeColor", "fontColor", "labelBackgroundColor", "startFillColor", "endFillColor",
                    "startStrokeColor", "endStrokeColor" }.Any(colorKey =>
                values.TryGetValue(colorKey, out var color) && color is not ("none" or "default")
                    && !System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)))
            throw Error(sourcePath, $"edge '{id}' uses unsupported or unsafe style features");
        if (new[] { "startFillColor", "endFillColor", "startStrokeColor", "endStrokeColor" }
            .Any(colorKey => values.TryGetValue(colorKey, out var color) && color.Equals("none", StringComparison.OrdinalIgnoreCase)))
            throw Error(sourcePath, $"edge '{id}' uses unsupported or unsafe style features");
        return values;
    }

    private static bool IsDecimalWithin(string text, decimal minimum, decimal maximum) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
        && value >= minimum && value <= maximum;

    private static bool IsValidDashPattern(string pattern)
    {
        var values = pattern.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return values.Length is > 0 and <= 16
            && values.All(value => IsDecimalWithin(value, 0.01m, LocalFlowchartLayoutEngine.MaximumLogicalDimension));
    }

    private static LocalFlowchartImportedWaypoint? ReadStyleConnectionPoint(
        IReadOnlyDictionary<string, string> style, string prefix,
        (XElement Cell, string Id, LocalFlowchartNodeShape Shape, string Label, int X, int Y, int Width, int Height) node,
        string sourcePath, string edgeId)
    {
        var hasX = style.TryGetValue(prefix + "X", out var xText);
        var hasY = style.TryGetValue(prefix + "Y", out var yText);
        if (hasX != hasY)
            throw Error(sourcePath, $"edge '{edgeId}' must specify both {prefix}X and {prefix}Y connection-point coordinates");
        if (!hasX)
            return null;
        if (!decimal.TryParse(xText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var xFraction)
            || !decimal.TryParse(yText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var yFraction))
            throw Error(sourcePath, $"edge '{edgeId}' has invalid {prefix} connection-point coordinates");
        var x = (long)node.X + decimal.ToInt64(decimal.Round(node.Width * xFraction, 0, MidpointRounding.AwayFromZero));
        var y = (long)node.Y + decimal.ToInt64(decimal.Round(node.Height * yFraction, 0, MidpointRounding.AwayFromZero));
        if (x < -LocalFlowchartLayoutEngine.MaximumLogicalDimension || x > LocalFlowchartLayoutEngine.MaximumLogicalDimension
            || y < -LocalFlowchartLayoutEngine.MaximumLogicalDimension || y > LocalFlowchartLayoutEngine.MaximumLogicalDimension)
            throw Error(sourcePath, $"edge '{edgeId}' connection point exceeds the supported coordinate limit");
        return new LocalFlowchartImportedWaypoint((int)x, (int)y);
    }

    private static XElement DecodeCompressedPage(XElement page, string sourcePath)
    {
        var encoded = page.Value.Trim();
        if (encoded.Length == 0) throw Error(sourcePath, "diagram page is empty");
        if (encoded.Length > LocalFlowchartParser.MaximumSourceBytes * 2L)
            throw Error(sourcePath, "compressed page payload exceeds the input limit");
        byte[] compressed;
        try { compressed = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw Error(sourcePath, "compressed page is not valid Base64"); }
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var inflater = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[32_768];
            while (true)
            {
                var read = inflater.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                if (output.Length + read > MaximumInflatedDiagramBytes)
                    throw Error(sourcePath, $"inflated page exceeds {MaximumInflatedDiagramBytes} bytes");
                output.Write(buffer, 0, read);
            }
            var uriEncoded = new UTF8Encoding(false, true).GetString(output.ToArray());
            var decoded = Uri.UnescapeDataString(uriEncoded);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumInflatedDiagramBytes,
                MaxCharactersFromEntities = 0
            };
            using var text = new StringReader(decoded);
            using var reader = XmlReader.Create(text, settings);
            var model = XElement.Load(reader, LoadOptions.None);
            if (model.Name != "mxGraphModel") throw Error(sourcePath, "compressed page does not contain an mxGraphModel");
            return model;
        }
        catch (LocalFlowchartFormatException) { throw; }
        catch (Exception exception) when (exception is InvalidDataException or DecoderFallbackException or UriFormatException or XmlException)
        {
            throw Error(sourcePath, $"compressed page is invalid: {exception.Message}");
        }
    }

    private static void RejectExternalFeatures(XElement cell, string sourcePath)
    {
        if (cell.Attributes().Any(attribute => attribute.Name.LocalName is "link" or "image" or "src"))
            throw Error(sourcePath, $"cell '{(string?)cell.Attribute("id")}' contains a link or external resource");
        if (cell.Attributes().Any(attribute => attribute.Name.Namespace != XNamespace.None))
            throw Error(sourcePath, "namespaced cell attributes are unsupported");
    }

    private static void RejectUnknownAttributes(XElement element, IReadOnlyCollection<string> allowed, string sourcePath, string description)
    {
        if (element.Attributes().Any(attribute => attribute.Name.Namespace != XNamespace.None || !allowed.Contains(attribute.Name.LocalName, StringComparer.Ordinal)))
            throw Error(sourcePath, $"{description} contains an unsupported attribute");
    }

    private static int ReadCoordinate(XElement geometry, string name, string sourcePath)
    {
        if (!int.TryParse((string?)geometry.Attribute(name), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            || value < -LocalFlowchartLayoutEngine.MaximumLogicalDimension || value > LocalFlowchartLayoutEngine.MaximumLogicalDimension)
            throw Error(sourcePath, $"geometry {name} must be an integer between {-LocalFlowchartLayoutEngine.MaximumLogicalDimension} and {LocalFlowchartLayoutEngine.MaximumLogicalDimension}");
        return value;
    }

    private static double ReadLabelCoordinate(XElement geometry, string name, string sourcePath, double minimum, double maximum)
    {
        var attribute = geometry.Attribute(name);
        if (attribute is null) return 0;
        if (!double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value) || value < minimum || value > maximum)
            throw Error(sourcePath, $"edge label geometry {name} must be a finite number between {minimum.ToString(CultureInfo.InvariantCulture)} and {maximum.ToString(CultureInfo.InvariantCulture)}");
        return value;
    }

    private static int ReadDimension(XElement geometry, string name, string sourcePath)
    {
        if (!int.TryParse((string?)geometry.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value is <= 0 || value > LocalFlowchartLayoutEngine.MaximumLogicalDimension)
            throw Error(sourcePath, $"geometry {name} must be a positive integer no greater than {LocalFlowchartLayoutEngine.MaximumLogicalDimension}");
        return value;
    }

    private static int? ReadOptionalDimension(XElement element, string name, string sourcePath)
    {
        var attribute = element.Attribute(name);
        return attribute is null ? null : ReadDimension(new XElement("geometry", attribute), name, sourcePath);
    }

    private static string SafeDiagramId(string id) => string.IsNullOrWhiteSpace(id) ? "imported" : id;
    private static bool HasUnsupportedControlCharacters(string? value) =>
        value?.Any(character => char.IsControl(character) && character != '\n') == true;

    private static LocalFlowchartFormatException Error(string sourcePath, string message) => new($"{sourcePath}: {message}.");
}
