using System.Diagnostics;
using System.Text;

namespace BrownPants.Cli.Analysis;

internal sealed class LocalGitReader(string root)
{
    public string Read(params string[] arguments) => ReadAsync(arguments).GetAwaiter().GetResult();

    private async Task<string> ReadAsync(string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var argument in new[] { "--no-pager", "--no-replace-objects", "-c", "core.fsmonitor=false",
                     "-c", "log.showSignature=false", "-c", "color.ui=false" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start local Git.");
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            while (await process.StandardOutput.BaseStream.ReadAsync(chunk, timeout.Token) is var count && count > 0)
            {
                if (buffer.Length + count > 16 * 1024 * 1024)
                    throw new IOException($"Git {arguments[0]} exceeded the 16 MiB output limit.");
                buffer.Write(chunk, 0, count);
            }
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode != 0)
                throw new IOException($"Local Git {arguments[0]} failed. Check the repository, available commits and base revision.");
            return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (OperationCanceledException)
        {
            throw new IOException($"Git {arguments[0]} exceeded the 30-second limit.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
