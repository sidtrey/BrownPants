using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrownPants.Cli.Analysis;

internal sealed record SprintCheckpoint(int Version, string FeatureHash, SddWorkbenchTask[] Tasks,
    SddWorkbenchCriterion[] Criteria, SddWorkbenchEvidence[] Evidence)
{
    private const int MaxBytes = 8 * 1024 * 1024;

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Location(string root, string name)
    {
        if (!Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z"))
            throw new ArgumentException("Use a short checkpoint name containing letters, digits, underscores or hyphens.");
        return SddWorkbenchAnalyzer.ResolveOutputPath(root, $"TestResults/brownpants-checkpoints/checkpoint-{name}.json");
    }

    private static string FeatureHashFor(string root, SddWorkbenchData data) =>
        Hash(Path.GetRelativePath(root, Path.Combine(root, data.FeaturePath)).Replace('\\', '/'));

    public static string Serialize(string root, SddWorkbenchData data)
    {
        if (data.Tasks.Count == 0 || data.EvidenceIssues.Count != 0)
            throw new InvalidDataException("A checkpoint requires recognized tasks and no ledger parse errors.");
        var tasks = data.Tasks.Select(t => new SddWorkbenchTask(t.Id, Hash(t.Text), t.IsComplete)).ToArray();
        var criteria = data.Criteria.Select(c => new SddWorkbenchCriterion(c.Id, c.Kind, Hash(c.Text))).ToArray();
        var ids = tasks.Select(t => t.Id).ToHashSet();
        var evidence = data.Evidence.Where(e => ids.Contains(e.TaskId)).Select(e =>
            new SddWorkbenchEvidence(e.TaskId, e.Result is "passed" or "planned" or "failed" or "blocked" ? e.Result : "unknown",
                e.CriterionIds.Select(id => Regex.IsMatch(id, @"\A(AC|SC)-[0-9]{3}\z") ? id : "invalid").ToArray(), [])).ToArray();
        var json = JsonSerializer.Serialize(new SprintCheckpoint(1, FeatureHashFor(root, data), tasks, criteria, evidence));
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new InvalidDataException("Checkpoint exceeds 8 MiB.");
        return json;
    }

    public static SddWorkbenchData Read(string root, string name, SddWorkbenchData current)
    {
        var path = Location(root, name);
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes) throw new InvalidDataException("Checkpoint exceeds 8 MiB.");
            var saved = JsonSerializer.Deserialize<SprintCheckpoint>(stream, new JsonSerializerOptions { AllowDuplicateProperties = false });
            if (saved is not { Version: 1, Tasks.Length: > 0, Criteria: not null, Evidence: not null } ||
                saved.FeatureHash != FeatureHashFor(root, current) ||
                saved.Tasks.Any(t => t?.Id == null || !Regex.IsMatch(t.Id, @"\AT[0-9]{3,}\z") || t.Text == null) ||
                saved.Criteria.Any(c => c?.Id == null || c.Text == null) ||
                saved.Evidence.Any(e => e?.TaskId == null || e.CriterionIds == null || e.CriterionIds.Any(id => id == null)))
                throw new InvalidDataException("Invalid checkpoint or wrong feature.");
            return current with { Tasks = saved.Tasks, Criteria = saved.Criteria, Evidence = saved.Evidence, EvidenceIssues = [] };
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid checkpoint JSON.", ex); }
    }

    public static SddWorkbenchData ForComparison(SddWorkbenchData data) => data with
    {
        Tasks = data.Tasks.Select(t => t with { Text = Hash(t.Text) }).ToArray(),
        Criteria = data.Criteria.Select(c => c with { Text = Hash(c.Text) }).ToArray()
    };
}
