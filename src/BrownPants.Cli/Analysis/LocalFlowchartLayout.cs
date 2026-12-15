using System.Globalization;
using System.Text;

namespace BrownPants.Cli.Analysis;

internal enum LocalFlowchartDirection
{
    TopDown,
    LeftToRight
}

internal sealed record LocalFlowchartLayoutPoint(int X, int Y);

internal sealed record LocalFlowchartLayoutOptions(LocalFlowchartDirection Direction = LocalFlowchartDirection.TopDown);

internal sealed record LocalFlowchartLayoutNode(LocalFlowchartNode Node, int X, int Y, int Width, int Height,
    IReadOnlyList<string> LabelLines, int Rank);

internal sealed record LocalFlowchartLayoutEdge(LocalFlowchartEdge Edge, IReadOnlyList<LocalFlowchartLayoutPoint> Route,
    int LabelX, int LabelY, int LabelWidth, int LabelHeight, IReadOnlyList<string> LabelLines,
    LocalFlowchartImportedLabelPosition? LabelPosition = null);

internal sealed record LocalFlowchartLayoutDiagnostic(string Code, string Message);

internal sealed record LocalFlowchartLayout(int Width, int Height, int NodeRegionLeft,
    IReadOnlyList<LocalFlowchartLayoutNode> Nodes, IReadOnlyList<LocalFlowchartLayoutEdge> Edges,
    LocalFlowchartDirection Direction, IReadOnlyList<LocalFlowchartLayoutDiagnostic>? Diagnostics = null,
    IReadOnlyDictionary<string, LocalFlowchartLayoutNode>? NodeIndex = null)
{
    internal LocalFlowchartLayoutNode Node(string id) => NodeIndex is not null
        ? NodeIndex[id]
        : Nodes.First(node => node.Node.Id == id);
}

internal static class LocalFlowchartLayoutEngine
{
    internal static int MaximumLogicalDimension => (int)(int.MaxValue * 9L / 10);
    private const int CharacterAdvance = 16;
    private const int CharacterHeight = 16;
    private const int MaximumLineCharacters = 22;
    private const int HorizontalNodeGap = 56;
    private const int VerticalNodeGap = 52;
    private const int RankGap = 112;
    private const int Margin = 48;
    private const int RouteLaneGap = 24;
    private const int MaximumEdgeLabelLineCharacters = 24;
    internal const int MaximumCrossingAnalysisEdges = 20_000;
    internal const long MaximumCrossingAnalysisSegmentPairs = 2_000_000;
    internal const long MaximumCrossingAnalysisIndexOperations = 2_000_000;
    internal const long MaximumJumpRenderingSegmentPairs = 2_000_000;
    private const long MaximumLocalSkipRoutingComparisons = 2_000_000;
    private const int MaximumAdjacentRouteOptimizationEdges = 2_000;
    private const int MaximumLocalSkipRouteLanes = 4;
    private const int MaximumTargetSidePorts = 40;
    private const int DenseTargetFanInThreshold = 20;
    private const int DenseTargetLaneCandidates = 1;
    internal const int MaximumImportedConnectorStrokeWidth = 1_000;
    internal const int MaximumImportedNodeStrokeWidth = 64;
    internal const int MaximumImportedEndpointSpacing = 1_000;
    internal const int MaximumImportedArrowSize = 128;
    private const int MaximumEndpointArrowMarkerRadius = MaximumImportedArrowSize;
    private const int MaximumConnectorLabelClearance =
        (MaximumImportedConnectorStrokeWidth + 1) / 2 + MaximumEndpointArrowMarkerRadius;

    private static LocalFlowchartFormatException CanvasLimitExceeded(string sourcePath) =>
        new($"{sourcePath}: calculated canvas dimensions exceed 90% of PNG's 2^31-1 pixel-side limit.");

    internal static long ComputeLinearExtent(IEnumerable<int> itemSizes, int gap)
    {
        long total = 0;
        var count = 0;
        foreach (var size in itemSizes)
        {
            total += size;
            count++;
        }
        return total + (long)Math.Max(0, count - 1) * gap;
    }

    private static int RouteChannel(int start, int end) =>
        checked((int)((long)start + Math.Max(12L, ((long)end - start) / 2)));

    internal static int ComputeLaneMargin(int baseMargin, int laneCount, string sourcePath)
    {
        var margin = (long)baseMargin + (long)laneCount * RouteLaneGap;
        if (margin > MaximumLogicalDimension)
            throw CanvasLimitExceeded(sourcePath);
        return (int)margin;
    }

    internal static LocalFlowchartLayout Create(LocalFlowchartDocument document, LocalFlowchartLayoutOptions? options = null)
    {
        options ??= new LocalFlowchartLayoutOptions();
        var ranks = AssignRanks(document);
        var rows = document.Nodes.GroupBy(node => ranks[node.Id]).OrderBy(group => group.Key)
            .ToDictionary(group => group.Key, group => group.OrderBy(node => node.Order).ToList());
        ReduceCrossings(document, ranks, rows);

        var wrapped = document.Nodes.ToDictionary(node => node.Id, node => Wrap(node.Label), StringComparer.Ordinal);
        var importedGeometryCount = document.Nodes.Count(node => node.ImportedGeometry is not null);
        if (importedGeometryCount != 0 && importedGeometryCount != document.Nodes.Count)
            throw new LocalFlowchartFormatException($"{document.SourcePath}: imported geometry must be supplied for every node.");
        var sizes = document.Nodes.ToDictionary(node => node.Id,
            node => node.ImportedGeometry is { } geometry ? (geometry.Width, geometry.Height) : Measure(node, wrapped[node.Id]), StringComparer.Ordinal);
        var incomingCounts = document.Edges.GroupBy(edge => edge.ToId)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var hub = importedGeometryCount == 0 ? StarCenter(document) : null;
        var vertical = options.Direction == LocalFlowchartDirection.TopDown;
        foreach (var node in document.Nodes)
        {
            if (node.Id == hub)
            {
                var measured = sizes[node.Id];
                var span = 44 * (document.Edges.Count + 1);
                sizes[node.Id] = vertical ? (Math.Max(span, measured.Width), measured.Height)
                    : (measured.Width, Math.Max(span, measured.Height));
                continue;
            }
            if (node.ImportedGeometry is not null || !incomingCounts.TryGetValue(node.Id, out var incomingCount)
                || incomingCount <= 4)
                continue;
            // Route crossings can make one side the only clear approach. Size
            // for one port per incoming edge so those routes remain distinct.
            var targetSidePortCapacity = Math.Min(MaximumTargetSidePorts, incomingCount);
            var capacityHeight = Math.Min(MaximumLogicalDimension, 40L * targetSidePortCapacity);
            var size = sizes[node.Id];
            sizes[node.Id] = (size.Width, Math.Max(size.Height, (int)capacityHeight));
        }
        foreach (var node in document.Nodes)
        {
            var lines = wrapped[node.Id];
            var size = sizes[node.Id];
            var strokeInset = node.ImportedGeometry is not null ? ImportedNodeStrokeInset(node) : 0;
            if (lines.Max(RenderedGlyphCount) * CharacterAdvance > size.Width - Math.Max(24, strokeInset * 2)
                || lines.Count * 20 > size.Height - Math.Max(16, strokeInset * 2))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its shape.");
            if (node.Shape == LocalFlowchartNodeShape.Decision && node.ImportedGeometry is not null
                && !LabelFitsImportedDiamond(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its decision shape.");
            if (node.Shape == LocalFlowchartNodeShape.Triangle && node.ImportedGeometry is not null
                && !LabelFitsImportedTriangle(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its triangle shape.");
            if (node.Shape == LocalFlowchartNodeShape.Trapezoid && node.ImportedGeometry is not null
                && !LabelFitsImportedTrapezoid(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its trapezoid shape.");
            if (node.Shape == LocalFlowchartNodeShape.InputOutput && node.ImportedGeometry is not null
                && !LabelFitsImportedParallelogram(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its input/output shape.");
            if (node.Shape is LocalFlowchartNodeShape.Start or LocalFlowchartNodeShape.End
                && node.ImportedGeometry is not null && !LabelFitsImportedEllipse(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its terminal shape.");
            if (node.Shape == LocalFlowchartNodeShape.Cloud && node.ImportedGeometry is not null
                && !(string.Equals(ImportedStyleValue(node.ImportedStyle, "fillColor"), "none", StringComparison.OrdinalIgnoreCase)
                    ? LabelTextFitsImportedCloud(node, lines, size.Width, size.Height)
                    : LabelPanelFitsImportedCloud(node, lines, size.Width, size.Height)))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its cloud shape.");
            if (node.Shape is LocalFlowchartNodeShape.Process or LocalFlowchartNodeShape.Person
                && node.ImportedGeometry is not null
                && !LabelFitsImportedRoundedRectangle(node, lines, size.Width, size.Height))
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{node.SourceLine}: node label '{node.Label}' cannot fit inside its shape.");
        }
        var edgeLabelSizes = document.Edges.Where(edge => edge.Label is not null)
            .Select(edge => MeasureEdgeLabel(WrapEdgeLabel(edge.Label!))).ToArray();
        var maximumEdgeLabel = (Width: edgeLabelSizes.Select(size => size.Width).DefaultIfEmpty(0).Max(),
            Height: edgeLabelSizes.Select(size => size.Height).DefaultIfEmpty(0).Max());
        var maximumNodeSize = (Width: sizes.Values.Max(size => size.Width), Height: sizes.Values.Max(size => size.Height));
        var backEdges = document.Edges.Where(edge => ranks[edge.ToId] <= ranks[edge.FromId]).OrderBy(edge => edge.Order).ToArray();
        var parallelLaneEdgeOrders = document.Edges
            .Where(edge => edge.ImportedWaypoints is not { Count: > 0 }
                && edge.ImportedExitPoint is null && edge.ImportedEntryPoint is null)
            .GroupBy(edge => (edge.FromId, edge.ToId))
            .Where(group => ranks[group.Key.ToId] == ranks[group.Key.FromId] + 1)
            .SelectMany(group => group.OrderBy(edge => edge.Order).Skip(1).Select(edge => edge.Order))
            .ToHashSet();
        var terminalNodeIds = document.Nodes.Where(node => node.Shape == LocalFlowchartNodeShape.End)
            .Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var terminalEdgeOrders = document.Edges.Where(edge => terminalNodeIds.Contains(edge.ToId)
                && edge.Label is "return" or "throw" or "rethrow" or "exception handling" or "terminate")
            .Select(edge => edge.Order).ToHashSet();
        var leftLanes = options.Direction == LocalFlowchartDirection.TopDown
            ? backEdges.Count(edge => edge.FromId != edge.ToId) : 0;
        var topDownBackEdgeCount = options.Direction == LocalFlowchartDirection.TopDown
            ? backEdges.Count(edge => edge.FromId != edge.ToId) : 0;
        var rightLanes = options.Direction == LocalFlowchartDirection.TopDown
            ? document.Edges.Count(edge => edge.FromId == edge.ToId
                || ranks[edge.ToId] > ranks[edge.FromId] + 1 || terminalEdgeOrders.Contains(edge.Order))
                + topDownBackEdgeCount + parallelLaneEdgeOrders.Count : 0;
        var topLanes = options.Direction == LocalFlowchartDirection.LeftToRight
            ? backEdges.Count(edge => edge.FromId != edge.ToId) : 0;
        var bottomLanes = options.Direction == LocalFlowchartDirection.LeftToRight
            ? document.Edges.Count(edge => edge.FromId == edge.ToId
                || ranks[edge.ToId] > ranks[edge.FromId] + 1 || terminalEdgeOrders.Contains(edge.Order))
                + parallelLaneEdgeOrders.Count : 0;
        var horizontalLabelMargin = Math.Max(Margin, maximumEdgeLabel.Width / 2 + 16);
        var verticalLabelMargin = Math.Max(Margin, maximumEdgeLabel.Height / 2 + 16);
        var nodeRegionLeft = ComputeLaneMargin(horizontalLabelMargin, leftLanes, document.SourcePath);

        var positions = importedGeometryCount != 0
            ? PlaceImportedGeometry(document.Nodes, sizes, ranks, wrapped)
            : options.Direction == LocalFlowchartDirection.TopDown
                ? PlaceTopDown(rows, sizes, nodeRegionLeft, Math.Max(HorizontalNodeGap, maximumEdgeLabel.Width + 32),
                    Math.Max(RankGap, maximumEdgeLabel.Height + maximumNodeSize.Height + 32), document.SourcePath)
                : PlaceLeftToRight(rows, sizes, ComputeLaneMargin(verticalLabelMargin, topLanes, document.SourcePath),
                    Math.Max(VerticalNodeGap, maximumEdgeLabel.Height + 32),
                    Math.Max(RankGap, maximumEdgeLabel.Width + maximumNodeSize.Width + 32), document.SourcePath);

        var nodeRight = positions.Values.Max(node => (long)node.X + node.Width);
        var nodeBottom = positions.Values.Max(node => (long)node.Y + node.Height);
        // Label bounds add 30 pixels around glyphs; lane clearance needs glyph
        // width plus its 24-pixel route margin, not the rectangle padding twice.
        var labelLanePadding = edgeLabelSizes.Select(size => (long)size.Width - 30 + 24).DefaultIfEmpty(0).Max();
        var importedWaypoints = document.Edges.SelectMany(edge => edge.ImportedWaypoints ?? Array.Empty<LocalFlowchartImportedWaypoint>()).ToArray();
        var width = Math.Max(nodeRight + horizontalLabelMargin + (long)rightLanes * RouteLaneGap + (rightLanes > 0 ? labelLanePadding : 0),
            importedWaypoints.Select(point => (long)point.X + Margin).DefaultIfEmpty(0).Max());
        var height = Math.Max(nodeBottom + verticalLabelMargin + (long)bottomLanes * RouteLaneGap,
            importedWaypoints.Select(point => (long)point.Y + Margin).DefaultIfEmpty(0).Max());
        if (width > MaximumLogicalDimension || height > MaximumLogicalDimension)
            throw CanvasLimitExceeded(document.SourcePath);
        if (width <= 0 || height <= 0)
            throw new LocalFlowchartFormatException($"{document.SourcePath}: imported geometry does not intersect a positive-size chart canvas.");
        var laidOutNodes = document.Nodes.Select(node =>
        {
            var position = positions[node.Id];
            return new LocalFlowchartLayoutNode(node, position.X, position.Y, position.Width, position.Height,
                wrapped[node.Id], ranks[node.Id]);
        }).ToArray();
        var nodesById = laidOutNodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal);
        var laidOutEdges = RouteEdges(document, ranks, nodesById, options.Direction, (int)width, (int)height,
            leftLanes, rightLanes, topLanes, bottomLanes, terminalEdgeOrders, parallelLaneEdgeOrders);
        if (hub is not null)
            RouteStar(laidOutEdges, nodesById, hub, vertical);
        else if (document.Edges.Count <= MaximumAdjacentRouteOptimizationEdges
            && (long)nodesById.Count * document.Edges.Count <= MaximumLocalSkipRoutingComparisons)
        {
            laidOutEdges = options.Direction == LocalFlowchartDirection.TopDown
                ? RefineTopDownRoutes(laidOutEdges, ranks, nodesById, (int)width, leftLanes, rightLanes, parallelLaneEdgeOrders)
                : RefineLeftToRightRoutes(laidOutEdges, ranks, nodesById, (int)height, topLanes, bottomLanes, parallelLaneEdgeOrders);
        }
        laidOutEdges = AdjustRouteEndpointsToShapes(laidOutEdges, nodesById);
        laidOutEdges = PlaceEdgeLabels(document, laidOutEdges, nodesById, (int)width, (int)height, options.Direction);
        var layout = new LocalFlowchartLayout((int)width, (int)height, nodeRegionLeft, laidOutNodes, laidOutEdges,
            options.Direction, NodeIndex: nodesById);
        return layout with
        {
            Diagnostics = DiagnoseDecisionBranches(layout)
                .Concat(DiagnoseUnmarkedConnectors(layout))
                .Concat(DiagnoseImportedRoutingStyles(layout))
                .Concat(DiagnoseJumpRenderingLimit(layout))
                .Concat(DiagnoseConnectorNodeOverlaps(layout))
                .Concat(DiagnoseEndpointMarkerOverlaps(layout))
                .Concat(DiagnoseCrossings(layout)).ToArray()
        };
    }

    private static string? StarCenter(LocalFlowchartDocument document)
    {
        if (document.Edges.Count is < 3 or > MaximumTargetSidePorts || document.Nodes.Count != document.Edges.Count + 1)
            return null;
        var first = document.Edges[0];
        foreach (var id in new[] { first.FromId, first.ToId })
        {
            var incoming = first.ToId == id;
            if (document.Edges.All(edge => (incoming ? edge.ToId : edge.FromId) == id && edge.FromId != edge.ToId)
                && document.Edges.Select(edge => incoming ? edge.FromId : edge.ToId).Distinct(StringComparer.Ordinal).Count() == document.Edges.Count
                && document.Nodes.Single(node => node.Id == id).Shape is LocalFlowchartNodeShape.Start
                    or LocalFlowchartNodeShape.End or LocalFlowchartNodeShape.Process)
                return id;
        }
        return null;
    }

    private static void RouteStar(LocalFlowchartLayoutEdge[] edges,
        IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes, string hubId, bool vertical)
    {
        // Work in flow/cross-flow coordinates. Outer branches turn nearest the hub,
        // leaving the inner branches room to turn without crossing earlier routes.
        int Start(LocalFlowchartLayoutNode node) => vertical ? node.Y : node.X;
        int End(LocalFlowchartLayoutNode node) => Start(node) + (vertical ? node.Height : node.Width);
        int Center(LocalFlowchartLayoutNode node) => vertical ? node.X + node.Width / 2 : node.Y + node.Height / 2;
        LocalFlowchartLayoutPoint Point(int along, int across) => vertical ? new(across, along) : new(along, across);
        var hub = nodes[hubId];
        var incoming = edges[0].Edge.ToId == hubId;
        var leaves = edges.Select((edge, index) => (Index: index, Node: nodes[incoming ? edge.Edge.FromId : edge.Edge.ToId]))
            .OrderBy(item => Center(item.Node)).ToArray();
        var boundary = incoming ? Start(hub) : End(hub);
        var gap = incoming ? boundary - leaves.Max(item => End(item.Node)) : leaves.Min(item => Start(item.Node)) - boundary;
        for (var i = 0; i < leaves.Length; i++)
        {
            var (index, leaf) = leaves[i];
            var port = Center(hub) + (2 * i - leaves.Length + 1) * 22;
            var lane = Math.Min(i, leaves.Length - 1 - i);
            var bend = boundary + (incoming ? -1 : 1) * (40 + lane * (gap - 80) / ((leaves.Length + 1) / 2));
            var route = new[] { Point(boundary, port), Point(bend, port), Point(bend, Center(leaf)),
                Point(incoming ? End(leaf) : Start(leaf), Center(leaf)) }.Distinct().ToArray();
            if (incoming) Array.Reverse(route);
            edges[index] = edges[index] with { Route = route };
        }
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseJumpRenderingLimit(LocalFlowchartLayout layout)
    {
        if (!layout.Edges.Any(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)
            && ImportedStyleValue(edge.Edge.ImportedStyle, "jumpStyle") is not null))
            return Array.Empty<LocalFlowchartLayoutDiagnostic>();

        long allSegments = 0;
        long jumpingSegments = 0;
        foreach (var edge in layout.Edges)
        {
            if (!IsImportedConnectorVisible(edge.Edge.ImportedStyle)) continue;
            var route = ImportedStyleValue(edge.Edge.ImportedStyle, "rounded") == "1"
                ? RoundRoute(edge.Route) : edge.Route;
            var segments = Math.Max(0, route.Count - 1);
            allSegments = Math.Min(MaximumJumpRenderingSegmentPairs + 1, allSegments + segments);
            if (ImportedStyleValue(edge.Edge.ImportedStyle, "jumpStyle") is not null)
                jumpingSegments = Math.Min(MaximumJumpRenderingSegmentPairs + 1, jumpingSegments + segments);
        }

        if (jumpingSegments == 0 || allSegments == 0
            || jumpingSegments <= MaximumJumpRenderingSegmentPairs / allSegments)
            return Array.Empty<LocalFlowchartLayoutDiagnostic>();

        return [new("connector-jumps-analysis-limit",
            $"Connector jump rendering was skipped above {MaximumJumpRenderingSegmentPairs:N0} segment-pair checks; all connectors retain their standard route appearance.")];
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseImportedRoutingStyles(LocalFlowchartLayout layout)
    {
        var normalizedStyles = new HashSet<string>(StringComparer.Ordinal)
        {
            "orthogonalEdgeStyle", "noneEdgeStyle", "segmentEdgeStyle"
        };
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var edge in layout.Edges.Where(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)))
        {
            if (edge.Edge.ImportedWaypoints is { Count: > 0 } || edge.Edge.ImportedStyle is not { } style)
                continue;
            var routingStyle = style.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(declaration => declaration.Trim())
                .Where(declaration => declaration.StartsWith("edgeStyle=", StringComparison.Ordinal))
                .Select(declaration => declaration["edgeStyle=".Length..])
                .FirstOrDefault();
            if (routingStyle is null || normalizedStyles.Contains(routingStyle)) continue;
            counts[routingStyle] = counts.GetValueOrDefault(routingStyle) + 1;
        }
        if (counts.Count == 0) return Array.Empty<LocalFlowchartLayoutDiagnostic>();

        var summary = string.Join(", ", counts.Select(item => $"{item.Value} {item.Key}"));
        var total = counts.Values.Sum();
        return [new("imported-edge-routing-normalized",
            $"PNG routing was normalized for {total:N0} imported connector(s) requesting {summary}; BrownPants' orthogonal router was used. The imported styles remain in editable XML; explicit waypoints are preserved.")];
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseUnmarkedConnectors(LocalFlowchartLayout layout)
    {
        var count = layout.Edges.Count(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)
            && HasNoArrowheads(edge.Edge.ImportedStyle));
        return count == 0 ? Array.Empty<LocalFlowchartLayoutDiagnostic>()
            : [new("unmarked-connector-direction",
                $"{count:N0} imported connector(s) explicitly disable both arrowheads; their direction may be unclear in the PNG.")];
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseEndpointMarkerOverlaps(
        LocalFlowchartLayout layout)
    {
        var markedEndpoints = layout.Edges.SelectMany(edge =>
        {
            var endpoints = new List<(LocalFlowchartLayoutEdge Edge, string NodeId, bool AtStart)>(2);
            var style = edge.Edge.ImportedStyle;
            if (!IsImportedConnectorVisible(style)) return endpoints;
            if (ImportedArrowEnabled(style, "startArrow", defaultValue: false))
                endpoints.Add((edge, edge.Edge.FromId, true));
            if (ImportedArrowEnabled(style, "endArrow", defaultValue: true))
                endpoints.Add((edge, edge.Edge.ToId, false));
            return endpoints;
        }).GroupBy(endpoint => endpoint.NodeId, StringComparer.Ordinal).Where(group => group.Count() > 1);
        var examples = new List<string>(3);
        var overlaps = 0;
        long comparisons = 0;
        foreach (var group in markedEndpoints)
        {
            var endpoints = group.ToArray();
            var target = layout.Node(group.Key);
            var markers = endpoints.Select(endpoint =>
            {
                var hasBounds = TryGetEndpointMarkerBounds(endpoint.Edge.Route, endpoint.Edge.Edge.ImportedStyle,
                    target, out var bounds, endpoint.AtStart);
                return (Endpoint: endpoint, HasBounds: hasBounds, Bounds: bounds);
            }).ToArray();
            for (var firstIndex = 0; firstIndex < markers.Length; firstIndex++)
            for (var secondIndex = firstIndex + 1; secondIndex < markers.Length; secondIndex++)
            {
                if (++comparisons > MaximumCrossingAnalysisSegmentPairs)
                    return [new("endpoint-arrow-analysis-limit",
                        $"Endpoint-arrow overlap analysis was skipped above {MaximumCrossingAnalysisSegmentPairs:N0} comparisons; graph connectivity and routes are unchanged.")];
                var first = markers[firstIndex];
                var second = markers[secondIndex];
                if (!first.HasBounds || !second.HasBounds || !EndpointMarkerBoundsOverlap(first.Bounds, second.Bounds)) continue;
                overlaps++;
                if (examples.Count < 3)
                    examples.Add($"{FormatEndpoint(first.Endpoint)} with {FormatEndpoint(second.Endpoint)} at {group.Key}");
            }
        }

        return overlaps == 0 ? Array.Empty<LocalFlowchartLayoutDiagnostic>()
            : [new("endpoint-arrow-overlaps",
                $"{overlaps:N0} connector endpoint arrowhead pair(s) overlap ({string.Join("; ", examples)}); PNG replaces colliding one-way directional markers with route cues where possible, otherwise keeping one marker per endpoint cluster. Editable XML preserves declared markers.")];

        static string FormatEndpoint((LocalFlowchartLayoutEdge Edge, string NodeId, bool AtStart) endpoint) =>
            $"{endpoint.Edge.Edge.FromId}->{endpoint.Edge.Edge.ToId} ({(endpoint.AtStart ? "source" : "target")})";
    }

    private static bool IsImportedConnectorVisible(string? style)
    {
        return LocalFlowchartPngRenderer.StyleStrokeOpacity(style) > 0
            && ImportedStyleValue(style, "strokeColor")?.Equals("none", StringComparison.OrdinalIgnoreCase) != true;
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseDecisionBranches(LocalFlowchartLayout layout)
    {
        var diagnostics = new List<LocalFlowchartLayoutDiagnostic>();
        var outgoingByNode = new Dictionary<string, List<LocalFlowchartLayoutEdge>>(StringComparer.Ordinal);
        foreach (var edge in layout.Edges.Where(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)))
        {
            if (!outgoingByNode.TryGetValue(edge.Edge.FromId, out var outgoing))
                outgoingByNode.Add(edge.Edge.FromId, outgoing = []);
            outgoing.Add(edge);
        }
        foreach (var decision in layout.Nodes.Where(node => node.Node.Shape == LocalFlowchartNodeShape.Decision))
        {
            var decisionName = $"'{decision.Node.Label}' (id '{decision.Node.Id}')";
            if (!outgoingByNode.TryGetValue(decision.Node.Id, out var outgoing) || outgoing.Count == 0)
            {
                diagnostics.Add(new("decision-without-branches",
                    $"Decision node {decisionName} has no visible outgoing branch; its outcome is not represented."));
                continue;
            }
            if (outgoing.Count == 1)
            {
                diagnostics.Add(new("decision-with-single-branch",
                    $"Decision node {decisionName} has only one visible outgoing branch; add the alternate outcome or use a non-decision symbol."));
                continue;
            }
            if (outgoing.Count < 2) continue;

            var unlabeled = outgoing.Where(edge => string.IsNullOrWhiteSpace(edge.Edge.Label)).ToArray();
            if (unlabeled.Length > 0)
                diagnostics.Add(new("unlabeled-decision-branch",
                    $"Decision node {decisionName} has {unlabeled.Length} unlabeled outgoing branch(es); readers may not be able to distinguish their outcomes."));

            const int maximumDuplicateLabelExamples = 5;
            var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var duplicateLabels = new List<string>(maximumDuplicateLabelExamples);
            var repeatedOccurrences = 0;
            foreach (var edge in outgoing)
            {
                if (string.IsNullOrWhiteSpace(edge.Edge.Label)) continue;
                var label = edge.Edge.Label.Trim();
                if (seenLabels.Add(label)) continue;
                repeatedOccurrences++;
                if (duplicateLabels.Count < maximumDuplicateLabelExamples
                    && !duplicateLabels.Contains(label, StringComparer.OrdinalIgnoreCase))
                    duplicateLabels.Add(label);
            }
            if (repeatedOccurrences > 0)
            {
                var examples = string.Join(", ", duplicateLabels.Select(label => $"'{label}'"));
                var additionalOccurrences = repeatedOccurrences - duplicateLabels.Count;
                var additional = additionalOccurrences > 0
                    ? $" and {additionalOccurrences} further repeated occurrence(s)"
                    : string.Empty;
                diagnostics.Add(new("duplicate-decision-branch-label",
                    $"Decision node {decisionName} repeats outgoing branch label(s) {examples}{additional}; give each outcome a distinct label."));
            }
        }
        return diagnostics;
    }

    private static bool HasNoArrowheads(string? importedStyle)
    {
        if (importedStyle is null) return false;
        var endArrow = ImportedStyleValue(importedStyle, "endArrow");
        var startArrow = ImportedStyleValue(importedStyle, "startArrow");
        return string.Equals(endArrow, "none", StringComparison.OrdinalIgnoreCase)
            && (startArrow is null || string.Equals(startArrow, "none", StringComparison.OrdinalIgnoreCase));

        static string? ImportedStyleValue(string style, string key)
        {
            foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = declaration.IndexOf('=');
                if (separator < 0 || !declaration[..separator].Trim().Equals(key, StringComparison.Ordinal)) continue;
                return declaration[(separator + 1)..].Trim();
            }
            return null;
        }
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseCrossings(LocalFlowchartLayout layout)
    {
        var visibleEdges = layout.Edges.Where(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)).ToArray();
        if (visibleEdges.Length > MaximumCrossingAnalysisEdges)
            return CrossingAnalysisLimit($"above {MaximumCrossingAnalysisEdges:N0} edges");

        if (visibleEdges.Length < 2) return Array.Empty<LocalFlowchartLayoutDiagnostic>();
        var visibleLayout = layout with { Edges = visibleEdges };
        var index = new LocalFlowchartSpatialIndex(visibleLayout, includeNodes: false);
        if (index.EstimateEdgeQueryWork(visibleLayout, MaximumCrossingAnalysisIndexOperations)
            > MaximumCrossingAnalysisIndexOperations)
            return CrossingAnalysisLimit($"above {MaximumCrossingAnalysisIndexOperations:N0} spatial-index edge-query operations");
        var crossings = 0;
        var overlaps = 0;
        var examples = new List<string>(3);
        var overlapExamples = new List<string>(3);
        long segmentPairs = 0;
        var skipJumpRendering = DiagnoseJumpRenderingLimit(layout).Count > 0;
        for (var firstIndex = 0; firstIndex < visibleEdges.Length; firstIndex++)
        {
            var first = visibleEdges[firstIndex];
            var bounds = index.EdgeRouteBounds(firstIndex);
            foreach (var secondIndex in index.EdgesIntersectingBounds(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom))
            {
                if (secondIndex <= firstIndex) continue;
                var second = visibleEdges[secondIndex];
                var sharedEndpoint = first.Edge.FromId == second.Edge.FromId || first.Edge.FromId == second.Edge.ToId
                    || first.Edge.ToId == second.Edge.FromId || first.Edge.ToId == second.Edge.ToId;
                var firstSegments = Math.Max(0, first.Route.Count - 1);
                var secondSegments = Math.Max(0, second.Route.Count - 1);
                var requiredPairs = (long)firstSegments * secondSegments * (sharedEndpoint ? 1 : 2);
                if (requiredPairs > MaximumCrossingAnalysisSegmentPairs - segmentPairs)
                    return CrossingAnalysisLimit($"above {MaximumCrossingAnalysisSegmentPairs:N0} segment-pair checks");
                segmentPairs += requiredPairs;
                var hasDeclaredJump = ImportedStyleValue(first.Edge.ImportedStyle, "jumpStyle") is not null
                    || ImportedStyleValue(second.Edge.ImportedStyle, "jumpStyle") is not null;
                var hasCrossing = hasDeclaredJump && !skipJumpRendering
                    ? TryGetUnbridgedRouteCrossing(first, firstIndex, second, secondIndex, out var crossingPoint)
                    : TryGetRouteCrossing(first.Route, second.Route, out crossingPoint);
                if (hasCrossing)
                {
                    crossings++;
                    if (examples.Count < 3)
                    {
                        var x = crossingPoint.X.ToString(CultureInfo.InvariantCulture);
                        var y = crossingPoint.Y.ToString(CultureInfo.InvariantCulture);
                        examples.Add($"{first.Edge.FromId}->{first.Edge.ToId} with {second.Edge.FromId}->{second.Edge.ToId} at canvas ({x}, {y})");
                    }
                }
                if (!sharedEndpoint && TryGetRouteOverlap(first.Route, second.Route, out crossingPoint))
                {
                    overlaps++;
                    if (overlapExamples.Count < 3)
                    {
                        var x = crossingPoint.X.ToString(CultureInfo.InvariantCulture);
                        var y = crossingPoint.Y.ToString(CultureInfo.InvariantCulture);
                        overlapExamples.Add($"{first.Edge.FromId}->{first.Edge.ToId} with {second.Edge.FromId}->{second.Edge.ToId} at canvas ({x}, {y})");
                    }
                }
            }
        }
        var diagnostics = new List<LocalFlowchartLayoutDiagnostic>(2);
        if (crossings > 0)
            diagnostics.Add(new("connector-crossings", $"{crossings:N0} connector pair(s) still cross after layout optimization ({string.Join("; ", examples)}); all declared connections were preserved."));
        if (overlaps > 0)
            diagnostics.Add(new("connector-overlaps", $"{overlaps:N0} unrelated connector pair(s) share a positive-length route segment ({string.Join("; ", overlapExamples)}); all declared connections were preserved."));
        return diagnostics;
    }

    private static bool TryGetUnbridgedRouteCrossing(LocalFlowchartLayoutEdge first, int firstIndex,
        LocalFlowchartLayoutEdge second, int secondIndex, out LocalFlowchartLayoutPoint crossing)
    {
        var firstStyle = first.Edge.ImportedStyle;
        var secondStyle = second.Edge.ImportedStyle;
        var firstRoute = ImportedStyleValue(firstStyle, "rounded") == "1" ? RoundRoute(first.Route) : first.Route;
        var secondRoute = ImportedStyleValue(secondStyle, "rounded") == "1" ? RoundRoute(second.Route) : second.Route;
        for (var firstSegment = 0; firstSegment + 1 < firstRoute.Count; firstSegment++)
        for (var secondSegment = 0; secondSegment + 1 < secondRoute.Count; secondSegment++)
        {
            if (!TryGetSegmentCrossing(firstRoute[firstSegment], firstRoute[firstSegment + 1],
                    secondRoute[secondSegment], secondRoute[secondSegment + 1], out var intersection)) continue;
            if (CanJumpAtIntersection(firstRoute, firstSegment, intersection, firstStyle,
                    firstIndex, secondStyle, secondIndex)
                || CanJumpAtIntersection(secondRoute, secondSegment, intersection, secondStyle,
                    secondIndex, firstStyle, firstIndex)) continue;
            crossing = intersection;
            return true;
        }
        crossing = null!;
        return false;
    }

    private static bool CanJumpAtIntersection(IReadOnlyList<LocalFlowchartLayoutPoint> route, int segment,
        LocalFlowchartLayoutPoint crossing, string? style, int edgeIndex, string? otherStyle, int otherIndex)
    {
        var jumpStyle = ImportedStyleValue(style, "jumpStyle");
        if (jumpStyle is null || jumpStyle == "gap"
            && otherIndex > edgeIndex && ImportedStyleValue(otherStyle, "jumpStyle") == "gap") return false;
        var jumpSize = 6d;
        if (double.TryParse(ImportedStyleValue(style, "jumpSize"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var importedSize)) jumpSize = importedSize;
        var start = route[segment];
        var end = route[segment + 1];
        var dx = (double)end.X - start.X;
        var dy = (double)end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return false;
        var distance = (crossing.X - start.X) * (dx / length) + (crossing.Y - start.Y) * (dy / length);
        return distance > jumpSize && distance < length - jumpSize;
    }

    internal static IReadOnlyList<LocalFlowchartLayoutDiagnostic> DiagnoseConnectorNodeOverlaps(LocalFlowchartLayout layout)
    {
        var visibleEdges = layout.Edges.Where(edge => IsImportedConnectorVisible(edge.Edge.ImportedStyle)).ToArray();
        if (visibleEdges.Length > MaximumCrossingAnalysisEdges)
            return [new("connector-node-analysis-limit",
                $"Connector/node overlap analysis was skipped above {MaximumCrossingAnalysisEdges:N0} edges; graph connectivity and routes are unchanged.")];
        if (visibleEdges.Length == 0 || layout.Nodes.Count == 0) return Array.Empty<LocalFlowchartLayoutDiagnostic>();

        var visibleLayout = layout with { Edges = visibleEdges };
        var index = new LocalFlowchartSpatialIndex(visibleLayout);
        var overlappingPairs = new HashSet<(int EdgeIndex, int NodeIndex)>();
        var examples = new List<string>(3);
        long segmentNodeChecks = 0;
        for (var edgeIndex = 0; edgeIndex < visibleEdges.Length; edgeIndex++)
        {
            var edge = visibleEdges[edgeIndex];
            for (var segmentIndex = 0; segmentIndex + 1 < edge.Route.Count; segmentIndex++)
            {
                var first = edge.Route[segmentIndex];
                var second = edge.Route[segmentIndex + 1];
                foreach (var nodeIndex in index.NodesIntersectingBounds(
                    Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
                    Math.Max(first.X, second.X), Math.Max(first.Y, second.Y)))
                {
                    var node = layout.Nodes[nodeIndex];
                    if (node.Node.Id == edge.Edge.FromId || node.Node.Id == edge.Edge.ToId) continue;
                    if (++segmentNodeChecks > MaximumCrossingAnalysisSegmentPairs)
                        return [new("connector-node-analysis-limit",
                            $"Connector/node overlap analysis was skipped above {MaximumCrossingAnalysisSegmentPairs:N0} segment/node checks; graph connectivity and routes are unchanged.")];
                    if (!SegmentIntersectsNodeShape(first, second, node, 4)
                        || !overlappingPairs.Add((edgeIndex, nodeIndex))) continue;
                    if (examples.Count < 3)
                        examples.Add($"{edge.Edge.FromId}->{edge.Edge.ToId} crosses node {node.Node.Id}");
                }
            }
        }

        return overlappingPairs.Count == 0 ? Array.Empty<LocalFlowchartLayoutDiagnostic>()
            : [new("connector-node-overlaps",
                $"{overlappingPairs.Count:N0} connector/node pair(s) cross unrelated node silhouettes ({string.Join("; ", examples)}); all declared connections were preserved.")];
    }

    private static IReadOnlyList<LocalFlowchartLayoutDiagnostic> CrossingAnalysisLimit(string reason) =>
        [new("crossing-analysis-limit",
            $"Connector crossing and overlap analysis was skipped {reason}; graph connectivity and node routing are unchanged.")];

    internal static bool RoutesCross(IReadOnlyList<LocalFlowchartLayoutPoint> first, IReadOnlyList<LocalFlowchartLayoutPoint> second)
        => TryGetRouteCrossing(first, second, out _);

    internal static bool RoutesCrossWithinBudget(IReadOnlyList<LocalFlowchartLayoutPoint> first,
        IReadOnlyList<LocalFlowchartLayoutPoint> second, ref long remainingSegmentPairs)
    {
        for (var firstIndex = 0; firstIndex + 1 < first.Count; firstIndex++)
        for (var secondIndex = 0; secondIndex + 1 < second.Count; secondIndex++)
        {
            if (remainingSegmentPairs == 0) return false;
            remainingSegmentPairs--;
            var firstStart = first[firstIndex];
            var firstEnd = first[firstIndex + 1];
            var secondStart = second[secondIndex];
            var secondEnd = second[secondIndex + 1];
            if (Math.Min(firstStart.X, firstEnd.X) > Math.Max(secondStart.X, secondEnd.X)
                || Math.Max(firstStart.X, firstEnd.X) < Math.Min(secondStart.X, secondEnd.X)
                || Math.Min(firstStart.Y, firstEnd.Y) > Math.Max(secondStart.Y, secondEnd.Y)
                || Math.Max(firstStart.Y, firstEnd.Y) < Math.Min(secondStart.Y, secondEnd.Y))
                continue;
            if (TryGetSegmentCrossing(firstStart, firstEnd, secondStart, secondEnd, out _)) return true;
        }
        return false;
    }

    private static bool TryGetRouteCrossing(IReadOnlyList<LocalFlowchartLayoutPoint> first,
        IReadOnlyList<LocalFlowchartLayoutPoint> second, out LocalFlowchartLayoutPoint crossing)
    {
        for (var firstIndex = 0; firstIndex + 1 < first.Count; firstIndex++)
        for (var secondIndex = 0; secondIndex + 1 < second.Count; secondIndex++)
        {
            if (TryGetSegmentCrossing(first[firstIndex], first[firstIndex + 1],
                    second[secondIndex], second[secondIndex + 1], out crossing)) return true;
        }
        crossing = null!;
        return false;
    }

    private static bool TryGetRouteOverlap(IReadOnlyList<LocalFlowchartLayoutPoint> first,
        IReadOnlyList<LocalFlowchartLayoutPoint> second, out LocalFlowchartLayoutPoint overlap)
    {
        for (var firstIndex = 0; firstIndex + 1 < first.Count; firstIndex++)
        for (var secondIndex = 0; secondIndex + 1 < second.Count; secondIndex++)
        {
            if (TryGetSegmentOverlap(first[firstIndex], first[firstIndex + 1],
                    second[secondIndex], second[secondIndex + 1], out overlap)) return true;
        }
        overlap = null!;
        return false;
    }

    private static bool TryGetSegmentOverlap(LocalFlowchartLayoutPoint a, LocalFlowchartLayoutPoint b,
        LocalFlowchartLayoutPoint c, LocalFlowchartLayoutPoint d, out LocalFlowchartLayoutPoint overlap)
    {
        var firstX = (decimal)b.X - a.X;
        var firstY = (decimal)b.Y - a.Y;
        var secondX = (decimal)d.X - c.X;
        var secondY = (decimal)d.Y - c.Y;
        if ((firstX == 0 && firstY == 0) || (secondX == 0 && secondY == 0)
            || firstX * secondY - firstY * secondX != 0
            || ((decimal)c.X - a.X) * firstY - ((decimal)c.Y - a.Y) * firstX != 0)
        {
            overlap = null!;
            return false;
        }

        var useX = Math.Abs(firstX) >= Math.Abs(firstY);
        var firstStart = useX ? a.X : a.Y;
        var firstEnd = useX ? b.X : b.Y;
        var secondStart = useX ? c.X : c.Y;
        var secondEnd = useX ? d.X : d.Y;
        var low = Math.Max(Math.Min(firstStart, firstEnd), Math.Min(secondStart, secondEnd));
        var high = Math.Min(Math.Max(firstStart, firstEnd), Math.Max(secondStart, secondEnd));
        if (low >= high)
        {
            overlap = null!;
            return false;
        }

        var coordinate = (low + (decimal)high) / 2;
        var parameter = useX ? (coordinate - a.X) / firstX : (coordinate - a.Y) / firstY;
        var x = useX ? coordinate : a.X + parameter * firstX;
        var y = useX ? a.Y + parameter * firstY : coordinate;
        overlap = new((int)decimal.Round(x, MidpointRounding.AwayFromZero),
            (int)decimal.Round(y, MidpointRounding.AwayFromZero));
        return true;
    }

    internal static bool TryGetSegmentCrossing(LocalFlowchartLayoutPoint a, LocalFlowchartLayoutPoint b,
        LocalFlowchartLayoutPoint c, LocalFlowchartLayoutPoint d, out LocalFlowchartLayoutPoint crossing)
    {
        var firstHorizontal = a.Y == b.Y;
        var firstVertical = a.X == b.X;
        var secondHorizontal = c.Y == d.Y;
        var secondVertical = c.X == d.X;
        if ((firstHorizontal || firstVertical) && (secondHorizontal || secondVertical))
        {
            if (a == b || c == d)
            {
                crossing = null!;
                return false;
            }
            if (firstHorizontal && secondVertical
                && c.X > Math.Min(a.X, b.X) && c.X < Math.Max(a.X, b.X)
                && a.Y > Math.Min(c.Y, d.Y) && a.Y < Math.Max(c.Y, d.Y))
            {
                crossing = new(c.X, a.Y);
                return true;
            }
            if (firstVertical && secondHorizontal
                && a.X > Math.Min(c.X, d.X) && a.X < Math.Max(c.X, d.X)
                && c.Y > Math.Min(a.Y, b.Y) && c.Y < Math.Max(a.Y, b.Y))
            {
                crossing = new(a.X, c.Y);
                return true;
            }
            crossing = null!;
            return false;
        }

        // Decimal products retain exact integer-coordinate orientation even when
        // valid imported points span almost the full signed 32-bit range.
        var firstX = (decimal)b.X - a.X;
        var firstY = (decimal)b.Y - a.Y;
        var secondX = (decimal)d.X - c.X;
        var secondY = (decimal)d.Y - c.Y;
        var denominator = firstX * secondY - firstY * secondX;
        if (denominator == 0)
        {
            crossing = null!;
            return false;
        }

        var offsetX = (decimal)c.X - a.X;
        var offsetY = (decimal)c.Y - a.Y;
        var firstParameter = (offsetX * secondY - offsetY * secondX) / denominator;
        var secondParameter = (offsetX * firstY - offsetY * firstX) / denominator;
        if (firstParameter <= 0 || firstParameter >= 1 || secondParameter <= 0 || secondParameter >= 1)
        {
            crossing = null!;
            return false;
        }

        var x = a.X + firstParameter * firstX;
        var y = a.Y + firstParameter * firstY;
        crossing = new((int)decimal.Round(x, MidpointRounding.AwayFromZero),
            (int)decimal.Round(y, MidpointRounding.AwayFromZero));
        return true;
    }

    private static (int Width, int Height) Measure(LocalFlowchartNode node, IReadOnlyList<string> lines)
    {
        var textWidth = lines.Max(RenderedGlyphCount) * CharacterAdvance;
        var width = node.Shape switch
        {
            LocalFlowchartNodeShape.Decision => Math.Max(220, textWidth * 2 + 48),
            LocalFlowchartNodeShape.Triangle => Math.Max(220, textWidth * 2 + 56),
            LocalFlowchartNodeShape.Trapezoid => Math.Max(200, textWidth + 72),
            LocalFlowchartNodeShape.InputOutput => Math.Max(200, textWidth + 72),
            LocalFlowchartNodeShape.Person => Math.Max(224, textWidth + 76),
            LocalFlowchartNodeShape.Cloud => Math.Max(240, textWidth + 96),
            _ => Math.Max(184, textWidth + 56)
        };
        var height = Math.Max(76, 44 + lines.Count * (CharacterHeight + 4));
        if (node.Shape == LocalFlowchartNodeShape.Hexagon)
        {
            // The horizontal span narrows linearly from the center to half width at the tips.
            for (var i = 0; i < lines.Count; i++)
            {
                var outerY = Math.Abs(2 * i + 1 - lines.Count) * 10 + 18;
                var span = 1d - (double)outerY / height;
                width = Math.Max(width, (int)Math.Ceiling((LocalFlowchartPngRenderer.RenderedTextWidth(lines[i]) + 24) / span));
            }
        }
        if (node.Shape is LocalFlowchartNodeShape.Start or LocalFlowchartNodeShape.End)
        {
            // The first and last lines have less room near the curved perimeter.
            // Fit every padded line corner to the ellipse, preserving its aspect ratio.
            var scale = 1d;
            for (var i = 0; i < lines.Count; i++)
            {
                var x = (LocalFlowchartPngRenderer.RenderedTextWidth(lines[i]) + 20d) / width;
                var y = (Math.Abs(2 * i + 1 - lines.Count) * 20 + CharacterHeight + 16d) / height;
                scale = Math.Max(scale, Math.Sqrt(x * x + y * y));
            }
            width = (int)Math.Ceiling(width * scale);
            height = (int)Math.Ceiling(height * scale);
        }
        if (node.Shape == LocalFlowchartNodeShape.Decision) height = Math.Max(104, height + 18);
        if (node.Shape == LocalFlowchartNodeShape.Triangle) height = Math.Max(104, height + 18);
        if (node.Shape == LocalFlowchartNodeShape.Cloud) height = Math.Max(108, height + 24);
        return (width, height);
    }

    private static Dictionary<string, LocalFlowchartLayoutNode> PlaceImportedGeometry(
        IReadOnlyList<LocalFlowchartNode> nodes, IReadOnlyDictionary<string, (int Width, int Height)> sizes,
        IReadOnlyDictionary<string, int> ranks, IReadOnlyDictionary<string, IReadOnlyList<string>> wrapped)
    {
        var positions = new Dictionary<string, LocalFlowchartLayoutNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var geometry = node.ImportedGeometry!;
            positions.Add(node.Id, new LocalFlowchartLayoutNode(node, geometry.X, geometry.Y,
                sizes[node.Id].Width, sizes[node.Id].Height, wrapped[node.Id], ranks[node.Id]));
        }
        return positions;
    }

    private static Dictionary<string, LocalFlowchartLayoutNode> PlaceTopDown(
        IReadOnlyDictionary<int, List<LocalFlowchartNode>> rows,
        IReadOnlyDictionary<string, (int Width, int Height)> sizes, int left, int nodeGap, int rankGap, string sourcePath)
    {
        var rowWidths = rows.ToDictionary(row => row.Key,
            row => ComputeLinearExtent(row.Value.Select(node => sizes[node.Id].Width), nodeGap));
        var maximumWidth = rowWidths.Values.Max();
        var totalHeight = Margin + rows.Values.Sum(row => (long)row.Max(node => sizes[node.Id].Height) + rankGap) - rankGap;
        if (maximumWidth + left + Margin > MaximumLogicalDimension || totalHeight > MaximumLogicalDimension)
            throw CanvasLimitExceeded(sourcePath);

        var positions = new Dictionary<string, LocalFlowchartLayoutNode>(StringComparer.Ordinal);
        long y = Margin;
        foreach (var row in rows.OrderBy(row => row.Key))
        {
            var rowHeight = row.Value.Max(node => sizes[node.Id].Height);
            var x = left + (int)((maximumWidth - rowWidths[row.Key]) / 2);
            foreach (var node in row.Value)
            {
                var size = sizes[node.Id];
                positions[node.Id] = new LocalFlowchartLayoutNode(node, x, (int)(y + (rowHeight - size.Height) / 2),
                    size.Width, size.Height, Array.Empty<string>(), row.Key);
                x += size.Width + nodeGap;
            }
            y += rowHeight + rankGap;
        }
        return positions;
    }

    private static Dictionary<string, LocalFlowchartLayoutNode> PlaceLeftToRight(
        IReadOnlyDictionary<int, List<LocalFlowchartNode>> columns,
        IReadOnlyDictionary<string, (int Width, int Height)> sizes, int top, int nodeGap, int rankGap, string sourcePath)
    {
        var columnWidths = columns.ToDictionary(column => column.Key, column => column.Value.Max(node => sizes[node.Id].Width));
        var columnHeights = columns.ToDictionary(column => column.Key,
            column => ComputeLinearExtent(column.Value.Select(node => sizes[node.Id].Height), nodeGap));
        var maximumHeight = columnHeights.Values.Max();
        var totalWidth = Margin + columns.Values.Sum(column => (long)column.Max(node => sizes[node.Id].Width) + rankGap) - rankGap;
        if (totalWidth > MaximumLogicalDimension || maximumHeight + top + Margin > MaximumLogicalDimension)
            throw CanvasLimitExceeded(sourcePath);

        var positions = new Dictionary<string, LocalFlowchartLayoutNode>(StringComparer.Ordinal);
        long x = Margin;
        foreach (var column in columns.OrderBy(column => column.Key))
        {
            long y = top + (maximumHeight - columnHeights[column.Key]) / 2;
            foreach (var node in column.Value)
            {
                var size = sizes[node.Id];
                positions[node.Id] = new LocalFlowchartLayoutNode(node,
                    (int)(x + (columnWidths[column.Key] - size.Width) / 2), (int)y, size.Width, size.Height,
                    Array.Empty<string>(), column.Key);
                y += size.Height + nodeGap;
            }
            x += columnWidths[column.Key] + rankGap;
        }
        return positions;
    }

    private static LocalFlowchartLayoutEdge[] RouteEdges(LocalFlowchartDocument document,
        IReadOnlyDictionary<string, int> ranks, IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes,
        LocalFlowchartDirection direction, int width, int height, int leftLaneCount, int rightLaneCount,
        int topLaneCount, int bottomLaneCount, IReadOnlySet<int> terminalEdgeOrders,
        IReadOnlySet<int> parallelLaneEdgeOrders)
    {
        var nextRightLane = 0;
        var nextLeftLane = 0;
        var nextTopLane = 0;
        var nextBottomLane = 0;
        var rankTops = nodes.Values.GroupBy(node => node.Rank).ToDictionary(group => group.Key, group => group.Min(node => node.Y));
        var rankBottoms = nodes.Values.GroupBy(node => node.Rank).ToDictionary(group => group.Key, group => group.Max(node => node.Y + node.Height));
        var rankLefts = nodes.Values.GroupBy(node => node.Rank).ToDictionary(group => group.Key, group => group.Min(node => node.X));
        var rankRights = nodes.Values.GroupBy(node => node.Rank).ToDictionary(group => group.Key, group => group.Max(node => node.X + node.Width));
        var allowLocalSkipRouting = (long)nodes.Count * document.Edges.Count <= MaximumLocalSkipRoutingComparisons;
        var results = new List<LocalFlowchartLayoutEdge>(document.Edges.Count);
        foreach (var edge in document.Edges.OrderBy(edge => edge.Order))
        {
            var source = nodes[edge.FromId];
            var target = nodes[edge.ToId];
            var sourceRank = ranks[edge.FromId];
            var targetRank = ranks[edge.ToId];
            var route = new List<LocalFlowchartLayoutPoint>();
            if (direction == LocalFlowchartDirection.TopDown)
            {
                if (edge.FromId == edge.ToId)
                {
                    var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + (nextRightLane++ * RouteLaneGap);
                    route.AddRange([new(source.X + (int)((long)source.Width * 3 / 4), source.Y), new(lane, source.Y - 24),
                        new(lane, source.Y + source.Height + 24), new(source.X + source.Width / 2, source.Y + source.Height + 24),
                        new(source.X + source.Width / 2, source.Y + source.Height)]);
                }
                else if (terminalEdgeOrders.Contains(edge.Order))
                {
                    var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + (nextRightLane++ * RouteLaneGap);
                    var sourceX = source.X + source.Width / 2;
                    var targetX = target.X + target.Width / 2;
                    var sourceChannelY = rankBottoms[sourceRank] + 16;
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    var directRoute = FindDirectTerminalRoute(
                        new(sourceX, source.Y + source.Height), new(targetX, target.Y),
                        nodes.Values, results, source.Node.Id, target.Node.Id, vertical: true);
                    route.AddRange(directRoute ??
                        [new(sourceX, source.Y + source.Height), new(sourceX, sourceChannelY),
                            new(lane, sourceChannelY), new(lane, targetChannelY), new(targetX, targetChannelY), new(targetX, target.Y)]);
                }
                else if (targetRank == sourceRank + 1)
                {
                    var sourceX = source.X + source.Width / 2;
                    var sourceY = source.Y + source.Height;
                    var targetX = target.X + target.Width / 2;
                    var targetY = target.Y;
                    var middleY = RouteChannel(sourceY, targetY);
                    if (parallelLaneEdgeOrders.Contains(edge.Order))
                    {
                        var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap
                            + (nextRightLane++ * RouteLaneGap);
                        var targetSideY = target.Y + target.Height / 2;
                        route.AddRange([new(sourceX, sourceY), new(sourceX, middleY), new(lane, middleY),
                            new(lane, targetSideY), new(target.X + target.Width, targetSideY)]);
                    }
                    else
                    {
                        LocalFlowchartLayoutPoint[] directRoute =
                        [new(sourceX, sourceY), new(sourceX, middleY), new(targetX, middleY), new(targetX, targetY)];
                        if (document.Edges.Count <= MaximumAdjacentRouteOptimizationEdges)
                        {
                            var alternatives = AdjacentSideRoutes(source, target, middleY, width, leftLaneCount, rightLaneCount);
                            var candidates = new List<IReadOnlyList<LocalFlowchartLayoutPoint>>(alternatives.Count + 1) { directRoute };
                            candidates.AddRange(alternatives);
                            route.AddRange(HasCrossingWithRoutedEdges(directRoute, results, source.Node.Id, target.Node.Id)
                                ? ChooseRoute(candidates.ToArray(), nodes.Values, results, source.Node.Id, target.Node.Id,
                                    directRoute, edge.ImportedStyle)
                                : directRoute);
                        }
                        else
                        {
                            route.AddRange(directRoute);
                        }
                    }
                }
                else if (targetRank <= sourceRank)
                {
                    var sourceX = source.X + source.Width / 2;
                    var targetX = target.X + target.Width / 2;
                    var sourceChannelY = Math.Max(0, rankTops[sourceRank] - 16);
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    var leftLane = Margin + (nextLeftLane++ * RouteLaneGap);
                    LocalFlowchartLayoutPoint[] leftRoute =
                    [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(leftLane, sourceChannelY),
                        new(leftLane, targetChannelY), new(targetX, targetChannelY), new(targetX, target.Y)];
                    var targetY = target.Y + target.Height / 2;
                    var rightLane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap
                        + (nextRightLane++ * RouteLaneGap);
                    LocalFlowchartLayoutPoint[] rightRoute =
                    [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(rightLane, sourceChannelY),
                        new(rightLane, targetY), new(target.X + target.Width, targetY)];
                    var targetPorts = TargetSidePortYPositions(target);
                    var sideRoutes = targetPorts.SelectMany(portY => new IReadOnlyList<LocalFlowchartLayoutPoint>[]
                    {
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(leftLane, sourceChannelY),
                            new(leftLane, portY), new(target.X, portY)],
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(rightLane, sourceChannelY),
                            new(rightLane, portY), new(target.X + target.Width, portY)]
                    }).ToArray();
                    var targetTopPorts = new[]
                    {
                        target.X + target.Width / 4,
                        target.X + target.Width / 2,
                        target.X + target.Width * 3 / 4
                    }.Distinct();
                    var topRoutes = targetTopPorts.SelectMany(portX => new IReadOnlyList<LocalFlowchartLayoutPoint>[]
                    {
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(leftLane, sourceChannelY),
                            new(leftLane, targetChannelY), new(portX, targetChannelY), new(portX, target.Y)],
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(rightLane, sourceChannelY),
                            new(rightLane, targetChannelY), new(portX, targetChannelY), new(portX, target.Y)]
                    }).ToArray();
                    var targetBottomPorts = new[]
                    {
                        target.X + target.Width / 4,
                        target.X + target.Width * 3 / 4
                    }.Distinct().Select(portX =>
                        new LocalFlowchartLayoutPoint(portX, target.Y + target.Height)).ToArray();
                    var targetBottomChannelY = target.Y + target.Height + 16;
                    var bottomRoutes = targetBottomPorts.SelectMany(port => new IReadOnlyList<LocalFlowchartLayoutPoint>[]
                    {
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(leftLane, sourceChannelY),
                            new(leftLane, targetBottomChannelY), new(port.X, targetBottomChannelY), port],
                        [new(sourceX, source.Y), new(sourceX, sourceChannelY), new(rightLane, sourceChannelY),
                            new(rightLane, targetBottomChannelY), new(port.X, targetBottomChannelY), port]
                    }).ToArray();
                    var fallback = RouteAvoidsNodes(rightRoute, nodes.Values, source.Node.Id, target.Node.Id)
                        ? rightRoute : leftRoute;
                    route.AddRange(ChooseRoute([leftRoute, rightRoute, .. sideRoutes, .. topRoutes, .. bottomRoutes], nodes.Values,
                        results, source.Node.Id, target.Node.Id, fallback, edge.ImportedStyle));
                }
                else if (targetRank > sourceRank + 1)
                {
                    var sourceX = source.X + source.Width / 2;
                    var targetX = target.X + target.Width / 2;
                    var sourceY = source.Y + source.Height;
                    var targetY = target.Y;
                    var sourceChannelY = rankBottoms[sourceRank] + 16;
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    var localRoute = FindLocalSkipRoute(source, target, sourceX, sourceY, targetX, targetY,
                        sourceChannelY, targetChannelY, nodes.Values, results, allowLocalSkipRouting, out var localAlternatives);
                    if (localRoute is not null)
                    {
                        route.AddRange(localRoute);
                    }
                    else
                    {
                        var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap
                            + (nextRightLane++ * RouteLaneGap);
                        route.AddRange([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                            new(lane, targetChannelY), new(targetX, targetChannelY), new(targetX, targetY)]);
                    }
                }
                else
                {
                    var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + (nextRightLane++ * RouteLaneGap);
                    var sourceX = source.X + source.Width / 2;
                    var targetX = target.X + target.Width / 2;
                    var sourceChannelY = rankBottoms[sourceRank] + 16;
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    route.AddRange([new(sourceX, source.Y + source.Height), new(sourceX, sourceChannelY),
                        new(lane, sourceChannelY), new(lane, targetChannelY), new(targetX, targetChannelY), new(targetX, target.Y)]);
                }
            }
            else
            {
                if (edge.FromId == edge.ToId)
                {
                    var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + (nextBottomLane++ * RouteLaneGap);
                    route.AddRange([new(source.X, source.Y + source.Height / 4), new(source.X - 24, lane),
                        new(source.X + source.Width + 24, lane), new(source.X + source.Width + 24, source.Y + source.Height / 2),
                        new(source.X + source.Width, source.Y + source.Height / 2)]);
                }
                else if (terminalEdgeOrders.Contains(edge.Order))
                {
                    var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + (nextBottomLane++ * RouteLaneGap);
                    var sourceY = source.Y + source.Height / 2;
                    var targetY = target.Y + target.Height / 2;
                    var sourceChannelX = rankRights[sourceRank] + 16;
                    var targetChannelX = Math.Max(0, rankLefts[targetRank] - 16);
                    var directRoute = FindDirectTerminalRoute(
                        new(source.X + source.Width, sourceY), new(target.X, targetY),
                        nodes.Values, results, source.Node.Id, target.Node.Id, vertical: false);
                    route.AddRange(directRoute ??
                        [new(source.X + source.Width, sourceY), new(sourceChannelX, sourceY),
                            new(sourceChannelX, lane), new(targetChannelX, lane), new(targetChannelX, targetY), new(target.X, targetY)]);
                }
                else if (targetRank == sourceRank + 1)
                {
                    var sourceX = source.X + source.Width;
                    var sourceY = source.Y + source.Height / 2;
                    var targetX = target.X;
                    var targetY = target.Y + target.Height / 2;
                    var middleX = RouteChannel(sourceX, targetX);
                    if (parallelLaneEdgeOrders.Contains(edge.Order))
                    {
                        var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap
                            + (nextBottomLane++ * RouteLaneGap);
                        var targetBottomX = target.X + target.Width / 2;
                        route.AddRange([new(sourceX, sourceY), new(middleX, sourceY), new(middleX, lane),
                            new(targetBottomX, lane), new(targetBottomX, target.Y + target.Height)]);
                    }
                    else
                    {
                        route.AddRange([new(sourceX, sourceY), new(middleX, sourceY), new(middleX, targetY), new(targetX, targetY)]);
                    }
                }
                else if (targetRank <= sourceRank)
                {
                    var sourceY = source.Y + source.Height / 2;
                    var targetY = target.Y + target.Height / 2;
                    var sourceChannelX = Math.Max(0, rankLefts[sourceRank] - 16);
                    var targetChannelX = Math.Max(0, rankLefts[targetRank] - 16);
                    var lane = Margin + (nextTopLane++ * RouteLaneGap);
                    route.AddRange([new(source.X, sourceY), new(sourceChannelX, sourceY), new(sourceChannelX, lane),
                        new(targetChannelX, lane), new(targetChannelX, targetY), new(target.X, targetY)]);
                }
                else
                {
                    var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + (nextBottomLane++ * RouteLaneGap);
                    var sourceY = source.Y + source.Height / 2;
                    var targetY = target.Y + target.Height / 2;
                    var sourceChannelX = rankRights[sourceRank] + 16;
                    var targetChannelX = Math.Max(0, rankLefts[targetRank] - 16);
                    route.AddRange([new(source.X + source.Width, sourceY), new(sourceChannelX, sourceY),
                        new(sourceChannelX, lane), new(targetChannelX, lane), new(targetChannelX, targetY), new(target.X, targetY)]);
                }
            }

            if (edge.ImportedWaypoints is not { Count: > 0 } && UsesStraightImportedRouting(edge.ImportedStyle))
            {
                var start = route[0];
                var end = route[^1];
                route.Clear();
                route.AddRange([start, end]);
            }

            if (edge.ImportedWaypoints is { Count: > 0 })
            {
                var preservedSource = route[0];
                var preservedTarget = route[^1];
                route.Clear();
                route.Add(preservedSource);
                route.AddRange(edge.ImportedWaypoints.Select(point => new LocalFlowchartLayoutPoint(point.X, point.Y)));
                route.Add(preservedTarget);
            }
            if (edge.ImportedExitPoint is { } sourcePoint)
                route[0] = new LocalFlowchartLayoutPoint(sourcePoint.X, sourcePoint.Y);
            if (edge.ImportedEntryPoint is { } targetPoint)
                route[^1] = new LocalFlowchartLayoutPoint(targetPoint.X, targetPoint.Y);

            var labelLines = edge.Label is null ? Array.Empty<string>() : WrapEdgeLabel(edge.Label);
            var label = MeasureEdgeLabel(labelLines);
            results.Add(new LocalFlowchartLayoutEdge(edge, route, 0, 0, label.Width, label.Height, labelLines));
        }

        return results.ToArray();
    }

    private static bool UsesStraightImportedRouting(string? style) => style is not null
        && style.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(entry => entry.Trim().Equals("edgeStyle=noneEdgeStyle", StringComparison.Ordinal));

    internal static IReadOnlyList<LocalFlowchartLayoutPoint>? FindDirectTerminalRoute(
        LocalFlowchartLayoutPoint start, LocalFlowchartLayoutPoint end,
        IEnumerable<LocalFlowchartLayoutNode> nodes, IReadOnlyList<LocalFlowchartLayoutEdge> routedEdges,
        string sourceId, string targetId, bool vertical)
    {
        var candidates = new List<IReadOnlyList<LocalFlowchartLayoutPoint>>();
        if (vertical && end.Y > start.Y + 2)
        {
            var gap = (long)end.Y - start.Y;
            foreach (var channel in new[] { (int)(start.Y + gap / 2), start.Y + 16, end.Y - 16 }.Distinct())
                candidates.Add([start, new(start.X, channel), new(end.X, channel), end]);
        }
        else if (!vertical && end.X > start.X + 2)
        {
            var gap = (long)end.X - start.X;
            foreach (var channel in new[] { (int)(start.X + gap / 2), start.X + 16, end.X - 16 }.Distinct())
                candidates.Add([start, new(channel, start.Y), new(channel, end.Y), end]);
        }
        if (candidates.Count == 0) return null;

        var nodeArray = nodes.ToArray();
        var viable = candidates.Where(candidate => RouteAvoidsNodes(candidate, nodeArray, sourceId, targetId));
        return viable.Select(candidate =>
        {
            var crossings = routedEdges.Count(edge => RoutesCross(candidate, edge.Route));
            var length = candidate.Zip(candidate.Skip(1)).Sum(segment =>
                ManhattanLength(segment.First, segment.Second));
            return (Route: candidate, Cost: crossings * (long)int.MaxValue + length);
        }).OrderBy(item => item.Cost).Select(item => item.Route).FirstOrDefault();
    }

    private static LocalFlowchartLayoutEdge[] AdjustRouteEndpointsToShapes(
        IReadOnlyList<LocalFlowchartLayoutEdge> edges,
        IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes)
    {
        var adjusted = new LocalFlowchartLayoutEdge[edges.Count];
        for (var index = 0; index < edges.Count; index++)
        {
            var edge = edges[index];
            if (edge.Route.Count < 2)
            {
                adjusted[index] = edge;
                continue;
            }
            var route = edge.Route.ToArray();
            var generalSpacing = ImportedEndpointSpacing(edge.Edge.ImportedStyle, "perimeterSpacing") ?? 0;
            var sourceSpacing = ImportedEndpointSpacing(edge.Edge.ImportedStyle, "sourcePerimeterSpacing") ?? generalSpacing;
            var targetSpacing = ImportedEndpointSpacing(edge.Edge.ImportedStyle, "targetPerimeterSpacing") ?? generalSpacing;
            if (edge.Edge.ImportedExitPoint is null && (route[0].X == route[1].X || route[0].Y == route[1].Y))
                route[0] = ShapeBoundaryPoint(nodes[edge.Edge.FromId], route[0], route[1]);
            if (edge.Edge.ImportedEntryPoint is null && (route[^1].X == route[^2].X || route[^1].Y == route[^2].Y))
                route[^1] = ShapeBoundaryPoint(nodes[edge.Edge.ToId], route[^1], route[^2]);
            if (sourceSpacing > 0)
                route[0] = OffsetPerimeterPoint(route[0], route[1], sourceSpacing);
            if (targetSpacing > 0)
                route[^1] = OffsetPerimeterPoint(route[^1], route[^2], targetSpacing);
            adjusted[index] = edge with { Route = route };
        }
        return adjusted;
    }

    private static double? ImportedEndpointSpacing(string? style, string key) =>
        decimal.TryParse(ImportedStyleValue(style, key), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var spacing)
            ? (double)Math.Clamp(spacing, 0m, MaximumImportedEndpointSpacing)
            : null;

    private static LocalFlowchartLayoutPoint OffsetPerimeterPoint(LocalFlowchartLayoutPoint boundary,
        LocalFlowchartLayoutPoint exterior, double spacing)
    {
        var deltaX = (double)exterior.X - boundary.X;
        var deltaY = (double)exterior.Y - boundary.Y;
        var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        if (length == 0) return boundary;
        var x = boundary.X + deltaX / length * spacing;
        var y = boundary.Y + deltaY / length * spacing;
        return new LocalFlowchartLayoutPoint(
            (int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero));
    }

    internal static LocalFlowchartLayoutPoint ShapeBoundaryPoint(LocalFlowchartLayoutNode node,
        LocalFlowchartLayoutPoint boundaryPoint, LocalFlowchartLayoutPoint exteriorPoint)
    {
        if (node.Node.Shape == LocalFlowchartNodeShape.Process
            && node.Node.ImportedStyle is { } importedStyle
            && ImportedStyleValue(importedStyle, "rounded") == "1"
            && ImportedStyleValue(importedStyle, "roundedPerimeter") != "1")
            return boundaryPoint;

        var centerX = node.X + node.Width / 2d;
        var centerY = node.Y + node.Height / 2d;
        if (boundaryPoint.Y == exteriorPoint.Y)
        {
            var y = boundaryPoint.Y;
            if (y == centerY && node.Node.Shape is LocalFlowchartNodeShape.Decision
                or LocalFlowchartNodeShape.Start or LocalFlowchartNodeShape.End or LocalFlowchartNodeShape.Hexagon
                or LocalFlowchartNodeShape.Process or LocalFlowchartNodeShape.Person)
                return boundaryPoint;
            var inside = centerX;
            var outside = (double)exteriorPoint.X;
            if (!ContainsShape(inside, y) || ContainsShape(outside, y)) return boundaryPoint;
            for (var iteration = 0; iteration < 32; iteration++)
            {
                var middle = (inside + outside) / 2;
                if (ContainsShape(middle, y)) inside = middle;
                else outside = middle;
            }
            return ShapePoint((inside + outside) / 2, y);
        }
        if (boundaryPoint.X == exteriorPoint.X)
        {
            var x = boundaryPoint.X;
            if (x == centerX && node.Node.Shape is LocalFlowchartNodeShape.Decision
                or LocalFlowchartNodeShape.Start or LocalFlowchartNodeShape.End or LocalFlowchartNodeShape.Hexagon
                or LocalFlowchartNodeShape.Process or LocalFlowchartNodeShape.Person)
                return boundaryPoint;
            var inside = centerY;
            var outside = (double)exteriorPoint.Y;
            if (!ContainsShape(x, inside) || ContainsShape(x, outside)) return boundaryPoint;
            for (var iteration = 0; iteration < 32; iteration++)
            {
                var middle = (inside + outside) / 2;
                if (ContainsShape(x, middle)) inside = middle;
                else outside = middle;
            }
            return ShapePoint(x, (inside + outside) / 2);
        }
        return boundaryPoint;

        bool ContainsShape(double x, double y)
            => ShapeContainsPoint(node, x, y);

        static LocalFlowchartLayoutPoint ShapePoint(double x, double y) => new(
            (int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero));
    }

    private static int ShapeCornerRadius(LocalFlowchartLayoutNode node)
    {
        var shorterSide = Math.Min(node.Width, node.Height);
        if (node.Node.Shape == LocalFlowchartNodeShape.Person)
            return Math.Min(16, (shorterSide - 1) / 2);
        var style = node.Node.ImportedStyle;
        if (style is null) return Math.Min(14, (shorterSide - 1) / 2);
        var rounded = style is null || ImportedStyleValue(style, "rounded") == "1";
        if (!rounded) return 0;
        var arcSize = ImportedStyleValue(style, "arcSize");
        var arcValue = arcSize is not null && decimal.TryParse(arcSize, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedArcSize)
            ? Math.Clamp(parsedArcSize, 0m, MaximumLogicalDimension) : 15m;
        var radius = ImportedStyleValue(style, "absoluteArcSize") == "1"
            ? (int)decimal.Round(arcValue / 2m, 0, MidpointRounding.ToEven)
            : (int)decimal.Round(shorterSide * Math.Min(arcValue, 50m) / 100m, 0, MidpointRounding.ToEven);
        return Math.Min(radius, (shorterSide - 1) / 2);
    }

    private static bool RouteAvoidsNodes(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        IEnumerable<LocalFlowchartLayoutNode> nodes, string sourceId, string targetId)
    {
        var nodeArray = nodes.Where(node => node.Node.Id != sourceId && node.Node.Id != targetId).ToArray();
        return route.Zip(route.Skip(1)).All(segment => nodeArray.All(node =>
            !SegmentIntersectsNodeShape(segment.First, segment.Second, node, 4)));
    }

    internal static bool SegmentIntersectsNodeShape(LocalFlowchartLayoutPoint first,
        LocalFlowchartLayoutPoint second, LocalFlowchartLayoutNode node, int clearance = 0)
    {
        // Native routes are orthogonal. Sample the segment at pixel intervals and
        // expand each sample by the requested clearance, so corners outside a
        // polygon or ellipse remain available to the router.
        var left = (long)node.X - clearance;
        var top = (long)node.Y - clearance;
        var right = (long)node.X + node.Width + clearance;
        var bottom = (long)node.Y + node.Height + clearance;
        if (!SegmentIntersectsRectangle(first, second, left, top, right, bottom)) return false;
        if (first.Y == second.Y)
        {
            var y = first.Y;
            if (y < top || y > bottom) return false;
            var start = Math.Max(Math.Min(first.X, second.X), left);
            var end = Math.Min(Math.Max(first.X, second.X), right);
            for (var offsetY = -clearance; offsetY <= clearance; offsetY++)
                if (HorizontalShapeRange(node, y + offsetY, out var shapeLeft, out var shapeRight)
                    && start <= shapeRight && end >= shapeLeft) return true;
            return false;
        }
        else if (first.X == second.X)
        {
            var x = first.X;
            if (x < left || x > right) return false;
            var start = Math.Max(Math.Min(first.Y, second.Y), top);
            var end = Math.Min(Math.Max(first.Y, second.Y), bottom);
            for (var offsetX = -clearance; offsetX <= clearance; offsetX++)
                if (VerticalShapeRange(node, x + offsetX, out var shapeTop, out var shapeBottom)
                    && start <= shapeBottom && end >= shapeTop) return true;
            return false;
        }
        var steps = Math.Max(Math.Abs(second.X - first.X), Math.Abs(second.Y - first.Y));
        for (var step = 0; step <= steps; step++)
        {
            var ratio = steps == 0 ? 0 : (double)step / steps;
            var x = first.X + (second.X - first.X) * ratio;
            var y = first.Y + (second.Y - first.Y) * ratio;
            if (first.Y == second.Y)
            {
                for (var offsetY = -clearance; offsetY <= clearance; offsetY++)
                    if (ShapeContainsPoint(node, x, y + offsetY)) return true;
            }
            else if (first.X == second.X)
            {
                for (var offsetX = -clearance; offsetX <= clearance; offsetX++)
                    if (ShapeContainsPoint(node, x + offsetX, y)) return true;
            }
            else
            {
                for (var offsetX = -clearance; offsetX <= clearance; offsetX++)
                for (var offsetY = -clearance; offsetY <= clearance; offsetY++)
                    if (ShapeContainsPoint(node, x + offsetX, y + offsetY)) return true;
            }
        }
        return false;
    }

    private static bool HorizontalShapeRange(LocalFlowchartLayoutNode node, double y, out double left, out double right)
    {
        var center = node.X + node.Width / 2d;
        if (!ShapeContainsPoint(node, center, y))
        {
            left = right = 0;
            return false;
        }
        left = FindBoundary(center, node.X, boundaryIsLow: true, x => ShapeContainsPoint(node, x, y));
        right = FindBoundary(center, node.X + (double)node.Width, boundaryIsLow: false, x => ShapeContainsPoint(node, x, y));
        return true;
    }

    private static bool VerticalShapeRange(LocalFlowchartLayoutNode node, double x, out double top, out double bottom)
    {
        var center = node.Y + node.Height / 2d;
        var seed = ShapeContainsPoint(node, x, center) ? center
            : ShapeContainsPoint(node, x, node.Y + (double)node.Height) ? node.Y + (double)node.Height
            : Enumerable.Range(1, 15).Select(index => node.Y + node.Height * index / 16d)
                .FirstOrDefault(y => ShapeContainsPoint(node, x, y), double.NaN);
        if (!double.IsFinite(seed))
        {
            top = bottom = 0;
            return false;
        }
        top = FindBoundary(seed, node.Y, boundaryIsLow: true, y => ShapeContainsPoint(node, x, y));
        bottom = FindBoundary(seed, node.Y + (double)node.Height, boundaryIsLow: false, y => ShapeContainsPoint(node, x, y));
        return true;
    }

    private static double FindBoundary(double inside, double outside, bool boundaryIsLow, Func<double, bool> contains)
    {
        if (contains(outside)) return outside;
        var inner = inside;
        var outer = outside;
        for (var iteration = 0; iteration < 40; iteration++)
        {
            var middle = (inner + outer) / 2;
            if (contains(middle)) inner = middle;
            else outer = middle;
        }
        return boundaryIsLow ? Math.Min(inner, outer) : Math.Max(inner, outer);
    }

    internal static bool ArrowheadIntersectsNodeShape(LocalFlowchartLayoutPoint basePoint,
        LocalFlowchartLayoutPoint tip, LocalFlowchartLayoutNode node, int halfWidth)
    {
        var dx = (double)tip.X - basePoint.X;
        var dy = (double)tip.Y - basePoint.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length == 0) return false;
        var steps = Math.Max(1, (int)Math.Ceiling(length));
        var perpendicularX = -dy / length;
        var perpendicularY = dx / length;
        for (var step = 0; step <= steps; step++)
        {
            var progress = (double)step / steps;
            var centerX = basePoint.X + dx * progress;
            var centerY = basePoint.Y + dy * progress;
            var halfSpan = halfWidth * (1 - progress);
            for (var offset = -halfWidth; offset <= halfWidth; offset++)
            {
                if (Math.Abs(offset) > halfSpan + 0.5) continue;
                if (ShapeContainsPoint(node, centerX + perpendicularX * offset,
                        centerY + perpendicularY * offset)) return true;
            }
        }
        return false;
    }

    private static bool ShapeContainsPoint(LocalFlowchartLayoutNode node, double x, double y)
    {
        var localX = x - node.X;
        var localY = y - node.Y;
        if (localX < 0 || localY < 0 || localX > node.Width || localY > node.Height) return false;
        return node.Node.Shape switch
        {
            LocalFlowchartNodeShape.Start or LocalFlowchartNodeShape.End =>
                Math.Pow((localX - node.Width / 2d) / (node.Width / 2d), 2)
                + Math.Pow((localY - node.Height / 2d) / (node.Height / 2d), 2) <= 1,
            LocalFlowchartNodeShape.Decision =>
                Math.Abs(localX - node.Width / 2d) / (node.Width / 2d)
                + Math.Abs(localY - node.Height / 2d) / (node.Height / 2d) <= 1,
            LocalFlowchartNodeShape.InputOutput =>
                localX >= Math.Min(20, node.Width / 2) * (1 - localY / node.Height)
                && localX <= node.Width - Math.Min(20, node.Width / 2) * localY / node.Height,
            LocalFlowchartNodeShape.Hexagon => ContainsPolygon(localX, localY,
                [(node.Width / 4d, 0), (node.Width - node.Width / 4d, 0), (node.Width, node.Height / 2d),
                    (node.Width - node.Width / 4d, node.Height), (node.Width / 4d, node.Height), (0, node.Height / 2d)]),
            LocalFlowchartNodeShape.Triangle => Math.Abs(localX - node.Width / 2d)
                <= node.Width / 2d * localY / node.Height,
            LocalFlowchartNodeShape.Process or LocalFlowchartNodeShape.Person => RoundedRectangleContains(
                localX, localY, 0, 0, node.Width, node.Height, ShapeCornerRadius(node)),
            LocalFlowchartNodeShape.Trapezoid =>
                localX >= Math.Min(20, node.Width / 4) * (1 - localY / node.Height)
                && localX <= node.Width - Math.Min(20, node.Width / 4) * (1 - localY / node.Height),
            LocalFlowchartNodeShape.Cloud => ContainsCloud(localX, localY, node.Width, node.Height),
            _ => true
        };
    }

    private static bool ContainsCloud(double x, double y, int width, int height)
    {
        if (x < width / 12d || x > width - width / 12d || y < height / 8d || y > height - height / 8d)
            return false;
        static bool InEllipse(double x, double y, double centerX, double centerY, double radiusX, double radiusY)
        {
            var dx = (x - centerX) / radiusX;
            var dy = (y - centerY) / radiusY;
            return dx * dx + dy * dy <= 1;
        }
        var bodyCenterY = height * 0.58;
        return InEllipse(x, y, width * 0.29, bodyCenterY, width * 0.22, height * 0.31)
            || InEllipse(x, y, width * 0.49, height * 0.39, width * 0.27, height * 0.39)
            || InEllipse(x, y, width * 0.72, bodyCenterY, width * 0.22, height * 0.31)
            || InEllipse(x, y, width * 0.5, height * 0.65, width * 0.42, height * 0.27);
    }

    private static bool ContainsPolygon(double x, double y, IReadOnlyList<(double X, double Y)> points)
    {
        var inside = false;
        for (var index = 0; index < points.Count; index++)
        {
            var first = points[index];
            var second = points[(index + 1) % points.Count];
            if ((first.Y > y) != (second.Y > y)
                && x < (second.X - first.X) * (y - first.Y) / (second.Y - first.Y) + first.X)
                inside = !inside;
        }
        return inside;
    }

    private static bool HasCrossingWithRoutedEdges(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        IReadOnlyList<LocalFlowchartLayoutEdge> routedEdges, string sourceId, string targetId) =>
        routedEdges.Any(edge => edge.Edge.FromId != sourceId && edge.Edge.ToId != sourceId
            && edge.Edge.FromId != targetId && edge.Edge.ToId != targetId && RoutesCross(route, edge.Route));

    private static IReadOnlyList<IReadOnlyList<LocalFlowchartLayoutPoint>> AdjacentSideRoutes(
        LocalFlowchartLayoutNode source, LocalFlowchartLayoutNode target, int sourceChannelY,
        int width, int leftLaneCount, int rightLaneCount)
    {
        var sourceX = source.X + source.Width / 2;
        var sourceY = source.Y + source.Height;
        var candidates = new List<IReadOnlyList<LocalFlowchartLayoutPoint>>();
        // Give converging edges several distinct entry points on the target. A
        // shared center port can make otherwise separate side lanes overlap
        // along the final horizontal segment.
        var targetPorts = TargetSidePortYPositions(target);
        var leftCount = Math.Min(leftLaneCount, 8);
        for (var laneIndex = 0; laneIndex < leftCount; laneIndex++)
        {
            var lane = Margin + laneIndex * RouteLaneGap;
            foreach (var targetY in targetPorts)
                candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                    new(lane, targetY), new(target.X, targetY)]);
        }
        var rightCount = Math.Min(rightLaneCount, 8);
        var firstRightLane = Math.Max(0, rightLaneCount - rightCount);
        for (var laneIndex = firstRightLane; laneIndex < rightLaneCount; laneIndex++)
        {
            var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + laneIndex * RouteLaneGap;
            foreach (var targetY in targetPorts)
                candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                    new(lane, targetY), new(target.X + target.Width, targetY)]);
        }

        return candidates;
    }

    private static int[] TargetSidePortYPositions(LocalFlowchartLayoutNode target)
    {
        var portCount = Math.Clamp((target.Height + 39) / 40, 3, MaximumTargetSidePorts);
        return Enumerable.Range(0, portCount)
            .Select(index => target.Y + (int)((2L * index + 1) * target.Height / (2L * portCount)))
            .Distinct().ToArray();
    }

    private static IReadOnlyList<LocalFlowchartLayoutPoint> ChooseRoute(
        IReadOnlyList<LocalFlowchartLayoutPoint>[] candidates, IEnumerable<LocalFlowchartLayoutNode> nodes,
        IReadOnlyList<LocalFlowchartLayoutEdge> routedEdges, string sourceId, string targetId,
        IReadOnlyList<LocalFlowchartLayoutPoint> fallback, string? importedStyle = null)
    {
        var targetNode = nodes.First(node => node.Node.Id == targetId);
        return candidates.Where(candidate => RouteAvoidsNodes(candidate, nodes, sourceId, targetId))
            .Select(candidate =>
            {
                var crossings = routedEdges.Count(edge => RoutesCross(candidate, edge.Route));
                var sharedTargetOverlaps = routedEdges.Count(edge => edge.Edge.ToId == targetId
                    && edge.Edge.FromId != sourceId && edge.Edge.FromId != targetId
                    && TryGetRouteOverlap(candidate, edge.Route, out _));
                var sharedTargetPortCollisions = routedEdges.Count(edge => edge.Edge.ToId == targetId
                    && edge.Edge.FromId != sourceId && edge.Edge.FromId != targetId
                    && candidate[^1] == edge.Route[^1]);
                var targetMarkerOverlaps = routedEdges.Count(edge => edge.Edge.ToId == targetId
                    && edge.Edge.FromId != sourceId && edge.Edge.FromId != targetId
                    && EndpointMarkersOverlap(candidate, importedStyle, edge, targetNode));
                var targetSideOverlaps = routedEdges.Count(edge => edge.Edge.ToId == targetId
                    && edge.Edge.FromId != sourceId && edge.Edge.FromId != targetId
                    && TargetEntrySide(candidate, targetNode) == TargetEntrySide(edge.Route, targetNode));
                var targetEntryAlignmentPenalty = TargetEntryAlignmentPenalty(candidate, targetNode);
                var unrelatedOverlaps = routedEdges.Count(edge => edge.Edge.FromId != sourceId
                    && edge.Edge.ToId != sourceId && edge.Edge.FromId != targetId && edge.Edge.ToId != targetId
                    && TryGetRouteOverlap(candidate, edge.Route, out _));
                var length = candidate.Zip(candidate.Skip(1)).Sum(segment =>
                    ManhattanLength(segment.First, segment.Second));
                return (Route: candidate, SharedTargetPortCollisions: sharedTargetPortCollisions,
                    SharedTargetOverlaps: sharedTargetOverlaps, UnrelatedOverlaps: unrelatedOverlaps,
                    TargetMarkerOverlaps: targetMarkerOverlaps, TargetSideOverlaps: targetSideOverlaps,
                    TargetEntryAlignmentPenalty: targetEntryAlignmentPenalty,
                    Crossings: crossings, Length: length);
            })
            .OrderBy(candidate => candidate.Crossings)
            .ThenBy(candidate => candidate.UnrelatedOverlaps)
            .ThenBy(candidate => candidate.TargetMarkerOverlaps)
            .ThenBy(candidate => candidate.TargetEntryAlignmentPenalty)
            .ThenBy(candidate => candidate.SharedTargetOverlaps)
            .ThenBy(candidate => candidate.SharedTargetPortCollisions)
            .ThenBy(candidate => candidate.TargetSideOverlaps)
            .ThenBy(candidate => candidate.Length)
            .Select(candidate => candidate.Route)
            .FirstOrDefault() ?? fallback;
    }

    private static int TargetEntrySide(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        LocalFlowchartLayoutNode target)
    {
        var endpoint = route[^1];
        if (endpoint.X == target.X) return 0;
        if (endpoint.X == target.X + target.Width) return 1;
        if (endpoint.Y == target.Y) return 2;
        return 3;
    }

    private static int TargetEntryAlignmentPenalty(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        LocalFlowchartLayoutNode target)
    {
        if (route.Count < 2) return 1;
        var endpoint = route[^1];
        var previous = route[^2];
        return TargetEntrySide(route, target) switch
        {
            0 => endpoint.X > previous.X ? 0 : 1,
            1 => endpoint.X < previous.X ? 0 : 1,
            2 => endpoint.Y > previous.Y ? 0 : 1,
            _ => endpoint.Y < previous.Y ? 0 : 1
        };
    }

    private static LocalFlowchartLayoutEdge[] RefineTopDownRoutes(LocalFlowchartLayoutEdge[] edges,
        IReadOnlyDictionary<string, int> ranks, IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes,
        int width, int leftLaneCount, int rightLaneCount, IReadOnlySet<int> parallelLaneEdgeOrders)
    {
        var refined = edges.ToArray();
        var incomingCounts = edges.GroupBy(edge => edge.Edge.ToId)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var rankTops = nodes.Values.GroupBy(node => node.Rank)
            .ToDictionary(group => group.Key, group => group.Min(node => node.Y));
        var rankBottoms = nodes.Values.GroupBy(node => node.Rank)
            .ToDictionary(group => group.Key, group => group.Max(node => node.Y + node.Height));
        for (var pass = 0; pass < 2; pass++)
        {
            var changed = false;
            for (var edgeIndex = 0; edgeIndex < refined.Length; edgeIndex++)
            {
                var edge = refined[edgeIndex];
                var source = nodes[edge.Edge.FromId];
                var target = nodes[edge.Edge.ToId];
                if (edge.Edge.ImportedWaypoints is { Count: > 0 } || source.Node.Id == target.Node.Id
                    || parallelLaneEdgeOrders.Contains(edge.Edge.Order))
                    continue;

                var sourceRank = ranks[source.Node.Id];
                var targetRank = ranks[target.Node.Id];
                var candidates = new List<IReadOnlyList<LocalFlowchartLayoutPoint>> { edge.Route };
                if (targetRank == sourceRank + 1)
                {
                    var sourceX = source.X + source.Width / 2;
                    var sourceY = source.Y + source.Height;
                    var targetX = target.X + target.Width / 2;
                    var targetY = target.Y;
                    var middleY = RouteChannel(sourceY, targetY);
                    candidates.Add([new(sourceX, sourceY), new(sourceX, middleY), new(targetX, middleY), new(targetX, targetY)]);
                    candidates.AddRange(AdjacentSideRoutes(source, target, middleY, width, leftLaneCount, rightLaneCount));
                }
                else if (targetRank <= sourceRank)
                {
                    var sourceX = source.X + source.Width / 2;
                    var sourceY = source.Y;
                    var targetX = target.X + target.Width / 2;
                    var targetY = target.Y + target.Height / 2;
                    var sourceChannelY = Math.Max(0, rankTops[sourceRank] - 16);
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    var targetBottomChannelY = target.Y + target.Height + 16;
                    var currentLeft = edge.Route.Min(point => point.X);
                    var currentRight = edge.Route.Max(point => point.X);
                    var laneCandidateLimit = incomingCounts.GetValueOrDefault(target.Node.Id) > DenseTargetFanInThreshold
                        ? DenseTargetLaneCandidates : 4;
                    foreach (var laneIndex in NearestLaneIndexes(leftLaneCount,
                                 index => Margin + index * RouteLaneGap, currentLeft, laneCandidateLimit))
                    {
                        var lane = Margin + laneIndex * RouteLaneGap;
                        foreach (var portY in TargetSidePortYPositions(target))
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, portY), new(target.X, portY)]);
                        foreach (var portX in new[] { target.X + target.Width / 4, target.X + target.Width / 2,
                                     target.X + target.Width * 3 / 4 }.Distinct())
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, targetChannelY), new(portX, targetChannelY), new(portX, target.Y)]);
                        foreach (var portX in new[] { target.X + target.Width / 4, target.X + target.Width / 2,
                                     target.X + target.Width * 3 / 4 }.Distinct())
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, targetBottomChannelY), new(portX, targetBottomChannelY),
                                new(portX, target.Y + target.Height)]);
                    }
                    foreach (var laneIndex in NearestLaneIndexes(rightLaneCount,
                                 index => width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + index * RouteLaneGap,
                                 currentRight, laneCandidateLimit))
                    {
                        var lane = width - Margin - rightLaneCount * RouteLaneGap + RouteLaneGap + laneIndex * RouteLaneGap;
                        foreach (var portY in TargetSidePortYPositions(target))
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, portY), new(target.X + target.Width, portY)]);
                        foreach (var portX in new[] { target.X + target.Width / 4,
                                     target.X + target.Width * 3 / 4 }.Distinct())
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, targetChannelY), new(portX, targetChannelY), new(portX, target.Y)]);
                        foreach (var portX in new[] { target.X + target.Width / 4,
                                     target.X + target.Width * 3 / 4 }.Distinct())
                            candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                                new(lane, targetBottomChannelY), new(portX, targetBottomChannelY),
                                new(portX, target.Y + target.Height)]);
                    }
                }
                else if (targetRank > sourceRank + 1)
                {
                    var sourceX = source.X + source.Width / 2;
                    var sourceY = source.Y + source.Height;
                    var targetX = target.X + target.Width / 2;
                    var targetY = target.Y;
                    var sourceChannelY = rankBottoms[sourceRank] + 16;
                    var targetChannelY = Math.Max(0, rankTops[targetRank] - 16);
                    candidates.Add([new(sourceX, sourceY), new(sourceX, sourceChannelY),
                        new(targetX, sourceChannelY), new(targetX, targetY)]);
                    var skipRoute = FindLocalSkipRoute(source, target, sourceX, sourceY, targetX, targetY,
                        sourceChannelY, targetChannelY, nodes.Values, refined.Where((_, index) => index != edgeIndex).ToArray(),
                        allowGeometrySearch: true, out var alternatives);
                    if (skipRoute is not null) candidates.AddRange(alternatives);
                }
                else
                {
                    continue;
                }

                var otherEdges = refined.Where((_, index) => index != edgeIndex).ToArray();
                var best = candidates.Where(candidate => RouteAvoidsNodes(candidate, nodes.Values,
                        source.Node.Id, target.Node.Id))
                    .Select(candidate =>
                    {
                        var sharedTargetOverlaps = otherEdges.Count(other => other.Edge.ToId == target.Node.Id
                            && other.Edge.FromId != source.Node.Id && other.Edge.FromId != target.Node.Id
                            && TryGetRouteOverlap(candidate, other.Route, out _));
                        var sharedTargetPortCollisions = otherEdges.Count(other => other.Edge.ToId == target.Node.Id
                            && other.Edge.FromId != source.Node.Id && other.Edge.FromId != target.Node.Id
                            && candidate[^1] == other.Route[^1]);
                        var targetMarkerOverlaps = otherEdges.Count(other => other.Edge.ToId == target.Node.Id
                            && other.Edge.FromId != source.Node.Id && other.Edge.FromId != target.Node.Id
                            && EndpointMarkersOverlap(candidate, edge.Edge.ImportedStyle, other, target));
                        var targetSideOverlaps = otherEdges.Count(other => other.Edge.ToId == target.Node.Id
                            && other.Edge.FromId != source.Node.Id && other.Edge.FromId != target.Node.Id
                            && TargetEntrySide(candidate, target) == TargetEntrySide(other.Route, target));
                        var targetEntryAlignmentPenalty = TargetEntryAlignmentPenalty(candidate, target);
                        var unrelatedOverlaps = otherEdges.Count(other => other.Edge.FromId != source.Node.Id
                            && other.Edge.ToId != source.Node.Id && other.Edge.FromId != target.Node.Id
                            && other.Edge.ToId != target.Node.Id && TryGetRouteOverlap(candidate, other.Route, out _));
                        var crossings = otherEdges.Count(other => RoutesCross(candidate, other.Route));
                        var length = candidate.Zip(candidate.Skip(1)).Sum(segment =>
                            ManhattanLength(segment.First, segment.Second));
                        return (Route: candidate, SharedTargetPortCollisions: sharedTargetPortCollisions,
                            SharedTargetOverlaps: sharedTargetOverlaps, UnrelatedOverlaps: unrelatedOverlaps,
                            TargetMarkerOverlaps: targetMarkerOverlaps, TargetSideOverlaps: targetSideOverlaps,
                            TargetEntryAlignmentPenalty: targetEntryAlignmentPenalty,
                            Crossings: crossings, Length: length);
                    })
                    .OrderBy(candidate => candidate.Crossings)
                    .ThenBy(candidate => candidate.UnrelatedOverlaps)
                    .ThenBy(candidate => candidate.TargetMarkerOverlaps)
                    .ThenBy(candidate => candidate.TargetEntryAlignmentPenalty)
                    .ThenBy(candidate => candidate.SharedTargetOverlaps)
                    .ThenBy(candidate => candidate.SharedTargetPortCollisions)
                    .ThenBy(candidate => candidate.TargetSideOverlaps)
                    .ThenBy(candidate => candidate.Length)
                    .FirstOrDefault();

                if (best.Route is null || best.Crossings > CountRouteCrossings(edge, otherEdges))
                    continue;
                if (!best.Route.SequenceEqual(edge.Route))
                {
                    refined[edgeIndex] = edge with { Route = best.Route };
                    changed = true;
                }
            }

            if (!changed) break;
        }

        return refined;
    }

    private static LocalFlowchartLayoutEdge[] RefineLeftToRightRoutes(LocalFlowchartLayoutEdge[] edges,
        IReadOnlyDictionary<string, int> ranks, IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes,
        int height, int topLaneCount, int bottomLaneCount, IReadOnlySet<int> parallelLaneEdgeOrders)
    {
        var refined = edges.ToArray();
        var rankLefts = nodes.Values.GroupBy(node => node.Rank)
            .ToDictionary(group => group.Key, group => group.Min(node => node.X));
        for (var pass = 0; pass < 2; pass++)
        {
            var changed = false;
            for (var edgeIndex = 0; edgeIndex < refined.Length; edgeIndex++)
            {
                var edge = refined[edgeIndex];
                var source = nodes[edge.Edge.FromId];
                var target = nodes[edge.Edge.ToId];
                if (edge.Edge.ImportedWaypoints is { Count: > 0 } || source.Node.Id == target.Node.Id
                    || parallelLaneEdgeOrders.Contains(edge.Edge.Order))
                    continue;

                var sourceRank = ranks[source.Node.Id];
                var targetRank = ranks[target.Node.Id];
                var candidates = new List<IReadOnlyList<LocalFlowchartLayoutPoint>> { edge.Route };
                if (targetRank == sourceRank + 1)
                {
                    var sourceX = source.X + source.Width;
                    var sourceY = source.Y + source.Height / 2;
                    var targetX = target.X;
                    var targetY = target.Y + target.Height / 2;
                    var middleX = RouteChannel(sourceX, targetX);
                    candidates.Add([new(sourceX, sourceY), new(middleX, sourceY), new(middleX, targetY), new(targetX, targetY)]);
                    foreach (var laneIndex in NearestLaneIndexes(topLaneCount, index => Margin + index * RouteLaneGap,
                                 edge.Route.Min(point => point.Y)))
                    {
                        var lane = Margin + laneIndex * RouteLaneGap;
                        candidates.Add([new(sourceX, sourceY), new(middleX, sourceY), new(middleX, lane),
                            new(targetX, lane), new(targetX, targetY)]);
                    }
                    foreach (var laneIndex in NearestLaneIndexes(bottomLaneCount,
                                 index => height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + index * RouteLaneGap,
                                 edge.Route.Max(point => point.Y)))
                    {
                        var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + laneIndex * RouteLaneGap;
                        candidates.Add([new(sourceX, sourceY), new(middleX, sourceY), new(middleX, lane),
                            new(targetX, lane), new(targetX, targetY)]);
                    }
                }
                else if (targetRank <= sourceRank)
                {
                    var sourceY = source.Y + source.Height / 2;
                    var targetY = target.Y + target.Height / 2;
                    var sourceChannelX = Math.Max(0, rankLefts[sourceRank] - 16);
                    var targetChannelX = Math.Max(0, rankLefts[targetRank] - 16);
                    foreach (var laneIndex in NearestLaneIndexes(topLaneCount, index => Margin + index * RouteLaneGap,
                                 edge.Route.Min(point => point.Y)))
                    {
                        var lane = Margin + laneIndex * RouteLaneGap;
                        candidates.Add([new(source.X, sourceY), new(sourceChannelX, sourceY), new(sourceChannelX, lane),
                            new(targetChannelX, lane), new(targetChannelX, targetY), new(target.X, targetY)]);
                    }
                    foreach (var laneIndex in NearestLaneIndexes(bottomLaneCount,
                                 index => height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + index * RouteLaneGap,
                                 edge.Route.Max(point => point.Y)))
                    {
                        var lane = height - Margin - bottomLaneCount * RouteLaneGap + RouteLaneGap + laneIndex * RouteLaneGap;
                        candidates.Add([new(source.X, sourceY), new(sourceChannelX, sourceY), new(sourceChannelX, lane),
                            new(targetChannelX, lane), new(targetChannelX, targetY), new(target.X, targetY)]);
                    }
                }
                else
                {
                    continue;
                }

                var otherEdges = refined.Where((_, index) => index != edgeIndex).ToArray();
                var best = candidates.Where(candidate => RouteAvoidsNodes(candidate, nodes.Values,
                        source.Node.Id, target.Node.Id))
                    .Select(candidate =>
                    {
                        var crossings = otherEdges.Count(other => RoutesCross(candidate, other.Route));
                        var length = candidate.Zip(candidate.Skip(1)).Sum(segment =>
                            ManhattanLength(segment.First, segment.Second));
                        return (Route: candidate, Crossings: crossings, Length: length);
                    })
                    .OrderBy(candidate => candidate.Crossings)
                    .ThenBy(candidate => candidate.Length)
                    .FirstOrDefault();

                if (best.Route is null || best.Crossings > CountRouteCrossings(edge, otherEdges))
                    continue;
                if (!best.Route.SequenceEqual(edge.Route))
                {
                    refined[edgeIndex] = edge with { Route = best.Route };
                    changed = true;
                }
            }

            if (!changed) break;
        }

        return refined;
    }

    private static IEnumerable<int> NearestLaneIndexes(int count, Func<int, int> laneX, int referenceX,
        int maximumResults = 4)
    {
        var nearest = new List<(long Distance, int Index)>(maximumResults);
        for (var index = 0; index < count; index++)
        {
            var candidate = (Distance: Math.Abs((long)laneX(index) - referenceX), Index: index);
            var insertionIndex = nearest.FindIndex(item => candidate.Distance < item.Distance
                || candidate.Distance == item.Distance && candidate.Index < item.Index);
            if (insertionIndex < 0)
            {
                if (nearest.Count < maximumResults) nearest.Add(candidate);
            }
            else
            {
                nearest.Insert(insertionIndex, candidate);
                if (nearest.Count > maximumResults) nearest.RemoveAt(maximumResults);
            }
        }

        return nearest.Select(item => item.Index);
    }

    private static int CountRouteCrossings(LocalFlowchartLayoutEdge edge,
    IReadOnlyList<LocalFlowchartLayoutEdge> others) => others.Count(other => RoutesCross(edge.Route, other.Route));

    private static IReadOnlyList<LocalFlowchartLayoutPoint>? FindLocalSkipRoute(
        LocalFlowchartLayoutNode source, LocalFlowchartLayoutNode target, int sourceX, int sourceY,
        int targetX, int targetY, int sourceChannelY, int targetChannelY,
        IEnumerable<LocalFlowchartLayoutNode> nodes, IReadOnlyList<LocalFlowchartLayoutEdge> routedEdges,
        bool allowGeometrySearch, out IReadOnlyList<LocalFlowchartLayoutPoint>[] viableAlternatives)
    {
        viableAlternatives = [];
        if (!allowGeometrySearch || targetY <= sourceY) return null;
        var obstacles = nodes.Where(node => node.Node.Id != source.Node.Id && node.Node.Id != target.Node.Id
            && node.Y < targetY && node.Y + node.Height > sourceY).ToArray();
        if (obstacles.Length == 0) return null;
        var intervals = obstacles.Select(node => (Left: node.X, Right: node.X + node.Width))
            .OrderBy(interval => interval.Left).ToArray();
        var lanes = new List<int> { Math.Max(Margin, intervals[0].Left - RouteLaneGap) };
        var occupiedRight = intervals[0].Right;
        foreach (var interval in intervals.Skip(1))
        {
            if (interval.Left - occupiedRight > 8)
                lanes.Add(occupiedRight + (interval.Left - occupiedRight) / 2);
            occupiedRight = Math.Max(occupiedRight, interval.Right);
        }
        lanes.Add(occupiedRight + RouteLaneGap);
        var orderedLanes = lanes.Distinct().Order().ToArray();
        var centerX = (int)(((long)sourceX + targetX) / 2);
        // Score only a bounded set of useful corridors: both outer lanes and
        // the two lanes nearest the straight source/target path. Without this
        // cap, every gap between obstacles is compared against every routed
        // edge for each skip edge in a dense graph.
        var candidateLanes = orderedLanes
            .OrderBy(lane => Math.Abs((long)lane - centerX))
            .ThenBy(lane => lane)
            .Take(Math.Max(0, MaximumLocalSkipRouteLanes - 2))
            .Concat([orderedLanes[0], orderedLanes[^1]])
            .Distinct()
            .Order()
            .ToArray();
        var candidates = candidateLanes.SelectMany(lane => new IReadOnlyList<LocalFlowchartLayoutPoint>[]
        {
            [new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                new(lane, targetChannelY), new(targetX, targetChannelY), new(targetX, targetY)],
            [new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                new(lane, targetY), new(target.X, targetY)],
            [new(sourceX, sourceY), new(sourceX, sourceChannelY), new(lane, sourceChannelY),
                new(lane, targetY), new(target.X + target.Width, targetY)]
        });
        viableAlternatives = candidates
            .Where(candidate => RouteAvoidsNodes(candidate, nodes, source.Node.Id, target.Node.Id)).ToArray();
        return viableAlternatives.Select(candidate =>
        {
            var crossings = routedEdges.Count(edge => RoutesCross(candidate, edge.Route));
            var length = candidate.Zip(candidate.Skip(1)).Sum(segment =>
                ManhattanLength(segment.First, segment.Second));
            return (Route: candidate, Cost: crossings * (long)int.MaxValue + length);
        }).OrderBy(item => item.Cost).Select(item => item.Route).FirstOrDefault();
    }

    private static LocalFlowchartLayoutEdge[] PlaceEdgeLabels(LocalFlowchartDocument document,
        IReadOnlyList<LocalFlowchartLayoutEdge> edges, IReadOnlyDictionary<string, LocalFlowchartLayoutNode> nodes,
        int width, int height, LocalFlowchartDirection direction)
    {
        var nodeArray = nodes.Values.OrderBy(node => node.Node.Order).ToArray();
        var edgeArray = edges.Select(edge => edge with
        {
            Edge = edge.Edge with { Label = null },
            LabelX = 0,
            LabelY = 0,
            LabelWidth = 0,
            LabelHeight = 0
        }).ToArray();
        var obstacleLayout = new LocalFlowchartLayout(width, height, 0, nodeArray, edgeArray, direction);
        var obstacles = new LocalFlowchartSpatialIndex(obstacleLayout);
        var placed = new LocalFlowchartLabelBoundsIndex();
        var positioned = new LocalFlowchartLayoutEdge[edges.Count];
        for (var edgeIndex = 0; edgeIndex < edges.Count; edgeIndex++)
        {
            var edge = edges[edgeIndex];
            if (edge.Edge.Label is null)
            {
                positioned[edgeIndex] = edge;
                continue;
            }
            var candidates = LabelCandidates(edge.Route, edge.LabelWidth, edge.LabelHeight, Math.Max(width, height),
                LabelBackgroundIsTransparent(edge.Edge.ImportedStyle));
            if (edge.Edge.ImportedLabelPosition is { } importedPosition
                && ImportedLabelCandidate(edge.Route, edge.LabelWidth, edge.LabelHeight, importedPosition) is { } importedCandidate)
                candidates = candidates.Prepend(importedCandidate);
            var candidate = candidates
                .FirstOrDefault(point => LabelFits(point.X, point.Y, edge, edgeIndex, edgeArray, nodeArray, obstacles, placed, width, height));
            if (candidate is null)
                throw new LocalFlowchartFormatException($"{document.SourcePath}:{edge.Edge.SourceLine}: edge label '{edge.Edge.Label}' cannot fit without covering a shape, another label, or an unrelated connector.");
            var bounds = (Left: candidate.X - edge.LabelWidth / 2, Top: candidate.Y - edge.LabelHeight / 2,
                Right: candidate.X + (edge.LabelWidth + 1) / 2, Bottom: candidate.Y + (edge.LabelHeight + 1) / 2);
            placed.Add(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            var labelPosition = edge.Edge.ImportedLabelPosition is { } imported
                && ImportedLabelCandidate(edge.Route, edge.LabelWidth, edge.LabelHeight, imported) == candidate
                    ? imported
                    : PositionForLabel(edge.Route, edge.LabelWidth, edge.LabelHeight, candidate.X, candidate.Y);
            positioned[edgeIndex] = edge with
            {
                LabelX = candidate.X,
                LabelY = candidate.Y,
                LabelPosition = labelPosition
            };
        }
        return positioned;
    }

    internal static LocalFlowchartLayoutPoint? ImportedLabelCandidate(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        int labelWidth, int labelHeight, LocalFlowchartImportedLabelPosition position)
    {
        var segments = route.Zip(route.Skip(1), (first, second) =>
        {
            var dx = (double)second.X - first.X;
            var dy = (double)second.Y - first.Y;
            return (First: first, Dx: dx, Dy: dy, Length: Math.Sqrt(dx * dx + dy * dy));
        }).Where(segment => segment.Length > 0).ToArray();
        var totalLength = segments.Sum(segment => segment.Length);
        if (totalLength == 0) return null;
        var distance = position.IsRelative ? (position.X + 1) / 2 * totalLength : totalLength / 2;
        foreach (var segment in segments)
        {
            if (distance > segment.Length)
            {
                distance -= segment.Length;
                continue;
            }
            var along = distance / segment.Length;
            var normalX = -segment.Dy / segment.Length;
            var normalY = segment.Dx / segment.Length;
            var x = segment.First.X + segment.Dx * along
                + (position.IsRelative ? normalX * position.Y : 0)
                + position.OffsetX + labelWidth / 2d;
            var y = segment.First.Y + segment.Dy * along
                + (position.IsRelative ? normalY * position.Y : 0)
                + position.OffsetY + labelHeight / 2d;
            if (!double.IsFinite(x) || !double.IsFinite(y) || x < int.MinValue || x > int.MaxValue
                || y < int.MinValue || y > int.MaxValue) return null;
            return new LocalFlowchartLayoutPoint((int)Math.Round(x, MidpointRounding.AwayFromZero),
                (int)Math.Round(y, MidpointRounding.AwayFromZero));
        }
        return null;
    }

    private static LocalFlowchartImportedLabelPosition PositionForLabel(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        int labelWidth, int labelHeight, int centerX, int centerY)
    {
        var segments = route.Zip(route.Skip(1), (first, second) =>
        {
            var dx = (double)second.X - first.X;
            var dy = (double)second.Y - first.Y;
            return (First: first, Dx: dx, Dy: dy, Length: Math.Sqrt(dx * dx + dy * dy));
        }).Where(segment => segment.Length > 0).ToArray();
        var totalLength = segments.Sum(segment => segment.Length);
        var traversed = 0d;
        var bestDistanceSquared = double.PositiveInfinity;
        var bestAlong = 0d;
        var bestY = 0d;
        var bestAnchorX = (double)route[0].X;
        var bestAnchorY = (double)route[0].Y;
        var bestNormalX = 0d;
        var bestNormalY = 0d;
        foreach (var segment in segments)
        {
            var unitX = segment.Dx / segment.Length;
            var unitY = segment.Dy / segment.Length;
            var projection = Math.Clamp(((centerX - segment.First.X) * unitX + (centerY - segment.First.Y) * unitY),
                0, segment.Length);
            var anchorX = segment.First.X + unitX * projection;
            var anchorY = segment.First.Y + unitY * projection;
            var deltaX = centerX - anchorX;
            var deltaY = centerY - anchorY;
            var distanceSquared = deltaX * deltaX + deltaY * deltaY;
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                bestAlong = traversed + projection;
                bestY = deltaX * -unitY + deltaY * unitX;
                bestAnchorX = anchorX;
                bestAnchorY = anchorY;
                bestNormalX = -unitY;
                bestNormalY = unitX;
            }
            traversed += segment.Length;
        }
        var labelTopLeftX = centerX - labelWidth / 2d;
        var labelTopLeftY = centerY - labelHeight / 2d;
        var relativeY = segments.Length == 0 ? 0 : bestY;
        var relativeX = totalLength == 0 ? 0 : bestAlong / totalLength * 2 - 1;
        var offsetX = labelTopLeftX - (bestAnchorX + bestNormalX * relativeY);
        var offsetY = labelTopLeftY - (bestAnchorY + bestNormalY * relativeY);
        return new LocalFlowchartImportedLabelPosition(relativeX, relativeY, offsetX, offsetY, true, true);
    }

    internal static IEnumerable<LocalFlowchartLayoutPoint> LabelCandidates(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        int labelWidth, int labelHeight, int maximumOffset, bool preferOffRoute)
    {
        IEnumerable<int> CandidateOffsets()
        {
            yield return 0;
            for (long distance = 24; distance <= maximumOffset;)
            {
                yield return (int)distance;
                yield return (int)-distance;
                distance = distance < 4096 ? distance + 24 : distance * 2;
            }
        }

        var segments = route.Zip(route.Skip(1), (first, second) => (First: first, Second: second,
                Length: ManhattanLength(first, second)))
            .Where(segment => segment.Length > 0).OrderByDescending(segment => segment.Length);
        foreach (var segment in segments)
        {
            var offsets = CandidateOffsets();
            if (segment.First.Y == segment.Second.Y || segment.First.X == segment.Second.X)
            {
                var horizontal = segment.First.Y == segment.Second.Y;
                foreach (var offset in offsets)
                foreach (var side in preferOffRoute ? new[] { -1, 1, 0 } : new[] { 0, -1, 1 })
                {
                    var x = horizontal ? (long)Midpoint(segment.First.X, segment.Second.X) + offset
                        : (long)segment.First.X + side * (labelWidth / 2 + 8);
                    var y = horizontal ? (long)segment.First.Y + side * (labelHeight / 2 + 8)
                        : (long)Midpoint(segment.First.Y, segment.Second.Y) + offset;
                    if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) continue;
                    yield return new LocalFlowchartLayoutPoint((int)x, (int)y);
                }
                continue;
            }

            var deltaX = (double)segment.Second.X - segment.First.X;
            var deltaY = (double)segment.Second.Y - segment.First.Y;
            var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (length == 0) continue;
            var middleX = (segment.First.X + (long)segment.Second.X) / 2d;
            var middleY = (segment.First.Y + (long)segment.Second.Y) / 2d;
            var normalX = -deltaY / length;
            var normalY = deltaX / length;
            foreach (var offset in offsets)
            foreach (var side in preferOffRoute ? new[] { -1, 1, 0 } : new[] { 0, -1, 1 })
            {
                var labelRadius = Math.Abs(normalX) * labelWidth / 2d
                    + Math.Abs(normalY) * labelHeight / 2d + 8;
                var distance = side * labelRadius;
                var x = middleX + deltaX / length * offset + normalX * distance;
                var y = middleY + deltaY / length * offset + normalY * distance;
                if (x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) continue;
                yield return new LocalFlowchartLayoutPoint(
                    (int)Math.Round(x, MidpointRounding.AwayFromZero),
                    (int)Math.Round(y, MidpointRounding.AwayFromZero));
            }
        }
    }

    private static bool LabelBackgroundIsTransparent(string? importedStyle)
    {
        if (importedStyle is null) return false;
        foreach (var declaration in importedStyle.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var assignment = declaration.IndexOf('=');
            if (assignment > 0 && declaration.AsSpan(0, assignment).SequenceEqual("labelBackgroundColor"))
                return declaration.AsSpan(assignment + 1).Equals("none", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    internal static int Midpoint(int first, int second) => (int)(((long)first + second) / 2);

    internal static long ManhattanLength(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second) =>
        Math.Abs((long)first.X - second.X) + Math.Abs((long)first.Y - second.Y);

    internal static bool LabelFits(int centerX, int centerY, LocalFlowchartLayoutEdge edge, int edgeIndex,
        IReadOnlyList<LocalFlowchartLayoutEdge> edges, IReadOnlyList<LocalFlowchartLayoutNode> nodes,
        LocalFlowchartSpatialIndex obstacles, LocalFlowchartLabelBoundsIndex placed, int width, int height)
    {
        if (!TryGetLabelBounds(centerX, centerY, edge.LabelWidth, edge.LabelHeight,
                out var left, out var top, out var right, out var bottom)) return false;
        if (left < 8 || top < 8 || right > width - 8 || bottom > height - 8) return false;
        if (LabelBackgroundIsTransparent(edge.Edge.ImportedStyle)
            && !LabelAvoidsConnectorRoute(edge, left, top, right, bottom)) return false;
        if (!LabelAvoidsEndpointArrowheads(edge, left, top, right, bottom)) return false;
        foreach (var nodeIndex in obstacles.NodesIntersecting(left, top, right - left, bottom - top))
        {
            var node = nodes[nodeIndex];
            if (RectanglesOverlap(left, top, right, bottom, (long)node.X - 6, (long)node.Y - 6,
                    (long)node.X + node.Width + 6, (long)node.Y + node.Height + 6)) return false;
        }
        if (placed.Intersects(left - 8, top - 8, right + 8, bottom + 8)) return false;
        foreach (var index in obstacles.EdgesIntersectingBounds(
                     (long)left - MaximumConnectorLabelClearance,
                     (long)top - MaximumConnectorLabelClearance,
                     (long)right + MaximumConnectorLabelClearance,
                     (long)bottom + MaximumConnectorLabelClearance))
        {
            if (index == edgeIndex) continue;
            if (!LabelAvoidsConnectorRoute(edges[index], left, top, right, bottom)
                || !LabelAvoidsEndpointArrowheads(edges[index], left, top, right, bottom)) return false;
        }
        return true;
    }

    internal static bool LabelAvoidsConnectorRoute(LocalFlowchartLayoutEdge edge,
        int left, int top, int right, int bottom)
    {
        var route = edge.Route;
        if (string.Equals(ImportedStyleValue(edge.Edge.ImportedStyle, "rounded"), "1", StringComparison.Ordinal))
            route = RoundRoute(route);
        if (route.Count < 2) return true;
        var clearance = Math.Max(4, ConnectorStrokeRadius(edge.Edge.ImportedStyle));
        for (var segment = 0; segment + 1 < route.Count; segment++)
            if (SegmentIntersectsRectangle(route[segment], route[segment + 1],
                    (long)left - clearance, (long)top - clearance,
                    (long)right + clearance, (long)bottom + clearance))
                return false;
        return true;
    }

    internal static IReadOnlyList<LocalFlowchartLayoutPoint> RoundRoute(
        IReadOnlyList<LocalFlowchartLayoutPoint> route)
    {
        if (route.Count < 3) return route;
        var rounded = new List<LocalFlowchartLayoutPoint> { route[0] };
        for (var index = 1; index + 1 < route.Count; index++)
        {
            var previous = route[index - 1];
            var corner = route[index];
            var next = route[index + 1];
            var incomingX = (double)corner.X - previous.X;
            var incomingY = (double)corner.Y - previous.Y;
            var outgoingX = (double)next.X - corner.X;
            var outgoingY = (double)next.Y - corner.Y;
            var incomingLength = Math.Sqrt(incomingX * incomingX + incomingY * incomingY);
            var outgoingLength = Math.Sqrt(outgoingX * outgoingX + outgoingY * outgoingY);
            var turn = incomingX * outgoingY - incomingY * outgoingX;
            var radius = Math.Min(10, Math.Min(incomingLength, outgoingLength) / 2);
            if (incomingLength == 0 || outgoingLength == 0 || Math.Abs(turn) < 0.001 || radius < 1)
            {
                AddDistinct(rounded, corner);
                continue;
            }

            var startX = corner.X - incomingX / incomingLength * radius;
            var startY = corner.Y - incomingY / incomingLength * radius;
            var endX = corner.X + outgoingX / outgoingLength * radius;
            var endY = corner.Y + outgoingY / outgoingLength * radius;
            AddDistinct(rounded, new LocalFlowchartLayoutPoint(Pixel(startX), Pixel(startY)));
            var steps = Math.Max(3, (int)Math.Ceiling(radius / 2));
            for (var step = 1; step <= steps; step++)
            {
                var t = step / (double)steps;
                var inverse = 1 - t;
                var x = inverse * inverse * startX + 2 * inverse * t * corner.X + t * t * endX;
                var y = inverse * inverse * startY + 2 * inverse * t * corner.Y + t * t * endY;
                AddDistinct(rounded, new LocalFlowchartLayoutPoint(Pixel(x), Pixel(y)));
            }
        }
        AddDistinct(rounded, route[^1]);
        return rounded;

        static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
        static void AddDistinct(List<LocalFlowchartLayoutPoint> points, LocalFlowchartLayoutPoint point)
        {
            if (points[^1] != point) points.Add(point);
        }
    }

    private static int ConnectorStrokeRadius(string? importedStyle)
    {
        var thickness = 3;
        if (importedStyle is not null)
        {
            var remaining = importedStyle.AsSpan();
            while (!remaining.IsEmpty)
            {
                var separator = remaining.IndexOf(';');
                var declaration = separator < 0 ? remaining : remaining[..separator];
                remaining = separator < 0 ? default : remaining[(separator + 1)..];
                var assignment = declaration.IndexOf('=');
                if (assignment < 0 || !declaration[..assignment].SequenceEqual("strokeWidth")) continue;
                if (decimal.TryParse(declaration[(assignment + 1)..], NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var parsedWidth))
                    thickness = (int)Math.Clamp(decimal.Round(parsedWidth, 0, MidpointRounding.AwayFromZero),
                        1m, MaximumImportedConnectorStrokeWidth);
                break;
            }
        }
        return (thickness + 1) / 2;
    }

    internal static bool LabelAvoidsEndpointArrowheads(LocalFlowchartLayoutEdge edge,
        int left, int top, int right, int bottom)
    {
        var route = edge.Route;
        if (route.Count < 2) return true;
        var startArrowClearance = EndpointArrowClearance(edge.Edge.ImportedStyle, "startArrow");
        if (ImportedArrowEnabled(edge.Edge.ImportedStyle, "startArrow", defaultValue: false)
            && RectanglesOverlap(left, top, right, bottom,
                (long)route[0].X - startArrowClearance,
                (long)route[0].Y - startArrowClearance,
                (long)route[0].X + startArrowClearance + 1,
                (long)route[0].Y + startArrowClearance + 1))
            return false;
        var endArrowClearance = EndpointArrowClearance(edge.Edge.ImportedStyle, "endArrow");
        return !ImportedArrowEnabled(edge.Edge.ImportedStyle, "endArrow", defaultValue: true)
            || !RectanglesOverlap(left, top, right, bottom,
                (long)route[^1].X - endArrowClearance,
                (long)route[^1].Y - endArrowClearance,
                (long)route[^1].X + endArrowClearance + 1,
                (long)route[^1].Y + endArrowClearance + 1);
    }

    internal static bool EndpointMarkersOverlap(IReadOnlyList<LocalFlowchartLayoutPoint> candidateRoute,
        string? candidateStyle, LocalFlowchartLayoutEdge other, LocalFlowchartLayoutNode target,
        bool candidateAtStart = false, bool otherAtStart = false)
    {
        if (candidateRoute.Count < 2 || other.Route.Count < 2
            || !ImportedArrowEnabled(candidateStyle, candidateAtStart ? "startArrow" : "endArrow",
                defaultValue: !candidateAtStart)
            || !ImportedArrowEnabled(other.Edge.ImportedStyle, otherAtStart ? "startArrow" : "endArrow",
                defaultValue: !otherAtStart))
            return false;
        if (!TryGetEndpointMarkerBounds(candidateRoute, candidateStyle, target,
                out var candidateBounds, candidateAtStart)
            || !TryGetEndpointMarkerBounds(other.Route, other.Edge.ImportedStyle, target,
                out var otherBounds, otherAtStart)) return false;
        return EndpointMarkerBoundsOverlap(candidateBounds, otherBounds);
    }

    internal static bool EndpointMarkerBoundsOverlap(
        (double Left, double Top, double Right, double Bottom) first,
        (double Left, double Top, double Right, double Bottom) second) =>
        first.Left < second.Right && first.Right > second.Left
        && first.Top < second.Bottom && first.Bottom > second.Top;

    internal static bool TryGetEndpointMarkerBounds(IReadOnlyList<LocalFlowchartLayoutPoint> route,
        string? style, LocalFlowchartLayoutNode target,
        out (double Left, double Top, double Right, double Bottom) bounds, bool atStart = false)
    {
        bounds = default;
        if (route.Count < 2) return false;
        var originalTip = atStart ? route[0] : route[^1];
        var adjacentIndex = atStart ? 1 : route.Count - 2;
        var tip = ShapeBoundaryPoint(target, originalTip, route[adjacentIndex]);
        var previousIndex = atStart ? 1 : route.Count - 2;
        var step = atStart ? 1 : -1;
        while (previousIndex >= 0 && previousIndex < route.Count && route[previousIndex] == tip)
            previousIndex += step;
        if (previousIndex < 0 || previousIndex >= route.Count) return false;
        var previous = route[previousIndex];
        var deltaX = (double)tip.X - previous.X;
        var deltaY = (double)tip.Y - previous.Y;
        var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        if (length <= 0) return false;
        var sizeKey = atStart ? "startSize" : "endSize";
        var requestedArrowLength = ImportedArrowSize(style, sizeKey);
        if (requestedArrowLength <= 0) return false;
        var arrowLength = Math.Min(requestedArrowLength, length);
        var arrowHalfWidth = Math.Min(arrowLength * (18d / 26d), arrowLength * 2 / 3);
        var arrowType = ImportedStyleValue(style, atStart ? "startArrow" : "endArrow")?.ToLowerInvariant();
        if (arrowType is "classicthin" or "blockthin" or "openthin" or "diamondthin")
            arrowHalfWidth *= 2d / 3;
        var axialReach = arrowLength;
        switch (arrowType)
        {
            case "oval":
            case "circle":
            case "circleplus":
                var circleRadius = arrowHalfWidth * 0.72;
                axialReach += 3 + circleRadius;
                arrowHalfWidth = circleRadius;
                break;
            case "manyoptional":
            case "erzerotomany":
            case "erzerotoone":
                axialReach += 12;
                break;
            case "async":
            case "openasync":
            case "doubleblock":
                axialReach += 5;
                break;
        }
        var strokeRadius = ConnectorStrokeRadius(style);
        var radiusX = Math.Abs(deltaX / length) * axialReach
            + Math.Abs(deltaY / length) * arrowHalfWidth + strokeRadius;
        var radiusY = Math.Abs(deltaY / length) * axialReach
            + Math.Abs(deltaX / length) * arrowHalfWidth + strokeRadius;
        bounds = (tip.X - radiusX, tip.Y - radiusY, tip.X + radiusX, tip.Y + radiusY);
        return true;
    }

    internal static double ImportedArrowSize(string? style, string sizeKey)
    {
        if (decimal.TryParse(ImportedStyleValue(style, sizeKey), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var size))
            return (double)Math.Clamp(size, 1m, MaximumImportedArrowSize);
        return 26d;
    }

    private static int EndpointArrowClearance(string? style, string arrowKey)
    {
        var arrowType = ImportedStyleValue(style, arrowKey)?.ToLowerInvariant();
        var markerRadius = arrowType switch
        {
            "circle" or "oval" or "circleplus" => 42,
            "manyoptional" or "erzerotomany" or "erzerotoone" => 38,
            "async" or "openasync" => 36,
            "doubleblock" => 34,
            _ => 33
        };
        var sizeKey = arrowKey.Equals("startArrow", StringComparison.Ordinal) ? "startSize" : "endSize";
        markerRadius = Math.Max(markerRadius, (int)Math.Ceiling(ImportedArrowSize(style, sizeKey)));
        if (style is null) return markerRadius;
        var strokeWidth = style.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(declaration => declaration.Trim())
            .FirstOrDefault(declaration => declaration.StartsWith("strokeWidth=", StringComparison.Ordinal));
        if (strokeWidth is null || !decimal.TryParse(strokeWidth["strokeWidth=".Length..],
                NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsedWidth))
            return markerRadius;
        return markerRadius + (int)Math.Ceiling(Math.Max(0, parsedWidth) / 2m);
    }

    private static bool ImportedArrowEnabled(string? style, string key, bool defaultValue)
    {
        if (style is null) return defaultValue;
        var remaining = style.AsSpan();
        while (!remaining.IsEmpty)
        {
            var separator = remaining.IndexOf(';');
            var declaration = separator < 0 ? remaining : remaining[..separator];
            remaining = separator < 0 ? default : remaining[(separator + 1)..];
            if (declaration.IsEmpty) continue;
            var assignment = declaration.IndexOf('=');
            var styleKey = assignment < 0 ? declaration : declaration[..assignment];
            if (!styleKey.SequenceEqual(key)) continue;
            var value = assignment < 0 ? ReadOnlySpan<char>.Empty : declaration[(assignment + 1)..];
            return !value.Equals("none", StringComparison.OrdinalIgnoreCase);
        }
        return defaultValue;
    }

    internal static bool TryGetLabelBounds(int centerX, int centerY, int labelWidth, int labelHeight,
        out int left, out int top, out int right, out int bottom)
    {
        var leftWide = (long)centerX - labelWidth / 2;
        var topWide = (long)centerY - labelHeight / 2;
        var rightWide = leftWide + labelWidth;
        var bottomWide = topWide + labelHeight;
        if (leftWide < int.MinValue || topWide < int.MinValue
            || rightWide > int.MaxValue || bottomWide > int.MaxValue)
        {
            left = top = right = bottom = 0;
            return false;
        }
        left = (int)leftWide;
        top = (int)topWide;
        right = (int)rightWide;
        bottom = (int)bottomWide;
        return true;
    }

    private static bool RectanglesOverlap(long leftA, long topA, long rightA, long bottomA,
        long leftB, long topB, long rightB, long bottomB) => leftA < rightB && rightA > leftB && topA < bottomB && bottomA > topB;

    internal static bool SegmentIntersectsRectangle(LocalFlowchartLayoutPoint a, LocalFlowchartLayoutPoint b,
        long left, long top, long right, long bottom)
    {
        // Liang-Barsky clipping handles imported diagonal waypoints as well as
        // the orthogonal routes produced by the native layout engine.
        var deltaX = (double)b.X - a.X;
        var deltaY = (double)b.Y - a.Y;
        var enter = 0d;
        var exit = 1d;
        return Clip(-deltaX, (double)a.X - left, ref enter, ref exit)
            && Clip(deltaX, (double)right - a.X, ref enter, ref exit)
            && Clip(-deltaY, (double)a.Y - top, ref enter, ref exit)
            && Clip(deltaY, (double)bottom - a.Y, ref enter, ref exit);
    }

    private static bool Clip(double direction, double distance, ref double enter, ref double exit)
    {
        if (direction == 0) return distance >= 0;
        var parameter = distance / direction;
        if (direction < 0)
        {
            if (parameter > exit) return false;
            if (parameter > enter) enter = parameter;
        }
        else
        {
            if (parameter < enter) return false;
            if (parameter < exit) exit = parameter;
        }
        return true;
    }

    private static (int Width, int Height) MeasureEdgeLabel(IReadOnlyList<string> lines) => lines.Count == 0
        ? (0, 0) : (lines.Max(RenderedGlyphCount) * CharacterAdvance + 30, lines.Count * 20 + 20);

    private static IReadOnlyList<string> WrapEdgeLabel(string text)
    {
        if (text.Contains('\n'))
            return text.Split('\n').SelectMany(WrapEdgeLabel).ToArray();

        var lines = new List<string>();
        var current = new StringBuilder();
        var currentGlyphCount = 0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wordGlyphCount = RenderedGlyphCount(word);
            if (wordGlyphCount > MaximumEdgeLabelLineCharacters)
            {
                if (current.Length > 0) { lines.Add(current.ToString()); current.Clear(); currentGlyphCount = 0; }
                lines.AddRange(SplitLongWord(word, MaximumEdgeLabelLineCharacters));
            }
            else if (current.Length > 0 && currentGlyphCount + 1 + wordGlyphCount > MaximumEdgeLabelLineCharacters)
            {
                lines.Add(current.ToString());
                current.Clear();
                current.Append(word);
                currentGlyphCount = wordGlyphCount;
            }
            else
            {
                if (current.Length > 0) { current.Append(' '); currentGlyphCount++; }
                current.Append(word);
                currentGlyphCount += wordGlyphCount;
            }
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines.Count == 0 ? [text] : lines;
    }

    private static void ReduceCrossings(LocalFlowchartDocument document, IReadOnlyDictionary<string, int> ranks,
        IReadOnlyDictionary<int, List<LocalFlowchartNode>> rows)
    {
        // A rank with one node has no ordering decision to make. Long chains
        // often have one node per rank, so avoid building millions of tiny
        // adjacency dictionaries when crossings are structurally impossible.
        if (rows.Values.All(row => row.Count <= 1)) return;

        var edgesByRankPair = document.Edges
            .GroupBy(edge => (FromRank: ranks[edge.FromId], ToRank: ranks[edge.ToId]))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<LocalFlowchartEdge>)group.ToArray());
        var maxRank = ranks.Values.Max();
        for (var pass = 0; pass < 4; pass++)
        {
            for (var rank = 1; rank <= maxRank; rank++)
                if (edgesByRankPair.TryGetValue((rank - 1, rank), out var incomingEdges))
                    SortByNeighborBarycenter(rows, rank, rank - 1, incoming: true, incomingEdges);
            for (var rank = maxRank - 1; rank >= 0; rank--)
                if (edgesByRankPair.TryGetValue((rank, rank + 1), out var outgoingEdges))
                    SortByNeighborBarycenter(rows, rank, rank + 1, incoming: false, outgoingEdges);
        }
    }

    private static void SortByNeighborBarycenter(IReadOnlyDictionary<int, List<LocalFlowchartNode>> rows,
        int rank, int neighborRank, bool incoming, IReadOnlyList<LocalFlowchartEdge> edges)
    {
        if (!rows.TryGetValue(rank, out var row) || !rows.TryGetValue(neighborRank, out var neighbors)) return;
        var neighborIndex = neighbors.Select((node, index) => (node.Id, index))
            .ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
        var positions = row.Select((node, index) => (node.Id, index)).ToDictionary(item => item.Id, item => item.index, StringComparer.Ordinal);
        var adjacent = edges
            .GroupBy(edge => incoming ? edge.ToId : edge.FromId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(edge => neighborIndex[incoming ? edge.FromId : edge.ToId]).ToArray(), StringComparer.Ordinal);
        var reordered = row.Select(node =>
        {
            var values = adjacent.GetValueOrDefault(node.Id) ?? [];
            var barycenter = values.Length == 0 ? positions[node.Id] : values.Average();
            return (Node: node, Barycenter: barycenter, Original: node.Order);
        }).OrderBy(item => item.Barycenter).ThenBy(item => item.Original).Select(item => item.Node).ToList();
        row.Clear();
        row.AddRange(reordered);
    }

    private static Dictionary<string, int> AssignRanks(LocalFlowchartDocument document)
    {
        var nodeOrder = document.Nodes.ToDictionary(node => node.Id, node => node.Order, StringComparer.Ordinal);
        var directionalEdges = document.Edges.Where(edge => edge.FromId != edge.ToId).ToArray();
        var ascendingCount = directionalEdges.Count(edge => nodeOrder[edge.FromId] < nodeOrder[edge.ToId]);
        var descendingOrder = ascendingCount * 2 < directionalEdges.Length;
        var rankEdges = directionalEdges.Where(edge => descendingOrder
            ? nodeOrder[edge.FromId] > nodeOrder[edge.ToId]
            : nodeOrder[edge.FromId] < nodeOrder[edge.ToId]);
        var outgoing = document.Nodes.ToDictionary(node => node.Id, _ => new List<string>(), StringComparer.Ordinal);
        var incomingCounts = document.Nodes.ToDictionary(node => node.Id, _ => 0, StringComparer.Ordinal);
        foreach (var edge in rankEdges)
        {
            outgoing[edge.FromId].Add(edge.ToId);
            incomingCounts[edge.ToId]++;
        }
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var node in document.Nodes.Where(node => incomingCounts[node.Id] == 0).OrderBy(node => node.Order))
        {
            ranks[node.Id] = 0;
            queue.Enqueue(node.Id);
        }
        while (queue.Count > 0)
        {
            var source = queue.Dequeue();
            foreach (var target in outgoing[source])
            {
                ranks[target] = Math.Max(ranks.GetValueOrDefault(target), ranks[source] + 1);
                if (--incomingCounts[target] == 0) queue.Enqueue(target);
            }
        }
        foreach (var node in document.Nodes)
            ranks.TryAdd(node.Id, 0);
        return ranks;
    }

    private static IReadOnlyList<string> Wrap(string text)
    {
        if (text.Contains('\n'))
            return text.Split('\n').SelectMany(Wrap).ToArray();

        var result = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var line = string.Empty;
        var lineGlyphCount = 0;
        foreach (var word in words)
        {
            var wordGlyphCount = RenderedGlyphCount(word);
            if (wordGlyphCount > MaximumLineCharacters)
            {
                if (line.Length > 0) { result.Add(line); line = string.Empty; lineGlyphCount = 0; }
                result.AddRange(SplitLongWord(word, MaximumLineCharacters));
                continue;
            }
            if (line.Length > 0 && lineGlyphCount + 1 + wordGlyphCount > MaximumLineCharacters)
            {
                result.Add(line);
                line = word;
                lineGlyphCount = wordGlyphCount;
            }
            else
            {
                if (line.Length == 0) line = word;
                else { line = $"{line} {word}"; lineGlyphCount++; }
                lineGlyphCount += wordGlyphCount;
            }
        }
        if (line.Length > 0) result.Add(line);
        return result.Count == 0 ? [text] : result;
    }

    private static IEnumerable<string> SplitLongWord(string word, int maximumLineCharacters)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(word);
        while (enumerator.MoveNext()) elements.Add(enumerator.GetTextElement());
        var start = 0;
        while (start < elements.Count)
        {
            var end = Math.Min(start + maximumLineCharacters, elements.Count);
            if (end < elements.Count)
            {
                for (var candidate = end; candidate > start; candidate--)
                {
                    if (!IsPreferredIdentifierBreak(elements, candidate)) continue;
                    end = candidate;
                    break;
                }
            }
            yield return string.Concat(elements.Skip(start).Take(end - start));
            start = end;
        }
    }

    private static bool IsPreferredIdentifierBreak(IReadOnlyList<string> elements, int position)
    {
        if (position <= 0 || position >= elements.Count) return false;
        var previous = elements[position - 1][^1];
        var current = elements[position][0];
        if (previous is '_' or '.' or '-') return true;
        if (char.IsLower(previous) && char.IsUpper(current)) return true;
        return position + 1 < elements.Count
            && char.IsUpper(previous) && char.IsUpper(current) && char.IsLower(elements[position + 1][0]);
    }

    private static int RenderedGlyphCount(string text) => LocalFlowchartPngRenderer.RenderableCharacters(text).Count();

    private static bool LabelFitsImportedDiamond(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var textHeight = lines.Count * 20;
        var strokeInset = ImportedNodeStrokeInset(node);
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + strokeInset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        for (var index = 0; index < lines.Count; index++)
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(lines[index], textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            if (!DiamondContainsTextRectangle(textLeft, top, textWidth, 16, width, height, strokeInset)) return false;
        }
        return true;
    }

    private static bool DiamondContainsTextRectangle(int left, int top, int textWidth, int textHeight,
        int width, int height, int strokeInset)
    {
        var insetX = Math.Max(4, strokeInset + 1);
        var insetY = Math.Max(3, strokeInset);
        var centerX = width / 2d;
        var centerY = height / 2d;
        var halfWidth = centerX - insetX;
        if (top < insetY || top + textHeight > height - insetY) return false;

        static double HalfWidthAt(double y, double centerY, double halfWidth, double topY, double bottomY)
        {
            var verticalSpan = y <= centerY ? centerY - topY : bottomY - centerY;
            var distance = y <= centerY ? y - topY : bottomY - y;
            return verticalSpan <= 0 ? 0 : halfWidth * Math.Clamp(distance / verticalSpan, 0, 1);
        }

        var allowedAtTop = HalfWidthAt(top, centerY, halfWidth, insetY, height - insetY);
        var allowedAtBottom = HalfWidthAt(top + textHeight, centerY, halfWidth, insetY, height - insetY);
        var allowedHalfWidth = Math.Min(allowedAtTop, allowedAtBottom);
        return left >= centerX - allowedHalfWidth && left + textWidth <= centerX + allowedHalfWidth;
    }

    private static bool LabelFitsImportedTriangle(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var strokeInset = ImportedNodeStrokeInset(node);
        var insetX = strokeInset + 1;
        var insetY = strokeInset + 1;
        var textHeight = lines.Count * 20;
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + strokeInset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        var centerX = width / 2d;
        var halfWidth = width / 2d - insetX;
        var verticalSpan = height - insetY * 2;
        if (verticalSpan <= 0 || textTop < insetY || textTop + textHeight > height - insetY) return false;
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            var allowedAtTop = halfWidth * ((top - insetY) / (double)verticalSpan);
            var allowedAtBottom = halfWidth * ((top + 16 - insetY) / (double)verticalSpan);
            var allowedHalfWidth = Math.Min(allowedAtTop, allowedAtBottom);
            if (textLeft < centerX - allowedHalfWidth || textLeft + textWidth > centerX + allowedHalfWidth)
                return false;
        }
        return true;
    }

    private static bool LabelFitsImportedTrapezoid(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var strokeInset = ImportedNodeStrokeInset(node);
        var insetX = strokeInset + 1;
        var insetY = strokeInset;
        var innerWidth = width - insetX * 2;
        var slant = Math.Min(20, innerWidth / 4);
        var textHeight = lines.Count * 20;
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + strokeInset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        var verticalSpan = height - insetY * 2;
        if (verticalSpan <= 0 || textTop < insetY || textTop + textHeight > height - insetY) return false;
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            var widestInset = slant * (1 - Math.Min(top - insetY, top + 16 - insetY) / verticalSpan);
            if (textLeft < insetX + widestInset
                || textLeft + textWidth > width - insetX - widestInset) return false;
        }
        return true;
    }

    private static bool LabelFitsImportedParallelogram(
        LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var strokeInset = ImportedNodeStrokeInset(node);
        var insetY = strokeInset;
        var insetX = Math.Min(strokeInset + 1, width / 2);
        var innerWidth = Math.Max(0, width - insetX * 2);
        var slant = Math.Min(20, innerWidth / 2);
        var textHeight = lines.Count * 20;
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + strokeInset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        var innerTop = insetY;
        var innerBottom = height - insetY;
        if (innerBottom <= innerTop) return false;

        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            var bottom = top + 16;
            if (top < innerTop || bottom > innerBottom) return false;
            var topFraction = (top - innerTop) / (double)(innerBottom - innerTop);
            var bottomFraction = (bottom - innerTop) / (double)(innerBottom - innerTop);
            var leftBoundary = insetX + slant * (1 - topFraction);
            var rightBoundary = width - insetX - slant * bottomFraction;
            if (textLeft < leftBoundary || textLeft + textWidth > rightBoundary) return false;
        }
        return true;
    }

    private static bool LabelFitsImportedEllipse(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var inset = ImportedNodeStrokeInset(node);
        var radiusX = (width - inset * 2) / 2d;
        var radiusY = (height - inset * 2) / 2d;
        if (radiusX <= 0 || radiusY <= 0) return false;
        var centerX = width / 2d;
        var centerY = height / 2d;
        var textHeight = lines.Count * 20;
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + inset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            var bottom = top + 16;
            if (top < inset || bottom > height - inset) return false;
            foreach (var x in new[] { textLeft, textLeft + textWidth })
            foreach (var y in new[] { top, bottom })
            {
                var normalizedX = (x - centerX) / radiusX;
                var normalizedY = (y - centerY) / radiusY;
                if (normalizedX * normalizedX + normalizedY * normalizedY > 1) return false;
            }
        }
        return true;
    }

    private static bool LabelPanelFitsImportedCloud(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var textHeight = lines.Count * 20;
        var inset = ImportedNodeStrokeInset(node);
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + inset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing + 6,
            "bottom" => height - textHeight - spacing - 6,
            _ => (height - textHeight) / 2 + 12
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var labelWidth = lines.Max(line => LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle));
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        var labelLeft = alignment switch
        {
            "left" => spacing + 10,
            "right" => width - labelWidth - spacing - 10,
            _ => (width - labelWidth) / 2
        };
        var panelLeft = labelLeft - 10;
        var panelTop = textTop - 6;
        var panelRight = panelLeft + labelWidth + 20;
        var panelBottom = panelTop + textHeight + 12;
        if (panelLeft < 0 || panelTop < 0 || panelRight > width || panelBottom > height) return false;

        // The renderer paints the label panel over the cloud. Keep its full
        // rectangle inside the cloud's broad lower lobe so it cannot erase the
        // outline or paint a rectangular patch beyond the silhouette.
        var panelInset = inset + 3d;
        var bodyCenterX = width / 2d;
        var bodyCenterY = panelInset + (height - panelInset * 2) * 0.65;
        var bodyRadiusX = (width - panelInset * 2) * 0.42;
        var bodyRadiusY = (height - panelInset * 2) * 0.27;
        if (bodyRadiusX <= 0 || bodyRadiusY <= 0) return false;
        foreach (var x in new[] { panelLeft, panelRight })
        foreach (var y in new[] { panelTop, panelBottom })
        {
            var normalizedX = (x - bodyCenterX) / bodyRadiusX;
            var normalizedY = (y - bodyCenterY) / bodyRadiusY;
            if (normalizedX * normalizedX + normalizedY * normalizedY > 1) return false;
        }
        return true;
    }

    private static bool LabelTextFitsImportedCloud(LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var textHeight = lines.Count * 20;
        var inset = ImportedNodeStrokeInset(node);
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + inset;
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2 + 12
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            for (var y = top; y < top + 8; y++)
                if (!CloudContainsHorizontalSpan(textLeft, textLeft + textWidth, y, width, height, inset)) return false;
        }
        return true;
    }

    private static bool CloudContainsHorizontalSpan(double left, double right, double y, int width, int height, int inset)
    {
        var innerWidth = width - inset * 2;
        var innerHeight = height - inset * 2;
        if (innerWidth <= 0 || innerHeight <= 0) return false;
        left -= inset;
        right -= inset;
        y -= inset;
        if (left < innerWidth / 12d || right > innerWidth - innerWidth / 12d
            || y < innerHeight / 8d || y > innerHeight - innerHeight / 8d) return false;
        var centerY = innerHeight * 0.58;
        Span<(double Left, double Right)> intervals = stackalloc (double Left, double Right)[4];
        var count = 0;
        TryAddEllipseInterval(intervals, ref count, innerWidth * 0.29, centerY, innerWidth * 0.22, innerHeight * 0.31, y);
        TryAddEllipseInterval(intervals, ref count, innerWidth * 0.49, innerHeight * 0.39, innerWidth * 0.27, innerHeight * 0.39, y);
        TryAddEllipseInterval(intervals, ref count, innerWidth * 0.72, centerY, innerWidth * 0.22, innerHeight * 0.31, y);
        TryAddEllipseInterval(intervals, ref count, innerWidth * 0.5, innerHeight * 0.65, innerWidth * 0.42, innerHeight * 0.27, y);
        var coveredRight = left;
        for (var pass = 0; pass < count; pass++)
        {
            var previousRight = coveredRight;
            for (var index = 0; index < count; index++)
                if (intervals[index].Left <= coveredRight)
                    coveredRight = Math.Max(coveredRight, intervals[index].Right);
            if (coveredRight >= right) return true;
            if (coveredRight == previousRight) return false;
        }
        return false;
    }

    private static void TryAddEllipseInterval(Span<(double Left, double Right)> intervals, ref int count,
        double centerX, double centerY, double radiusX, double radiusY, double y)
    {
        var vertical = (y - centerY) / radiusY;
        if (Math.Abs(vertical) > 1) return;
        var halfWidth = radiusX * Math.Sqrt(1 - vertical * vertical);
        intervals[count++] = (centerX - halfWidth, centerX + halfWidth);
    }

    private static bool LabelFitsImportedRoundedRectangle(
        LocalFlowchartNode node, IReadOnlyList<string> lines, int width, int height)
    {
        var inset = ImportedNodeStrokeInset(node);
        var innerWidth = width - inset * 2;
        var innerHeight = height - inset * 2;
        if (innerWidth <= 0 || innerHeight <= 0) return false;
        var geometry = new LocalFlowchartLayoutNode(node, 0, 0, width, height, lines, 0);
        var radius = Math.Min(Math.Max(0, ShapeCornerRadius(geometry) - inset),
            (Math.Min(innerWidth, innerHeight) - 1) / 2);
        var textHeight = lines.Count * 20;
        var spacing = Math.Clamp(ImportedStyleNumber(node.ImportedStyle, "spacing"), 0, Math.Max(width, height))
            + ImportedNodeStrokeInset(node);
        var verticalAlignment = ImportedStyleValue(node.ImportedStyle, "verticalAlign") ?? "middle";
        var textTop = verticalAlignment switch
        {
            "top" => spacing,
            "bottom" => height - textHeight - spacing,
            _ => (height - textHeight) / 2
        };
        var textStyle = ImportedStyleNumber(node.ImportedStyle, "fontStyle");
        var alignment = ImportedStyleValue(node.ImportedStyle, "align") ?? "center";
        foreach (var (line, index) in lines.Select((line, index) => (line, index)))
        {
            var textWidth = LocalFlowchartPngRenderer.RenderedTextWidth(line, textStyle);
            var textLeft = alignment switch
            {
                "left" => spacing,
                "right" => width - textWidth - spacing,
                _ => (width - textWidth) / 2
            };
            var top = textTop + index * 20;
            var bottom = top + 16;
            if (!RoundedRectangleContains(textLeft, top, inset, inset, innerWidth, innerHeight, radius)
                || !RoundedRectangleContains(textLeft + textWidth, top, inset, inset, innerWidth, innerHeight, radius)
                || !RoundedRectangleContains(textLeft, bottom, inset, inset, innerWidth, innerHeight, radius)
                || !RoundedRectangleContains(textLeft + textWidth, bottom, inset, inset, innerWidth, innerHeight, radius))
                return false;
        }
        return true;
    }

    private static bool RoundedRectangleContains(double x, double y, int left, int top, int width, int height, int radius)
    {
        if (x < left || x > left + width || y < top || y > top + height) return false;
        if (radius == 0) return true;
        var centerX = Math.Clamp(x, left + radius, left + width - radius);
        var centerY = Math.Clamp(y, top + radius, top + height - radius);
        var deltaX = x - centerX;
        var deltaY = y - centerY;
        return deltaX * deltaX + deltaY * deltaY <= radius * radius;
    }

    internal static int ImportedNodeStrokeThickness(string? style)
    {
        if (ImportedStyleValue(style, "strokeColor")?.Equals("none",
                StringComparison.OrdinalIgnoreCase) == true) return 0;
        var value = ImportedStyleValue(style, "strokeWidth");
        if (value is null || !double.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var width)) return 3;
        return (int)Math.Clamp(Math.Round(width, MidpointRounding.AwayFromZero), 1,
            MaximumImportedNodeStrokeWidth);
    }

    private static int ImportedNodeStrokeInset(LocalFlowchartNode node) => node.ImportedGeometry is null
        ? 0 : ImportedNodeStrokeThickness(node.ImportedStyle);

    private static string? ImportedStyleValue(string? style, string key) => style?.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(declaration => declaration.Split('=', 2))
        .FirstOrDefault(parts => parts[0] == key) is { Length: > 1 } parts ? parts[1] : null;

    private static int ImportedStyleNumber(string? style, string key) =>
        int.TryParse(ImportedStyleValue(style, key), out var value) ? value : 0;
}
