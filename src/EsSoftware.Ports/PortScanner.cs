using System.Globalization;
using System.Text.RegularExpressions;
using EsSoftware.MacDev;

namespace EsSoftware.Ports;

internal sealed record Listener(int Port, int Pid, string Command, string? User, IReadOnlyList<string> Addresses)
{
    public const int UnknownPid = 0;
    public const string UnknownCommand = "program of another user";

    public string? Folder { get; init; }

    public bool IsSystem { get; init; }

    public bool IsKnown => Pid != UnknownPid;

    public bool IsLocalOnly => Addresses.All(address => address is "[::1]" or "localhost" || address.StartsWith("127.", StringComparison.Ordinal));
}

internal enum PortSystem
{
    MacOS,
    Linux,
    Windows,
}

internal sealed record PortRange(int First, int Last)
{
    public bool Holds(int port) => port >= First && port <= Last;
}

internal sealed class PortScanner
{
    internal static readonly PortRange IanaRange = new(49152, 65535);
    internal static readonly PortRange LinuxRange = new(32768, 60999);

    private const string LinuxRangeFile = "/proc/sys/net/ipv4/ip_local_port_range";

    private readonly ICommandRunner _runner;
    private readonly PortSystem _system;
    private readonly string? _list;
    private readonly string? _kill;

    public PortScanner(ICommandRunner runner)
        : this(runner, CurrentSystem(), null, null)
    {
    }

    internal PortScanner(ICommandRunner runner, PortSystem system, string? list, string? kill, PortRange? handedOut = null)
    {
        _runner = runner;
        _system = system;
        _list = list ?? system switch
        {
            PortSystem.MacOS => "/usr/sbin/lsof",
            PortSystem.Linux => Tools.Find("/usr/bin/ss", "/usr/sbin/ss", "/sbin/ss", "/bin/ss"),
            _ => Path.Combine(Environment.SystemDirectory, "netstat.exe"),
        };
        _kill = kill ?? system switch
        {
            PortSystem.Windows => Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
            _ => Tools.Find("/bin/kill", "/usr/bin/kill"),
        };
        HandedOut = handedOut ?? system switch
        {
            PortSystem.Linux => ReadLinuxRange(),
            _ => IanaRange,
        };
    }

    public PortRange HandedOut { get; }

    internal Func<int, string?> NameOf { get; init; } = ProcessName;

    internal Func<int, string?> FolderOf { get; init; } = LinuxFolder;

    internal Func<int, bool> IsRunning { get; init; } = ProcessRuns;

    internal Func<int, bool> IsSystem { get; init; } = RunsForWindows;

    public Task<IReadOnlyList<Listener>> ListenersAsync(CancellationToken cancellationToken) => _system switch
    {
        PortSystem.MacOS => MacListenersAsync(cancellationToken),
        PortSystem.Linux => LinuxListenersAsync(cancellationToken),
        _ => WindowsListenersAsync(cancellationToken),
    };

    public async Task<CommandResult> AskToQuitAsync(int pid, CancellationToken cancellationToken)
    {
        if (_system != PortSystem.Windows)
        {
            return await SignalAsync(pid, "TERM", cancellationToken);
        }

        await _runner.RunAsync(new Command(Kill(), ["/PID", Number(pid)]), cancellationToken);
        return new CommandResult(0, string.Empty, string.Empty);
    }

    public Task<CommandResult> EndAsync(int pid, CancellationToken cancellationToken) => _system == PortSystem.Windows
        ? _runner.RunAsync(new Command(Kill(), ["/F", "/PID", Number(pid)]), cancellationToken)
        : SignalAsync(pid, "KILL", cancellationToken);

    public async Task<bool> IsAliveAsync(int pid, CancellationToken cancellationToken) => _system == PortSystem.Windows
        ? IsRunning(pid)
        : (await _runner.RunAsync(new Command(Kill(), ["-0", Number(pid)]), cancellationToken)).Succeeded;

    internal static PortRange? ParseLinuxRange(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
            && first >= 1 && last >= first && last <= 65535
            ? new PortRange(first, last)
            : null;
    }

    private static PortSystem CurrentSystem() =>
        OperatingSystem.IsWindows() ? PortSystem.Windows
        : OperatingSystem.IsLinux() ? PortSystem.Linux
        : PortSystem.MacOS;

    private static PortRange ReadLinuxRange()
    {
        try
        {
            return ParseLinuxRange(File.ReadAllText(LinuxRangeFile)) ?? LinuxRange;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return LinuxRange;
        }
    }

    private static string? ProcessName(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool ProcessRuns(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool RunsForWindows(int pid)
    {
        if (pid is 0 or 4)
        {
            return true;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.SessionId == 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string? LinuxFolder(int pid)
    {
        try
        {
            return Directory.ResolveLinkTarget($"/proc/{Number(pid)}/cwd", returnFinalTarget: false)?.FullName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private string List(string name, string hint) =>
        _list ?? throw new InvalidOperationException($"{name} was not found. {hint}");

    private string Kill() => _kill ?? throw new InvalidOperationException("kill was not found in /bin or /usr/bin.");

    private Task<CommandResult> SignalAsync(int pid, string signal, CancellationToken cancellationToken) =>
        _runner.RunAsync(new Command(Kill(), [$"-{signal}", Number(pid)]), cancellationToken);

    private async Task<IReadOnlyList<Listener>> MacListenersAsync(CancellationToken cancellationToken)
    {
        var lsof = List("lsof", "It comes with macOS.");
        var result = await _runner.RunAsync(new Command(lsof, ["+c", "0", "-nP", "-iTCP", "-sTCP:LISTEN", "-FpcLn"]), cancellationToken);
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
        var folders = await _runner.RunAsync(new Command(lsof, ["-a", "-d", "cwd", "-p", pids, "-Fpn"]), cancellationToken);
        var byPid = LsofParser.ParseFolders(folders.Output);
        return listeners
            .Select(listener => byPid.TryGetValue(listener.Pid, out var folder) ? listener with { Folder = folder } : listener)
            .ToList();
    }

    private async Task<IReadOnlyList<Listener>> LinuxListenersAsync(CancellationToken cancellationToken)
    {
        var ss = List("ss", "Install the package iproute2.");
        var result = await _runner.RunAsync(new Command(ss, ["-H", "-ltnp"]), cancellationToken);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"ss failed: {result.Explain()}");
        }

        return SsParser.ParseListeners(result.Output)
            .Select(listener => listener.IsKnown ? listener with { Folder = FolderOf(listener.Pid) } : listener)
            .ToList();
    }

    private async Task<IReadOnlyList<Listener>> WindowsListenersAsync(CancellationToken cancellationToken)
    {
        var result = await _runner.RunAsync(new Command(List("netstat", "It comes with Windows."), ["-ano"]), cancellationToken);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"netstat failed: {result.Explain()}");
        }

        return NetstatParser.ParseListeners(result.Output, NameOf)
            .Select(listener => IsSystem(listener.Pid) ? listener with { IsSystem = true } : listener)
            .ToList();
    }
}

internal static class Listeners
{
    public static IReadOnlyList<Listener> Merge(IEnumerable<(int Pid, int Port, string Command, string Address)> found) =>
        found
            .GroupBy(entry => (entry.Pid, entry.Port))
            .Select(group => new Listener(
                group.Key.Port,
                group.Key.Pid,
                group.First().Command,
                null,
                group.Select(entry => entry.Address).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
            .OrderBy(listener => listener.Port)
            .ThenBy(listener => listener.Pid)
            .ToList();
}

internal static partial class SsParser
{
    public static IReadOnlyList<Listener> ParseListeners(string output)
    {
        var found = new List<(int Pid, int Port, string Command, string Address)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split((char[]?)null, 6, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 5 || LsofParser.SplitAddress(fields[3]) is not var (address, port))
            {
                continue;
            }

            var percent = address.IndexOf('%', StringComparison.Ordinal);
            var host = percent < 0 ? address : address[..percent] + (address.StartsWith('[') ? "]" : string.Empty);
            var owners = fields.Length == 6 ? Process().Matches(fields[5]) : null;
            if (owners is null or { Count: 0 })
            {
                found.Add((Listener.UnknownPid, port, Listener.UnknownCommand, host));
                continue;
            }

            foreach (Match match in owners)
            {
                found.Add((int.Parse(match.Groups["pid"].Value, CultureInfo.InvariantCulture), port, match.Groups["name"].Value, host));
            }
        }

        return Listeners.Merge(found);
    }

    [GeneratedRegex("""\("(?<name>[^"]*)",pid=(?<pid>\d+),""")]
    private static partial Regex Process();
}

internal static class NetstatParser
{
    public static IReadOnlyList<Listener> ParseListeners(string output, Func<int, string?> nameOf)
    {
        var names = new Dictionary<int, string>();
        var found = new List<(int Pid, int Port, string Command, string Address)>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 5
                || fields[0] != "TCP"
                || fields[2] is not ("0.0.0.0:0" or "[::]:0")
                || !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                || LsofParser.SplitAddress(fields[1]) is not var (address, port))
            {
                continue;
            }

            if (!names.TryGetValue(pid, out var name))
            {
                name = nameOf(pid) ?? $"PID {pid.ToString(CultureInfo.InvariantCulture)}";
                names[pid] = name;
            }

            found.Add((pid, port, name, address));
        }

        return Listeners.Merge(found);
    }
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
