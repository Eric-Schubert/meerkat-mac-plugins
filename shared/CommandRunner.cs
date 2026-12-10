using System.Diagnostics;

namespace EsSoftware.MacDev;

public sealed record Command(string FileName, IReadOnlyList<string> Arguments)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public string Text => string.Join(' ', [Path.GetFileName(FileName), .. Arguments]);
}

public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    public string Explain()
    {
        var text = string.IsNullOrWhiteSpace(Error) ? Output : Error;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? $"Exit code {ExitCode}" : string.Join(Environment.NewLine, lines.TakeLast(6));
    }
}

public interface ICommandRunner
{
    Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken);
}

public sealed class CommandRunner : ICommandRunner
{
    private static readonly string[] ExtraPaths = ["/opt/homebrew/bin", "/opt/homebrew/sbin", "/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"];

    public static CommandRunner Instance { get; } = new();

    public async Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(command.FileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in command.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["PATH"] = CompletePath(startInfo.Environment.TryGetValue("PATH", out var path) ? path : null);
        if (command.Environment is not null)
        {
            foreach (var (name, value) in command.Environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{command.Text} could not be started.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(command.Timeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new CommandResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"{command.Text} did not finish within {command.Timeout.TotalSeconds:0} seconds.");
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string CompletePath(string? path)
    {
        if (OperatingSystem.IsWindows())
        {
            return path ?? string.Empty;
        }

        var parts = (path ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
        parts.AddRange(ExtraPaths.Where(extra => !parts.Contains(extra)));
        return string.Join(':', parts);
    }
}

public static class Tools
{
    public static string? Find(params string[] candidates) => candidates.FirstOrDefault(File.Exists);
}
