using BrownPants.Cli;
using BrownPants.Cli.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.VisualBasic;
using System.Text;
using System.Xml.Linq;

namespace BrownPants.Tests;

public sealed class MethodControlFlowDiagramTests
{
    private const string CSharpSource = """
        namespace Demo;
        public sealed class Work
        {
            public int Run(int value)
            {
                var result = 0;
                try
                {
                    if (value < 0) return -1;
                    switch (value)
                    {
                        case 0: return 0;
                        case > 10 when value < 100: result = 2; break;
                        default: result = 3; break;
                    }
                    while (result < value)
                    {
                        if (result == 4) break;
                        result++;
                    }
                    if (result > 20) throw new System.Exception();
                    return result;
                }
                catch (System.Exception)
                {
                    throw;
                }
                finally
                {
                    result = 0;
                }
            }
        }
        """;

    private const string VisualBasicSource = """
        Namespace Demo
            Public NotInheritable Class Work
                Public Function Run(value As Integer) As Integer
                    Dim result = 0
                    Try
                        If value < 0 Then Return -1
                        Select Case value
                            Case 0
                                Return 0
                            Case Is > 10
                                result = 2
                            Case Else
                                result = 3
                        End Select
                        While result < value
                            If result = 4 Then Exit While
                            result += 1
                        End While
                        If result > 20 Then Throw New System.Exception()
                        Return result
                    Catch ex As System.Exception
                        Throw
                    Finally
                        result = 0
                    End Try
                End Function
            End Class
        End Namespace
        """;

    private const string LoopExitSource = """
        namespace Demo;
        public sealed class Work
        {
            public int Run(int value)
            {
                if (value < 0) throw new System.ArgumentOutOfRangeException(nameof(value));
                var sum = 0;
                for (var i = 0; i < value; i++)
                {
                    if (i == 3) continue;
                    sum += i;
                }
                return sum;
            }
        }
        """;

    [Fact]
    public void BehaviorChart_UsesConditionLocationWhenBlockStartsWithAnotherStatement()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            namespace Demo;
            public class Work
            {
                public int Run(int value)
                {
                    var next = value + 1;
                    if (next > 5) return next;
                    return 0;
                }
            }
            """, path: "src/Work.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Locations", [tree], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = MethodControlFlowDiagramAnalyzer.Create(Analyze(compilation, "src/Work.cs").RequestedControlFlow!);
        var decision = Assert.Single(result.Document.Nodes, node => node.Shape == LocalFlowchartNodeShape.Decision);
        Assert.Contains("Branch source: src/Work.cs:7", decision.Details, StringComparison.Ordinal);
        Assert.Equal([7, 7], result.Document.Edges.Where(edge => edge.FromId == decision.Id).Select(edge => edge.SourceLine));
    }

    [Fact]
    public void CSharpBehaviorChart_PreservesEveryRoslynBlockAndSuccessor()
    {
        var tree = CSharpSyntaxTree.ParseText(CSharpSource, path: "src/Work.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("FlowFixture", [tree], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var semantic = Analyze(compilation, "src/Work.cs");
        var snapshot = Assert.IsType<MethodControlFlowSnapshot>(semantic.RequestedControlFlow);
        var result = MethodControlFlowDiagramAnalyzer.Create(snapshot);

        AssertEveryBlockAndBranchIsRepresented(snapshot, result);
        AssertDeterministicChartOutput(result.Document);
        AssertEditableXmlHasUniqueCellIdsAndValidEdgeTargets(result.Document);
        Assert.True(result.DecisionCount >= 4);
        Assert.True(result.ExplicitThrowCount >= 1);
        Assert.Contains(result.Document.Edges, edge => edge.Label == "true");
        Assert.Contains(result.Document.Edges, edge => edge.Label == "false");
        Assert.Contains(result.Document.Edges, edge => edge.Label == "return");
        Assert.Contains(result.Document.Edges, edge => edge.Label is "throw" or "rethrow");
        Assert.Contains("Implicit runtime exceptions", result.Summary, StringComparison.Ordinal);
        Assert.All(result.Document.Nodes, node => Assert.DoesNotContain("...", node.Label, StringComparison.Ordinal));
        Assert.All(result.Document.Nodes, node => Assert.InRange(node.Label.Length, 1, LocalFlowchartParser.MaximumLabelLength));
        Assert.All(result.Document.Edges.Where(edge => edge.Label is not null), edge =>
            Assert.InRange(edge.Label!.Length, 1, LocalFlowchartParser.MaximumLabelLength));
        Assert.All(result.Document.Nodes, node => Assert.All(node.Label, character => Assert.InRange(character, ' ', '~')));
        Assert.All(result.Document.Nodes, node => Assert.All(node.Label.Split(' '), word => Assert.True(word.Length <= 22)));
    }

    [Fact]
    public void BehaviorChart_RoutesContinueAndTerminalPathsWithoutConnectorCrossings()
    {
        var tree = CSharpSyntaxTree.ParseText(LoopExitSource, path: "src/Work.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("LoopFlowFixture", [tree], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var snapshot = Assert.IsType<MethodControlFlowSnapshot>(Analyze(compilation, "src/Work.cs").RequestedControlFlow);
        var result = MethodControlFlowDiagramAnalyzer.Create(snapshot);

        Assert.Contains(result.Document.Edges, edge => edge.Label == "true"
            && edge.Details?.Contains("branch semantics: Regular", StringComparison.Ordinal) == true);
        var layout = LocalFlowchartLayoutEngine.Create(result.Document);

        Assert.DoesNotContain(layout.Diagnostics ?? Array.Empty<LocalFlowchartLayoutDiagnostic>(),
            diagnostic => diagnostic.Code == "connector-crossings");
        AssertEditableXmlHasUniqueCellIdsAndValidEdgeTargets(result.Document);
    }

    [Fact]
    public void BehaviorChart_GroupsLongStraightLineCfgsWithinTooltipLimits()
    {
        const int sequentialBlockCount = 10_000;
        var blocks = new List<MethodControlFlowBlock>(sequentialBlockCount + 2)
        {
            new(0, "Entry", 1, [], null, "None", new(1, "Regular", false), null)
        };
        for (var ordinal = 1; ordinal <= sequentialBlockCount; ordinal++)
            blocks.Add(new(ordinal, "Block", 1, ["value += 1;"], null, "None",
                new(ordinal + 1, "Regular", false), null));
        blocks.Add(new(sequentialBlockCount + 1, "Exit", 1, [], null, "None", null, null));
        var snapshot = new MethodControlFlowSnapshot("Demo.Work.Run()", "src/Work.cs", 1,
            LanguageNames.CSharp, blocks, null);

        var result = MethodControlFlowDiagramAnalyzer.Create(snapshot);

        Assert.Equal(sequentialBlockCount + 2, result.BlockCount);
        Assert.True(result.Document.Nodes.Count > 3);
        Assert.All(result.Document.Nodes, node => Assert.False(
            LocalFlowchartParser.ExceedsUnicodeScalarLimit(node.Details, LocalFlowchartParser.MaximumDetailsLength)));
        var representedOrdinals = result.Document.Nodes.SelectMany(node => node.Details!.Split('\n'))
            .Where(line => line.StartsWith('B') && line.Contains(" (", StringComparison.Ordinal))
            .Select(line => int.TryParse(line.AsSpan(1, line.IndexOf(' ') - 1), out var ordinal) ? ordinal : -1)
            .Where(ordinal => ordinal >= 0).ToHashSet();
        Assert.Equal(sequentialBlockCount + 2, representedOrdinals.Count);
        Assert.All(result.Document.Edges, edge => Assert.InRange(edge.Details?.Length ?? 0, 1,
            LocalFlowchartParser.MaximumDetailsLength));
        var layout = LocalFlowchartLayoutEngine.Create(result.Document);
        using var stream = new MemoryStream();
        LocalFlowchartDrawioWriter.Write(result.Document, layout, stream);
        var roundTrip = LocalFlowchartDrawioParser.Parse(stream.ToArray(), "long-control-flow.drawio");
        Assert.Equal(result.Document.Nodes.Count, roundTrip.Nodes.Count);
        Assert.Equal(result.Document.Edges.Count, roundTrip.Edges.Count);
    }

    [Fact]
    public void BehaviorChart_ReportsMissingCfgSuccessorInsteadOfThrowingDictionaryError()
    {
        var snapshot = new MethodControlFlowSnapshot("Demo.Work.Run()", "src/Work.cs", 1,
            LanguageNames.CSharp,
            [new(0, "Entry", 1, [], null, "None", new(99, "Regular", false), null),
                new(1, "Exit", 1, [], null, "None", null, null)], null);

        var exception = Assert.Throws<LocalFlowchartFormatException>(() =>
            MethodControlFlowDiagramAnalyzer.Create(snapshot));

        Assert.Contains("Roslyn branch from block 0 points to missing block 99", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("KeyNotFoundException", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VisualBasicBehaviorChart_PreservesEveryRoslynBlockAndSuccessor()
    {
        var tree = VisualBasicSyntaxTree.ParseText(VisualBasicSource, path: "src/Work.vb",
            cancellationToken: TestContext.Current.CancellationToken);
        var compilation = VisualBasicCompilation.Create("FlowFixture", [tree], References(),
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var semantic = Analyze(compilation, "src/Work.vb");
        var snapshot = Assert.IsType<MethodControlFlowSnapshot>(semantic.RequestedControlFlow);
        var result = MethodControlFlowDiagramAnalyzer.Create(snapshot);

        Assert.Equal(LanguageNames.VisualBasic, snapshot.Language);
        AssertEveryBlockAndBranchIsRepresented(snapshot, result);
        AssertDeterministicChartOutput(result.Document);
        AssertEditableXmlHasUniqueCellIdsAndValidEdgeTargets(result.Document);
        Assert.True(result.DecisionCount >= 4);
        Assert.True(result.ExplicitThrowCount >= 1);
        Assert.All(result.Document.Nodes, node => Assert.DoesNotContain("...", node.Label, StringComparison.Ordinal));
        Assert.All(result.Document.Nodes, node => Assert.InRange(node.Label.Length, 1, LocalFlowchartParser.MaximumLabelLength));
        Assert.All(result.Document.Edges.Where(edge => edge.Label is not null), edge =>
            Assert.InRange(edge.Label!.Length, 1, LocalFlowchartParser.MaximumLabelLength));
        Assert.Contains(result.Document.Edges, edge => edge.Label == "true");
        Assert.Contains(result.Document.Edges, edge => edge.Label == "false");
        Assert.Contains(result.Document.Edges, edge => edge.Label is "throw" or "rethrow");
    }

    [Fact]
    public void VisualBasicBehaviorChart_LoadsAnSdkProjectThroughMsBuildWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), $"BrownPants-VbFlow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        try
        {
            File.WriteAllText(Path.Combine(root, "Demo.vbproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <RootNamespace></RootNamespace>
                  </PropertyGroup>
                </Project>
                """, Encoding.UTF8);
            File.WriteAllText(Path.Combine(root, "src", "Work.vb"), VisualBasicSource, Encoding.UTF8);

            var semantic = CSharpSemanticAnalyzer.AnalyzeRepository(root, ["Demo.vbproj"], [], 100,
                "src/Work.vb", "Global.Demo.Work.Run(Integer)");

            Assert.Equal(1, semantic.ProjectsLoaded);
            Assert.True(semantic.ProjectCoverageComplete, string.Join(Environment.NewLine, semantic.Issues));
            var snapshot = Assert.IsType<MethodControlFlowSnapshot>(semantic.RequestedControlFlow);
            Assert.Equal(LanguageNames.VisualBasic, snapshot.Language);
            AssertEveryBlockAndBranchIsRepresented(snapshot, MethodControlFlowDiagramAnalyzer.Create(snapshot));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ChartCommands_ApplyThemesToCallerAndMethodBehaviorCharts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"BrownPants-ThemeCharts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        try
        {
            File.WriteAllText(Path.Combine(root, "Demo.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """, Encoding.UTF8);
            File.WriteAllText(Path.Combine(root, "src", "Work.cs"), """
                namespace Demo;
                public sealed class Work
                {
                    public int Run(int value)
                    {
                        if (value > 2) return Transform(value);
                        return Transform(value + 1);
                    }
                    public void Validate(int value)
                    {
                        if (value < 0) throw new System.ArgumentException();
                    }
                    private int Transform(int input) => input + 1;
                }
                """, Encoding.UTF8);
            var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ChartThemes", "blue-water.json");
            Directory.CreateDirectory(Path.Combine(root, "themes"));
            File.Copy(fixture, Path.Combine(root, "themes", "team.json"));
            var declarations = CSharpSemanticAnalyzer.AnalyzeRepository(root, ["Demo.csproj"], [], 100).Declarations!;
            var target = Assert.Single(declarations, declaration => declaration.Symbol.Contains("Transform", StringComparison.Ordinal));
            var method = Assert.Single(declarations, declaration => declaration.Symbol.Contains("Run", StringComparison.Ordinal));

            var callerOutput = new StringWriter();
            var callerError = new StringWriter();
            var callerExit = Program.Run(["chart", "callers", root, "--source", "src/Work.cs", "--method", target.Symbol,
                "--semantic", "--output", "out/callers.png", "--theme", "blue-water"], callerOutput, callerError);
            Assert.True(callerExit == 0, callerError.ToString());
            var callerXml = XDocument.Load(Path.Combine(root, "out", "callers.drawio"));
            Assert.Equal("#eaf6fa", (string?)callerXml.Descendants("mxGraphModel").Single().Attribute("background"));

            var flowOutput = new StringWriter();
            var flowError = new StringWriter();
            var flowExit = Program.Run(["chart", "flow", root, "--source", "src/Work.cs", "--method", method.Symbol,
                "--semantic", "--output", "out/flow.png", "--theme-file", "themes/team.json"], flowOutput, flowError);
            Assert.True(flowExit == 0, flowError.ToString());
            var flowXml = XDocument.Load(Path.Combine(root, "out", "flow.drawio"));
            Assert.Equal("#eaf6fa", (string?)flowXml.Descendants("mxGraphModel").Single().Attribute("background"));
            Assert.Contains(flowXml.Descendants("mxCell"), cell => (string?)cell.Attribute("vertex") == "1");

            var packArgs = new[] { "chart", "pack", root, "--source", "src/Work.cs", "--method", method.Symbol,
                "--semantic", "--output", "out/review", "--theme", "blue-water" };
            var packError = new StringWriter();
            Assert.True(Program.Run(packArgs, TextWriter.Null, packError) == 0, packError.ToString());
            var directory = Path.Combine(root, "out", "review");
            var manifest = File.ReadAllText(Path.Combine(directory, "index.json"));
            var overview = File.ReadAllText(Path.Combine(directory, "index.html"));
            Assert.Contains("src/Work.cs:6", overview, StringComparison.Ordinal);
            Assert.Contains("src/Work.cs:7", overview, StringComparison.Ordinal);
            Assert.Contains("callees.png", overview, StringComparison.Ordinal);
            Assert.Contains("2 sites", File.ReadAllText(Path.Combine(directory, "callees.drawio")), StringComparison.Ordinal);
            using var index = System.Text.Json.JsonDocument.Parse(manifest);
            var views = index.RootElement.GetProperty("Views").EnumerateArray().ToArray();
            Assert.Equal("skipped", views.Single(view => view.GetProperty("Name").GetString() == "callers")
                .GetProperty("Status").GetString());
            foreach (var name in new[] { "callees", "flow" })
            {
                Assert.True(File.Exists(Path.Combine(directory, name + ".png")));
                var xml = XDocument.Load(Path.Combine(directory, name + ".drawio"));
                Assert.Equal("#eaf6fa", (string?)xml.Descendants("mxGraphModel").Single().Attribute("background"));
            }
            Assert.Equal(1, Program.Run(packArgs, TextWriter.Null, packError));
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(directory, "index.json")));

            var validate = Assert.Single(declarations, item => item.Symbol.Contains(".Validate(", StringComparison.Ordinal));
            var exit = Program.Run(["chart", "pack", root, "--source", "src/Work.cs", "--method", validate.Symbol,
                "--semantic", "--output", "out/exits", "--view", "errors", "--tile-size", "300", "--overlap", "40"],
                TextWriter.Null, packError);
            Assert.True(exit == 0, packError.ToString());
            var exits = Path.Combine(root, "out", "exits");
            using var errors = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(exits, "index.json")));
            var single = Assert.Single(errors.RootElement.GetProperty("Views").EnumerateArray());
            Assert.Equal("errors", single.GetProperty("Name").GetString());
            Assert.Contains(single.GetProperty("Branches").EnumerateArray(), branch =>
                branch.GetProperty("Outcome").GetString() == "throw" && branch.GetProperty("Line").GetInt32() == 11);
            var html = File.ReadAllText(Path.Combine(exits, "index.html"));
            Assert.Contains("Compiler branches", html, StringComparison.Ordinal);
            Assert.Contains("class=\"canvas\"", html, StringComparison.Ordinal);
            Assert.Contains("Individual tiles", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            foreach (var file in single.GetProperty("Files").EnumerateArray())
                Assert.Contains(file.GetString()!, html, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BehaviorChart_RejectsUnavailableOrIncompleteGraphInsteadOfGuessing()
    {
        var failed = new MethodControlFlowSnapshot("global::Demo.Work.Run()", "src/Work.cs", 1,
            LanguageNames.CSharp, Array.Empty<MethodControlFlowBlock>(), "Roslyn CFG unavailable.");

        var exception = Assert.Throws<LocalFlowchartFormatException>(() => MethodControlFlowDiagramAnalyzer.Create(failed));

        Assert.Contains("Roslyn CFG unavailable", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BehaviorChart_CommandRequiresSemanticOptInAndRejectsSourceTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), $"BrownPants-FlowCommand-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var outputPath = Path.Combine(root, "out", "flow.png");
            var args = new[] { "chart", "flow", root, "--source", "src/Work.cs", "--method",
                "global::Demo.Work.Run()", "--output", "out/flow.png" };
            var optInError = new StringWriter();

            Assert.Equal(2, Program.Run(args, TextWriter.Null, optInError));
            Assert.Contains("explicit --semantic", optInError.ToString(), StringComparison.Ordinal);
            Assert.False(File.Exists(outputPath));

            var traversalError = new StringWriter();
            var traversalArgs = args.Concat(new[] { "--semantic" }).ToArray();
            traversalArgs[4] = "../outside.cs";
            Assert.Equal(1, Program.Run(traversalArgs, TextWriter.Null, traversalError));
            Assert.Contains("repository-relative", traversalError.ToString(), StringComparison.Ordinal);
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static CSharpSemanticAnalysis Analyze(Compilation compilation, string sourcePath)
    {
        var firstPass = CSharpSemanticAnalyzer.AnalyzeCompilations(
            [("fixture.csproj", compilation)], 1, 100, ".");
        var method = Assert.Single(firstPass.Declarations!, declaration => declaration.Path == sourcePath
            && declaration.Symbol.Contains("Demo.Work.Run", StringComparison.Ordinal));
        return CSharpSemanticAnalyzer.AnalyzeCompilations(
            [("fixture.csproj", compilation)], 1, 100, ".", 100_000, sourcePath, method.Symbol);
    }

    private static MetadataReference[] References() =>
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

    private static int IsExplicitTerminal(MethodControlFlowBranch? branch) =>
        branch?.DestinationOrdinal is null
            && branch?.Semantics is "Throw" or "Rethrow" or "StructuredExceptionHandling" or "ProgramTermination" ? 1 : 0;

    private static void AssertEveryBlockAndBranchIsRepresented(MethodControlFlowSnapshot snapshot,
        MethodControlFlowDiagramResult result)
    {
        var expectedVisibleEdges = 0;
        foreach (var block in snapshot.Blocks)
        {
            var owner = Assert.Single(result.Document.Nodes, node =>
                node.Details?.Contains($"\nB{block.Ordinal} (", StringComparison.Ordinal) == true);
            Assert.Contains($"src/Work.{(snapshot.Language == LanguageNames.CSharp ? "cs" : "vb")}:{block.SourceLine}",
                owner.Details!, StringComparison.Ordinal);
            foreach (var (branch, name) in new[]
            {
                (block.Conditional, "Conditional successor"),
                (block.FallThrough, "Fall-through successor")
            })
            {
                if (branch is null) continue;
                var destination = branch.DestinationOrdinal is int target ? $"B{target}" : "none";
                Assert.Contains($"{name}: {destination} ({branch.Semantics})", owner.Details!, StringComparison.Ordinal);
                if (branch.DestinationOrdinal is not int targetOrdinal)
                {
                    if (IsExplicitTerminal(branch) == 1) expectedVisibleEdges++;
                    continue;
                }

                var targetNode = Assert.Single(result.Document.Nodes, node =>
                    node.Details?.Contains($"\nB{targetOrdinal} (", StringComparison.Ordinal) == true);
                if (owner.Id != targetNode.Id)
                {
                    expectedVisibleEdges++;
                    var renderedEdges = result.Document.Edges.Where(edge => edge.FromId == owner.Id
                        && edge.ToId == targetNode.Id
                        && edge.Details?.Contains(branch.Semantics, StringComparison.Ordinal) == true).ToArray();
                    Assert.NotEmpty(renderedEdges);
                    if (block.BranchValue is not null && block.ConditionKind is "WhenTrue" or "WhenFalse")
                    {
                        var branchTakesCondition = branch.IsConditional == (block.ConditionKind == "WhenTrue");
                        Assert.Contains(renderedEdges, edge => edge.Label == (branchTakesCondition ? "true" : "false"));
                    }
                }
            }
        }
        Assert.Equal(expectedVisibleEdges, result.Document.Edges.Count);
    }

    private static void AssertEditableXmlHasUniqueCellIdsAndValidEdgeTargets(LocalFlowchartDocument document)
    {
        var xml = XDocument.Parse(Encoding.UTF8.GetString(LocalFlowchartDrawioWriter.Write(document)));
        var cells = xml.Descendants("mxCell")
            .Where(cell => cell.Attribute("vertex")?.Value == "1" || cell.Attribute("edge")?.Value == "1")
            .ToArray();
        var ids = cells.Select(cell => (string?)cell.Attribute("id")).ToArray();
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());

        var nodeIds = cells.Where(cell => cell.Attribute("vertex")?.Value == "1")
            .Select(cell => (string)cell.Attribute("id")!).ToHashSet(StringComparer.Ordinal);
        foreach (var edge in cells.Where(cell => cell.Attribute("edge")?.Value == "1"))
        {
            Assert.Contains((string)edge.Attribute("source")!, nodeIds);
            Assert.Contains((string)edge.Attribute("target")!, nodeIds);
        }
    }

    private static void AssertDeterministicChartOutput(LocalFlowchartDocument document)
    {
        Assert.Equal(LocalFlowchartPngRenderer.Render(document), LocalFlowchartPngRenderer.Render(document));
        Assert.Equal(LocalFlowchartDrawioWriter.Write(document), LocalFlowchartDrawioWriter.Write(document));
    }
}
