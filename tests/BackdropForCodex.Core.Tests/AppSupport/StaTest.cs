using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BackdropForCodex.Core.Tests.AppSupport;

internal static class StaTest
{
    private static readonly Lazy<Dispatcher> SharedDispatcher =
        new(CreateSharedDispatcher);
    private static Application? _application;
    private static Window? _lifetimeWindow;

    public static void PumpUntil(Func<bool> condition)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException("The expected WPF state did not arrive.");
            }

            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Thread.Yield();
        }
    }

    public static void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        ExceptionDispatchInfo? capturedException = null;
        using var completed = new ManualResetEventSlim();
        _ = SharedDispatcher.Value.BeginInvoke(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    capturedException = ExceptionDispatchInfo.Capture(exception);
                }
                finally
                {
                    completed.Set();
                }
            },
            DispatcherPriority.Send);

        if (!completed.Wait(TimeSpan.FromSeconds(15)))
        {
            throw new TimeoutException("The shared STA WPF test did not finish in time.");
        }

        capturedException?.Throw();
    }

    private static Dispatcher CreateSharedDispatcher()
    {
        var ready = new TaskCompletionSource<Dispatcher>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(
            () =>
            {
                try
                {
                    _application = new Application
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown,
                    };
                    ConfigureApplicationResources(_application);
                    _lifetimeWindow = new Window
                    {
                        // Keep the test dispatcher alive without inheriting the
                        // application's implicit Window style. That style changes
                        // AllowsTransparency while the HWND is being created,
                        // which is illegal for an already materialized Window.
                        Style = new Style(typeof(Window)),
                        Width = 1,
                        Height = 1,
                        Left = -32000,
                        Top = -32000,
                        Opacity = 0,
                        ShowActivated = false,
                        ShowInTaskbar = false,
                        WindowStyle = WindowStyle.None,
                    };
                    ready.TrySetResult(Dispatcher.CurrentDispatcher);
                    _ = _application.Run(_lifetimeWindow);
                }
                catch (Exception exception)
                {
                    ready.TrySetException(exception);
                }
            })
        {
            IsBackground = true,
            Name = "BackdropForCodex.WpfTests",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Task.Wait(TimeSpan.FromSeconds(15)))
        {
            throw new TimeoutException("The shared STA WPF dispatcher did not start in time.");
        }

        return ready.Task.GetAwaiter().GetResult();
    }

    private static void ConfigureApplicationResources(
        Application application)
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(
            new ThemesDictionary
            {
                Theme = ApplicationTheme.Light,
            });
        resources.MergedDictionaries.Add(new ControlsDictionary());
        application.Resources = resources;

        // Match App.xaml. Testing without the workbench styles omits the command
        // bar insets and gives different hit boxes at fractional DPI.
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/BackdropForCodex;component/Themes/WorkbenchTheme.xaml", UriKind.Relative),
        });
        resources["PageHeadingStyle"] = CreateTextStyle(
            fontSize: 28,
            fontWeight: FontWeights.SemiBold,
            foregroundResource: "TextFillColorPrimaryBrush");
        resources["SectionHeadingStyle"] = CreateTextStyle(
            fontSize: 16,
            fontWeight: FontWeights.SemiBold,
            foregroundResource: "TextFillColorPrimaryBrush");

        var captionStyle = CreateTextStyle(
            fontSize: 12,
            foregroundResource: "TextFillColorSecondaryBrush");
        captionStyle.Setters.Add(
            new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        resources["CaptionTextStyle"] = captionStyle;

        var inspectorLabelStyle = CreateTextStyle(
            fontSize: 13,
            fontWeight: FontWeights.SemiBold,
            foregroundResource: "TextFillColorPrimaryBrush");
        inspectorLabelStyle.Setters.Add(
            new Setter(
                FrameworkElement.MarginProperty,
                new Thickness(0, 0, 0, 6)));
        resources["InspectorLabelStyle"] = inspectorLabelStyle;
    }

    private static Style CreateTextStyle(
        double fontSize,
        FontWeight? fontWeight = null,
        string? foregroundResource = null)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(
            new Setter(TextBlock.FontSizeProperty, fontSize));
        if (fontWeight is { } weight)
        {
            style.Setters.Add(
                new Setter(TextBlock.FontWeightProperty, weight));
        }

        if (foregroundResource is not null)
        {
            style.Setters.Add(
                new Setter(
                    TextBlock.ForegroundProperty,
                    new DynamicResourceExtension(foregroundResource)));
        }

        return style;
    }
}
