using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BrownPants.Cli.Analysis;

internal static class LocalFlowchartCommand
{
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && args[0] is "--help" or "-h") return WriteHelp(output);

        string? repository = null;
        string? sourcePath = null;
        string? outputPath = null;
        var format = "png";
        var formatSupplied = false;
        var inputFormat = "markdown";
        var inputFormatSupplied = false;
        var overwrite = false;
        var direction = LocalFlowchartDirection.TopDown;
        var directionSupplied = false;
        int? tileSize = null;
        var overlap = 64;
        var overlapSupplied = false;
        var profile = "software";
        var profileSupplied = false;
        string? themeName = null;
        string? themeFile = null;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--theme":
                    if (themeName is not null || ++index >= args.Length || args[index].StartsWith("-", StringComparison.Ordinal))
                        return Invalid(error, "--theme requires one name: default, blue-water, or high-contrast.");
                    themeName = args[index];
                    break;
                case "--theme-file":
                    if (themeFile is not null || ++index >= args.Length || args[index].StartsWith("-", StringComparison.Ordinal))
                        return Invalid(error, "--theme-file requires one repository-relative JSON path.");
                    themeFile = args[index];
                    break;
                case "--output":
                    if (outputPath is not null || ++index >= args.Length || args[index].StartsWith("-", StringComparison.Ordinal))
                        return Invalid(error, "--output requires one repository-relative path.");
                    outputPath = args[index];
                    break;
                case "--format":
                    if (formatSupplied || ++index >= args.Length) return Invalid(error, "--format requires one value: png or drawio.");
                    formatSupplied = true;
                    format = args[index].ToLowerInvariant();
                    break;
                case "--input-format":
                    if (inputFormatSupplied || ++index >= args.Length)
                        return Invalid(error, "--input-format requires one value: markdown or drawio.");
                    inputFormatSupplied = true;
                    inputFormat = args[index].ToLowerInvariant();
                    break;
                case "--direction":
                    if (directionSupplied || ++index >= args.Length) return Invalid(error, "--direction requires one value: top-down or left-to-right.");
                    directionSupplied = true;
                    direction = args[index].ToLowerInvariant() switch
                    {
                        "top-down" => LocalFlowchartDirection.TopDown,
                        "left-to-right" => LocalFlowchartDirection.LeftToRight,
                        _ => (LocalFlowchartDirection)(-1)
                    };
                    if ((int)direction < 0) return Invalid(error, "Unsupported --direction. Expected top-down or left-to-right.");
                    break;
                case "--profile":
                    if (profileSupplied || ++index >= args.Length) return Invalid(error, "--profile requires one value: software.");
                    profileSupplied = true;
                    profile = args[index].ToLowerInvariant();
                    if (profile != "software") return Invalid(error, "Unsupported --profile. The supported profile is software.");
                    break;
                case "--tile-size":
                    if (tileSize is not null || ++index >= args.Length || !int.TryParse(args[index], out var parsedTileSize))
                        return Invalid(error, "--tile-size requires one integer from 256 to 4000.");
                    tileSize = parsedTileSize;
                    break;
                case "--overlap":
                    if (overlapSupplied || ++index >= args.Length || !int.TryParse(args[index], out overlap))
                        return Invalid(error, "--overlap requires one non-negative integer smaller than half the tile size.");
                    overlapSupplied = true;
                    break;
                case "--overwrite":
                    if (overwrite) return Invalid(error, "--overwrite may be supplied only once.");
                    overwrite = true;
                    break;
                default:
                    if (args[index].StartsWith("-", StringComparison.Ordinal))
                        return Invalid(error, $"Unknown diagram option '{args[index]}'.");
                    if (repository is null) repository = args[index];
                    else if (sourcePath is null) sourcePath = args[index];
                    else return Invalid(error, "Provide one repository path and one Markdown source path.");
                    break;
            }
        }

        if (repository is null || sourcePath is null)
            return Invalid(error, "A repository path and a Markdown source path are required.");
        if (outputPath is null) return Invalid(error, "An explicit --output repository-relative path is required.");
        if (themeName is not null && themeFile is not null) return Invalid(error, "Choose either --theme or --theme-file, not both.");
        if (format is not ("png" or "drawio")) return Invalid(error, "Unsupported --format. Expected png or drawio.");
        if (inputFormat is not ("markdown" or "drawio")) return Invalid(error, "Unsupported --input-format. Expected markdown or drawio.");
        if (tileSize is not null && format != "png") return Invalid(error, "--tile-size can be used only with PNG output.");
        if (overlapSupplied && tileSize is null) return Invalid(error, "--overlap requires --tile-size.");
        if (tileSize is < 256 or > 4000) return Invalid(error, "--tile-size must be between 256 and 4000.");
        if (tileSize is not null && (overlap < 0 || overlap >= tileSize.Value / 2))
            return Invalid(error, "--overlap must be zero or greater and less than half the tile size.");
        var expectedInputExtension = inputFormat == "markdown" ? ".md" : ".drawio";
        if (!Path.GetExtension(sourcePath).Equals(expectedInputExtension, StringComparison.OrdinalIgnoreCase))
            return Invalid(error, $"The selected {inputFormat} input requires the '{expectedInputExtension}' extension.");
        var expectedExtension = format == "png" ? ".png" : ".drawio";
        if (!Path.GetExtension(outputPath).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase))
            return Invalid(error, $"The selected {format} format requires the '{expectedExtension}' output extension.");

        var relativeSource = sourcePath.Replace('\\', '/');
        var relativeOutput = outputPath.Replace('\\', '/');
        try
        {
            var root = Path.GetFullPath(repository);
            if (!Directory.Exists(root)) throw new ArgumentException("The repository path must name an existing directory.");
            if (HasReparsePointAncestor(root, root))
                throw new ArgumentException("The selected repository root cannot be a symbolic link or reparse point.");
            var theme = ChartThemeParser.Select(root, themeName, themeFile);

            var source = ResolveInside(root, sourcePath, "Input");
            var destination = ResolveInside(root, outputPath, "Output");
            if (inputFormat == "drawio" && string.Equals(source, destination, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("Imported diagrams cannot overwrite their source file.");
            if (HasReparsePointAncestor(source, root))
                throw new ArgumentException($"Input '{relativeSource}' passes through a symbolic link or reparse point.");
            if (HasReparsePointAncestor(destination, root))
                throw new ArgumentException($"Output '{relativeOutput}' passes through a symbolic link or reparse point.");
            if (!File.Exists(source)) throw new FileNotFoundException($"Input Markdown file '{relativeSource}' was not found.");

            byte[] bytes;
            using (var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (sourceStream.Length > LocalFlowchartParser.MaximumSourceBytes)
                    throw new LocalFlowchartFormatException($"{relativeSource}: source exceeds the {LocalFlowchartParser.MaximumSourceBytes}-byte limit.");
                var total = 0;
                using var boundedBuffer = new MemoryStream();
                var chunk = new byte[81_920];
                while (true)
                {
                    var read = sourceStream.Read(chunk, 0, chunk.Length);
                    if (read == 0) break;
                    total += read;
                    if (total > LocalFlowchartParser.MaximumSourceBytes)
                        throw new LocalFlowchartFormatException($"{relativeSource}: source exceeds the {LocalFlowchartParser.MaximumSourceBytes}-byte limit.");
                    boundedBuffer.Write(chunk, 0, read);
                }
                bytes = boundedBuffer.ToArray();
            }
            LocalFlowchartDocument document;
            if (inputFormat == "drawio")
            {
                document = LocalFlowchartDrawioParser.Parse(bytes, relativeSource);
            }
            else
            {
                string markdown;
                try
                {
                    markdown = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    throw new LocalFlowchartFormatException($"{relativeSource}:1: source is not valid UTF-8.");
                }
                document = LocalFlowchartParser.Parse(markdown, relativeSource);
            }
            var layoutOptions = new LocalFlowchartLayoutOptions(direction);
            var layout = LocalFlowchartLayoutEngine.Create(document, layoutOptions);
            if (inputFormat == "drawio" && !RequiresTiling(format, tileSize, layout))
            {
                var sidecar = ResolveInside(root, Path.ChangeExtension(outputPath, ".drawio"), "XML sidecar");
                if (string.Equals(source, sidecar, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new ArgumentException("PNG sidecar cannot overwrite the imported diagram source file.");
            }
            WriteLayoutDiagnostics(layout, output, theme, document.ImportedBackground, inputFormat == "drawio");
            if (RequiresTiling(format, tileSize, layout))
            {
                var selectedTileSize = tileSize ?? 4000;
                var selectedOverlap = tileSize is null ? 64 : overlap;
                var baseName = Path.GetFileNameWithoutExtension(outputPath);
                var directory = Path.GetDirectoryName(outputPath);
                var bundleDirectory = CombineRelative(directory, baseName);
                if (inputFormat == "drawio" && TiledBundleWouldOverwriteSource(
                        source, root, bundleDirectory, baseName, layout, selectedTileSize, selectedOverlap))
                    throw new ArgumentException("Tiled bundle cannot overwrite the imported diagram source.");
                var manifestRelative = CombineRelative(bundleDirectory, baseName + ".tiles.json");
                var tileCount = WriteTiledBundle(root, outputPath, bundleDirectory, baseName, manifestRelative,
                    layout, document, relativeSource, selectedTileSize, selectedOverlap, overwrite, theme);
                output.WriteLine(tileSize is null
                    ? $"The chart exceeded the single-PNG raster capacity; automatically created {tileCount} PNG tiles with tile-local editable XML sidecars and one complete chart source."
                    : $"Created {tileCount} PNG tiles with tile-local editable XML sidecars and one complete chart source.");
                output.WriteLine($"Tile manifest: {manifestRelative}");
                output.WriteLine($"Complete editable source: {CombineRelative(bundleDirectory, baseName + ".drawio")}");
                output.WriteLine(Describe(document));
                return 0;
            }

                var artifact = format == "png" ? LocalFlowchartPngRenderer.Render(document, layoutOptions, theme) : LocalFlowchartDrawioWriter.Write(document, layoutOptions, theme);
            if (format == "png")
            {
                var sidecarRelative = Path.ChangeExtension(outputPath, ".drawio").Replace('\\', '/');
                var sidecar = ResolveInside(root, sidecarRelative, "XML sidecar");
                if (HasReparsePointAncestor(sidecar, root))
                    throw new ArgumentException($"XML sidecar '{sidecarRelative}' passes through a symbolic link or reparse point.");
                var xml = LocalFlowchartDrawioWriter.Write(document, layoutOptions, theme);
                AtomicWriteBundle(root, [(destination, artifact, relativeOutput), (sidecar, xml, sidecarRelative)], overwrite);
                output.WriteLine($"Created editable source: {sidecarRelative}");
            }
            else
            {
                AtomicWrite(root, destination, artifact, overwrite, relativeOutput);
            }
            output.WriteLine($"Created diagram: {relativeOutput}");
            output.WriteLine(Describe(document));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or LocalFlowchartFormatException or System.Security.SecurityException or DecoderFallbackException)
        {
            error.WriteLine($"Unable to render diagram: {exception.Message}");
            return 1;
        }
    }

    internal static int WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: brownpants diagram <repository> <relative-input-path> --output <relative-path> [--input-format markdown|drawio] [--format png|drawio] [--direction top-down|left-to-right] [--profile software] [--theme default|blue-water|high-contrast | --theme-file <relative.json>] [--tile-size 256..4000] [--overlap pixels] [--overwrite]");
        output.WriteLine("  Reads one brownpants-flow, brownpants-org, or brownpants-brainstorm Markdown block, or a supported diagrams.net XML file with --input-format drawio.");
        output.WriteLine("  PNG is the default; drawio writes editable diagrams.net XML. Processing is local and does not access the network.");
        output.WriteLine("  Keep visible labels concise; node/edge labels wrap within reserved bounds. Add `details \"...\"` to save longer explanations in editable XML tooltips.");
        output.WriteLine("  Labels that cannot fit without covering shapes, other labels, or unrelated connectors are rejected before any output is written.");
        output.WriteLine("  In quoted labels and details, use \\n for line breaks, \\\" for quotation marks, and \\\\ for literal backslashes.");
        output.WriteLine("  Remaining connector crossings are reported when the graph has at most 20,000 edges; larger graphs report that crossing analysis was skipped.");
        output.WriteLine("  --direction selects top-down (default) or left-to-right; --profile software uses a documented software-flow symbol set.");
        output.WriteLine("  In flow charts, each arrow points from the edge's first node to its second node; branch labels describe that connection.");
        output.WriteLine("  --theme selects a built-in palette; --theme-file reads a validated repository-local JSON palette. They are mutually exclusive.");
        output.WriteLine("  Flow charts show processes; org charts show declared reporting lines; brainstorm maps show declared idea branches.");
        output.WriteLine("  Charts use only supplied relationships. Org and brainstorm charts require one rooted tree; ambiguous or unsupported relationships are rejected.");
        output.WriteLine("  Source and output must remain inside the repository and cannot pass through symbolic links.");
        output.WriteLine("  Rendering is local and deterministic: no network, Mermaid, browser, or external renderer is used.");
        output.WriteLine("  Input limit: 128 MiB; graph limits: 1,000,000 nodes and 1,000,000 edges. Single PNGs use up to 90% of the renderer's maximum RGB raster buffer; scanlines are encoded incrementally.");
        output.WriteLine("  PNG output also writes a matching .drawio editable source beside the image.");
        output.WriteLine("  Charts exceeding single-PNG raster capacity are tiled automatically at 4000 pixels; --tile-size overrides the tile size and --overlap defaults to 64 pixels.");
        output.WriteLine("  Tiled PNGs, matching .drawio sidecars, and the manifest are grouped in a subfolder named for the output stem; tile names include canvas pixel origins.");
        output.WriteLine("  Logical dimensions stay 10% below PNG's 2^31-1 pixel-side limit. Explicit tile sizes are 256 to 4000 pixels; each tile stays within 16 million pixels.");
        output.WriteLine("  Existing output files are preserved unless --overwrite is supplied.");
        output.WriteLine("  Example: brownpants diagram . docs/flow.md --output docs/flow.png");
        return 0;
    }

    internal static int WriteGeneratedDocument(string repository, string outputPath, string format,
        LocalFlowchartDocument document, LocalFlowchartDirection direction, int? tileSize, int overlap,
        bool overwrite, string summary, TextWriter output, TextWriter error, ChartTheme? theme = null)
    {
        if (format is not ("png" or "drawio")) return Invalid(error, "Unsupported --format. Expected png or drawio.");
        if (!Path.GetExtension(outputPath).Equals(format == "png" ? ".png" : ".drawio", StringComparison.OrdinalIgnoreCase))
            return Invalid(error, $"The selected {format} format requires the '{(format == "png" ? ".png" : ".drawio")}' output extension.");
        if (tileSize is not null && format != "png") return Invalid(error, "--tile-size can be used only with PNG output.");
        if (tileSize is < 256 or > 4000 || (tileSize is not null && (overlap < 0 || overlap >= tileSize.Value / 2)))
            return Invalid(error, "Tile size must be 256 to 4000 pixels and overlap must be less than half the tile size.");

        var relativeOutput = outputPath.Replace('\\', '/');
        try
        {
            var root = Path.GetFullPath(repository);
            if (!Directory.Exists(root)) throw new ArgumentException("The repository path must name an existing directory.");
            if (HasReparsePointAncestor(root, root))
                throw new ArgumentException("The selected repository root cannot be a symbolic link or reparse point.");
            var destination = ResolveInside(root, outputPath, "Output");
            if (HasReparsePointAncestor(destination, root))
                throw new ArgumentException($"Output '{relativeOutput}' passes through a symbolic link or reparse point.");

            var layoutOptions = new LocalFlowchartLayoutOptions(direction);
            var layout = LocalFlowchartLayoutEngine.Create(document, layoutOptions);
            WriteLayoutDiagnostics(layout, output, theme, document.ImportedBackground);
            if (RequiresTiling(format, tileSize, layout))
            {
                var selectedTileSize = tileSize ?? 4000;
                var selectedOverlap = tileSize is null ? 64 : overlap;
                var baseName = Path.GetFileNameWithoutExtension(outputPath);
                var directory = Path.GetDirectoryName(outputPath);
                var bundleDirectory = CombineRelative(directory, baseName);
                var manifestRelative = CombineRelative(bundleDirectory, baseName + ".tiles.json");
                var count = WriteTiledBundle(root, outputPath, bundleDirectory, baseName, manifestRelative,
                    layout, document, document.SourcePath, selectedTileSize, selectedOverlap, overwrite, theme);
                output.WriteLine(tileSize is null
                    ? $"The chart exceeded the single-PNG raster capacity; automatically created {count} PNG tiles with tile-local editable XML sidecars and one complete chart source."
                    : $"Created {count} PNG tiles with tile-local editable XML sidecars and one complete chart source.");
                output.WriteLine($"Tile manifest: {manifestRelative}");
                output.WriteLine($"Complete editable source: {CombineRelative(bundleDirectory, baseName + ".drawio")}");
            }
            else
            {
                var artifact = format == "png"
                    ? LocalFlowchartPngRenderer.Render(document, layoutOptions, theme)
                    : LocalFlowchartDrawioWriter.Write(document, layoutOptions, theme);
                if (format == "png")
                {
                    var sidecarRelative = Path.ChangeExtension(outputPath, ".drawio").Replace('\\', '/');
                    var sidecar = ResolveInside(root, sidecarRelative, "XML sidecar");
                    if (HasReparsePointAncestor(sidecar, root))
                        throw new ArgumentException($"XML sidecar '{sidecarRelative}' passes through a symbolic link or reparse point.");
                    AtomicWriteBundle(root,
                        [(destination, artifact, relativeOutput),
                         (sidecar, LocalFlowchartDrawioWriter.Write(document, layoutOptions, theme), sidecarRelative)], overwrite);
                    output.WriteLine($"Created editable source: {sidecarRelative}");
                }
                else AtomicWrite(root, destination, artifact, overwrite, relativeOutput);
                output.WriteLine($"Created diagram: {relativeOutput}");
            }
            output.WriteLine(summary);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or LocalFlowchartFormatException or System.Security.SecurityException)
        {
            error.WriteLine($"Unable to render diagram: {exception.Message}");
            return 1;
        }
    }

    private static string Describe(LocalFlowchartDocument document) => document.Kind switch
    {
        LocalFlowchartKind.Organization => $"This chart shows {document.Nodes.Count} people and {document.Edges.Count} reporting links. It makes team ownership and reporting paths easier to review. It reflects relationships written in the source, not a live HR system.",
        LocalFlowchartKind.Brainstorm => $"This chart groups {document.Nodes.Count} ideas into {document.Edges.Count} branches. It helps the team see themes and how suggestions connect. It reflects the supplied notes, not independently verified facts.",
        _ => $"This chart shows {document.Nodes.Count} workflow steps and {document.Edges.Count} connections. It maps the decisions and routes declared in the source so the team can see where work moves or loops back. It reflects the written description, not observed runtime behavior."
    };

    internal static void WriteLayoutDiagnostics(LocalFlowchartLayout layout, TextWriter output,
        ChartTheme? theme = null, string? importedBackground = null, bool importedDiagram = false)
    {
        if (layout.Diagnostics is not null)
            foreach (var diagnostic in layout.Diagnostics)
                output.WriteLine($"Layout diagnostic [{diagnostic.Code}]: {diagnostic.Message}");

        // Explicit themes replace imported connector and canvas colors during rendering.
        // Without one, check both connector strokes and visible endpoint arrowheads.
        if (theme is not null) return;
        var canvas = TryParseColor(importedBackground) ?? ChartThemeCatalog.Default.Canvas;
        var nodesById = layout.NodeIndex ?? layout.Nodes.ToDictionary(node => node.Node.Id, StringComparer.Ordinal);
        const int maximumDiagnosticExamples = 5;
        var lowContrast = 0;
        var lowContrastConnectorExamples = new List<string>(maximumDiagnosticExamples);
        foreach (var edge in layout.Edges)
        {
            var style = edge.Edge.ImportedStyle;
            if (style is null && !importedDiagram) continue;
            var stroke = StyleValue(style, "strokeColor");
            if (stroke?.Equals("none", StringComparison.OrdinalIgnoreCase) == true) continue;
            // The renderer falls back to the selected theme connector for missing,
            // "default", and unsupported imported color values.
            var connector = TryParseColor(stroke) ?? ChartThemeCatalog.Default.Connector;
            var opacity = LocalFlowchartPngRenderer.StyleStrokeOpacity(style);
            if (opacity <= 0) continue;
            var connectorOnCanvas = BlendColor(connector, canvas, opacity);
            var hasLowContrast = connectorOnCanvas.ContrastRatio(canvas) < 3;
            var endArrow = StyleValue(style, "endArrow");
            var startArrow = StyleValue(style, "startArrow");
            if (!hasLowContrast && !string.Equals(endArrow, "none", StringComparison.OrdinalIgnoreCase)
                && nodesById.TryGetValue(edge.Edge.ToId, out var target))
                hasLowContrast = ArrowMarkerHasLowContrast(style, "end", endArrow ?? "block", connector, opacity, target);
            if (!hasLowContrast && !string.IsNullOrEmpty(startArrow)
                && !string.Equals(startArrow, "none", StringComparison.OrdinalIgnoreCase)
                && nodesById.TryGetValue(edge.Edge.FromId, out var source))
                hasLowContrast = ArrowMarkerHasLowContrast(style, "start", startArrow, connector, opacity, source);
            if (hasLowContrast)
            {
                lowContrast++;
                if (lowContrastConnectorExamples.Count < maximumDiagnosticExamples)
                    lowContrastConnectorExamples.Add($"{edge.Edge.FromId}->{edge.Edge.ToId}");
            }
        }
        if (lowContrast > 0)
            output.WriteLine($"Layout diagnostic [low-contrast-connector]: {lowContrast} imported connector(s) have less than 3:1 contrast against the canvas or an endpoint node fill.{FormatExamples(lowContrastConnectorExamples, lowContrast)}");

        var lowContrastEdgeLabels = 0;
        var lowContrastEdgeLabelExamples = new List<string>(maximumDiagnosticExamples);
        foreach (var edge in layout.Edges)
        {
            if (string.IsNullOrWhiteSpace(edge.Edge.Label)) continue;
            var style = edge.Edge.ImportedStyle;
            if (style is null && !importedDiagram) continue;
            var opacity = double.TryParse(StyleValue(style, "opacity"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedOpacity) ? Math.Clamp(parsedOpacity, 0, 100) : 100;
            if (opacity <= 0) continue;
            var font = TryParseColor(StyleValue(style, "fontColor")) ?? ChartThemeCatalog.Default.EdgeLabelText;
            var backgroundValue = StyleValue(style, "labelBackgroundColor");
            var background = backgroundValue?.Equals("none", StringComparison.OrdinalIgnoreCase) == true
                ? canvas : TryParseColor(backgroundValue) ?? ChartThemeCatalog.Default.EdgeLabelBackground;
            var visibleBackground = BlendColor(background, canvas, opacity);
            var visibleText = BlendColor(font, visibleBackground, opacity);
            if (visibleText.ContrastRatio(visibleBackground) >= 4.5) continue;
            lowContrastEdgeLabels++;
            if (lowContrastEdgeLabelExamples.Count < maximumDiagnosticExamples)
                lowContrastEdgeLabelExamples.Add($"{edge.Edge.FromId}->{edge.Edge.ToId} ('{edge.Edge.Label}')");
        }
        if (lowContrastEdgeLabels > 0)
            output.WriteLine($"Layout diagnostic [low-contrast-edge-label]: {lowContrastEdgeLabels} imported edge label(s) have less than 4.5:1 contrast against their label background.{FormatExamples(lowContrastEdgeLabelExamples, lowContrastEdgeLabels)}");

        var lowContrastTextNodes = 0;
        var lowContrastOutlineNodes = 0;
        var lowContrastTextExamples = new List<string>(maximumDiagnosticExamples);
        var lowContrastOutlineExamples = new List<string>(maximumDiagnosticExamples);
        if (importedDiagram)
        {
            foreach (var node in layout.Nodes)
            {
                var (text, outline) = NodeHasLowContrast(node);
                if (text)
                {
                    lowContrastTextNodes++;
                    if (lowContrastTextExamples.Count < maximumDiagnosticExamples)
                        lowContrastTextExamples.Add($"{node.Node.Id} ('{node.Node.Label}')");
                }
                if (outline)
                {
                    lowContrastOutlineNodes++;
                    if (lowContrastOutlineExamples.Count < maximumDiagnosticExamples)
                        lowContrastOutlineExamples.Add($"{node.Node.Id} ('{node.Node.Label}')");
                }
            }
        }
        if (lowContrastTextNodes > 0 || lowContrastOutlineNodes > 0)
            output.WriteLine($"Layout diagnostic [low-contrast-node-style]: {lowContrastTextNodes} imported node label(s) have less than 4.5:1 contrast{FormatExamples(lowContrastTextExamples, lowContrastTextNodes)} {lowContrastOutlineNodes} imported outline(s) have less than 3:1 contrast{FormatExamples(lowContrastOutlineExamples, lowContrastOutlineNodes)}");

        (bool Text, bool Outline) NodeHasLowContrast(LocalFlowchartLayoutNode node)
        {
            var style = node.Node.ImportedStyle;
            var opacity = double.TryParse(StyleValue(style, "opacity"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedOpacity) ? Math.Clamp(parsedOpacity, 0, 100) : 100;
            if (opacity <= 0) return (false, false);

            var shapeColors = ChartThemeCatalog.Default.Shape(node.Node.Shape);
            var fillValue = StyleValue(style, "fillColor");
            var fill = fillValue?.Equals("none", StringComparison.OrdinalIgnoreCase) == true
                ? (ChartColor?)null : TryParseColor(fillValue) ?? shapeColors.Fill;
            var effectiveFill = fill is { } visibleFill ? BlendColor(visibleFill, canvas, opacity) : canvas;

            var strokeValue = StyleValue(style, "strokeColor");
            var hasStroke = strokeValue?.Equals("none", StringComparison.OrdinalIgnoreCase) != true;
            var stroke = hasStroke ? TryParseColor(strokeValue) ?? shapeColors.Stroke : (ChartColor?)null;
            var outlineLow = stroke is { } visibleStroke
                && (BlendColor(visibleStroke, canvas, opacity).ContrastRatio(effectiveFill) < 3
                    || BlendColor(visibleStroke, canvas, opacity).ContrastRatio(canvas) < 3);

            var fontValue = StyleValue(style, "fontColor");
            var text = TryParseColor(fontValue)
                ?? ChartThemeCatalog.Default.Text;
            var textLow = BlendColor(text, canvas, opacity).ContrastRatio(effectiveFill) < 4.5;
            return (textLow, outlineLow);
        }

        static byte Blend(byte ink, byte background, double opacity) =>
            (byte)Math.Round((ink * opacity + background * (100 - opacity)) / 100, MidpointRounding.AwayFromZero);

        bool ArrowheadHasLowContrast(ChartColor connector, double connectorOpacity, LocalFlowchartLayoutNode node)
        {
            var fillValue = StyleValue(node.Node.ImportedStyle, "fillColor");
            var fill = fillValue?.Equals("none", StringComparison.OrdinalIgnoreCase) == true
                ? canvas
                : TryParseColor(fillValue) ?? ChartThemeCatalog.Default.Shape(node.Node.Shape).Fill;
            var nodeOpacity = double.TryParse(StyleValue(node.Node.ImportedStyle, "opacity"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsedNodeOpacity) ? Math.Clamp(parsedNodeOpacity, 0, 100) : 100;
            fill = BlendColor(fill, canvas, nodeOpacity);
            return BlendColor(connector, fill, connectorOpacity).ContrastRatio(fill) < 3;
        }

        bool ArrowMarkerHasLowContrast(string? style, string end, string arrowType, ChartColor connector,
            double connectorOpacity, LocalFlowchartLayoutNode node)
        {
            var stroke = TryParseColor(StyleValue(style, end + "StrokeColor")) ?? connector;
            var fill = TryParseColor(StyleValue(style, end + "FillColor")) ?? connector;
            var rendersFill = !string.Equals(StyleValue(style, end + "Fill"), "0", StringComparison.Ordinal)
                && arrowType.ToLowerInvariant() is not ("open" or "openthin" or "async" or "openasync" or "cross" or "dash"
                    or "basedash" or "erone" or "ermany" or "manyoptional" or "erzerotomany" or "erzerotoone"
                    or "ermandone" or "eronetomany");
            return ArrowheadHasLowContrast(stroke, connectorOpacity, node)
                || rendersFill && ArrowheadHasLowContrast(fill, connectorOpacity, node);
        }

        static ChartColor BlendColor(ChartColor foreground, ChartColor background, double opacity) => opacity >= 100
            ? foreground
            : new ChartColor(Blend(foreground.Red, background.Red, opacity),
                Blend(foreground.Green, background.Green, opacity), Blend(foreground.Blue, background.Blue, opacity));

        static string FormatExamples(IReadOnlyList<string> examples, int total)
        {
            if (examples.Count == 0) return string.Empty;
            var additional = total > examples.Count ? $", and {total - examples.Count} more" : string.Empty;
            return $" Examples: {string.Join(", ", examples)}{additional}.";
        }

        static string? StyleValue(string? style, string key)
        {
            if (style is null) return null;
            var remaining = style.AsSpan();
            while (!remaining.IsEmpty)
            {
                var separator = remaining.IndexOf(';');
                var declaration = separator < 0 ? remaining : remaining[..separator];
                var assignment = declaration.IndexOf('=');
                var styleKey = assignment < 0 ? declaration : declaration[..assignment];
                if (styleKey.SequenceEqual(key.AsSpan()))
                    return assignment < 0 ? string.Empty : declaration[(assignment + 1)..].ToString();
                if (separator < 0) break;
                remaining = remaining[(separator + 1)..];
            }
            return null;
        }

        static ChartColor? TryParseColor(string? value)
        {
            if (value is not { Length: 7 } || value[0] != '#'
                || !byte.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red)
                || !byte.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green)
                || !byte.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
                return null;
            return new ChartColor(red, green, blue);
        }
    }

    private static int Invalid(TextWriter error, string message)
    {
        error.WriteLine(message);
        return 2;
    }

    internal static bool RequiresTiling(string format, int? requestedTileSize, LocalFlowchartLayout layout) =>
        format == "png" && (requestedTileSize is not null
            || !LocalFlowchartPngRenderer.FitsSingleRaster(layout.Width, layout.Height));

    internal static string ResolveInside(string root, string relativePath, string description)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new ArgumentException($"{description} path must be repository-relative.");
        var fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        var rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(rootPrefix, comparison))
            throw new ArgumentException($"{description} path must remain inside the selected repository.");
        return fullPath;
    }

    internal static bool HasReparsePointAncestor(string fullPath, string root)
    {
        var current = fullPath;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (true)
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
            if (string.Equals(current, root, comparison)) return false;
            current = Path.GetDirectoryName(current) ?? root;
        }
    }

    private static void AtomicWrite(string root, string destination, byte[] content, bool overwrite, string relativePath)
    {
        AtomicWriteBundle(root, [(destination, content, relativePath)], overwrite);
    }

    private static string CombineRelative(string? directory, string fileName) =>
        (string.IsNullOrEmpty(directory) ? fileName : Path.Combine(directory, fileName)).Replace('\\', '/');

    private static bool TiledBundleWouldOverwriteSource(string source, string root, string bundleDirectory,
        string baseName, LocalFlowchartLayout layout, int tileSize, int overlap)
    {
        var bundlePath = ResolveInside(root, bundleDirectory, "Tile bundle directory");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(source), bundlePath, comparison)) return false;

        var fileName = Path.GetFileName(source);
        if (string.Equals(fileName, baseName + ".drawio", comparison)) return true;

        var prefix = baseName + "-x";
        const string extension = ".drawio";
        if (!fileName.StartsWith(prefix, comparison) || !fileName.EndsWith(extension, comparison)) return false;
        var coordinates = fileName[prefix.Length..^extension.Length];
        var ySeparator = coordinates.IndexOf("-y", comparison);
        if (ySeparator <= 0
            || !int.TryParse(coordinates[..ySeparator], NumberStyles.None, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(coordinates[(ySeparator + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y))
            return false;
        if (!string.Equals(fileName,
                string.Create(CultureInfo.InvariantCulture, $"{baseName}-x{x:D7}-y{y:D7}.drawio"), comparison))
            return false;

        return IsTileStart(x, layout.Width, tileSize, overlap)
            && IsTileStart(y, layout.Height, tileSize, overlap);
    }

    private static bool IsTileStart(int origin, int length, int tileSize, int overlap)
    {
        if (origin == 0) return true;
        var step = tileSize - overlap;
        return origin > 0 && origin < length && origin % step == 0 && (long)origin + overlap < length;
    }

    private static long WriteTiledBundle(string root, string outputPath, string? relativeDirectory, string baseName,
        string manifestRelative, LocalFlowchartLayout layout, LocalFlowchartDocument document, string sourcePath,
        int tileSize, int overlap, bool overwrite, ChartTheme? theme)
    {
        var expectedArtifacts = EnumerateTileArtifactPaths(layout, relativeDirectory, baseName, tileSize, overlap, manifestRelative);
        var completeSourceRelative = CombineRelative(relativeDirectory, baseName + ".drawio");
        var bundleDirectory = ResolveInside(root, relativeDirectory ?? baseName, "Tile bundle directory");
        if (File.Exists(bundleDirectory))
            throw new IOException($"Tile bundle path '{relativeDirectory ?? baseName}' is an existing file.");
        if (HasReparsePointAncestor(bundleDirectory, root))
            throw new ArgumentException($"Tile bundle path '{relativeDirectory ?? baseName}' passes through a symbolic link or reparse point.");

        foreach (var artifact in expectedArtifacts)
        {
            var destination = ResolveInside(root, artifact.RelativePath, "Tile output");
            if (Directory.Exists(destination)) throw new IOException($"Output '{artifact.RelativePath}' is an existing directory.");
            if (File.Exists(destination) && !overwrite)
                throw new IOException($"Output '{artifact.RelativePath}' already exists. Supply --overwrite to replace it.");
            if (HasReparsePointAncestor(destination, root))
                throw new ArgumentException($"Output '{artifact.RelativePath}' passes through a symbolic link or reparse point.");
        }
        if (overwrite)
            foreach (var artifact in EnumeratePreviousTileArtifacts(root, bundleDirectory, relativeDirectory, baseName,
                         manifestRelative, layout, tileSize, overlap))
            {
                var destination = ResolveInside(root, artifact.RelativePath, "Previous tile output");
                if (Directory.Exists(destination))
                    throw new IOException($"Previous tile output '{artifact.RelativePath}' is an existing directory.");
                if (HasReparsePointAncestor(destination, root))
                    throw new ArgumentException($"Previous tile '{artifact.RelativePath}' passes through a symbolic link or reparse point.");
            }

        var outputDirectory = Path.GetDirectoryName(ResolveInside(root, outputPath, "Output"))!;
        Directory.CreateDirectory(outputDirectory);
        if (HasReparsePointAncestor(outputDirectory, root))
            throw new ArgumentException("Tile output directory passes through a symbolic link or reparse point.");
        var stageDirectory = Path.Combine(outputDirectory, $".brownpants-tiles-{Guid.NewGuid():N}");
        var backupDirectory = Path.Combine(stageDirectory, ".backups");
        Directory.CreateDirectory(stageDirectory);
        var preserveStageDirectory = false;
        try
        {
            var completeSourceStage = Path.Combine(stageDirectory, Path.GetFileName(completeSourceRelative));
            using (var xmlStream = new FileStream(completeSourceStage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 64 * 1024, FileOptions.SequentialScan))
                LocalFlowchartDrawioWriter.Write(document, layout, xmlStream, theme);
            var manifestName = Path.GetFileName(manifestRelative);
            var manifestPath = Path.Combine(stageDirectory, manifestName);
            long tileCount = 0;
            var spatialIndex = new LocalFlowchartSpatialIndex(layout);
            using (var manifestStream = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(manifestStream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                writer.WriteString("diagramId", document.Id);
                writer.WriteString("sourcePath", sourcePath);
                writer.WriteString("editableSource", completeSourceRelative);
                writer.WriteNumber("canvasWidth", layout.Width);
                writer.WriteNumber("canvasHeight", layout.Height);
                writer.WriteNumber("tileSize", tileSize);
                writer.WriteNumber("requestedOverlap", overlap);
                writer.WriteStartArray("tiles");
                var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            var overlappingEndpoints = LocalFlowchartPngRenderer.FindOverlappingEndpointMarkers(layout);
                foreach (var region in LocalFlowchartPngRenderer.EnumerateTileRegions(layout, tileSize, overlap))
                {
                    tileCount++;
                    var paths = TilePaths(relativeDirectory, baseName, region, tileSize, overlap);
                    var imageStage = Path.Combine(stageDirectory, Path.GetFileName(paths.Image));
                    var xmlStage = Path.Combine(stageDirectory, Path.GetFileName(paths.Xml));
                    File.WriteAllBytes(imageStage, LocalFlowchartPngRenderer.RenderTile(
                        layout, region, spatialIndex, theme, document.ImportedBackground,
                        overlappingEndpoints).Png);
                    using (var xmlStream = new FileStream(xmlStage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                               bufferSize: 16 * 1024, FileOptions.SequentialScan))
                        LocalFlowchartDrawioWriter.WriteTile(document, layout, spatialIndex, region, xmlStream, theme);
                    JsonSerializer.Serialize(writer, new LocalFlowchartTileManifestEntry(tileCount,
                        region.Y / (tileSize - overlap) + 1, region.X / (tileSize - overlap) + 1,
                        paths.Image, paths.Xml, region.X, region.Y, region.Width, region.Height,
                        region.X == 0 ? 0 : overlap, region.Y == 0 ? 0 : overlap), jsonOptions);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.Flush();
                manifestStream.Flush(flushToDisk: true);
            }

            Directory.CreateDirectory(backupDirectory);
            CommitTiledBundle(root, bundleDirectory, stageDirectory, backupDirectory,
                expectedArtifacts, relativeDirectory, baseName, manifestRelative, layout, tileSize, overlap,
                overwrite);
            return tileCount;
        }
        catch (TileBundleRollbackException)
        {
            preserveStageDirectory = true;
            throw;
        }
        finally
        {
            if (!preserveStageDirectory && Directory.Exists(stageDirectory))
                Directory.Delete(stageDirectory, recursive: true);
        }
    }

    private static IEnumerable<(string FileName, string RelativePath)> EnumerateTileArtifactPaths(
        LocalFlowchartLayout layout, string? relativeDirectory, string baseName, int tileSize, int overlap,
        string manifestRelative)
    {
        foreach (var region in LocalFlowchartPngRenderer.EnumerateTileRegions(layout, tileSize, overlap))
        {
            var paths = TilePaths(relativeDirectory, baseName, region, tileSize, overlap);
            yield return (Path.GetFileName(paths.Image), paths.Image);
            yield return (Path.GetFileName(paths.Xml), paths.Xml);
        }
        yield return (Path.GetFileName(manifestRelative), manifestRelative);
        var completeSourceRelative = CombineRelative(relativeDirectory, baseName + ".drawio");
        yield return (Path.GetFileName(completeSourceRelative), completeSourceRelative);
    }

    private static IEnumerable<(string FileName, string RelativePath)> EnumeratePreviousTileArtifacts(string root,
        string bundleDirectory, string? relativeDirectory, string baseName, string manifestRelative,
        LocalFlowchartLayout layout, int tileSize, int overlap, string? backupDirectory = null) =>
        TranslatePreviousManifestErrors(ReadPreviousTileArtifacts(root, bundleDirectory, relativeDirectory,
            baseName, manifestRelative, layout, tileSize, overlap, backupDirectory), manifestRelative);

    private static IEnumerable<(string FileName, string RelativePath)> TranslatePreviousManifestErrors(
        IEnumerable<(string FileName, string RelativePath)> artifacts, string manifestRelative)
    {
        using var enumerator = artifacts.GetEnumerator();
        while (true)
        {
            bool hasNext;
            try { hasNext = enumerator.MoveNext(); }
            catch (System.Text.Json.JsonException exception)
            {
                throw new IOException($"Existing tile manifest '{manifestRelative}' is invalid; move it before replacing this bundle.", exception);
            }
            if (!hasNext) yield break;
            yield return enumerator.Current;
        }
    }

    private static IEnumerable<(string FileName, string RelativePath)> ReadPreviousTileArtifacts(string root,
        string bundleDirectory, string? relativeDirectory, string baseName, string manifestRelative,
        LocalFlowchartLayout layout, int tileSize, int overlap, string? backupDirectory = null)
    {
        var originalManifestPath = ResolveInside(root, manifestRelative, "Previous tile manifest");
        var backupManifestPath = backupDirectory is null ? null : Path.Combine(backupDirectory,
            Path.GetFileName(manifestRelative));
        var manifestPath = backupManifestPath is not null && File.Exists(backupManifestPath)
            ? backupManifestPath : originalManifestPath;
        if (!File.Exists(manifestPath)) yield break;
        if (HasReparsePointAncestor(manifestPath, root))
            throw new ArgumentException($"Previous tile manifest '{manifestRelative}' passes through a symbolic link or reparse point.");

        var expectedBundle = Path.GetFullPath(bundleDirectory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var buffer = new byte[64 * 1024];
        var buffered = 0;
        var state = new System.Text.Json.JsonReaderState();
        var sawTiles = false;
        var sawTilesProperty = false;
        var endedTiles = false;
        var inTiles = false;
        var inTile = false;
        string? currentProperty = null;
        string? image = null;
        string? editableSource = null;
        using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: buffer.Length, FileOptions.SequentialScan);
        while (true)
        {
            var read = stream.Read(buffer, buffered, buffer.Length - buffered);
            var isFinalBlock = read == 0;
            buffered += read;
            var discovered = new List<(string FileName, string RelativePath)>();
            long consumed;
            {
                var reader = new System.Text.Json.Utf8JsonReader(buffer.AsSpan(0, buffered), isFinalBlock, state);
                while (reader.Read())
                {
                    if (reader.TokenType == System.Text.Json.JsonTokenType.PropertyName)
                    {
                        if (reader.CurrentDepth == 1 && !inTiles && !inTile)
                        {
                            currentProperty = reader.GetString();
                            if (currentProperty == "tiles")
                            {
                                if (sawTilesProperty) throw InvalidPreviousManifest(manifestRelative);
                                sawTilesProperty = true;
                            }
                        }
                        else if (reader.CurrentDepth == 3 && inTile)
                        {
                            currentProperty = reader.GetString();
                            if (currentProperty == "image") image = null;
                            else if (currentProperty == "editableSource") editableSource = null;
                        }
                        else currentProperty = null;
                        continue;
                    }

                    if (reader.TokenType == System.Text.Json.JsonTokenType.StartArray
                        && reader.CurrentDepth == 1 && !inTiles && currentProperty == "tiles")
                    {
                        if (sawTiles) throw InvalidPreviousManifest(manifestRelative);
                        sawTiles = true;
                        inTiles = true;
                        currentProperty = null;
                        continue;
                    }
                    if (reader.TokenType == System.Text.Json.JsonTokenType.EndArray
                        && reader.CurrentDepth == 1 && inTiles)
                    {
                        endedTiles = true;
                        inTiles = false;
                        continue;
                    }
                    if (reader.TokenType == System.Text.Json.JsonTokenType.StartObject
                        && reader.CurrentDepth == 2 && inTiles)
                    {
                        inTile = true;
                        image = null;
                        editableSource = null;
                        currentProperty = null;
                        continue;
                    }
                    if (inTiles && !inTile && reader.CurrentDepth == 2
                        && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
                        throw InvalidPreviousManifest(manifestRelative);
                    if (reader.TokenType == System.Text.Json.JsonTokenType.String
                        && reader.CurrentDepth == 3 && inTile)
                    {
                        var value = reader.GetString();
                        if (currentProperty == "image") image = value;
                        else if (currentProperty == "editableSource") editableSource = value;
                        currentProperty = null;
                        continue;
                    }
                    if (reader.TokenType != System.Text.Json.JsonTokenType.EndObject
                        || reader.CurrentDepth != 2 || !inTile) continue;
                    if (image is null || editableSource is null)
                        throw new IOException($"Existing tile manifest '{manifestRelative}' contains an invalid tile path; move it before replacing this bundle.");
                    AddPreviousPath(image);
                    AddPreviousPath(editableSource);
                    inTile = false;
                    currentProperty = null;
                }
                consumed = reader.BytesConsumed;
                state = reader.CurrentState;
            }
            foreach (var artifact in discovered) yield return artifact;
            if (consumed > 0)
            {
                var remaining = buffered - (int)consumed;
                buffer.AsSpan((int)consumed, remaining).CopyTo(buffer);
                buffered = remaining;
            }
            if (isFinalBlock) break;
            if (consumed == 0 && buffered == buffer.Length)
                throw new IOException($"Existing tile manifest '{manifestRelative}' contains an oversized JSON token; move it before replacing this bundle.");

            void AddPreviousPath(string relativePath)
            {
                var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);
                var candidate = ResolveInside(root, relative, "Previous tile output");
                var fileName = Path.GetFileName(candidate);
                if (!IsTileArtifactName(fileName, baseName)
                    || !string.Equals(Path.GetDirectoryName(candidate), expectedBundle, comparison))
                    throw new IOException($"Existing tile manifest '{manifestRelative}' contains a path outside this BrownPants tile bundle; move it before replacing this bundle.");
                if (IsExpectedTileArtifactName(fileName, baseName, layout, tileSize, overlap)
                    || !File.Exists(candidate)) return;
                if (HasReparsePointAncestor(candidate, root))
                    throw new ArgumentException($"Previous tile '{relative}' passes through a symbolic link or reparse point.");
                discovered.Add((fileName, CombineRelative(relativeDirectory, fileName)));
            }
        }
        if (!sawTiles || !endedTiles || inTile)
            throw new IOException($"Existing tile manifest '{manifestRelative}' has no valid tiles list; move it before replacing this bundle.");
    }

    private static IOException InvalidPreviousManifest(string manifestRelative) =>
        new($"Existing tile manifest '{manifestRelative}' has no valid tiles list; move it before replacing this bundle.");

    private static bool IsTileArtifactName(string fileName, string baseName)
    {
        var comparison = StringComparison.OrdinalIgnoreCase;
        var extension = fileName.EndsWith(".png", comparison) ? ".png"
            : fileName.EndsWith(".drawio", comparison) ? ".drawio" : null;
        if (extension is null) return false;
        var prefix = baseName + "-x";
        if (!fileName.StartsWith(prefix, comparison)) return false;
        var coordinates = fileName[prefix.Length..^extension.Length];
        var ySeparator = coordinates.IndexOf("-y", comparison);
        if (ySeparator <= 0
            || !int.TryParse(coordinates[..ySeparator], NumberStyles.None, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(coordinates[(ySeparator + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y))
            return false;
        return string.Equals(fileName,
            string.Create(CultureInfo.InvariantCulture, $"{baseName}-x{x:D7}-y{y:D7}{extension}"), comparison);
    }

    private static bool IsExpectedTileArtifactName(string fileName, string baseName,
        LocalFlowchartLayout layout, int tileSize, int overlap)
    {
        var comparison = StringComparison.OrdinalIgnoreCase;
        var extension = fileName.EndsWith(".png", comparison) ? ".png"
            : fileName.EndsWith(".drawio", comparison) ? ".drawio" : null;
        if (extension is null) return false;
        var prefix = baseName + "-x";
        if (!fileName.StartsWith(prefix, comparison)) return false;
        var coordinates = fileName[prefix.Length..^extension.Length];
        var ySeparator = coordinates.IndexOf("-y", comparison);
        if (ySeparator <= 0
            || !int.TryParse(coordinates[..ySeparator], NumberStyles.None, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(coordinates[(ySeparator + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y))
            return false;
        if (!string.Equals(fileName,
                string.Create(CultureInfo.InvariantCulture, $"{baseName}-x{x:D7}-y{y:D7}{extension}"), comparison))
            return false;
        return IsTileStart(x, layout.Width, tileSize, overlap)
            && IsTileStart(y, layout.Height, tileSize, overlap);
    }

    private static (string Image, string Xml) TilePaths(string? relativeDirectory, string baseName,
        LocalFlowchartPngRenderer.TileRegion region, int tileSize, int overlap)
    {
        var stem = $"{baseName}-x{region.X:D7}-y{region.Y:D7}";
        return (CombineRelative(relativeDirectory, stem + ".png"), CombineRelative(relativeDirectory, stem + ".drawio"));
    }

    private static void CommitTiledBundle(string root, string bundleDirectory,
        string stageDirectory, string backupDirectory,
        IEnumerable<(string FileName, string RelativePath)> expectedArtifacts,
        string? relativeDirectory, string baseName, string manifestRelative,
        LocalFlowchartLayout layout, int tileSize, int overlap, bool overwrite)
    {
        var bundleExisted = Directory.Exists(bundleDirectory);
        Directory.CreateDirectory(bundleDirectory);
        try
        {
            foreach (var artifact in expectedArtifacts)
            {
                var destination = ResolveInside(root, artifact.RelativePath, "Tile output");
                if (HasReparsePointAncestor(destination, root))
                    throw new ArgumentException($"Output '{artifact.RelativePath}' passes through a symbolic link or reparse point.");
                if (!File.Exists(destination)) continue;
                if (!overwrite) throw new IOException($"Output '{artifact.RelativePath}' already exists. Supply --overwrite to replace it.");
                File.Move(destination, Path.Combine(backupDirectory, artifact.FileName));
            }

            if (overwrite)
                foreach (var artifact in EnumeratePreviousTileArtifacts(root, bundleDirectory, relativeDirectory,
                             baseName, manifestRelative, layout, tileSize, overlap, backupDirectory))
                {
                    var destination = ResolveInside(root, artifact.RelativePath, "Previous tile output");
                    if (!File.Exists(destination)) continue;
                    if (HasReparsePointAncestor(destination, root))
                        throw new ArgumentException($"Previous tile '{artifact.RelativePath}' passes through a symbolic link or reparse point.");
                    File.Move(destination, Path.Combine(backupDirectory, artifact.FileName));
                }

            foreach (var artifact in expectedArtifacts)
            {
                var destination = ResolveInside(root, artifact.RelativePath, "Tile output");
                if (HasReparsePointAncestor(destination, root))
                    throw new ArgumentException($"Output '{artifact.RelativePath}' passes through a symbolic link or reparse point.");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(Path.Combine(stageDirectory, artifact.FileName), destination);
            }
        }
        catch (Exception commitFailure)
        {
            const int maximumRollbackFailureExamples = 8;
            var rollbackFailures = new List<string>(maximumRollbackFailureExamples);
            long rollbackFailureCount = 0;
            foreach (var artifact in expectedArtifacts)
            {
                try
                {
                    var destination = ResolveInside(root, artifact.RelativePath, "Tile output");
                    var backup = Path.Combine(backupDirectory, artifact.FileName);
                    var staged = Path.Combine(stageDirectory, artifact.FileName);
                    if (File.Exists(backup))
                    {
                        if (File.Exists(destination)) File.Delete(destination);
                        File.Move(backup, destination);
                    }
                    else if (!File.Exists(staged) && File.Exists(destination))
                    {
                        File.Delete(destination);
                    }
                }
                catch (Exception rollbackFailure)
                {
                    RecordRollbackFailure($"{artifact.RelativePath}: {rollbackFailure.Message}");
                }
            }
            if (overwrite)
            {
                try
                {
                    foreach (var artifact in EnumeratePreviousTileArtifacts(root, bundleDirectory, relativeDirectory,
                                 baseName, manifestRelative, layout, tileSize, overlap, backupDirectory))
                    {
                        var destination = ResolveInside(root, artifact.RelativePath, "Previous tile output");
                        var backup = Path.Combine(backupDirectory, artifact.FileName);
                        if (!File.Exists(backup)) continue;
                        if (File.Exists(destination)) File.Delete(destination);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Move(backup, destination);
                    }
                }
                catch (Exception rollbackFailure)
                {
                    RecordRollbackFailure($"Previous tiles: {rollbackFailure.Message}");
                }
            }
            if (rollbackFailureCount > 0)
                throw new TileBundleRollbackException(
                    $"Tile output failed and rollback was incomplete for {rollbackFailureCount:N0} operation(s); recovery files were retained at '{stageDirectory}'. "
                    + string.Join("; ", rollbackFailures), commitFailure);
            if (!bundleExisted && Directory.Exists(bundleDirectory) && !Directory.EnumerateFileSystemEntries(bundleDirectory).Any())
                Directory.Delete(bundleDirectory);
            throw;

            void RecordRollbackFailure(string message)
            {
                rollbackFailureCount++;
                if (rollbackFailures.Count < maximumRollbackFailureExamples) rollbackFailures.Add(message);
            }
        }
    }

    private sealed class TileBundleRollbackException(string message, Exception innerException)
        : IOException(message, innerException);

    private static void AtomicWriteBundle(string root,
        IReadOnlyList<(string Destination, byte[] Content, string RelativePath)> files, bool overwrite)
    {
        foreach (var file in files)
        {
            if (Directory.Exists(file.Destination))
                throw new IOException($"Output '{file.RelativePath}' is an existing directory.");
            if (File.Exists(file.Destination) && !overwrite)
                throw new IOException($"Output '{file.RelativePath}' already exists. Supply --overwrite to replace it.");
            if (HasReparsePointAncestor(file.Destination, root))
                throw new ArgumentException($"Output '{file.RelativePath}' passes through a symbolic link or reparse point.");
            Directory.CreateDirectory(Path.GetDirectoryName(file.Destination)!);
        }

        var staged = new List<(string Temporary, string Destination, string Backup, string RelativePath)>();
        var committed = false;
        try
        {
            foreach (var file in files)
            {
                var temporary = Path.Combine(Path.GetDirectoryName(file.Destination)!, $".brownpants-{Guid.NewGuid():N}.tmp");
                var backup = Path.Combine(Path.GetDirectoryName(file.Destination)!, $".brownpants-{Guid.NewGuid():N}.bak");
                staged.Add((temporary, file.Destination, backup, file.RelativePath));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(file.Content);
                    stream.Flush(flushToDisk: true);
                }
            }

            foreach (var file in staged)
            {
                if (HasReparsePointAncestor(file.Destination, root))
                    throw new ArgumentException($"Output '{file.RelativePath}' passes through a symbolic link or reparse point.");
                if (overwrite && File.Exists(file.Destination)) File.Move(file.Destination, file.Backup);
            }

            foreach (var file in staged)
            {
                if (HasReparsePointAncestor(file.Destination, root))
                    throw new ArgumentException($"Output '{file.RelativePath}' passes through a symbolic link or reparse point.");
                File.Move(file.Temporary, file.Destination);
            }
            committed = true;
        }
        catch (Exception commitFailure)
        {
            var rollbackFailures = new List<string>();
            foreach (var file in staged)
            {
                try
                {
                    if (File.Exists(file.Backup))
                    {
                        if (File.Exists(file.Destination)) File.Delete(file.Destination);
                        File.Move(file.Backup, file.Destination);
                    }
                    else if (!File.Exists(file.Temporary) && File.Exists(file.Destination))
                    {
                        File.Delete(file.Destination);
                    }
                }
                catch (Exception rollbackFailure)
                {
                    rollbackFailures.Add($"{file.RelativePath} (backup retained at '{file.Backup}'): {rollbackFailure.Message}");
                }
            }
            if (rollbackFailures.Count > 0)
                throw new IOException($"Output bundle failed and rollback was incomplete: {string.Join("; ", rollbackFailures)}", commitFailure);
            throw;
        }
        finally
        {
            foreach (var file in staged)
            {
                if (File.Exists(file.Temporary)) File.Delete(file.Temporary);
                if (committed && File.Exists(file.Backup)) File.Delete(file.Backup);
            }
        }
    }
}
