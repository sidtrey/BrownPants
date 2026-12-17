using System.Text.Json;
using BrownPants.Cli.Analysis;
using BrownPants.Cli.Output;

namespace BrownPants.Cli;

public static class Program
{
    private const int MaximumInvestigationClues = 20;
    private const int MaximumClueLength = 1000;

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0)
        {
            WriteGlobalHelp(output);
            return 2;
        }

        if (IsHelpToken(args[0]) || string.Equals(args[0], "help", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length == 1) { WriteGlobalHelp(output); return 0; }
            return WriteTopicHelp(args.Skip(1).ToArray(), output, error);
        }

        if (args.Skip(1).Any(IsHelpToken))
            return WriteTopicHelp(args.TakeWhile(argument => !IsHelpToken(argument)).ToArray(), output, error);

        if (string.Equals(args[0], "instructions", StringComparison.OrdinalIgnoreCase))
            return RunInstructions(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "workbench", StringComparison.OrdinalIgnoreCase))
            return RunWorkbench(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "frame", StringComparison.OrdinalIgnoreCase))
            return RunFrame(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "placement", StringComparison.OrdinalIgnoreCase))
            return RunPlacement(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "investigate", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Contains("--symptom", StringComparer.Ordinal))
                return BugResearchCommand.Run(args[1..], output, error);
            return RunInvestigation(args.Skip(1).ToArray(), output, error);
        }

        if (string.Equals(args[0], "impact", StringComparison.OrdinalIgnoreCase))
            return RunImpact(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "evidence", StringComparison.OrdinalIgnoreCase))
            return EvidenceCommand.Run(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "devops", StringComparison.OrdinalIgnoreCase))
            return RunDevOps(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "pr", StringComparison.OrdinalIgnoreCase))
        {
            var operation = args.Skip(1).FirstOrDefault();
            if (string.Equals(operation, "preview", StringComparison.OrdinalIgnoreCase))
                return PullRequestPreviewCommand.Run(args.Skip(2).ToArray(), output, error);
            if (string.Equals(operation, "create", StringComparison.OrdinalIgnoreCase))
            {
                var providerIndex = Array.FindIndex(args, argument => string.Equals(argument, "--provider", StringComparison.OrdinalIgnoreCase));
                if (providerIndex >= 0 && providerIndex + 1 < args.Length &&
                    (string.Equals(args[providerIndex + 1], "gitlab", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(args[providerIndex + 1], "bitbucket", StringComparison.OrdinalIgnoreCase)))
                    return MultiProviderPullRequestCommand.Run(args.Skip(1).ToArray(), output, error);
                return GitHubPullRequestCommand.Run(args.Skip(1).ToArray(), output, error);
            }
            error.WriteLine("Usage: brownpants pr <preview|create> --help");
            return 2;
        }

        if (string.Equals(args[0], "diagram", StringComparison.OrdinalIgnoreCase))
            return LocalFlowchartCommand.Run(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "chart", StringComparison.OrdinalIgnoreCase))
            return CallTreeDiagramCommand.Run(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "models", StringComparison.OrdinalIgnoreCase))
            return ModelRoutingCommand.Run(args.Skip(1).ToArray(), output, error);

        if (string.Equals(args[0], "winforms", StringComparison.OrdinalIgnoreCase))
            return WinFormsCommand.Run(args.Skip(1).ToArray(), output, error);

        if (!string.Equals(args[0], "inspect", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine($"Unknown command '{args[0]}'. Use --help for usage.");
            return 2;
        }

        var path = Directory.GetCurrentDirectory();
        var pathProvided = false;
        var format = "markdown";
        var sampleLimit = 200;
        var analyzeSemantics = false;
        var verifyTypeScriptSyntax = false;
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "--format")
            {
                if (++index >= args.Length)
                {
                    error.WriteLine("Missing value for --format. Expected markdown or json.");
                    return 2;
                }
                format = args[index].ToLowerInvariant();
            }
            else if (args[index] == "--limit")
            {
                if (++index >= args.Length || !int.TryParse(args[index], out sampleLimit) || sampleLimit is < 1 or > 10_000)
                {
                    error.WriteLine("Invalid --limit value. Expected an integer from 1 to 10000.");
                    return 2;
                }
            }
            else if (args[index] == "--semantic")
            {
                analyzeSemantics = true;
            }
            else if (args[index] == "--typescript-syntax")
            {
                verifyTypeScriptSyntax = true;
            }
            else if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                error.WriteLine($"Unknown option '{args[index]}'.");
                return 2;
            }
            else if (!pathProvided)
            {
                path = args[index];
                pathProvided = true;
            }
            else
            {
                error.WriteLine("Only one repository path may be supplied.");
                return 2;
            }
        }

        if (format is not ("markdown" or "json"))
        {
            error.WriteLine($"Unsupported format '{format}'. Expected markdown or json.");
            return 2;
        }

        try
        {
            var inventory = RepositoryScanner.Scan(path, sampleLimit, analyzeSemantics, verifyTypeScriptSyntax);
            output.WriteLine(format == "json"
                ? JsonSerializer.Serialize(inventory, new JsonSerializerOptions { WriteIndented = true })
                : MarkdownReport.Render(inventory));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"Unable to inspect repository: {exception.Message}");
            return 1;
        }
    }

    private static bool IsHelpToken(string argument) => argument is "--help" or "-h";

    private static int RunDevOps(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || IsHelpToken(args[0]))
        {
            output.WriteLine("Usage: brownpants devops <trace|pr> --help");
            return 0;
        }
        if (args[0].Equals("pr", StringComparison.OrdinalIgnoreCase))
            return RunDevOpsPr(args.Skip(1).ToArray(), output, error);
        if (!args[0].Equals("trace", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("Expected 'devops trace' or 'devops pr preview'.");
            return 2;
        }

        string? repository = null;
        string? feature = null;
        string? configPath = null;
        var online = false;
        var allowCustomHost = false;
        var format = "markdown";
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--feature":
                    if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])) { error.WriteLine("Missing value for --feature."); return 2; }
                    feature = args[index];
                    break;
                case "--config":
                    if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])) { error.WriteLine("Missing value for --config."); return 2; }
                    configPath = args[index];
                    break;
                case "--format":
                    if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])) { error.WriteLine("Missing value for --format."); return 2; }
                    format = args[index].ToLowerInvariant();
                    break;
                case "--online": online = true; break;
                case "--allow-custom-host": allowCustomHost = true; break;
                default:
                    if (args[index].StartsWith("-", StringComparison.Ordinal)) { error.WriteLine($"Unknown devops option '{args[index]}'."); return 2; }
                    if (repository is not null) { error.WriteLine("Only one repository path may be supplied."); return 2; }
                    repository = args[index];
                    break;
            }
        }
        if (!online) { error.WriteLine("Azure DevOps access requires explicit --online opt-in."); return 2; }
        if (string.IsNullOrWhiteSpace(feature)) { error.WriteLine("A --feature relative path is required."); return 2; }
        if (format is not ("markdown" or "json")) { error.WriteLine("Unsupported format. Expected markdown or json."); return 2; }

        try
        {
            var root = Path.GetFullPath(repository ?? Directory.GetCurrentDirectory());
            var configuration = AzureDevOpsConfiguration.Load(root, configPath, allowCustomHost);
            var token = AzureDevOpsAuthentication.AcquireTokenAsync(configuration).GetAwaiter().GetResult();
            using var client = new AzureDevOpsClient(configuration, new HttpClientHandler { AllowAutoRedirect = false }, token);
            var report = AzureDevOpsTraceabilityAnalyzer.AnalyzeAsync(configuration, feature, client).GetAwaiter().GetResult();
            output.WriteLine(format == "json" ? AzureDevOpsReportRenderer.RenderJson(report) : AzureDevOpsReportRenderer.RenderMarkdown(report));
            return report.IsComplete ? 0 : 1;
        }
        catch (AzureDevOpsAuthenticationException exception)
        {
            error.WriteLine($"Azure DevOps authentication failed: {exception.Message}");
            return 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or AzureDevOpsApiException)
        {
            error.WriteLine($"Azure DevOps trace failed: {exception.Message}");
            return 1;
        }
    }

    private static int RunDevOpsPr(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0 && args[0].Equals("create", StringComparison.OrdinalIgnoreCase))
            return RunDevOpsPrCreate(args.Skip(1).ToArray(), output, error);
        return RunDevOpsPreview(args, output, error);
    }

    private static int RunDevOpsPrCreate(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || IsHelpToken(args[0]))
        {
            output.WriteLine("Usage: brownpants devops pr create <repository> --preview <file> --online --confirm [--allow-custom-host] [--config <path>]");
            output.WriteLine("Creates exactly one draft PR and associates only work items listed in the integrity-checked preview.");
            return 0;
        }
        string? repository = null;
        string? previewPath = null;
        string? configPath = null;
        var online = false;
        var confirmed = false;
        var allowCustomHost = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--preview":
                case "--config":
                    var option = args[index];
                    if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])) { error.WriteLine($"Missing value for {option}."); return 2; }
                    if (option == "--preview") previewPath = args[index]; else configPath = args[index];
                    break;
                case "--online": online = true; break;
                case "--confirm": confirmed = true; break;
                case "--allow-custom-host": allowCustomHost = true; break;
                default:
                    if (args[index].StartsWith("-", StringComparison.Ordinal)) { error.WriteLine($"Unknown devops option '{args[index]}'."); return 2; }
                    if (repository is not null) { error.WriteLine("Only one repository path may be supplied."); return 2; }
                    repository = args[index];
                    break;
            }
        }
        if (!online || !confirmed) { error.WriteLine("Draft PR creation requires explicit --online and --confirm opt-ins."); return 2; }
        if (string.IsNullOrWhiteSpace(previewPath)) { error.WriteLine("A saved --preview file is required."); return 2; }
        try
        {
            var root = Path.GetFullPath(repository ?? Directory.GetCurrentDirectory());
            var configuration = AzureDevOpsConfiguration.Load(root, configPath, allowCustomHost);
            var content = File.ReadAllText(Path.GetFullPath(Path.IsPathRooted(previewPath) ? previewPath : Path.Combine(root, previewPath)));
            var token = AzureDevOpsAuthentication.AcquireTokenAsync(configuration).GetAwaiter().GetResult();
            using var submitter = new AzureDevOpsPullRequestSubmitter(configuration, new HttpClientHandler { AllowAutoRedirect = false }, token);
            var result = submitter.CreateDraftAsync(content).GetAwaiter().GetResult();
            output.WriteLine($"Created draft PR {result.Id}: {result.Url}");
            output.WriteLine("The PR remains a draft; BrownPants does not approve, complete, or merge it.");
            return 0;
        }
        catch (AzureDevOpsAuthenticationException exception)
        {
            error.WriteLine($"Azure DevOps authentication failed: {exception.Message}");
            return 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or AzureDevOpsApiException)
        {
            error.WriteLine($"Unable to create draft PR: {exception.Message}");
            return 1;
        }
    }

    private static int RunDevOpsPreview(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0].Equals("--help", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants devops pr preview <repository> --feature <relative-feature-path> --source <branch> --target <branch> [--online] [--output <relative-path>] [--overwrite]");
            return 0;
        }
        if (!args[0].Equals("preview", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("Only 'devops pr preview' is available in this build.");
            return 2;
        }
        string? repository = null;
        string? feature = null;
        string? source = null;
        string? target = null;
        string? configPath = null;
        string? outputPath = null;
        var online = false;
        var allowCustomHost = false;
        var overwrite = false;
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--feature":
                case "--source":
                case "--target":
                case "--config":
                case "--output":
                    var option = args[index];
                    if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])) { error.WriteLine($"Missing value for {option}."); return 2; }
                    switch (option)
                    {
                        case "--feature": feature = args[index]; break;
                        case "--source": source = args[index]; break;
                        case "--target": target = args[index]; break;
                        case "--config": configPath = args[index]; break;
                        case "--output": outputPath = args[index]; break;
                    }
                    break;
                case "--online": online = true; break;
                case "--allow-custom-host": allowCustomHost = true; break;
                case "--overwrite": overwrite = true; break;
                default:
                    if (args[index].StartsWith("-", StringComparison.Ordinal)) { error.WriteLine($"Unknown devops option '{args[index]}'."); return 2; }
                    if (repository is not null) { error.WriteLine("Only one repository path may be supplied."); return 2; }
                    repository = args[index];
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(feature) || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        { error.WriteLine("--feature, --source, and --target are required."); return 2; }
        if (overwrite && outputPath is null) { error.WriteLine("--overwrite requires --output."); return 2; }

        try
        {
            var root = Path.GetFullPath(repository ?? Directory.GetCurrentDirectory());
            var configuration = AzureDevOpsConfiguration.Load(root, configPath, allowCustomHost);
            AzureDevOpsTraceReport? trace = null;
            if (online)
            {
                var token = AzureDevOpsAuthentication.AcquireTokenAsync(configuration).GetAwaiter().GetResult();
                using var client = new AzureDevOpsClient(configuration, new HttpClientHandler { AllowAutoRedirect = false }, token);
                trace = AzureDevOpsTraceabilityAnalyzer.AnalyzeAsync(configuration, feature, client).GetAwaiter().GetResult();
            }
            var preview = PullRequestPreviewAnalyzer.Analyze(root, feature, source, target, configuration.Repository, trace);
            var rendered = PullRequestPreviewRenderer.Render(preview);
            if (outputPath is null) output.Write(rendered);
            else
            {
                var destination = ResolveRepositoryOutput(root, outputPath);
                if (HasReparsePointAncestor(destination, root)) throw new ArgumentException("Preview output cannot pass through a symbolic link or reparse point.");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (overwrite) File.WriteAllText(destination, rendered);
                else
                {
                    using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var writer = new StreamWriter(stream);
                    writer.Write(rendered);
                }
                output.WriteLine($"Created PR preview: {Path.GetRelativePath(root, destination).Replace('\\', '/')}");
            }
            return preview.IsComplete ? 0 : 1;
        }
        catch (AzureDevOpsAuthenticationException exception)
        {
            error.WriteLine($"Azure DevOps authentication failed: {exception.Message}");
            return 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or AzureDevOpsApiException)
        {
            error.WriteLine($"Unable to create PR preview: {exception.Message}");
            return 1;
        }
    }

    private static string ResolveRepositoryOutput(string root, string relativePath)
    {
        if (Path.IsPathRooted(relativePath)) throw new ArgumentException("Preview output must be a repository-relative path.");
        var destination = Path.GetFullPath(Path.Combine(root, relativePath));
        var relative = Path.GetRelativePath(root, destination);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new ArgumentException("Preview output must remain inside the repository.");
        return destination;
    }

    private static int WriteTopicHelp(string[] topicParts, TextWriter output, TextWriter error)
    {
        var topic = string.Join(' ', topicParts);
        var command = topicParts.FirstOrDefault() ?? string.Empty;
        if (string.Equals(command, "help", StringComparison.OrdinalIgnoreCase))
            topic = string.Join(' ', topicParts.Skip(1));
        command = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        var frameOperation = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() ?? string.Empty;

        if (string.IsNullOrEmpty(command)) { WriteGlobalHelp(output); return 0; }
        if (command.Equals("devops", StringComparison.OrdinalIgnoreCase))
        {
            if (frameOperation.Equals("trace", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Usage: brownpants devops trace <repository> --feature <relative-feature-path> --online [--allow-custom-host] [--config <path>] [--format markdown|json]");
                output.WriteLine("  --online             Required before credentials are read or HTTP requests are made.");
                output.WriteLine("  Configure authenticationScheme as entra-browser or use BROWNPANTS_AZURE_DEVOPS_TOKEN for token authentication.");
                return 0;
            }
            if (frameOperation.Equals("pr", StringComparison.OrdinalIgnoreCase))
            {
                var prOperation = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(2).FirstOrDefault() ?? string.Empty;
                if (prOperation.Equals("create", StringComparison.OrdinalIgnoreCase))
                {
                    output.WriteLine("Usage: brownpants devops pr create <repository> --preview <file> --online --confirm [--allow-custom-host] [--config <path>]");
                    output.WriteLine("  --confirm            Required before creating one draft PR from the saved preview.");
                    output.WriteLine("  --online             Required before credentials are read or HTTP requests are made.");
                    return 0;
                }
                output.WriteLine("Usage: brownpants devops pr preview <repository> --feature <relative-feature-path> --source <branch> --target <branch> [--online] [--output <relative-path>] [--overwrite]");
                return 0;
            }
            output.WriteLine("Usage: brownpants devops <trace|pr> --help");
            return 0;
        }
        if (command.Equals("pr", StringComparison.OrdinalIgnoreCase))
        {
            if (frameOperation.Equals("preview", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Usage: brownpants pr preview <repository> --feature <relative-feature-path> --repository <provider-repository> --source <branch> --target <branch> [--compare] [--checks <relative.json>] [--output <relative-path>] [--overwrite]");
                output.WriteLine("Creates a provider-independent local preview. It does not read credentials or access the network.");
                return 0;
            }
            if (frameOperation.Equals("create", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Usage: brownpants pr create <repository> --provider github|gitlab|bitbucket --preview <relative-path> --repository <provider-repository> --source <branch> --target <branch> --confirm --online");
                output.WriteLine("Both --confirm and --online are required before provider credentials or the network are used.");
                return 0;
            }
            output.WriteLine("Usage: brownpants pr <preview|create> --help");
            return 0;
        }
        if (command.Equals("inspect", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants inspect [path] [--format markdown|json] [--limit 1..10000] [--semantic] [--typescript-syntax]");
            output.WriteLine("  path                 Repository to inspect (default: current directory).");
            output.WriteLine("  --format             Report as markdown (default) or json.");
            output.WriteLine("  --limit              Maximum sampled entries, from 1 to 10000 (default: 200).");
            output.WriteLine("  --semantic           Opt in to MSBuild project loading and semantic call-target resolution.");
            output.WriteLine("  --typescript-syntax  Opt in to a local Node.js TypeScript parser for JS/TS syntax only.");
            output.WriteLine("Without --semantic, invocation names are syntax-only and targets are not resolved.");
            output.WriteLine("--typescript-syntax loads the repository-local TypeScript parser; it does not build or type-check.");
            output.WriteLine("Semantic reports include project coverage and compiler diagnostics; partial coverage is identified.");
            output.WriteLine("Semantic project evaluation may execute imported MSBuild targets.");
            return 0;
        }
        if (command.Equals("investigate", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants investigate [path] --clue <text> [--clue <text> ...] [--format markdown|json] [--limit 1..10000]");
            output.WriteLine(BugResearchCommand.Usage);
            output.WriteLine("The optional method charts use Roslyn. Imported MSBuild targets may execute with --semantic.");
            output.WriteLine("  --clue               Literal identifier, error phrase, or path fragment; repeatable (up to 20).");
            output.WriteLine("  --format             Report as markdown (default) or json.");
            output.WriteLine("  --limit              Maximum sampled entries, from 1 to 10000 (default: 200).");
            return 0;
        }
        if (command.Equals("impact", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants impact <repository> --changed <relative-source-path> [--changed <relative-source-path> ...] [--format markdown|json] [--limit 1..10000]");
            output.WriteLine("  --changed            Repository-relative C#, Visual Basic, or C/C++ source path; repeatable.");
            output.WriteLine("  --format             Report as markdown (default) or json.");
            output.WriteLine("  --limit              Maximum sampled entries, from 1 to 10000 (default: 200).");
            return 0;
        }
        if (command.Equals("evidence", StringComparison.OrdinalIgnoreCase))
            return EvidenceCommand.Run(new[] { "--help" }, output, error);
        if (command.Equals("instructions", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants instructions [path] [--source <relative-path>] [--section <anchor>] [--format markdown|json]");
            output.WriteLine("  --source             Include one repository-relative instruction file; repeatable.");
            output.WriteLine("  --section            Retrieve one Markdown section from the single selected --source.");
            output.WriteLine("  --format             Report as markdown (default) or json.");
            return 0;
        }
        if (command.Equals("workbench", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants workbench [repository] [--handoff <phase> [--previous-feature <directory>] [--counts-only] [--check-task-files]] [--engine speckit|openspec] [--feature <relative-feature-directory>] [--output <relative-html-path>] [--overwrite]");
            output.WriteLine("  --engine            Workflow format (default: speckit; OpenSpec supports openspec/changes/<name>).");
            output.WriteLine("  --feature           Feature/change directory for the selected --engine; OpenSpec paths use openspec/changes/<name>.");
            output.WriteLine("  Spec Kit selection: --feature, then SPECIFY_FEATURE_DIRECTORY, then .specify/feature.json. No pointer writes.");
            output.WriteLine("  --save-checkpoint <name>  Save local Spec Kit comparison data instead of HTML. Never overwrites.");
            output.WriteLine("  --since-checkpoint <name> Compare a handoff with a saved checkpoint of this feature.");
            output.WriteLine("  --previous-feature  Compare a handoff with an earlier repository-relative Spec Kit feature snapshot.");
            output.WriteLine("  --check-task-files  Check metadata for up to 200 inline code file references in Spec Kit tasks.");
            output.WriteLine("  --counts-only       Omit task and criterion IDs from a handoff.");
            output.WriteLine("  --handoff           Print a Spec Kit brief for refine, plan, implement, review, or retro instead of writing HTML.");
            output.WriteLine("  --output            HTML path under the repository (default: TestResults/brownpants-workbench.html).");
            output.WriteLine("  --overwrite         Replace an existing report; feature artifacts remain protected.");
            output.WriteLine("The report opens directly from disk, makes no network requests, and exports review notes without changing feature files.");
            return 0;
        }
        if (command.Equals("placement", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Usage: brownpants placement --rule <text> [--scope repository|feature|unknown] [--durability enduring|feature|unknown] [--purpose principle|outcome|agent-workflow|mixed|unknown] [--format markdown|json]");
            output.WriteLine("  --rule               Requirement or instruction to classify (required).");
            output.WriteLine("  --scope, --durability, --purpose  Optional context; each defaults to unknown.");
            output.WriteLine("  --format             Report as markdown (default) or json.");
            return 0;
        }
        if (command.Equals("diagram", StringComparison.OrdinalIgnoreCase))
            return LocalFlowchartCommand.WriteHelp(output);
        if (command.Equals("chart", StringComparison.OrdinalIgnoreCase))
        {
            var chartTopics = topic.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
            if (chartTopics.Length > 0 && chartTopics[0].Equals("flow", StringComparison.OrdinalIgnoreCase))
                return MethodControlFlowDiagramCommand.WriteHelp(output);
            return CallTreeDiagramCommand.Run(chartTopics.Append("--help").ToArray(), output, error);
        }
        if (command.Equals("models", StringComparison.OrdinalIgnoreCase))
            return ModelRoutingCommand.WriteHelp(output);
        if (command.Equals("winforms", StringComparison.OrdinalIgnoreCase))
            return WinFormsCommand.Run(new[] { "--help" }, output, error);
        if (command.Equals("frame", StringComparison.OrdinalIgnoreCase))
        {
            if (frameOperation.Equals("create", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Usage: brownpants frame create <repository> <draft.json> <output.md> [--overwrite]");
                output.WriteLine("  --overwrite          Replace an existing output frame.");
                return 0;
            }
            if (frameOperation.Equals("validate", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine("Usage: brownpants frame validate <repository> <frame.md>");
                output.WriteLine("Checks whether a saved context frame still matches its source files.");
                return 0;
            }
            if (string.IsNullOrEmpty(frameOperation))
            {
                output.WriteLine("Usage: brownpants frame <create|validate> --help");
                output.WriteLine("  create              Create a context frame from a draft.");
                output.WriteLine("  validate            Check a frame against its source files.");
                return 0;
            }
        }

        error.WriteLine($"Unknown help topic '{topic}'. Use 'brownpants --help' to list supported commands.");
        return 2;
    }

    private static void WriteGlobalHelp(TextWriter output)
    {
        output.WriteLine("BrownPants - deterministic brownfield evidence for spec-driven development");
        output.WriteLine("Usage: brownpants <command> [options]");
        output.WriteLine("Commands:");
        output.WriteLine("  inspect       Inventory a repository and its source evidence.");
        output.WriteLine("  investigate   Search repository evidence using clues from a bug report.");
        output.WriteLine("  impact        Trace semantic callers affected by changed source files.");
        output.WriteLine("  evidence      Produce a structured, source-located evidence handoff for any SDD engine.");
        output.WriteLine("  instructions  Discover instruction files or retrieve a selected section.");
        output.WriteLine("  workbench    Create a local visual review page for one Spec Kit feature.");
        output.WriteLine("  frame         Create or validate a context frame.");
        output.WriteLine("  placement     Classify whether guidance belongs in a constitution or a spec.");
        output.WriteLine("  devops        Trace Azure DevOps work items and delivery references.");
        output.WriteLine("  pr            Prepare local evidence previews and create human-reviewed draft PRs.");
        output.WriteLine("  diagram       Render a local BrownPants flow block as PNG or diagrams.net XML.");
        output.WriteLine("  chart         Render callers, callees, method control flow or an offline review pack.");
        output.WriteLine("  winforms      Find syntax-based Windows Forms property-write candidates.");
        output.WriteLine("  models        Validate, report, or export task-based model profiles.");
        output.WriteLine("Usage: brownpants inspect [path] [--format markdown|json] [--limit 1..10000] [--semantic] [--typescript-syntax]");
        output.WriteLine("       brownpants investigate [path] --clue <text> [--clue <text> ...] [--format markdown|json] [--limit 1..10000]");
        output.WriteLine(BugResearchCommand.Usage);
        output.WriteLine("       brownpants impact <repository> --changed <relative-source-path> [--changed <relative-source-path> ...] [--format markdown|json] [--limit 1..10000]");
        output.WriteLine("       brownpants evidence [repository] --format json [--limit 1..10000] [--semantic]");
        output.WriteLine("       brownpants instructions [path] [--source <relative-path>] [--section <anchor>] [--format markdown|json]");
        output.WriteLine("       brownpants workbench [repository] [--handoff <phase> [--previous-feature <directory>] [--counts-only] [--check-task-files]] [--engine speckit|openspec] [--feature <relative-feature-directory>] [--output <relative-html-path>] [--overwrite]");
        output.WriteLine("       brownpants frame create <repository> <draft.json> <output.md> [--overwrite]");
        output.WriteLine("       brownpants frame validate <repository> <frame.md>");
        output.WriteLine("       brownpants placement --rule <text> [--scope repository|feature|unknown] [--durability enduring|feature|unknown] [--purpose principle|outcome|agent-workflow|mixed|unknown] [--format markdown|json]");
        output.WriteLine("       brownpants devops trace <repository> --feature <relative-feature-path> --online [--format markdown|json]");
        output.WriteLine("       brownpants pr preview <repository> --feature <relative-feature-path> --repository <provider-repository> --source <branch> --target <branch> [--compare] [--checks <relative.json>] [--output <relative-path>]");
        output.WriteLine("       brownpants pr create <repository> --provider github|gitlab|bitbucket --preview <relative-path> --repository <provider-repository> --source <branch> --target <branch> --confirm --online");
        output.WriteLine("       brownpants diagram <repository> <relative-input-path> --output <relative-path> [--input-format markdown|drawio] [--format png|drawio] [--overwrite]");
        output.WriteLine("       brownpants chart callers <repository> --source <relative.cs|vb> --method <exact-symbol> --semantic --output <relative.png|drawio>");
        output.WriteLine("       brownpants chart callees <repository> --source <relative.cs|vb> --method <exact-symbol> --semantic --output <relative.png|drawio>");
        output.WriteLine("       brownpants chart flow <repository> --source <relative.cs|vb> --method <exact-symbol> --semantic --output <relative.png|drawio>");
        output.WriteLine("       brownpants chart pack <repository> --source <relative.cs|vb> --method <exact-symbol> --semantic --output <new-directory> [--view <name>]");
        output.WriteLine(BranchOwnershipCommand.Usage);
        output.WriteLine("       brownpants models <validate|report|export> [repository] [--policy <path>] [--format markdown|json] [--host vscode|claude|codex]");
        output.WriteLine("Run 'brownpants <command> --help' for command options. Use -h as an alias.");
        output.WriteLine("Use 'brownpants inspect --help' to understand syntax-only inventory and semantic target resolution.");
    }

    private static int RunWorkbench(string[] args, TextWriter output, TextWriter error)
    {
        var repository = Directory.GetCurrentDirectory();
        var repositoryProvided = false;
        var engine = "speckit";
        string? phase = null;
        var countsOnly = false;
        var checkTaskFiles = false;
        string? saveCheckpoint = null;
        string? sinceCheckpoint = null;
        string? previousFeature = null;
        var briefRequested = args.Contains("--since-checkpoint") || args.Contains("--save-checkpoint") || args.Contains("--previous-feature") || args.Contains("--check-task-files") || args.Contains("--handoff") || args.Contains("--counts-only");
        var engineProvided = false;
        string? feature = null;
        var outputPath = "TestResults/brownpants-workbench.html";
        var outputProvided = false;
        var overwrite = false;

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument is "--save-checkpoint" or "--since-checkpoint" or "--previous-feature" or "--handoff" or "--engine" or "--feature" or "--output")
            {
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine($"Missing value for {argument}.");
                    return 2;
                }
                if (argument == "--save-checkpoint" || argument == "--since-checkpoint")
                {
                    if (saveCheckpoint != null || sinceCheckpoint != null)
                    {
                        error.WriteLine("Supply one checkpoint option once.");
                        return 2;
                    }
                    if (argument == "--save-checkpoint") saveCheckpoint = args[index];
                    else sinceCheckpoint = args[index];
                }
                else if (argument == "--previous-feature")
                {
                    if (previousFeature != null) { error.WriteLine("--previous-feature may be supplied only once."); return 2; }
                    previousFeature = args[index];
                }
                else if (argument == "--handoff")
                {
                    if (phase != null || args[index] is not ("refine" or "plan" or "implement" or "review" or "retro"))
                    {
                        error.WriteLine("Supply --handoff once with refine, plan, implement, review, or retro.");
                        return 2;
                    }
                    phase = args[index];
                }
                else if (argument == "--engine")
                {
                    if (engineProvided) { error.WriteLine("--engine may be supplied only once."); return 2; }
                    engine = args[index].ToLowerInvariant();
                    if (engine is not ("speckit" or "openspec"))
                    {
                        error.WriteLine(briefRequested ? "Handoffs require the speckit engine." : $"Unknown workbench engine '{args[index]}'. Choose 'speckit' or 'openspec'.");
                        return 2;
                    }
                    engineProvided = true;
                }
                else if (argument == "--feature")
                {
                    if (feature is not null) { error.WriteLine("--feature may be supplied only once."); return 2; }
                    feature = args[index];
                }
                else
                {
                    if (outputProvided) { error.WriteLine("--output may be supplied only once."); return 2; }
                    outputPath = args[index];
                    outputProvided = true;
                }
            }
            else if (argument == "--check-task-files")
            {
                if (checkTaskFiles) { error.WriteLine("--check-task-files may be supplied only once."); return 2; }
                checkTaskFiles = true;
            }
            else if (argument == "--counts-only")
            {
                if (countsOnly) { error.WriteLine("--counts-only may be supplied only once."); return 2; }
                countsOnly = true;
            }
            else if (argument == "--overwrite")
            {
                if (overwrite) { error.WriteLine("--overwrite may be supplied only once."); return 2; }
                overwrite = true;
            }
            else if (!argument.StartsWith("-", StringComparison.Ordinal) && !repositoryProvided)
            {
                repository = argument;
                repositoryProvided = true;
            }
            else
            {
                error.WriteLine(briefRequested ? "Unexpected handoff argument. Use brownpants workbench --help." : $"Unknown workbench argument '{argument}'. Use 'brownpants workbench --help' for usage.");
                return 2;
            }
        }

        if ((saveCheckpoint != null && (phase != null || outputProvided || overwrite || engine != "speckit")) ||
            (sinceCheckpoint != null && (phase == null || previousFeature != null)))
        {
            error.WriteLine("Save a checkpoint separately. Use --since-checkpoint with --handoff instead of --previous-feature.");
            return 2;
        }
        if ((countsOnly || checkTaskFiles || previousFeature != null) && phase == null)
        {
            error.WriteLine("--counts-only, --check-task-files and --previous-feature require --handoff.");
            return 2;
        }
        if (phase != null && (outputProvided || overwrite || engine != "speckit"))
        {
            error.WriteLine("--handoff requires Spec Kit and cannot be combined with --output or --overwrite.");
            return 2;
        }

        try
        {
            var root = Path.GetFullPath(repository);
            var data = SddWorkbenchAnalyzer.Analyze(root, feature, engine, saveCheckpoint == null ? phase : "review");
            if (saveCheckpoint != null)
            {
                var path = SprintCheckpoint.Location(root, saveCheckpoint);
                var content = SprintCheckpoint.Serialize(root, data);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                WriteWorkbenchAtomically(SprintCheckpoint.Location(root, saveCheckpoint), content, false);
                output.WriteLine("Saved local checkpoint under TestResults/brownpants-checkpoints.");
                return 0;
            }
            if (phase != null)
            {
                var previous = previousFeature == null ? null :
                    SddWorkbenchAnalyzer.Analyze(root, previousFeature, engine, "review");
                if (sinceCheckpoint != null) previous = SprintCheckpoint.Read(root, sinceCheckpoint, data);
                var files = checkTaskFiles ? TaskFileCheck.Scan(root, data.Tasks) : null;
                SprintHandoff.Write(data, phase, output, countsOnly, files, previous, sinceCheckpoint != null);
                return 0;
            }
            var destination = SddWorkbenchAnalyzer.ResolveOutputPath(root, outputPath);
            var protectedPaths = data.Artifacts.Select(artifact => artifact.Path)
                .Append($"{data.FeaturePath}/acceptance-criteria.sha256")
                .Append(".specify/feature.json");
            if (protectedPaths.Any(artifactPath => string.Equals(
                Path.GetFullPath(Path.Combine(root, artifactPath.Replace('/', Path.DirectorySeparatorChar))), destination,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                throw new IOException("The workbench output cannot replace one of the selected feature's source artifacts.");
            if (Directory.Exists(destination))
                throw new IOException($"Workbench output '{outputPath}' is a directory.");
            if (File.Exists(destination) && !overwrite)
                throw new IOException($"Workbench output '{outputPath}' already exists. Supply --overwrite to replace it.");

            var parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            _ = SddWorkbenchAnalyzer.ResolveOutputPath(root, outputPath);
            WriteWorkbenchAtomically(destination, SddWorkbenchHtmlReport.Render(data), overwrite);
            output.WriteLine($"Workbench written: {Path.GetRelativePath(root, destination).Replace('\\', '/')}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            if (saveCheckpoint != null || sinceCheckpoint != null)
                error.WriteLine("Checkpoint unavailable. Check the name, selected feature, input files and permissions. Saving requires a new name.");
            else if (phase == null)
                error.WriteLine($"Unable to create SDD workbench: {exception.Message}");
            else
                error.WriteLine(exception switch
                {
                    UnauthorizedAccessException => "Access denied. Check local repository permissions.",
                    FileNotFoundException => "Missing specification. Check spec.md in the selected feature.",
                    DirectoryNotFoundException => "Repository or feature directory missing. Check --feature locally.",
                    ArgumentException => "Invalid path. Use a repository-relative feature directory.",
                    InvalidDataException => "Invalid feature data. Check the active pointer, artifact encoding and size limits or supply --feature.",
                    _ => "Cannot read feature data. Check local files and path restrictions."
                });
            return 1;
        }
    }

    private static void WriteWorkbenchAtomically(string destination, string content, bool overwrite)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, content, new System.Text.UTF8Encoding(false));
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static int RunPlacement(string[] args, TextWriter output, TextWriter error)
    {
        string? rule = null;
        var scope = "unknown";
        var durability = "unknown";
        var purpose = "unknown";
        var format = "markdown";

        for (var index = 0; index < args.Length; index++)
        {
            var option = args[index];
            if (option is not ("--rule" or "--scope" or "--durability" or "--purpose" or "--format"))
            {
                error.WriteLine($"Unknown placement option '{option}'. Use --help for usage.");
                return 2;
            }
            if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
            {
                error.WriteLine($"Missing value for {option}.");
                return 2;
            }
            var value = args[index];
            switch (option)
            {
                case "--rule": rule = value; break;
                case "--scope": scope = value; break;
                case "--durability": durability = value; break;
                case "--purpose": purpose = value; break;
                case "--format": format = value.ToLowerInvariant(); break;
            }
        }

        if (string.IsNullOrWhiteSpace(rule))
        {
            error.WriteLine("A non-empty --rule value is required.");
            return 2;
        }
        if (format is not ("markdown" or "json"))
        {
            error.WriteLine($"Unsupported format '{format}'. Expected markdown or json.");
            return 2;
        }

        try
        {
            var report = PlacementGuidanceAnalyzer.Analyze(rule, scope, durability, purpose);
            output.WriteLine(format == "json"
                ? JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })
                : PlacementGuidanceRenderer.Render(report));
            return 0;
        }
        catch (ArgumentException exception)
        {
            error.WriteLine($"Invalid placement input: {exception.Message}");
            return 2;
        }
    }

    private static int RunFrame(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 3 && string.Equals(args[0], "validate", StringComparison.OrdinalIgnoreCase))
        {
            var validationRoot = Path.GetFullPath(args[1]);
            var validationPath = Path.GetFullPath(Path.Combine(validationRoot, args[2]));
            var relativePath = Path.GetRelativePath(validationRoot, validationPath);
            if (relativePath == ".." || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
            {
                error.WriteLine("Frame path must be inside the repository.");
                return 2;
            }
            if (HasReparsePointAncestor(validationPath, validationRoot))
            {
                error.WriteLine("Frame path cannot pass through a symbolic link or reparse point.");
                return 2;
            }
            try
            {
                var result = InstructionContextFrameAnalyzer.Validate(validationRoot, relativePath);
                output.WriteLine(result);
                return result.StartsWith("Frame is stale", StringComparison.Ordinal) ? 1 : 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                error.WriteLine($"Unable to validate frame: {exception.Message}");
                return 1;
            }
        }
        if (args.Length < 4 || !string.Equals(args[0], "create", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("Usage: brownpants frame create <repository> <draft.json> <output.md> [--overwrite]");
            return 2;
        }
        var repository = Path.GetFullPath(args[1]);
        var draft = Path.GetFullPath(args[2]);
        var destination = Path.GetFullPath(Path.Combine(repository, args[3]));
        var overwrite = args.Length == 5 && args[4] == "--overwrite";
        if (args.Length > 5 || args.Length == 5 && !overwrite)
        {
            error.WriteLine("The only supported option is --overwrite.");
            return 2;
        }
        var relative = Path.GetRelativePath(repository, destination);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            error.WriteLine("Frame output must be inside the repository.");
            return 2;
        }
        if (HasReparsePointAncestor(destination, repository))
        {
            error.WriteLine("Frame output cannot pass through a symbolic link or reparse point.");
            return 2;
        }
        try
        {
            var frame = InstructionContextFrameAnalyzer.RenderDraft(repository, draft);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (overwrite) File.WriteAllText(destination, frame);
            else
            {
                using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream);
                writer.Write(frame);
            }
            output.WriteLine($"Created frame: {relative.Replace('\\', '/')}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            error.WriteLine($"Unable to create frame: {exception.Message}");
            return 1;
        }
    }

    private static bool HasReparsePointAncestor(string fullPath, string root)
    {
        var current = fullPath;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (!string.Equals(current, root, comparison))
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
            current = Path.GetDirectoryName(current) ?? root;
        }
        return false;
    }

    private static int RunInstructions(string[] args, TextWriter output, TextWriter error)
    {
        var path = Directory.GetCurrentDirectory();
        var pathProvided = false;
        var format = "markdown";
        var sources = new List<string>();
        string? sectionAnchor = null;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--format")
            {
                if (++index >= args.Length)
                {
                    error.WriteLine("Missing value for --format. Expected markdown or json.");
                    return 2;
                }
                format = args[index].ToLowerInvariant();
            }
            else if (args[index] == "--source")
            {
                if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine("Missing value for --source. Provide a repository-relative file path.");
                    return 2;
                }
                sources.Add(args[index]);
            }
            else if (args[index] == "--section")
            {
                if (sectionAnchor is not null || ++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(args[index]))
                {
                    error.WriteLine("Missing or repeated value for --section. Provide one section anchor.");
                    return 2;
                }
                sectionAnchor = args[index];
            }
            else if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                error.WriteLine($"Unknown or incomplete option '{args[index]}'.");
                return 2;
            }
            else if (!pathProvided) { path = args[index]; pathProvided = true; }
            else { error.WriteLine("Only one repository path may be supplied."); return 2; }
        }
        if (format is not ("markdown" or "json"))
        {
            error.WriteLine($"Unsupported format '{format}'. Expected markdown or json.");
            return 2;
        }
        if (sectionAnchor is not null && sources.Count != 1)
        {
            error.WriteLine("A section request requires exactly one --source <relative-path>.");
            return 2;
        }
        try
        {
            if (sectionAnchor is not null)
            {
                var section = InstructionSourceAnalyzer.ReadSection(path, sources[0], sectionAnchor);
                output.WriteLine(format == "json"
                    ? JsonSerializer.Serialize(section, new JsonSerializerOptions { WriteIndented = true })
                    : InstructionSourceReportRenderer.RenderSection(section));
                return 0;
            }

            var report = InstructionSourceAnalyzer.Analyze(path, sources);
            output.WriteLine(format == "json"
                ? JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })
                : InstructionSourceReportRenderer.Render(report));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"Unable to retrieve instruction source or section: {exception.Message}");
            return 1;
        }
    }

    private static int RunInvestigation(string[] args, TextWriter output, TextWriter error)
    {
        var path = Directory.GetCurrentDirectory();
        var pathProvided = false;
        var format = "markdown";
        var sampleLimit = 200;
        var clues = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--clue")
            {
                if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index])
                    || args[index] is "--clue" or "--format" or "--limit")
                {
                    error.WriteLine("Missing or empty value for --clue. Provide a literal identifier, error phrase, or path fragment.");
                    return 2;
                }
                if (args[index].Length > MaximumClueLength)
                {
                    error.WriteLine($"Clues must be {MaximumClueLength} characters or fewer.");
                    return 2;
                }
                clues.Add(args[index]);
                if (clues.Count > MaximumInvestigationClues)
                {
                    error.WriteLine($"Provide no more than {MaximumInvestigationClues} --clue values.");
                    return 2;
                }
            }
            else if (args[index] == "--format")
            {
                if (++index >= args.Length)
                {
                    error.WriteLine("Missing value for --format. Expected markdown or json.");
                    return 2;
                }
                format = args[index].ToLowerInvariant();
            }
            else if (args[index] == "--limit")
            {
                if (++index >= args.Length || !int.TryParse(args[index], out sampleLimit) || sampleLimit is < 1 or > 10_000)
                {
                    error.WriteLine("Invalid --limit value. Expected an integer from 1 to 10000.");
                    return 2;
                }
            }
            else if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                error.WriteLine($"Unknown option '{args[index]}'.");
                return 2;
            }
            else if (!pathProvided)
            {
                path = args[index];
                pathProvided = true;
            }
            else
            {
                error.WriteLine("Only one repository path may be supplied.");
                return 2;
            }
        }

        if (clues.Count == 0)
        {
            error.WriteLine("At least one --clue value is required. Use an identifier, error phrase, or path fragment from the bug report.");
            return 2;
        }

        if (format is not ("markdown" or "json"))
        {
            error.WriteLine($"Unsupported format '{format}'. Expected markdown or json.");
            return 2;
        }

        try
        {
            var report = RepositoryInvestigator.Investigate(path, clues, sampleLimit);
            output.WriteLine(format == "json"
                ? JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })
                : InvestigationReportRenderer.Render(report));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"Unable to investigate repository: {exception.Message}");
            return 1;
        }
    }

    private static int RunImpact(string[] args, TextWriter output, TextWriter error)
    {
        var root = Directory.GetCurrentDirectory();
        var pathProvided = false;
        var format = "markdown";
        var sampleLimit = 200;
        var changedPaths = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--changed")
            {
                if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine("Missing value for --changed. Provide a repository-relative C#, Visual Basic, or C/C++ source path.");
                    return 2;
                }
                changedPaths.Add(args[index]);
            }
            else if (args[index] == "--format")
            {
                if (++index >= args.Length)
                {
                    error.WriteLine("Missing value for --format. Expected markdown or json.");
                    return 2;
                }
                format = args[index].ToLowerInvariant();
            }
            else if (args[index] == "--limit")
            {
                if (++index >= args.Length || !int.TryParse(args[index], out sampleLimit) || sampleLimit is < 1 or > 10_000)
                {
                    error.WriteLine("Invalid --limit value. Expected an integer from 1 to 10000.");
                    return 2;
                }
            }
            else if (args[index].StartsWith("-", StringComparison.Ordinal))
            {
                error.WriteLine($"Unknown option '{args[index]}'.");
                return 2;
            }
            else if (!pathProvided)
            {
                root = args[index];
                pathProvided = true;
            }
            else
            {
                error.WriteLine("Only one repository path may be supplied.");
                return 2;
            }
        }
        if (changedPaths.Count == 0)
        {
            error.WriteLine("At least one --changed path is required.");
            return 2;
        }
        if (format is not ("markdown" or "json"))
        {
            error.WriteLine($"Unsupported format '{format}'. Expected markdown or json.");
            return 2;
        }
        try
        {
            var analyzeManagedImpact = changedPaths.Any(changed =>
                Path.GetExtension(changed).Equals(".cs", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(changed).Equals(".vb", StringComparison.OrdinalIgnoreCase));
            var inventory = RepositoryScanner.Scan(root, sampleLimit, analyzeSemantics: analyzeManagedImpact);
            var semantic = inventory.CSharp.Semantic ?? new CSharpSemanticAnalysis(0, 0, 0, 0,
                Array.Empty<CSharpResolvedCall>(), Array.Empty<CSharpUnresolvedCall>(), Array.Empty<string>());
            var report = CallImpactAnalyzer.Analyze(inventory.Root, changedPaths, RepositoryScanner.DiscoverFiles(inventory.Root),
                semantic, sampleLimit, inventory.ArchitecturePatterns.NativeFlow);
            output.WriteLine(format == "json"
                ? JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })
                : CallImpactReportRenderer.Render(report));
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"Unable to analyze call impact: {exception.Message}");
            return 1;
        }
    }
}




