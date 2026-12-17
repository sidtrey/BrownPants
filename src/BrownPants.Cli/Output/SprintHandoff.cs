using BrownPants.Cli.Analysis;

namespace BrownPants.Cli.Output;

internal static class SprintHandoff
{
    public static void Write(SddWorkbenchData data, string phase, TextWriter output, bool countsOnly, TaskFileCheck? files = null,
        SddWorkbenchData? previous = null, bool hashed = false)
    {
        string Details(IEnumerable<string> ids) => countsOnly ? "" : $": {Sample(ids)}";

        var tasks = data.Tasks.ToLookup(t => t.Id);
        var records = data.Evidence.ToLookup(e => e.TaskId);
        var criteria = data.Criteria.ToLookup(c => c.Id);
        int Priority(SddWorkbenchEvidence entry)
        {
            var complete = tasks[entry.TaskId].First().IsComplete;
            return entry.Result switch
            {
                "failed" or "blocked" => 0,
                "planned" when !complete => 3,
                "passed" when complete => 4,
                _ => 1
            };
        }

        var mapped = data.Evidence
            .Where(e => tasks[e.TaskId].Count() == 1 && records[e.TaskId].Count() == 1)
            .SelectMany(e => e.CriterionIds.Distinct().Select(id => (Id: id, Entry: e)))
            .ToLookup(pair => pair.Id, pair => pair.Entry);
        var conflicts = tasks.Where(group => group.Count() != 1 || records[group.Key].Count() != 1 ||
                Priority(records[group.Key].First()) < 2)
            .Select(group => group.Key).ToArray();
        var adverse = data.Evidence.Where(e => e.Result is "failed" or "blocked").ToArray();
        var open = data.Tasks.Where(t => !t.IsComplete).ToArray();
        var gaps = criteria.Where(c => c.Count() != 1 || !mapped.Contains(c.Key)).Select(c => c.Key).ToArray();
        var uncheckedResults = data.Tasks.Where(t => t.IsComplete &&
            (tasks[t.Id].Count() != 1 || records[t.Id].Count() != 1 || records[t.Id].First().Result != "passed"))
            .Select(t => t.Id).ToArray();

        output.WriteLine($"# Spec Kit handoff | {phase}");
        output.WriteLine($"Recognized stories: {data.Stories.Count}, {data.Criteria.Count} criteria, {data.Tasks.Count} tasks ({open.Length} open).");
        output.WriteLine(data.AcceptanceBaselineStatus);
        if (previous != null) WriteChanges(previous, hashed ? SprintCheckpoint.ForComparison(data) : data, output, countsOnly);
        var scenarioCount = SddWorkbenchAnalyzer.CountScenariosWithoutIds(data.Artifacts.First(a => a.Name == "spec.md").Content);
        if (scenarioCount > 0)
            output.WriteLine($"Given/When/Then scenario lines without AC identifiers: {scenarioCount}. Review separately from ledger mappings.");
        WriteStoryProgress(data, output, countsOnly);
        if (files != null)
        {
            output.WriteLine($"Task file references: {files.Found.Count} present, {files.Missing.Count} not found, {files.Skipped} skipped.");
            if (files.Truncated) output.WriteLine("Additional references omitted after 200 candidates.");
            if (!countsOnly && files.Found.Count > 0)
                output.WriteLine($"Tasks naming existing files{Details(files.Found.Distinct())}");
            if (!countsOnly && files.Missing.Count > 0)
                output.WriteLine($"Tasks naming missing files{Details(files.Missing.Distinct())}");
            output.WriteLine("Metadata only. Confirm whether missing files are planned additions or stale references.");
        }
        if (!data.Artifacts.Any(a => a.Name == "acceptance-evidence.json"))
        {
            output.WriteLine("No acceptance ledger. Task checkboxes show progress only. Verification is unknown.");
            if (data.Tasks.Count == 0) output.WriteLine("No recognized tasks. Check or generate the task list.");
            switch (phase)
            {
                case "refine":
                    output.WriteLine("Confirm each scenario describes an observable change from existing behavior.");
                    break;
                case "plan":
                    output.WriteLine($"Plan artifact: {(data.Artifacts.Any(a => a.Name == "plan.md") ? "present" : "missing")}");
                    output.WriteLine("Trace each story to an existing entry point and a regression check before assigning tasks.");
                    break;
                case "implement":
                    if (!countsOnly) output.WriteLine($"Open tasks in file order: {Sample(open.Select(t => t.Id))}");
                    output.WriteLine("Check shared prerequisites before starting the next story.");
                    break;
                case "review":
                    output.WriteLine("Compare each story's scenarios with actual test output before sign-off.");
                    break;
                case "retro":
                    output.WriteLine("Review unfinished stories and shared work locally. Verification trends are unknown.");
                    break;
            }
            return;
        }
        output.WriteLine("Results are ledger claims only. No tests ran and evidence files were not verified.");
        if (data.EvidenceIssues.Count > 0) output.WriteLine("Evidence ledger unreadable. Repair it before review.");
        if (data.Criteria.Count == 0) output.WriteLine("No recognized criteria with IDs. Check the specification format.");
        if (data.Tasks.Count == 0) output.WriteLine("No recognized tasks. Check or generate the task list.");
        var invalid = data.Evidence.Count(e => tasks[e.TaskId].Count() != 1 || records[e.TaskId].Count() != 1 ||
            e.CriterionIds.Count == 0 || e.CriterionIds.Distinct().Count() != e.CriterionIds.Count ||
            e.CriterionIds.Any(id => criteria[id].Count() != 1));
        if (adverse.Length > 0)
        {
            // Never print raw task IDs supplied by the ledger.
            var known = adverse.Where(e => tasks.Contains(e.TaskId)).Select(e => e.TaskId).Distinct();
            output.WriteLine($"Failed or blocked ledger rows ({adverse.Length})" +
                (countsOnly ? "" : $". Recognized tasks: {Sample(known)}"));
        }
        if (conflicts.Length > 0)
            output.WriteLine($"Task IDs with missing, ambiguous or inconsistent results ({conflicts.Length}){Details(conflicts)}");
        if (invalid > 0) output.WriteLine($"Ledger rows with missing or ambiguous links: {invalid}");
        output.WriteLine($"Criteria without an unambiguous task mapping ({gaps.Length}){Details(gaps)}");
        output.WriteLine($"Checked tasks without a unique recorded pass ({uncheckedResults.Length}){Details(uncheckedResults)}");

        switch (phase)
        {
            case "refine":
                output.WriteLine("Compare current behavior with the requested change. Clarify one observable outcome for each unmapped criterion.");
                break;
            case "plan":
                output.WriteLine($"Plan artifact: {(data.Artifacts.Any(a => a.Name == "plan.md") ? "present" : "missing")}");
                output.WriteLine("Trace the existing entry point and its callers. Pair each affected dependency with a regression check.");
                break;
            case "implement":
                if (!countsOnly) output.WriteLine($"Open tasks in file order: {Sample(open.Select(t => t.Id))}");
                output.WriteLine("Check prerequisites and the acceptance baseline before editing. Record the actual verification result.");
                break;
            case "review" when data.EvidenceIssues.Count > 0:
                output.WriteLine("Result totals unavailable. Check the original ledger before sign-off.");
                break;
            case "review" when countsOnly:
                output.WriteLine($"Recorded results across all ledger rows: {data.Evidence.Count(e => e.Result == "passed")} passed, " +
                    $"{data.Evidence.Count(e => e.Result == "planned")} planned, {adverse.Length} failed or blocked, " +
                    $"{data.Evidence.Count(e => Result(e.Result) == "unverified")} unrecognized.");
                output.WriteLine("Inspect task links and test output locally before sign-off.");
                break;
            case "review":
                // Stable ordering keeps file order within each priority, before either sample limit.
                var ranked = criteria.OrderBy(group => group.Count() != 1 ? 2 :
                    mapped[group.Key].Select(Priority).DefaultIfEmpty(2).Min());
                foreach (var group in ranked.Take(20))
                {
                    var links = mapped[group.Key].OrderBy(Priority).Select(e =>
                        $"{e.TaskId} ({(tasks[e.TaskId].First().IsComplete ? "checked" : "open")}, {Result(e.Result)})");
                    output.WriteLine($"{group.Key} -> {(group.Count() == 1 ? Sample(links) : "duplicate criterion")}");
                }
                if (criteria.Count > 20) output.WriteLine($"Additional criteria omitted: {criteria.Count - 20}");
                output.WriteLine("Verify each linked result against test output before sign-off.");
                break;
            case "retro":
                output.WriteLine(uncheckedResults.Length >= 2
                    ? "Compare checked tasks with missing or ambiguous passes locally. Identify why pass evidence is missing or ambiguous."
                    : "Insufficient checked-task gaps to establish a recurring verification issue.");
                break;
        }
    }

    private static void WriteChanges(SddWorkbenchData previous, SddWorkbenchData current, TextWriter output, bool countsOnly)
    {
        output.WriteLine("## Changes since the selected snapshot");
        if (previous.Tasks.Count == 0 || current.Tasks.Count == 0)
        {
            output.WriteLine("Comparison unavailable. Both snapshots need recognized tasks.");
            return;
        }

        var before = previous.Tasks.ToLookup(t => t.Id);
        var after = current.Tasks.ToLookup(t => t.Id);
        var oldRecords = previous.Evidence.ToLookup(e => e.TaskId);
        var newRecords = current.Evidence.ToLookup(e => e.TaskId);
        var ids = before.Select(g => g.Key).Union(after.Select(g => g.Key)).Order(StringComparer.Ordinal).ToArray();
        var matched = ids.Where(id => before[id].Count() == 1 && after[id].Count() == 1).ToArray();
        var stable = matched.Where(id => before[id].First().Text == after[id].First().Text).ToArray();

        void Show(string label, IEnumerable<string> changes)
        {
            var list = changes.ToArray();
            if (list.Length > 0)
                output.WriteLine($"{label} ({list.Length})" + (countsOnly ? "" : $": {Sample(list)}"));
        }

        output.WriteLine($"Unique task IDs with unchanged text: {stable.Length}. Compare snapshots of the same feature only.");
        Show("Duplicate task IDs excluded", ids.Where(id => before[id].Count() > 1 || after[id].Count() > 1));
        Show("Task text changed, check identity", matched.Except(stable));
        Show("Added tasks", ids.Where(id => !before.Contains(id) && after[id].Count() == 1));
        Show("Removed tasks", ids.Where(id => !after.Contains(id) && before[id].Count() == 1));
        Show("Reopened tasks", stable.Where(id => before[id].First().IsComplete && !after[id].First().IsComplete));
        Show("Newly checked tasks", stable.Where(id => !before[id].First().IsComplete && after[id].First().IsComplete));

        if (previous.EvidenceIssues.Count + current.EvidenceIssues.Count > 0 ||
            previous.Evidence.Count == 0 || current.Evidence.Count == 0)
        {
            output.WriteLine("Recorded result comparison unavailable. Both snapshots need readable evidence entries.");
            return;
        }

        var oldCriteria = previous.Criteria.ToLookup(c => c.Id);
        var newCriteria = current.Criteria.ToLookup(c => c.Id);
        bool Comparable(string id)
        {
            if (oldRecords[id].Count() != 1 || newRecords[id].Count() != 1) return false;
            var oldLinks = oldRecords[id].First().CriterionIds;
            var newLinks = newRecords[id].First().CriterionIds;
            return oldLinks.Count > 0 && oldLinks.Count == newLinks.Count &&
                oldLinks.Distinct().Count() == oldLinks.Count && oldLinks.ToHashSet().SetEquals(newLinks) &&
                oldLinks.All(key => oldCriteria[key].Count() == 1 && newCriteria[key].Count() == 1 &&
                    oldCriteria[key].First().Text == newCriteria[key].First().Text);
        }

        var comparable = stable.Where(Comparable).ToArray();
        output.WriteLine($"Comparable ledger rows: {comparable.Length}. Changes describe recorded labels only.");
        Show("Missing, duplicate or changed evidence links", stable.Except(comparable));
        Show("New failed or blocked records", comparable.Where(id =>
            oldRecords[id].First().Result is not ("failed" or "blocked") &&
            newRecords[id].First().Result is "failed" or "blocked"));
        Show("Failed or blocked records now marked passed", comparable.Where(id =>
            oldRecords[id].First().Result is "failed" or "blocked" && newRecords[id].First().Result == "passed"));
    }

    private static void WriteStoryProgress(SddWorkbenchData data, TextWriter output, bool countsOnly)
    {
        var stories = data.Stories.ToLookup(s => s.Id);
        var byStory = data.Tasks.ToLookup(SddWorkbenchAnalyzer.StoryTag);
        if (stories.Count == 0 && !byStory.Any(g => g.Key != null)) return;
        var unmatched = byStory.Where(g => g.Key != null && stories[g.Key].Count() != 1).Sum(g => g.Count());
        var unique = stories.Where(g => g.Count() == 1).ToArray();
        var missing = unique.Where(g => !byStory.Contains(g.Key)).Select(g => g.Key).ToArray();
        output.WriteLine($"Stories without tagged tasks: {missing.Length}. Untagged tasks: {byStory[null].Count()}. Unresolved story tags: {unmatched}.");
        if (stories.Count != unique.Length) output.WriteLine($"Duplicate story identifiers: {stories.Count - unique.Length}.");
        var linked = unique.Where(g => byStory.Contains(g.Key)).ToArray();
        output.WriteLine($"Stories with all tagged tasks checked: {linked.Count(g => byStory[g.Key].All(t => t.IsComplete))} of {linked.Length} linked.");
        if (countsOnly) return;
        if (missing.Length > 0) output.WriteLine($"Check story breakdown: {Sample(missing)}");
        foreach (var story in linked.Take(5))
        {
            var tagged = byStory[story.Key];
            output.WriteLine($"{story.Key} -> {tagged.Count(t => t.IsComplete)}/{tagged.Count()} tagged tasks checked");
        }
        if (linked.Length > 5) output.WriteLine($"Additional linked stories omitted: {linked.Length - 5}");
    }

    private static string Result(string value) => value is "planned" or "passed" or "failed" or "blocked" ? value : "unverified";

    private static string Sample(IEnumerable<string> values)
    {
        var items = values.Take(6).Select(value => value.Length > 80 ? "[oversized identifier omitted]" : value).ToArray();
        if (items.Length == 0) return "none";
        return string.Join(", ", items.Take(5)) + (items.Length > 5 ? ", more omitted" : "");
    }
}
