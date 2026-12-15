using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;

namespace BrownPants.Cli.Analysis;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<ChartSignal>))]
internal enum ChartSignal
{
    None = 0,
    EntryPoint = 1,
    TestPath = 2,
    ServiceRegistration = 4,
    FactoryName = 8,
    PersistenceApi = 16,
    RepositoryName = 32,
    UiDispatch = 64,
    NativeImport = 128,
    RetryName = 256
}

internal static class ChartSignalDetector
{
    internal static ChartSignal Detect(IMethodSymbol method, bool entryPoint)
    {
        var signals = entryPoint ? ChartSignal.EntryPoint : ChartSignal.None;
        var type = (method.ReducedFrom ?? method).ContainingType;
        if (type is null) return signals;
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        var name = method.Name;
        if (method.GetDllImportData() is not null || method.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == "System.Runtime.InteropServices.LibraryImportAttribute"))
            signals |= ChartSignal.NativeImport;
        if (ns is "System.Windows.Forms" or "System.Windows.Threading" or "System.Threading"
            && type.Name is "Control" or "Dispatcher" or "SynchronizationContext"
            && name is "Invoke" or "InvokeAsync" or "BeginInvoke" or "EndInvoke" or "Post" or "Send")
            signals |= ChartSignal.UiDispatch;
        if (ns == "Microsoft.Extensions.DependencyInjection" && name is "AddTransient" or "AddSingleton"
            or "AddScoped" or "TryAddTransient" or "TryAddSingleton" or "TryAddScoped"
            or "GetRequiredService" or "GetService" or "GetServices" or "CreateScope")
            signals |= ChartSignal.ServiceRegistration;
        if (type.Name.EndsWith("Factory", StringComparison.Ordinal) || name is "AddTransient" or "AddScoped"
            or "AddSingleton" or "GetRequiredService" or "GetService")
            signals |= ChartSignal.FactoryName;
        if (ns is "NHibernate" or "Microsoft.EntityFrameworkCore" or "System.Data.Common"
            or "System.Data.SqlClient" or "Microsoft.Data.SqlClient" or "Dapper" or "System.Data.Entity"
            || ns.StartsWith("NHibernate.", StringComparison.Ordinal))
            signals |= ChartSignal.PersistenceApi;
        if (type.Name.EndsWith("Repository", StringComparison.Ordinal)
            || type.Name.EndsWith("UnitOfWork", StringComparison.Ordinal)
            || type.Name.EndsWith("DataAccess", StringComparison.Ordinal))
            signals |= ChartSignal.RepositoryName;
        if (name.Contains("Retry", StringComparison.OrdinalIgnoreCase)
            || type.Name.Contains("Retry", StringComparison.OrdinalIgnoreCase))
            signals |= ChartSignal.RetryName;
        return signals;
    }
}
