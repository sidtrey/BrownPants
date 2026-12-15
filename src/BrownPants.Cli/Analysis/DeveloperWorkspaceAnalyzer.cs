using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BrownPants.Cli.Analysis;

public sealed record DeveloperWorkspaceAnalysis(int FileCount, int OmittedFileCount,
    IReadOnlyList<DeveloperWorkspace> Workspaces);
public sealed record DeveloperWorkspace(string Path, string Kind, string Status, int OmittedMemberCount,
    IReadOnlyList<WorkspaceMember> Members);
public sealed record WorkspaceMember(string Kind, string? Path, string Status);

internal static partial class DeveloperWorkspaceAnalyzer
{
    private const int FileLimit = 1_048_576;
    private const int TotalLimit = 16 * FileLimit;

    [GeneratedRegex("""^\s*Project\("[^"]+"\)\s*=\s*"[^"]*"\s*,\s*"([^"]+)"\s*,""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SolutionProject();

    internal static DeveloperWorkspaceAnalysis Analyze(string root, IReadOnlyList<string> files, int limit)
    {
        var paths = files.Where(path => Path.GetExtension(path).ToLowerInvariant() is
            ".sln" or ".slnx" or ".slnf" or ".code-workspace").Order(RepositoryPathComparer.Instance).ToArray();
        if (paths.Length == 0) return new(0, 0, []);
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var known = files.ToHashSet(comparison);
        var folders = new HashSet<string>(comparison) { "." };
        foreach (var file in files)
        {
            var slash = file.LastIndexOf('/');
            while (slash > 0 && folders.Add(file[..slash])) slash = file.LastIndexOf('/', slash - 1);
        }
        var workspaces = new List<DeveloperWorkspace>();
        var remaining = TotalLimit;
        var memberBudget = limit;
        foreach (var path in paths.Take(limit))
        {
            var kind = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".code-workspace" => "VS Code workspace",
                ".slnf" => "Visual Studio solution filter",
                ".slnx" => "Visual Studio XML solution",
                _ => "Visual Studio solution"
            };
            try
            {
                using var stream = File.OpenRead(Path.Combine(root, path));
                if (stream.Length > FileLimit || stream.Length > remaining)
                {
                    workspaces.Add(new(path, kind, stream.Length > FileLimit ? "file-limit" : "read-budget", 0, []));
                    continue;
                }
                var buffer = new byte[(int)stream.Length];
                remaining -= buffer.Length;
                stream.ReadExactly(buffer);
                using var reader = new StreamReader(new MemoryStream(buffer), new UTF8Encoding(false, true), true);
                var members = Parse(root, path, reader.ReadToEnd(), known, folders);
                var retained = members.Take(memberBudget).ToArray();
                memberBudget -= retained.Length;
                workspaces.Add(new(path, kind, "parsed", members.Count - retained.Length, retained));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                or XmlException or ArgumentException or InvalidOperationException or FormatException or NotSupportedException)
            {
                workspaces.Add(new(path, kind, exception is IOException or UnauthorizedAccessException
                    ? "unreadable" : "invalid-metadata", 0, []));
            }
        }
        return new(paths.Length, paths.Length - workspaces.Count, workspaces);
    }

    private static List<WorkspaceMember> Parse(string root, string path, string text,
        HashSet<string> known, HashSet<string> folders)
    {
        var result = new List<WorkspaceMember>();
        var directory = Path.GetDirectoryName(Path.Combine(root, path))!;
        string? Add(string kind, string? value, string? relativeTo)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
            {
                result.Add(new(kind, null, "invalid-path"));
                return null;
            }
            var normalized = value.Replace('\\', '/');
            if (relativeTo is null || normalized.StartsWith('/') || normalized.Contains(':')
                || normalized.Contains('$') || normalized.Contains('%'))
            {
                result.Add(new(kind, null, "external-or-unsupported"));
                return null;
            }
            var fullPath = Path.GetFullPath(normalized, relativeTo);
            var local = Path.GetRelativePath(root, fullPath).Replace('\\', '/').TrimEnd('/');
            if (local == ".." || local.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(local))
            {
                result.Add(new(kind, null, "outside-root"));
                return null;
            }
            var found = kind == "folder" ? folders.Contains(local) : known.Contains(local);
            result.Add(new(kind, local, found ? "discovered" : "not-in-inventory"));
            return fullPath;
        }

        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".sln":
                if (!text.TrimStart().StartsWith("Microsoft Visual Studio Solution File", StringComparison.Ordinal))
                    throw new FormatException();
                foreach (var line in text.Split('\n'))
                {
                    var match = SolutionProject().Match(line);
                    if (match.Success && match.Groups[1].Value.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
                        Add("project", match.Groups[1].Value, directory);
                }
                break;
            case ".slnx":
                using (var xml = XmlReader.Create(new StringReader(text), new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    var solution = XElement.Load(xml);
                    if (solution.Name.LocalName != "Solution") throw new FormatException();
                    foreach (var project in solution.Descendants().Where(item => item.Name.LocalName == "Project"))
                        Add("project", (string?)project.Attribute("Path"), directory);
                }
                break;
            default:
                using (var json = JsonDocument.Parse(text, new JsonDocumentOptions
                    { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
                {
                    if (path.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase))
                    {
                        var solution = Required(json.RootElement, "solution");
                        var file = Add("solution", Required(solution, "path").GetString(), directory);
                        foreach (var project in Required(solution, "projects").EnumerateArray())
                            Add("project", project.GetString(), file is null ? null : Path.GetDirectoryName(file));
                    }
                    else
                    {
                        foreach (var folder in Required(json.RootElement, "folders").EnumerateArray())
                        {
                            if (folder.TryGetProperty("path", out var value)) Add("folder", value.GetString(), directory);
                            else result.Add(new("folder", null, folder.TryGetProperty("uri", out _) ? "unsupported-uri" : "invalid-path"));
                        }
                    }
                }
                break;
        }
        return result;
    }

    private static JsonElement Required(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) ? value : throw new FormatException();
}
