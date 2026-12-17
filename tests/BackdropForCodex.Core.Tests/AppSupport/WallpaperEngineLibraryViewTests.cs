using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Wpf.Ui.Appearance;
using Xunit;
using Xunit.Abstractions;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperEngineLibraryViewTests(ITestOutputHelper output)
{
    [Fact]
    public void ModalSurfaceIsOpaqueInDarkAndLightThemes()
    {
        StaTest.Run(
            () =>
            {
                using var viewModel = CreateViewModel(itemCount: 0);
                var view = CreateArrangedView(viewModel, 640, 620);
                var surface = Assert.IsType<Border>(view.Content);

                try
                {
                    ApplicationThemeManager.Apply(
                        ApplicationTheme.Dark,
                        WindowBackdropType.None,
                        updateAccent: true);
                    view.UpdateLayout();
                    AssertOpaque(surface.Background);

                    ApplicationThemeManager.Apply(
                        ApplicationTheme.Light,
                        WindowBackdropType.None,
                        updateAccent: true);
                    view.UpdateLayout();
                    AssertOpaque(surface.Background);
                }
                finally
                {
                    ApplicationThemeManager.Apply(
                        ApplicationTheme.Light,
                        WindowBackdropType.None,
                        updateAccent: true);
                }
            });
    }

    [Fact]
    public void EmptySelectionUsesTheLocalizedProjectPrompt()
    {
        StaTest.Run(
            () =>
            {
                var originalCulture = CultureInfo.CurrentUICulture;
                try
                {
                    CultureInfo.CurrentUICulture =
                        CultureInfo.GetCultureInfo("zh-Hans");
                    using var viewModel = CreateViewModel(itemCount: 0);
                    viewModel.RefreshAsync().GetAwaiter().GetResult();
                    var view = CreateArrangedView(viewModel, 920, 620);
                    var textBlocks = FindVisualDescendants<TextBlock>(view).ToArray();
                    var expected =
                        new AppTextProvider().GetString("Source_SelectProject");

                    Assert.Contains(
                        textBlocks,
                        text => string.Equals(text.Text, expected, StringComparison.Ordinal));
                    Assert.DoesNotContain(
                        textBlocks,
                        text => string.Equals(
                            text.Text,
                            "Select a project",
                            StringComparison.Ordinal));
                }
                finally
                {
                    CultureInfo.CurrentUICulture = originalCulture;
                }
            });
    }

    [Fact]
    public void SelectingACardDoesNotAssignUntilTheExplicitActionIsInvoked()
    {
        StaTest.Run(
            () =>
            {
                using var viewModel = CreateViewModel(itemCount: 2);
                viewModel.RefreshAsync().GetAwaiter().GetResult();
                var view = CreateArrangedView(viewModel, 920, 620);
                var sourceList = FindElement<ListBox>(view, "SourceGridList");
                var first = viewModel.Items[0];
                var assignmentCount = 0;
                view.AssignRequested += (_, _) => assignmentCount++;

                sourceList.SelectedItem = first;
                Assert.Equal(0, assignmentCount);
                Assert.Same(first, view.SelectedItem);

                var assign = FindElement<ButtonBase>(view, "AssignSourceButton");
                assign.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, assign));

                Assert.Equal(1, assignmentCount);
                Assert.Same(first.Descriptor, view.SelectedSource);
            });
    }

    [Theory]
    [InlineData(640, 520)]
    [InlineData(920, 620)]
    [InlineData(1120, 760)]
    public void ProjectsFillEachRowAndShuffleWithinTheFilterWithoutAssigning(int width, int height)
    {
        StaTest.Run(() =>
        {
            using var model = CreateViewModel(48);
            model.RefreshAsync().GetAwaiter().GetResult();
            var view = CreateArrangedView(model, width, height);
            var list = view.SourceGridList;
            var panel = FindVisualDescendant<VirtualizingWrapPanel>(list);
            Assert.NotNull(panel);
            var count = (int)(panel.ActualWidth / panel.ItemWidth);
            Assert.InRange(count, 2, 5);
            Assert.InRange(panel.ActualWidth - count * panel.ItemWidth, 0, count);
            var assigned = false;
            view.AssignRequested += (_, _) => assigned = true;
            model.SearchText = "Source 01";
            var first = model.VisibleItems[1];
            list.SelectedItem = first;
            view.ShuffleButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.NotSame(first, model.SelectedItem);
            Assert.Contains(model.SelectedItem, model.VisibleItems);
            Assert.Same(model.SelectedItem, list.SelectedItem);
            Assert.False(assigned);

            model.SearchText = "absent";
            view.UpdateLayout();
            Assert.Empty(model.VisibleItems);
            Assert.Null(model.SelectedItem);
            Assert.False(view.AssignSourceButton.IsEnabled);
            view.ClearFiltersButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Empty(model.SearchText);
            Assert.Equal(48, model.VisibleItems.Count);
            Assert.False(assigned);
        });
    }

    [Fact]
    public void FilteringOrRefreshingKeepsOnlyAStillVisibleSelection()
    {
        StaTest.Run(() =>
        {
            using var model = CreateViewModel(40);
            model.RefreshAsync().GetAwaiter().GetResult();
            var view = CreateArrangedView(model, 920, 620);
            var list = FindElement<ListBox>(view, "SourceGridList");
            var item = model.Items[11];
            list.SetCurrentValue(Selector.SelectedItemProperty, item);
            Assert.Same(item, model.SelectedItem);
            model.SearchText = "Source 01";
            view.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.Same(item, model.SelectedItem);
            Assert.Same(item, list.SelectedItem);

            model.RefreshAsync().GetAwaiter().GetResult();
            view.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.NotSame(item, model.Items[11]);
            Assert.Same(model.Items[11], model.SelectedItem);
            Assert.Same(model.Items[11], list.SelectedItem);
            model.SearchText = "Source 002";
            view.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Assert.Null(model.SelectedItem);
            Assert.Null(list.SelectedItem);
        });
    }

    [Fact]
    public async Task EquivalentFiltersKeepTheExistingGridAndSourceObjects()
    {
        using var model = CreateViewModel(480);
        await model.RefreshAsync();
        var initial = model.VisibleItems;
        model.SearchText = "Source";
        Assert.Same(initial, model.VisibleItems);
        model.SearchText = "Source 4";
        var subset = model.VisibleItems;
        Assert.Equal(81, subset.Count);
        model.SearchText = "  source 4 ";
        Assert.Same(subset, model.VisibleItems);
        model.ContentFilter = WallpaperSourceContentFilter.Video;
        Assert.Same(subset, model.VisibleItems);
        model.SearchText = string.Empty;
        Assert.Equal(480, model.VisibleItems.Count);
    }

    [Fact]
    public void ScrollAndFilterReuseCardContainersAndReleaseOffscreenThumbnails()
    {
        StaTest.Run(() =>
        {
            using var model = CreateViewModel(480, thumbnails: new TestThumbnails());
            model.RefreshAsync().GetAwaiter().GetResult();
            var view = new WallpaperEngineLibraryView { DataContext = model };
            var window = new Window
            {
                Style = new Style(typeof(Window)),
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Width = 920,
                Height = 620,
                Content = view,
                ShowActivated = false,
                ShowInTaskbar = false,
            };
            void Flush()
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            }

            try
            {
                window.Show();
                Flush();
                var list = FindElement<ListBox>(view, "SourceGridList");
                var panel = FindVisualDescendant<VirtualizingWrapPanel>(list);
                Assert.NotNull(panel);
                var containers = new HashSet<ListBoxItem>();
                var largestPage = 0;
                var peakThumbnails = 0;
                for (var jump = 0; jump < 12; jump++)
                {
                    panel.SetVerticalOffset(jump * 5 * panel.ItemHeight);
                    Flush();
                    largestPage = Math.Max(largestPage, panel.Children.Count);
                    var retained = model.Items.Count(item => item.Thumbnail is not null);
                    peakThumbnails = Math.Max(peakThumbnails, retained);
                    Assert.InRange(panel.Children.Count, 1, 24);
                    foreach (var card in panel.Children.Cast<ListBoxItem>())
                    {
                        containers.Add(card);
                        var index = list.ItemContainerGenerator.IndexFromContainer(card);
                        Assert.InRange(index, 0, model.VisibleItems.Count - 1);
                        var item = model.VisibleItems[index];
                        Assert.Same(item, card.DataContext);
                        Assert.NotNull(item.Thumbnail);
                    }
                }

                output.WriteLine("12 jumps, max realized={0}, containers={1}, retained thumbnails={2}",
                    largestPage, containers.Count, peakThumbnails);
                Assert.InRange(containers.Count, largestPage, largestPage * 2);
                Assert.Equal(largestPage, peakThumbnails);
                model.SearchText = "Source 480";
                Flush();
                Assert.Single(model.VisibleItems);
                Assert.Equal(0, panel.VerticalOffset);
                Assert.Same(model.Items[479], Assert.Single(panel.Children.Cast<ListBoxItem>()).DataContext);
                Assert.Single(model.Items, item => item.Thumbnail is not null);

                view.Visibility = Visibility.Collapsed;
                Flush();
                Assert.DoesNotContain(model.Items, item => item.Thumbnail is not null);
                view.Visibility = Visibility.Visible;
                Flush();
                Assert.NotNull(model.Items[479].Thumbnail);
                model.SearchText = string.Empty;
                Flush();
                list.ScrollIntoView(model.Items[479]);
                Flush();
                Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(479));
                Assert.NotNull(model.Items[479].Thumbnail);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void UnconstrainedGridHasAFiniteDesiredSize()
    {
        StaTest.Run(() =>
        {
            var panel = new VirtualizingWrapPanel { ItemWidth = 200, ItemHeight = 180 };
            panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(double.IsFinite(panel.DesiredSize.Width));
            Assert.True(double.IsFinite(panel.DesiredSize.Height));
        });
    }

    [Fact]
    public void SourceGridUsesRecyclingVirtualizationAndDoesNotRealizeHundredsOfCards()
    {
        StaTest.Run(
            () =>
            {
                using var viewModel = CreateViewModel(itemCount: 480);
                viewModel.RefreshAsync().GetAwaiter().GetResult();
                var view = CreateArrangedView(viewModel, 920, 620);
                var sourceList = FindElement<ListBox>(view, "SourceGridList");

                Assert.True(VirtualizingPanel.GetIsVirtualizing(sourceList));
                Assert.Equal(
                    VirtualizationMode.Recycling,
                    VirtualizingPanel.GetVirtualizationMode(sourceList));
                Assert.True(ScrollViewer.GetCanContentScroll(sourceList));
                Assert.Equal(
                    ScrollBarVisibility.Disabled,
                    ScrollViewer.GetHorizontalScrollBarVisibility(sourceList));
                Assert.Equal(
                    ScrollBarVisibility.Auto,
                    ScrollViewer.GetVerticalScrollBarVisibility(sourceList));

                var panel = FindVisualDescendant<VirtualizingWrapPanel>(sourceList);
                Assert.NotNull(panel);
                Assert.True(panel.Children.Count < 80);
                Assert.Equal(480, sourceList.Items.Count);
            });
    }

    [Fact]
    public void FirstVisibleLayoutRealizesItemsPublishedWhileLibraryWasCollapsed()
    {
        StaTest.Run(
            () =>
            {
                using var viewModel = CreateViewModel(itemCount: 1);
                var view = new WallpaperEngineLibraryView
                {
                    DataContext = viewModel,
                    Visibility = Visibility.Collapsed,
                };
                var window = new Window
                {
                    Style = new Style(typeof(Window)),
                    Content = view,
                    Width = 920,
                    Height = 620,
                    Left = -10000,
                    Top = -10000,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                };
                try
                {
                    window.Show();
                    window.Dispatcher.Invoke(
                        static () => { },
                        DispatcherPriority.ApplicationIdle);

                    viewModel.RefreshAsync().GetAwaiter().GetResult();
                    var item = Assert.Single(viewModel.Items);

                    view.Visibility = Visibility.Visible;
                    window.UpdateLayout();

                    var sourceList = FindElement<ListBox>(view, "SourceGridList");
                    Assert.NotNull(
                        sourceList.ItemContainerGenerator.ContainerFromItem(item));
                }
                finally
                {
                    window.Close();
                }
            });
    }

    [Fact]
    public void DynamicProjectCardExposesStaticPreviewAndUnavailableActivationStatus()
    {
        StaTest.Run(
            () =>
            {
                using var viewModel = CreateViewModel(
                    itemCount: 1,
                    WallpaperContentKind.Scene);
                viewModel.RefreshAsync().GetAwaiter().GetResult();
                var view = CreateArrangedView(viewModel, 720, 560);
                var sourceList = FindElement<ListBox>(view, "SourceGridList");
                var item = Assert.Single(viewModel.Items);
                sourceList.ScrollIntoView(item);
                view.UpdateLayout();

                var container = Assert.IsType<ListBoxItem>(
                    sourceList.ItemContainerGenerator.ContainerFromItem(item));
                var text = new AppTextProvider();
                Assert.Equal(
                    text.GetString("Source_RendererUnavailable"),
                    AutomationProperties.GetItemStatus(container));
                Assert.Equal(
                    text.GetString("Media_Scene"),
                    AutomationProperties.GetHelpText(container));
                Assert.NotEqual(
                    item.Availability.ToString(),
                    AutomationProperties.GetItemStatus(container));
                Assert.Contains(
                    FindVisualDescendants<TextBlock>(container),
                    text => string.Equals(
                        text.Text,
                        new AppTextProvider().GetString("Source_StaticPreview"),
                        StringComparison.Ordinal));
                Assert.False(item.CanApply);
                Assert.True(item.CanAssign);
            });
    }

    [Fact]
    public void MultipleInstallationsExposeAKeyboardReachableSelectionEntry()
    {
        StaTest.Run(
            () =>
            {
                var provider = new FailingProvider(
                    new WallpaperEngineUnavailableException(
                        WallpaperEngineAvailabilityReason.MultipleInstallations));
                using var viewModel = new WallpaperSourceLibraryViewModel(
                    new WallpaperSourceProviderRegistry([provider]),
                    NullWallpaperThumbnailPreviewService.Instance,
                    installationSelectionService: new NoOpInstallationSelectionService());
                viewModel.RefreshAsync().GetAwaiter().GetResult();
                var view = CreateArrangedView(viewModel, 920, 620);
                var choose = FindElement<ButtonBase>(view, "ChooseInstallationButton");
                var clear = FindElement<ButtonBase>(view, "ClearInstallationButton");

                Assert.True(choose.IsEnabled);
                Assert.Equal(Visibility.Visible, choose.Visibility);
                Assert.Equal(Visibility.Collapsed, clear.Visibility);
                Assert.Contains(
                    FindVisualDescendants<TextBlock>(view),
                    text => string.Equals(
                        text.Text,
                        new AppTextProvider().GetString(
                            "Source_InstallationSelectionRequiredTitle"),
                        StringComparison.Ordinal));
            });
    }

    private static WallpaperSourceLibraryViewModel CreateViewModel(
        int itemCount,
        WallpaperContentKind contentKind = WallpaperContentKind.Video,
        IWallpaperThumbnailPreviewService? thumbnails = null)
    {
        var sources = Enumerable
            .Range(1, itemCount)
            .Select(
                index =>
                {
                    var dynamic = contentKind is
                        WallpaperContentKind.Scene or WallpaperContentKind.Web;
                    return new WallpaperSourceDescriptor(
                        MediaSourceKind.WallpaperEngineWorkshopProject,
                        index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        $"Source {index:D3}",
                        contentKind,
                        dynamic
                            ? WallpaperDeliveryKind.WallpaperEngineWindow
                            : WallpaperDeliveryKind.DirectMedia,
                        dynamic
                            ? WallpaperDeliveryCapabilities.DynamicFrames
                            : WallpaperDeliveryCapabilities.None);
                })
            .ToArray();
        return new WallpaperSourceLibraryViewModel(
            new WallpaperSourceProviderRegistry([new StaticProvider(sources)]),
            thumbnails ?? NullWallpaperThumbnailPreviewService.Instance);
    }

    private sealed class TestThumbnails : IWallpaperThumbnailPreviewService
    {
        public Task<BitmapSource?> LoadAsync(
            MediaReference reference, int decodePixelWidth, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var thumbnail = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
            thumbnail.Freeze();
            return Task.FromResult<BitmapSource?>(thumbnail);
        }
    }

    private static WallpaperEngineLibraryView CreateArrangedView(
        WallpaperSourceLibraryViewModel viewModel,
        double width,
        double height)
    {
        var view = new WallpaperEngineLibraryView
        {
            DataContext = viewModel,
        };
        view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, view));
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        return view;
    }

    private static T FindElement<T>(FrameworkElement view, string name)
        where T : FrameworkElement
    {
        if (view.FindName(name) is T direct)
        {
            return direct;
        }

        return Assert.IsType<T>(FindNamedDescendant(view, name));
    }

    private static FrameworkElement? FindNamedDescendant(
        DependencyObject parent,
        string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is FrameworkElement element && element.Name == name)
            {
                return element;
            }

            if (FindNamedDescendant(child, name) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static T? FindVisualDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualDescendant<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static void AssertOpaque(Brush brush)
    {
        var solid = Assert.IsType<SolidColorBrush>(brush);
        Assert.Equal(byte.MaxValue, solid.Color.A);
        Assert.Equal(1D, solid.Opacity);
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class StaticProvider(
        IReadOnlyList<WallpaperSourceDescriptor> sources)
        : IWallpaperSourceProvider
    {
        public MediaSourceKind SourceKind =>
            MediaSourceKind.WallpaperEngineWorkshopProject;

        public ValueTask<IReadOnlyList<WallpaperSourceDescriptor>> DiscoverAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(sources);
        }

        public ValueTask<WallpaperSourceResolution> ResolveAsync(
            MediaReference reference,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FailingProvider(Exception failure) : IWallpaperSourceProvider
    {
        public MediaSourceKind SourceKind =>
            MediaSourceKind.WallpaperEngineWorkshopProject;

        public ValueTask<IReadOnlyList<WallpaperSourceDescriptor>> DiscoverAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromException<IReadOnlyList<WallpaperSourceDescriptor>>(failure);
        }

        public ValueTask<WallpaperSourceResolution> ResolveAsync(
            MediaReference reference,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoOpInstallationSelectionService
        : IWallpaperEngineInstallationSelectionService
    {
        public bool HasPreferredWallpaperEngineInstallation => false;

        public Task SelectWallpaperEngineInstallationAsync(
            string selectedPath,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ClearWallpaperEngineInstallationAsync(
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
