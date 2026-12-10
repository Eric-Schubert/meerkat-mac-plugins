using Meerkat.Abstractions;

namespace EsSoftware.MacDev;

public sealed class Poller(IOverlayState overlayState, TimeSpan interval, Func<CancellationToken, Task> refresh, TimeSpan? minimumGap = null)
{
    private readonly TimeSpan _minimumGap = minimumGap ?? TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cancellation;
    private Task _loop = Task.CompletedTask;
    private DateTimeOffset _lastRun = DateTimeOffset.MinValue;
    private bool _wasVisible = true;
    private bool _wasOpen;

    public void Start()
    {
        if (_cancellation is not null)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        _wasVisible = overlayState.IsVisible;
        _wasOpen = overlayState.IsPanelOpen;
        overlayState.Changed += OnOverlayChanged;
        _loop = RunAsync(_cancellation.Token);
    }

    public async Task StopAsync()
    {
        if (_cancellation is null)
        {
            return;
        }

        overlayState.Changed -= OnOverlayChanged;
        await _cancellation.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _cancellation.Dispose();
        _cancellation = null;
    }

    public void RefreshNow()
    {
        _lastRun = DateTimeOffset.MinValue;
        Wake();
    }

    private void Wake()
    {
        if (_wake.CurrentCount == 0)
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    private void OnOverlayChanged(object? sender, EventArgs e)
    {
        var visible = overlayState.IsVisible;
        var open = overlayState.IsPanelOpen;
        if ((visible && !_wasVisible) || (open && !_wasOpen))
        {
            Wake();
        }

        _wasVisible = visible;
        _wasOpen = open;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (overlayState.IsVisible && DateTimeOffset.UtcNow - _lastRun >= _minimumGap)
            {
                _lastRun = DateTimeOffset.UtcNow;
                await refresh(cancellationToken);
            }

            await _wake.WaitAsync(interval, cancellationToken);
        }
    }
}
