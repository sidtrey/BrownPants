using System.Globalization;
using System.Text;
using System.Xml;

namespace BrownPants.Cli.Analysis;

internal static class LocalFlowchartDrawioWriter
{
    internal static byte[] Write(LocalFlowchartDocument document, LocalFlowchartLayoutOptions? options = null,
        ChartTheme? theme = null)
    {
        using var stream = new MemoryStream();
        Write(document, stream, options, theme);
        return stream.ToArray();
    }

    internal static void Write(LocalFlowchartDocument document, Stream destination,
        LocalFlowchartLayoutOptions? options = null, ChartTheme? theme = null)
    {
        Write(document, LocalFlowchartLayoutEngine.Create(document, options), destination, theme);
    }

    internal static void Write(LocalFlowchartDocument document, LocalFlowchartLayout layout, Stream destination,
        ChartTheme? theme = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        if (theme is null && layout.Nodes.All(node => node.Node.ImportedCellId is null))
            theme = ChartThemeCatalog.Default;
        var nodesById = layout.NodeIndex ?? layout.Nodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = false,
            CloseOutput = false
        };
        using (var writer = XmlWriter.Create(destination, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("mxfile");
            writer.WriteAttributeString("host", "app.diagrams.net");
            writer.WriteAttributeString("agent", "BrownPants");
            writer.WriteAttributeString("version", "1.0");
            writer.WriteAttributeString("type", "device");
            writer.WriteStartElement("diagram");
            writer.WriteAttributeString("id", document.Id);
            writer.WriteAttributeString("name", document.ImportedPageName ?? "Page-1");
            writer.WriteStartElement("mxGraphModel");
            writer.WriteAttributeString("dx", layout.Width.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("dy", layout.Height.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("grid", "1");
            writer.WriteAttributeString("gridSize", "10");
            writer.WriteAttributeString("guides", "1");
            writer.WriteAttributeString("tooltips", "1");
            writer.WriteAttributeString("connect", "1");
            writer.WriteAttributeString("arrows", "1");
            writer.WriteAttributeString("fold", "1");
            writer.WriteAttributeString("page", "1");
            writer.WriteAttributeString("pageScale", "1");
            writer.WriteAttributeString("pageWidth", (document.ImportedPageGeometry?.Width ?? Math.Max(850, layout.Width)).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("pageHeight", (document.ImportedPageGeometry?.Height ?? Math.Max(1100, layout.Height)).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("math", "0");
            writer.WriteAttributeString("shadow", "0");
            if (theme is not null) writer.WriteAttributeString("background", theme.Canvas.ToHex());
            else if (document.ImportedBackground is not null)
                writer.WriteAttributeString("background", document.ImportedBackground);
            writer.WriteStartElement("root");
            WriteBaseCell(writer, "0", null);
            WriteBaseCell(writer, "1", "0");

            foreach (var node in layout.Nodes.OrderBy(item => item.Node.Order))
            {
                writer.WriteStartElement("mxCell");
                writer.WriteAttributeString("id", NodeCellId(node.Node));
                writer.WriteAttributeString("value", node.Node.Label);
                var nodeStyle = node.Node.ImportedStyle ?? NodeStyle(node.Node.Shape, node.Width, node.Height);
                if (theme is not null)
                {
                    var colors = theme.Shape(node.Node.Shape);
                    nodeStyle = ApplyColorOverrides(nodeStyle,
                        ("fillColor", colors.Fill.ToHex()), ("strokeColor", colors.Stroke.ToHex()),
                        ("fontColor", theme.Text.ToHex()));
                }
                writer.WriteAttributeString("style", nodeStyle);
                if (!string.IsNullOrWhiteSpace(node.Node.Details))
                    writer.WriteAttributeString("tooltip", node.Node.Details);
                writer.WriteAttributeString("vertex", "1");
                writer.WriteAttributeString("parent", "1");
                writer.WriteStartElement("mxGeometry");
                writer.WriteAttributeString("x", node.X.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("y", node.Y.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("width", node.Width.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("height", node.Height.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("as", "geometry");
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            foreach (var routed in layout.Edges.OrderBy(item => item.Edge.Order))
            {
                var edge = routed.Edge;
                var labelPosition = routed.LabelPosition ?? edge.ImportedLabelPosition;
                writer.WriteStartElement("mxCell");
                writer.WriteAttributeString("id", EdgeCellId(edge));
                writer.WriteAttributeString("value", edge.Label ?? string.Empty);
                var edgeStyle = edge.ImportedStyle ?? "edgeStyle=orthogonalEdgeStyle;rounded=0;orthogonalLoop=1;jettySize=auto;html=0;endArrow=block;endFill=1;";
                if (theme is not null)
                {
                    edgeStyle = ApplyColorOverrides(edgeStyle, ("strokeColor", theme.Connector.ToHex()),
                        ("fontColor", theme.EdgeLabelText.ToHex()), ("labelBackgroundColor", theme.EdgeLabelBackground.ToHex()));
                    edgeStyle = ApplyExistingColorOverrides(edgeStyle,
                        ("startFillColor", theme.Connector.ToHex()), ("endFillColor", theme.Connector.ToHex()),
                        ("startStrokeColor", theme.Connector.ToHex()), ("endStrokeColor", theme.Connector.ToHex()));
                }
                writer.WriteAttributeString("style", edgeStyle);
                if (!string.IsNullOrWhiteSpace(edge.Details))
                    writer.WriteAttributeString("tooltip", edge.Details);
                writer.WriteAttributeString("edge", "1");
                writer.WriteAttributeString("parent", "1");
                writer.WriteAttributeString("source", NodeCellId(nodesById[edge.FromId].Node));
                writer.WriteAttributeString("target", NodeCellId(nodesById[edge.ToId].Node));
                writer.WriteStartElement("mxGeometry");
                if (labelPosition is not null)
                {
                    writer.WriteAttributeString("relative", labelPosition.IsRelative ? "1" : "0");
                    writer.WriteAttributeString("x", labelPosition.X.ToString("R", CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("y", labelPosition.Y.ToString("R", CultureInfo.InvariantCulture));
                }
                else
                {
                    writer.WriteAttributeString("relative", "1");
                }
                writer.WriteAttributeString("as", "geometry");
                if (labelPosition is { HasOffset: true } labelOffset)
                {
                    writer.WriteStartElement("mxPoint");
                    writer.WriteAttributeString("x", labelOffset.OffsetX.ToString("R", CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("y", labelOffset.OffsetY.ToString("R", CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("as", "offset");
                    writer.WriteEndElement();
                }
                var waypoints = edge.ImportedWaypoints is { Count: > 0 }
                    ? edge.ImportedWaypoints.Select(point => new LocalFlowchartLayoutPoint(point.X, point.Y)).ToArray()
                    : routed.Route.Skip(1).SkipLast(1).ToArray();
                if (waypoints.Length > 0)
                {
                    writer.WriteStartElement("Array");
                    writer.WriteAttributeString("as", "points");
                    foreach (var point in waypoints)
                    {
                        writer.WriteStartElement("mxPoint");
                        writer.WriteAttributeString("x", point.X.ToString(CultureInfo.InvariantCulture));
                        writer.WriteAttributeString("y", point.Y.ToString(CultureInfo.InvariantCulture));
                        writer.WriteAttributeString("as", "point");
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            writer.WriteEndElement(); // root
            writer.WriteEndElement(); // mxGraphModel
            writer.WriteEndElement(); // diagram
            writer.WriteEndElement(); // mxfile
            writer.WriteEndDocument();
        }
    }

    internal static void WriteTile(LocalFlowchartDocument document, LocalFlowchartLayout layout,
        LocalFlowchartSpatialIndex spatialIndex, LocalFlowchartPngRenderer.TileRegion region,
        Stream destination, ChartTheme? theme = null)
    {
        var visibleNodes = spatialIndex.NodesIntersecting(region.X, region.Y, region.Width, region.Height)
            .Where(index => NodeIntersectsTile(layout.Nodes[index], region))
            .ToArray();
        var visibleEdges = spatialIndex.EdgesIntersecting(region.X, region.Y, region.Width, region.Height)
            .Where(index => EdgeIntersectsTile(layout.Edges[index], region))
            .ToArray();

        var tileNodesById = new Dictionary<string, LocalFlowchartLayoutNode>(visibleNodes.Length + visibleEdges.Length * 2,
            StringComparer.Ordinal);
        foreach (var index in visibleNodes)
        {
            var node = layout.Nodes[index];
            tileNodesById[node.Node.Id] = node;
        }
        foreach (var index in visibleEdges)
        {
            var edge = layout.Edges[index].Edge;
            tileNodesById[edge.FromId] = spatialIndex.Node(edge.FromId);
            tileNodesById[edge.ToId] = spatialIndex.Node(edge.ToId);
        }

        var tileNodes = tileNodesById.Values.OrderBy(node => node.Node.Order)
            .Select(node => node with { X = node.X - region.X, Y = node.Y - region.Y }).ToArray();
        var tileEdges = visibleEdges.Select(index => layout.Edges[index])
            .Select(edge =>
            {
                var source = tileNodesById[edge.Edge.FromId];
                var target = tileNodesById[edge.Edge.ToId];
                return edge with
                {
                    Edge = KeepTileLabel(edge, region, source, target) with
                    {
                        ImportedStyle = ApplyConnectionPointStyles(edge.Edge.ImportedStyle,
                            source, target, edge.Route[0], edge.Route[^1])
                    },
                    Route = edge.Route.Select(point => new LocalFlowchartLayoutPoint(point.X - region.X, point.Y - region.Y)).ToArray(),
                    LabelX = edge.LabelX - region.X,
                    LabelY = edge.LabelY - region.Y
                };
            }).ToArray();
        var tileDocument = document with
        {
            Nodes = tileNodes.Select(node => node.Node).ToArray(),
            Edges = tileEdges.Select(edge => edge.Edge with
            {
                ImportedWaypoints = edge.Edge.ImportedWaypoints?.Select(point =>
                    new LocalFlowchartImportedWaypoint(point.X - region.X, point.Y - region.Y)).ToArray()
            }).ToArray(),
            ImportedPageGeometry = new LocalFlowchartImportedPageGeometry(region.Width, region.Height)
        };
        var tileLayout = new LocalFlowchartLayout(region.Width, region.Height, 0, tileNodes, tileEdges,
            layout.Direction, Array.Empty<LocalFlowchartLayoutDiagnostic>(),
            tileNodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal));
        Write(tileDocument, tileLayout, destination, theme);
    }

    private static bool NodeIntersectsTile(LocalFlowchartLayoutNode node,
        LocalFlowchartPngRenderer.TileRegion region) =>
        node.X <= region.X + region.Width && node.X + node.Width >= region.X
        && node.Y <= region.Y + region.Height && node.Y + node.Height >= region.Y;

    private static bool EdgeIntersectsTile(LocalFlowchartLayoutEdge edge,
        LocalFlowchartPngRenderer.TileRegion region)
    {
        var right = region.X + region.Width;
        var bottom = region.Y + region.Height;
        if (edge.Edge.Label is not null
            && edge.LabelX - edge.LabelWidth / 2 <= right
            && edge.LabelX + (edge.LabelWidth + 1) / 2 >= region.X
            && edge.LabelY - edge.LabelHeight / 2 <= bottom
            && edge.LabelY + (edge.LabelHeight + 1) / 2 >= region.Y)
            return true;

        return edge.Route.Zip(edge.Route.Skip(1)).Any(segment => SegmentIntersectsTile(
            segment.First, segment.Second, region.X, region.Y, right, bottom));
    }

    private static LocalFlowchartEdge KeepTileLabel(LocalFlowchartLayoutEdge edge,
        LocalFlowchartPngRenderer.TileRegion region, LocalFlowchartLayoutNode source,
        LocalFlowchartLayoutNode target)
    {
        if (edge.Edge.Label is null) return edge.Edge;
        var left = (long)edge.LabelX - edge.LabelWidth / 2;
        var top = (long)edge.LabelY - edge.LabelHeight / 2;
        var right = (long)edge.LabelX + (edge.LabelWidth + 1) / 2;
        var bottom = (long)edge.LabelY + (edge.LabelHeight + 1) / 2;
        var labelFitsTile = left >= region.X && top >= region.Y
            && right <= (long)region.X + region.Width && bottom <= (long)region.Y + region.Height;
        var nodesFitTile = NodeFitsTile(source, region) && NodeFitsTile(target, region);
        var routeFitsTile = edge.Route.All(point => point.X >= region.X && point.X <= (long)region.X + region.Width
            && point.Y >= region.Y && point.Y <= (long)region.Y + region.Height);
        if (labelFitsTile && nodesFitTile && routeFitsTile) return edge.Edge;

        var detail = $"Original connector label: {edge.Edge.Label}";
        var details = string.IsNullOrWhiteSpace(edge.Edge.Details)
            ? detail : $"{edge.Edge.Details}\n{detail}";
        return edge.Edge with { Label = null, Details = details };
    }

    private static bool NodeFitsTile(LocalFlowchartLayoutNode node,
        LocalFlowchartPngRenderer.TileRegion region) => node.X >= region.X && node.Y >= region.Y
        && (long)node.X + node.Width <= (long)region.X + region.Width
        && (long)node.Y + node.Height <= (long)region.Y + region.Height;

    private static bool SegmentIntersectsTile(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second,
        int left, int top, int right, int bottom) => first.Y == second.Y
        ? first.Y >= top && first.Y <= bottom && Math.Max(Math.Min(first.X, second.X), left) <= Math.Min(Math.Max(first.X, second.X), right)
        : first.X >= left && first.X <= right && Math.Max(Math.Min(first.Y, second.Y), top) <= Math.Min(Math.Max(first.Y, second.Y), bottom);

    private static void WriteBaseCell(XmlWriter writer, string id, string? parent)
    {
        writer.WriteStartElement("mxCell");
        writer.WriteAttributeString("id", id);
        if (parent is not null) writer.WriteAttributeString("parent", parent);
        writer.WriteEndElement();
    }

    private static string ApplyConnectionPointStyles(string? style, LocalFlowchartLayoutNode source,
        LocalFlowchartLayoutNode target, LocalFlowchartLayoutPoint sourcePoint, LocalFlowchartLayoutPoint targetPoint)
    {
        style ??= "edgeStyle=orthogonalEdgeStyle;rounded=0;orthogonalLoop=1;jettySize=auto;html=0;endArrow=block;endFill=1;";
        static string Fraction(int coordinate, int origin, int extent) =>
            Math.Clamp(((decimal)coordinate - origin) / extent, 0m, 1m).ToString("0.##########", CultureInfo.InvariantCulture);
        return ApplyColorOverrides(style,
            ("exitX", Fraction(sourcePoint.X, source.X, source.Width)),
            ("exitY", Fraction(sourcePoint.Y, source.Y, source.Height)),
            ("entryX", Fraction(targetPoint.X, target.X, target.Width)),
            ("entryY", Fraction(targetPoint.Y, target.Y, target.Height)));
    }

    private static string NodeCellId(LocalFlowchartNode node) => node.ImportedCellId ?? $"n{node.Order + 1}";
    private static string EdgeCellId(LocalFlowchartEdge edge) => edge.ImportedCellId ?? $"e{edge.Order + 1}";

    private static string NodeStyle(LocalFlowchartNodeShape shape, int width, int height) => shape switch
    {
        LocalFlowchartNodeShape.Start => "ellipse;perimeter=ellipsePerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#e0f5eb;strokeColor=#243447;",
        LocalFlowchartNodeShape.Process => $"rounded=1;shadow=1;arcSize={FormatArcSize(width, height)};whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;",
        LocalFlowchartNodeShape.Decision => "rhombus;perimeter=rhombusPerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#fff5d6;strokeColor=#243447;",
        LocalFlowchartNodeShape.InputOutput => "parallelogram;perimeter=parallelogramPerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#e4f3fd;strokeColor=#243447;",
        LocalFlowchartNodeShape.Person => "rounded=1;shadow=1;arcSize=12;whiteSpace=wrap;html=0;fillColor=#e8f1ff;strokeColor=#243447;",
        LocalFlowchartNodeShape.Cloud => "cloud;shadow=1;whiteSpace=wrap;html=0;fillColor=#fff7e1;strokeColor=#243447;",
        LocalFlowchartNodeShape.Hexagon => "shape=hexagon;perimeter=hexagonPerimeter2;shadow=1;whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;",
        LocalFlowchartNodeShape.Triangle => "shape=triangle;perimeter=trianglePerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;",
        LocalFlowchartNodeShape.Trapezoid => "shape=trapezoid;perimeter=trapezoidPerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#e8f1fa;strokeColor=#243447;",
        LocalFlowchartNodeShape.End => "ellipse;perimeter=ellipsePerimeter;shadow=1;whiteSpace=wrap;html=0;fillColor=#e0f5eb;strokeColor=#243447;",
        _ => throw new InvalidOperationException("The node shape expression was not exhaustive.")
    };

    private static string FormatArcSize(int width, int height)
    {
        var shorterSide = Math.Min(width, height);
        var radius = Math.Min(14, (shorterSide - 1) / 2);
        return (radius / (double)shorterSide * 100).ToString("0.########", CultureInfo.InvariantCulture);
    }

    private static string ApplyColorOverrides(string style, params (string Key, string Value)[] overrides)
    {
        var values = overrides.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var applied = new HashSet<string>(StringComparer.Ordinal);
        var tokens = style.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(token =>
        {
            var separator = token.IndexOf('=');
            if (separator <= 0) return token;
            var key = token[..separator];
            if (!values.TryGetValue(key, out var value)) return token;
            applied.Add(key);
            if (token[(separator + 1)..].Equals("none", StringComparison.OrdinalIgnoreCase)) return token;
            return $"{key}={value}";
        }).ToList();
        foreach (var item in overrides)
            if (applied.Add(item.Key)) tokens.Add($"{item.Key}={item.Value}");
        return string.Join(';', tokens) + ";";
    }

    private static string ApplyExistingColorOverrides(string style, params (string Key, string Value)[] overrides)
    {
        var values = overrides.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var tokens = style.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(token =>
        {
            var separator = token.IndexOf('=');
            if (separator <= 0) return token;
            var key = token[..separator];
            if (!values.TryGetValue(key, out var value)
                || token[(separator + 1)..].Equals("none", StringComparison.OrdinalIgnoreCase)) return token;
            return $"{key}={value}";
        });
        return string.Join(';', tokens) + ";";
    }
}
