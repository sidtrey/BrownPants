using System.Text;

namespace BrownPants.Cli.Analysis;

internal sealed record ChartCallSite(string Caller, string Target, string Path, int Line, int? Column,
    string Kind, int Hop, string FromId, string ToId, ChartSignal Signals);

internal sealed record CallTreeDiagramResult(LocalFlowchartDocument Document, bool IsComplete,
    IReadOnlyList<string> Limitations, int DirectCallerCount, int TransitiveCallerCount,
    int TestCandidateCount, int OmittedRelationshipCount, string RootId, IReadOnlyList<ChartCallSite> Sites);

internal static class CallTreeDiagramAnalyzer
{
    internal static CallTreeDiagramResult Analyze(CSharpSemanticAnalysis semantic, string sourcePath,
        string exactMethod, int maximumDepth, int sampleLimit, bool outgoing = false, bool compact = false)
    {
        if (maximumDepth is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(maximumDepth), "Depth must be between 1 and 100.");
        if (sampleLimit is < 1 or > 10_000)
            throw new ArgumentOutOfRangeException(nameof(sampleLimit), "Sample limit must be between 1 and 10000.");

        sourcePath = NormalizePath(sourcePath);
        var declarations = semantic.Declarations ?? Array.Empty<CSharpSemanticDeclaration>();
        var rootDeclaration = declarations.Where(item => string.Equals(NormalizePath(item.Path), sourcePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && string.Equals(item.Symbol, exactMethod, StringComparison.Ordinal))
            .OrderBy(item => item.Line).FirstOrDefault();
        if (rootDeclaration is null)
            throw new LocalFlowchartFormatException(
                $"No compiler-resolved declaration exactly matching '{exactMethod}' was found in '{sourcePath}'. Check the fully qualified signature and semantic project coverage.");

        var calls = semantic.ImpactGraphCalls ?? semantic.ResolvedCalls;
        string Neighbor(CSharpResolvedCall call) => outgoing ? TargetIdentity(call) : call.Caller;
        var adjacency = calls.GroupBy(call => outgoing ? call.Caller : TargetIdentity(call), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(call => call.Path, StringComparer.Ordinal)
                .ThenBy(call => call.Line).ThenBy(call => call.SourceColumn ?? 0)
                .ThenBy(Neighbor, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var declarationBySymbol = declarations.GroupBy(item => item.Symbol, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(item => item.Path, StringComparer.Ordinal)
                .ThenBy(item => item.Line).First(), StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal) { [rootDeclaration.Symbol] = 0 };
        var pending = new Queue<string>();
        pending.Enqueue(rootDeclaration.Symbol);
        var retainedEdges = new List<(CSharpResolvedCall Call, int Depth)>();
        var omitted = 0;
        var depthLimited = false;

        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            var currentDepth = depths[current];
            if (currentDepth >= maximumDepth)
            {
                depthLimited |= adjacency.ContainsKey(current);
                continue;
            }
            if (!adjacency.TryGetValue(current, out var relationships)) continue;

            foreach (var call in relationships)
            {
                var neighbor = Neighbor(call);
                if (string.IsNullOrWhiteSpace(neighbor) || neighbor == "<unknown>")
                {
                    omitted++;
                    continue;
                }
                if (retainedEdges.Count >= sampleLimit)
                {
                    omitted++;
                    continue;
                }
                var neighborDepth = currentDepth + 1;
                retainedEdges.Add((call, neighborDepth));
                if (depths.TryGetValue(neighbor, out var priorDepth) && priorDepth <= neighborDepth) continue;
                if (depths.Count >= sampleLimit + 1)
                {
                    omitted++;
                    retainedEdges.RemoveAt(retainedEdges.Count - 1);
                    continue;
                }
                depths[neighbor] = neighborDepth;
                pending.Enqueue(neighbor);
            }
        }

        var limitations = new SortedSet<string>(StringComparer.Ordinal);
        if (!semantic.ProjectCoverageComplete || semantic.ProjectsLoaded < semantic.ProjectsDiscovered)
            limitations.Add($"Only {semantic.ProjectsLoaded} of {semantic.ProjectsDiscovered} managed projects loaded successfully.");
        var workspaceIssues = Math.Max(semantic.WorkspaceIssueCount, semantic.Issues.Count);
        if (workspaceIssues > 0)
            limitations.Add($"Semantic workspace reported {workspaceIssues} issue(s).");
        if (semantic.CompilerErrorCount > 0)
            limitations.Add($"The workspace reported {semantic.CompilerErrorCount} compiler error(s). Bindings may be incomplete.");
        var unresolvedCalls = semantic.UnresolvedInvocationCount + semantic.UnresolvedConstructorCount;
        if (unresolvedCalls > 0)
            limitations.Add($"{unresolvedCalls} invocation or constructor relationship(s) could not be resolved.");
        if (semantic.UnresolvedDelegateTargetCount > 0)
            limitations.Add($"{semantic.UnresolvedDelegateTargetCount} delegate target(s) could not be resolved; delegate-based {(outgoing ? "callees" : "callers")} may be missing.");
        if (semantic.ImpactGraphOmittedCount > 0)
            limitations.Add($"The semantic call graph omitted {semantic.ImpactGraphOmittedCount} relationship(s) at its 100,000-edge safety limit.");
        else if (semantic.ImpactGraphCalls is null
            && semantic.ResolvedCalls.Count < semantic.ResolvedInvocationCount + semantic.ResolvedConstructorCount
                + semantic.ResolvedDelegateTargetCount)
            limitations.Add("Resolved call relationships were sampled in the semantic report.");
        if (semantic.DeclarationCount > declarations.Count)
            limitations.Add($"Method declarations were sampled: {declarations.Count} of {semantic.DeclarationCount} retained.");
        if (omitted > 0)
            limitations.Add($"The requested diagram omitted {omitted} relationship(s) at the sample limit of {sampleLimit}.");
        if (depthLimited)
            limitations.Add(outgoing ? $"Callee traversal stopped at depth {maximumDepth}. Further dependencies may exist."
                : $"Caller traversal stopped at depth {maximumDepth}; additional callers may exist beyond that depth.");

        var nodes = new List<LocalFlowchartNode>();
        var nodeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodeDepths = new Dictionary<string, int>(StringComparer.Ordinal);
        var callSiteIds = new HashSet<string>(StringComparer.Ordinal);
        var order = 0;
        var methodSymbols = retainedEdges.Select(item => Neighbor(item.Call)).Append(rootDeclaration.Symbol)
            .Distinct(StringComparer.Ordinal).ToArray();
        var methodLabelBases = methodSymbols.ToDictionary(symbol => symbol,
            symbol => MethodLabelBase(symbol, declarationBySymbol.GetValueOrDefault(symbol),
                string.Equals(symbol, rootDeclaration.Symbol, StringComparison.Ordinal)), StringComparer.Ordinal);
        var methodLabelSuffixes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var collision in methodSymbols.GroupBy(symbol => methodLabelBases[symbol], StringComparer.Ordinal)
            .Where(group => group.Count() > 1))
        {
            var index = 0;
            foreach (var symbol in collision.OrderBy(symbol => symbol, StringComparer.Ordinal))
                methodLabelSuffixes[symbol] = MethodLabelSuffix(symbol, ++index);
        }
        string AddMethodNode(string symbol, CSharpSemanticDeclaration? declaration, bool isRoot)
        {
            if (nodeIds.TryGetValue(symbol, out var existing)) return existing;
            var id = $"m{nodeIds.Count:D5}";
            nodeIds.Add(symbol, id);
            nodeDepths[id] = depths.GetValueOrDefault(symbol, int.MaxValue);
            var isTest = declaration is not null && RepositoryScanner.IsTestPath(declaration.Path);
            var label = methodLabelSuffixes.TryGetValue(symbol, out var suffix)
                ? BoundVisibleLabelWithSuffix(methodLabelBases[symbol], suffix)
                : BoundVisibleLabel(methodLabelBases[symbol]);
            if (isRoot && compact && limitations.Count > 0)
                label = BoundVisibleLabel("Partial analysis - " + label);
            nodes.Add(new LocalFlowchartNode(id,
                isRoot ? (outgoing ? LocalFlowchartNodeShape.Start : LocalFlowchartNodeShape.End) : isTest ? LocalFlowchartNodeShape.InputOutput : LocalFlowchartNodeShape.Process,
                label, declaration?.Line ?? 1, order++,
                declaration is null ? $"Compiler symbol: {symbol}" : $"Compiler symbol: {symbol}\nDeclared at: {declaration.Path}:{declaration.Line}"));
            return id;
        }

        AddMethodNode(rootDeclaration.Symbol, rootDeclaration, true);
        foreach (var symbol in methodSymbols
            .OrderBy(symbol => depths.GetValueOrDefault(symbol, int.MaxValue))
            .ThenBy(symbol => symbol, StringComparer.Ordinal))
            AddMethodNode(symbol, declarationBySymbol.GetValueOrDefault(symbol), false);

        var edges = new List<LocalFlowchartEdge>(retainedEdges.Count * 2);
        if (compact)
        {
            foreach (var group in retainedEdges.GroupBy(item => (item.Call.Caller, Target: TargetIdentity(item.Call))))
            {
                var sites = group.Select(item => item.Call).ToArray();
                var details = string.Join("\n", sites.Select(call =>
                    $"{call.RelationshipKind} at {call.Path}:{call.Line}" +
                    (call.SourceColumn is int column ? $":{column}" : "")));
                if (LocalFlowchartParser.ExceedsUnicodeScalarLimit(details, LocalFlowchartParser.MaximumDetailsLength))
                    details = $"{sites.Length} call sites. See the source list in index.html or index.json.";
                edges.Add(new LocalFlowchartEdge(nodeIds[group.Key.Caller], nodeIds[group.Key.Target],
                    sites.Length == 1 ? null : $"{sites.Length} sites", sites[0].Line, edges.Count, Details: details));
            }
        }
        else
        {
            foreach (var (item, edgeOrder) in retainedEdges.Select((item, edgeOrder) => (item, edgeOrder)))
            {
                var callsiteId = $"c{edgeOrder:D5}";
                callSiteIds.Add(callsiteId);
                nodeDepths[callsiteId] = item.Depth;
                var sourceColumn = item.Call.SourceColumn is int column ? $":{column}" : string.Empty;
                var callsiteLabel = CallSiteLabel(item.Call, item.Depth);
                nodes.Add(new LocalFlowchartNode(callsiteId, LocalFlowchartNodeShape.Process,
                    callsiteLabel, item.Call.Line, order++,
                    $"Resolved {item.Call.RelationshipKind} call\nCaller: {item.Call.Caller}\nSource: {item.Call.Path}:{item.Call.Line}{sourceColumn}\nTarget: {TargetIdentity(item.Call)}\nHop depth: {item.Depth}"));
                edges.Add(new LocalFlowchartEdge(nodeIds[item.Call.Caller], callsiteId,
                    null, item.Call.Line, edges.Count));
                edges.Add(new LocalFlowchartEdge(callsiteId, nodeIds[TargetIdentity(item.Call)],
                    null, item.Call.Line, edges.Count));
            }
        }
        if (limitations.Count > 0 && !compact)
        {
            var warningId = $"coverage{order}";
            nodes.Add(new LocalFlowchartNode(warningId, LocalFlowchartNodeShape.Hexagon,
                "Analysis is partial. See report for gaps", 1, order));
            nodeDepths[warningId] = int.MinValue;
        }

        var directCallers = depths.Count(pair => pair.Value == 1);
        var transitiveCallers = depths.Count(pair => pair.Value > 1);
        var testCandidates = methodSymbols.Where(symbol => symbol != rootDeclaration.Symbol)
            .Count(symbol => declarationBySymbol.TryGetValue(symbol, out var declaration)
                && RepositoryScanner.IsTestPath(declaration.Path));
        var orderedNodes = nodes.OrderBy(node => nodeDepths[node.Id] == int.MinValue ? int.MaxValue
                : outgoing ? nodeDepths[node.Id] : -nodeDepths[node.Id])
            .ThenBy(node => callSiteIds.Contains(node.Id) == outgoing ? 0 : 1)
            .ThenBy(node => node.Order)
            .Select((node, index) => node with { Order = index })
            .ToArray();
        var document = new LocalFlowchartDocument(outgoing ? "callees" : "callers", sourcePath, orderedNodes, edges);
        return new CallTreeDiagramResult(document, limitations.Count == 0, limitations.ToArray(),
            directCallers, transitiveCallers, testCandidates, omitted, nodeIds[rootDeclaration.Symbol],
            retainedEdges.Select(item => new ChartCallSite(item.Call.Caller, TargetIdentity(item.Call),
                item.Call.Path, item.Call.Line, item.Call.SourceColumn, item.Call.RelationshipKind, item.Depth,
                nodeIds[item.Call.Caller], nodeIds[TargetIdentity(item.Call)],
                item.Call.Signals | (RepositoryScanner.IsTestPath(item.Call.Path) ? ChartSignal.TestPath : ChartSignal.None))).ToArray());
    }

    private static string TargetIdentity(CSharpResolvedCall call) => call.TargetIdentity ?? call.Target;

    private static string BoundVisibleLabel(string label)
    {
        var maximum = LocalFlowchartParser.MaximumLabelLength;
        if (label.Length <= maximum) return label;
        var shortened = new StringBuilder(maximum);
        foreach (var rune in label.EnumerateRunes())
        {
            if (shortened.Length + rune.Utf16SequenceLength > maximum - 3) break;
            shortened.Append(rune.ToString());
        }
        shortened.Append("...");
        return shortened.ToString();
    }

    private static string ShortName(string symbol)
    {
        var openParameters = symbol.IndexOf('(');
        var head = openParameters < 0 ? symbol : symbol[..openParameters];
        var separator = head.LastIndexOf('.');
        if (separator < 0) return head;
        var typeSeparator = head.LastIndexOf('.', separator - 1);
        return head[(typeSeparator < 0 ? separator : typeSeparator + 1)..];
    }

    private static string MethodLabelBase(string symbol, CSharpSemanticDeclaration? declaration, bool isRoot)
    {
        var shortName = ShortName(symbol);
        if (isRoot) return $"Target: {shortName}";
        return declaration is not null && RepositoryScanner.IsTestPath(declaration.Path)
            ? $"Test candidate: {shortName[(shortName.LastIndexOf('.') + 1)..]}"
            : shortName;
    }

    private static string MethodLabelSuffix(string symbol, int index)
    {
        var opening = symbol.IndexOf('(');
        var closing = symbol.LastIndexOf(')');
        if (opening < 0 || closing <= opening) return $" #{index}";
        var parameters = symbol[(opening + 1)..closing]
            .Replace("global::", string.Empty, StringComparison.Ordinal);
        parameters = System.Text.RegularExpressions.Regex.Replace(parameters,
            @"(?:[A-Za-z_]\w*\.)+([A-Za-z_]\w*)", "$1", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return $" #{index}({parameters})";
    }

    private static string BoundVisibleLabelWithSuffix(string label, string suffix)
    {
        var maximum = LocalFlowchartParser.MaximumLabelLength;
        if (suffix.Length >= maximum - 3) suffix = suffix[..(maximum - 4)] + "...";
        var prefixBudget = maximum - suffix.Length;
        if (label.Length <= prefixBudget) return label + suffix;
        var prefix = new StringBuilder(prefixBudget);
        foreach (var rune in label.EnumerateRunes())
        {
            if (prefix.Length + rune.Utf16SequenceLength > prefixBudget - 3) break;
            prefix.Append(rune.ToString());
        }
        prefix.Append("...");
        return prefix + suffix;
    }

    private static string ShortLocation(string path)
    {
        var segments = NormalizePath(path).Split('/');
        return segments.Length < 3 ? string.Join('/', segments)
            : ".../" + string.Join('/', segments[^2..]);
    }

    private static string CallSiteLabel(CSharpResolvedCall call, int depth)
    {
        const string prefix = "Call site: ";
        var suffix = $":{call.Line}"
            + (call.SourceColumn is int column ? $":{column}" : string.Empty)
            + $" (hop {depth})";
        var path = ShortLocation(call.Path);
        var pathBudget = LocalFlowchartParser.MaximumLabelLength - prefix.Length - suffix.Length;
        if (path.Length > pathBudget)
            path = pathBudget >= 3 ? "..." + TakeLastUnicodeScalars(path, pathBudget - 3)
                : TakeLastUnicodeScalars(path, pathBudget);
        return BoundVisibleLabel(prefix + path + suffix);
    }

    private static string TakeLastUnicodeScalars(string value, int maximumUtf16Length)
    {
        var scalars = new List<System.Text.Rune>();
        foreach (var rune in value.EnumerateRunes()) scalars.Add(rune);
        var start = scalars.Count;
        var length = 0;
        while (start > 0 && length + scalars[start - 1].Utf16SequenceLength <= maximumUtf16Length)
            length += scalars[--start].Utf16SequenceLength;
        var suffix = new StringBuilder(length);
        for (var index = start; index < scalars.Count; index++) suffix.Append(scalars[index].ToString());
        return suffix.ToString();
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

}
