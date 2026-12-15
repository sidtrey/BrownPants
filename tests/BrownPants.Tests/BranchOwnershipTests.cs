using System.Text.Json;
using BrownPants.Cli;
using BrownPants.Cli.Analysis;

namespace BrownPants.Tests;

public sealed class BranchOwnershipTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("brownpants-owners-").FullName;

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            var objects = Path.Combine(root, ".git", "objects");
            if (Directory.Exists(objects))
                foreach (var file in Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(root, true);
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    [Fact]
    public void Ownership_UsesBaseDeclarationsAndReportsHistorySeparately()
    {
        var git = new LocalGitReader(root);
        git.Read("init", "-b", "main");
        git.Read("config", "user.name", "Historical Author");
        git.Read("config", "user.email", "fixture@example.invalid");
        git.Read("config", "commit.gpgSign", "false");
        git.Read("config", "core.hooksPath", "empty-hooks");
        Write(".github/CODEOWNERS", "* @fallback\n/src/ @team/app @review\n/src/skip/\n");
        Write("CODEOWNERS", "* @wrong");
        Write("src/Legacy.csproj", "<Project />");
        Write("src/old file.cs", "original");
        git.Read("add", ".");
        git.Read("commit", "-m", "base");
        var original = git.Read("rev-parse", "HEAD").Trim();
        git.Read("checkout", "-b", "feature");
        Write(".github/CODEOWNERS", "* @changed");
        Write("src/skip/unowned.cs", "new");
        File.Delete(Path.Combine(root, "src/old file.cs"));
        git.Read("add", "-A");
        git.Read("commit", "-m", "change");
        Write("src/uncommitted.cs", "untracked");
        var report = BranchOwnershipAnalyzer.Analyze(root, "main", [], 100, 50);
        Assert.Equal("feature", report.Branch);
        Assert.Equal(original, report.BaseCommit);
        Assert.Equal(original, report.MergeBase);
        Assert.Equal(3, report.ChangedPathCount);
        var removed = Assert.Single(report.Paths, item => item.Path == "src/old file.cs");
        Assert.Equal(["@team/app", "@review"], removed.Owners);
        Assert.Equal(2, removed.RuleLine);
        Assert.Equal(["src/Legacy.csproj"], removed.ProjectCandidates);
        Assert.Equal([report.HeadCommit, original], removed.History.Select(change => change.Commit));
        Assert.All(removed.History, change => Assert.Equal("Historical Author", change.Author));
        Assert.Empty(Assert.Single(report.Paths, item => item.Path.StartsWith("src/skip/", StringComparison.Ordinal)).Owners);
        Assert.Empty(BranchOwnershipAnalyzer.Analyze(root, "HEAD", [], 10, 0).Paths);
        var preview = new PullRequestPreview(1, "specs/example", "Title", "Draft", "demo/repo", "feature", "main",
            [], "digest", true, true, [], [], [], []);
        var compared = PullRequestChecks.Attach(preview, root, null, compare: true);
        Assert.False(compared.IsComplete);
        Assert.Contains("3 retained changed paths lack a recorded check.", compared.Gaps);
        Assert.Equal(report.HeadCommit, compared.Changes!.HeadCommit);
        Assert.Throws<ArgumentException>(() => PullRequestChecks.Attach(preview with { SourceBranch = "unrelated" },
            root, null, compare: true));
    }

    [Fact]
    public void Ownership_ManualReviewLinksEvidenceEscapesHtmlAndPreservesExistingOutput()
    {
        Write("docs/CODEOWNERS", "* @all\n/docs/* @direct\n**/nested/ @group/sub\n*.cs @code\n");
        var args = new[] { "chart", "ownership", root, "--output", "review",
            "--changed", "docs/nested/a.txt", "--changed", "docs/b.txt", "--changed", "docs/nested/c.cs",
            "--changed", "docs/sub/<script>.txt" };
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.True(Program.Run(args, output, error) == 0, error.ToString());
        var folder = Path.Combine(root, "review");
        var json = File.ReadAllBytes(Path.Combine(folder, "index.json"));
        var report = JsonSerializer.Deserialize<BranchOwnershipReport>(json)!;
        Assert.Null(report.Branch);
        Assert.Equal(["@direct", "@group/sub", "@code", "@all"], report.Paths.Select(item => Assert.Single(item.Owners)));
        Assert.All(report.Paths, item => Assert.Empty(item.History));
        var html = File.ReadAllText(Path.Combine(folder, "index.html"));
        Assert.Contains("docs/CODEOWNERS:3", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(folder, "ownership.png")));
        var chart = LocalFlowchartDrawioParser.Parse(File.ReadAllBytes(Path.Combine(folder, "ownership.drawio")), "ownership.drawio");
        Assert.Equal(4, chart.Edges.Count);
        Assert.Equal(1, Program.Run(args, output, error));
        Assert.Equal(json, File.ReadAllBytes(Path.Combine(folder, "index.json")));
    }

    [Fact]
    public void Ownership_RejectsMissingGitAndUnsafeInputsBeforePublishing()
    {
        var error = new StringWriter();
        Assert.Equal(1, Program.Run(["chart", "ownership", root, "--base", "main", "--output", "out"], TextWriter.Null, error));
        Assert.Contains("--changed", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, Program.Run(["chart", "ownership", root, "--changed", "../outside", "--output", "out"], TextWriter.Null, error));
        Assert.Equal(2, Program.Run(["chart", "ownership", root, "--changed", "a", "--base", "main", "--output", "out"], TextWriter.Null, error));
        Assert.False(Directory.Exists(Path.Combine(root, "out")));
    }
}
