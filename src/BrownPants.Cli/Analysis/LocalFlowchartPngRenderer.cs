using System.IO.Compression;
using System.Text;

namespace BrownPants.Cli.Analysis;

internal static class LocalFlowchartPngRenderer
{
    private const long MaximumDirectionCueCrossingSegmentPairs = 2_000_000;
    internal sealed record Tile(int X, int Y, int Width, int Height, byte[] Png);
    internal sealed record TileRegion(int X, int Y, int Width, int Height);
    internal sealed record EndpointMarkerOverlapSet(HashSet<(int EdgeIndex, bool AtStart)> Endpoints);
    internal static long MaximumSingleRasterPixels => (Array.MaxLength / 3L) * 9 / 10;
    internal static bool FitsSingleRaster(int width, int height) => width > 0 && height > 0
        && (long)width * height <= MaximumSingleRasterPixels;

    internal static IEnumerable<char> RenderableCharacters(string text)
    {
        var sawRenderableBase = false;
        foreach (var rune in text.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            var category = System.Text.Rune.GetUnicodeCategory(rune);
            if (category is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
                or System.Globalization.UnicodeCategory.EnclosingMark)
            {
                if (!sawRenderableBase)
                {
                    yield return '?';
                    sawRenderableBase = true;
                }
                continue;
            }

            yield return rune.Value is >= ' ' and <= '~' ? (char)rune.Value : '?';
            sawRenderableBase = true;
        }
    }

    internal static int RenderedTextWidth(string text, int fontStyle = 0)
    {
        var glyphCount = RenderableCharacters(text).Count();
        if (glyphCount == 0) return 0;
        return glyphCount * 16 + ((fontStyle & 1) != 0 ? 1 : 0) + ((fontStyle & 2) != 0 ? 2 : 0);
    }

    // U+0020 through U+007E are from https://github.com/dhepper/font8x8/blob/master/font8x8_basic.h,
    // based on IBM's public-domain VGA font; the font8x8 header identifies the glyph data as public domain.
    private static readonly byte[] Font = Convert.FromBase64String(
        "AAAAAAAAAAAYPDwYGAAYADY2AAAAAAAANjZ/Nn82NgAMPgMeMB8MAABjMxgMZmMAHDYcbjszbgAGBgMAAAAAABgMBgYGDBgABgwYGBgMBgAAZjz/PGYAAAAMDD8MDAAAAAAAAAAMDAYAAAA/AAAAAAAAAAAADAwAYDAYDAYDAQA+Y3N7b2c+AAwODAwMDD8AHjMwHAYzPwAeMzAcMDMeADg8NjN/MHgAPwMfMDAzHgAcBgMfMzMeAD8zMBgMDAwAHjMzHjMzHgAeMzM+MBgOAAAMDAAADAwAAAwMAAAMDAYYDAYDBgwYAAAAPwAAPwAABgwYMBgMBgAeMzAYDAAMAD5je3t7Ax4ADB4zMz8zMwA/ZmY+ZmY/ADxmAwMDZjwAHzZmZmY2HwB/RhYeFkZ/AH9GFh4WBg8APGYDA3NmfAAzMzM/MzMzAB4MDAwMDB4AeDAwMDMzHgBnZjYeNmZnAA8GBgZGZn8AY3d/f2tjYwBjZ297c2NjABw2Y2NjNhwAP2ZmPgYGDwAeMzMzOx44AD9mZj42ZmcAHjMHDjgzHgA/LQwMDAweADMzMzMzMz8AMzMzMzMeDABjY2Nrf3djAGNjNhwcNmMAMzMzHgwMHgB/YzEYTGZ/AB4GBgYGBh4AAwYMGDBgQAAeGBgYGBgeAAgcNmMAAAAAAAAAAAAAAP8MDBgAAAAAAAAAHjA+M24ABwYGPmZmOwAAAB4zAzMeADgwMD4zM24AAAAeMz8DHgAcNgYPBgYPAAAAbjMzPjAfBwY2bmZmZwAMAA4MDAweADAAMDAwMzMeBwZmNh42ZwAODAwMDAweAAAAM39/a2MAAAAfMzMzMwAAAB4zMzMeAAAAO2ZmPgYPAABuMzM+MHgAADtuZgYPAAAAPgMeMB8ACAw+DAwsGAAAADMzMzNuAAAAMzMzHgwAAABja39/NgAAAGM2HDZjAAAAMzMzPjAfAAA/GQwmPwA4DAwHDAw4ABgYGAAYGBgABwwMOAwMBwBuOwAAAAAAAA==");
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal static byte[] Render(LocalFlowchartDocument document, LocalFlowchartLayoutOptions? options = null, ChartTheme? theme = null)
    {
        var layout = LocalFlowchartLayoutEngine.Create(document, options);
        if (!FitsSingleRaster(layout.Width, layout.Height))
            throw new LocalFlowchartFormatException(
                $"{document.SourcePath}: the calculated flowchart canvas ({layout.Width} by {layout.Height} pixels) exceeds the single-PNG raster capacity ({MaximumSingleRasterPixels:N0} pixels, with 10% headroom below the .NET byte-array limit). Use --tile-size to render bounded PNG tiles.");
        return RenderLayout(layout, theme, document.ImportedBackground);
    }

    internal static byte[] RenderLayout(LocalFlowchartLayout layout, ChartTheme? theme = null,
        string? importedBackground = null)
    {
        if (!FitsSingleRaster(layout.Width, layout.Height))
            throw new LocalFlowchartFormatException(
                $"The calculated flowchart canvas ({layout.Width} by {layout.Height} pixels) exceeds the single-PNG raster capacity. Use --tile-size to render bounded PNG tiles.");
        var spatialIndex = new LocalFlowchartSpatialIndex(layout);
        var overlappingEndpoints = FindOverlappingEndpointMarkers(layout);
        return RenderRegion(layout, spatialIndex, 0, 0, layout.Width, layout.Height, theme,
            showContinuationArrows: false, importedBackground, overlappingEndpoints);
    }

    internal static LocalFlowchartLayoutPoint? FindPreviousDistinctPoint(IReadOnlyList<LocalFlowchartLayoutPoint> route)
    {
        if (route.Count < 2) return null;
        var tip = route[^1];
        for (var index = route.Count - 2; index >= 0; index--)
            if (route[index] != tip) return route[index];
        return null;
    }

    internal static LocalFlowchartLayoutPoint? FindArrowBasePoint(
        IReadOnlyList<LocalFlowchartLayoutPoint> route, bool atStart, double arrowLength = 26)
    {
        if (route.Count < 2) return null;
        var tip = atStart ? route[0] : route[^1];
        var index = atStart ? 1 : route.Count - 2;
        var step = atStart ? 1 : -1;
        while (index >= 0 && index < route.Count)
        {
            var candidate = route[index];
            var offsetX = (decimal)candidate.X - tip.X;
            var offsetY = (decimal)candidate.Y - tip.Y;
            if (offsetX != 0 || offsetY != 0)
            {
                var distanceSquared = offsetX * offsetX + offsetY * offsetY;
                if (distanceSquared >= (decimal)arrowLength * (decimal)arrowLength) return candidate;

                var fartherIndex = index + step;
                if (fartherIndex < 0 || fartherIndex >= route.Count) return candidate;
                var farther = route[fartherIndex];
                var fartherX = (decimal)farther.X - tip.X;
                var fartherY = (decimal)farther.Y - tip.Y;
                if (offsetX * fartherY - offsetY * fartherX != 0
                    || offsetX * fartherX + offsetY * fartherY <= 0)
                    return candidate;
            }
            index += step;
        }
        return null;
    }

    private static double Distance(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second)
    {
        var deltaX = (double)second.X - first.X;
        var deltaY = (double)second.Y - first.Y;
        return Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
    }

    internal static IReadOnlyList<Tile> RenderTiles(LocalFlowchartDocument document, int tileSize, int overlap,
        LocalFlowchartLayoutOptions? options = null, ChartTheme? theme = null)
    {
        var layout = LocalFlowchartLayoutEngine.Create(document, options);
        var spatialIndex = new LocalFlowchartSpatialIndex(layout);
        var overlappingEndpoints = FindOverlappingEndpointMarkers(layout);
        return EnumerateTileRegions(layout, tileSize, overlap)
            .Select(region => RenderTile(layout, region, spatialIndex, theme, document.ImportedBackground,
                overlappingEndpoints)).ToArray();
    }

    internal static IEnumerable<TileRegion> EnumerateTileRegions(LocalFlowchartLayout layout, int tileSize, int overlap)
    {
        ValidateTileOptions(tileSize, overlap);
        var yStarts = TileStarts(layout.Height, tileSize, overlap);
        var xStarts = TileStarts(layout.Width, tileSize, overlap).ToArray();
        foreach (var y in yStarts)
        foreach (var x in xStarts)
            yield return new TileRegion(x, y, Math.Min(tileSize, layout.Width - x), Math.Min(tileSize, layout.Height - y));
    }

    internal static Tile RenderTile(LocalFlowchartLayout layout, TileRegion region,
        LocalFlowchartSpatialIndex? spatialIndex = null, ChartTheme? theme = null, string? importedBackground = null,
        EndpointMarkerOverlapSet? overlappingEndpoints = null)
    {
        spatialIndex ??= new LocalFlowchartSpatialIndex(layout);
        overlappingEndpoints ??= FindOverlappingEndpointMarkers(layout);
        return new Tile(region.X, region.Y, region.Width, region.Height,
            RenderRegion(layout, spatialIndex, region.X, region.Y, region.Width, region.Height, theme,
                showContinuationArrows: true, importedBackground, overlappingEndpoints));
    }

    private static void ValidateTileOptions(int tileSize, int overlap)
    {
        if (tileSize is < 256 or > 4000)
            throw new LocalFlowchartFormatException("Tile size must be between 256 and 4000 pixels so every tile stays within the 16-million-pixel raster limit.");
        if (overlap < 0 || overlap >= tileSize / 2)
            throw new LocalFlowchartFormatException("Tile overlap must be zero or greater and less than half the tile size.");
    }

    private static IEnumerable<int> TileStarts(int length, int tileSize, int overlap)
    {
        var step = tileSize - overlap;
        for (var position = 0; position < length;)
        {
            yield return position;
            if ((long)position + tileSize >= length) yield break;
            position += step;
        }
    }

    private static byte[] RenderRegion(LocalFlowchartLayout layout, LocalFlowchartSpatialIndex spatialIndex,
        int originX, int originY, int width, int height, ChartTheme? theme, bool showContinuationArrows,
        string? importedBackground, EndpointMarkerOverlapSet overlappingEndpoints)
    {
        var overrideImportedColors = theme is not null;
        theme ??= ChartThemeCatalog.Default;
        if (!overrideImportedColors && importedBackground is { Length: 7 } && importedBackground[0] == '#')
            theme = theme with
            {
                Canvas = new ChartColor(
                    Convert.ToByte(importedBackground.Substring(1, 2), 16),
                    Convert.ToByte(importedBackground.Substring(3, 2), 16),
                    Convert.ToByte(importedBackground.Substring(5, 2), 16))
            };
        var edgeCandidates = spatialIndex.EdgesIntersecting(originX, originY, width, height);
        var trackNodeCoverage = layout.Nodes.Count > 0 && edgeCandidates.Any(candidate =>
        {
            var style = layout.Edges[candidate].Edge.ImportedStyle;
            if (StyleStrokeOpacity(style) >= 100
                || !overrideImportedColors
                    && string.Equals(Raster.StyleValue(style, "strokeColor"), "none", StringComparison.OrdinalIgnoreCase))
                return false;
            var endArrow = Raster.StyleValue(style, "endArrow");
            var startArrow = Raster.StyleValue(style, "startArrow");
            return !string.Equals(endArrow, "none", StringComparison.OrdinalIgnoreCase)
                || startArrow is not null && !string.Equals(startArrow, "none", StringComparison.OrdinalIgnoreCase);
        });
        var raster = new Raster(width, height, originX, originY, theme, trackNodeCoverage, overrideImportedColors);
        raster.DrawEdges(layout, edgeCandidates, spatialIndex);
        raster.DrawNodes(layout, spatialIndex.NodesIntersecting(originX, originY, width, height));
        raster.DrawArrowheads(layout, edgeCandidates, showContinuationArrows, spatialIndex, overlappingEndpoints);
        raster.DrawEdgeLabels(layout, edgeCandidates);
        return EncodePng(raster);
    }

    internal static EndpointMarkerOverlapSet FindOverlappingEndpointMarkers(LocalFlowchartLayout layout)
    {
        var nodesById = layout.NodeIndex ?? layout.Nodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal);
        var endpointsByNode = new Dictionary<string, List<(int EdgeIndex, bool AtStart)>>(StringComparer.Ordinal);
        for (var edgeIndex = 0; edgeIndex < layout.Edges.Count; edgeIndex++)
        {
            var edge = layout.Edges[edgeIndex];
            var style = edge.Edge.ImportedStyle;
            if (StyleStrokeOpacity(style) <= 0
                || string.Equals(Raster.StyleValue(style, "strokeColor"), "none", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(Raster.ArrowType(style, "startArrow", "none"), "none", StringComparison.OrdinalIgnoreCase))
                Add(edge.Edge.FromId, (edgeIndex, true));
            if (!string.Equals(Raster.ArrowType(style, "endArrow", "block"), "none", StringComparison.OrdinalIgnoreCase))
                Add(edge.Edge.ToId, (edgeIndex, false));
        }

        var overlappingEndpoints = new HashSet<(int EdgeIndex, bool AtStart)>();
        long comparisons = 0;
        foreach (var group in endpointsByNode)
        {
            var endpoints = group.Value;
            if (endpoints.Count < 2 || !nodesById.TryGetValue(group.Key, out var node)) continue;
            var markers = endpoints.Select(endpoint =>
            {
                var edge = layout.Edges[endpoint.EdgeIndex];
                var hasBounds = LocalFlowchartLayoutEngine.TryGetEndpointMarkerBounds(edge.Route,
                    edge.Edge.ImportedStyle, node, out var bounds, endpoint.AtStart);
                return (HasBounds: hasBounds, Bounds: bounds);
            }).ToArray();
            for (var firstIndex = 0; firstIndex < markers.Length; firstIndex++)
            for (var secondIndex = firstIndex + 1; secondIndex < markers.Length; secondIndex++)
            {
                if (++comparisons > LocalFlowchartLayoutEngine.MaximumCrossingAnalysisSegmentPairs)
                    return new EndpointMarkerOverlapSet(overlappingEndpoints);
                var first = markers[firstIndex];
                var second = markers[secondIndex];
                if (first.HasBounds && second.HasBounds
                    && LocalFlowchartLayoutEngine.EndpointMarkerBoundsOverlap(first.Bounds, second.Bounds))
                {
                    overlappingEndpoints.Add(endpoints[firstIndex]);
                    overlappingEndpoints.Add(endpoints[secondIndex]);
                }
            }
        }
        return new EndpointMarkerOverlapSet(overlappingEndpoints);

        void Add(string nodeId, (int EdgeIndex, bool AtStart) endpoint)
        {
            if (!endpointsByNode.TryGetValue(nodeId, out var endpoints))
                endpointsByNode.Add(nodeId, endpoints = []);
            endpoints.Add(endpoint);
        }
    }

    internal static double StyleStrokeOpacity(string? style)
    {
        var opacity = Raster.StyleOpacity(style);
        var strokeOpacityValue = Raster.StyleValue(style, "strokeOpacity");
        var strokeOpacity = strokeOpacityValue is not null && double.TryParse(strokeOpacityValue,
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var parsedStrokeOpacity)
            ? Math.Clamp(parsedStrokeOpacity, 0, 100) : 100;
        return opacity * strokeOpacity / 100;
    }

    private static byte[] EncodePng(Raster raster)
    {
        var rowLength = checked(raster.Width * 3 + 1);
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        WriteUInt32(header, 0, (uint)raster.Width);
        WriteUInt32(header, 4, (uint)raster.Height);
        header[8] = 8;
        header[9] = 2;
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        WriteChunk(output, "IHDR", header);
        var idat = new PngChunkStream(output, "IDAT");
        using (var zlib = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[rowLength];
            for (var y = 0; y < raster.Height; y++)
            {
                Buffer.BlockCopy(raster.Pixels, y * raster.Width * 3, row, 1, raster.Width * 3);
                zlib.Write(row);
            }
        }
        idat.Complete();
        raster.ReleasePixels();
        WriteChunk(output, "IEND", ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private sealed class PngChunkStream : Stream
    {
        private readonly MemoryStream _output;
        private readonly long _lengthPosition;
        private uint _crc = 0xffffffffu;
        private uint _length;
        private bool _completed;

        internal PngChunkStream(MemoryStream output, string type)
        {
            _output = output;
            _lengthPosition = output.Position;
            output.Write(new byte[4]);
            var typeBytes = Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes);
            foreach (var value in typeBytes) _crc = CrcTable[(_crc ^ value) & 0xff] ^ (_crc >> 8);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !_completed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush() => _output.Flush();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_completed) throw new InvalidOperationException("The PNG chunk is already complete.");
            _length = checked(_length + (uint)buffer.Length);
            _output.Write(buffer);
            foreach (var value in buffer) _crc = CrcTable[(_crc ^ value) & 0xff] ^ (_crc >> 8);
        }

        internal void Complete()
        {
            if (_completed) throw new InvalidOperationException("The PNG chunk is already complete.");
            Span<byte> value = stackalloc byte[4];
            WriteUInt32(value, 0, ~_crc);
            _output.Write(value);
            var finalPosition = _output.Position;
            _output.Position = _lengthPosition;
            WriteUInt32(value, 0, _length);
            _output.Write(value);
            _output.Position = finalPosition;
            _completed = true;
        }
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        WriteUInt32(length, 0, (uint)data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = 0xffffffffu;
        foreach (var value in typeBytes) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        Span<byte> crcBytes = stackalloc byte[4];
        WriteUInt32(crcBytes, 0, ~crc);
        stream.Write(crcBytes);
    }

    private static void WriteUInt32(Span<byte> destination, int offset, uint value)
    {
        destination[offset] = (byte)(value >> 24);
        destination[offset + 1] = (byte)(value >> 16);
        destination[offset + 2] = (byte)(value >> 8);
        destination[offset + 3] = (byte)value;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }

    private sealed class Raster
    {
        private readonly ChartTheme _theme;
        private readonly byte[] Background;
        private readonly byte[] Ink;
        private readonly byte[] EdgeLabelInk;
        private readonly byte[] EdgeInk;
        private byte[] ArrowInk;
        private readonly byte[] Shadow;
        private readonly byte[] EdgeLabelBackground;
        private readonly ulong[]? _nodePixelCoverage;
        private readonly bool _overrideImportedColors;
        private bool _recordNodePixelCoverage;
        private HashSet<int>? _opacityWriteCoverage;
        private IReadOnlyList<LocalFlowchartLayoutPoint>? _opacityArrowRoute;
        private double[]? _opacityArrowDashPattern;
        private LocalFlowchartLayout? _opacityArrowLayout;
        private LocalFlowchartSpatialIndex? _opacityArrowSpatialIndex;
        private int _opacityArrowEdgeIndex;
        private (IReadOnlyList<LocalFlowchartLayoutPoint> Route, int Thickness, double[]? DashPattern)[] _opacityLaterStrokes = [];
        private byte[] _nodeCompositeBuffer = [];
        private double _pixelOpacity = 100;
        private int _arrowStrokeThickness = 3;

        internal Raster(int width, int height, int originX, int originY, ChartTheme theme, bool trackNodeCoverage,
            bool overrideImportedColors)
        {
            _theme = theme;
            _overrideImportedColors = overrideImportedColors;
            Background = theme.Canvas.ToRgb();
            Ink = theme.Text.ToRgb();
            EdgeLabelInk = theme.EdgeLabelText.ToRgb();
            EdgeInk = theme.Connector.ToRgb();
            ArrowInk = EdgeInk;
            Shadow = theme.Shadow.ToRgb();
            EdgeLabelBackground = theme.EdgeLabelBackground.ToRgb();
            Width = width;
            Height = height;
            OriginX = originX;
            OriginY = originY;
            Pixels = new byte[checked(width * height * 3)];
            if (trackNodeCoverage)
                _nodePixelCoverage = new ulong[checked((int)(((long)width * height + 63) / 64))];
            for (var index = 0; index < Pixels.Length; index += 3)
            {
                Pixels[index] = Background[0];
                Pixels[index + 1] = Background[1];
                Pixels[index + 2] = Background[2];
            }
        }

        internal int Width { get; }
        internal int Height { get; }
        private int OriginX { get; }
        private int OriginY { get; }
        internal byte[] Pixels { get; private set; }
        internal void ReleasePixels() => Pixels = Array.Empty<byte>();

        internal void DrawEdges(LocalFlowchartLayout layout, IReadOnlyList<int> candidates,
            LocalFlowchartSpatialIndex spatialIndex)
        {
            // Draw ordinary routes first so a gap at a crossing reveals the route
            // underneath. Jumping routes are then layered in deterministic order.
            foreach (var candidate in candidates.Where(index => StyleValue(layout.Edges[index].Edge.ImportedStyle, "jumpStyle") is null))
            {
                DrawEdge(layout.Edges[candidate], inkOverride: null);
                _opacityWriteCoverage = null;
                _pixelOpacity = 100;
            }
            var jumpAnalysisSkipped = layout.Diagnostics?.Any(diagnostic =>
                diagnostic.Code == "connector-jumps-analysis-limit") == true;
            foreach (var candidate in candidates.Where(index => StyleValue(layout.Edges[index].Edge.ImportedStyle, "jumpStyle") is not null))
            {
                if (jumpAnalysisSkipped) DrawEdge(layout.Edges[candidate], inkOverride: null);
                else DrawJumpingEdge(layout, candidate, spatialIndex);
                _opacityWriteCoverage = null;
                _pixelOpacity = 100;
            }
            _opacityWriteCoverage = null;
            _pixelOpacity = 100;
        }

        private void DrawEdge(LocalFlowchartLayoutEdge routed, byte[]? inkOverride)
        {
            if (StyleStrokeOpacity(routed.Edge.ImportedStyle) <= 0) return;
            var ink = inkOverride ?? StyleColor(routed.Edge.ImportedStyle, "strokeColor", EdgeInk, applyOpacity: false);
            if (ink is null) return;
            _pixelOpacity = StyleStrokeOpacity(routed.Edge.ImportedStyle);
            if (_pixelOpacity < 100) _opacityWriteCoverage = [];
            var thickness = StyleThickness(routed.Edge.ImportedStyle);
            var route = string.Equals(StyleValue(routed.Edge.ImportedStyle, "rounded"), "1", StringComparison.Ordinal)
                ? LocalFlowchartLayoutEngine.RoundRoute(routed.Route) : routed.Route;
            var dashPattern = StyleDashPattern(routed.Edge.ImportedStyle);
            var dashCycle = dashPattern?.Sum() ?? 0;
            var dashPhase = 0d;
            for (var index = 0; index + 1 < route.Count; index++)
            {
                var first = route[index];
                var second = route[index + 1];
                if (dashPattern is null) DrawLine(first.X, first.Y, second.X, second.Y, ink, thickness);
                else
                {
                    DrawDashedLine(first, second, ink, thickness, dashPattern, dashPhase);
                    dashPhase = (dashPhase + Distance(first, second)) % dashCycle;
                }
            }
        }

        private void DrawJumpingEdge(LocalFlowchartLayout layout, int edgeIndex, LocalFlowchartSpatialIndex spatialIndex)
        {
            var edge = layout.Edges[edgeIndex];
            var style = edge.Edge.ImportedStyle;
            var mode = StyleValue(style, "jumpStyle");
            if (mode is null) { DrawEdge(edge, null); return; }
            var ink = StyleColor(style, "strokeColor", EdgeInk, applyOpacity: false);
            if (ink is null || StyleStrokeOpacity(style) <= 0) return;
            _pixelOpacity = StyleStrokeOpacity(style);
            if (_pixelOpacity < 100) _opacityWriteCoverage = [];
            var thickness = StyleThickness(style);
            var dashPattern = StyleDashPattern(style);
            var dashCycle = dashPattern?.Sum() ?? 0;
            var dashPhase = 0d;
            var route = string.Equals(StyleValue(style, "rounded"), "1", StringComparison.Ordinal)
                ? LocalFlowchartLayoutEngine.RoundRoute(edge.Route) : edge.Route;
            var jumpSize = StyleValue(style, "jumpSize") is null ? 6d : Math.Clamp(StyleRealNumber(style, "jumpSize"), 1d, 64d);

            void DrawStyledSegment(LocalFlowchartLayoutPoint start, LocalFlowchartLayoutPoint end)
            {
                if (dashPattern is null) DrawLine(start.X, start.Y, end.X, end.Y, ink, thickness);
                else
                {
                    DrawDashedLine(start, end, ink, thickness, dashPattern, dashPhase);
                    dashPhase = (dashPhase + Distance(start, end)) % dashCycle;
                }
            }

            for (var segment = 0; segment + 1 < route.Count; segment++)
            {
                var first = route[segment];
                var second = route[segment + 1];
                var dx = (double)second.X - first.X;
                var dy = (double)second.Y - first.Y;
                var length = Math.Sqrt(dx * dx + dy * dy);
                if (length <= 0) continue;
                var crossings = new SortedSet<double>();
                foreach (var otherIndex in spatialIndex.EdgesIntersectingBounds(
                    Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
                    Math.Max(first.X, second.X), Math.Max(first.Y, second.Y)))
                {
                    if (otherIndex == edgeIndex) continue;
                    var other = layout.Edges[otherIndex];
                    if (StyleStrokeOpacity(other.Edge.ImportedStyle) <= 0
                        || StyleColor(other.Edge.ImportedStyle, "strokeColor", EdgeInk, applyOpacity: false) is null) continue;
                    // Two gap styles cannot both reveal a route underneath. Keep
                    // the lower-index route continuous and let the later route gap.
                    if (mode == "gap" && otherIndex > edgeIndex
                        && StyleValue(other.Edge.ImportedStyle, "jumpStyle") == "gap") continue;
                    var otherRoute = string.Equals(StyleValue(other.Edge.ImportedStyle, "rounded"), "1", StringComparison.Ordinal)
                        ? LocalFlowchartLayoutEngine.RoundRoute(other.Route) : other.Route;
                    for (var otherSegment = 0; otherSegment + 1 < otherRoute.Count; otherSegment++)
                    {
                        if (!LocalFlowchartLayoutEngine.TryGetSegmentCrossing(first, second,
                                otherRoute[otherSegment], otherRoute[otherSegment + 1], out var crossing)) continue;
                        var distance = (crossing.X - first.X) * (dx / length) + (crossing.Y - first.Y) * (dy / length);
                        if (distance > jumpSize && distance < length - jumpSize) crossings.Add(distance);
                    }
                }

                var intervals = new List<(double Start, double End)>();
                foreach (var crossing in crossings)
                {
                    var start = crossing - jumpSize;
                    var end = crossing + jumpSize;
                    if (intervals.Count > 0 && start <= intervals[^1].End)
                        intervals[^1] = (intervals[^1].Start, Math.Max(intervals[^1].End, end));
                    else intervals.Add((start, end));
                }

                var cursor = 0d;
                foreach (var interval in intervals)
                {
                    var before = Math.Max(cursor, interval.Start);
                    var after = Math.Max(before, Math.Min(length, interval.End));
                    DrawStyledSegment(PointAt(first, second, cursor, 0), PointAt(first, second, before, 0));
                    if (mode == "arc")
                    {
                        var height = Math.Min(6d, (after - before) * 0.4d);
                        var previous = PointAt(first, second, before, 0);
                        for (var step = 1; step <= 8; step++)
                        {
                            var t = step / 8d;
                            var distance = before + (after - before) * t;
                            var offset = -height * Math.Sin(Math.PI * t);
                            var next = PointAt(first, second, distance, offset);
                            DrawStyledSegment(previous, next);
                            previous = next;
                        }
                    }
                    else if (mode is "sharp" or "line")
                    {
                        var height = Math.Min(6d, (after - before) * 0.4d);
                        var bendStart = mode == "sharp" ? 0.5d : 0.25d;
                        var bendEnd = mode == "sharp" ? 0.5d : 0.75d;
                        var firstBend = PointAt(first, second, before + (after - before) * bendStart, -height);
                        DrawStyledSegment(PointAt(first, second, before, 0), firstBend);
                        if (mode == "line")
                        {
                            var secondBend = PointAt(first, second, before + (after - before) * bendEnd, -height);
                            DrawStyledSegment(firstBend, secondBend);
                            firstBend = secondBend;
                        }
                        DrawStyledSegment(firstBend, PointAt(first, second, after, 0));
                    }
                    else
                    {
                        if (dashPattern is not null && after > cursor) dashPhase = (dashPhase + after - cursor) % dashCycle;
                    }
                    cursor = after;
                }
                DrawStyledSegment(PointAt(first, second, cursor, 0), second);
            }
        }

        private void DrawInterpolatedLine(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second,
            double from, double to, byte[] ink, int thickness)
        {
            if (to <= from) return;
            var a = PointAt(first, second, from, 0);
            var b = PointAt(first, second, to, 0);
            DrawLine(a.X, a.Y, b.X, b.Y, ink, thickness);
        }

        private static LocalFlowchartLayoutPoint PointAt(LocalFlowchartLayoutPoint first,
            LocalFlowchartLayoutPoint second, double distance, double normalOffset)
        {
            var dx = (double)second.X - first.X;
            var dy = (double)second.Y - first.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
            return new(Round(first.X + dx * distance / length - dy * normalOffset / length),
                Round(first.Y + dy * distance / length + dx * normalOffset / length));
        }

        private static double Distance(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second)
        {
            var dx = (double)second.X - first.X;
            var dy = (double)second.Y - first.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        internal void DrawEdgeLabels(LocalFlowchartLayout layout, IReadOnlyList<int> candidates)
        {
            foreach (var candidate in candidates)
            {
                var routed = layout.Edges[candidate];
                if (routed.Edge.Label is not null) DrawEdgeLabel(routed);
            }
        }

        internal void DrawArrowheads(LocalFlowchartLayout layout, IReadOnlyList<int> candidates,
            bool showContinuationArrows, LocalFlowchartSpatialIndex spatialIndex,
            EndpointMarkerOverlapSet overlappingEndpoints)
        {
            var remainingCrossingSegmentPairs = MaximumDirectionCueCrossingSegmentPairs;
            var retainedFallbackArrowNodes = new HashSet<(string NodeId, bool AtStart)>();
            foreach (var candidate in candidates)
            {
                var edge = layout.Edges[candidate];
                var route = edge.Route;
                var opacity = StyleStrokeOpacity(edge.Edge.ImportedStyle);
                if (opacity <= 0) continue;
                var edgeInk = StyleColor(edge.Edge.ImportedStyle, "strokeColor", EdgeInk, applyOpacity: false);
                if (edgeInk is null) continue;
                _pixelOpacity = opacity;
                if (_pixelOpacity < 100) _opacityWriteCoverage = [];
                _opacityArrowRoute = opacity < 100
                    ? string.Equals(StyleValue(edge.Edge.ImportedStyle, "rounded"), "1", StringComparison.Ordinal)
                        ? LocalFlowchartLayoutEngine.RoundRoute(edge.Route) : edge.Route
                    : null;
                _opacityArrowDashPattern = opacity < 100 ? StyleDashPattern(edge.Edge.ImportedStyle) : null;
                _opacityArrowLayout = opacity < 100 ? layout : null;
                _opacityArrowSpatialIndex = opacity < 100 ? spatialIndex : null;
                _opacityArrowEdgeIndex = candidate;
                _arrowStrokeThickness = StyleThickness(edge.Edge.ImportedStyle);
                ArrowInk = edgeInk;
                var endArrow = ArrowType(edge.Edge.ImportedStyle, "endArrow", defaultValue: "block");
                var hasEndArrow = !endArrow.Equals("none", StringComparison.OrdinalIgnoreCase);
                var startArrow = ArrowType(edge.Edge.ImportedStyle, "startArrow", defaultValue: "none");
                var hasStartArrow = !startArrow.Equals("none", StringComparison.OrdinalIgnoreCase);
                var directionCueDrawn = false;
                var overlapsAtEndpoint = hasStartArrow && overlappingEndpoints.Endpoints.Contains((candidate, true))
                    || hasEndArrow && overlappingEndpoints.Endpoints.Contains((candidate, false));
                if (hasEndArrow != hasStartArrow)
                {
                    var fillKey = hasStartArrow ? "startFill" : "endFill";
                    var endpointBase = FindArrowBasePoint(route, atStart: hasStartArrow,
                        hasStartArrow
                            ? LocalFlowchartLayoutEngine.ImportedArrowSize(edge.Edge.ImportedStyle, "startSize")
                            : LocalFlowchartLayoutEngine.ImportedArrowSize(edge.Edge.ImportedStyle, "endSize"));
                    var endpointTip = hasStartArrow ? route[0] : route[^1];
                    var shortEndpointArrow = endpointBase is not null
                        && Distance(endpointBase, endpointTip) < 16;
                    var endpointArrowType = hasStartArrow ? startArrow : endArrow;
                    var directionCueArrowType = DirectionCueArrowType(endpointArrowType);
                    var nondirectionalEndpointArrow = !string.Equals(directionCueArrowType, endpointArrowType,
                        StringComparison.OrdinalIgnoreCase);
                    var crossesUnrelatedRoute = !shortEndpointArrow && HasUnrelatedRouteCrossing(candidate, edge,
                        layout, spatialIndex, ref remainingCrossingSegmentPairs);
                    directionCueDrawn = DrawLongRouteDirectionCue(candidate, edge, layout, spatialIndex,
                        reverse: hasStartArrow, arrowType: directionCueArrowType,
                        filled: ArrowFill(edge.Edge.ImportedStyle, fillKey, defaultValue: true),
                        forceCue: shortEndpointArrow || crossesUnrelatedRoute || overlapsAtEndpoint
                            || nondirectionalEndpointArrow);
                }
                var suppressEndArrow = hasEndArrow && !hasStartArrow
                    && overlappingEndpoints.Endpoints.Contains((candidate, false))
                    && string.Equals(DirectionCueArrowType(endArrow), endArrow, StringComparison.OrdinalIgnoreCase)
                    && (directionCueDrawn || !retainedFallbackArrowNodes.Add((edge.Edge.ToId, false)));
                var suppressStartArrow = hasStartArrow && !hasEndArrow
                    && overlappingEndpoints.Endpoints.Contains((candidate, true))
                    && string.Equals(DirectionCueArrowType(startArrow), startArrow, StringComparison.OrdinalIgnoreCase)
                    && (directionCueDrawn || !retainedFallbackArrowNodes.Add((edge.Edge.FromId, true)));
                var endArrowLength = LocalFlowchartLayoutEngine.ImportedArrowSize(edge.Edge.ImportedStyle, "endSize");
                var endArrowHalfWidth = endArrowLength * (18d / 26d);
                var endFillInk = StyleColor(edge.Edge.ImportedStyle, "endFillColor", edgeInk, applyOpacity: false) ?? edgeInk;
                var endStrokeInk = StyleColor(edge.Edge.ImportedStyle, "endStrokeColor", edgeInk, applyOpacity: false) ?? edgeInk;
                if (hasEndArrow)
                {
                    var before = FindArrowBasePoint(route, atStart: false, endArrowLength);
                    if (!suppressEndArrow && before is not null && (!showContinuationArrows || Contains(route[^1])))
                        DrawArrow(before, route[^1], endArrowLength, endArrowHalfWidth, endArrow,
                            filled: ArrowFill(edge.Edge.ImportedStyle, "endFill", defaultValue: true),
                            fillInk: endFillInk, strokeInk: endStrokeInk);
                    if (showContinuationArrows)
                        DrawContinuationArrow(route, arrowType: endArrow,
                            filled: ArrowFill(edge.Edge.ImportedStyle, "endFill", defaultValue: true),
                            markerSize: StyleValue(edge.Edge.ImportedStyle, "endSize") is null ? 22 : endArrowLength,
                            fillInk: endFillInk, strokeInk: endStrokeInk);
                }
                var startArrowLength = LocalFlowchartLayoutEngine.ImportedArrowSize(edge.Edge.ImportedStyle, "startSize");
                var startArrowHalfWidth = startArrowLength * (18d / 26d);
                var startFillInk = StyleColor(edge.Edge.ImportedStyle, "startFillColor", edgeInk, applyOpacity: false) ?? edgeInk;
                var startStrokeInk = StyleColor(edge.Edge.ImportedStyle, "startStrokeColor", edgeInk, applyOpacity: false) ?? edgeInk;
                if (hasStartArrow)
                {
                    var after = FindArrowBasePoint(route, atStart: true, startArrowLength);
                    if (!suppressStartArrow && after is not null) DrawArrow(after, route[0], startArrowLength, startArrowHalfWidth, startArrow,
                        filled: ArrowFill(edge.Edge.ImportedStyle, "startFill", defaultValue: true),
                        fillInk: startFillInk, strokeInk: startStrokeInk);
                    if (showContinuationArrows)
                        DrawContinuationArrow(route, reverse: true, arrowType: startArrow,
                            filled: ArrowFill(edge.Edge.ImportedStyle, "startFill", defaultValue: true),
                            markerSize: StyleValue(edge.Edge.ImportedStyle, "startSize") is null ? 22 : startArrowLength,
                            fillInk: startFillInk, strokeInk: startStrokeInk);
                }
                _opacityWriteCoverage = null;
                _opacityArrowRoute = null;
                _opacityArrowDashPattern = null;
                _opacityArrowLayout = null;
                _opacityArrowSpatialIndex = null;
                _pixelOpacity = 100;
            }
        }

        private bool DrawLongRouteDirectionCue(int edgeIndex, LocalFlowchartLayoutEdge edge,
            LocalFlowchartLayout layout, LocalFlowchartSpatialIndex spatialIndex, bool reverse, string arrowType, bool filled,
            bool forceCue = false)
        {
            // A single endpoint arrow can be hard to follow on long orthogonal
            // connectors. Put a smaller cue on the longest straight segment
            // clear of both the label and nearby node shapes.
            var route = edge.Route;
            var totalLength = 0d;
            for (var index = 0; index + 1 < route.Count; index++)
            {
                var dx = (double)route[index + 1].X - route[index].X;
                var dy = (double)route[index + 1].Y - route[index].Y;
                var length = Math.Sqrt(dx * dx + dy * dy);
                totalLength += length;
            }

            if (totalLength < 96 && !forceCue) return false;
            if (string.Equals(StyleValue(edge.Edge.ImportedStyle, "rounded"), "1", StringComparison.Ordinal))
                route = LocalFlowchartLayoutEngine.RoundRoute(route);
            route = MergeCollinearCueSegments(route);
            static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
            var labelLeft = (long)edge.LabelX - edge.LabelWidth / 2;
            var labelRight = (long)edge.LabelX + (edge.LabelWidth + 1) / 2;
            var labelTop = (long)edge.LabelY - edge.LabelHeight / 2;
            var labelBottom = (long)edge.LabelY + (edge.LabelHeight + 1) / 2;
            LocalFlowchartLayoutPoint? bestStart = null;
            LocalFlowchartLayoutPoint? bestEnd = null;
            LocalFlowchartLayoutPoint? bestMarker = null;
            // The cue itself is 16 pixels long, so shorter clear segments can
            // still carry a useful marker on routes made of many small bends.
            var bestLength = 18d;
            for (var index = 0; index + 1 < route.Count; index++)
            {
                var start = route[index];
                var end = route[index + 1];
                var dx = (double)end.X - start.X;
                var dy = (double)end.Y - start.Y;
                var length = Math.Sqrt(dx * dx + dy * dy);
                if (length <= bestLength) continue;
                var marker = new LocalFlowchartLayoutPoint(
                    Pixel(((double)start.X + end.X) / 2),
                    Pixel(((double)start.Y + end.Y) / 2));
                var cueUnitX = Math.Abs(dx / length);
                var cueUnitY = Math.Abs(dy / length);
                var strokeExpansion = (_arrowStrokeThickness + 1) / 2;
                var cueHalfWidth = (int)Math.Ceiling(16 * cueUnitX + 10 * cueUnitY + strokeExpansion);
                var cueHalfHeight = (int)Math.Ceiling(16 * cueUnitY + 10 * cueUnitX + strokeExpansion);
                if ((long)marker.X - cueHalfWidth < OriginX || (long)marker.X + cueHalfWidth >= (long)OriginX + Width
                    || (long)marker.Y - cueHalfHeight < OriginY || (long)marker.Y + cueHalfHeight >= (long)OriginY + Height)
                    continue;
                if (edge.Edge.Label is not null
                    && marker.X + cueHalfWidth >= labelLeft && marker.X - cueHalfWidth <= labelRight
                    && marker.Y + cueHalfHeight >= labelTop && marker.Y - cueHalfHeight <= labelBottom)
                    continue;
                var cueLeft = marker.X - cueHalfWidth;
                var cueTop = marker.Y - cueHalfHeight;
                var cueWidth = cueHalfWidth * 2;
                var cueHeight = cueHalfHeight * 2;
                var cueDirection = reverse ? -1d : 1d;
                var candidateUnitX = dx / length * cueDirection;
                var candidateUnitY = dy / length * cueDirection;
                var cueStart = new LocalFlowchartLayoutPoint(
                    Pixel(marker.X - candidateUnitX * 16), Pixel(marker.Y - candidateUnitY * 16));
                if (spatialIndex.NodesIntersecting(cueLeft, cueTop, cueWidth, cueHeight).Any(nodeIndex =>
                    {
                        var node = layout.Nodes[nodeIndex];
                        return LocalFlowchartLayoutEngine.ArrowheadIntersectsNodeShape(
                            cueStart, marker, node, 10 + strokeExpansion);
                    }))
                    continue;

                if (IntersectsUnrelatedConnector(edgeIndex, cueLeft, cueTop, cueWidth, cueHeight,
                        layout, spatialIndex))
                    continue;

                bestStart = start;
                bestEnd = end;
                bestMarker = marker;
                bestLength = length;
            }
            if (bestStart is null || bestEnd is null || bestMarker is null) return false;

            var unitX = ((double)bestEnd.X - bestStart.X) * (reverse ? -1 : 1);
            var unitY = ((double)bestEnd.Y - bestStart.Y) * (reverse ? -1 : 1);
            var behind = new LocalFlowchartLayoutPoint(
                Pixel(bestMarker.X - unitX / bestLength * 16), Pixel(bestMarker.Y - unitY / bestLength * 16));
            DrawArrow(behind, bestMarker, arrowLength: 16, arrowHalfWidth: 10, arrowType: arrowType, filled: filled);
            return true;
        }

        private static IReadOnlyList<LocalFlowchartLayoutPoint> MergeCollinearCueSegments(
            IReadOnlyList<LocalFlowchartLayoutPoint> route)
        {
            if (route.Count < 3) return route;
            var simplified = new List<LocalFlowchartLayoutPoint>(route.Count) { route[0] };
            for (var index = 1; index < route.Count; index++)
            {
                var point = route[index];
                if (point == simplified[^1]) continue;
                while (simplified.Count >= 2)
                {
                    var first = simplified[^2];
                    var middle = simplified[^1];
                    var firstX = (decimal)middle.X - first.X;
                    var firstY = (decimal)middle.Y - first.Y;
                    var secondX = (decimal)point.X - middle.X;
                    var secondY = (decimal)point.Y - middle.Y;
                    if (firstX * secondY - firstY * secondX != 0
                        || firstX * secondX + firstY * secondY <= 0) break;
                    simplified.RemoveAt(simplified.Count - 1);
                }
                simplified.Add(point);
            }
            return simplified;
        }

        private static string DirectionCueArrowType(string endpointArrowType) => endpointArrowType.ToLowerInvariant() switch
        {
            "oval" or "circle" or "halfcircle" or "circleplus" or "cross" or "box"
                or "dash" or "basedash" or "erone" or "ermany" or "manyoptional"
                or "erzerotomany" or "erzerotoone" or "ermandone" or "eronetomany" => "block",
            _ => endpointArrowType
        };

        private static bool HasUnrelatedRouteCrossing(int edgeIndex, LocalFlowchartLayoutEdge edge,
            LocalFlowchartLayout layout, LocalFlowchartSpatialIndex spatialIndex, ref long remainingSegmentPairs)
        {
            if (remainingSegmentPairs == 0) return false;
            var routeLength = 0d;
            for (var index = 0; index + 1 < edge.Route.Count; index++)
                routeLength += Distance(edge.Route[index], edge.Route[index + 1]);
            if (routeLength >= 160) return false;

            var bounds = spatialIndex.EdgeRouteBounds(edgeIndex);
            foreach (var otherIndex in spatialIndex.EdgesIntersectingBounds(
                bounds.Left, bounds.Top, bounds.Right, bounds.Bottom))
            {
                if (otherIndex == edgeIndex) continue;
                var other = layout.Edges[otherIndex];
                var sharesTerminal = edge.Edge.FromId == other.Edge.FromId || edge.Edge.FromId == other.Edge.ToId
                    || edge.Edge.ToId == other.Edge.FromId || edge.Edge.ToId == other.Edge.ToId;
                if (!sharesTerminal && LocalFlowchartLayoutEngine.RoutesCrossWithinBudget(
                        edge.Route, other.Route, ref remainingSegmentPairs)) return true;
                if (remainingSegmentPairs == 0) return false;
            }
            return false;
        }

        private bool IntersectsUnrelatedConnector(int edgeIndex, int cueLeft, int cueTop, int cueWidth, int cueHeight,
            LocalFlowchartLayout layout, LocalFlowchartSpatialIndex spatialIndex)
        {
            var cueRight = (long)cueLeft + cueWidth;
            var cueBottom = (long)cueTop + cueHeight;
            var maximumStrokeRadius = (LocalFlowchartLayoutEngine.MaximumImportedConnectorStrokeWidth + 1) / 2;
            foreach (var otherIndex in spatialIndex.EdgesIntersectingBounds(
                         (long)cueLeft - maximumStrokeRadius, (long)cueTop - maximumStrokeRadius,
                         cueRight + maximumStrokeRadius, cueBottom + maximumStrokeRadius))
            {
                if (otherIndex == edgeIndex) continue;
                var other = layout.Edges[otherIndex];
                var style = other.Edge.ImportedStyle;
                if (StyleStrokeOpacity(style) <= 0 || StyleColor(style, "strokeColor", EdgeInk, applyOpacity: false) is null)
                    continue;
                var strokeRadius = (StyleThickness(style) + 1) / 2;
                var route = other.Route;
                for (var segmentIndex = 0; segmentIndex + 1 < route.Count; segmentIndex++)
                {
                    var first = route[segmentIndex];
                    var second = route[segmentIndex + 1];
                    if (Math.Min(first.X, second.X) - (long)strokeRadius <= cueRight
                        && Math.Max(first.X, second.X) + (long)strokeRadius >= cueLeft
                        && Math.Min(first.Y, second.Y) - (long)strokeRadius <= cueBottom
                        && Math.Max(first.Y, second.Y) + (long)strokeRadius >= cueTop)
                        return true;
                }
            }
            return false;
        }

        private void DrawContinuationArrow(IReadOnlyList<LocalFlowchartLayoutPoint> route, bool reverse = false,
            string arrowType = "block", bool filled = true, double markerSize = 22,
            byte[]? fillInk = null, byte[]? strokeInk = null)
        {
            if (route.Count < 2) return;
            var left = (long)OriginX;
            var top = (long)OriginY;
            var right = left + Width - 1;
            var bottom = top + Height - 1;
            for (var offset = 0; offset + 1 < route.Count; offset++)
            {
                var index = reverse ? route.Count - offset - 2 : offset;
                var first = reverse ? route[index + 1] : route[index];
                var second = reverse ? route[index] : route[index + 1];
                var hasFollowingPoint = offset + 2 < route.Count;
                var followingPointOutside = hasFollowingPoint
                    && !Contains(reverse ? route[index - 1] : route[index + 2]);
                var endsOnTileBoundary = second.X == left || second.X == right
                    || second.Y == top || second.Y == bottom;
                var exitsTile = !Contains(second)
                    || endsOnTileBoundary && followingPointOutside;
                if (!exitsTile) continue;
                if (!TryClipSegment(first, second, left + 1, top + 1, right - 1, bottom - 1,
                        out var clippedStart, out var clippedEnd)) continue;
                var deltaX = (double)clippedEnd.X - clippedStart.X;
                var deltaY = (double)clippedEnd.Y - clippedStart.Y;
                var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
                if (length < 12) continue;

                // Keep a small inset at the viewport edge and scale the glyph
                // down when only a short connector fragment is visible.
                var arrowLength = Math.Min(markerSize, length - 4);
                var tipOffset = length - 4;
                var beforeOffset = tipOffset - arrowLength;
                static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
                var before = new LocalFlowchartLayoutPoint(
                    Pixel(clippedStart.X + deltaX * beforeOffset / length),
                    Pixel(clippedStart.Y + deltaY * beforeOffset / length));
                var tip = new LocalFlowchartLayoutPoint(
                    Pixel(clippedStart.X + deltaX * tipOffset / length),
                    Pixel(clippedStart.Y + deltaY * tipOffset / length));
                DrawArrow(before, tip, arrowLength, Math.Min(arrowLength * (18d / 26d), arrowLength * 2 / 3),
                    arrowType, filled, fillInk, strokeInk);
            }
        }

        private bool Contains(LocalFlowchartLayoutPoint point) => point.X >= OriginX && point.X < OriginX + Width
            && point.Y >= OriginY && point.Y < OriginY + Height;

        private static bool TryClipSegment(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second,
            long left, long top, long right, long bottom, out LocalFlowchartLayoutPoint clippedStart,
            out LocalFlowchartLayoutPoint clippedEnd)
        {
            var deltaX = (double)second.X - first.X;
            var deltaY = (double)second.Y - first.Y;
            var enter = 0d;
            var exit = 1d;
            if (!ClipLine(-deltaX, first.X - left, ref enter, ref exit)
                || !ClipLine(deltaX, right - first.X, ref enter, ref exit)
                || !ClipLine(-deltaY, first.Y - top, ref enter, ref exit)
                || !ClipLine(deltaY, bottom - first.Y, ref enter, ref exit))
            {
                clippedStart = clippedEnd = null!;
                return false;
            }
            static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
            clippedStart = new LocalFlowchartLayoutPoint(Pixel(first.X + enter * deltaX), Pixel(first.Y + enter * deltaY));
            clippedEnd = new LocalFlowchartLayoutPoint(Pixel(first.X + exit * deltaX), Pixel(first.Y + exit * deltaY));
            return true;
        }

        internal static string ArrowType(string? style, string key, string defaultValue)
        {
            return StyleValue(style, key) ?? defaultValue;
        }

        private static bool ArrowFill(string? style, string key, bool defaultValue)
        {
            var value = StyleValue(style, key);
            return value is null ? defaultValue : !value.Equals("0", StringComparison.Ordinal);
        }

        internal static string? StyleValue(string? style, string key)
        {
            if (style is null) return null;
            var remaining = style.AsSpan();
            while (!remaining.IsEmpty)
            {
                var separator = remaining.IndexOf(';');
                var declaration = separator < 0 ? remaining : remaining[..separator];
                remaining = separator < 0 ? default : remaining[(separator + 1)..];
                if (declaration.IsEmpty) continue;
                var assignment = declaration.IndexOf('=');
                var styleKey = assignment < 0 ? declaration : declaration[..assignment];
                if (styleKey.SequenceEqual(key))
                    return (assignment < 0 ? ReadOnlySpan<char>.Empty : declaration[(assignment + 1)..]).ToString();
            }
            return null;
        }

        private byte[]? StyleColor(string? style, string key, byte[] fallback, bool applyOpacity = true)
        {
            var importedValue = StyleValue(style, key);
            if (importedValue?.Equals("none", StringComparison.OrdinalIgnoreCase) == true) return null;
            var value = _overrideImportedColors ? null : importedValue;
            byte[] color;
            if (value is null || value.Equals("default", StringComparison.OrdinalIgnoreCase)) color = fallback;
            else if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
            else if (value.Length == 7 && value[0] == '#')
                color = [byte.Parse(value.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture),
                    byte.Parse(value.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture),
                    byte.Parse(value.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture)];
            else color = fallback;

            if (!applyOpacity) return color;
            var opacity = StyleOpacity(style);
            if (opacity >= 100) return color;
            return [Blend(color[0], Background[0], opacity), Blend(color[1], Background[1], opacity),
                Blend(color[2], Background[2], opacity)];

            static byte Blend(byte ink, byte background, double opacity) =>
                (byte)Math.Round((ink * opacity + background * (100 - opacity)) / 100, MidpointRounding.AwayFromZero);
        }

        internal static double StyleOpacity(string? style)
        {
            var opacityValue = StyleValue(style, "opacity");
            return opacityValue is not null && double.TryParse(opacityValue,
                    System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var opacity)
                ? Math.Clamp(opacity, 0, 100) : 100;
        }

        private static double[]? StyleDashPattern(string? style)
        {
            if (!string.Equals(StyleValue(style, "dashed"), "1", StringComparison.Ordinal)) return null;
            var value = StyleValue(style, "dashPattern");
            if (value is null) return [8, 4];
            var pattern = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(item => double.TryParse(item, System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture, out var length) ? Math.Max(1, length) : 1)
                .ToArray();
            if (pattern.Length == 0) return [8, 4];
            return pattern.Length % 2 == 0 ? pattern : [.. pattern, .. pattern];
        }

        private void DrawDashedLine(LocalFlowchartLayoutPoint first, LocalFlowchartLayoutPoint second,
            byte[] color, int thickness, IReadOnlyList<double> pattern, double initialPhase)
        {
            if (!TryClipSegment(first, second, OriginX, OriginY, (long)OriginX + Width - 1,
                    (long)OriginY + Height - 1, out var clippedStart, out var clippedEnd)) return;
            var deltaX = (double)clippedEnd.X - clippedStart.X;
            var deltaY = (double)clippedEnd.Y - clippedStart.Y;
            var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (length <= 0) return;
            var clippedDeltaX = (double)clippedStart.X - first.X;
            var clippedDeltaY = (double)clippedStart.Y - first.Y;
            var cycle = pattern.Sum();
            var phase = (initialPhase + Math.Sqrt(clippedDeltaX * clippedDeltaX + clippedDeltaY * clippedDeltaY)) % cycle;
            var patternIndex = 0;
            while (phase >= pattern[patternIndex])
            {
                phase -= pattern[patternIndex];
                patternIndex = (patternIndex + 1) % pattern.Count;
            }
            if (phase < 0.000001 && patternIndex % 2 == 1)
                DrawLine(clippedStart.X, clippedStart.Y, clippedStart.X, clippedStart.Y, color, thickness);
            var offset = 0d;
            while (offset < length)
            {
                var segmentLength = pattern[patternIndex] - phase;
                var next = Math.Min(length, offset + segmentLength);
                if (patternIndex % 2 == 0)
                {
                    static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
                    DrawLine(Pixel(clippedStart.X + deltaX * offset / length),
                        Pixel(clippedStart.Y + deltaY * offset / length),
                        Pixel(clippedStart.X + deltaX * next / length),
                        Pixel(clippedStart.Y + deltaY * next / length), color, thickness);
                }
                offset = next;
                patternIndex = (patternIndex + 1) % pattern.Count;
                phase = 0;
            }
        }

        private static int StyleThickness(string? style)
        {
            var value = StyleValue(style, "strokeWidth");
            if (value is null || !double.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var width)) return 3;
            return (int)Math.Clamp(Math.Round(width, MidpointRounding.AwayFromZero), 1,
                LocalFlowchartLayoutEngine.MaximumImportedConnectorStrokeWidth);
        }

        private static int StyleNumber(string? style, string key)
        {
            var value = StyleValue(style, key);
            if (value is null || !double.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var number)) return 0;
            return (int)Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), 0, int.MaxValue);
        }

        private static double StyleRealNumber(string? style, string key)
        {
            var value = StyleValue(style, key);
            return value is not null && double.TryParse(value, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        private static LocalFlowchartLayoutPoint? FindNextDistinctPoint(IReadOnlyList<LocalFlowchartLayoutPoint> route)
        {
            if (route.Count < 2) return null;
            var start = route[0];
            for (var index = 1; index < route.Count; index++)
                if (route[index] != start) return route[index];
            return null;
        }

        internal void DrawNodes(LocalFlowchartLayout layout, IReadOnlyList<int> candidates)
        {
            _recordNodePixelCoverage = _nodePixelCoverage is not null;
            foreach (var candidate in candidates)
            {
                var node = layout.Nodes[candidate];
                var colors = _theme.Shape(node.Node.Shape);
                var importedStyle = node.Node.ImportedStyle;
                var opacity = StyleOpacity(importedStyle);
                var compositeRegion = opacity < 100 ? NodeCompositeRegion(node) : default;
                var compositeLength = compositeRegion.Width > 0 && compositeRegion.Height > 0
                    ? CaptureNodeUnderlay(compositeRegion) : 0;
                _pixelOpacity = 100;
                var fill = StyleColor(importedStyle, "fillColor", colors.Fill.ToRgb(), applyOpacity: false);
                var border = StyleColor(importedStyle, "strokeColor", colors.Stroke.ToRgb(), applyOpacity: false) ?? fill;
                var borderThickness = LocalFlowchartLayoutEngine.ImportedNodeStrokeThickness(importedStyle);
                var textColor = StyleColor(importedStyle, "fontColor", Ink, applyOpacity: false) ?? Ink;
                var shadowValue = StyleValue(importedStyle, "shadow");
                var drawShadow = importedStyle is null || shadowValue == "1";
                var roundedValue = StyleValue(importedStyle, "rounded");
                var rounded = importedStyle is null || roundedValue == "1";
                switch (node.Node.Shape)
                {
                    case LocalFlowchartNodeShape.Start:
                    case LocalFlowchartNodeShape.End:
                        if (drawShadow) FillEllipse(node.X + 2, node.Y + 6, node.Width, node.Height, Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawEllipse(node.X, node.Y, node.Width, node.Height, border, borderThickness);
                            else FillEllipse(node.X, node.Y, node.Width, node.Height, border);
                        }
                        if (fill is not null) FillEllipse(node.X + borderThickness, node.Y + borderThickness,
                            node.Width - borderThickness * 2, node.Height - borderThickness * 2, fill);
                        break;
                    case LocalFlowchartNodeShape.Decision:
                        var diamond = new[] { (node.X + node.Width / 2, node.Y), (node.X + node.Width, node.Y + node.Height / 2),
                            (node.X + node.Width / 2, node.Y + node.Height), (node.X, node.Y + node.Height / 2) };
                        if (drawShadow) FillPolygon(diamond.Select(point => (point.Item1 + 2, point.Item2 + 6)).ToArray(), Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawPolygon(diamond, border, borderThickness);
                            else FillPolygon(diamond, border);
                        }
                        var diamondInsetX = Math.Min(borderThickness + 1, node.Width / 2);
                        var diamondInsetY = Math.Min(borderThickness, node.Height / 2);
                        if (fill is not null)
                            FillPolygon([(node.X + node.Width / 2, node.Y + diamondInsetY),
                                (node.X + node.Width - diamondInsetX, node.Y + node.Height / 2),
                                (node.X + node.Width / 2, node.Y + node.Height - diamondInsetY),
                                (node.X + diamondInsetX, node.Y + node.Height / 2)], fill);
                        break;
                    case LocalFlowchartNodeShape.InputOutput:
                        var outerSlant = Math.Min(20, node.Width / 2);
                        var dataShape = new[] { (node.X + outerSlant, node.Y), (node.X + node.Width, node.Y),
                            (node.X + node.Width - outerSlant, node.Y + node.Height), (node.X, node.Y + node.Height) };
                        if (drawShadow) FillPolygon(dataShape.Select(point => (point.Item1 + 2, point.Item2 + 6)).ToArray(), Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawPolygon(dataShape, border, borderThickness);
                            else FillPolygon(dataShape, border);
                        }
                        var innerInsetX = Math.Min(borderThickness + 1, node.Width / 2);
                        var innerInsetY = Math.Min(borderThickness, node.Height / 2);
                        var innerWidth = node.Width - innerInsetX * 2;
                        var innerSlant = Math.Min(20, innerWidth / 2);
                        if (fill is not null)
                            FillPolygon([(node.X + innerInsetX + innerSlant, node.Y + innerInsetY),
                                (node.X + node.Width - innerInsetX, node.Y + innerInsetY),
                                (node.X + node.Width - innerInsetX - innerSlant, node.Y + node.Height - innerInsetY),
                                (node.X + innerInsetX, node.Y + node.Height - innerInsetY)], fill);
                        break;
                    case LocalFlowchartNodeShape.Hexagon:
                        var hexagon = HexagonPoints(node.X, node.Y, node.Width, node.Height, inset: 0);
                        if (drawShadow)
                            FillPolygon(HexagonPoints(node.X + 2, node.Y + 6, node.Width, node.Height, inset: 0), Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawPolygon(hexagon, border, borderThickness);
                            else FillPolygon(hexagon, border);
                        }
                        if (fill is not null) FillPolygon(HexagonPoints(node.X, node.Y, node.Width, node.Height,
                            inset: borderThickness + 1), fill);
                        break;
                    case LocalFlowchartNodeShape.Triangle:
                        if (drawShadow)
                            FillPolygon(TrianglePoints(node.X + 2, node.Y + 6, node.Width, node.Height, inset: 0), Shadow);
                        if (border is not null)
                        {
                            var triangle = TrianglePoints(node.X, node.Y, node.Width, node.Height, inset: 0);
                            if (fill is null) DrawPolygon(triangle, border, borderThickness);
                            else FillPolygon(triangle, border);
                        }
                        if (fill is not null) FillPolygon(TrianglePoints(node.X, node.Y, node.Width, node.Height,
                            inset: borderThickness + 1), fill);
                        break;
                    case LocalFlowchartNodeShape.Trapezoid:
                        var trapezoidSlant = Math.Min(20, node.Width / 4);
                        var trapezoid = new[]
                        {
                            (node.X + trapezoidSlant, node.Y), (node.X + node.Width - trapezoidSlant, node.Y),
                            (node.X + node.Width, node.Y + node.Height), (node.X, node.Y + node.Height)
                        };
                        if (drawShadow)
                            FillPolygon(trapezoid.Select(point => (point.Item1 + 2, point.Item2 + 6)).ToArray(), Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawPolygon(trapezoid, border, borderThickness);
                            else FillPolygon(trapezoid, border);
                        }
                        var trapezoidInsetX = Math.Min(borderThickness + 1, node.Width / 2);
                        var trapezoidInsetY = Math.Min(borderThickness, node.Height / 2);
                        var trapezoidInnerWidth = node.Width - trapezoidInsetX * 2;
                        var trapezoidInnerSlant = Math.Min(20, trapezoidInnerWidth / 4);
                        if (fill is not null)
                            FillPolygon([
                                (node.X + trapezoidInsetX + trapezoidInnerSlant, node.Y + trapezoidInsetY),
                                (node.X + node.Width - trapezoidInsetX - trapezoidInnerSlant, node.Y + trapezoidInsetY),
                                (node.X + node.Width - trapezoidInsetX, node.Y + node.Height - trapezoidInsetY),
                                (node.X + trapezoidInsetX, node.Y + node.Height - trapezoidInsetY)
                            ], fill);
                        break;
                    case LocalFlowchartNodeShape.Person:
                        var personRadius = Math.Min(16, (Math.Min(node.Width, node.Height) - 1) / 2);
                        if (drawShadow) FillRoundedRectangle(node.X + 2, node.Y + 6, node.Width, node.Height, personRadius, Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawRoundedRectangleOutline(node.X, node.Y, node.Width, node.Height, personRadius, border, borderThickness);
                            else FillRoundedRectangle(node.X, node.Y, node.Width, node.Height, personRadius, border);
                        }
                        var personInnerWidth = Math.Max(0, node.Width - borderThickness * 2);
                        var personInnerHeight = Math.Max(0, node.Height - borderThickness * 2);
                        if (fill is not null && personInnerWidth > 0 && personInnerHeight > 0)
                        {
                            var personInnerRadius = Math.Min(Math.Max(0, personRadius - borderThickness),
                                (Math.Min(personInnerWidth, personInnerHeight) - 1) / 2);
                            FillRoundedRectangle(node.X + borderThickness, node.Y + borderThickness, personInnerWidth, personInnerHeight,
                                personInnerRadius, fill);
                            if (border is not null)
                                FillRectangle(node.X + borderThickness, node.Y + borderThickness,
                                    Math.Min(borderThickness * 4, personInnerWidth),
                                    personInnerHeight, border);
                        }
                        break;
                    case LocalFlowchartNodeShape.Cloud:
                        if (drawShadow) DrawCloud(node.X + 2, node.Y + 6, node.Width, node.Height, Shadow, outline: false);
                        if (border is not null)
                        {
                            if (fill is null)
                                DrawCloudOutline(node.X, node.Y, node.Width, node.Height, border, borderThickness);
                            else DrawCloud(node.X, node.Y, node.Width, node.Height, border, outline: false);
                        }
                        if (fill is not null) DrawCloud(node.X + borderThickness, node.Y + borderThickness,
                            node.Width - borderThickness * 2, node.Height - borderThickness * 2, fill, outline: false);
                        break;
                    default:
                        var arcSizeValue = StyleValue(importedStyle, "arcSize");
                        var absoluteArcSize = StyleValue(importedStyle, "absoluteArcSize") == "1";
                        var importedArcSize = arcSizeValue is null
                            ? 15d
                            : double.TryParse(arcSizeValue, System.Globalization.NumberStyles.AllowDecimalPoint,
                                System.Globalization.CultureInfo.InvariantCulture, out var parsedArcSize)
                                ? Math.Clamp(parsedArcSize, 0d, absoluteArcSize
                                    ? LocalFlowchartLayoutEngine.MaximumLogicalDimension : 50d) : 0d;
                        var cornerRadius = rounded
                            ? importedStyle is null
                                ? 14
                                : (int)Math.Round(absoluteArcSize ? importedArcSize / 2d
                                    : Math.Min(node.Width, node.Height) * importedArcSize / 100d)
                            : 0;
                        cornerRadius = Math.Min(cornerRadius, (Math.Min(node.Width, node.Height) - 1) / 2);
                        if (drawShadow) FillRoundedRectangle(node.X + 2, node.Y + 6, node.Width, node.Height, cornerRadius, Shadow);
                        if (border is not null)
                        {
                            if (fill is null) DrawRoundedRectangleOutline(node.X, node.Y, node.Width, node.Height,
                                cornerRadius, border, borderThickness);
                            else FillRoundedRectangle(node.X, node.Y, node.Width, node.Height, cornerRadius, border);
                        }
                        var innerRectangleWidth = Math.Max(0, node.Width - borderThickness * 2);
                        var innerRectangleHeight = Math.Max(0, node.Height - borderThickness * 2);
                        if (fill is not null && innerRectangleWidth > 0 && innerRectangleHeight > 0)
                        {
                            var innerCornerRadius = Math.Min(Math.Max(0, cornerRadius - borderThickness),
                                (Math.Min(innerRectangleWidth, innerRectangleHeight) - 1) / 2);
                            FillRoundedRectangle(node.X + borderThickness, node.Y + borderThickness,
                                innerRectangleWidth, innerRectangleHeight,
                                innerCornerRadius, fill);
                        }
                        break;
                }

                var textHeight = node.LabelLines.Count * 20;
                var textStyle = StyleNumber(importedStyle, "fontStyle");
                var textInset = node.Node.ImportedGeometry is not null ? borderThickness : 0;
                var spacing = Math.Clamp(StyleNumber(importedStyle, "spacing"), 0, Math.Max(node.Width, node.Height))
                    + textInset;
                var horizontalSpacing = spacing;
                var verticalSpacing = spacing;
                if (node.Node.Shape == LocalFlowchartNodeShape.Cloud && fill is not null)
                {
                    horizontalSpacing += 10;
                    verticalSpacing += 6;
                }
                var textAlignment = StyleValue(importedStyle, "align") ?? "center";
                var verticalAlignment = StyleValue(importedStyle, "verticalAlign") ?? "middle";
                var textY = verticalAlignment switch
                {
                    "top" => node.Y + verticalSpacing,
                    "bottom" => node.Y + node.Height - textHeight - verticalSpacing,
                    _ => node.Y + (node.Height - textHeight) / 2
                };
                if (node.Node.Shape == LocalFlowchartNodeShape.Cloud)
                {
                    if (verticalAlignment == "middle") textY += 12;
                    var labelWidth = node.LabelLines.Max(line => RenderedTextWidth(line, textStyle));
                    var labelX = textAlignment switch
                    {
                        "left" => node.X + horizontalSpacing,
                        "right" => node.X + node.Width - labelWidth - horizontalSpacing,
                        _ => node.X + (node.Width - labelWidth) / 2
                    };
                    if (fill is not null)
                        FillRoundedRectangle(labelX - 10, textY - 6,
                            labelWidth + 20, textHeight + 12, 8, fill);
                }
                foreach (var line in node.LabelLines)
                {
                    var textWidth = RenderedTextWidth(line, textStyle);
                    var textX = textAlignment switch
                    {
                        "left" => node.X + horizontalSpacing,
                        "right" => node.X + node.Width - textWidth - horizontalSpacing,
                        _ => node.X + (node.Width - textWidth) / 2
                    };
                    DrawText(line, textX, textY, textColor, textStyle);
                    textY += 20;
                }
                if (compositeLength > 0) CompositeNodeOverUnderlay(compositeRegion, opacity);
            }
            _recordNodePixelCoverage = false;
        }

        private (int Left, int Top, int Width, int Height) NodeCompositeRegion(LocalFlowchartLayoutNode node)
        {
            long left = (long)node.X - 2;
            long top = (long)node.Y - 2;
            long right = (long)node.X + node.Width + 5;
            long bottom = (long)node.Y + node.Height + 9;
            if (node.LabelLines.Count > 0)
            {
                var importedStyle = node.Node.ImportedStyle;
                var fontStyle = StyleNumber(importedStyle, "fontStyle");
                var textHeight = node.LabelLines.Count * 20;
                var textInset = node.Node.ImportedGeometry is not null
                    ? LocalFlowchartLayoutEngine.ImportedNodeStrokeThickness(importedStyle) : 0;
                var spacing = Math.Clamp(StyleNumber(importedStyle, "spacing"), 0, Math.Max(node.Width, node.Height))
                    + textInset;
                var isCloud = node.Node.Shape == LocalFlowchartNodeShape.Cloud;
                var horizontalSpacing = spacing + (isCloud ? 10 : 0);
                var verticalSpacing = spacing + (isCloud ? 6 : 0);
                var textAlignment = StyleValue(importedStyle, "align") ?? "center";
                var verticalAlignment = StyleValue(importedStyle, "verticalAlign") ?? "middle";
                var textY = verticalAlignment switch
                {
                    "top" => node.Y + verticalSpacing,
                    "bottom" => node.Y + node.Height - textHeight - verticalSpacing,
                    _ => node.Y + (node.Height - textHeight) / 2
                };
                if (isCloud && verticalAlignment == "middle") textY += 12;
                var backgroundInset = isCloud ? 10 : 0;
                var backgroundVerticalInset = isCloud ? 6 : 0;
                foreach (var line in node.LabelLines)
                {
                    var textWidth = RenderedTextWidth(line, fontStyle);
                    var textX = textAlignment switch
                    {
                        "left" => node.X + horizontalSpacing,
                        "right" => node.X + node.Width - textWidth - horizontalSpacing,
                        _ => node.X + (node.Width - textWidth) / 2
                    };
                    left = Math.Min(left, (long)textX - backgroundInset);
                    right = Math.Max(right, (long)textX + textWidth + backgroundInset);
                }
                top = Math.Min(top, (long)textY - backgroundVerticalInset);
                bottom = Math.Max(bottom, (long)textY + textHeight + backgroundVerticalInset);
            }
            var clippedLeft = (int)Math.Clamp(left, OriginX, (long)OriginX + Width);
            var clippedTop = (int)Math.Clamp(top, OriginY, (long)OriginY + Height);
            var clippedRight = (int)Math.Clamp(right, OriginX, (long)OriginX + Width);
            var clippedBottom = (int)Math.Clamp(bottom, OriginY, (long)OriginY + Height);
            return (clippedLeft, clippedTop, Math.Max(0, clippedRight - clippedLeft),
                Math.Max(0, clippedBottom - clippedTop));
        }

        private int CaptureNodeUnderlay((int Left, int Top, int Width, int Height) region)
        {
            var length = checked(region.Width * region.Height * 3);
            if (_nodeCompositeBuffer.Length < length) Array.Resize(ref _nodeCompositeBuffer, length);
            var rowLength = region.Width * 3;
            for (var row = 0; row < region.Height; row++)
            {
                var source = ((region.Top - OriginY + row) * Width + region.Left - OriginX) * 3;
                Buffer.BlockCopy(Pixels, source, _nodeCompositeBuffer, row * rowLength, rowLength);
            }
            return length;
        }

        private void CompositeNodeOverUnderlay((int Left, int Top, int Width, int Height) region, double opacity)
        {
            var rowLength = region.Width * 3;
            for (var row = 0; row < region.Height; row++)
            {
                var target = ((region.Top - OriginY + row) * Width + region.Left - OriginX) * 3;
                var underlay = row * rowLength;
                for (var offset = 0; offset < rowLength; offset++)
                    Pixels[target + offset] = BlendChannel(Pixels[target + offset], _nodeCompositeBuffer[underlay + offset], opacity);
            }
        }

        private static (int X, int Y)[] HexagonPoints(int x, int y, int width, int height, int inset)
        {
            var centerY = y + height / 2;
            var quarter = width / 4;
            return
            [
                (x + quarter + inset, y + inset),
                (x + width - quarter - inset, y + inset),
                (x + width - inset, centerY),
                (x + width - quarter - inset, y + height - inset),
                (x + quarter + inset, y + height - inset),
                (x + inset, centerY)
            ];
        }

        private static (int X, int Y)[] TrianglePoints(int x, int y, int width, int height, int inset) =>
        [
            (x + width / 2, y + inset),
            (x + width - inset, y + height - inset),
            (x + inset, y + height - inset)
        ];

        private void DrawEdgeLabel(LocalFlowchartLayoutEdge edge)
        {
            if (StyleOpacity(edge.Edge.ImportedStyle) <= 0) return;
            _pixelOpacity = StyleOpacity(edge.Edge.ImportedStyle);
            var left = edge.LabelX - edge.LabelWidth / 2;
            var top = edge.LabelY - edge.LabelHeight / 2;
            var background = StyleColor(edge.Edge.ImportedStyle, "labelBackgroundColor", EdgeLabelBackground,
                applyOpacity: false);
            if (background is not null)
                FillRoundedRectangle(left, top, edge.LabelWidth, edge.LabelHeight, 6, background);
            var textColor = StyleColor(edge.Edge.ImportedStyle, "fontColor", EdgeLabelInk, applyOpacity: false)
                ?? EdgeLabelInk;
            var fontStyle = StyleNumber(edge.Edge.ImportedStyle, "fontStyle");
            var y = top + (edge.LabelHeight - edge.LabelLines.Count * 20) / 2;
            foreach (var line in edge.LabelLines)
            {
                var width = RenderedTextWidth(line, fontStyle);
                DrawText(line, edge.LabelX - width / 2, y, textColor, fontStyle);
                y += 20;
            }
            _pixelOpacity = 100;
        }

        private void DrawText(string text, int x, int y, byte[]? color = null, int fontStyle = 0)
        {
            color ??= Ink;
            var startX = x;
            foreach (var renderableCharacter in RenderableCharacters(text))
            {
                var glyphIndex = (renderableCharacter - 32) * 8;
                for (var row = 0; row < 8; row++)
                {
                    var bits = Font[glyphIndex + row];
                    var italicOffset = (fontStyle & 2) == 0 ? 0 : (7 - row) / 3;
                    for (var column = 0; column < 8; column++)
                    {
                        if ((bits & (1 << column)) == 0) continue;
                        var pixelX = x + column * 2 + italicOffset;
                        FillRectangle(pixelX, y + row * 2, 2, 2, color);
                        if ((fontStyle & 1) != 0) FillRectangle(pixelX + 2, y + row * 2, 1, 2, color);
                    }
                }
                x += 16;
            }
            if ((fontStyle & 4) != 0 && x > startX)
                DrawLine(startX, y + 17, x - 1, y + 17, color, 1);
        }

        private void DrawArrow(LocalFlowchartLayoutPoint before, LocalFlowchartLayoutPoint tip,
            double arrowLength = 26, double arrowHalfWidth = 18, string arrowType = "block", bool filled = true,
            byte[]? fillInk = null, byte[]? strokeInk = null)
        {
            fillInk ??= ArrowInk;
            strokeInk ??= ArrowInk;
            var deltaX = (double)tip.X - before.X;
            var deltaY = (double)tip.Y - before.Y;
            var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (length == 0) return;

            // Imported routes can end in a short segment after a bend. Keep
            // the arrowhead on that segment so it does not point backward
            // across the bend or obscure the preceding connector.
            arrowLength = Math.Min(arrowLength, length);
            arrowHalfWidth = Math.Min(arrowHalfWidth, arrowLength * 2 / 3);
            var marker = arrowType.ToLowerInvariant();
            if (marker is "classicthin" or "blockthin" or "openthin" or "diamondthin")
            {
                arrowHalfWidth *= 2d / 3;
                marker = marker[..^4];
            }
            CacheLaterStrokes(before, tip, arrowHalfWidth);

            // Keep the direction cue legible at normal viewing size, especially
            // on long branch routes where the endpoint is far from its source.
            var unitX = deltaX / length;
            var unitY = deltaY / length;
            var baseX = tip.X - unitX * arrowLength;
            var baseY = tip.Y - unitY * arrowLength;
            var perpendicularX = -unitY * arrowHalfWidth;
            var perpendicularY = unitX * arrowHalfWidth;
            static int Pixel(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
            var tipPoint = (tip.X, tip.Y);
            var upperBase = (Pixel(baseX + perpendicularX), Pixel(baseY + perpendicularY));
            var lowerBase = (Pixel(baseX - perpendicularX), Pixel(baseY - perpendicularY));
            if (_pixelOpacity >= 100 || marker is "oval" or "circle" or "halfcircle" or "circleplus" or "cross" or "box")
                SetPixel(tip.X, tip.Y, strokeInk);
            switch (marker)
            {
                case "open":
                case "async":
                case "openasync":
                    DrawLine(tip.X, tip.Y, upperBase.Item1, upperBase.Item2, strokeInk, _arrowStrokeThickness);
                    DrawLine(tip.X, tip.Y, lowerBase.Item1, lowerBase.Item2, strokeInk, _arrowStrokeThickness);
                    if (marker is "async" or "openasync")
                        DrawArrowBar(baseX - unitX * 5, baseY - unitY * 5, perpendicularX, perpendicularY, strokeInk);
                    return;
                case "oval":
                case "circle":
                    DrawArrowCircle(baseX - unitX * 3, baseY - unitY * 3, arrowHalfWidth * 0.72, filled,
                        fillInk, strokeInk);
                    return;
                case "halfcircle":
                    DrawArrowHalfCircle(baseX, baseY, unitX, unitY,
                        Math.Min(arrowHalfWidth, arrowLength / 2), filled, fillInk, strokeInk);
                    return;
                case "circleplus":
                    var circleX = baseX - unitX * 3;
                    var circleY = baseY - unitY * 3;
                    DrawArrowCircle(circleX, circleY, arrowHalfWidth * 0.72, filled, fillInk, strokeInk);
                    DrawArrowCross(circleX, circleY, perpendicularX * 0.45, perpendicularY * 0.45,
                        unitX * 0.45, unitY * 0.45, strokeInk);
                    return;
                case "cross":
                    DrawArrowCross(tip.X - unitX * arrowLength / 2, tip.Y - unitY * arrowLength / 2,
                        perpendicularX * 0.55, perpendicularY * 0.55, unitX * 0.55, unitY * 0.55, strokeInk);
                    return;
                case "dash":
                case "basedash":
                case "erone":
                    var barOffset = marker == "basedash" ? arrowLength : 0;
                    DrawArrowBar(tip.X - unitX * barOffset, tip.Y - unitY * barOffset,
                        perpendicularX, perpendicularY, strokeInk);
                    return;
                case "ermany":
                case "manyoptional":
                case "erzerotomany":
                    DrawCrowFoot(tip.X, tip.Y, baseX, baseY, perpendicularX, perpendicularY, unitX, unitY,
                        strokeInk);
                    if (marker is "manyoptional" or "erzerotomany")
                        DrawArrowCircle(baseX - unitX * 5, baseY - unitY * 5, 7, false, fillInk, strokeInk);
                    return;
                case "erzerotoone":
                    DrawArrowCircle(baseX - unitX * 5, baseY - unitY * 5, 7, false, fillInk, strokeInk);
                    DrawArrowBar(tip.X, tip.Y, perpendicularX, perpendicularY, strokeInk);
                    return;
                case "ermandone":
                case "eronetomany":
                    DrawCrowFoot(tip.X, tip.Y, baseX, baseY, perpendicularX, perpendicularY, unitX, unitY,
                        strokeInk);
                    DrawArrowBar(baseX, baseY, perpendicularX, perpendicularY, strokeInk);
                    return;
                case "doubleblock":
                    DrawArrowTriangle(tipPoint, upperBase, lowerBase, filled, fillInk, strokeInk);
                    var secondTip = (Pixel(baseX - unitX * 5), Pixel(baseY - unitY * 5));
                    DrawArrowTriangle(secondTip,
                        (Pixel(secondTip.Item1 + perpendicularX * 0.72), Pixel(secondTip.Item2 + perpendicularY * 0.72)),
                        (Pixel(secondTip.Item1 - perpendicularX * 0.72), Pixel(secondTip.Item2 - perpendicularY * 0.72)),
                        filled, fillInk, strokeInk);
                    return;
                case "diamond":
                    var middle = (Pixel(tip.X - unitX * arrowLength * 0.55), Pixel(tip.Y - unitY * arrowLength * 0.55));
                    var back = (Pixel(baseX), Pixel(baseY));
                    var diamond = new[] { tipPoint,
                        (Pixel(middle.Item1 + perpendicularX * 0.72), Pixel(middle.Item2 + perpendicularY * 0.72)),
                        back,
                        (Pixel(middle.Item1 - perpendicularX * 0.72), Pixel(middle.Item2 - perpendicularY * 0.72)) };
                    DrawFilledMarker(diamond, filled, fillInk, strokeInk);
                    return;
                case "box":
                    var boxCenterX = tip.X - unitX * arrowLength * 0.55;
                    var boxCenterY = tip.Y - unitY * arrowLength * 0.55;
                    var boxFrontX = boxCenterX + unitX * arrowLength * 0.28;
                    var boxFrontY = boxCenterY + unitY * arrowLength * 0.28;
                    var boxBackX = boxCenterX - unitX * arrowLength * 0.28;
                    var boxBackY = boxCenterY - unitY * arrowLength * 0.28;
                    var box = new[] { (Pixel(boxFrontX + perpendicularX * 0.65), Pixel(boxFrontY + perpendicularY * 0.65)),
                        (Pixel(boxBackX + perpendicularX * 0.65), Pixel(boxBackY + perpendicularY * 0.65)),
                        (Pixel(boxBackX - perpendicularX * 0.65), Pixel(boxBackY - perpendicularY * 0.65)),
                        (Pixel(boxFrontX - perpendicularX * 0.65), Pixel(boxFrontY - perpendicularY * 0.65)) };
                    DrawFilledMarker(box, filled, fillInk, strokeInk);
                    return;
                case "classic":
                    var notch = (Pixel(tip.X - unitX * arrowLength * 0.75), Pixel(tip.Y - unitY * arrowLength * 0.75));
                    var classic = new[] { tipPoint, upperBase, notch, lowerBase };
                    DrawFilledMarker(classic, filled, fillInk, strokeInk);
                    return;
                default:
                    DrawArrowTriangle(tipPoint, upperBase, lowerBase, filled, fillInk, strokeInk);
                    return;
            }
        }

        private void CacheLaterStrokes(LocalFlowchartLayoutPoint before, LocalFlowchartLayoutPoint tip,
            double markerHalfWidth)
        {
            if (_opacityArrowSpatialIndex is null || _opacityArrowLayout is null)
            {
                _opacityLaterStrokes = [];
                return;
            }
            var padding = (long)Math.Ceiling(markerHalfWidth + _arrowStrokeThickness / 2d + 2);
            var left = Math.Min(before.X, tip.X) - padding;
            var top = Math.Min(before.Y, tip.Y) - padding;
            var right = Math.Max(before.X, tip.X) + padding + 1;
            var bottom = Math.Max(before.Y, tip.Y) + padding + 1;
            var strokes = new List<(IReadOnlyList<LocalFlowchartLayoutPoint>, int, double[]?)>();
            foreach (var candidate in _opacityArrowSpatialIndex.EdgesIntersectingBounds(left, top, right, bottom))
            {
                if (candidate <= _opacityArrowEdgeIndex) continue;
                var edge = _opacityArrowLayout.Edges[candidate];
                var style = edge.Edge.ImportedStyle;
                if (StyleStrokeOpacity(style) <= 0 || StyleColor(style, "strokeColor", EdgeInk, applyOpacity: false) is null)
                    continue;
                var route = string.Equals(StyleValue(style, "rounded"), "1", StringComparison.Ordinal)
                    ? LocalFlowchartLayoutEngine.RoundRoute(edge.Route) : edge.Route;
                strokes.Add((route, StyleThickness(style), StyleDashPattern(style)));
            }
            _opacityLaterStrokes = strokes.ToArray();
        }

        private void DrawArrowTriangle((int X, int Y) tip, (int X, int Y) upper, (int X, int Y) lower,
            bool filled, byte[] fillInk, byte[] strokeInk)
        {
            var points = new[] { tip, upper, lower };
            DrawFilledMarker(points, filled, fillInk, strokeInk);
        }

        private void DrawFilledMarker((int X, int Y)[] points, bool filled, byte[] fillInk, byte[] strokeInk)
        {
            if (!filled)
            {
                DrawPolygon(points, strokeInk);
                return;
            }
            FillPolygon(points, fillInk);
            if (!fillInk.AsSpan().SequenceEqual(strokeInk)) DrawPolygon(points, strokeInk);
        }

        private void DrawArrowBar(double centerX, double centerY, double perpendicularX, double perpendicularY,
            byte[] strokeInk) =>
            DrawLine((int)Math.Round(centerX + perpendicularX), (int)Math.Round(centerY + perpendicularY),
                (int)Math.Round(centerX - perpendicularX), (int)Math.Round(centerY - perpendicularY), strokeInk, _arrowStrokeThickness);

        private void DrawArrowCircle(double centerX, double centerY, double radius, bool filled,
            byte[] fillInk, byte[] strokeInk)
        {
            var points = new (int X, int Y)[12];
            for (var index = 0; index < points.Length; index++)
            {
                var angle = index * Math.PI / 6;
                points[index] = ((int)Math.Round(centerX + Math.Cos(angle) * radius, MidpointRounding.AwayFromZero),
                    (int)Math.Round(centerY + Math.Sin(angle) * radius, MidpointRounding.AwayFromZero));
            }
            DrawFilledMarker(points, filled, fillInk, strokeInk);
        }

        private void DrawArrowHalfCircle(double centerX, double centerY, double unitX, double unitY,
            double radius, bool filled, byte[] fillInk, byte[] strokeInk)
        {
            var points = new (int X, int Y)[9];
            for (var index = 0; index < points.Length; index++)
            {
                var angle = -Math.PI / 2 + Math.PI * index / (points.Length - 1);
                points[index] = (
                    (int)Math.Round(centerX + unitX * Math.Cos(angle) * radius - unitY * Math.Sin(angle) * radius,
                        MidpointRounding.AwayFromZero),
                    (int)Math.Round(centerY + unitY * Math.Cos(angle) * radius + unitX * Math.Sin(angle) * radius,
                        MidpointRounding.AwayFromZero));
            }
            DrawFilledMarker(points, filled, fillInk, strokeInk);
        }

        private void DrawArrowCross(double centerX, double centerY, double perpendicularX, double perpendicularY,
            double unitX, double unitY, byte[] strokeInk)
        {
            DrawLine((int)Math.Round(centerX + perpendicularX), (int)Math.Round(centerY + perpendicularY),
                (int)Math.Round(centerX - perpendicularX), (int)Math.Round(centerY - perpendicularY), strokeInk, _arrowStrokeThickness);
            DrawLine((int)Math.Round(centerX + unitX * 9), (int)Math.Round(centerY + unitY * 9),
                (int)Math.Round(centerX - unitX * 9), (int)Math.Round(centerY - unitY * 9), strokeInk, _arrowStrokeThickness);
        }

        private void DrawCrowFoot(double tipX, double tipY, double baseX, double baseY,
            double perpendicularX, double perpendicularY, double unitX, double unitY, byte[] strokeInk)
        {
            var junctionX = tipX - unitX * 8;
            var junctionY = tipY - unitY * 8;
            DrawLine((int)Math.Round(junctionX), (int)Math.Round(junctionY),
                (int)Math.Round(tipX), (int)Math.Round(tipY), strokeInk, _arrowStrokeThickness);
            DrawLine((int)Math.Round(junctionX), (int)Math.Round(junctionY),
                (int)Math.Round(baseX + perpendicularX), (int)Math.Round(baseY + perpendicularY), strokeInk, _arrowStrokeThickness);
            DrawLine((int)Math.Round(junctionX), (int)Math.Round(junctionY),
                (int)Math.Round(baseX - perpendicularX), (int)Math.Round(baseY - perpendicularY), strokeInk, _arrowStrokeThickness);
        }

        private void FillRoundedRectangle(int x, int y, int width, int height, int radius, byte[] color)
        {
            if (radius <= 0)
            {
                FillRectangle(x, y, width, height, color);
                return;
            }
            var minX = Math.Max(OriginX, x);
            var maxX = Math.Min(OriginX + Width, x + width);
            var minY = Math.Max(OriginY, y);
            var maxY = Math.Min(OriginY + Height, y + height);
            var squaredRadius = radius * radius;
            for (var py = minY; py < maxY; py++)
            for (var px = minX; px < maxX; px++)
            {
                var cx = Math.Clamp(px, x + radius, x + width - radius - 1);
                var cy = Math.Clamp(py, y + radius, y + height - radius - 1);
                var dx = px - cx;
                var dy = py - cy;
                if (dx * dx + dy * dy <= squaredRadius) SetPixel(px, py, color);
            }
        }

        private void DrawRoundedRectangleOutline(int x, int y, int width, int height, int radius, byte[] color,
            int thickness)
        {
            if (radius <= 0)
            {
                if (width <= thickness * 2 || height <= thickness * 2)
                {
                    FillRectangle(x, y, width, height, color);
                    return;
                }
                FillRectangle(x, y, width, thickness, color);
                FillRectangle(x, y + height - thickness, width, thickness, color);
                FillRectangle(x, y + thickness, thickness, height - thickness * 2, color);
                FillRectangle(x + width - thickness, y + thickness, thickness, height - thickness * 2, color);
                return;
            }
            var minX = Math.Max(OriginX, x);
            var maxX = Math.Min(OriginX + Width, x + width);
            var minY = Math.Max(OriginY, y);
            var maxY = Math.Min(OriginY + Height, y + height);
            var innerWidth = width - thickness * 2;
            var innerHeight = height - thickness * 2;
            if (innerWidth <= 0 || innerHeight <= 0)
            {
                FillRoundedRectangle(x, y, width, height, radius, color);
                return;
            }
            var innerRadius = Math.Max(0, radius - thickness);
            for (var py = minY; py < maxY; py++)
            for (var px = minX; px < maxX; px++)
                if (InsideRoundedRectangle(px, py, x, y, width, height, radius)
                    && !InsideRoundedRectangle(px, py, x + thickness, y + thickness, innerWidth, innerHeight, innerRadius))
                    SetPixel(px, py, color);
        }

        private static bool InsideRoundedRectangle(int px, int py, int x, int y, int width, int height, int radius)
        {
            if (px < x || py < y || px >= x + width || py >= y + height) return false;
            if (radius <= 0) return true;
            var cx = Math.Clamp(px, x + radius, x + width - radius - 1);
            var cy = Math.Clamp(py, y + radius, y + height - radius - 1);
            var dx = px - cx;
            var dy = py - cy;
            return dx * dx + dy * dy <= radius * radius;
        }

        private void FillRectangle(int x, int y, int width, int height, byte[] color)
        {
            var startX = Math.Max(OriginX, x);
            var endX = Math.Min(OriginX + Width, x + width);
            var startY = Math.Max(OriginY, y);
            var endY = Math.Min(OriginY + Height, y + height);
            for (var row = startY; row < endY; row++)
                for (var column = startX; column < endX; column++) SetPixel(column, row, color);
        }

        private void FillEllipse(int x, int y, int width, int height, byte[] color)
        {
            var rx = width / 2.0;
            var ry = height / 2.0;
            var cx = x + rx;
            var cy = y + ry;
            for (var py = Math.Max(OriginY, y); py < Math.Min(OriginY + Height, y + height); py++)
                for (var px = Math.Max(OriginX, x); px < Math.Min(OriginX + Width, x + width); px++)
                {
                    var dx = (px + 0.5 - cx) / rx;
                    var dy = (py + 0.5 - cy) / ry;
                    if (dx * dx + dy * dy <= 1) SetPixel(px, py, color);
                }
        }

        private void DrawCloud(int x, int y, int width, int height, byte[] color, bool outline)
        {
            var left = x + width / 12;
            var right = x + width - width / 12;
            var top = y + height / 8;
            var bottom = y + height - height / 8;
            for (var py = Math.Max(OriginY, top); py <= Math.Min(OriginY + Height - 1, bottom); py++)
            for (var px = Math.Max(OriginX, left); px <= Math.Min(OriginX + Width - 1, right); px++)
            {
                if (!InsideCloud(px, py, x, y, width, height)) continue;
                if (outline && InsideCloud(px - 1, py, x, y, width, height)
                    && InsideCloud(px + 1, py, x, y, width, height)
                    && InsideCloud(px, py - 1, x, y, width, height)
                    && InsideCloud(px, py + 1, x, y, width, height)) continue;
                SetPixel(px, py, color);
            }
        }

        private void DrawCloudOutline(int x, int y, int width, int height, byte[] color, int thickness)
        {
            var innerX = x + thickness;
            var innerY = y + thickness;
            var innerWidth = width - thickness * 2;
            var innerHeight = height - thickness * 2;
            var hasInterior = innerWidth > 0 && innerHeight > 0;
            for (var py = Math.Max(OriginY, y); py < Math.Min(OriginY + Height, y + height); py++)
            for (var px = Math.Max(OriginX, x); px < Math.Min(OriginX + Width, x + width); px++)
            {
                if (!InsideCloud(px, py, x, y, width, height)) continue;
                if (hasInterior && InsideCloud(px, py, innerX, innerY, innerWidth, innerHeight)) continue;
                SetPixel(px, py, color);
            }
        }

        private static bool InsideCloud(int px, int py, int x, int y, int width, int height)
        {
            static bool InEllipse(double px, double py, double cx, double cy, double rx, double ry)
            {
                var dx = (px - cx) / rx;
                var dy = (py - cy) / ry;
                return dx * dx + dy * dy <= 1;
            }

            var centerY = y + height * 0.58;
            return InEllipse(px, py, x + width * 0.29, centerY, width * 0.22, height * 0.31)
                || InEllipse(px, py, x + width * 0.49, y + height * 0.39, width * 0.27, height * 0.39)
                || InEllipse(px, py, x + width * 0.72, centerY, width * 0.22, height * 0.31)
                || InEllipse(px, py, x + width * 0.5, y + height * 0.65, width * 0.42, height * 0.27);
        }

        private void DrawEllipse(int x, int y, int width, int height, byte[] color, int thickness)
        {
            var rx = width / 2.0;
            var ry = height / 2.0;
            var cx = x + rx;
            var cy = y + ry;
            for (var py = Math.Max(OriginY, y); py <= Math.Min(OriginY + Height - 1, y + height); py++)
                for (var px = Math.Max(OriginX, x); px <= Math.Min(OriginX + Width - 1, x + width); px++)
                {
                    var dx = (px - cx) / rx;
                    var dy = (py - cy) / ry;
                    var distance = dx * dx + dy * dy;
                    var radialDistance = (Math.Sqrt(distance) - 1d) * Math.Min(rx, ry);
                    if (Math.Abs(radialDistance) <= thickness / 2d) SetPixel(px, py, color);
                }
        }

        private void DrawRectangle(int x, int y, int width, int height, byte[] color)
        {
            DrawLine(x, y, x + width, y, color, 2);
            DrawLine(x + width, y, x + width, y + height, color, 2);
            DrawLine(x + width, y + height, x, y + height, color, 2);
            DrawLine(x, y + height, x, y, color, 2);
        }

        private void FillPolygon((int X, int Y)[] points, byte[] color)
        {
            var minY = Math.Max(OriginY, points.Min(point => point.Y));
            var maxY = Math.Min(OriginY + Height - 1, points.Max(point => point.Y));
            Span<double> intersections = stackalloc double[points.Length];
            for (var y = minY; y <= maxY; y++)
            {
                var intersectionCount = 0;
                for (var index = 0; index < points.Length; index++)
                {
                    var first = points[index];
                    var second = points[(index + 1) % points.Length];
                    if ((first.Y > y) == (second.Y > y)) continue;
                    intersections[intersectionCount++] = first.X
                        + (double)(y - first.Y) * (second.X - first.X) / (second.Y - first.Y);
                }
                for (var index = 1; index < intersectionCount; index++)
                {
                    var value = intersections[index];
                    var insertion = index - 1;
                    while (insertion >= 0 && intersections[insertion] > value)
                    {
                        intersections[insertion + 1] = intersections[insertion];
                        insertion--;
                    }
                    intersections[insertion + 1] = value;
                }
                for (var index = 0; index + 1 < intersectionCount; index += 2)
                {
                    var left = Math.Max(OriginX, (int)Math.Ceiling(intersections[index]));
                    var right = Math.Min(OriginX + Width - 1, (int)Math.Floor(intersections[index + 1]));
                    for (var x = left; x <= right; x++) SetPixel(x, y, color);
                }
            }
        }

        private void FillThickDiagonal(int x0, int y0, int x1, int y1, int thickness, byte[] color)
        {
            var deltaX = (double)x1 - x0;
            var deltaY = (double)y1 - y0;
            var length = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            var unitX = deltaX / length;
            var unitY = deltaY / length;
            var cap = thickness / 2d;
            var perpendicularX = -unitY * cap;
            var perpendicularY = unitX * cap;
            var startX = x0 - unitX * cap;
            var startY = y0 - unitY * cap;
            var endX = x1 + unitX * cap;
            var endY = y1 + unitY * cap;
            Span<(double X, double Y)> polygon = stackalloc (double X, double Y)[4];
            polygon[0] = (startX + perpendicularX, startY + perpendicularY);
            polygon[1] = (endX + perpendicularX, endY + perpendicularY);
            polygon[2] = (endX - perpendicularX, endY - perpendicularY);
            polygon[3] = (startX - perpendicularX, startY - perpendicularY);
            FillThickPolygon(polygon, color);
        }

        private void FillThickPolygon(ReadOnlySpan<(double X, double Y)> points, byte[] color)
        {
            var polygonMinY = points[0].Y;
            var polygonMaxY = points[0].Y;
            for (var index = 1; index < points.Length; index++)
            {
                polygonMinY = Math.Min(polygonMinY, points[index].Y);
                polygonMaxY = Math.Max(polygonMaxY, points[index].Y);
            }
            var minY = Math.Max((double)OriginY, Math.Ceiling(polygonMinY));
            var maxY = Math.Min((double)(OriginY + Height - 1), Math.Floor(polygonMaxY));
            if (minY > maxY) return;
            Span<double> intersections = stackalloc double[4];
            for (var y = (int)minY; y <= maxY; y++)
            {
                var intersectionCount = 0;
                for (var index = 0; index < points.Length; index++)
                {
                    var first = points[index];
                    var second = points[(index + 1) % points.Length];
                    if ((first.Y > y) == (second.Y > y)) continue;
                    intersections[intersectionCount++] = first.X
                        + (y - first.Y) * (second.X - first.X) / (second.Y - first.Y);
                }
                for (var index = 1; index < intersectionCount; index++)
                {
                    var value = intersections[index];
                    var insertion = index - 1;
                    while (insertion >= 0 && intersections[insertion] > value)
                    {
                        intersections[insertion + 1] = intersections[insertion];
                        insertion--;
                    }
                    intersections[insertion + 1] = value;
                }
                for (var index = 0; index + 1 < intersectionCount; index += 2)
                {
                    var left = Math.Max((double)OriginX, Math.Ceiling(intersections[index]));
                    var right = Math.Min((double)(OriginX + Width - 1), Math.Floor(intersections[index + 1]));
                    if (left > right) continue;
                    for (var x = (int)left; x <= right; x++) SetPixel(x, y, color);
                }
            }
        }

        private void DrawPolygon((int X, int Y)[] points, byte[] color, int? thickness = null)
        {
            for (var index = 0; index < points.Length; index++)
            {
                var first = points[index];
                var second = points[(index + 1) % points.Length];
                DrawLine(first.X, first.Y, second.X, second.Y, color, thickness ?? _arrowStrokeThickness);
            }
        }

        private void DrawLine(int x0, int y0, int x1, int y1, byte[] color, int thickness = 2)
        {
            if (x0 != x1 && y0 != y1)
            {
                FillThickDiagonal(x0, y0, x1, y1, thickness, color);
                return;
            }
            var deltaX = (double)x1 - x0;
            var deltaY = (double)y1 - y0;
            var enter = 0d;
            var exit = 1d;
            var left = OriginX - thickness;
            var top = OriginY - thickness;
            var right = OriginX + Width + thickness;
            var bottom = OriginY + Height + thickness;
            if (!ClipLine(-deltaX, (double)x0 - left, ref enter, ref exit)
                || !ClipLine(deltaX, (double)right - x0, ref enter, ref exit)
                || !ClipLine(-deltaY, (double)y0 - top, ref enter, ref exit)
                || !ClipLine(deltaY, (double)bottom - y0, ref enter, ref exit)) return;

            x1 = (int)Math.Round(x0 + exit * deltaX, MidpointRounding.AwayFromZero);
            y1 = (int)Math.Round(y0 + exit * deltaY, MidpointRounding.AwayFromZero);
            x0 = (int)Math.Round(x0 + enter * deltaX, MidpointRounding.AwayFromZero);
            y0 = (int)Math.Round(y0 + enter * deltaY, MidpointRounding.AwayFromZero);
            if (y0 == y1)
            {
                var leftEdge = (long)Math.Min(x0, x1) - thickness / 2;
                var width = Math.Abs((long)x1 - x0) + thickness;
                FillRectangle((int)leftEdge, y0 - thickness / 2, (int)width, thickness, color);
                return;
            }
            if (x0 == x1)
            {
                var topEdge = (long)Math.Min(y0, y1) - thickness / 2;
                var height = Math.Abs((long)y1 - y0) + thickness;
                FillRectangle(x0 - thickness / 2, (int)topEdge, thickness, (int)height, color);
            }
        }

        private static bool ClipLine(double direction, double distance, ref double enter, ref double exit)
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

        private void SetPixel(int x, int y, byte[] color)
        {
            var canvasX = x;
            var canvasY = y;
            x -= OriginX;
            y -= OriginY;
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            var index = (y * Width + x) * 3;
            var pixelIndex = index / 3;
            if (_opacityWriteCoverage is not null && !_opacityWriteCoverage.Add(pixelIndex)) return;
            if (_recordNodePixelCoverage)
                _nodePixelCoverage![pixelIndex >> 6] |= 1UL << (pixelIndex & 63);
            if (_pixelOpacity < 100 && _opacityArrowRoute is not null && !IsNodePixelCovered(pixelIndex)
                && IsOnOpacityArrowStroke(canvasX, canvasY)
                && !IsCoveredByLaterConnector(canvasX, canvasY)) return;
            if (_pixelOpacity >= 100)
            {
                Pixels[index] = color[0];
                Pixels[index + 1] = color[1];
                Pixels[index + 2] = color[2];
                return;
            }
            var strokeRed = BlendChannel(color[0], Background[0], _pixelOpacity);
            var strokeGreen = BlendChannel(color[1], Background[1], _pixelOpacity);
            var strokeBlue = BlendChannel(color[2], Background[2], _pixelOpacity);
            if (!IsNodePixelCovered(pixelIndex) && Pixels[index] == strokeRed
                && Pixels[index + 1] == strokeGreen && Pixels[index + 2] == strokeBlue)
                return;
            for (var channel = 0; channel < 3; channel++)
                Pixels[index + channel] = BlendChannel(color[channel], Pixels[index + channel], _pixelOpacity);
        }

        private bool IsOnOpacityArrowStroke(int x, int y)
        {
            return IsOnRouteStroke(_opacityArrowRoute!, _arrowStrokeThickness, _opacityArrowDashPattern, x, y);
        }

        private bool IsCoveredByLaterConnector(int x, int y)
        {
            foreach (var stroke in _opacityLaterStrokes)
                if (IsOnRouteStroke(stroke.Route, stroke.Thickness, stroke.DashPattern, x, y)) return true;
            return false;
        }

        private static bool IsOnRouteStroke(IReadOnlyList<LocalFlowchartLayoutPoint> route, int thickness,
            double[]? dashPattern, int x, int y)
        {
            var strokeRadius = thickness / 2d;
            var distanceBeforeSegment = 0d;
            var dashCycle = dashPattern?.Sum() ?? 0;
            for (var index = 0; index + 1 < route.Count; index++)
            {
                var first = route[index];
                var second = route[index + 1];
                var deltaX = (double)second.X - first.X;
                var deltaY = (double)second.Y - first.Y;
                var segmentLengthSquared = deltaX * deltaX + deltaY * deltaY;
                if (segmentLengthSquared <= 0) continue;
                var segmentLength = Math.Sqrt(segmentLengthSquared);
                var along = ((x - first.X) * deltaX + (y - first.Y) * deltaY) / segmentLength;
                var perpendicular = ((x - first.X) * deltaY - (y - first.Y) * deltaX) / segmentLength;
                if (along >= -strokeRadius - 0.25 && along <= segmentLength + strokeRadius + 0.25
                    && perpendicular * perpendicular <= strokeRadius * strokeRadius + 0.25
                    && IsDashOn(distanceBeforeSegment + Math.Clamp(along, 0, segmentLength))) return true;
                distanceBeforeSegment += segmentLength;
            }
            return false;

            bool IsDashOn(double distance)
            {
                if (dashPattern is null) return true;
                var position = distance % dashCycle;
                var expansion = strokeRadius + 0.25;
                var start = 0d;
                for (var index = 0; index < dashPattern.Length; index++)
                {
                    if (index % 2 == 0)
                    {
                        for (var cycleOffset = -dashCycle; cycleOffset <= dashCycle; cycleOffset += dashCycle)
                            if (position >= start + cycleOffset - expansion
                                && position <= start + dashPattern[index] + cycleOffset + expansion) return true;
                    }
                    start += dashPattern[index];
                }
                return false;
            }
        }

        private static byte BlendChannel(byte color, byte background, double opacity) =>
            (byte)Math.Round((color * opacity + background * (100 - opacity)) / 100,
                MidpointRounding.AwayFromZero);

        private bool IsNodePixelCovered(int pixelIndex) => _nodePixelCoverage is not null
            && (_nodePixelCoverage[pixelIndex >> 6] & (1UL << (pixelIndex & 63))) != 0;
    }
}
