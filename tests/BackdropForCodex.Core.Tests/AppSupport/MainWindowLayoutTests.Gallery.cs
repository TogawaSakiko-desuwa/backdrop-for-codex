using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(640, 520)]
    [InlineData(980, 620)]
    [InlineData(1360, 865)]
    public void LocalGalleryRecyclesRowsPreservesTheSelectionAndCommitsOnlyOnRequest(int width, int height)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var root = Directory.CreateTempSubdirectory("Backdrop-gallery-layout-");
            MainWindow? window = null;
            try
            {
                var bytes = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                for (var index = 0; index < 160; index++)
                {
                    File.WriteAllBytes(Path.Combine(root.FullName, $"Image {index}.png"), bytes);
                }

                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var before = GetBounds(window.CalibrationFrame, window);
                var ready = window.OpenLocalPathsAsync([root.FullName]);
                PumpGalleryUntil(() => ready.IsCompleted);
                Assert.True(ready.IsCompletedSuccessfully);
                ArrangeWindow(window, width, height);
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                var model = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                var list = view.GalleryList;
                Assert.False(window.WorkbenchSurface.IsVisible);
                Assert.False(window.FooterCommandBar.IsVisible);
                Assert.False(window.StudioHost.IsVisible);
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.Control));
                Assert.False(fixture.ViewModel.IsDraftDirty);
                Assert.Equal(160, list.Items.Count);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
                Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(list));
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(view.SearchBox)));
                Assert.True(GetBounds(view.VideoFilter, view).Right < GetBounds(view.SortBox, view).Left);
                Assert.True(GetBounds(view.UseButton, view).Right <= view.ActualWidth);
                var panel = Assert.Single(FindVisualDescendants<VirtualizingWrapPanel>(list));
                Assert.InRange(FindVisualDescendants<MediaThumbnail>(list).Count(), 2, 44);
                Assert.Equal(model.Current, list.SelectedItem);
                Assert.True(view.UseButton.IsEnabled);

                view.PreviewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(view.LargePreview.IsVisible);
                Assert.False(list.IsVisible);
                view.PreviousButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(159, model.CurrentIndex);
                view.NextButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(0, model.CurrentIndex);
                PumpGalleryUntil(() => view.LargeImage.Source is not null);
                Assert.Contains("1 × 1", model.SelectionLabel, StringComparison.Ordinal);
                Assert.False(fixture.ViewModel.IsDraftDirty);
                model.Busy = true;
                ArrangeWindow(window, width, height);
                Assert.False(view.NextButton.IsEnabled);
                Assert.False(view.PreviousButton.IsEnabled);
                Assert.True(view.ReturnToGrid.IsEnabled);
                model.Step(1);
                model.PickAnother();
                Assert.Equal(0, model.CurrentIndex);
                model.Busy = false;
                var back = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(back);
                Assert.True(back.Handled);
                Assert.False(view.LargePreview.IsVisible);
                Assert.Null(view.LargeImage.Source);
                Assert.True(list.IsVisible);
                Assert.Same(view, window.GalleryHost.Content);

                view.SelectButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(model.Multiple);
                Assert.False(view.UseButton.IsEnabled);
                Assert.False(view.CreateButton.IsVisible);
                list.SelectedItems.Add(list.Items[0]);
                panel.SetVerticalOffset(panel.ExtentHeight);
                ArrangeWindow(window, width, height);
                Assert.InRange(FindVisualDescendants<MediaThumbnail>(list).Count(), 2, 44);
                Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(159));
                Assert.Null(list.ItemContainerGenerator.ContainerFromIndex(0));
                list.SelectedItems.Add(list.Items[159]);
                Assert.Equal(2, model.Selection.Count);
                model.Query = "Image 0.";
                Assert.Single(list.Items);
                Assert.Single(list.SelectedItems);
                Assert.Equal(2, model.Selection.Count);
                model.Query = string.Empty;
                Assert.Equal(2, list.SelectedItems.Count);
                Assert.True(view.UseButton.IsEnabled);

                view.UseButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.GalleryHost.Content is null || model.Error is not null);
                Assert.Null(model.Error);
                ArrangeWindow(window, width, height);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.True(window.FooterCommandBar.IsVisible);
                Assert.Equal(3, fixture.ViewModel.ProfileCards.Count);
                Assert.Equal("Image 0", fixture.ViewModel.SelectedProfileCard?.Name);
                Assert.Equal("Image 159", fixture.ViewModel.ProfileCards[^1].Name);
                Assert.Equal(before, GetBounds(window.CalibrationFrame, window));
                fixture.ViewModel.UndoCommand.Execute(null);
                Assert.Single(fixture.ViewModel.ProfileCards);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(root);
            }
        });
    }

    [Fact]
    public void LocalGalleryRecognizesAFolderWithAMediaExtensionButStillOpensASingleFileDirectly()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var root = Directory.CreateTempSubdirectory("Backdrop-gallery-paths-");
            MainWindow? window = null;
            try
            {
                var pictures = root.CreateSubdirectory("Archive.jpg");
                var file = Path.Combine(pictures.FullName, "sample.png");
                File.WriteAllBytes(file, Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                window = CreateWindow(fixture);
                var read = window.OpenLocalPathsAsync([pictures.FullName]);
                PumpGalleryUntil(() => read.IsCompleted);
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                var gallery = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                Assert.Equal(file, Assert.Single(gallery.VisibleEntries).Path);
                Assert.False(fixture.ViewModel.IsDraftDirty);
                view.BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var select = window.OpenLocalPathsAsync([file]);
                PumpGalleryUntil(() => select.IsCompleted);
                Assert.True(select.IsCompletedSuccessfully);
                Assert.Null(window.GalleryHost.Content);
                Assert.True(fixture.ViewModel.Editor.HasSelectedMedia);
                Assert.True(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(root);
            }
        });
    }

    [Fact]
    public void LocalGalleryBackCancelsPendingActionsAndPreventsEditingTheUnderlyingDraft()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var folder = Directory.CreateTempSubdirectory("Backdrop-gallery-return-");
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                var files = new[] { Path.Combine(folder.FullName, "sample.png"), folder.FullName };
                Assert.True(MainWindow.TryGetDroppedPaths(new DataObject(DataFormats.FileDrop, files), out var dropped));
                Assert.Equal(files, dropped);
                string[] network = [@"\\unused\share\sample.png"];
                Assert.False(MainWindow.TryGetDroppedPaths(
                    new DataObject(DataFormats.FileDrop, network), out _));
                Assert.False(MainWindow.TryGetDroppedPaths(new DataObject(DataFormats.Text, "folder"), out _));
                var read = window.OpenLocalPathsAsync(dropped);
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                Assert.True(window.OpenLocalPathsAsync([files[0]]).IsCompletedSuccessfully);
                Assert.False(fixture.ViewModel.Editor.HasSelectedMedia);
                view.BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => read.IsCompleted);
                Assert.True(read.IsCompletedSuccessfully);
                Assert.Null(window.GalleryHost.Content);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.False(fixture.ViewModel.IsDraftDirty);

                var reload = window.OpenLocalPathsAsync([folder.FullName]);
                PumpGalleryUntil(() => reload.IsCompleted);
                var escape = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(escape);
                Assert.True(escape.Handled);
                Assert.Null(window.GalleryHost.Content);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(folder);
            }
        });
    }

    [Fact]
    public void LocalGalleryFollowsAReplacedImageAndRecoversAfterDeletionWithoutChangingTheDraft()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var root = Directory.CreateTempSubdirectory("Backdrop-gallery-change-");
            var path = Path.Combine(root.FullName, "Hills.png");
            MainWindow? window = null;
            try
            {
                WriteImage(16, 9);
                window = CreateWindow(fixture);
                ArrangeWindow(window, 980, 620);
                var load = window.OpenLocalPathsAsync([root.FullName]);
                PumpGalleryUntil(() => load.IsCompleted);
                Assert.True(load.IsCompletedSuccessfully);
                var view = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                var model = Assert.IsType<LocalGalleryViewModel>(view.DataContext);
                view.PreviewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => view.LargeImage.Source is not null);
                Assert.Contains("16 × 9", model.SelectionLabel, StringComparison.Ordinal);

                WriteImage(80, 40);
                Notify();
                PumpGalleryUntil(() => view.LargeImage.Source is BitmapSource { PixelWidth: 80 });
                Assert.Contains("80 × 40", model.SelectionLabel, StringComparison.Ordinal);
                Assert.Contains($"{new FileInfo(path).Length} B", model.SelectionLabel, StringComparison.Ordinal);
                File.Delete(path);
                Notify();
                PumpGalleryUntil(() => view.UnavailableLabel.IsVisible);
                Assert.Null(view.LargeImage.Source);
                Assert.DoesNotContain("80 × 40", model.SelectionLabel, StringComparison.Ordinal);

                WriteImage(12, 8);
                Notify();
                PumpGalleryUntil(() => view.LargeImage.Source is BitmapSource { PixelWidth: 12 });
                Assert.False(view.UnavailableLabel.IsVisible);
                Assert.Equal(path, model.Current?.Path);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(root);
            }

            void Notify()
            {
                var changed = Task.Run(() => MediaThumbnailInvalidationHub.InvalidateSource(path));
                PumpGalleryUntil(() => changed.IsCompleted);
                Assert.True(changed.IsCompletedSuccessfully);
            }

            void WriteImage(int width, int height)
            {
                var stride = width * 4;
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null,
                    new byte[stride * height], stride);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(path);
                png.Save(file);
            }
        });
    }

    [Theory]
    [InlineData(980, 620)]
    [InlineData(1360, 865)]
    [InlineData(1360, 720)]
    [InlineData(1360, 1080)]
    public void LocalGalleryLargeImportsKeepSourcesVisibleWithABoundedProfileList(int width, int height)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var library = window.LibraryPane;
                var cards = Enumerable.Range(1, 240).Select(index =>
                    new WallpaperProfileCardItem(
                        Guid.CreateVersion7(), $"Scene {index}", $"Scene {index}",
                        null, null, null, MediaKind.None, false,
                        "Official", "Official", $"Scene {index}", "More")).ToArray();
                library.ProfileItemsSource = cards;
                library.SelectedProfile = cards[0];
                ArrangeWindow(window, width, height);
                var list = library.ProfilesSection.ProfileList;
                var button = library.IsCompact ? library.CompactGalleryButton : library.ExpandedGalleryButton;
                Assert.Equal(240, list.Items.Count);
                Assert.InRange(FindVisualDescendants<ListBoxItem>(list).Count(), 1, 24);
                Assert.True(button.IsVisible);
                Assert.True(GetBounds(button, library).Bottom <= library.ActualHeight);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
                var visible = FindVisualDescendants<ListBoxItem>(list)
                    .Select(item => GetBounds(item, list))
                    .Where(rect => rect.Top >= 0 && rect.Top < list.ActualHeight - 2)
                    .ToArray();
                Assert.NotEmpty(visible);
                Assert.True(visible[^1].Bottom <= list.ActualHeight + 1,
                    $"List height {list.ActualHeight}. Cards: {string.Join(" / ", visible.AsEnumerable())}");
                list.ScrollIntoView(cards[^1]);
                ArrangeWindow(window, width, height);
                Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(239));
                Assert.InRange(FindVisualDescendants<ListBoxItem>(list).Count(), 1, 24);
                Assert.True(GetBounds(button, library).Bottom <= library.ActualHeight);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    private static void DeleteGalleryFixture(DirectoryInfo root)
    {
        // Unloading cancels thumbnail work, but the last decoder can be unwinding
        // on the dispatcher. Retry the actual delete only for a Windows sharing
        // violation. A leaked file handle must still fail the bounded wait.
        const int sharingViolation = unchecked((int)0x80070020);
        StaTest.PumpUntil(() =>
        {
            try
            {
                root.Delete(recursive: true);
                return true;
            }
            catch (IOException error) when (error.HResult == sharingViolation)
            {
                return false;
            }
        });
    }

    private static void PumpGalleryUntil(Func<bool> completed)
    {
        var watch = Stopwatch.StartNew();
        while (!completed() && watch.Elapsed < TimeSpan.FromSeconds(4))
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            Thread.Yield();
        }

        Assert.True(completed());
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
    }
}
