using System.Text.RegularExpressions;

namespace BrownPants.Cli.Analysis;

internal sealed record CodeOwnerRule(int Line, string Pattern, string[] Owners, Regex Matcher);

internal static class CodeOwnerRules
{
    internal static readonly string[] Locations = [".github/CODEOWNERS", "CODEOWNERS", "docs/CODEOWNERS"];

    internal static List<CodeOwnerRule> Parse(string text, List<string> notes)
    {
        var rules = new List<CodeOwnerRule>();
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        var number = 0;
        var ignored = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (rules.Count == 2000)
            {
                notes.Add("More than 2,000 ownership rules. Declarations withheld to preserve last-match precedence.");
                return [];
            }
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var pattern = parts[0];
            var owners = parts.Skip(1).TakeWhile(part => !part.StartsWith('#')).Distinct(StringComparer.Ordinal).ToArray();
            if (pattern.Length > 200 || pattern[0] == '!' || pattern.IndexOfAny(['[', ']', '\\']) >= 0
                || owners.Any(owner => !Regex.IsMatch(owner, @"^(?:@[\w.-]+(?:/[\w.-]+)?|[^\s@]+@[^\s@]+)$")))
            {
                ignored++;
                continue;
            }
            var directory = pattern.EndsWith('/');
            var anchored = pattern.StartsWith('/') || pattern.TrimEnd('/').Contains('/');
            var segments = pattern.Trim('/').Split('/');
            var expression = anchored ? "^" : "(?:^|/)";
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment == "**")
                    expression += i == segments.Length - 1 ? ".*" : "(?:[^/]+/)*";
                else
                {
                    expression += Regex.Escape(segment).Replace(@"\*", "[^/]*", StringComparison.Ordinal)
                        .Replace(@"\?", "[^/]", StringComparison.Ordinal);
                    if (i < segments.Length - 1) expression += "/";
                }
            }
            expression += directory ? "/" : segments[^1].IndexOfAny(['*', '?']) < 0 ? "(?:/|\\z)" : "\\z";
            try
            {
                rules.Add(new(number, pattern, owners, new Regex(expression,
                    RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline)));
            }
            catch (NotSupportedException) { ignored++; }
        }
        if (ignored > 0) notes.Add($"Skipped {ignored} invalid or unsupported CODEOWNERS rules. Matches may be incomplete.");
        rules.Reverse();
        return rules;
    }
}
