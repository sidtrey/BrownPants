using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrownPants.Cli.Analysis;

/// <summary>
/// Compares Spec Kit feature status with bounded task and evidence metadata.
/// Results are consistency candidates; recorded evidence is not execution proof.
/// </summary>
public static partial class SddArtifactConsistencyAnalyzer
{
    private const int MaximumArtifactBytes = 1_048_576;
    private const string SpecsPrefix = "specs/";
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static SddArtifactConsistencyAnalysis Analyze(string root, IReadOnlyList<string> files, int sampleLimit)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(files);
        if (sampleLimit is < 1 or > 10_000)
            throw new ArgumentOutOfRangeException(nameof(sampleLimit), "Sample limit must be between 1 and 10000.");

        if (!files.Any(path => path.StartsWith(".specify/", StringComparison.OrdinalIgnoreCase)))
            return new SddArtifactConsistencyAnalysis(0, 0, 0, 0,
                Array.Empty<SddArtifactConsistencyCandidate>(), 0, Array.Empty<SddArtifactConsistencySkip>());

        var discovered = new HashSet<string>(files, PathComparer);
        var featurePaths = files
            .Where(IsFeatureSpecPath)
            .Select(path => path[..^"/spec.md".Length])
            .Distinct(PathComparer)
            .OrderBy(path => path, StablePathComparer)
            .ToArray();
        var candidates = new List<SddArtifactConsistencyCandidate>();
        var skipped = new List<SddArtifactConsistencySkip>();

        foreach (var featurePath in featurePaths)
        {
            var taskPath = $"{featurePath}/tasks.md";
            var evidencePath = $"{featurePath}/acceptance-evidence.json";
            if (!discovered.Contains(taskPath))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, "MissingTasksFile"));
                continue;
            }
            if (!discovered.Contains(evidencePath))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, "MissingEvidenceFile"));
                continue;
            }

            var specRead = ReadBounded(root, $"{featurePath}/spec.md");
            var tasksRead = ReadBounded(root, taskPath);
            var evidenceRead = ReadBounded(root, evidencePath);
            var failedRead = new[] { specRead, tasksRead, evidenceRead }
                .FirstOrDefault(item => item.Content is null);
            if (failedRead is not null)
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, failedRead.FailureCode!));
                continue;
            }

            if (!TryParseStatus(specRead.Content!, out var status, out var statusFailure))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, statusFailure));
                continue;
            }
            if (!TryParseTasks(tasksRead.Content!, out var taskStates))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, "InvalidTasks"));
                continue;
            }
            if (!TryParseEvidence(evidenceRead.Content!, out var evidenceStates, out var evidenceFailure))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, evidenceFailure));
                continue;
            }
            if (!HaveSameTaskIds(taskStates, evidenceStates))
            {
                skipped.Add(new SddArtifactConsistencySkip(featurePath, "TaskEvidenceMismatch"));
                continue;
            }

            var completedTaskCount = taskStates.Count(item => item.Value);
            var passedEvidenceTaskCount = evidenceStates.Count(item => item.Value == "passed");
            var allTasksComplete = completedTaskCount == taskStates.Count;
            var allEvidencePassed = passedEvidenceTaskCount == evidenceStates.Count;
            var code = status switch
            {
                "Draft" when allTasksComplete && allEvidencePassed => "StatusBehindEvidence",
                "Implemented" when !allTasksComplete || !allEvidencePassed => "StatusAheadOfEvidence",
                _ => null
            };
            if (code is not null)
            {
                candidates.Add(new SddArtifactConsistencyCandidate(
                    featurePath,
                    code,
                    status,
                    taskStates.Count,
                    completedTaskCount,
                    evidenceStates.Count,
                    passedEvidenceTaskCount));
            }
        }

        var orderedCandidates = candidates.OrderBy(item => item.Path, StablePathComparer).ToArray();
        var orderedSkipped = skipped.OrderBy(item => item.Path, StablePathComparer).ToArray();
        return new SddArtifactConsistencyAnalysis(
            featurePaths.Length,
            orderedCandidates.Length,
            Math.Max(0, orderedCandidates.Length - sampleLimit),
            orderedSkipped.Length,
            orderedCandidates.Take(sampleLimit).ToArray(),
            Math.Max(0, orderedSkipped.Length - sampleLimit),
            orderedSkipped.Take(sampleLimit).ToArray());
    }

    private static bool IsFeatureSpecPath(string path)
    {
        if (!path.StartsWith(SpecsPrefix, StringComparison.OrdinalIgnoreCase)
            || !path.EndsWith("/spec.md", StringComparison.OrdinalIgnoreCase))
            return false;
        var featureSegment = path[SpecsPrefix.Length..^"/spec.md".Length];
        return featureSegment.Length > 0
            && featureSegment is not "." and not ".."
            && !Path.IsPathRooted(featureSegment)
            && !featureSegment.Contains('/');
    }

    private static ArtifactReadResult ReadBounded(string root, string relativePath)
    {
        try
        {
            var fullPath = Path.GetFullPath(Path.Combine(root,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(rootPrefix, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
                return new(null, "ArtifactUnreadable");
            if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                return new(null, "ArtifactUnreadable");

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumArtifactBytes)
                return new(null, "ArtifactOversized");

            var bytes = new byte[MaximumArtifactBytes + 1];
            var length = 0;
            while (length < bytes.Length)
            {
                var read = stream.Read(bytes, length, bytes.Length - length);
                if (read == 0)
                    break;
                length += read;
            }
            if (length > MaximumArtifactBytes)
                return new(null, "ArtifactOversized");

            try
            {
                return new(new UTF8Encoding(false, true).GetString(bytes, 0, length), null);
            }
            catch (DecoderFallbackException)
            {
                return new(null, "ArtifactUnreadable");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return new(null, "ArtifactUnreadable");
        }
    }

    private static bool TryParseStatus(string text, out string status, out string failureCode)
    {
        status = string.Empty;
        var matches = StatusPattern().Matches(text);
        if (matches.Count == 0)
        {
            failureCode = "MissingStatus";
            return false;
        }
        if (matches.Count > 1)
        {
            failureCode = "AmbiguousStatus";
            return false;
        }

        status = matches[0].Groups["status"].Value switch
        {
            var value when value.Equals("Draft", StringComparison.OrdinalIgnoreCase) => "Draft",
            var value when value.Equals("Implemented", StringComparison.OrdinalIgnoreCase) => "Implemented",
            _ => string.Empty
        };
        failureCode = status.Length == 0 ? "UnsupportedStatus" : string.Empty;
        return status.Length > 0;
    }

    private static bool TryParseTasks(string text, out Dictionary<string, bool> tasks)
    {
        tasks = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (Match match in TaskPattern().Matches(text))
        {
            if (!tasks.TryAdd(match.Groups["id"].Value, match.Groups["state"].Value is "x" or "X"))
                return false;
        }
        return tasks.Count > 0;
    }

    private static bool TryParseEvidence(string text, out Dictionary<string, string> evidence, out string failureCode)
    {
        evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var schemaVersion))
            {
                failureCode = "InvalidEvidence";
                return false;
            }
            if (schemaVersion != 1)
            {
                failureCode = "UnsupportedEvidenceSchema";
                return false;
            }
            if (!root.TryGetProperty("tasks", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                failureCode = "InvalidEvidence";
                return false;
            }

            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("taskId", out var taskIdValue)
                    || taskIdValue.ValueKind != JsonValueKind.String
                    || !entry.TryGetProperty("result", out var resultValue)
                    || resultValue.ValueKind != JsonValueKind.String)
                {
                    var legacySchema = entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("id", out _)
                        && entry.TryGetProperty("status", out _);
                    failureCode = legacySchema ? "UnsupportedEvidenceSchema" : "InvalidEvidence";
                    return false;
                }

                var taskId = taskIdValue.GetString()!;
                var result = resultValue.GetString()!;
                if (!TaskIdPattern().IsMatch(taskId)
                    || result is not ("planned" or "passed")
                    || !evidence.TryAdd(taskId, result))
                {
                    failureCode = "InvalidEvidence";
                    return false;
                }
            }
        }
        catch (JsonException)
        {
            failureCode = "InvalidEvidence";
            return false;
        }
        failureCode = evidence.Count > 0 ? string.Empty : "InvalidEvidence";
        return evidence.Count > 0;
    }

    private static bool HaveSameTaskIds(
        IReadOnlyDictionary<string, bool> tasks,
        IReadOnlyDictionary<string, string> evidence) =>
        tasks.Count == evidence.Count && tasks.Keys.All(evidence.ContainsKey);

    private static readonly IComparer<string> StablePathComparer = Comparer<string>.Create((left, right) =>
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return result != 0 ? result : StringComparer.Ordinal.Compare(left, right);
    });

    [GeneratedRegex("(?m)^\\s*\\*\\*Status\\*\\*:\\s*(?<status>[^\\r\\n]*?)\\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatusPattern();

    [GeneratedRegex("(?m)^\\s*-\\s+\\[(?<state>[ xX])\\]\\s+(?<id>T\\d{3})\\b")]
    private static partial Regex TaskPattern();

    [GeneratedRegex("^T\\d{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskIdPattern();

    private sealed record ArtifactReadResult(string? Content, string? FailureCode);
}
