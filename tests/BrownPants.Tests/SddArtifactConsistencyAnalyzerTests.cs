using System.Text.Json;
using BrownPants.Cli.Analysis;
using BrownPants.Cli.Output;

namespace BrownPants.Tests;

public sealed class SddArtifactConsistencyAnalyzerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "brownpants-sdd-consistency", Guid.NewGuid().ToString("N"));

    public SddArtifactConsistencyAnalyzerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".specify"));
        File.WriteAllText(Path.Combine(_root, ".specify", "context.md"), "Spec Kit is configured.");
    }

    [Fact]
    public void Analyze_ReportsBothMismatchDirectionsWithAggregateEvidence()
    {
        WriteFeature("001-draft", "Draft", [true, true], ["passed", "passed"]);
        WriteFeature("002-implemented", "Implemented", [true, false], ["passed", "planned"]);

        var files = RepositoryScanner.DiscoverFiles(_root);
        var first = SddArtifactConsistencyAnalyzer.Analyze(_root, files, 10);
        var second = SddArtifactConsistencyAnalyzer.Analyze(_root, files, 10);

        Assert.Equal(first.FeatureDirectoryCount, second.FeatureDirectoryCount);
        Assert.Equal(first.CandidateCount, second.CandidateCount);
        Assert.Equal(first.FeaturesSkipped, second.FeaturesSkipped);
        Assert.Equal(first.Candidates, second.Candidates);
        Assert.Equal(2, first.FeatureDirectoryCount);
        Assert.Equal(2, first.CandidateCount);
        Assert.Collection(first.Candidates,
            candidate =>
            {
                Assert.Equal("specs/001-draft", candidate.Path);
                Assert.Equal("StatusBehindEvidence", candidate.Code);
                Assert.Equal((2, 2, 2, 2), (candidate.TaskCount, candidate.CompletedTaskCount, candidate.EvidenceTaskCount, candidate.PassedEvidenceTaskCount));
            },
            candidate =>
            {
                Assert.Equal("specs/002-implemented", candidate.Path);
                Assert.Equal("StatusAheadOfEvidence", candidate.Code);
                Assert.Equal((2, 1, 2, 1), (candidate.TaskCount, candidate.CompletedTaskCount, candidate.EvidenceTaskCount, candidate.PassedEvidenceTaskCount));
            });
    }

    [Fact]
    public void Analyze_DoesNotReportAlignedOrIncompleteEvidence()
    {
        WriteFeature("001-draft-planned", "Draft", [true], ["planned"]);
        WriteFeature("002-implemented-complete", "Implemented", [true], ["passed"]);
        WriteFeature("003-implemented-no-ledger", "Implemented", [false], ["planned"]);
        File.Delete(Path.Combine(_root, "specs", "003-implemented-no-ledger", "acceptance-evidence.json"));

        var result = Analyze();

        Assert.Equal(3, result.FeatureDirectoryCount);
        Assert.Equal(0, result.CandidateCount);
        Assert.Equal(1, result.FeaturesSkipped);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Analyze_SkipsMalformedDuplicateAndMismatchedTaskEvidence()
    {
        WriteFeature("001-invalid-json", "Draft", [true], ["passed"], "not-json");
        WriteFeature("002-duplicate-task", "Draft", [true, true], ["passed"], taskIds: ["T001", "T001"]);
        WriteFeature("003-unknown-ledger-task", "Draft", [true], ["passed"], ledgerTaskIds: ["T999"]);
        WriteFeature("004-duplicate-status", "Draft", [true], ["passed"], duplicateStatus: true);

        var result = Analyze();

        Assert.Equal(4, result.FeatureDirectoryCount);
        Assert.Equal(0, result.CandidateCount);
        Assert.Equal(4, result.FeaturesSkipped);
    }

    [Fact]
    public void Analyze_SkipsOversizedFeatureMetadata()
    {
        WriteFeature("001-oversized", "Draft", [true], ["passed"]);
        Write("specs/001-oversized/tasks.md", new string('x', 1_048_577));

        var result = Analyze();

        Assert.Equal(0, result.CandidateCount);
        Assert.Equal(1, result.FeaturesSkipped);
        Assert.Equal("ArtifactOversized", Assert.Single(result.SkippedFeatures).Code);
    }

    [Fact]
    public void Analyze_ReportsStableReasonsForUnclassifiableFeatures()
    {
        WriteFeature("001-missing-tasks", "Draft", [true], ["passed"]);
        File.Delete(Path.Combine(_root, "specs", "001-missing-tasks", "tasks.md"));
        WriteFeature("002-missing-evidence", "Draft", [true], ["passed"]);
        File.Delete(Path.Combine(_root, "specs", "002-missing-evidence", "acceptance-evidence.json"));
        WriteFeature("003-unsupported-status", "In Progress", [true], ["passed"]);
        WriteFeature("004-ambiguous-status", "Draft", [true], ["passed"], duplicateStatus: true);
        WriteFeature("005-invalid-tasks", "Draft", [true, true], ["passed", "passed"], taskIds: ["T001", "T001"]);
        WriteFeature("006-invalid-evidence", "Draft", [true], ["passed"], rawLedger: "not-json");
        WriteFeature("007-unsupported-schema", "Draft", [true], ["passed"], rawLedger: "{\"schemaVersion\":2,\"tasks\":[]}");
        WriteFeature("008-task-evidence-mismatch", "Draft", [true], ["passed"], ledgerTaskIds: ["T999"]);
        WriteFeature("009-missing-status", "Draft", [true], ["passed"]);
        Write("specs/009-missing-status/spec.md", "# Feature without status\n");
        WriteFeature("010-legacy-evidence-schema", "Draft", [true], ["passed"], rawLedger: "{\"schemaVersion\":1,\"tasks\":[{\"id\":\"T001\",\"status\":\"passed\"}]}");

        var result = Analyze();

        Assert.Equal(10, result.FeaturesSkipped);
        Assert.Equal(10, result.SkippedFeatures.Count);
        Assert.Collection(result.SkippedFeatures,
            item => Assert.Equal(("specs/001-missing-tasks", "MissingTasksFile"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/002-missing-evidence", "MissingEvidenceFile"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/003-unsupported-status", "UnsupportedStatus"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/004-ambiguous-status", "AmbiguousStatus"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/005-invalid-tasks", "InvalidTasks"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/006-invalid-evidence", "InvalidEvidence"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/007-unsupported-schema", "UnsupportedEvidenceSchema"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/008-task-evidence-mismatch", "TaskEvidenceMismatch"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/009-missing-status", "MissingStatus"), (item.Path, item.Code)),
            item => Assert.Equal(("specs/010-legacy-evidence-schema", "UnsupportedEvidenceSchema"), (item.Path, item.Code)));
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Analyze_ReportsUnreadableArtifactAndBoundsSkipDetails()
    {
        WriteFeature("001-unreadable", "Draft", [true], ["passed"]);
        WriteFeature("002-no-tasks", "Draft", [true], ["passed"]);
        File.Delete(Path.Combine(_root, "specs", "002-no-tasks", "tasks.md"));
        WriteFeature("003-no-evidence", "Draft", [true], ["passed"]);
        File.Delete(Path.Combine(_root, "specs", "003-no-evidence", "acceptance-evidence.json"));
        using var exclusive = new FileStream(
            Path.Combine(_root, "specs", "001-unreadable", "tasks.md"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var first = SddArtifactConsistencyAnalyzer.Analyze(_root, RepositoryScanner.DiscoverFiles(_root), 1);
        var second = SddArtifactConsistencyAnalyzer.Analyze(_root, RepositoryScanner.DiscoverFiles(_root), 1);

        Assert.Equal(3, first.FeaturesSkipped);
        Assert.Equal(2, first.OmittedSkippedFeatureCount);
        Assert.Equal(first.SkippedFeatures, second.SkippedFeatures);
        Assert.Collection(first.SkippedFeatures,
            item => Assert.Equal(("specs/001-unreadable", "ArtifactUnreadable"), (item.Path, item.Code)));
    }

    [Fact]
    public void Scan_RendersSkippedFeatureDiagnosticsInJsonAndMarkdown()
    {
        WriteFeature("001-missing-evidence", "Draft", [true], ["passed"]);
        File.Delete(Path.Combine(_root, "specs", "001-missing-evidence", "acceptance-evidence.json"));
        WriteFeature("002-unsupported-status", "In Progress", [true], ["passed"]);

        var inventory = RepositoryScanner.Scan(_root, sampleLimit: 1);
        var markdown = MarkdownReport.Render(inventory);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(inventory));
        var analysis = json.RootElement.GetProperty("SddArtifactConsistency");
        var diagnostic = Assert.Single(analysis.GetProperty("SkippedFeatures").EnumerateArray());

        Assert.Equal(2, analysis.GetProperty("FeaturesSkipped").GetInt32());
        Assert.Equal(1, analysis.GetProperty("OmittedSkippedFeatureCount").GetInt32());
        Assert.Equal("specs/001-missing-evidence", diagnostic.GetProperty("Path").GetString());
        Assert.Equal("MissingEvidenceFile", diagnostic.GetProperty("Code").GetString());
        Assert.Contains("features without comparable status/task/evidence data: 2", markdown, StringComparison.Ordinal);
        Assert.Contains("Skipped feature `specs/001-missing-evidence`: MissingEvidenceFile", markdown, StringComparison.Ordinal);
        Assert.Contains("1 skipped feature diagnostics omitted by the sample limit", markdown, StringComparison.Ordinal);
        Assert.All(markdown.Split('\n').Where(line => line.Contains("Skipped feature `", StringComparison.Ordinal)),
            line => Assert.DoesNotContain(_root, line, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("**Status**: In Progress", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_DoesNotTreatGenericSpecsAsSpecKitWithoutSpecifyArtifacts()
    {
        WriteFeature("001-generic-specs", "Draft", [true], ["passed"]);
        Directory.Delete(Path.Combine(_root, ".specify"), recursive: true);

        var result = Analyze();

        Assert.Equal(0, result.FeatureDirectoryCount);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void Scan_RendersBoundedJsonMarkdownAndFocusedEvidenceConsistently()
    {
        WriteFeature("001-draft", "Draft", [true], ["passed"]);
        WriteFeature("002-draft", "Draft", [true], ["passed"]);
        WriteFeature("003-draft", "Draft", [true], ["passed"]);

        var inventory = RepositoryScanner.Scan(_root, sampleLimit: 1);
        var markdown = MarkdownReport.Render(inventory);
        var json = JsonDocument.Parse(JsonSerializer.Serialize(inventory));
        var jsonAnalysis = json.RootElement.GetProperty("SddArtifactConsistency");
        var jsonCandidate = Assert.Single(jsonAnalysis.GetProperty("Candidates").EnumerateArray());
        var evidence = EvidenceReportAnalyzer.Create(inventory, semanticRequested: false, sampleLimit: 10);
        var focused = EvidenceFocusAnalyzer.Select(inventory, evidence, ["StatusBehindEvidence"], [], 10);

        Assert.Equal(3, inventory.SddArtifactConsistency.CandidateCount);
        Assert.Equal(2, inventory.SddArtifactConsistency.OmittedCandidateCount);
        Assert.Equal("StatusBehindEvidence", jsonCandidate.GetProperty("Code").GetString());
        Assert.Equal("specs/001-draft", jsonCandidate.GetProperty("Path").GetString());
        Assert.Contains("tasks checked 1/1; evidence entries passed 1/1", markdown, StringComparison.Ordinal);
        Assert.Contains("do not prove that their commands ran", markdown, StringComparison.Ordinal);
        var focusedCandidate = Assert.Single(focused.Findings, item => item.Category == "sdd-status-consistency-candidate");
        Assert.Equal("StatusBehindEvidence", focusedCandidate.Signal);
        Assert.Contains("do not prove commands ran", focusedCandidate.Evidence, StringComparison.Ordinal);
    }

    private SddArtifactConsistencyAnalysis Analyze() =>
        SddArtifactConsistencyAnalyzer.Analyze(_root, RepositoryScanner.DiscoverFiles(_root), 100);

    private void WriteFeature(
        string name,
        string status,
        IReadOnlyList<bool> checkedTasks,
        IReadOnlyList<string> results,
        string? rawLedger = null,
        IReadOnlyList<string>? taskIds = null,
        IReadOnlyList<string>? ledgerTaskIds = null,
        bool duplicateStatus = false)
    {
        taskIds ??= Enumerable.Range(1, checkedTasks.Count).Select(index => $"T{index:000}").ToArray();
        ledgerTaskIds ??= Enumerable.Range(1, results.Count).Select(index => $"T{index:000}").ToArray();
        var spec = $"# Feature\n\n**Status**: {status}\n";
        if (duplicateStatus)
            spec += $"**Status**: {status}\n";
        Write($"specs/{name}/spec.md", spec);
        var taskLines = checkedTasks.Select((isChecked, index) =>
            $"- [{(isChecked ? "x" : " ")}] {taskIds[index]} task {index + 1}");
        Write($"specs/{name}/tasks.md", string.Join('\n', taskLines));

        var ledger = rawLedger ?? JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            tasks = ledgerTaskIds.Select((id, index) => new { taskId = id, result = results[index] })
        });
        Write($"specs/{name}/acceptance-evidence.json", ledger);
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
