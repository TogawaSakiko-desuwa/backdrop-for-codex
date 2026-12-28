using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Windows;
using BackdropForCodex.App.Services.Diagnostics;
using BackdropForCodex.App.Services.Errors;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.App.Services.Updates;
using BackdropForCodex.App.Services.Wallpaper;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Runtime;

namespace BackdropForCodex.App;

[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The WPF lifetime explicitly disposes all owned resources before Shutdown.")]
public partial class App : System.Windows.Application
{
    private Mutex? _instanceMutex;
    private SingleInstanceCommandServer? _commandServer;
    private TrayController? _trayController;
    private WallpaperApplicationService? _wallpaperService;
    private AppPreferencesStore? _preferencesStore;
    private UpdateController? _updates;
    private SwitchingController? _switching;
    private readonly IAppTextProvider _text = new AppTextProvider();
    private UserFacingErrorMapper? _errorMapper;
    private MainWindow? _mainWindow;
    private int _shutdownStarted;
    private int _launchCommandRunning;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var trial = UpdateTrial.IsTrial(e.Args);
        try
        {
            var identity = SingleInstanceIdentity.ForCurrentUserSession(AppStoragePaths.IsLocalPreview);
            var launch = HasLaunchArgument(e.Args);
            var install = PortableUpdate.ForCurrentProcess(trial);
            if (trial && install is null)
            {
                Shutdown();
                return;
            }

            Version? rejected = null;
            // Serialize direct starts across the handoff. The trial itself must be free
            // to take the normal single-instance lock and create its command pipe.
            using var startup = !trial && install is not null
                ? new Mutex(false, identity.MutexName + ".Startup")
                : null;
            if (startup is not null)
            {
                try
                {
                    startup.WaitOne();
                }
                catch (AbandonedMutexException)
                {
                    // The previous launcher crashed. Recover its trial below.
                }
            }

            try
            {
                if (startup is not null && !IsAlreadyRunning(identity) &&
                    install!.TryActivate(candidate => UpdateTrial.Launch(candidate, launch), out rejected))
                {
                    Shutdown();
                    return;
                }

                _instanceMutex = new Mutex(initiallyOwned: true, identity.MutexName, out var created);
                if (!created)
                {
                    _instanceMutex.Dispose();
                    _instanceMutex = null;
                }
            }
            finally
            {
                startup?.ReleaseMutex();
            }

            if (_instanceMutex is null)
            {
                if (trial)
                {
                    Shutdown();
                    return;
                }

                var command = launch
                    ? SingleInstanceCommand.Launch
                    : SingleInstanceCommand.Show;
                var forwarded = SingleInstanceCommandClient.TrySend(identity.PipeName, command);

                if (!forwarded)
                {
                    ShowMessageSafely(
                        _text.GetStringOrFallback(
                            "Error_InstanceAlreadyRunning_Message",
                            "Exit Backdrop from the notification area and try again."),
                        MessageBoxImage.Warning);
                }

                Shutdown();
                return;
            }

            _commandServer = new SingleInstanceCommandServer(
                identity.PipeName,
                ReceiveSingleInstanceCommand);

            var paths = AppStoragePaths.ForCurrentUser();
            var highlights = new ReleaseHighlights(paths);
            _errorMapper = new UserFacingErrorMapper(_text);
            _preferencesStore = new AppPreferencesStore(paths.Preferences);
            _wallpaperService = WallpaperApplicationService.CreateDefault(
                paths.Settings,
                AppWallpaperSources.Registry);
            _wallpaperService.StableExecutablePath = install?.Executable;
            var viewModel = new MainWindowViewModel(
                _wallpaperService,
                _preferencesStore,
                _errorMapper,
                _text,
                AppWallpaperSources.Preview,
                AppWallpaperSources.Registry,
                AppWallpaperSources.WallpaperEngineLocator);
            viewModel.Transitions = new BackdropForCodex.App.Services.Preferences.TransitionPreferences(
                Path.Combine(Path.GetDirectoryName(paths.Settings)!, "transition.json"),
                _wallpaperService.SetTransition);
            _mainWindow = new MainWindow(
                viewModel,
                _text,
                new DiagnosticReportService())
            {
                StableImportPath = paths.StableImport,
                Highlights = highlights,
                SkipStartupHighlights = launch || trial || rejected is not null,
            };
            if (install is not null)
            {
                _updates = new UpdateController(install, paths.UpdatePreferences, rejected);
                viewModel.ResetUpdatePreferences = _updates.Reset;
                _mainWindow.AttachUpdates(_updates);
            }
            else
            {
                viewModel.ResetUpdatePreferences = paths.ClearUpdatePreferences;
            }

            _switching = new SwitchingController(
                _wallpaperService,
                new SwitchingStore(Path.Combine(Path.GetDirectoryName(paths.Settings)!, "switching.json")),
                () => viewModel.IsBusy || viewModel.HasProtectedSettings);
            _switching.SelectionCompleted += viewModel.HandleProfileSwitch;
            viewModel.ResetSwitchingPreferences = _switching.Reset;
            _mainWindow.AttachSwitching(_switching);
            _mainWindow.StudioFolder = Path.Combine(Path.GetDirectoryName(paths.Settings)!, "Studio");
            _mainWindow.AttachGallery(Path.Combine(Path.GetDirectoryName(paths.Settings)!, "gallery.json"));
            _trayController = new TrayController(
                _mainWindow,
                viewModel,
                () => _mainWindow.RequestShutdownAsync(ShutdownSafelyAsync),
                _text,
                _switching);

            MainWindow = _mainWindow;
            if (!launch)
            {
                _mainWindow.Show();
            }

            _trayController.Register();
            if (trial)
            {
                // The enhanced shortcut initially has no visible window. Exercise the
                // same workbench initialization before acknowledging either entry path.
                await _mainWindow.InitializeAsync();
                if (Volatile.Read(ref _shutdownStarted) != 0 || !UpdateTrial.Confirm(e.Args))
                {
                    await ShutdownSafelyAsync(startupFailed: true);
                    return;
                }
            }

            _updates?.Start(trial);
            _switching.Start();
            if (launch)
            {
                StartAutoLaunchCommand(_mainWindow);
            }
        }
        catch (Exception exception)
        {
            if (!trial)
            {
                ShowMessageSafely(ToStartupMessage(exception), MessageBoxImage.Error);
            }

            _ = ShutdownSafelyAsync(startupFailed: trial);
        }
    }

    private static bool IsAlreadyRunning(SingleInstanceIdentity identity)
    {
        if (!Mutex.TryOpenExisting(identity.MutexName, out var mutex))
        {
            return false;
        }

        mutex.Dispose();
        return true;
    }

    private static bool HasLaunchArgument(IEnumerable<string> arguments) =>
        arguments.Contains("--launch", StringComparer.OrdinalIgnoreCase);

    private void ReceiveSingleInstanceCommand(SingleInstanceCommand command)
    {
        try
        {
            _ = Dispatcher.InvokeAsync(() => HandleSingleInstanceCommand(command));
        }
        catch (Exception)
        {
            // The dispatcher is already shutting down; the client can retry after the process exits.
        }
    }

    private void HandleSingleInstanceCommand(SingleInstanceCommand command)
    {
        if (Volatile.Read(ref _shutdownStarted) != 0 || _mainWindow is null)
        {
            return;
        }

        if (command == SingleInstanceCommand.Launch)
        {
            StartAutoLaunchCommand(_mainWindow);
            return;
        }

        _trayController?.ShowWindow();
    }

    private void StartAutoLaunchCommand(MainWindow window)
    {
        if (Volatile.Read(ref _shutdownStarted) != 0 ||
            Interlocked.CompareExchange(ref _launchCommandRunning, 1, 0) != 0)
        {
            return;
        }

        _ = RunAutoLaunchCommandSafelyAsync(window);
    }

    private async Task RunAutoLaunchCommandSafelyAsync(MainWindow window)
    {
        try
        {
            await window.BeginAutoLaunchAsync();
        }
        catch (Exception exception)
        {
            try
            {
                window.ReportUnexpectedError(exception);
            }
            catch (Exception)
            {
                // The window may have closed while the forwarded launch was awaiting the runtime.
            }
        }
        finally
        {
            Volatile.Write(ref _launchCommandRunning, 0);
        }
    }

    private Task ShutdownSafelyAsync() => ShutdownSafelyAsync(startupFailed: false);

    private async Task ShutdownSafelyAsync(bool startupFailed)
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            return;
        }

        _switching?.Dispose();
        _switching = null;
        var cleanupFailed = false;

        async Task AttemptAsync(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (ObjectDisposedException)
            {
                // A preceding best-effort cleanup step already released this resource.
            }
            catch (Exception)
            {
                cleanupFailed = true;
            }
        }

        try
        {
            if (_commandServer is not null)
            {
                var commandServer = _commandServer;
                _commandServer = null;
                await AttemptAsync(async () => await commandServer.DisposeAsync());
            }

            if (_wallpaperService is not null)
            {
                var wallpaperService = _wallpaperService;
                _wallpaperService = null;
                await AttemptAsync(
                    async () =>
                    {
                        _ = await wallpaperService.RestoreOfficialAsync();
                    });
                await AttemptAsync(async () => await wallpaperService.DisposeAsync());
            }
        }
        catch (Exception)
        {
            cleanupFailed = true;
        }
        finally
        {
            if (_trayController is not null)
            {
                var trayController = _trayController;
                _trayController = null;
                await AttemptAsync(async () => await trayController.DisposeAsync());
            }

            _mainWindow = null;

            if (_preferencesStore is not null)
            {
                try
                {
                    _preferencesStore.Dispose();
                }
                catch (Exception)
                {
                    cleanupFailed = true;
                }

                _preferencesStore = null;
            }

            if (_updates is not null)
            {
                var updates = _updates;
                _updates = null;
                try
                {
                    await updates.ExitAsync(clean: !cleanupFailed && !startupFailed);
                }
                catch (Exception)
                {
                    if (!startupFailed)
                    {
                        ShowMessageSafely(
                            _text.GetStringOrFallback("Updates_ReadOnly",
                                "Cannot write update files. Use a writable folder or download the release manually."),
                            MessageBoxImage.Warning);
                    }
                }
            }

            if (_instanceMutex is not null)
            {
                try
                {
                    _instanceMutex.ReleaseMutex();
                }
                catch (Exception)
                {
                    cleanupFailed = true;
                }
                finally
                {
                    try
                    {
                        _instanceMutex.Dispose();
                    }
                    catch (Exception)
                    {
                        cleanupFailed = true;
                    }

                    _instanceMutex = null;
                }
            }

            if (cleanupFailed && !startupFailed)
            {
                ShowMessageSafely(
                    _text.GetStringOrFallback(
                        "Error_ShutdownCleanupFailed_Message",
                        "The official background could not be confirmed before exit. Exit Codex completely to close the local debugging connection."),
                    MessageBoxImage.Warning);
            }

            try
            {
                Shutdown();
            }
            catch (Exception)
            {
                // Shutdown is already underway.
            }
        }
    }

    private string ToStartupMessage(Exception exception)
    {
        if (_errorMapper is not null)
        {
            var error = _errorMapper.Map(exception);
            return $"{error.Message} {error.Recovery}";
        }

        return exception is PlatformNotSupportedException
            ? _text.GetStringOrFallback(
                "Error_UnsupportedPlatform_Message",
                "Backdrop for Codex requires Windows 11 on x64 hardware.")
            : _text.GetStringOrFallback(
                "Error_StartupFailed_Message",
                "Backdrop for Codex could not start. Confirm this is Windows 11 x64 and retry.");
    }

    private static void ShowMessageSafely(string message, MessageBoxImage image)
    {
        try
        {
            System.Windows.MessageBox.Show(
                message,
                "Backdrop for Codex",
                MessageBoxButton.OK,
                image);
        }
        catch (Exception)
        {
            // A message box is advisory; failure to display it must not block cleanup.
        }
    }
}
