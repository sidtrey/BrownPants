using BrownPants.Cli;
using BrownPants.Cli.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BrownPants.Tests;

public sealed class FocusedChartViewTests
{
    [Fact]
    public void Select_PreservesResolvedRoutesAndExcludesUnrelatedCalls()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var source = CSharpSyntaxTree.ParseText("""
            using System.Runtime.InteropServices;
            static class Orders
            {
                public static void Run() { Left(); Right(); Noise(); }
                static void Left() { Store(); }
                static void Right() { Store(); }
                static void Store() { OrderRepository.Save(); }
                static void Noise() { RetryOnce(); Native(); OrderFactory.Create(); }
                static void RetryOnce() { }
                [DllImport("example")] static extern void Native();
            }
            static class OrderRepository { public static void Save() { } }
            static class OrderFactory { public static void Create() { } }
            """, path: "src/Orders.cs", cancellationToken: cancellation);
        var tests = CSharpSyntaxTree.ParseText("""
            static class Program
            {
                static void Main() { Check(); }
                static void Check() { Orders.Run(); }
            }
            """, path: "tests/Program.cs", cancellationToken: cancellation);
        var compilation = CSharpCompilation.Create("Routes", [source, tests],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));
        var semantic = CSharpSemanticAnalyzer.AnalyzeCompilations([("Routes.csproj", compilation)], 1, 100, ".");
        Assert.Equal(0, semantic.CompilerErrorCount);
        var symbol = Assert.Single(semantic.Declarations!, item => item.Symbol.EndsWith(".Run()", StringComparison.Ordinal)).Symbol;
        var incoming = CallTreeDiagramAnalyzer.Analyze(semantic, "src/Orders.cs", symbol, 4, 100, compact: true);
        var outgoing = CallTreeDiagramAnalyzer.Analyze(semantic, "src/Orders.cs", symbol, 4, 100, outgoing: true, compact: true);
        foreach (var focus in FocusedChartView.All)
        {
            var (document, sites, matches) = focus.Select(focus.Incoming ? incoming : outgoing);
            Assert.Equal(focus.Name == "qa" ? 2 : 1, matches);
            Assert.Equal(focus.Name == "persistence" ? 5 : 2, sites.Length);
            Assert.All(sites, site =>
            {
                Assert.True(site.Line > 0 && site.Column > 0);
                Assert.Contains(document.Edges, edge => edge.FromId == site.FromId && edge.ToId == site.ToId);
            });
            if (focus.Name == "persistence")
                Assert.DoesNotContain(sites, site => site.Target.Contains("Noise", StringComparison.Ordinal));
            var imported = LocalFlowchartDrawioParser.Parse(LocalFlowchartDrawioWriter.Write(document), "view.drawio");
            Assert.Equal(document.Edges.Count, imported.Edges.Count);
        }
    }

    [Fact]
    public void Pack_RejectsInvalidViewBeforeProjectEvaluation()
    {
        var error = new StringWriter();
        Assert.Equal(2, Program.Run(["chart", "pack", ".", "--view", "database"], TextWriter.Null, error));
        Assert.Contains("persistence", error.ToString(), StringComparison.Ordinal);
    }
}
