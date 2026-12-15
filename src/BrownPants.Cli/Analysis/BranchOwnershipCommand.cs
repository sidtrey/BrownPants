using System.Net;
using System.Text;
using System.Text.Json;

namespace BrownPants.Cli.Analysis;

internal static class BranchOwnershipCommand
{
    internal const string Usage = "Usage: brownpants chart ownership <repository> (--base <local-ref> | --changed <path> ...) --output <new-directory> [--history 0..500] [--limit 1..10000] [--theme <name> | --theme-file <path>]";

    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            output.WriteLine(Usage);
            output.WriteLine("Compare committed paths from the merge base to HEAD using CODEOWNERS from the base ref.");
            output.WriteLine("Alternatively repeat --changed to use checkout rules without Git. Defaults to 200 paths and 50 non-merge commits.");
            return 0;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var paths = new List<string>();
        for (var i = 1; i < args.Length; i += 2)
        {
            var option = args[i];
            if (option is not ("--changed" or "--base" or "--output" or "--history" or "--limit" or "--theme" or "--theme-file")
                || i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return Invalid(error, $"Invalid option or missing value for '{option}'.");
            if (option == "--changed") paths.Add(args[i + 1]);
            else if (!values.TryAdd(option, args[i + 1])) return Invalid(error, $"Duplicate option {option}.");
        }
        var revision = values.GetValueOrDefault("--base");
        if ((revision is null) == (paths.Count == 0) || !values.TryGetValue("--output", out var destination))
            return Invalid(error, "Provide --output and either --base or at least one --changed path.");
        if (revision is null && values.ContainsKey("--history")) return Invalid(error, "--history requires --base.");
        if (!int.TryParse(values.GetValueOrDefault("--history", "50"), out var depth) || depth is < 0 or > 500
            || !int.TryParse(values.GetValueOrDefault("--limit", "200"), out var limit) || limit is < 1 or > 10000)
            return Invalid(error, "Expected --history 0..500 and --limit 1..10000.");
        if (values.ContainsKey("--theme") && values.ContainsKey("--theme-file"))
            return Invalid(error, "Choose one theme source.");
        try
        {
            var root = Path.GetFullPath(args[0]);
            if (!Directory.Exists(root)) throw new ArgumentException("Repository directory not found.");
            var folder = FeatureChartPack.ValidateDestination(root, destination);
            var theme = ChartThemeParser.Select(root, values.GetValueOrDefault("--theme"), values.GetValueOrDefault("--theme-file"));
            var report = BranchOwnershipAnalyzer.Analyze(root, revision, paths, limit, depth);
            var summary = $"{report.Paths.Count} of {report.ChangedPathCount} changed paths shown. " +
                $"{report.Paths.Count(item => item.Owners.Length > 0)} have matching owner declarations.";
            var staging = Path.Combine(Path.GetDirectoryName(folder)!, $".brownpants-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                if (report.Paths.Count > 0)
                {
                    var code = LocalFlowchartCommand.WriteGeneratedDocument(staging, "ownership.png", "png",
                        Chart(report), LocalFlowchartDirection.LeftToRight, null, 64, false, summary, output, error, theme);
                    if (code != 0) return code;
                }
                else output.WriteLine("No committed changes in the comparison. Chart skipped.");
                File.WriteAllBytes(Path.Combine(staging, "index.json"),
                    JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions { WriteIndented = true }));
                File.WriteAllText(Path.Combine(staging, "index.html"), FeatureChartPack.OwnershipOverview(staging, report, summary));
                Directory.Move(staging, folder);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
            foreach (var note in report.Notes) output.WriteLine(note);
            output.WriteLine($"Ownership review: {Path.GetRelativePath(root, folder).Replace('\\', '/')}/index.html");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or LocalFlowchartFormatException or System.Security.SecurityException)
        {
            error.WriteLine("Unable to create ownership chart. " + ex.Message);
            return 1;
        }
    }

    private static int Invalid(TextWriter error, string message)
    {
        error.WriteLine(message);
        error.WriteLine(Usage);
        return 2;
    }

    private static LocalFlowchartDocument Chart(BranchOwnershipReport report)
    {
        var nodes = new List<LocalFlowchartNode>();
        var edges = new List<LocalFlowchartEdge>();
        void Add(string? parent, string label, string details, LocalFlowchartNodeShape shape, int line = 1)
        {
            var id = $"n{nodes.Count}";
            nodes.Add(new(id, shape, Shorten(label, LocalFlowchartParser.MaximumLabelLength), line,
                nodes.Count, Shorten(details, LocalFlowchartParser.MaximumDetailsLength)));
            if (parent is not null) edges.Add(new(parent, id, null, line, edges.Count));
        }
        var coverage = report.Paths.Count == report.ChangedPathCount ? Count(report.Paths.Count)
            : $"{report.Paths.Count} of {report.ChangedPathCount} paths";
        if (report.RulesPath is null) coverage += " - No CODEOWNERS";
        Add(null, $"{coverage} - {report.Branch ?? "Manual list"}",
            $"Base: {report.BaseCommit}\nMerge base: {report.MergeBase}\nHead: {report.HeadCommit}", LocalFlowchartNodeShape.Start);
        foreach (var area in Areas(report))
        {
            var name = area.Key == "." ? "Repository root" : area.Key;
            foreach (var group in area.GroupBy(item => string.Join(" ", item.Owners)))
            {
                var assigned = group.Key.Length > 0;
                var label = report.RulesPath is null ? "" : " - " + (assigned ? group.Key : "No owner listed");
                var details = $"{name}{label}\n" + string.Join('\n', group.Select(item => item.RuleLine is int line
                    ? $"{item.Path} - {report.RulesPath}:{line}" : item.Path));
                Add("n0", $"{Count(group.Count())} - {Shorten(name, 36)}{label}", details,
                    assigned ? LocalFlowchartNodeShape.InputOutput : LocalFlowchartNodeShape.Process, group.First().RuleLine ?? 1);
            }
        }
        return new("ownership", report.RulesPath ?? "index.json", nodes, edges);
    }

    private static string Count(int count) => count == 1 ? "1 path" : $"{count} paths";

    private static IEnumerable<IGrouping<string, OwnedPath>> Areas(BranchOwnershipReport report) =>
        report.Paths.GroupBy(path => path.Area).OrderByDescending(area => area.Count()).ThenBy(area => area.Key, StringComparer.Ordinal);

    private static string Shorten(string value, int maximum)
    {
        var clean = string.Concat(value.EnumerateRunes().Select(rune => Rune.IsControl(rune) ? " " : rune.ToString()));
        if (clean.Length <= maximum) return clean;
        var end = maximum - 3;
        if (char.IsHighSurrogate(clean[end - 1])) end--;
        return clean[..end] + "...";
    }

    internal static void AppendEvidence(StringBuilder html, BranchOwnershipReport report)
    {
        static string Encode(string value) => WebUtility.HtmlEncode(value);
        if (report.HeadCommit is not null)
            html.Append($"<p>Base <code>{report.BaseCommit}</code><br>Merge base <code>{report.MergeBase}</code><br>HEAD <code>{report.HeadCommit}</code></p>");
        foreach (var area in Areas(report))
        {
            var name = area.Key == "." ? "Repository root" : area.Key;
            html.Append($"<details><summary><progress value=\"{area.Count()}\" max=\"{report.Paths.Count}\"></progress> {Encode(name)} · {Count(area.Count())}</summary>");
            var projects = area.First().ProjectCandidates;
            if (projects.Length > 0) html.Append($"<p>Project candidates · {Encode(string.Join(", ", projects))}</p>");
            var authors = area.SelectMany(item => item.History).DistinctBy(change => change.Commit)
                .GroupBy(change => change.Author).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{Encode(group.Key)} ({group.Count()})").ToArray();
            if (authors.Length > 0)
                html.Append($"<p>Historical authors by distinct commits · {string.Join(", ", authors)}</p>");
            html.Append("<ul>");
            foreach (var item in area)
            {
                var owners = item.Owners.Length == 0 ? "No declared owner" : string.Join(", ", item.Owners);
                html.Append($"<li><code>{Encode(item.Path)}</code><br>{Encode(owners)}");
                if (item.RuleLine is int line)
                    html.Append($" · {Encode(report.RulesPath!)}:{line} <code>{Encode(item.Pattern!)}</code>");
                if (item.History.Count > 0)
                    html.Append("<br>Historical activity · " + string.Join(", ", item.History.Select(change =>
                        $"{Encode(change.Author)} ({Encode(change.Commit[..Math.Min(10, change.Commit.Length)])})")));
                html.Append("</li>");
            }
            html.Append("</ul></details>");
        }
    }
}
