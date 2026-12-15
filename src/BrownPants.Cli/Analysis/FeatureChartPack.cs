using System.Net;
using System.Text;
using System.Text.Json;

namespace BrownPants.Cli.Analysis;

internal static class FeatureChartPack
{
    internal static readonly string[] ViewNames =
        ["all", "callers", "callees", "flow", "errors", .. FocusedChartView.All.Select(view => view.Name)];

    private sealed record Branch(string From, string To, string? Outcome, string Path, int Line, string? Semantics);
    private sealed record View(string Name, string Status, string Summary, string[] Files,
        IReadOnlyList<ChartCallSite>? Sites = null, IReadOnlyList<Branch>? Branches = null);

    internal static string ValidateDestination(string root, string relative)
    {
        var path = Path.TrimEndingDirectorySeparator(LocalFlowchartCommand.ResolveInside(root, relative, "Chart pack"));
        if (LocalFlowchartCommand.HasReparsePointAncestor(path, root) || Path.Exists(path))
            throw new ArgumentException("Choose a new chart pack directory inside the repository without symbolic links.");
        return path;
    }

    internal static int Write(string root, string destination, CSharpSemanticAnalysis semantic, string source,
        string method, int depth, int limit, string format, LocalFlowchartDirection direction, int? tileSize,
        int overlap, ChartTheme? theme, TextWriter output, string selection)
    {
        bool Wants(string name) => selection == "all" || selection == name;
        var path = ValidateDestination(root, destination);
        var graphs = new Dictionary<bool, CallTreeDiagramResult>();
        CallTreeDiagramResult Graph(bool incoming)
        {
            if (!graphs.TryGetValue(incoming, out var graph))
            {
                graph = CallTreeDiagramAnalyzer.Analyze(semantic, source, method, depth, limit,
                    outgoing: !incoming, compact: true);
                graphs.Add(incoming, graph);
            }
            return graph;
        }
        if (selection is "flow" or "errors" && semantic.RequestedControlFlow is null)
            throw new LocalFlowchartFormatException("No compiler control-flow graph was found. Verify the source path and exact method symbol.");
        var views = new List<View>();
        var staging = Path.Combine(Path.GetDirectoryName(path)!, $".brownpants-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            void Render(string name, LocalFlowchartDocument document, string summary, IReadOnlyList<ChartCallSite>? sites = null)
            {
                using var report = new StringWriter();
                using var failure = new StringWriter();
                var code = LocalFlowchartCommand.WriteGeneratedDocument(staging, $"{name}.{format}", format,
                    document, direction, tileSize, overlap, false, summary, report, failure, theme);
                if (code != 0) throw new LocalFlowchartFormatException($"{name}: {failure.ToString().Trim()}");
                var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(staging, file).Replace('\\', '/'))
                    .Where(file => file.StartsWith(name + ".", StringComparison.Ordinal)
                        || file.StartsWith(name + "/", StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal).ToArray();
                var branches = name is "flow" or "errors" ? document.Edges.Select(edge =>
                    new Branch(edge.FromId, edge.ToId, edge.Label, document.SourcePath, edge.SourceLine, edge.Details)).ToArray() : null;
                views.Add(new(name, "generated", summary, files, sites, branches));
                output.Write(report);
            }

            foreach (var name in new[] { "callers", "callees" }.Where(Wants))
            {
                var result = Graph(name == "callers");
                var gaps = result.IsComplete ? "" : " Partial analysis. " + string.Join(" ", result.Limitations);
                if (result.Document.Edges.Count == 0)
                {
                    views.Add(new(name, "skipped", $"No resolved {name} in the retained graph." + gaps, []));
                    continue;
                }
                var summary = $"Direct {name}: {result.DirectCallerCount}. Transitive {name}: {result.TransitiveCallerCount}. Depth limit: {depth}.";
                if (name == "callers")
                    summary += $" Test-path candidates: {result.TestCandidateCount}. Execution and coverage are unknown.";
                Render(name, result.Document, summary + gaps, result.Sites);
            }

            foreach (var focus in FocusedChartView.All.Where(focus => Wants(focus.Name)))
            {
                var graph = Graph(focus.Incoming);
                var (document, sites, matches) = focus.Select(graph);
                var gaps = graph.IsComplete ? "" : " Partial analysis. " + string.Join(" ", graph.Limitations);
                if (matches == 0)
                    views.Add(new(focus.Name, "skipped", "No matching call sites in the retained graph. " + focus.Scope + gaps, []));
                else
                    Render(focus.Name, document, $"Matching call sites: {matches}. " + focus.Scope + gaps, sites);
            }

            if (Wants("flow") || Wants("errors"))
            {
                MethodControlFlowDiagramResult? flow = null;
                try
                {
                    flow = MethodControlFlowDiagramAnalyzer.Create(semantic.RequestedControlFlow
                        ?? throw new LocalFlowchartFormatException("No compiler control-flow graph was available for this method."));
                }
                catch (LocalFlowchartFormatException exception)
                {
                    foreach (var name in new[] { "flow", "errors" }.Where(Wants))
                        views.Add(new(name, "skipped", exception.Message, []));
                }
                if (flow is not null)
                {
                    if (Wants("flow")) Render("flow", flow.Document, flow.Summary);
                    if (Wants("errors"))
                    {
                        var exits = flow.Document.Edges.Where(edge => edge.Label is "throw" or "rethrow" or "exception handling" or "terminate")
                            .Select(edge => edge.ToId).ToHashSet(StringComparer.Ordinal);
                        if (exits.Count == 0)
                            views.Add(new("errors", "skipped", "No explicit exception or termination exits in this method's compiler graph. Implicit failures are unknown.", []));
                        else
                        {
                            var nodes = flow.Document.Nodes.Select(node => exits.Contains(node.Id)
                                ? node with { Shape = LocalFlowchartNodeShape.Hexagon } : node).ToArray();
                            Render("errors", flow.Document with { Id = "errors", Nodes = nodes },
                                "Hexagons mark explicit exception and termination exits. Normal branches remain visible for comparison. " + flow.Summary);
                        }
                    }
                }
            }
            var manifest = new
            {
                SchemaVersion = 1, Source = source, Method = method, Depth = depth, Limit = limit,
                Scope = "Static compiler bindings and method control flow. Runtime selection, implicit exceptions and test execution are unknown.",
                Views = views
            };
            File.WriteAllBytes(Path.Combine(staging, "index.json"),
                JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(staging, "index.html"), Overview(staging, source, method, manifest.Scope, views));
            Directory.Move(staging, path);
            foreach (var skipped in views.Where(view => view.Status == "skipped"))
                output.WriteLine($"Skipped {skipped.Name}: {skipped.Summary}");
            output.WriteLine($"Chart pack: {Path.GetRelativePath(root, path).Replace('\\', '/')}/index.html");
            return 0;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal static string OwnershipOverview(string staging, BranchOwnershipReport report, string summary)
    {
        var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(staging, file).Replace('\\', '/'))
            .Where(file => file.StartsWith("ownership", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        return Overview(staging, report.RulesPath ?? "No ownership file",
            report.Branch ?? "Manual change review", summary,
            [new View("ownership", "generated", string.Join(" ", report.Notes), files)], report);
    }

    private static string Overview(string staging, string source, string method, string scope, IEnumerable<View> views,
        BranchOwnershipReport? ownership = null)
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>BrownPants · Change review</title>
            <style>
            body{margin:2rem auto;padding:0 4%;max-width:76rem;background:#f3f6fa;color:#182941;font:1rem/1.55 system-ui;overflow-wrap:anywhere}
            section{background:white;border:1px solid #ccd6e2;border-radius:12px;margin:1.5rem 0;padding:1.25rem}
            h1,h2{line-height:1.2;margin:0 0 .75rem}h1{font-size:1.4rem}h2{font-size:1.2rem}
            a{color:#005b88;text-underline-offset:3px}nav{display:flex;flex-wrap:wrap;gap:1rem}
            figure{overflow:auto;max-height:75vh;margin:1rem 0 0}img{display:block;max-width:100%;height:auto;margin:auto}
            .canvas{position:relative;width:min(100%,var(--width));aspect-ratio:var(--ratio)}
            .canvas img{position:absolute;max-width:none}
            .actual:checked~figure .canvas{width:var(--width)}
            .actual:checked~figure>a img{max-width:none}
            label{cursor:pointer}input{margin:1rem .45rem 0 0}
            figure:focus-visible,section:target{outline:3px solid #146892;outline-offset:4px}
            details{margin-top:1rem}summary{cursor:pointer;color:#005b88;font-weight:600}
            li,dd{margin-bottom:.75rem}dd{margin-left:0}
            header{display:flex;align-items:center;justify-content:space-between;margin-bottom:1.5rem}
            header strong{letter-spacing:.04em}header strong:before{content:"";display:inline-block;width:.72rem;height:.72rem;background:#087568;border-radius:50%;margin-right:.5rem}
            nav[aria-label]{gap:.45rem}nav[aria-label] a{padding:.25rem .7rem;background:#e1ecf6;border-radius:5px;text-decoration:none}
            nav[aria-label] a:hover{background:#c9dfef}section nav{font-size:.9rem}
            section:target{scroll-margin-top:1rem}figure{border-radius:6px}code{font-size:.9rem}
            </style><body><header><strong>BrownPants</strong><a href="index.json">JSON manifest</a></header>
            """);
        html.Append($"<h1>{WebUtility.HtmlEncode(method)}</h1><code>{WebUtility.HtmlEncode(source)}</code><p>{WebUtility.HtmlEncode(scope)}</p>");
        var generated = views.Where(view => view.Status == "generated").ToArray();
        var skipped = views.Where(view => view.Status == "skipped").ToArray();
        html.Append("<nav aria-label=\"Jump to view\">");
        foreach (var view in generated)
            html.Append($"<a href=\"#{view.Name}\">{(view.Name == "qa" ? "QA" : char.ToUpperInvariant(view.Name[0]) + view.Name[1..])}</a>");
        if (skipped.Length > 0)
            html.Append($"<a href=\"#skipped\">Skipped ({skipped.Length})</a>");
        html.Append("</nav>");
        foreach (var view in generated)
        {
            var title = view.Name switch
            {
                "callers" => "Who calls this method?",
                "callees" => "What does it call?",
                "flow" => "Which decisions change the outcome?",
                "errors" => "Where can this method throw or terminate?",
                "ownership" => "Which areas changed and who is listed for review?",
                _ => FocusedChartView.All.Single(focus => focus.Name == view.Name).Title
            };
            html.Append($"<section id=\"{view.Name}\"><h2>{title}</h2><p>{WebUtility.HtmlEncode(view.Summary)}</p>");
            html.Append("<nav>");
            foreach (var file in view.Files.Where(file => !file.Contains('/') || file.EndsWith(".tiles.json", StringComparison.Ordinal)
                || file.EndsWith("/" + view.Name + ".drawio", StringComparison.Ordinal)))
                html.Append($"<a href=\"{WebUtility.HtmlEncode(file)}\">{WebUtility.HtmlEncode(Path.GetFileName(file))}</a>");
            html.Append("</nav>");
            var images = view.Files.Where(file => file.EndsWith(".png", StringComparison.Ordinal)).ToArray();
            if (images.Length > 0)
            {
                html.Append($"<input class=\"actual\" type=\"checkbox\" id=\"size-{view.Name}\"><label for=\"size-{view.Name}\">Actual size</label>");
                html.Append($"<figure tabindex=\"0\" aria-label=\"{view.Name} chart, scroll to explore\">");
                var manifest = view.Files.SingleOrDefault(file => file.EndsWith(".tiles.json", StringComparison.Ordinal));
                if (manifest is null)
                {
                    var preview = WebUtility.HtmlEncode(images[0]);
                    html.Append($"<a href=\"{preview}\"><img loading=\"lazy\" src=\"{preview}\" alt=\"{view.Name} chart, open at full size\"></a></figure>");
                }
                else
                {
                    using var stream = File.OpenRead(Path.Combine(staging, manifest));
                    var tiles = JsonSerializer.Deserialize<LocalFlowchartTileManifest>(stream, JsonSerializerOptions.Web)
                        ?? throw new LocalFlowchartFormatException("Unable to read generated tile positions.");
                    AppendTiles(html, tiles);
                }
            }
            if (view.Sites is { Count: > 0 } sites)
            {
                html.Append($"<details><summary>Source locations ({sites.Count})</summary><ol>");
                foreach (var site in sites)
                {
                    var location = $"{site.Path}:{site.Line}" + (site.Column is int column ? $":{column}" : "");
                    html.Append($"<li><strong>{WebUtility.HtmlEncode(location)}</strong> · hop {site.Hop}{(site.Signals == ChartSignal.None ? "" : " · " + site.Signals)}<br><code>{WebUtility.HtmlEncode(site.Caller)} → {WebUtility.HtmlEncode(site.Target)}</code></li>");
                }
                html.Append("</ol></details>");
            }
            if (view.Branches is { Count: > 0 } branches)
            {
                html.Append($"<details><summary>Compiler branches ({branches.Count})</summary><ol>");
                foreach (var branch in branches)
                {
                    var outcome = string.IsNullOrEmpty(branch.Outcome) ? "continue" : branch.Outcome;
                    html.Append($"<li><strong>{WebUtility.HtmlEncode(branch.Path)}:{branch.Line}</strong> · {WebUtility.HtmlEncode(outcome)}<br>");
                    html.Append($"<code>{WebUtility.HtmlEncode(branch.From)} → {WebUtility.HtmlEncode(branch.To)}</code> · {WebUtility.HtmlEncode(branch.Semantics)}</li>");
                }
                html.Append("</ol></details>");
            }
            if (ownership is not null) BranchOwnershipCommand.AppendEvidence(html, ownership);
            html.Append("</section>");
        }
        if (skipped.Length > 0)
        {
            html.Append("<section id=\"skipped\"><h2>Skipped views</h2><dl>");
            foreach (var view in skipped)
                html.Append($"<dt><strong>{view.Name}</strong></dt><dd>{WebUtility.HtmlEncode(view.Summary)}</dd>");
            html.Append("</dl></section>");
        }
        return html.Append("</body></html>").ToString();
    }

    private static void AppendTiles(StringBuilder html, LocalFlowchartTileManifest manifest)
    {
        static string Percent(int value, int extent) =>
            (100m * value / extent).ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) + "%";

        var width = manifest.CanvasWidth;
        var height = manifest.CanvasHeight;
        html.Append($"<div class=\"canvas\" style=\"--width:{width}px;--ratio:{width}/{height}\">");
        foreach (var tile in manifest.Tiles)
        {
            var image = WebUtility.HtmlEncode(tile.Image);
            var position = $"left:{Percent(tile.X, width)};top:{Percent(tile.Y, height)};width:{Percent(tile.Width, width)};height:{Percent(tile.Height, height)}";
            html.Append($"<a href=\"{image}\"><img loading=\"lazy\" style=\"{position}\" src=\"{image}\" alt=\"Row {tile.Row}, column {tile.Column}\"></a>");
        }
        html.Append($"</div></figure><details><summary>Individual tiles ({manifest.Tiles.Count})</summary><ol>");
        foreach (var tile in manifest.Tiles)
            html.Append($"<li>Row {tile.Row}, column {tile.Column} · <a href=\"{WebUtility.HtmlEncode(tile.Image)}\">PNG</a> · <a href=\"{WebUtility.HtmlEncode(tile.EditableSource)}\">Editable source</a></li>");
        html.Append("</ol></details>");
    }

}
