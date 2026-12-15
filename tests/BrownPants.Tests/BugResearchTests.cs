using System.Text.Json;
using BrownPants.Cli;

namespace BrownPants.Tests;

public sealed class BugResearchTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("brownpants-research-").FullName;

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void Investigate_EscapesSymptomAndLeavesChartsOptIn()
    {
        File.WriteAllText(Path.Combine(root, "Order.cs"), "// missing order");
        using var error = new StringWriter();
        string[] args = ["investigate", root, "--symptom", "<script>lost</script>",
            "--clue", "missing order", "--output", "report"];
        Assert.True(Program.Run(args, TextWriter.Null, error) == 0, error.ToString());
        var html = File.ReadAllText(Path.Combine(root, "report", "index.html"));
        Assert.Contains("&lt;script&gt;lost&lt;/script&gt;", html);
        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "report", "index.json")));
        Assert.Equal(JsonValueKind.Null, index.RootElement.GetProperty("Charts").ValueKind);
        Assert.Contains("Order.cs", html);
        Assert.NotEqual(0, Program.Run(args, TextWriter.Null, error));
        Assert.Equal(html, File.ReadAllText(Path.Combine(root, "report", "index.html")));
    }
}
