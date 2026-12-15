using System.Net;
using System.Text;
using System.Text.Json;

namespace BrownPants.Cli.Analysis;

internal sealed record ResearchLocation(string Path, int? Line, string Evidence, bool TestCandidate);
internal sealed record BugResearch(string Symptom, InvestigationReport Investigation,
    IReadOnlyList<ResearchLocation> Locations, IReadOnlyList<string> Questions, string ChartStatus);

internal static class BugResearchCommand
{
    internal const string Usage = "Usage: brownpants investigate <repository> --symptom <report> --clue <text> [--clue <text> ...] --output <new-directory> [--limit 1..10000] [--source <relative.cs|vb> --method <exact-symbol> --semantic [--depth 1..100]]";

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        var clues = new List<string>();
        var semantic = false;
        string? repository = null;
        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];
            if (option == "--semantic" && !semantic) semantic = true;
            else if (!option.StartsWith('-') && repository is null) repository = option;
            else if (option is "--source" or "--method" or "--output" or "--limit" or "--depth" or "--symptom" or "--clue")
            {
                if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(args[i]) || args[i].Any(char.IsControl))
                    return Invalid(error, $"Expected a single-line value for {option}.");
                if (option == "--clue") clues.Add(args[i]);
                else if (!flags.TryAdd(option, args[i])) return Invalid(error, $"Duplicate {option}.");
            }
            else return Invalid(error, $"Unexpected argument '{option}'.");
        }
        if (!flags.TryGetValue("--symptom", out var symptom) || symptom.Length > 2000
            || !flags.TryGetValue("--output", out var destination) || clues.Count is < 1 or > 20
            || clues.Any(clue => clue.Length > 1000))
            return Invalid(error, "Provide a symptom up to 2,000 characters, 1–20 clues up to 1,000 characters each and an output directory.");
        if (semantic != flags.ContainsKey("--method") || semantic != flags.ContainsKey("--source")
            || (!semantic && flags.ContainsKey("--depth")))
            return Invalid(error, "Provide --source, --method and --semantic together for charts. Imported MSBuild targets may execute.");
        if (!int.TryParse(flags.GetValueOrDefault("--limit", "100"), out var limit) || limit is < 1 or > 10000
            || !int.TryParse(flags.GetValueOrDefault("--depth", "2"), out var depth) || depth is < 1 or > 100)
            return Invalid(error, "Invalid investigation limit or chart depth.");
        try
        {
            var root = Path.GetFullPath(repository ?? ".");
            var path = FeatureChartPack.ValidateDestination(root, destination);
            var report = RepositoryInvestigator.Investigate(root, clues, limit) with { Root = "." };
            var locations = report.Clues.SelectMany(clue => clue.Matches.Select(match =>
                new ResearchLocation(match.Path, match.Line, "Literal match", match.IsTestCandidate))).ToList();
            var questions = new List<string>
            {
                "Which input, environment and steps reproduce the reported symptom?",
                "What result was expected, and what was observed instead?",
                "Which failing check demonstrates the discrepancy before a change?",
                "Which neighboring behaviors must still pass after the proposed change?"
            };
            foreach (var clue in report.Clues.Where(clue => clue.MatchCount == 0))
                questions.Add($"No match for “{clue.Clue}”. Is there another identifier or message to search?");
            var staging = Path.Combine(Path.GetDirectoryName(path)!, $".brownpants-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                var status = "No method selected. Source relationships have not been established.";
                if (semantic)
                {
                    var charts = Path.Combine(staging, "charts");
                    using var progress = new StringWriter();
                    output.WriteLine("Running local semantic analysis. Imported MSBuild targets may execute.");
                    var result = CallTreeDiagramCommand.Run(["pack", root, "--source", flags["--source"],
                        "--method", flags["--method"], "--semantic", "--output", Path.GetRelativePath(root, charts),
                        "--depth", depth.ToString(), "--limit", limit.ToString()], progress, error);
                    if (result != 0) return result;
                    using var stream = File.OpenRead(Path.Combine(charts, "index.json"));
                    using var index = JsonDocument.Parse(stream);
                    var source = index.RootElement.GetProperty("Source").GetString()!;
                    locations.Add(new(source, null, "Selected method", RepositoryScanner.IsTestPath(source)));
                    if (!report.Clues.SelectMany(clue => clue.Matches).Any(match => match.Path == source))
                        questions.Add("No retained clue matched the selected file. What connects this method to the symptom?");
                    foreach (var view in index.RootElement.GetProperty("Views").EnumerateArray())
                    {
                        var name = view.GetProperty("Name").GetString();
                        if (name is not ("callers" or "callees" or "flow")) continue;
                        if (view.GetProperty("Status").GetString() == "skipped")
                            questions.Add($"What other evidence can establish {name}? {view.GetProperty("Summary").GetString()}");
                        if (view.GetProperty("Sites") is not { ValueKind: JsonValueKind.Array } sites) continue;
                        foreach (var site in sites.EnumerateArray())
                        {
                            var file = site.GetProperty("Path").GetString()!;
                            locations.Add(new(file, site.GetProperty("Line").GetInt32(),
                                name == "callers" ? "Resolved caller site" : "Resolved outgoing call site", RepositoryScanner.IsTestPath(file)));
                        }
                    }
                    status = "Selected compiler symbol: " + flags["--method"] + ". Review the chart summaries for scope and gaps.";
                }
                else questions.Add("Which exact method and source file should be traced to investigate the symptom?");
                if (!locations.Any(location => location.TestCandidate))
                    questions.Add("No test path was identified. Where should a regression check live?");
                var research = new BugResearch(symptom, report, locations.Distinct().OrderBy(item => item.Path, StringComparer.Ordinal)
                    .ThenBy(item => item.Line).ThenBy(item => item.Evidence, StringComparer.Ordinal).ToArray(), questions, status);
                File.WriteAllBytes(Path.Combine(staging, "index.json"),
                    JsonSerializer.SerializeToUtf8Bytes(new { SchemaVersion = 1, Research = research, Charts = semantic ? "charts/index.json" : null },
                        new JsonSerializerOptions { WriteIndented = true }));
                File.WriteAllText(Path.Combine(staging, "index.html"), Render(research, semantic));
                Directory.Move(staging, path);
                output.WriteLine($"Bug research: {Path.GetRelativePath(root, path).Replace('\\', '/')}/index.html");
                return 0;
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            error.WriteLine($"Unable to prepare bug research. {ex.Message}");
            return 1;
        }
    }

    private static string Render(BugResearch research, bool charts)
    {
        static string Encode(string value) => WebUtility.HtmlEncode(value);
        var html = new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>BrownPants · Bug research</title><style>
            body{font:1rem/1.55 system-ui;color:#172c42;background:#f4f7fb;margin:2rem auto;width:92%;max-width:66rem;overflow-wrap:anywhere}
            h1{font-size:1.65rem;line-height:1.3}h2{font-size:1.15rem;margin-top:0}a,summary{color:#005b88}
            section{background:white;padding:1.25rem;border:1px solid #ccd6e2;border-radius:.75rem;margin:1rem 0}
            summary{cursor:pointer}li,details{margin:.45rem 0}nav{display:flex;gap:1rem;flex-wrap:wrap}
            </style><body><nav><strong>BrownPants · Bug research</strong><a href="index.json">JSON evidence</a></nav>
            """);
        html.Append($"<h1>{Encode(research.Symptom)}</h1><p>Reported symptom. Reproduction, cause and fix remain unconfirmed.</p>");
        html.Append($"<section><h2>Trace the behavior</h2><p>{Encode(research.ChartStatus)}</p>");
        if (charts)
            html.Append("<nav><a href=\"charts/index.html\">All charts and limits</a><a href=\"charts/index.json\">Compiler evidence</a></nav>");
        html.Append("</section><section><h2>Clues</h2>");
        foreach (var clue in research.Investigation.Clues)
        {
            html.Append($"<details><summary>{Encode(clue.Clue)} · {clue.Matches.Count} of {clue.MatchCount} matches</summary><ul>");
            foreach (var match in clue.Matches)
                html.Append($"<li><code>{Encode(match.Path)}{(match.Line is int line ? $":{line}" : "")}</code> · {match.Kind}</li>");
            html.Append("</ul></details>");
        }
        html.Append($"<p>Skipped or unreadable files: {research.Investigation.ReadIssueCount}. Literal matches are navigation clues.</p></section>");
        foreach (var tests in new[] { false, true })
        {
            var groups = research.Locations.Where(item => item.TestCandidate == tests).GroupBy(item => item.Path).ToArray();
            html.Append($"<section><h2>{(tests ? "Test candidates" : "Files to inspect")} ({groups.Length})</h2>");
            if (groups.Length == 0) html.Append("<p>No candidates in the retained evidence.</p>");
            foreach (var group in groups.Take(25))
            {
                html.Append($"<details><summary>{Encode(group.Key)}</summary><ul>");
                foreach (var item in group)
                    html.Append($"<li>{item.Evidence}{(item.Line is int line ? $" · line {line}" : "")}</li>");
                html.Append("</ul></details>");
            }
            if (groups.Length > 25) html.Append("<p>Showing the first 25 files. See the JSON evidence for the full retained list.</p>");
            html.Append("</section>");
        }
        html.Append("<section><h2>Before proposing a fix</h2><ol>");
        foreach (var question in research.Questions) html.Append($"<li>{Encode(question)}</li>");
        return html.Append("</ol></section></body></html>").ToString();
    }

    private static int Invalid(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return 2;
    }
}
