using System.Globalization;
using EsSoftware.MacDev;

namespace EsSoftware.Ports;

internal sealed record Listener(int Port, int Pid, string Command, string? User, IReadOnlyList<string> Addresses)
{
    public string? Folder { get; init; }

    public bool IsLocalOnly => Addresses.All(address => address is "127.0.0.1" or "[::1]" or "localhost");
}

internal sealed class PortScanner(ICommandRunner runner)
{
    private const string Lsof = "/usr/sbin/lsof";
    private const string Kill = "/bin/kill";

    public async Task<IReadOnlyList<Listener>> ListenersAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new Command(Lsof, ["+c", "0", "-nP", "-iTCP", "-sTCP:LISTEN", "-FpcLn"]), cancellationToken);
        if (!result.Succeeded && result.Output.Length == 0)
        {
            return result.ExitCode == 1 && result.Error.Length == 0
                ? []
                : throw new InvalidOperationException($"lsof failed: {result.Explain()}");
        }

        var listeners = LsofParser.ParseListeners(result.Output);
        if (listeners.Count == 0)
        {
            return listeners;
        }

        var pids = string.Join(',', listeners.Select(listener => listener.Pid).Distinct());
        var folders = await runner.RunAsync(new Command(Lsof, ["-a", "-d", "cwd", "-p", pids, "-Fpn"]), cancellationToken);
        var byPid = LsofParser.ParseFolders(folders.Output);
        return listeners
            .Select(listener => byPid.TryGetValue(listener.Pid, out var folder) ? listener with { Folder = folder } : listener)
            .ToList();
    }

    public Task<CommandResult> SignalAsync(int pid, string signal, CancellationToken cancellationToken) =>
        runner.RunAsync(new Command(Kill, [$"-{signal}", pid.ToString(CultureInfo.InvariantCulture)]), cancellationToken);

    public async Task<bool> IsAliveAsync(int pid, CancellationToken cancellationToken) =>
        (await runner.RunAsync(new Command(Kill, ["-0", pid.ToString(CultureInfo.InvariantCulture)]), cancellationToken)).Succeeded;
}

internal static class LsofParser
{
    public static IReadOnlyList<Listener> ParseListeners(string output)
    {
        var found = new Dictionary<(int Pid, int Port), (string Command, string? User, SortedSet<string> Addresses)>();
        var pid = 0;
        var command = string.Empty;
        string? user = null;
        foreach (var line in Lines(output))
        {
            var value = line[1..];
            switch (line[0])
            {
                case 'p':
                    pid = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
                    command = string.Empty;
                    user = null;
                    break;
                case 'c':
                    command = value;
                    break;
                case 'L':
                    user = value;
                    break;
                case 'n' when pid > 0 && SplitAddress(value) is var (address, port):
                    if (!found.TryGetValue((pid, port), out var entry))
                    {
                        entry = (command, user, new SortedSet<string>(StringComparer.Ordinal));
                        found[(pid, port)] = entry;
                    }

                    entry.Addresses.Add(address);
                    break;
            }
        }

        return found
            .Select(pair => new Listener(pair.Key.Port, pair.Key.Pid, pair.Value.Command, pair.Value.User, pair.Value.Addresses.ToList()))
            .OrderBy(listener => listener.Port)
            .ThenBy(listener => listener.Pid)
            .ToList();
    }

    public static IReadOnlyDictionary<int, string> ParseFolders(string output)
    {
        var folders = new Dictionary<int, string>();
        var pid = 0;
        foreach (var line in Lines(output))
        {
            if (line[0] == 'p')
            {
                pid = int.TryParse(line[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
            }
            else if (line[0] == 'n' && pid > 0)
            {
                folders[pid] = line[1..];
            }
        }

        return folders;
    }

    internal static (string Address, int Port)? SplitAddress(string name)
    {
        var colon = name.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(name[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
        {
            return null;
        }

        return (name[..colon], port);
    }

    private static IEnumerable<string> Lines(string output) =>
        output.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0);
}
