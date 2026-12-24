using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using Wpf.Ui.Tray.Controls;

namespace BackdropForCodex.App;

/// <summary>
/// Owns the pure-WPF notification-area icon and routes actions back to the composition root.
/// </summary>
internal sealed class TrayController : IAsyncDisposable
{
    private readonly MainWindow _window;
    private readonly Func<Task> _shutdown;
    private readonly NotifyIcon _notifyIcon;
    private bool _disposed;

    public TrayController(
        MainWindow window,
        MainWindowViewModel viewModel,
        Func<Task> shutdown,
        IAppTextProvider text)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        ArgumentNullException.ThrowIfNull(viewModel);
        _shutdown = shutdown ?? throw new ArgumentNullException(nameof(shutdown));
        ArgumentNullException.ThrowIfNull(text);

        var menu = new ContextMenu();
        var openItem = new MenuItem
        {
            Header = text.GetStringOrFallback("Tray_Open", "Open Backdrop for Codex"),
        };
        openItem.Click += (_, _) => ShowWindow();
        var restoreItem = new MenuItem
        {
            Header = text.GetStringOrFallback(
                "Tray_Restore",
                "Restore official background"),
        };
        restoreItem.Command = viewModel.DisableCommand;
        var exitItem = new MenuItem
        {
            Header = text.GetStringOrFallback("Tray_Exit", "Exit"),
        };
        exitItem.Click += (_, _) => _ = RunSafelyAsync(_shutdown);
        _ = menu.Items.Add(openItem);
        _ = menu.Items.Add(CreatePlaybackItem(viewModel));
        _ = menu.Items.Add(restoreItem);
        _ = menu.Items.Add(new Separator());
        _ = menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            TooltipText = "Backdrop for Codex",
            Icon = CreateBitmapIcon(
                (ImageSource)System.Windows.Application.Current.FindResource("AppIconImage")),
            Menu = menu,
            MenuOnRightClick = true,
            FocusOnLeftClick = true,
        };
        // WPF-UI.Tray 4.3 exposes this public event through a delegate whose sender type is
        // internal, so consumers cannot spell its annotated signature exactly.
#pragma warning disable CS8622
        _notifyIcon.LeftDoubleClick += (_, _) => ShowWindow();
#pragma warning restore CS8622
    }

    internal static MenuItem CreatePlaybackItem(MainWindowViewModel player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var item = new MenuItem { Command = player.TogglePauseCommand };
        item.SetBinding(
            HeaderedItemsControl.HeaderProperty,
            new Binding(nameof(player.PauseButtonText)) { Source = player });
        item.SetBinding(
            UIElement.VisibilityProperty,
            new Binding(nameof(player.HasPausableWallpaper))
            {
                Source = player,
                Converter = new BooleanToVisibilityConverter(),
            });
        return item;
    }

    internal void Register()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_notifyIcon.IsRegistered)
        {
            return;
        }

        EnsureTraySource(_window);
        _notifyIcon.Register();
        if (!_notifyIcon.IsRegistered)
        {
            throw new InvalidOperationException(
                "The notification-area icon could not be registered.");
        }
    }

    internal static void EnsureTraySource(Window window)
    {
        if (PresentationSource.FromVisual(window) is not null)
        {
            return;
        }

        // WPF-UI resolves its parent through FromVisual. Attach a hidden window
        // so WPF can measure the content without displaying it. Attaching the
        // default collapsed root can leave the first tray open at 0 x 0.
        window.Hide();
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var source = HwndSource.FromHwnd(handle) ??
            throw new InvalidOperationException("The tray window source is unavailable.");
        source.RootVisual ??= window;
    }

    internal void ShowWindow()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _window.OpenWorkbench();
        }
        catch (InvalidOperationException)
        {
            // The app is already closing its final window.
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        TryCleanup(_notifyIcon.Unregister);
        TryCleanup(_notifyIcon.Dispose);
        TryCleanup(_window.CloseForShutdown);
        return ValueTask.CompletedTask;
    }

    private async Task RunSafelyAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception exception)
        {
            try
            {
                _window.ReportUnexpectedError(exception);
            }
            catch (Exception)
            {
                // The window may already be gone; tray event exceptions must never escape.
            }
        }
    }

    private static BitmapSource CreateBitmapIcon(ImageSource source)
    {
        if (source is BitmapSource bitmapSource)
        {
            return bitmapSource;
        }

        const int iconSize = 32;
        var visual = new DrawingVisual();
        using (var drawingContext = visual.RenderOpen())
        {
            drawingContext.DrawImage(
                source,
                new Rect(0, 0, iconSize, iconSize));
        }

        var bitmap = new RenderTargetBitmap(
            iconSize,
            iconSize,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void TryCleanup(Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception)
        {
            // Tray teardown is best effort; the application owns final process shutdown.
        }
    }
}
