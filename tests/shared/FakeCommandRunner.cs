using EsSoftware.MacDev;

namespace EsSoftware.MacDev.Tests;

internal sealed class FakeCommandRunner : ICommandRunner
{
    private readonly Dictionary<string, Func<CommandResult>> _answers = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    public FakeCommandRunner Answer(string commandText, string output, int exitCode = 0, string error = "")
    {
        _answers[commandText] = () => new CommandResult(exitCode, output, error);
        return this;
    }

    public FakeCommandRunner Answer(string commandText, Func<CommandResult> answer)
    {
        _answers[commandText] = answer;
        return this;
    }

    public Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken)
    {
        Calls.Add(command.Text);
        return _answers.TryGetValue(command.Text, out var answer)
            ? Task.FromResult(answer())
            : throw new InvalidOperationException($"No answer for '{command.Text}'.");
    }
}

internal sealed class FakeOverlayState : Meerkat.Abstractions.IOverlayState
{
    public bool IsVisible { get; set; } = true;

    public bool IsPanelOpen { get; set; }

    public string PanelHotkeyText => "⌃⌥M";

    public event EventHandler? Changed;

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

internal sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
