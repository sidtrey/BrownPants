namespace BrownPants.Cli.Analysis;

internal sealed record FocusedChartView(string Name, string Title, bool Incoming, ChartSignal Signals, string Scope)
{
    internal static readonly FocusedChartView[] All =
    [
        new("entry", "Which executable entry points reach this method?", true, ChartSignal.EntryPoint,
            "Roslyn identified the executable entry points. Framework callbacks and routes may have other roots."),
        new("qa", "Which test paths reach this method?", true, ChartSignal.TestPath,
            "Test file paths suggest checks to review. Execution and coverage are unknown."),
        new("factories", "Where might dependencies be selected?", false,
            ChartSignal.ServiceRegistration | ChartSignal.FactoryName,
            "Service API and factory name matches are candidates. Runtime registrations and selected implementations are unknown."),
        new("persistence", "Where might data be stored or queried?", false,
            ChartSignal.PersistenceApi | ChartSignal.RepositoryName,
            "Persistence API and repository name matches may include in-memory implementations. Storage and data movement are unverified."),
        new("boundaries", "Where does the code dispatch work or call native APIs?", false,
            ChartSignal.UiDispatch | ChartSignal.NativeImport,
            "Recognized UI dispatch calls and native imports only. Thread identity, native internals and MFC message routes are unknown."),
        new("retries", "Where are retry operations referenced?", false, ChartSignal.RetryName,
            "Retry names are review candidates. Loop policy, attempt counts and runtime failures are unknown.")
    ];

    internal (LocalFlowchartDocument Document, ChartCallSite[] Sites, int Matches) Select(CallTreeDiagramResult graph)
    {
        string Near(ChartCallSite site) => Incoming ? site.ToId : site.FromId;
        string Far(ChartCallSite site) => Incoming ? site.FromId : site.ToId;
        var matches = graph.Sites.Where(site => (site.Signals & Signals) != 0).ToArray();
        var selected = matches.Select(site => (site.FromId, site.ToId)).ToHashSet();
        var frontier = matches.Select(Near).ToHashSet(StringComparer.Ordinal);
        // Walk back one breadth-first level at a time. Include tied shortest paths
        // and avoid pulling unrelated cycles or sibling branches into the view.
        var levels = graph.Sites.GroupBy(Far).ToDictionary(group => group.Key, group => group.Min(site => site.Hop));
        foreach (var site in graph.Sites.Reverse())
        {
            if (!frontier.Contains(Far(site)) || levels[Far(site)] != site.Hop || Far(site) == graph.RootId) continue;
            selected.Add((site.FromId, site.ToId));
            frontier.Add(Near(site));
        }
        var sites = graph.Sites.Where(site => selected.Contains((site.FromId, site.ToId))).ToArray();
        var nodeIds = sites.SelectMany(site => new[] { site.FromId, site.ToId }).ToHashSet(StringComparer.Ordinal);
        var endpoints = matches.Select(Far).ToHashSet(StringComparer.Ordinal);
        var nodes = graph.Document.Nodes.Where(node => nodeIds.Contains(node.Id)).Select((node, i) =>
            node with
            {
                Order = i,
                Shape = endpoints.Contains(node.Id) && node.Id != graph.RootId
                    ? LocalFlowchartNodeShape.InputOutput : node.Shape
            }).ToArray();
        var edges = graph.Document.Edges.Where(edge => selected.Contains((edge.FromId, edge.ToId)))
            .Select((edge, i) => edge with { Order = i }).ToArray();
        return (graph.Document with { Id = Name, Nodes = nodes, Edges = edges }, sites, matches.Length);
    }
}
