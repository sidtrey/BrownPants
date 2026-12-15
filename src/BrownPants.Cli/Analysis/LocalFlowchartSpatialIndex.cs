namespace BrownPants.Cli.Analysis;

internal sealed class LocalFlowchartSpatialIndex
{
    private const int CellSize = 1024;
    private const int MaximumCellsPerItem = 64;
    private const long MaximumQueryCells = 4096;
    private const int Padding = 64;
    private const int MaximumArrowMarkerRadius = LocalFlowchartLayoutEngine.MaximumImportedArrowSize;
    private static readonly IReadOnlyDictionary<string, LocalFlowchartLayoutNode> EmptyNodeIndex =
        new Dictionary<string, LocalFlowchartLayoutNode>(StringComparer.Ordinal);

    private readonly Dictionary<long, List<int>> _nodeBuckets = [];
    private readonly Dictionary<long, List<int>> _edgeBuckets = [];
    private readonly IReadOnlyDictionary<string, LocalFlowchartLayoutNode> _nodesById;
    private readonly List<(int Index, Bounds Bounds)> _largeNodes = [];
    private readonly List<(int Index, Bounds Bounds)> _largeEdges = [];
    private readonly Bounds[] _nodeBounds;
    private readonly Bounds[] _routeBounds;
    private readonly Bounds[] _edgeBounds;

    internal LocalFlowchartSpatialIndex(LocalFlowchartLayout layout, bool includeNodes = true)
    {
        _nodesById = includeNodes
            ? layout.NodeIndex ?? layout.Nodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal)
            : EmptyNodeIndex;
        _nodeBounds = includeNodes ? new Bounds[layout.Nodes.Count] : [];
        if (includeNodes)
        {
            for (var index = 0; index < layout.Nodes.Count; index++)
            {
                var node = layout.Nodes[index];
                var bounds = new Bounds(node.X, node.Y, (long)node.X + node.Width, (long)node.Y + node.Height).Expand(Padding);
                _nodeBounds[index] = bounds;
                Add(_nodeBuckets, _largeNodes, index, bounds);
            }
        }

        _routeBounds = new Bounds[layout.Edges.Count];
        _edgeBounds = new Bounds[layout.Edges.Count];
        for (var index = 0; index < layout.Edges.Count; index++)
        {
            var edge = layout.Edges[index];
            var minX = int.MaxValue;
            var minY = int.MaxValue;
            var maxX = int.MinValue;
            var maxY = int.MinValue;
            foreach (var point in edge.Route)
            {
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
            }
            var routeBounds = new Bounds(minX, minY, maxX, maxY);
            _routeBounds[index] = routeBounds;
            if (edge.Edge.Label is not null)
            {
                minX = Math.Min(minX, edge.LabelX - edge.LabelWidth / 2);
                maxX = Math.Max(maxX, edge.LabelX + (edge.LabelWidth + 1) / 2);
                minY = Math.Min(minY, edge.LabelY - edge.LabelHeight / 2);
                maxY = Math.Max(maxY, edge.LabelY + (edge.LabelHeight + 1) / 2);
            }
            var bounds = new Bounds(minX, minY, maxX, maxY).Expand(EdgePadding(edge.Edge.ImportedStyle));
            _edgeBounds[index] = bounds;
            Add(_edgeBuckets, _largeEdges, index, bounds);
        }
    }

    internal int[] NodesIntersecting(int x, int y, int width, int height) =>
        Query(_nodeBuckets, _largeNodes, _nodeBounds, x, y, (long)x + width, (long)y + height);

    private static int EdgePadding(string? style)
    {
        const string widthKey = "strokeWidth=";
        if (string.IsNullOrEmpty(style)) return Padding;
        var keyIndex = style.IndexOf(widthKey, StringComparison.Ordinal);
        while (keyIndex >= 0 && keyIndex > 0 && style[keyIndex - 1] != ';')
            keyIndex = style.IndexOf(widthKey, keyIndex + widthKey.Length, StringComparison.Ordinal);
        if (keyIndex < 0) return Padding;

        var valueStart = keyIndex + widthKey.Length;
        var valueEnd = style.IndexOf(';', valueStart);
        if (valueEnd < 0) valueEnd = style.Length;
        if (!decimal.TryParse(style.AsSpan(valueStart, valueEnd - valueStart),
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var thickness))
            thickness = 3m;
        thickness = Math.Clamp(thickness, 0m, LocalFlowchartLayoutEngine.MaximumImportedConnectorStrokeWidth);

        var strokeRadius = (int)Math.Ceiling(thickness / 2m);
        return Math.Max(Padding, strokeRadius + MaximumArrowMarkerRadius);
    }

    internal int[] NodesIntersectingBounds(long left, long top, long right, long bottom) =>
        Query(_nodeBuckets, _largeNodes, _nodeBounds, left, top, right, bottom);

    internal int[] EdgesIntersecting(int x, int y, int width, int height) =>
        Query(_edgeBuckets, _largeEdges, _edgeBounds, x, y, (long)x + width, (long)y + height);

    internal int[] EdgesIntersectingBounds(long left, long top, long right, long bottom) =>
        Query(_edgeBuckets, _largeEdges, _edgeBounds, left, top, right, bottom);

    internal (long Left, long Top, long Right, long Bottom) EdgeRouteBounds(int index)
    {
        var bounds = _routeBounds[index];
        return (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    internal long EstimateEdgeQueryWork(LocalFlowchartLayout layout, long stopAbove)
    {
        long work = 0;
        foreach (var bounds in _routeBounds)
        {
            var firstCellX = FloorCell(bounds.Left);
            var lastCellX = FloorCell(bounds.Right);
            var firstCellY = FloorCell(bounds.Top);
            var lastCellY = FloorCell(bounds.Bottom);
            var cells = ((long)lastCellX - firstCellX + 1) * ((long)lastCellY - firstCellY + 1);
            if (cells > MaximumQueryCells)
            {
                work += _edgeBounds.Length;
                if (work > stopAbove) return work;
                continue;
            }

            work += _largeEdges.Count;
            for (var cellY = firstCellY; cellY <= lastCellY; cellY++)
            for (var cellX = firstCellX; cellX <= lastCellX; cellX++)
            {
                work++;
                if (_edgeBuckets.TryGetValue(Key(cellX, cellY), out var indices)) work += indices.Count;
                if (work > stopAbove) return work;
            }
            if (work > stopAbove) return work;
        }
        return work;
    }

    internal LocalFlowchartLayoutNode Node(string id) => _nodesById[id];

    private static int[] Query(Dictionary<long, List<int>> buckets,
        IReadOnlyList<(int Index, Bounds Bounds)> largeItems, IReadOnlyList<Bounds> bounds,
        long left, long top, long right, long bottom)
    {
        var region = new Bounds(left, top, right, bottom);
        var candidates = new HashSet<int>();
        var firstCellX = FloorCell(region.Left);
        var lastCellX = FloorCell(region.Right);
        var firstCellY = FloorCell(region.Top);
        var lastCellY = FloorCell(region.Bottom);
        var queryCells = ((long)lastCellX - firstCellX + 1) * ((long)lastCellY - firstCellY + 1);
        if (queryCells > MaximumQueryCells)
            return Enumerable.Range(0, bounds.Count).Where(index => bounds[index].Intersects(region)).ToArray();

        for (var cellY = firstCellY; cellY <= lastCellY; cellY++)
        for (var cellX = firstCellX; cellX <= lastCellX; cellX++)
            if (buckets.TryGetValue(Key(cellX, cellY), out var indices))
                foreach (var index in indices) candidates.Add(index);

        foreach (var item in largeItems)
            if (item.Bounds.Intersects(region)) candidates.Add(item.Index);

        return candidates.Where(index => bounds[index].Intersects(region)).Order().ToArray();
    }

    private static void Add(Dictionary<long, List<int>> buckets,
        ICollection<(int Index, Bounds Bounds)> largeItems, int index, Bounds bounds)
    {
        var left = FloorCell(bounds.Left);
        var right = FloorCell(bounds.Right);
        var top = FloorCell(bounds.Top);
        var bottom = FloorCell(bounds.Bottom);
        var cells = ((long)right - left + 1) * ((long)bottom - top + 1);
        if (cells > MaximumCellsPerItem)
        {
            largeItems.Add((index, bounds));
            return;
        }

        for (var cellY = top; cellY <= bottom; cellY++)
        for (var cellX = left; cellX <= right; cellX++)
        {
            var key = Key(cellX, cellY);
            if (!buckets.TryGetValue(key, out var indices)) buckets.Add(key, indices = []);
            indices.Add(index);
        }
    }

    private static int FloorCell(long coordinate)
    {
        var quotient = coordinate / CellSize;
        return (int)(coordinate % CellSize < 0 ? quotient - 1 : quotient);
    }

    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;

    private readonly record struct Bounds(long Left, long Top, long Right, long Bottom)
    {
        internal Bounds Expand(int pixels) => new(Left - pixels, Top - pixels, Right + pixels, Bottom + pixels);
        internal bool Intersects(Bounds other) => Left <= other.Right && Right >= other.Left
            && Top <= other.Bottom && Bottom >= other.Top;
    }
}
