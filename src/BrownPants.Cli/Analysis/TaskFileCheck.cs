using System.Text.RegularExpressions;

namespace BrownPants.Cli.Analysis;

internal sealed partial record TaskFileCheck(List<string> Found, List<string> Missing, int Skipped, bool Truncated)
{
    public static TaskFileCheck Scan(string root, IReadOnlyList<SddWorkbenchTask> tasks)
    {
        var found = new List<string>();
        var missing = new List<string>();
        var skipped = 0;
        foreach (var task in tasks)
        {
            foreach (Match match in InlineCode().Matches(task.Text))
            {
                var path = match.Groups[1].Value.Replace('\\', '/');
                if (!path.Contains('/') || !Path.HasExtension(path)) continue;
                if (found.Count + missing.Count + skipped == 200)
                    return new(found, missing, skipped, true);
                switch (Exists(root, path))
                {
                    case true: found.Add(task.Id); break;
                    case false: missing.Add(task.Id); break;
                    default: skipped++; break;
                }
            }
        }
        return new(found, missing, skipped, false);
    }

    private static bool? Exists(string root, string path)
    {
        if (path.Length > 512) return null;
        var parts = path.Split('/');
        if (parts.Length > 32 || parts.Any(part => !SafeSegment().IsMatch(part) ||
            part.EndsWith('.') || RepositoryScanner.IsIgnoredDirectoryName(part))) return null;
        try
        {
            var current = root;
            for (var i = 0; i < parts.Length; i++)
            {
                current = Path.Combine(current, parts[i]);
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return null;
                if (attributes.HasFlag(FileAttributes.Directory) != (i < parts.Length - 1)) return null;
            }
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [GeneratedRegex(@"`([^`\r\n]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"^[a-zA-Z0-9_-][a-zA-Z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSegment();
}
