using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrownPants.Cli.Analysis;

internal sealed record RecordedCheck(string Kind, string Result, string Instruction,
    string[] CriterionIds, string[] ChangedPaths, string? EvidencePath = null, string? BuildUrl = null);

internal sealed record PullRequestChecks(int SchemaVersion, string CriteriaDigest, RecordedCheck[] Checks,
    string? HeadCommit = null)
{
    internal static readonly string[] Kinds = ["unit", "integration", "manual"];

    internal static PullRequestPreview Attach(PullRequestPreview preview, string root,
        string? checkFile, bool compare)
    {
        var gaps = new List<string>();
        BranchOwnershipReport? changes = null;
        if (compare)
        {
            changes = BranchOwnershipAnalyzer.Analyze(root, preview.TargetBranch, [], 200, 0);
            if (changes.Branch != preview.SourceBranch)
                throw new ArgumentException("The checked-out branch must match --source when using --compare.");
            if (changes.ChangedPathCount > changes.Paths.Count)
                gaps.Add("The changed-path sample is incomplete. Review the full branch diff.");
            if (changes.ChangedPathCount == 0) gaps.Add("No committed changes were found for this comparison.");
        }

        var checks = Array.Empty<RecordedCheck>();
        if (checkFile is not null)
        {
            var file = LocalFlowchartCommand.ResolveInside(root, checkFile, "Checks");
            if (LocalFlowchartCommand.HasReparsePointAncestor(file, root))
                throw new ArgumentException("Checks must not traverse a symbolic link.");
            using var input = File.OpenRead(file);
            if (input.Length > 1024 * 1024) throw new ArgumentException("Checks must fit within 1 MiB.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            var recorded = JsonSerializer.Deserialize<PullRequestChecks>(bytes, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                AllowDuplicateProperties = false
            });
            if (recorded is not { SchemaVersion: 1, Checks.Length: <= 500 })
                throw new ArgumentException("Expected checks schemaVersion 1 with at most 500 entries.");
            if (!string.Equals(recorded.CriteriaDigest, preview.CriteriaDigest, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Checks digest does not match the feature's current acceptance criteria.");
            if (changes is not null && !string.Equals(recorded.HeadCommit, changes.HeadCommit, StringComparison.OrdinalIgnoreCase))
                gaps.Add("Checks lack a matching HEAD commit. Confirm results against the compared revision.");
            checks = recorded.Checks;
            var ids = preview.QaHandoff.Select(qa => qa.CriterionId).ToHashSet(StringComparer.Ordinal);
            foreach (var check in checks)
            {
                if (check is null || !Kinds.Contains(check.Kind) || check.Result is not ("passed" or "failed" or "pending" or "skipped")
                    || string.IsNullOrWhiteSpace(check.Instruction) || check.Instruction.Any(char.IsControl)
                    || check.CriterionIds is not { Length: > 0 } || check.ChangedPaths is not { Length: > 0 }
                    || check.CriterionIds.Any(id => !ids.Contains(id)))
                    throw new ArgumentException("Each check requires a kind, result, single-line instruction, known acceptance IDs and changed paths.");
                foreach (var path in check.ChangedPaths) ValidatePath(path);
                if (check.BuildUrl is not null && (!Uri.TryCreate(check.BuildUrl, UriKind.Absolute, out var link)
                    || link.Scheme != Uri.UriSchemeHttps || link.UserInfo.Length != 0 || link.Query.Length != 0
                    || check.BuildUrl.Any(char.IsWhiteSpace)))
                    throw new ArgumentException("Build URLs must use HTTPS without credentials, whitespace or query parameters.");
                if (check.EvidencePath is not null)
                {
                    ValidatePath(check.EvidencePath);
                    var evidence = LocalFlowchartCommand.ResolveInside(root, check.EvidencePath, "Check evidence");
                    if (!File.Exists(evidence) || LocalFlowchartCommand.HasReparsePointAncestor(evidence, root))
                        gaps.Add($"Missing or linked check evidence: {check.EvidencePath}");
                }
                if (check.Result != "passed")
                    gaps.Add($"{check.Kind} check {check.Result} for {string.Join(", ", check.CriterionIds)}.");
                else if (check.EvidencePath is null && check.BuildUrl is null)
                    gaps.Add($"Passing {check.Kind} check lacks an evidence file or build link.");
            }
            foreach (var id in ids.Except(checks.SelectMany(check => check.CriterionIds)))
                gaps.Add($"No check recorded for {id}.");
        }
        foreach (var kind in Kinds.Where(kind => checks.All(check => check.Kind != kind)))
            gaps.Add($"No {kind} results supplied.");
        if (changes is not null)
        {
            var changed = changes.Paths.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
            var cited = checks.SelectMany(check => check.ChangedPaths).ToHashSet(StringComparer.Ordinal);
            if (changed.Except(cited).Count() is var missing && missing > 0)
                gaps.Add($"{missing} retained changed paths lack a recorded check.");
            if (cited.Except(changed).Any())
                gaps.Add("Some check paths are outside the retained diff. Verify their relevance.");
        }
        return preview with
        {
            Changes = changes, Checks = checks, IsComplete = preview.IsComplete && gaps.Count == 0,
            Gaps = preview.Gaps.Concat(gaps).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            Description = preview.Description + $"\nRecorded checks: {checks.Length}. Additional review gaps: {gaps.Distinct().Count()}."
        };
    }

    private static void ValidatePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || path.Contains(':') || path.Contains('\\')
            || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException("Use normalized repository-relative paths for checks.");
    }
}
