namespace BrownPants.Cli.Analysis;

internal sealed record HistoricalChange(string Commit, string Author);
internal sealed record OwnedPath(string Path, string Area, string[] ProjectCandidates, int? RuleLine,
    string? Pattern, string[] Owners, IReadOnlyList<HistoricalChange> History);
internal sealed record BranchOwnershipReport(string? Branch, string? BaseCommit, string? MergeBase,
    string? HeadCommit, string? RulesPath, int HistoryDepth, int ChangedPathCount,
    IReadOnlyList<OwnedPath> Paths, IReadOnlyList<string> Notes)
{
    public int SchemaVersion => 1;
}

internal static class BranchOwnershipAnalyzer
{
    internal static BranchOwnershipReport Analyze(string root, string? revision, IReadOnlyList<string> supplied,
        int limit, int historyDepth)
    {
        var notes = new List<string>();
        string? branch = null, baseCommit = null, mergeBase = null, head = null, rulesPath;
        string[] changes;
        IEnumerable<string> files;
        var history = new Dictionary<string, List<HistoricalChange>>(StringComparer.Ordinal);
        string? rulesText = null;
        if (revision is not null)
        {
            if (!Path.Exists(Path.Combine(root, ".git")))
                throw new IOException("No local Git metadata at this root. Use --changed with repository-relative paths for a manual map.");
            var git = new LocalGitReader(root);
            string Commit(string value) => git.Read("rev-parse", "--verify", "--end-of-options", value + "^{commit}").Trim();
            if (revision.StartsWith('-') || revision.Contains(':') || revision.Any(char.IsControl))
                throw new ArgumentException("Use a local branch, tag or commit as --base.");
            baseCommit = Commit(revision);
            head = Commit("HEAD");
            branch = git.Read("branch", "--show-current").Trim();
            if (branch.Length == 0) branch = "(detached)";
            mergeBase = git.Read("merge-base", baseCommit, head).Trim();
            changes = git.Read("diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--name-only", "-z",
                mergeBase, head, "--").Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var baseFiles = Tree(git, baseCommit);
            rulesPath = CodeOwnerRules.Locations.FirstOrDefault(baseFiles.Contains);
            files = Tree(git, head).Concat(mergeBase == baseCommit ? baseFiles : Tree(git, mergeBase));
            if (rulesPath is not null)
            {
                var blob = baseCommit + ":" + rulesPath;
                if (long.Parse(git.Read("cat-file", "-s", blob), System.Globalization.CultureInfo.InvariantCulture) < 3_000_000)
                    rulesText = git.Read("cat-file", "blob", blob);
                else notes.Add("CODEOWNERS reached the 3 MB limit. Declarations unavailable.");
            }
            if (historyDepth > 0 && changes.Length > 0)
            {
                if (git.Read("rev-parse", "--is-shallow-repository").Trim() == "true")
                    notes.Add("Shallow checkout. The available commit history is incomplete.");
                try
                {
                    var log = git.Read("log", "--no-ext-diff", "--no-textconv", "--no-renames", "--no-merges",
                        "--format=%x00%H%x00%an", "--name-only", "-z", "-n", historyDepth.ToString(System.Globalization.CultureInfo.InvariantCulture), head, "--");
                    ReadHistory(log, changes.Order(StringComparer.Ordinal).Take(limit).ToHashSet(StringComparer.Ordinal), history);
                }
                catch (IOException exception) { notes.Add("Author history unavailable. " + exception.Message); }
                if (history.Count == 0) notes.Add("No historical author evidence for retained paths in the selected window.");
            }
            notes.Add("Committed changes since the merge base only. Renames appear as removed and added paths.");
        }
        else
        {
            changes = supplied.Select(path =>
            {
                var normalized = path.Replace('\\', '/');
                if (normalized.Contains(':') || normalized.Any(char.IsControl) || normalized.Split('/').Any(part => part is "" or "." or ".."))
                    throw new ArgumentException("Each --changed path must be repository-relative without traversal.");
                return normalized;
            }).Distinct(StringComparer.Ordinal).ToArray();
            files = RepositoryScanner.DiscoverFiles(root);
            rulesPath = CodeOwnerRules.Locations.FirstOrDefault(path => files.Contains(path, StringComparer.Ordinal));
            if (rulesPath is not null)
            {
                using var stream = File.OpenRead(Path.Combine(root, rulesPath));
                if (stream.Length < 3_000_000)
                {
                    var data = new byte[(int)stream.Length];
                    stream.ReadExactly(data);
                    rulesText = new System.Text.UTF8Encoding(false, true).GetString(data);
                }
                else notes.Add("CODEOWNERS reached the 3 MB limit. Declarations unavailable.");
            }
            historyDepth = 0;
            notes.Add("Manual path list and checkout declarations. Git branch, commits and history were not inspected.");
        }
        if (rulesPath is null) notes.Add("No CODEOWNERS file found. Declared ownership is unknown.");
        var rules = CodeOwnerRules.Parse(rulesText ?? "", notes);
        var projects = files.Where(IsProject).Distinct(StringComparer.Ordinal).GroupBy(DirectoryOf)
            .ToDictionary(group => group.Key, group => group.Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var paths = new List<OwnedPath>();
        foreach (var path in changes.Order(StringComparer.Ordinal).Take(limit))
        {
            var area = DirectoryOf(path);
            while (area != "." && !projects.ContainsKey(area)) area = DirectoryOf(area);
            var candidates = projects.GetValueOrDefault(area) ?? [];
            if (candidates.Length > 50)
            {
                if (!notes.Contains("Project candidates capped at 50 per path."))
                    notes.Add("Project candidates capped at 50 per path.");
                candidates = candidates[..50];
            }
            if (candidates.Length == 0) area = path.Contains('/') ? path[..path.IndexOf('/')] : ".";
            var rule = rules.FirstOrDefault(item => item.Matcher.IsMatch(path));
            paths.Add(new(path, area, candidates, rule?.Line, rule?.Pattern, rule?.Owners ?? [],
                history.GetValueOrDefault(path) ?? []));
        }
        if (changes.Length > limit) notes.Add($"{changes.Length - limit} changed paths omitted by --limit.");
        notes.Add("Project candidates use the nearest manifest directory. Historical authors are activity evidence only. Owner access is unverified.");
        return new(branch, baseCommit, mergeBase, head, rulesPath, historyDepth, changes.Length, paths, notes);
    }

    private static HashSet<string> Tree(LocalGitReader git, string commit) =>
        git.Read("ls-tree", "-r", "-z", "--name-only", commit).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

    private static string DirectoryOf(string path) => path.LastIndexOf('/') is var i && i >= 0 ? path[..i] : ".";

    private static bool IsProject(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".csproj" or ".vbproj" or ".vcxproj" or ".vcproj" or ".fsproj"
        || Path.GetFileName(path) is "package.json" or "pyproject.toml" or "go.mod" or "Cargo.toml" or "pom.xml" or "CMakeLists.txt";

    private static void ReadHistory(string log, HashSet<string> paths, Dictionary<string, List<HistoricalChange>> history)
    {
        var fields = log.Split('\0');
        HistoricalChange? change = null;
        var firstPath = false;
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].Length == 0)
            {
                if (i + 2 >= fields.Length) break;
                if (fields[i + 1].Length == 0) continue;
                var commit = fields[++i];
                if (commit.Length is not (40 or 64) || !commit.All(char.IsAsciiHexDigit))
                    throw new IOException("Unexpected commit data in Git history.");
                change = new(commit, fields[++i]);
                firstPath = true;
                continue;
            }
            var path = fields[i];
            if (firstPath && path.StartsWith('\n')) path = path[1..];
            firstPath = false;
            if (change is null || !paths.Contains(path)) continue;
            if (!history.TryGetValue(path, out var list)) history.Add(path, list = []);
            list.Add(change);
        }
    }
}
