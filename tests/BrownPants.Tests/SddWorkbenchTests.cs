using BrownPants.Cli;
using System.Text.Json;

namespace BrownPants.Tests;

public sealed class SddWorkbenchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "brownpants-workbench-tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkbenchHandoff_ComparesStableTasksAndLedgerWithoutLeakingSnapshotDetails(bool aggregate)
    {
        CreateFeature("specs/previous");
        CreateFeature();
        var old = Path.Combine(_root, "specs/previous");
        var current = Path.Combine(_root, "specs/current");
        File.WriteAllText(Path.Combine(old, "tasks.md"), """
            - [ ] T001 Retry
            - [X] T002 Cart
            - [ ] T003 Removed
            - [ ] T004 Old text
            - [ ] T005 Duplicate
            - [ ] T005 Duplicate
            """);
        File.WriteAllText(Path.Combine(current, "tasks.md"), """
            - [X] T001 Retry
            - [ ] T002 Cart
            - [X] T004 New text
            - [ ] T006 Added
            """);
        var ledger = Path.Combine(old, "acceptance-evidence.json");
        File.WriteAllText(ledger, File.ReadAllText(ledger).Replace("passed", "failed"));
        string[] args = ["workbench", _root, "--handoff", "review", "--previous-feature", "specs/previous"];
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(aggregate ? [.. args, "--counts-only"] : args, output, TextWriter.Null));
        var text = output.ToString();
        Assert.Contains("Reopened tasks (1)", text);
        Assert.Contains("Newly checked tasks (1)", text);
        Assert.Contains("Added tasks (1)", text);
        Assert.Contains("Removed tasks (1)", text);
        Assert.Contains("Task text changed, check identity (1)", text);
        Assert.Contains("Duplicate task IDs excluded (1)", text);
        Assert.Contains("Failed or blocked records now marked passed (1)", text);
        Assert.DoesNotContain("specs/previous", text);
        if (aggregate) Assert.DoesNotMatch(@"T[0-9]{3}|AC-|SC-", text);
        else Assert.Contains("Reopened tasks (1): T002", text);

        var spec = Path.Combine(old, "spec.md");
        File.WriteAllText(spec, File.ReadAllText(spec).Replace("Given a cart", "Given a different cart"));
        output.GetStringBuilder().Clear();
        Assert.Equal(0, Program.Run(args, output, TextWriter.Null));
        Assert.Contains("Comparable ledger rows: 0", output.ToString());
        Assert.DoesNotContain("now marked passed", output.ToString());
    }

    [Theory]
    [InlineData("""{"tasks":[{"taskId":"T001","result":"failed","result":"passed"}]}""")]
    [InlineData("""{"tasks":[{"taskId":"T001","result":"failed"}],"tasks":[]}""")]
    [InlineData("""{"tasks":[null,{"taskId":"T001","result":"passed"}]}""")]
    [InlineData("""{"tasks":[{"taskId":"T001","criterionIds":["AC-001",false],"result":"passed"}]}""")]
    [InlineData("""{"tasks":[{"taskId":"T001","result":"\uD800"}]}""")]
    public void WorkbenchReview_RejectsAmbiguousEvidenceAcrossAllOutputs(string ledger)
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, "specs/current/acceptance-evidence.json"), ledger);
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", "review", "--counts-only"], output, TextWriter.Null));
        Assert.Contains("Evidence ledger unreadable", output.ToString());
        Assert.Contains("Result totals unavailable", output.ToString());
        Assert.DoesNotContain("0 failed or blocked", output.ToString());
        Assert.Equal(1, Program.Run(["workbench", _root, "--save-checkpoint", "bad"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, Program.Run(["workbench", _root], TextWriter.Null, TextWriter.Null));
        var html = File.ReadAllText(Path.Combine(_root, "TestResults/brownpants-workbench.html"));
        Assert.Contains("Evidence ledger unreadable", html);
        Assert.DoesNotContain("Checked · passed", html);
    }

    [Fact]
    public void WorkbenchReview_RejectsDuplicateFeaturePointersAndCheckpointFields()
    {
        CreateFeature();
        string[] compare = ["workbench", _root, "--handoff", "review", "--since-checkpoint", "bad"];
        Assert.Equal(0, Program.Run(["workbench", _root, "--save-checkpoint", "bad"], TextWriter.Null, TextWriter.Null));
        var path = Path.Combine(_root, "TestResults/brownpants-checkpoints/checkpoint-bad.json");
        File.WriteAllText(path, "{\"Version\":0," + File.ReadAllText(path)[1..]);
        Assert.Equal(1, Program.Run(compare, TextWriter.Null, TextWriter.Null));
        File.WriteAllText(Path.Combine(_root, ".specify/feature.json"),
            """{"feature_directory":"private","feature_directory":"specs/current"}""");
        Assert.Equal(1, Program.Run(["workbench", _root, "--handoff", "review"], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void WorkbenchCheckpoint_RoundTripsChangesWithoutCopyingFeatureProseOrCommands()
    {
        CreateFeature();
        var feature = Path.Combine(_root, "specs/current");
        var ledger = Path.Combine(feature, "acceptance-evidence.json");
        var passed = File.ReadAllText(ledger);
        File.WriteAllText(ledger, passed.Replace("passed", "failed"));
        string[] save = ["workbench", _root, "--save-checkpoint", "day1"];
        Assert.Equal(0, Program.Run(save, TextWriter.Null, TextWriter.Null));
        var path = Path.Combine(_root, "TestResults/brownpants-checkpoints/checkpoint-day1.json");
        var saved = File.ReadAllText(path);
        Assert.DoesNotMatch("(?i)checkout|dotnet|specs/current|given a cart|tests/", saved);
        Assert.Contains("failed", saved);
        File.WriteAllText(ledger, passed);
        var tasks = Path.Combine(feature, "tasks.md");
        File.WriteAllText(tasks, File.ReadAllText(tasks).Replace("[ ] T002", "[X] T002"));
        Assert.Equal(1, Program.Run(save, TextWriter.Null, TextWriter.Null));
        Assert.Equal(saved, File.ReadAllText(path));
        string[] compare = ["workbench", _root, "--handoff", "implement", "--since-checkpoint", "day1", "--counts-only"];
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(compare, output, TextWriter.Null));
        Assert.Contains("Newly checked tasks (1)", output.ToString());
        Assert.Contains("Failed or blocked records now marked passed (1)", output.ToString());
        Assert.DoesNotMatch("day1|T001|T002|AC-001", output.ToString());
        CreateFeature("specs/other");
        Assert.Equal(1, Program.Run(compare, TextWriter.Null, TextWriter.Null));
        File.WriteAllText(path, "{");
        Assert.Equal(1, Program.Run(compare, TextWriter.Null, TextWriter.Null));
    }

    [Theory]
    [InlineData("--save-checkpoint", "../escape")]
    [InlineData("--save-checkpoint", "day1", "--overwrite")]
    [InlineData("--save-checkpoint", "day1", "--handoff", "review")]
    [InlineData("--since-checkpoint", "day1")]
    [InlineData("--since-checkpoint", "day1", "--handoff", "review", "--previous-feature", "specs/current")]
    public void WorkbenchCheckpoint_RejectsInvalidUsageWithoutOutput(params string[] args)
    {
        CreateFeature();
        Assert.NotEqual(0, Program.Run(["workbench", _root, .. args], TextWriter.Null, TextWriter.Null));
        Assert.False(Directory.Exists(Path.Combine(_root, "TestResults")));
    }

    [Fact]
    public void WorkbenchHandoff_ResolvesAbsolutePointerInsideRepositoryWithoutRewritingIt()
    {
        CreateFeature();
        var path = Path.Combine(_root, ".specify/feature.json");
        var pointer = JsonSerializer.Serialize(new { feature_directory = Path.Combine(_root, "specs/current") });
        File.WriteAllText(path, pointer);
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", "review"], output, TextWriter.Null));
        Assert.Contains("AC-001 -> T001", output.ToString());
        Assert.DoesNotContain(_root, output.ToString());
        Assert.Equal(pointer, File.ReadAllText(path));
    }

    [Fact]
    public void WorkbenchReview_ReportsInvalidUnicodeInFeaturePointerWithoutThrowing()
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, ".specify/feature.json"), """{"feature_directory":"\uD800"}""");
        Assert.Equal(1, Program.Run(["workbench", _root, "--handoff", "review"], TextWriter.Null, TextWriter.Null));
    }

    [Theory]
    [InlineData("../private-escape")]
    [InlineData("//private-server/share")]
    [InlineData("C:private-relative")]
    public void WorkbenchHandoff_RejectsUnsafeActivePointerWithoutEchoingIt(string directory)
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, ".specify/feature.json"),
            JsonSerializer.Serialize(new { feature_directory = directory }));
        using var error = new StringWriter();
        Assert.Equal(1, Program.Run(["workbench", _root, "--handoff", "review"], TextWriter.Null, error));
        Assert.DoesNotContain("private", error.ToString());
    }

    [Theory]
    [InlineData("refine")]
    [InlineData("plan")]
    [InlineData("implement")]
    [InlineData("review")]
    [InlineData("retro")]
    public void WorkbenchHandoff_DoesNotOpenPlanOrVerificationContents(string phase)
    {
        CreateFeature();
        var plan = Path.Combine(_root, "specs/current/plan.md");
        var notes = Path.Combine(_root, "specs/current/verification.md");
        File.WriteAllBytes(plan, [0xff]);
        File.WriteAllBytes(notes, [0xff]);
        using (File.Open(plan, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(notes, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            foreach (var aggregate in new[] { false, true })
            {
                using var output = new StringWriter();
                string[] args = ["workbench", _root, "--handoff", phase];
                Assert.Equal(0, Program.Run(aggregate ? [.. args, "--counts-only"] : args, output, TextWriter.Null));
                Assert.Equal(phase == "plan", output.ToString().Contains("Plan artifact: present"));
                Assert.Contains("2 tasks (1 open)", output.ToString());
            }
        }

        // The full HTML report still requires readable documents.
        using var error = new StringWriter();
        Assert.Equal(1, Program.Run(["workbench", _root], TextWriter.Null, error));
        Assert.Contains("plan.md", error.ToString());
        File.WriteAllText(plan, "# Valid plan");
        error.GetStringBuilder().Clear();
        Assert.Equal(1, Program.Run(["workbench", _root], TextWriter.Null, error));
        Assert.Contains("verification.md", error.ToString());
    }

    [Theory]
    [InlineData("refine", "observable outcome")]
    [InlineData("plan", "Plan artifact: missing")]
    [InlineData("implement", "Open tasks in file order: T002")]
    [InlineData("review", "AC-001 -> T001 (checked, passed)")]
    [InlineData("retro", "Insufficient checked-task gaps")]
    public void WorkbenchHandoff_PrintsOnlyPhaseSummaryWithoutWritingFiles(string phase, string expected)
    {
        CreateFeature();
        var before = SnapshotSourceFiles();
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", phase], output, TextWriter.Null));
        var summary = output.ToString();
        Assert.Contains(expected, summary);
        Assert.Contains("mapping (2): AC-002, SC-001", summary);
        Assert.DoesNotContain("Checkout", summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dotnet test", summary);
        Assert.DoesNotContain(_root, summary);
        Assert.Equal(before, SnapshotSourceFiles());
        Assert.False(Directory.Exists(Path.Combine(_root, "TestResults")));
    }

    [Theory]
    [InlineData("[]", "ledger unreadable")]
    [InlineData("{", "ledger unreadable")]
    [InlineData("""{"tasks":[{"taskId":"T001"},{"taskId":"T001"}]}""", "ambiguous links: 2")]
    [InlineData("""{"tasks":[{"taskId":"T001","criterionIds":["AC-001"],"result":"private-value"}]}""", "checked, unverified")]
    public void WorkbenchHandoff_DoesNotTreatCheckedTasksAsVerified(string ledger, string expected)
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, "specs/current/acceptance-evidence.json"), ledger);
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", "review"], output, TextWriter.Null));
        Assert.Contains(expected, output.ToString());
        Assert.Contains("unique recorded pass (1): T001", output.ToString());
        Assert.DoesNotContain("private-value", output.ToString());
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("blocked")]
    public void WorkbenchHandoff_PrioritizesAdverseResultsBeforeBothSampleLimits(string result)
    {
        CreateFeature();
        var feature = Path.Combine(_root, "specs/current");
        File.WriteAllLines(Path.Combine(feature, "spec.md"),
            Enumerable.Range(1, 21).Select(i => $"{i}. **AC-{i:000}** Scenario"));
        File.WriteAllLines(Path.Combine(feature, "tasks.md"),
            Enumerable.Range(1, 7).Select(i => $"- [ ] T{i:000} Example"));
        var tasks = Enumerable.Range(1, 7).Select(i => new
        {
            taskId = $"T{i:000}",
            criterionIds = new[] { "AC-021" },
            result = i == 7 ? result : i == 6 ? "passed" : "planned"
        });
        File.WriteAllText(Path.Combine(feature, "acceptance-evidence.json"), JsonSerializer.Serialize(new { tasks }));
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", "review"], output, TextWriter.Null));
        var summary = output.ToString();
        Assert.Contains($"AC-021 -> T007 (open, {result}), T006 (open, passed), T001 (open, planned)", summary);
        Assert.Contains("inconsistent results (2): T006, T007", summary);
        Assert.Contains("Additional criteria omitted: 1", summary);
        Assert.Contains("more omitted", summary);
    }

    [Theory]
    [InlineData("refine", "observable change")]
    [InlineData("plan", "Plan artifact: missing")]
    [InlineData("implement", "Open tasks in file order: T002, T003, T004")]
    [InlineData("review", "actual test output")]
    [InlineData("retro", "Verification trends are unknown")]
    public void WorkbenchHandoff_UsesTemplateStoryTagsWithoutAssumingLedgerCoverage(string phase, string expected)
    {
        var feature = Directory.CreateDirectory(Path.Combine(_root, "specs/current")).FullName;
        File.WriteAllText(Path.Combine(feature, "spec.md"), """
            ### User Story 1 - Private checkout (Priority: P1)
            1. **Given** a cart, **When** paying, **Then** show a receipt.
            <!--
            2. **Given** hidden **When** hidden **Then** hidden
            -->
            ```md
            3. **Given** example **When** example **Then** example
            ```
            ### User Story 2 - Private refund (Priority: P2)
            1. **Given** payment, **When** refunded, **Then** credit the account.
            ### User Story 3 - Pending
            """);
        File.WriteAllText(Path.Combine(feature, "tasks.md"), """
            - [X] T001 [P] [US1] Receipt
            - [ ] T002 [US2] Refund
            - [ ] T003 [US9] Unknown
            - [ ] T004 Shared prerequisite mentions [US3]
            """);
        foreach (var aggregate in new[] { false, true })
        {
            using var output = new StringWriter();
            string[] args = ["workbench", _root, "--feature", "specs/current", "--handoff", phase];
            Assert.Equal(0, Program.Run(aggregate ? [.. args, "--counts-only"] : args, output, TextWriter.Null));
            var summary = output.ToString();
            Assert.Contains("without AC identifiers: 2", summary);
            Assert.Contains("Stories without tagged tasks: 1. Untagged tasks: 1. Unresolved story tags: 1.", summary);
            Assert.Contains("all tagged tasks checked: 1 of 2 linked", summary);
            Assert.Contains("Verification is unknown", summary);
            Assert.DoesNotContain("inconsistent results", summary);
            Assert.DoesNotContain("Private", summary);
            if (aggregate)
                Assert.DoesNotMatch(@"US[0-9]|T[0-9]", summary);
            else
            {
                Assert.Contains("US1 -> 1/1", summary);
                Assert.Contains("US2 -> 0/1", summary);
                Assert.Contains("Check story breakdown: US3", summary);
                Assert.Contains(expected, summary);
            }
        }
    }

    [Theory]
    [InlineData("failed", "Failed or blocked records: 1", "status failure")]
    [InlineData("blocked", "Failed or blocked records: 1", "status failure")]
    [InlineData("planned", "Check task results", "status todo")]
    public void WorkbenchCommand_SurfacesCheckedTaskConflictBeforeProgress(string result, string title, string style)
    {
        CreateFeature();
        var path = Path.Combine(_root, "specs/current/acceptance-evidence.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("passed", result));
        Assert.Equal(0, Program.Run(["workbench", _root], TextWriter.Null, TextWriter.Null));
        var page = File.ReadAllText(Path.Combine(_root, "TestResults/brownpants-workbench.html"));
        Assert.Contains(title, page);
        Assert.True(page.IndexOf(title, StringComparison.Ordinal) < page.IndexOf("At a glance", StringComparison.Ordinal));
        Assert.Contains("Checked tasks without a unique recorded pass: 1", page);
        Assert.Contains($"class=\"{style}\">Checked · {result}", page);
        Assert.Contains("href='#evidence-title'", page);
    }

    [Fact]
    public void WorkbenchTaskFiles_RequiresOptInAndReportsOnlyTaskIdsOrCounts()
    {
        CreateFeature();
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "Private.cs"), "private content");
        File.WriteAllText(Path.Combine(_root, "specs/current/tasks.md"), """
            - [ ] T001 Update `src\Private.cs` and `tests/Missing.cs`
            - [ ] T002 Skip `../outside.cs`, `/etc/private.txt`, `obj/temp.cs`, `.git/config.txt`, `https://example.org/a.cs`
            """);
        string[] args = ["workbench", _root, "--handoff", "plan"];
        using var normal = new StringWriter();
        Assert.Equal(0, Program.Run(args, normal, TextWriter.Null));
        Assert.DoesNotContain("Task file references", normal.ToString());
        foreach (var aggregate in new[] { false, true })
        {
            using var output = new StringWriter();
            string[] flags = aggregate ? ["--counts-only", "--check-task-files"] : ["--check-task-files"];
            Assert.Equal(0, Program.Run([.. args, .. flags], output, TextWriter.Null));
            var summary = output.ToString();
            Assert.Contains("1 present, 1 not found, 5 skipped", summary);
            Assert.DoesNotMatch("Private|Missing.cs|outside.cs|example.org|private content", summary);
            if (aggregate) Assert.DoesNotMatch(@"T\d{3}", summary);
            else
            {
                Assert.Contains("Tasks naming existing files: T001", summary);
                Assert.Contains("Tasks naming missing files: T001", summary);
            }
        }
    }

    [Fact]
    public void WorkbenchTaskFiles_BoundsMetadataChecksAndRejectsDuplicateFlags()
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, "specs/current/tasks.md"),
            "- [ ] T001 Check " + string.Join(" ", Enumerable.Repeat("`src/New.cs`", 201)));
        using var output = new StringWriter();
        string[] args = ["workbench", _root, "--check-task-files"];
        Assert.Equal(2, Program.Run(args, output, TextWriter.Null));
        Assert.Equal(2, Program.Run([.. args, "--handoff", "plan", "--check-task-files"], output, TextWriter.Null));
        Assert.Equal(0, Program.Run([.. args, "--handoff", "plan"], output, TextWriter.Null));
        Assert.Contains("200 not found", output.ToString());
        Assert.Contains("Additional references omitted", output.ToString());
    }

    [Fact]
    public void WorkbenchHandoff_CountsConflictingAndOrphanFailuresWithoutEchoingLedgerInput()
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, "specs/current/acceptance-evidence.json"), """
            {"tasks":[
                {"taskId":"T001","criterionIds":["AC-001"],"result":"passed"},
                {"taskId":"T001","criterionIds":["AC-001"],"result":"failed"},
                {"taskId":"private-path","result":"blocked"}
            ]}
            """);
        using var output = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--handoff", "review"], output, TextWriter.Null));
        Assert.Contains("Failed or blocked ledger rows (2). Recognized tasks: T001", output.ToString());
        Assert.Contains("AC-001 -> none", output.ToString());
        Assert.DoesNotContain("private-path", output.ToString());
    }

    [Theory]
    [InlineData("refine")]
    [InlineData("plan")]
    [InlineData("implement")]
    [InlineData("review")]
    [InlineData("retro")]
    public void WorkbenchCountsOnly_OmitsIdentifiersEvenForConflictingResults(string phase)
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, "specs/current/acceptance-evidence.json"), """
            {"tasks":[{"taskId":"T001","criterionIds":["AC-001"],"result":"failed"},
                      {"taskId":"T002","criterionIds":["SC-001"],"result":"private-result"}]}
            """);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, Program.Run(["workbench", _root, "--counts-only", "--handoff", phase], output, error));
        Assert.Empty(error.ToString());
        var summary = output.ToString();
        Assert.Contains("Failed or blocked ledger rows (1)", summary);
        Assert.Contains("inconsistent results (2)", summary);
        Assert.DoesNotMatch(@"T\d{3}|AC-|SC-|private-result|Checkout|specs/current", summary);
        if (phase == "review")
            Assert.Contains("0 passed, 0 planned, 1 failed or blocked, 1 unrecognized", summary);
        Assert.False(Directory.Exists(Path.Combine(_root, "TestResults")));
    }

    [Theory]
    [InlineData(1, "--feature", "private-missing")]
    [InlineData(1, "--feature", "../private-escape")]
    [InlineData(2, "--engine", "private-engine")]
    [InlineData(2, "--private-option")]
    [InlineData(1, "--counts-only")]
    public void WorkbenchHandoff_DiagnosticsDoNotEchoInputs(int expected, params string[] options)
    {
        CreateFeature();
        File.WriteAllText(Path.Combine(_root, ".specify/feature.json"), "[]");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(expected, Program.Run(["workbench", _root, .. options, "--handoff", "review"], output, error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
        Assert.DoesNotContain("private-", error.ToString());
        Assert.DoesNotContain(_root, error.ToString());
    }

    [Fact]
    public void WorkbenchCountsOnly_RequiresHandoffBeforeCreatingHtml()
    {
        CreateFeature();
        Assert.Equal(2, Program.Run(["workbench", _root, "--counts-only"], TextWriter.Null, TextWriter.Null));
        Assert.False(Directory.Exists(Path.Combine(_root, "TestResults")));
    }

    [Theory]
    [InlineData("review", "--counts-only", "--counts-only")]
    [InlineData("review", "--overwrite")]
    [InlineData("review", "--engine", "openspec")]
    [InlineData("review", "--handoff", "refine")]
    [InlineData("unknown")]
    public void WorkbenchHandoff_RejectsInvalidOptions(params string[] options)
    {
        Assert.Equal(2, Program.Run(["workbench", _root, "--handoff", .. options], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void WorkbenchCommand_RendersActiveFeatureSummariesAndSafeOfflineHtml()
    {
        CreateFeature();
        var sourceSnapshot = SnapshotSourceFiles();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Run(new[] { "workbench", _root }, output, error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        var report = File.ReadAllText(Path.Combine(_root, "TestResults", "brownpants-workbench.html"));
        Assert.Contains("Local SDD Review Workbench", report);
        Assert.Contains("A product owner reviews the checkout flow", report);
        Assert.Contains("AC-001", report);
        Assert.Contains("SC-001", report);
        Assert.Contains("1 of 2", report);
        Assert.Contains("Tasks recorded complete", report);
        Assert.Contains("T001", report);
        Assert.Contains("Evidence entries are recorded", report);
        Assert.Contains("baseline is invalid", report, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert", report);
        Assert.DoesNotContain("<script>alert('x')</script>", report);
        Assert.Contains("Blob", report);
        Assert.Contains("JSON.stringify", report);
        Assert.DoesNotContain("<script src=", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link rel=\"stylesheet\" href=", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fetch(", report, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sourceSnapshot, SnapshotSourceFiles());
    }

    [Fact]
    public void WorkbenchCommand_UsesExplicitFeatureAndProtectsExistingOutput()
    {
        CreateFeature("specs/first");
        CreateFeature("specs/second");
        var sourceSpec = Path.Combine(_root, "specs", "first", "spec.md");
        var originalSpec = File.ReadAllText(sourceSpec);
        using var sourceOutput = new StringWriter();
        using var sourceError = new StringWriter();
        var sourceOverwrite = Program.Run(new[] { "workbench", _root, "--feature", "specs/first", "--output", "specs/first/spec.md", "--overwrite" },
            sourceOutput, sourceError);
        Assert.NotEqual(0, sourceOverwrite);
        Assert.Equal(originalSpec, File.ReadAllText(sourceSpec));

        var outputPath = Path.Combine(_root, "review.html");
        File.WriteAllText(outputPath, "team-owned report");
        using var error = new StringWriter();

        var refused = Program.Run(new[] { "workbench", _root, "--feature", "specs/first", "--output", "review.html" },
            TextWriter.Null, error);

        Assert.Equal(1, refused);
        Assert.Contains("--overwrite", error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("team-owned report", File.ReadAllText(outputPath));

        using var successfulOutput = new StringWriter();
        using var successfulError = new StringWriter();
        var replaced = Program.Run(new[] { "workbench", _root, "--feature", "specs/first", "--output", "review.html", "--overwrite" },
            successfulOutput, successfulError);

        Assert.Equal(0, replaced);
        Assert.Empty(successfulError.ToString());
        Assert.Contains("Checkout Feature", File.ReadAllText(outputPath));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("missing-feature")]
    public void WorkbenchCommand_RejectsInvalidFeatureWithoutCreatingReport(string featurePath)
    {
        CreateFeature();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Run(new[] { "workbench", _root, "--feature", featurePath }, output, error);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("feature", error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "TestResults", "brownpants-workbench.html")));
    }

    [Fact]
    public void WorkbenchCommand_RejectsMissingActiveFeatureAndEscapingOutput()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, ".specify-feature.json"), "{}");
        using var noActiveOutput = new StringWriter();
        using var noActiveError = new StringWriter();
        var noActive = Program.Run(new[] { "workbench", _root }, noActiveOutput, noActiveError);
        Assert.NotEqual(0, noActive);
        Assert.Contains("active", noActiveError.ToString(), StringComparison.OrdinalIgnoreCase);

        CreateFeature();
        using var escapingOutput = new StringWriter();
        using var escapingError = new StringWriter();
        var escaping = Program.Run(new[] { "workbench", _root, "--output", "../outside.html" }, escapingOutput, escapingError);
        Assert.NotEqual(0, escaping);
        Assert.Contains("outside", escapingError.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "TestResults", "brownpants-workbench.html")));
    }

    [Fact]
    public void WorkbenchCommand_RendersUniqueOpenSpecChangeAndPreservesInputs()
    {
        CreateOpenSpecChange("openspec/changes/add-checkout", "checkout");
        var sourceSnapshot = SnapshotSourceFiles();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Run(new[] { "workbench", _root, "--engine", "openspec" }, output, error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        var report = File.ReadAllText(Path.Combine(_root, "TestResults", "brownpants-workbench.html"));
        Assert.Contains("OpenSpec Change: add-checkout", report);
        Assert.Contains("Why this is changing", report);
        Assert.Contains("Source: <code>openspec/changes/add-checkout/proposal.md</code>", report);
        Assert.Contains("Refund checkout", report);
        Assert.Contains("Successful refund", report);
        Assert.Contains("openspec/changes/add-checkout/specs/checkout/spec.md#requirement-001", report);
        Assert.Contains("openspec/changes/add-checkout/specs/shared/spec.md#requirement-001", report);
        Assert.Contains("data-note-kind=\"requirement\" data-note-id=\"openspec/changes/add-checkout/specs/shared/spec.md#requirement-001\"", report);
        var noteIds = report.Split("data-note-id=\"", StringSplitOptions.None).Skip(1).Select(value => value.Split('"')[0]).ToArray();
        Assert.Equal(noteIds.Length, noteIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("1 of 3", report);
        Assert.Contains("1.1", report);
        Assert.Contains("Source: <code>openspec/changes/add-checkout/tasks.md</code>", report);
        Assert.Contains("openspec/changes/add-checkout/design.md", report);
        Assert.Contains("&lt;script&gt;alert", report);
        Assert.DoesNotContain("<script>alert('x')</script>", report);
        Assert.DoesNotContain("<script src=", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fetch(", report, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(sourceSnapshot, SnapshotSourceFiles());
    }

    [Fact]
    public void WorkbenchCommand_RequiresSelectionForMultipleOpenSpecChangesAndIgnoresArchive()
    {
        CreateOpenSpecChange("openspec/changes/add-checkout", "checkout");
        CreateOpenSpecChange("openspec/changes/change-tax", "tax");
        CreateOpenSpecChange("openspec/changes/archive/2026-10-01-old-change", "old");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Run(new[] { "workbench", _root, "--engine", "openspec" }, output, error);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("--feature", error.ToString());
        Assert.False(File.Exists(Path.Combine(_root, "TestResults", "brownpants-workbench.html")));
    }

    [Fact]
    public void WorkbenchCommand_ExplicitOpenSpecChangeHasUniquePathQualifiedReviewReferences()
    {
        CreateOpenSpecChange("openspec/changes/add-checkout", "checkout");
        CreateOpenSpecChange("openspec/changes/change-tax", "tax");
        var proposalPath = Path.Combine(_root, "openspec", "changes", "change-tax", "proposal.md");
        var originalProposal = File.ReadAllText(proposalPath);
        using var protectedOutput = new StringWriter();
        using var protectedError = new StringWriter();
        var sourceOverwrite = Program.Run(new[] { "workbench", _root, "--engine", "openspec", "--feature", "openspec/changes/change-tax", "--output", "openspec/changes/change-tax/proposal.md", "--overwrite" }, protectedOutput, protectedError);
        Assert.NotEqual(0, sourceOverwrite);
        Assert.Equal(originalProposal, File.ReadAllText(proposalPath));
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = Program.Run(new[] { "workbench", _root, "--engine", "openspec", "--feature", "openspec/changes/change-tax", "--output", "review.html" }, output, error);

        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        var report = File.ReadAllText(Path.Combine(_root, "review.html"));
        Assert.Contains("OpenSpec Change: change-tax", report);
        Assert.Contains("openspec/changes/change-tax/specs/tax/spec.md#requirement-001", report);
        Assert.DoesNotContain("openspec/changes/add-checkout/specs/checkout/spec.md", report);
    }

    [Fact]
    public void WorkbenchCommand_RejectsMissingArchivedAndOutsideOpenSpecChanges()
    {
        using var malformedOutput = new StringWriter();
        using var malformedError = new StringWriter();
        var malformed = Program.Run(new[] { "workbench", _root, "--engine", "open-spec" }, malformedOutput, malformedError);
        Assert.Equal(2, malformed);
        Assert.Contains("speckit", malformedError.ToString(), StringComparison.OrdinalIgnoreCase);

        CreateOpenSpecChange("openspec/changes/archive/2026-10-01-old-change", "old");
        using var archivedOutput = new StringWriter();
        using var archivedError = new StringWriter();
        var archivedOnly = Program.Run(new[] { "workbench", _root, "--engine", "openspec" }, archivedOutput, archivedError);
        Assert.NotEqual(0, archivedOnly);
        Assert.Contains("active", archivedError.ToString(), StringComparison.OrdinalIgnoreCase);

        using var missingOutput = new StringWriter();
        using var missingError = new StringWriter();
        var missing = Program.Run(new[] { "workbench", _root, "--engine", "openspec", "--feature", "openspec/changes/missing" }, missingOutput, missingError);
        Assert.NotEqual(0, missing);
        Assert.Contains("change", missingError.ToString(), StringComparison.OrdinalIgnoreCase);

        Directory.CreateDirectory(Path.Combine(_root, "openspec", "changes", "missing-proposal"));
        using var noProposalOutput = new StringWriter();
        using var noProposalError = new StringWriter();
        var noProposal = Program.Run(new[] { "workbench", _root, "--engine", "openspec", "--feature", "openspec/changes/missing-proposal" }, noProposalOutput, noProposalError);
        Assert.NotEqual(0, noProposal);
        Assert.Contains("proposal.md", noProposalError.ToString(), StringComparison.OrdinalIgnoreCase);

        using var outsideOutput = new StringWriter();
        using var outsideError = new StringWriter();
        var outside = Program.Run(new[] { "workbench", _root, "--engine", "openspec", "--feature", "../outside" }, outsideOutput, outsideError);
        Assert.NotEqual(0, outside);
        Assert.Contains("openspec/changes", outsideError.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "TestResults", "brownpants-workbench.html")));
    }

    private void CreateFeature(string featurePath = "specs/current")
    {
        var feature = Path.Combine(_root, featurePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(feature);
        Directory.CreateDirectory(Path.Combine(_root, ".specify"));
        File.WriteAllText(Path.Combine(_root, ".specify", "feature.json"),
            JsonSerializer.Serialize(new { feature_directory = featurePath.Replace('/', '\\') }));
        File.WriteAllText(Path.Combine(feature, "spec.md"), """
            # Checkout Feature

            ### User Story 1 - Review a checkout flow (Priority: P1)

            A product owner reviews the checkout flow.

            **Acceptance Scenarios**:

            1. **AC-001** Given a cart, when checkout runs, then show the total.
            2. **AC-002** Given an invalid cart, when checkout runs, then show the error.

            ## Success Criteria

            - **SC-001**: User reviews the result in under one minute.

            ## Hostile content

            <script>alert('x')</script>
            """);
        File.WriteAllText(Path.Combine(feature, "tasks.md"), """
            - [X] T001 [US1] Add checkout acceptance in tests/CheckoutTests.cs
            - [ ] T002 [US1] Implement checkout in src/Checkout.cs
            """);
        File.WriteAllText(Path.Combine(feature, "acceptance-evidence.json"), """
            {
              "schemaVersion": 1,
              "tasks": [
                { "taskId": "T001", "criterionIds": ["AC-001"], "verificationCommand": "dotnet test", "evidencePaths": ["tests/CheckoutTests.cs"], "result": "passed" }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(feature, "verification.md"), "# Verification\n\nManual QA evidence pending.");
        File.WriteAllText(Path.Combine(feature, "acceptance-criteria.sha256"), "missing baseline for fixture");
    }

    private void CreateOpenSpecChange(string changePath, string capability)
    {
        var change = Path.Combine(_root, changePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(change);
        Directory.CreateDirectory(Path.Combine(change, "specs", capability));
        File.WriteAllText(Path.Combine(change, "proposal.md"), """
            # Proposal

            ## Why
            This improves checkout reliability.

            ## What Changes
            Refunds can be retried safely.
            """);
        File.WriteAllText(Path.Combine(change, "design.md"), "# Design\nUse an idempotency key.");
        File.WriteAllText(Path.Combine(change, "tasks.md"), "- [x] 1. Add retry handling\n  - [ ] 1.1 Add an edge-case test\n- [ ] 2. Verify recovery\n");
        File.WriteAllText(Path.Combine(change, "specs", capability, "spec.md"), """
            # Payments

            ### Requirement: Refund checkout

            #### Scenario: Successful refund
            * WHEN a refund is retried
            * THEN charge the customer once

            <script>alert('x')</script>
            """);
        Directory.CreateDirectory(Path.Combine(change, "specs", "shared"));
        File.WriteAllText(Path.Combine(change, "specs", "shared", "spec.md"), """
            ### Requirement: Refund checkout

            #### Scenario: Shared capability review
            * WHEN a shared policy is loaded
            * THEN apply it to this capability
            """);
    }

    private string SnapshotSourceFiles()
    {
        return string.Join("\n", Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "TestResults" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(_root, path) + ":" + Convert.ToBase64String(File.ReadAllBytes(path))));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
