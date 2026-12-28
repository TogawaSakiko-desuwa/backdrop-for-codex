using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using BackdropForCodex.App.Services.Appearance;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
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
        IAppTextProvider text,
        SwitchingController? switching = null)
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
        if (CreateUpdateItem(window, text) is { } updateItem)
        {
            updateItem.Click += (_, _) =>
            {
                ShowWindow();
                _ = RunSafelyAsync(_window.ShowUpdatesAsync);
            };
            _ = menu.Items.Add(updateItem);
        }

        if (switching is not null)
        {
            var profiles = new MenuItem
            {
                Header = text.GetStringOrFallback("SmartTray_Profiles", "Switch global wallpaper"),
            };
            menu.Opened += (_, _) => PopulateSwitches(profiles, switching, text,
                operation => _ = RunSafelyAsync(operation),
                () =>
                {
                    ShowWindow();
                    _ = RunSafelyAsync(_window.ShowSwitchingAsync);
                });
            _ = menu.Items.Add(profiles);
        }

        _ = menu.Items.Add(CreatePlaybackItem(viewModel));
        _ = menu.Items.Add(restoreItem);
        _ = menu.Items.Add(new Separator());
        _ = menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            TooltipText = "Backdrop for Codex",
            Icon = AppIcon.Small,
            Menu = menu,
            MenuOnRightClick = true,
            FocusOnLeftClick = true,
        };
        _notifyIcon.SetBinding(
            NotifyIcon.TooltipTextProperty,
            new Binding(nameof(ContentControl.Content))
            {
                Source = window.UpdateNoticeButton,
                StringFormat = "Backdrop for Codex · {0}",
                TargetNullValue = "Backdrop for Codex",
            });
        // WPF-UI.Tray 4.3 exposes this public event through a delegate whose sender type is
        // internal, so consumers cannot spell its annotated signature exactly.
#pragma warning disable CS8622
        _notifyIcon.LeftDoubleClick += (_, _) => ShowWindow();
#pragma warning restore CS8622
    }

    internal static MenuItem? CreateUpdateItem(MainWindow window, IAppTextProvider text)
    {
        if (!window.SupportsUpdates)
        {
            return null;
        }

        var item = new MenuItem();
        item.SetBinding(
            HeaderedItemsControl.HeaderProperty,
            new Binding(nameof(ContentControl.Content))
            {
                Source = window.UpdateNoticeButton,
                TargetNullValue = text.GetStringOrFallback("Updates_Title", "Software updates"),
            });
        return item;
    }

    internal static void PopulateSwitches(MenuItem menu, SwitchingController switching, IAppTextProvider text,
        Action<Func<Task>> run, Action configure)
    {
        menu.Items.Clear();
        if (switching.CanSwitch)
        {
            var current = switching.Current;
            var profiles = switching.LiveProfiles;
            foreach (var profile in profiles)
            {
                var label = profile.Name == "Global"
                    ? text.GetStringOrFallback("Profile_DefaultName", "Default")
                    : profile.Name;
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = label, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = label,
                    IsChecked = profile.ProfileId == current,
                };
                System.Windows.Automation.AutomationProperties.SetName(item, label);
                item.Click += (_, _) => run(() => switching.SelectAsync(profile.ProfileId));
                _ = menu.Items.Add(item);
            }

            if (switching.Rules.Mode == SwitchingMode.Playlist)
            {
                var next = new MenuItem
                {
                    Header = text.GetStringOrFallback("SmartTray_Next", "Next in playlist"),
                    IsEnabled = switching.HasNext(profiles),
                };
                next.Click += (_, _) => run(switching.NextAsync);
                _ = menu.Items.Add(next);
            }
        }
        else
        {
            _ = menu.Items.Add(new MenuItem
            {
                Header = text.GetStringOrFallback("SmartTray_Inactive", "Apply or resume an image or video first"),
                IsEnabled = false,
            });
        }

        if (menu.Items.Count > 0)
        {
            _ = menu.Items.Add(new Separator());
        }

        if (switching.Rules.Mode != SwitchingMode.Off)
        {
            var pause = new MenuItem
            {
                Header = switching.Suspended
                    ? text.GetStringOrFallback("SmartTray_Resume", "Resume automatic switching")
                    : text.GetStringOrFallback("SmartTray_Pause", "Pause automatic switching"),
            };
            pause.Click += (_, _) => switching.ToggleSuspended();
            _ = menu.Items.Add(pause);
        }

        var settings = new MenuItem { Header = text.GetStringOrFallback("SmartEditor_Title", "Auto switch") };
        settings.Click += (_, _) => configure();
        _ = menu.Items.Add(settings);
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
