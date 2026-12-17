using System.Windows.Threading;
using BackdropForCodex.App.Services.Media;

namespace BackdropForCodex.App.Views;

/// <summary>Forwards a visible file's change notifications without reading WPF state on the watcher thread.</summary>
internal sealed class VisibleMediaSubscription
{
    private readonly Dispatcher _dispatcher;
    private readonly string _path;
    private Action? _refresh;
    private int _queued;

    public VisibleMediaSubscription(Dispatcher dispatcher, string path, Action refresh)
    {
        _dispatcher = dispatcher;
        _path = path;
        _refresh = refresh;
        MediaThumbnailInvalidationHub.SourceInvalidated += OnInvalidated;
    }

    public void Detach()
    {
        _refresh = null;
        MediaThumbnailInvalidationHub.SourceInvalidated -= OnInvalidated;
    }

    private void OnInvalidated(object? sender, MediaThumbnailSourceInvalidatedEventArgs change)
    {
        if (!string.Equals(_path, change.Path, StringComparison.OrdinalIgnoreCase) ||
            _dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _queued, 1) != 0)
        {
            return;
        }

        _ = _dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref _queued, 0);
            // A recycled tile, a new selection or an unloaded view drops the pending refresh.
            _refresh?.Invoke();
        }, DispatcherPriority.Background);
    }
}
