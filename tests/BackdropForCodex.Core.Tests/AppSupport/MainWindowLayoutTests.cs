using System.Globalization;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BackdropForCodex.App;
using BackdropForCodex.App.Converters;
using BackdropForCodex.App.Services.Diagnostics;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SilentShortcutOpensTheStudioOnlyWhenTheSavedWallpaperNeedsAttention(
        bool missing, bool needsConsent)
    {
        StaTest.Run(() =>
        {
            var initial = missing
                ? MainWindowViewModelTests.CreateSettings(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.png"),
                    BackdropForCodex.Core.Media.MediaKind.Image,
                    acceptedCdpRisk: !needsConsent)
                : null;
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(initial: initial);
            var window = new MainWindow(fixture.ViewModel, fixture.Text, new DiagnosticReportService())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };
            try
            {
                var shown = 0;
                var activations = 0;
                window.Activated += (_, _) => activations++;
                window.IsVisibleChanged += (_, _) => shown += window.IsVisible ? 1 : 0;
                TrayController.EnsureTraySource(window);
                var source = Assert.IsType<System.Windows.Interop.HwndSource>(PresentationSource.FromVisual(window));
                Assert.Same(window, source.RootVisual);
                Assert.NotEqual(0, source.Handle);
                Assert.False(window.IsVisible);
                var restore = FindElement(window, "RestoreActionButton");
                Assert.Same(source, PresentationSource.FromVisual(restore));
                Assert.True(restore.ActualWidth > 0 && restore.ActualHeight > 0);
                var startup = window.BeginAutoLaunchAsync();
                if (needsConsent)
                {
                    StaTest.PumpUntil(() => window.DialogHost.Content is Wpf.Ui.Controls.ContentDialog);
                    Assert.True(window.IsVisible);
                    Assert.False(startup.IsCompleted);
                    var consent = Assert.IsType<Wpf.Ui.Controls.ContentDialog>(window.DialogHost.Content);
                    consent.Hide(Wpf.Ui.Controls.ContentDialogResult.None);
                }

                StaTest.PumpUntil(() => startup.IsCompleted);
                Assert.True(startup.IsCompletedSuccessfully);
                Assert.Equal(missing, window.IsVisible);
                Assert.Equal(missing ? 1 : 0, shown);
                if (needsConsent)
                {
                    Assert.False(fixture.ViewModel.Editor.AcceptedCdpRisk);
                }

                if (!missing)
                {
                    Assert.Equal(0, activations);
                    Assert.False(window.IsActive);
                    // A shortcut can spend hours in the tray before the first show.
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                    window.OpenWorkbench();
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                    Assert.True(window.IsVisible);
                    Assert.True(window.IsLoaded);
                    Assert.True(restore.IsVisible);
                    Assert.True(restore.ActualWidth > 0 && restore.ActualHeight > 0);
                    Assert.Same(source, PresentationSource.FromVisual(restore));
                }
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData("zh-CN", 1360, 865)]
    [InlineData("en-US", 980, 600)]
    [InlineData("zh-CN", 640, 520)]
    public void PageSwitchingControlsStartCollapsedAndKeepIndependentSelections(
        string language, double width, double height)
    {
        StaTest.Run(() =>
        {
            var initialCulture = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BackdropForCodex;component/Themes/WorkbenchTheme.xaml", UriKind.Relative),
                });
                window.Width = width;
                window.Height = height;
                if (MainWindow.UsesStackedLayout(width))
                {
                    FindElement(window, "AdjustModeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }

                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var inspector = FindElement(window, "InspectorPane");
                var toggle = Assert.IsType<CheckBox>(FindElement(inspector, "RegionSwitchingToggle"));
                var home = Assert.IsType<ComboBox>(FindElement(inspector, "HomeProfilePicker"));
                var conversation = Assert.IsType<ComboBox>(FindElement(inspector, "ConversationProfilePicker"));
                Assert.False(toggle.IsChecked);
                Assert.Equal(fixture.Text.GetString("Region_Enable"), toggle.Content);
                Assert.Equal(fixture.Text.GetString("Region_Help"), toggle.ToolTip);
                Assert.False(home.IsVisible);
                Assert.False(conversation.IsVisible);
                fixture.ViewModel.CreateProfileCommand.Execute(null);
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                Assert.True(home.IsVisible);
                Assert.True(conversation.IsVisible);
                Assert.True(GetBounds(conversation, inspector).Right <= inspector.ActualWidth);
                Assert.Equal(3, home.Items.Count);
                Assert.IsType<VirtualizingStackPanel>(home.ItemsPanel.LoadContent());
                Assert.True(ScrollViewer.GetCanContentScroll(home));
                Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(home));
                Assert.Same(fixture.ViewModel.SelectedProfileCard,
                    Assert.IsType<RegionProfileChoice>(home.SelectedItem).Preview);
                Assert.Single(FindVisualDescendants<MediaThumbnail>(home));
                Assert.Single(FindVisualDescendants<MediaThumbnail>(conversation));
                Assert.Equal(0, home.SelectedIndex);
                Assert.Equal(0, conversation.SelectedIndex);
                Assert.True(home.ActualHeight >= 32);
                Assert.True(home.ActualWidth >= 120);
                Assert.Equal(fixture.Text.GetString("Region_Home"), AutomationProperties.GetName(home));
                Assert.Equal(fixture.Text.GetString("Region_Conversation"), AutomationProperties.GetName(conversation));
                Assert.True(GetBounds(home, inspector).Right <= inspector.ActualWidth);
                Assert.NotEqual(AutomationProperties.GetName(home), AutomationProperties.GetName(conversation));
                home.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(1, home.SelectedIndex);
                Assert.Equal(0, conversation.SelectedIndex);
                Assert.True(fixture.ViewModel.ConfigurationState.Draft.RegionBindings.ContainsKey(
                    Core.Settings.SemanticRegion.Home));
                var homeId = Assert.IsType<RegionProfileChoice>(home.SelectedItem).ProfileId;
                fixture.ViewModel.CreateProfileCommand.Execute(null);
                ArrangeWindow(window, width, height);
                Assert.Equal(homeId, Assert.IsType<RegionProfileChoice>(home.SelectedItem).ProfileId);
                Assert.Equal(0, conversation.SelectedIndex);
                Assert.Same(fixture.ViewModel.SelectedProfileCard,
                    Assert.IsType<RegionProfileChoice>(conversation.SelectedItem).Preview);
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Assert.False(home.IsVisible);
                Assert.False(conversation.IsVisible);
                Assert.True(fixture.ViewModel.ConfigurationState.Draft.RegionBindings.ContainsKey(
                    Core.Settings.SemanticRegion.Home));
            }
            finally
            {
                CultureInfo.CurrentUICulture = initialCulture;
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void EditorPanes_UseTheEditorAsTheirDirectDataContext()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = new MainWindow(
                        fixture.ViewModel,
                        fixture.Text,
                        new DiagnosticReportService())
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -10000,
                        Top = -10000,
                        ShowActivated = false,
                    };
                    window.Show();
                    window.Dispatcher.Invoke(
                        static () => { },
                        DispatcherPriority.ApplicationIdle);

                    Assert.Same(fixture.ViewModel, window.DataContext);
                    Assert.Same(
                        fixture.ViewModel.Editor,
                        FindElement(window, "PreviewView").DataContext);
                    Assert.Same(
                        fixture.ViewModel.Editor,
                        FindElement(window, "InspectorPane").DataContext);
                }
                finally
                {
                    if (window is null)
                    {
                        fixture.ViewModel.Dispose();
                    }
                    else
                    {
                        window.CloseForShutdown();
                    }
                }
            });
    }

    [Fact]
    public void AspectRatioDecorator_MeasuresGalleryRowsWithoutReturningInfinity()
    {
        StaTest.Run(() =>
        {
            var frame = new AspectRatioDecorator
            {
                Ratio = 16d / 9,
                Child = new Border(),
            };
            frame.Measure(new Size(160, double.PositiveInfinity));
            Assert.Equal(new Size(160, 90), frame.DesiredSize);
            frame.Measure(new Size(double.PositiveInfinity, 90));
            Assert.Equal(new Size(160, 90), frame.DesiredSize);
            frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(double.IsFinite(frame.DesiredSize.Width) && double.IsFinite(frame.DesiredSize.Height));
        });
    }

    [Theory]
    [InlineData("zh-CN", 640, 520)]
    [InlineData("en-US", 980, 620)]
    [InlineData("zh-CN", 1360, 865)]
    public void StudioSupportsShortWindowsAndReturnsToTheUnchangedDraft(
        string language, double width, double height)
    {
        StaTest.Run(() =>
        {
            var folder = Directory.CreateTempSubdirectory("Backdrop-studio-window-");
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                window.StudioFolder = System.IO.Path.Combine(folder.FullName, "Studio");
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BackdropForCodex;component/Themes/WorkbenchTheme.xaml", UriKind.Relative),
                });
                ArrangeWindow(window, width, height);
                var draft = fixture.ViewModel.ConfigurationState.Draft;
                window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ArrangeWindow(window, width, height);
                var studio = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                var model = Assert.IsType<WallpaperStudioViewModel>(studio.DataContext);
                Assert.Equal(ArtworkPattern.Aurora, model.Pattern.Pattern);
                Assert.Equal(8, studio.PatternPicker.Items.Count);
                Assert.Equal(12, studio.PalettePicker.Items.Count);
                Assert.False(window.WorkbenchSurface.IsVisible);
                Assert.False(window.FooterCommandBar.IsVisible);
                Assert.True(studio.ExportButton.IsVisible);
                Assert.True(GetBounds(studio.ExportButton, studio).Right <= studio.ActualWidth + 1);
                Assert.Equal(fixture.Text.GetString("Studio_Render"), studio.ExportButton.Content);
                var artwork = GetBounds(studio.ArtworkFrame, studio);
                var palette = GetBounds(studio.PaletteScroll, studio);
                var patterns = GetBounds(studio.PatternPicker, studio);
                Assert.True(artwork.Right <= palette.Left);
                Assert.True(artwork.Bottom <= patterns.Top);
                Assert.True(palette.Bottom <= patterns.Top);
                Assert.True(patterns.Right <= studio.ActualWidth + 1);
                Assert.Equal(8, FindVisualDescendants<TextBlock>(studio.PatternPicker)
                    .Count(label => label.IsVisible && model.Patterns.Any(p => p.Name == label.Text)));
                Assert.Equal(studio.PaletteName.IsVisible ? 0 : 12, FindVisualDescendants<TextBlock>(studio.PalettePicker)
                    .Count(label => label.IsVisible && model.Palettes.Any(p => p.Name == label.Text)));
                Assert.Equal(model.Palette.Name, studio.PaletteName.Text);
                Assert.Equal(12, FindVisualDescendants<Border>(studio.PalettePicker)
                    .Count(sample => sample.Background is LinearGradientBrush && sample.Height >= 24));
                Assert.Empty(FindVisualDescendants<ScrollViewer>(studio.PalettePicker));
                Assert.Empty(FindVisualDescendants<ScrollViewer>(studio.PatternPicker));
                studio.PaletteScroll.ScrollToBottom();
                ArrangeWindow(window, width, height);
                Assert.True(GetBounds(studio.BrightnessSlider, studio).Bottom <= palette.Bottom + 1);
                Assert.True(studio.ArtworkFrame.ActualWidth > 300);
                Assert.False(studio.UndoButton.IsEnabled);
                studio.VaryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var recipe = model.Recipe;
                Assert.Equal(1, recipe.Variation);
                studio.UndoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, model.Recipe.Variation);
                studio.RedoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(recipe, model.Recipe);
                studio.EnlargeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ArrangeWindow(window, width, height);
                Assert.False(studio.PatternPicker.IsVisible);
                Assert.False(studio.PaletteScroll.IsVisible);
                Assert.True(studio.ArtworkFrame.ActualWidth > artwork.Width);
                Assert.True(studio.CloseLargePreview());
                Assert.False(studio.CloseLargePreview());
                studio.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", Wpf.Ui.Controls.ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                Assert.Null(window.StudioHost.Content);
                Assert.False(model.CanEdit);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.True(window.FooterCommandBar.IsVisible);
                Assert.True(Core.Settings.SettingsV3Comparer.DurableEquals(
                    draft, fixture.ViewModel.ConfigurationState.Draft));
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", Wpf.Ui.Controls.ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                var reopened = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                Assert.Equal(recipe, Assert.IsType<WallpaperStudioViewModel>(reopened.DataContext).Recipe);
            }
            finally
            {
                CultureInfo.CurrentUICulture = previous;
                CloseWindow(window, fixture);
                folder.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void StudioHistoryGroupsSliderDragsAndKeepsOriginalAndOutputSize()
    {
        StaTest.Run(() =>
        {
            var original = ArtworkRecipe.For(ArtworkPattern.Lake);
            using var studio = new WallpaperStudioViewModel(new AppTextProvider(), original, ArtworkSize.Sizes[0]);
            StaTest.PumpUntil(() => studio.PreviewReady.IsCompleted);
            var image = studio.OriginalPreview;
            Assert.NotNull(image);
            Assert.False(studio.CanCompare);
            studio.BeginAdjustment();
            studio.Hue = 12;
            studio.Hue = 37;
            studio.EndAdjustment();
            Assert.True(studio.CanCompare);
            studio.Size = ArtworkSize.Sizes[^1];
            studio.Undo();
            Assert.Equal(ArtworkSize.Sizes[0], studio.Size);
            Assert.Equal(37, studio.Hue);
            studio.Undo();
            Assert.Equal(original, studio.Recipe);
            Assert.False(studio.CanUndo);
            Assert.False(studio.CanCompare);
            studio.Redo();
            Assert.Equal(37, studio.Hue);
            studio.Brightness = -5;
            Assert.False(studio.CanRedo);
            Assert.Same(image, studio.OriginalPreview);
        });
    }

    [Fact]
    public async Task StudioOpensTheSelectedArtworkAndResumesTheUnexportedPaletteInThisWindow()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-studio-library-");
        var file = Path.Combine(folder.FullName, "Aurora.png");
        var initial = new ArtworkRecipe(ArtworkPattern.Aurora, ArtworkPalette.Lagoon, 42, -36, 30);
        var size = ArtworkSize.Sizes[0];
        try
        {
            await ArtworkExporter.ExportPngAsync(file, initial, size, false, CancellationToken.None);
            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.StudioFolder = System.IO.Path.Combine(folder.FullName, "Studio");
                    ArrangeWindow(window, width: 1360, height: 865);
                    fixture.ViewModel.SelectMedia(file);
                    var draft = fixture.ViewModel.ConfigurationState.Draft;
                    var open = window.LibraryPane.ExpandedStudioButton;
                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    var model = StudioModel(window);
                    Assert.Equal(initial, model.Recipe);
                    Assert.Equal(size, model.Size);
                    model.Palette = model.Palettes[(int)ArtworkPalette.Forest];
                    ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    AnswerStudioDialog(window, "Project_KeepTitle", Wpf.Ui.Controls.ContentDialogResult.Primary);
                    PumpGalleryUntil(() => window.StudioHost.Content is null);
                    Assert.True(Core.Settings.SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));

                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    AnswerStudioDialog(window, "Project_RecoverTitle", Wpf.Ui.Controls.ContentDialogResult.Primary);
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    Assert.Equal(initial with { Palette = ArtworkPalette.Forest }, StudioModel(window).Recipe);
                    Assert.Equal(size, StudioModel(window).Size);
                    Assert.True(Core.Settings.SettingsV3Comparer.DurableEquals(draft, fixture.ViewModel.ConfigurationState.Draft));
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void AspectRatioDecorator_AppliesRatioToTheDecoratedContentBox()
    {
        StaTest.Run(
            () =>
            {
                var frame = new Border
                {
                    Padding = new Thickness(8),
                    BorderThickness = new Thickness(1),
                };
                var contentInset = CombinedFrameInset(frame);
                var decorator = new AspectRatioDecorator
                {
                    Ratio = 16d / 9d,
                    ContentInset = contentInset,
                    Child = frame,
                };
                var available = new Size(978, 700);

                decorator.Measure(available);
                decorator.Arrange(new Rect(new Point(), available));

                var contentWidth =
                    frame.ActualWidth - contentInset.Left - contentInset.Right;
                var contentHeight =
                    frame.ActualHeight - contentInset.Top - contentInset.Bottom;
                Assert.Equal(960, contentWidth, precision: 6);
                Assert.Equal(540, contentHeight, precision: 6);
                Assert.Equal(16d / 9d, contentWidth / contentHeight, precision: 6);
            });
    }

    [Fact]
    public void PreviewSurface_MaximizesTheRealFullscreenPreviewPane()
    {
        StaTest.Run(
            () =>
            {
                AssertPreviewSurfaceLayout(width: 2048, height: 1224);
                AssertPreviewSurfaceLayout(width: 1200, height: 760);
            });
    }

    [Fact]
    public void InspectorHistoryButtonsAndKeyboardShareOneStepPerDrag()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width: 1360, height: 865);
                var inspector = window.InspectorPane;
                var undo = inspector.UndoButton;
                var redo = inspector.RedoButton;
                var model = fixture.ViewModel;
                Assert.Same(model.UndoCommand, undo.Command);
                Assert.Same(model.RedoCommand, redo.Command);
                Assert.Equal("Ctrl+Z", AutomationProperties.GetAcceleratorKey(undo));
                Assert.Equal("Ctrl+Y", AutomationProperties.GetAcceleratorKey(redo));
                Assert.True(undo.IsVisible && redo.IsVisible);
                Assert.False(undo.IsEnabled || redo.IsEnabled);
                var baseline = model.Editor.BlurPx;
                var slider = inspector.BlurSlider;
                var thumb = Assert.Single(FindVisualDescendants<Thumb>(slider));
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                for (var n = 0; n < 12; n++)
                {
                    slider.Value = n;
                }
                thumb.RaiseEvent(new DragCompletedEventArgs(23, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                ArrangeWindow(window, width: 1360, height: 865);
                Assert.True(undo.IsEnabled);
                Assert.False(redo.IsEnabled);
                Assert.Equal(11, model.Editor.BlurPx);
                Assert.True(window.TryExecuteWorkbenchShortcut(Key.Z, ModifierKeys.Control));
                ArrangeWindow(window, width: 1360, height: 865);
                Assert.Equal(baseline, slider.Value);
                Assert.False(undo.IsEnabled);
                Assert.True(redo.IsEnabled);
                Assert.True(window.TryExecuteWorkbenchShortcut(Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
                Assert.Equal(11, model.Editor.BlurPx);
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.Z, ModifierKeys.Control));
                Assert.Equal(11, model.Editor.BlurPx);
                var studio = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                studio.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                undo.Command.Execute(null);
                Assert.True(window.TryExecuteWorkbenchShortcut(Key.Y, ModifierKeys.Control));
                Assert.Equal(11, model.Editor.BlurPx);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void InspectorRowsUsePlainLabelsWithoutDecorativeIcons()
    {
        StaTest.Run(
            () =>
            {
                var inspector = new WallpaperInspectorView();

                Assert.DoesNotContain(
                    FindVisualDescendants<Wpf.Ui.Controls.SymbolIcon>(inspector),
                    icon => icon.Symbol is not (
                        Wpf.Ui.Controls.SymbolRegular.Dismiss16 or
                        Wpf.Ui.Controls.SymbolRegular.ArrowUndo24 or
                        Wpf.Ui.Controls.SymbolRegular.ArrowRedo24));
                Assert.Empty(FindVisualDescendants<Expander>(inspector));
            });
    }

    [Theory]
    [InlineData("PanelOpacitySlider")]
    [InlineData("DarkOverlaySlider")]
    [InlineData("LightOverlaySlider")]
    public void InspectorPercentageSlidersUseOnePercentKeyboardSteps(string sliderName)
    {
        StaTest.Run(
            () =>
            {
                var inspector = new WallpaperInspectorView();
                var slider = Assert.IsType<Slider>(inspector.FindName(sliderName));

                Assert.Equal(0.01, slider.TickFrequency, precision: 6);
                Assert.Equal(0.01, slider.SmallChange, precision: 6);
                Assert.True(slider.IsSnapToTickEnabled);
            });
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(640, true)]
    [InlineData(959, true)]
    [InlineData(959.999, true)]
    [InlineData(960, false)]
    [InlineData(1200, false)]
    public void UsesStackedLayout_HonorsExact960PixelBoundary(
        double width,
        bool expected)
    {
        Assert.Equal(expected, MainWindow.UsesStackedLayout(width));
    }

    [Theory]
    [InlineData(959.999, false)]
    [InlineData(960, true)]
    [InlineData(1100, true)]
    [InlineData(1279.999, true)]
    [InlineData(1280, false)]
    [InlineData(1600, false)]
    public void UsesCompactRail_HonorsWorkbenchBoundaries(
        double width,
        bool expected)
    {
        Assert.Equal(expected, MainWindow.UsesCompactRail(width));
    }

    [Fact]
    public void WindowSizing_YieldsToAWorkAreaShorterThanTheDesignedMinimum()
    {
        var minimum = MainWindow.ResolveMinimumWindowSize(960, 500);
        var initial = MainWindow.ResolveInitialWindowSize(960, 500);

        Assert.Equal(new Size(640, 500), minimum);
        Assert.Equal(new Size(960, 500), initial);
    }

    [Theory]
    [InlineData("en-US", "Selected", "Not selected")]
    [InlineData("zh-CN", "已选择", "未选择")]
    public void Workbench_UsesExpandedCompactAndMobileModes(string language, string selected, string notSelected)
    {
        StaTest.Run(
            () =>
            {
                var initialCulture = CultureInfo.CurrentUICulture;
                var culture = CultureInfo.GetCultureInfo(language);
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider(culture));
                MainWindow? window = null;
                try
                {
                    // XAML resolves automation names via the STA's UI culture.
                    CultureInfo.CurrentUICulture = culture;
                    window = new MainWindow(
                        fixture.ViewModel,
                        fixture.Text,
                        new DiagnosticReportService())
                    {
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -10000,
                        Top = -10000,
                        ShowActivated = false,
                    };
                    window.Show();
                    window.Dispatcher.Invoke(
                        static () => { },
                        DispatcherPriority.ApplicationIdle);
                    ApplyResponsiveLayout(window, width: 1440);
                    var workbench = Assert.IsType<Grid>(
                        FindElement(window, "WorkbenchSurface"));
                    var library = Assert.IsType<WallpaperLibraryView>(
                        FindElement(window, "LibraryPane"));
                    var preview = FindElement(window, "PreviewPane");
                    var inspector = Assert.IsType<Border>(
                        FindElement(window, "InspectorHost"));
                    var mobileToolbar = FindElement(window, "MobileToolbar");
                    var footerCommandBar = Assert.IsType<Border>(
                        FindElement(window, "FooterCommandBar"));
                    var statusMessage = Assert.IsType<TextBlock>(
                        FindElement(window, "StatusMessageText"));
                    var pauseAction = Assert.IsAssignableFrom<Wpf.Ui.Controls.Button>(
                        FindElement(window, "PauseActionButton"));
                    var restoreAction = Assert.IsAssignableFrom<Wpf.Ui.Controls.Button>(
                        FindElement(window, "RestoreActionButton"));
                    var applyAction = Assert.IsAssignableFrom<Wpf.Ui.Controls.Button>(
                        FindElement(window, "ApplyActionButton"));
                    Assert.Equal(
                        new GridLength(
                            WallpaperLibraryView.ExpandedWidth + MainWindow.PaneGutter),
                        workbench.ColumnDefinitions[0].Width);
                    Assert.False(library.IsCompact);
                    Assert.Equal(Visibility.Visible, preview.Visibility);
                    Assert.Equal(Visibility.Visible, inspector.Visibility);
                    Assert.Equal(new Thickness(1), inspector.BorderThickness);
                    Assert.Equal(new CornerRadius(12), inspector.CornerRadius);
                    Assert.Equal(Visibility.Collapsed, mobileToolbar.Visibility);
                    Assert.Equal(2, Assert.IsType<Grid>(footerCommandBar.Child).RowDefinitions.Count);
                    Assert.Equal(Visibility.Visible, statusMessage.Visibility);
                    Assert.Equal(
                        Wpf.Ui.Controls.ControlAppearance.Transparent,
                        pauseAction.Appearance);
                    Assert.Equal(new Thickness(0), pauseAction.BorderThickness);
                    Assert.Equal(
                        Wpf.Ui.Controls.ControlAppearance.Secondary,
                        restoreAction.Appearance);
                    Assert.Equal(
                        Wpf.Ui.Controls.ControlAppearance.Primary,
                        applyAction.Appearance);
                    Assert.Equal(FontWeights.SemiBold, applyAction.FontWeight);
                    Assert.True(applyAction.MinHeight >= 44);

                    ApplyResponsiveLayout(window, width: 1024);
                    Assert.Equal(
                        new GridLength(
                            WallpaperLibraryView.CompactWidth + MainWindow.PaneGutter),
                        workbench.ColumnDefinitions[0].Width);
                    Assert.True(library.IsCompact);
                    Assert.Equal(Visibility.Visible, inspector.Visibility);

                    ArrangeWindow(window, width: 820, height: 700);
                    Assert.True(MainWindow.UsesStackedLayout(window.ActualWidth));
                    Assert.Equal(
                        new GridLength(0),
                        workbench.ColumnDefinitions[0].Width);
                    Assert.False(library.IsCompact);
                    Assert.Equal(Visibility.Collapsed, library.Visibility);
                    Assert.Equal(Visibility.Visible, mobileToolbar.Visibility);
                    Assert.Equal(Visibility.Visible, preview.Visibility);
                    Assert.Equal(Visibility.Collapsed, inspector.Visibility);
                    Assert.Equal(new Thickness(0), inspector.BorderThickness);
                    Assert.Equal(Visibility.Collapsed, statusMessage.Visibility);
                    var previewMode = FindElement(window, "PreviewModeButton");
                    var adjustMode = FindElement(window, "AdjustModeButton");
                    Assert.Equal(
                        fixture.Text.GetString("Section_Preview"),
                        UIElementAutomationPeer.CreatePeerForElement(previewMode)?.GetName());
                    Assert.Equal(
                        fixture.Text.GetString("Action_Adjust"),
                        UIElementAutomationPeer.CreatePeerForElement(adjustMode)?.GetName());
                    var previewModeIndicator = FindElement(
                        window,
                        "PreviewModeIndicator");
                    var adjustModeIndicator = FindElement(
                        window,
                        "AdjustModeIndicator");
                    Assert.Equal(
                        Wpf.Ui.Controls.ControlAppearance.Transparent,
                        Assert.IsAssignableFrom<Wpf.Ui.Controls.Button>(previewMode).Appearance);
                    Assert.Equal(
                        Wpf.Ui.Controls.ControlAppearance.Transparent,
                        Assert.IsAssignableFrom<Wpf.Ui.Controls.Button>(adjustMode).Appearance);
                    Assert.Equal(Visibility.Visible, previewModeIndicator.Visibility);
                    Assert.Equal(Visibility.Collapsed, adjustModeIndicator.Visibility);
                    Assert.Equal(
                        selected,
                        AutomationProperties.GetItemStatus(previewMode));
                    Assert.Equal(
                        notSelected,
                        AutomationProperties.GetItemStatus(adjustMode));

                    adjustMode.RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent));
                    ApplyResponsiveLayout(window, width: 820);
                    Assert.Equal(Visibility.Collapsed, preview.Visibility);
                    Assert.Equal(Visibility.Visible, inspector.Visibility);
                    Assert.Equal(
                        notSelected,
                        AutomationProperties.GetItemStatus(previewMode));
                    Assert.Equal(
                        selected,
                        AutomationProperties.GetItemStatus(adjustMode));
                    Assert.Equal(Visibility.Collapsed, previewModeIndicator.Visibility);
                    Assert.Equal(Visibility.Visible, adjustModeIndicator.Visibility);

                    FindElement(window, "LibraryDrawerButton").RaiseEvent(
                        new RoutedEventArgs(Button.ClickEvent));
                    ApplyResponsiveLayout(window, width: 820);
                    Assert.Equal(Visibility.Visible, library.Visibility);
                    Assert.Equal(
                        Visibility.Visible,
                        FindElement(window, "LibraryScrim").Visibility);

                    var escape = new KeyEventArgs(
                        Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(window)!,
                        Environment.TickCount,
                        Key.Escape)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    };
                    window.RaiseEvent(escape);
                    ApplyResponsiveLayout(window, width: 820);
                    Assert.True(escape.Handled);
                    Assert.Equal(Visibility.Collapsed, library.Visibility);
                    Assert.Equal(
                        Visibility.Collapsed,
                        FindElement(window, "LibraryScrim").Visibility);
                }
                finally
                {
                    CultureInfo.CurrentUICulture = initialCulture;
                    if (window is null)
                    {
                        fixture.ViewModel.Dispose();
                    }
                    else
                    {
                        window.CloseForShutdown();
                    }
                }
            });
    }

    [Theory]
    [InlineData("zh-CN", 640, 520)]
    [InlineData("en-US", 980, 620)]
    [InlineData("zh-CN", 1360, 865)]
    public void SaveUsesTheExistingFooterAndOnlyTargetsTheActiveWorkbench(
        string language, double width, double height)
    {
        StaTest.Run(() =>
        {
            var original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var model = fixture.ViewModel;
                var save = window.SaveActionButton;
                Assert.Equal(fixture.Text.GetString("Workspace_Official"), model.WorkspaceStatusText);
                Assert.False(window.LibraryPane.RecentsSection.IsVisible);
                Assert.True(save.IsVisible);
                Assert.False(save.IsEnabled);
                Assert.False(window.PauseActionButton.IsVisible);
                Assert.Equal(fixture.Text.GetString("Action_Save"), AutomationProperties.GetName(save));
                Assert.Equal("Ctrl+S", AutomationProperties.GetAcceleratorKey(save));
                model.Editor.BlurPx = 4;
                ArrangeWindow(window, width, height);
                Assert.True(save.IsEnabled);
                Assert.Same(model.SaveDraftCommand, save.Command);
                Assert.True(GetBounds(save, window).Right < GetBounds(window.RestoreActionButton, window).Left);
                Assert.True(GetBounds(window.ApplyActionButton, window).Right <= width);
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.None));
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.Control));
                var studio = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                studio.BackButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.DialogHost.Content = new Grid();
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.Control));
                window.DialogHost.Content = null;
                Assert.True(model.IsDraftDirty);
                Assert.True(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.Control));
                ArrangeWindow(window, width, height);
                Assert.False(save.IsEnabled);
                Assert.False(model.IsDraftDirty);
                Assert.Equal(4, model.SavedDesired.ResolveProfile(Core.Settings.SemanticRegion.Global).BlurPx);
                Assert.False(model.IsActive);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData("zh-CN", 640, 520)]
    [InlineData("en-US", 640, 520)]
    [InlineData("en-US", 980, 620)]
    public void PlaybackControlsTrackThePresentedPageAndLeaveTheDraftAlone(
        string language, double width, double height)
    {
        StaTest.Run(() =>
        {
            var original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreatePageLayoutFixture(out var changePage);
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var model = fixture.ViewModel;
                var playback = TrayController.CreatePlaybackItem(model);
                Assert.Equal(Visibility.Collapsed, playback.Visibility);

                changePage(Core.Settings.SemanticRegion.Home);
                model.Editor.BlurPx = 5;
                ArrangeWindow(window, width, height);
                Assert.True(window.PauseActionButton.IsVisible);
                Assert.True(window.SaveActionButton.IsEnabled);
                Assert.True(playback.IsEnabled);
                Assert.Equal(Visibility.Visible, playback.Visibility);
                Assert.Equal(fixture.Text.GetString("Action_PauseVideo"), playback.Header);
                Assert.Same(model.TogglePauseCommand, playback.Command);
                Assert.True(GetBounds(window.PauseActionButton, window).Left >= 0);
                Assert.True(GetBounds(window.ApplyActionButton, window).Right <= width);

                playback.Command.Execute(null);
                ArrangeWindow(window, width, height);
                Assert.True(model.IsPaused);
                Assert.Equal(Visibility.Collapsed, window.StatusMessageText.Visibility);
                Assert.Equal(fixture.Text.GetString("Action_ResumeVideo"), playback.Header);
                Assert.Equal(playback.Header, window.PauseActionButton.Content);
                Assert.True(GetBounds(window.PauseActionButton, window).Left >= 0);
                Assert.True(GetBounds(window.ApplyActionButton, window).Right <= width);

                playback.Command.Execute(null);
                ArrangeWindow(window, width, height);
                Assert.False(model.IsPaused);
                Assert.Equal(fixture.Text.GetString("Action_PauseVideo"), playback.Header);
                changePage(Core.Settings.SemanticRegion.Conversation);
                ArrangeWindow(window, width, height);
                Assert.False(window.PauseActionButton.IsVisible);
                Assert.Equal(Visibility.Collapsed, playback.Visibility);
                Assert.False(model.TogglePauseCommand.CanExecute(null));
                Assert.True(model.IsDraftDirty);
                Assert.Equal(5, model.Editor.BlurPx);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData(640)]
    [InlineData(800)]
    public void MobileFooter_StacksStatusAboveActionsWithoutOverlap(double width)
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, width, height: 700);

                    var footer = FindElement(window, "FooterCommandBar");
                    var status = FindElement(window, "FooterStatusHost");
                    var actions = FindElement(window, "FooterActions");
                    var statusBounds = GetBounds(status, footer);
                    var actionBounds = GetBounds(actions, footer);

                    Assert.True(
                        statusBounds.Bottom <= actionBounds.Top,
                        $"Status bottom {statusBounds.Bottom:F2} overlapped " +
                        $"actions top {actionBounds.Top:F2} at {width:F0} DIP.");
                    Assert.True(actions.ActualWidth <= footer.ActualWidth);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void WallpaperEngineLibraryModalLayer_CoversTheWindowAndContainsFocus()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, width: 1200, height: 760);

                    var root = Assert.IsType<Grid>(FindElement(window, "RootLayout"));
                    var modalLayer = Assert.IsType<Grid>(
                        FindElement(window, "WallpaperEngineLibraryModalLayer"));
                    modalLayer.Visibility = Visibility.Visible;
                    window.UpdateLayout();

                    Assert.Same(root, VisualTreeHelper.GetParent(modalLayer));
                    Assert.Equal(0, Grid.GetRow(modalLayer));
                    Assert.Equal(3, Grid.GetRowSpan(modalLayer));
                    Assert.True(Panel.GetZIndex(modalLayer) > 0);
                    Assert.True(FocusManager.GetIsFocusScope(modalLayer));
                    Assert.Equal(
                        KeyboardNavigationMode.Cycle,
                        KeyboardNavigation.GetTabNavigation(modalLayer));
                    Assert.Equal(
                        KeyboardNavigationMode.Cycle,
                        KeyboardNavigation.GetControlTabNavigation(modalLayer));
                    Assert.Equal(
                        KeyboardNavigationMode.Contained,
                        KeyboardNavigation.GetDirectionalNavigation(modalLayer));
                    AssertRectEqual(
                        new Rect(root.RenderSize),
                        GetBounds(modalLayer, root));

                    AssertHitIsInsideModalLayer(root, modalLayer, new Point(8, 8));
                    AssertHitIsInsideModalLayer(
                        root,
                        modalLayer,
                        new Point(8, root.ActualHeight - 8));
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void MobilePaneSelection_RemainsBoundToDynamicThemeResources()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    var firstBrush = new SolidColorBrush(Colors.Crimson);
                    var secondBrush = new SolidColorBrush(Colors.CornflowerBlue);
                    window.Resources["ControlFillColorSecondaryBrush"] = firstBrush;
                    ArrangeWindow(window, width: 800, height: 700);
                    var previewMode = Assert.IsAssignableFrom<Control>(
                        FindElement(window, "PreviewModeButton"));
                    Assert.Same(firstBrush, previewMode.Background);

                    window.Resources["ControlFillColorSecondaryBrush"] = secondBrush;
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

                    Assert.Same(secondBrush, previewMode.Background);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void SidebarKeepsItsScrollTracksAndHonorsTheWindowsAccessibilityPreference()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture();
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, 1100, 620);
                var library = window.LibraryPane;
                var bars = FindVisualDescendants<ScrollBar>(library)
                    .Where(bar => bar.Orientation == Orientation.Vertical)
                    .ToArray();
                Assert.True(bars.Length >= 2);
                window.IsWorkbenchHighContrast = false;
                window.UpdateLayout();
                var width = library.ProfilesSection.ActualWidth;
                foreach (var bar in bars)
                {
                    var owner = Assert.IsType<ScrollViewer>(bar.TemplatedParent);
                    var idle = !owner.IsKeyboardFocusWithin && !owner.IsMouseOver && !bar.IsMouseCaptureWithin;
                    Assert.Equal(library.AutoHideScrollBars && idle ? 0d : 1d, bar.Opacity);
                }

                window.IsWorkbenchHighContrast = true;
                window.UpdateLayout();
                Assert.All(bars, bar => Assert.Equal(1d, bar.Opacity));
                Assert.Equal(width, library.ProfilesSection.ActualWidth);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void HighContrastState_UpdatesEveryStageSurfaceFromTheWindowProperty()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    window.Resources.MergedDictionaries.Add(
                        new ResourceDictionary
                        {
                            Source = new Uri(
                                "/BackdropForCodex;component/Themes/WorkbenchTheme.xaml",
                                UriKind.Relative),
                        });
                    var highContrastProperty = typeof(MainWindow).GetProperty(
                        "IsWorkbenchHighContrast");
                    Assert.NotNull(highContrastProperty);
                    highContrastProperty.SetValue(window, true);
                    window.UpdateLayout();

                    var stage = Assert.IsType<Grid>(FindElement(window, "PreviewPane"));
                    var frame = Assert.IsType<Border>(
                        FindElement(window, "CalibrationFrame"));

                    Assert.Same(SystemColors.WindowBrush, stage.Background);
                    Assert.Same(SystemColors.WindowBrush, frame.Background);
                    Assert.Same(SystemColors.WindowTextBrush, frame.BorderBrush);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void WindowButtonsExposeLocalizedActionsToScreenReaders()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                var buttons = FindVisualDescendants<Wpf.Ui.Controls.TitleBarButton>(window)
                    .Where(button => button.IsVisible)
                    .ToDictionary(button => button.ButtonType);

                CheckName(Wpf.Ui.Controls.TitleBarButtonType.Close, "Action_Close");
                CheckName(Wpf.Ui.Controls.TitleBarButtonType.Minimize, "Action_MinimizeWindow");
                CheckName(Wpf.Ui.Controls.TitleBarButtonType.Maximize, "Action_MaximizeWindow");
                var maximize = buttons[Wpf.Ui.Controls.TitleBarButtonType.Maximize];
                maximize.ButtonType = Wpf.Ui.Controls.TitleBarButtonType.Restore;
                Assert.Equal(
                    fixture.Text.GetString("Action_RestoreWindow"),
                    UIElementAutomationPeer.CreatePeerForElement(maximize)?.GetName());

                void CheckName(Wpf.Ui.Controls.TitleBarButtonType type, string key) =>
                    Assert.Equal(fixture.Text.GetString(key), UIElementAutomationPeer.CreatePeerForElement(buttons[type])?.GetName());
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void FooterStatus_UsesOnePoliteLiveRegionWithAnAutomationPeer()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    var liveRegion = Assert.IsType<StatusBar>(
                        FindElement(window, "StatusLiveRegion"));

                    Assert.Equal(
                        AutomationLiveSetting.Polite,
                        AutomationProperties.GetLiveSetting(liveRegion));
                    Assert.NotNull(
                        UIElementAutomationPeer.CreatePeerForElement(liveRegion));
                    Assert.Equal(
                        AutomationLiveSetting.Off,
                        AutomationProperties.GetLiveSetting(
                            FindElement(window, "ActiveStatusSurface")));

                    fixture.ViewModel.ShowUnexpectedError(
                        new InvalidOperationException("Simulated status failure."));
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                    Assert.Equal(
                        fixture.ViewModel.StatusTitle,
                        AutomationProperties.GetName(liveRegion));
                    Assert.Equal(
                        fixture.ViewModel.StatusMessage,
                        AutomationProperties.GetHelpText(liveRegion));

                    fixture.ViewModel.IsStatusOpen = false;
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                    Assert.Equal(
                        fixture.ViewModel.FooterStatusText,
                        AutomationProperties.GetName(liveRegion));
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void StatusAnnouncementGateDeduplicatesOneLogicalEventWithoutHidingRetries()
    {
        var gate = new StatusAnnouncementGate();

        Assert.True(gate.TryAccept(
            isStatusOpen: true,
            statusEventVersion: 4,
            "Apply failed",
            "Restore the official background."));
        Assert.False(gate.TryAccept(
            isStatusOpen: true,
            statusEventVersion: 4,
            "Apply failed",
            "Restore the official background."));
        Assert.True(gate.TryAccept(
            isStatusOpen: true,
            statusEventVersion: 5,
            "Apply failed",
            "Restore the official background."));
        Assert.True(gate.TryAccept(
            isStatusOpen: false,
            statusEventVersion: 5,
            "Ready",
            string.Empty));
        Assert.False(gate.TryAccept(
            isStatusOpen: false,
            statusEventVersion: 6,
            "Ready",
            string.Empty));
    }

    [Theory]
    [InlineData("4")]
    [InlineData("2147483648")]
    public async Task ProtectedPreferencesExplainResetRequirement(
        string schemaVersion)
    {
        var preferencesPath = Path.Combine(
            Path.GetTempPath(),
            $"backdrop-protected-preferences-ui-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(
                preferencesPath,
                $$"""
                {
                  "schemaVersion": {{schemaVersion}},
                  "futurePreference": true
                }
                """);
            using var preferencesStore = new AppPreferencesStore(preferencesPath);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(preferencesStore);
            try
            {
                await fixture.ViewModel.InitializeAsync();
                StaTest.Run(
                    () =>
                    {
                        var content = new SettingsDialogContent(
                            fixture.ViewModel,
                            fixture.Text);
                        var notice = Assert.IsType<TextBlock>(
                            content.FindName("ProtectedPreferencesNotice"));

                        Assert.Null(content.FindName("ThemeComboBox"));
                        Assert.Equal(Visibility.Visible, notice.Visibility);
                        Assert.Contains(
                            schemaVersion,
                            notice.Text,
                            StringComparison.Ordinal);
                    });
            }
            finally
            {
                fixture.ViewModel.Dispose();
            }
        }
        finally
        {
            File.Delete(preferencesPath);
        }
    }

    [Fact]
    public void OpenSettingsDialogTracksPreferencesProtectionChangesAndUnsubscribes()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                try
                {
                    var content = new SettingsDialogContent(
                        fixture.ViewModel,
                        fixture.Text);
                    var notice = Assert.IsType<TextBlock>(
                        content.FindName("ProtectedPreferencesNotice"));
                    content.RaiseEvent(
                        new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    var futureVersionProperty =
                        typeof(SettingsManagementViewModel).GetProperty(
                            nameof(SettingsManagementViewModel.FuturePreferencesVersionDisplay));
                    var protectedProperty =
                        typeof(SettingsManagementViewModel).GetProperty(
                            nameof(SettingsManagementViewModel.HasProtectedPreferences));
                    Assert.NotNull(futureVersionProperty);
                    Assert.NotNull(protectedProperty);

                    futureVersionProperty.SetValue(
                        fixture.ViewModel.Settings,
                        "2147483648");
                    protectedProperty.SetValue(fixture.ViewModel.Settings, true);

                    Assert.Equal(Visibility.Visible, notice.Visibility);
                    Assert.Contains("2147483648", notice.Text, StringComparison.Ordinal);

                    content.RaiseEvent(
                        new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                    protectedProperty.SetValue(fixture.ViewModel.Settings, false);
                    Assert.Equal(Visibility.Visible, notice.Visibility);
                }
                finally
                {
                    fixture.ViewModel.Dispose();
                }
            });
    }

    [Fact]
    public void AboutDisplaysPrereleaseLabelWithoutCommitMetadata()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture();
            try
            {
                var content = new SettingsDialogContent(fixture.ViewModel, fixture.Text);
                var version = Assert.IsType<TextBlock>(content.FindName("VersionText"));
                var product = typeof(SettingsDialogContent).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                Assert.NotNull(product);
                Assert.Equal($"v{product.InformationalVersion.Split('+')[0]}", version.Text);
            }
            finally
            {
                fixture.ViewModel.Dispose();
            }
        });
    }

    [Fact]
    public void SettingsFirstUseDoesNotClaimRiskAcknowledgementWasRevoked()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                try
                {
                    var text = new AppTextProvider(
                        CultureInfo.GetCultureInfo("zh-Hans"));
                    var content = new SettingsDialogContent(fixture.ViewModel, text);
                    var state = Assert.IsType<TextBlock>(content.FindName("RiskStateText"));

                    Assert.Equal(text.GetString("Risk_NotAcknowledged"), state.Text);
                    Assert.NotEqual(text.GetString("Risk_Revoked"), state.Text);
                }
                finally
                {
                    fixture.ViewModel.Dispose();
                }
            });
    }

    [Theory]
    [InlineData(640)]
    [InlineData(860)]
    [InlineData(980)]
    public void LongStatusTextLeavesSpaceForCancelAndRetry(double width)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture();
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, 680);
                var passive = FindElement(window, "PassiveWorkspaceStatus");
                var message = FindVisualDescendants<TextBlock>(passive).Single(
                    item => item.Text == fixture.ViewModel.FooterStatusText);
                var controls = FindVisualDescendants<Wpf.Ui.Controls.Button>(passive).ToArray();
                Assert.Equal(2, controls.Length);
                var label = new string('W', 240);
                message.SetCurrentValue(TextBlock.TextProperty, label);
                foreach (var button in controls)
                {
                    button.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Visible);
                }

                window.UpdateLayout();
                var available = FindElement(window, "StatusLiveRegion");
                var bounds = GetBounds(message, available);
                Assert.True(bounds.Right <= GetBounds(controls[0], available).Left + 1);
                Assert.True(GetBounds(controls[^1], available).Right <= available.ActualWidth + 1);
                Assert.Equal(TextTrimming.CharacterEllipsis, message.TextTrimming);
                Assert.Equal(label, message.ToolTip);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void FooterStatusLayout_ShowsOnlyTheCurrentOperationSurface()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    var passive = FindElement(window, "PassiveWorkspaceStatus");
                    var active = FindElement(window, "ActiveStatusSurface");

                    fixture.ViewModel.IsStatusOpen = true;
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.DataBind);
                    Assert.Equal(Visibility.Collapsed, passive.Visibility);
                    Assert.Equal(Visibility.Visible, active.Visibility);

                    fixture.ViewModel.IsStatusOpen = false;
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.DataBind);
                    Assert.Equal(Visibility.Visible, passive.Visibility);
                    Assert.Equal(Visibility.Collapsed, active.Visibility);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void MobileDrawerActivation_RestoresFocusToItsOpener()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture, showActivated: true);
                    ArrangeWindow(window, width: 800, height: 700);
                    var opener = Assert.IsAssignableFrom<Control>(
                        FindElement(window, "LibraryDrawerButton"));
                    var library = Assert.IsType<WallpaperLibraryView>(
                        FindElement(window, "LibraryPane"));
                    opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    Assert.Equal(Visibility.Visible, library.Visibility);

                    library.RaiseEvent(
                        new RoutedEventArgs(
                            WallpaperLibraryView.SelectedProfileChangedEvent,
                            library));
                    window.Dispatcher.Invoke(static () => { }, DispatcherPriority.Input);

                    Assert.Equal(Visibility.Collapsed, library.Visibility);
                    Assert.True(opener.IsKeyboardFocusWithin);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    [Fact]
    public void CompactRail_ExposesRecentRemoveAndClearCommands()
    {
        StaTest.Run(
            () =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture();
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture);
                    ArrangeWindow(window, width: 1200, height: 760);
                    var library = Assert.IsType<WallpaperLibraryView>(
                        FindElement(window, "LibraryPane"));
                    var recent = new RecentMediaItem(
                        new BackdropForCodex.Core.Media.MediaReference
                        {
                            MediaId = Guid.CreateVersion7(),
                            SourceKind = BackdropForCodex.Core.Media.MediaSourceKind.LocalFile,
                            SourceIdentifier = @"C:\wallpapers\recent.png",
                            LastKnownKind = BackdropForCodex.Core.Media.MediaKind.Image,
                        },
                        "recent.png",
                        true);
                    var removeCommand = new RecordingCommand();
                    var clearCommand = new RecordingCommand();
                    Assert.False(library.RecentsSection.IsVisible);
                    Assert.False(library.SourcesGroupDivider.IsVisible);
                    var recents = fixture.ViewModel.Recents;
                    recents.Add(recent);
                    ArrangeWindow(window, width: 1200, height: 760);
                    Assert.True(library.RecentsSection.IsVisible);
                    Assert.True(library.SourcesGroupDivider.IsVisible);
                    recents.Clear();
                    ArrangeWindow(window, width: 1200, height: 760);
                    Assert.False(library.RecentsSection.IsVisible);
                    Assert.False(library.SourcesGroupDivider.IsVisible);
                    recents.Add(recent);
                    library.RemoveRecentCommand = removeCommand;
                    library.ClearRecentsCommand = clearCommand;
                    window.UpdateLayout();
                    var menu = Assert.IsType<ContextMenu>(library.ContextMenu);
                    var commands = menu.Items.OfType<MenuItem>().ToArray();
                    var removeItem = Assert.Single(
                        commands,
                        item => AutomationProperties.GetAutomationId(item) ==
                            "RemoveSelectedRecentMenuItem");
                    var clearItem = Assert.Single(
                        commands,
                        item => AutomationProperties.GetAutomationId(item) ==
                            "ClearRecentsMenuItem");
                    var recentList = Assert.IsType<ListBox>(
                        FindVisualElement(library, "RecentList"));
                    var recentContainer = Assert.IsType<ListBoxItem>(
                        recentList.ItemContainerGenerator.ContainerFromItem(recent));
                    window.PrepareLibraryContextMenu(recentContainer);
                    menu.PlacementTarget = library;
                    removeItem.GetBindingExpression(MenuItem.CommandProperty)?.UpdateTarget();
                    clearItem.GetBindingExpression(MenuItem.CommandProperty)?.UpdateTarget();

                    Assert.True(library.IsCompact);
                    Assert.Same(recent, removeItem.CommandParameter);
                    Assert.Same(removeCommand, removeItem.Command);
                    Assert.Same(clearCommand, clearItem.Command);
                    removeItem.Command.Execute(removeItem.CommandParameter);
                    clearItem.Command.Execute(parameter: null);
                    Assert.Same(recent, removeCommand.LastParameter);
                    Assert.Equal(1, clearCommand.ExecutionCount);
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });
    }

    private static void AssertPreviewSurfaceLayout(
        double width,
        double height)
    {
        var fixture = MainWindowViewModelTests.CreateLayoutFixture();
        MainWindow? window = null;

        try
        {
            window = new MainWindow(
                fixture.ViewModel,
                fixture.Text,
                new DiagnosticReportService())
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
            };
            window.Resources.MergedDictionaries.Add(
                new ResourceDictionary
                {
                    Source = new Uri(
                        "/BackdropForCodex;component/Themes/WorkbenchTheme.xaml",
                        UriKind.Relative),
                });
            window.Show();
            window.Width = width;
            window.Height = height;
            window.Dispatcher.Invoke(
                static () => { },
                DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var previewPane = FindElement(window, "PreviewPane");
            var previewView = FindElement(window, "PreviewView");
            var previewHost = FindElement(previewView, "PreviewHost");
            var aspectFrame = Assert.IsType<AspectRatioDecorator>(
                FindElement(window, "PreviewAspectFrame"));
            var calibrationFrame = Assert.IsType<Border>(
                FindElement(window, "CalibrationFrame"));
            var previewCard = FindElement(previewView, "PreviewCard");
            var previewSurface =
                FindElement(previewView, "PreviewSurface");
            var hostBounds = GetBounds(previewHost, previewPane);
            var calibrationBounds = GetBounds(calibrationFrame, previewPane);
            var cardBounds = GetBounds(previewCard, previewPane);
            var surfaceBounds =
                GetBounds(previewSurface, previewPane);
            var frameInset = CombinedFrameInset(calibrationFrame);
            var dpi = VisualTreeHelper.GetDpi(window);
            Assert.Equal(new Thickness(0), calibrationFrame.Padding);
            Assert.Equal(new Thickness(1), calibrationFrame.BorderThickness);
            Assert.Equal(frameInset, aspectFrame.ContentInset);
            Assert.InRange(
                Math.Abs(
                    (calibrationBounds.Width - hostBounds.Width) -
                    (frameInset.Left + frameInset.Right)),
                0,
                (1 / dpi.DpiScaleX) + 0.000001);
            Assert.InRange(
                Math.Abs(
                    (calibrationBounds.Height - hostBounds.Height) -
                    (frameInset.Top + frameInset.Bottom)),
                0,
                (1 / dpi.DpiScaleY) + 0.000001);
            Assert.True(
                calibrationBounds.Width >= previewPane.ActualWidth * 0.9,
                $"Calibration frame width {calibrationBounds.Width:F2} used too little " +
                $"of PreviewPane width {previewPane.ActualWidth:F2}.");
            var expectedScale = Math.Min(
                hostBounds.Width /
                WallpaperPreviewView.PreviewDesignWidth,
                hostBounds.Height /
                WallpaperPreviewView.PreviewDesignHeight);
            Assert.Equal(
                WallpaperPreviewView.PreviewDesignWidth *
                expectedScale,
                surfaceBounds.Width,
                precision: 6);
            Assert.Equal(
                WallpaperPreviewView.PreviewDesignHeight *
                expectedScale,
                surfaceBounds.Height,
                precision: 6);
            var hostAspect =
                hostBounds.Width / hostBounds.Height;
            if (hostAspect >= 16d / 9d)
            {
                Assert.True(
                    surfaceBounds.Height >=
                    hostBounds.Height * 0.99,
                    $"PreviewSurface height " +
                    $"{surfaceBounds.Height:F2} left excessive " +
                    $"vertical space in a {hostAspect:F3}:1 host.");
            }
            else
            {
                Assert.True(
                    surfaceBounds.Width >=
                    hostBounds.Width * 0.99,
                    $"PreviewSurface width " +
                    $"{surfaceBounds.Width:F2} left excessive " +
                    $"horizontal space in a {hostAspect:F3}:1 host.");
            }
            Assert.True(
                surfaceBounds.Width >=
                previewPane.ActualWidth * 0.7,
                $"Visible PreviewSurface width " +
                $"{surfaceBounds.Width:F2} used only " +
                $"{surfaceBounds.Width / previewPane.ActualWidth:P1} " +
                $"of PreviewPane width " +
                $"{previewPane.ActualWidth:F2}.");
            Assert.Equal(
                16d / 9d,
                surfaceBounds.Width / surfaceBounds.Height,
                precision: 6);
            AssertRectEqual(cardBounds, surfaceBounds);
            AssertVisuallyCentered(
                hostBounds,
                surfaceBounds,
                expectedScale,
                dpi,
                previewHost.UseLayoutRounding);
        }
        finally
        {
            if (window is null)
            {
                fixture.ViewModel.Dispose();
            }
            else
            {
                window.CloseForShutdown();
            }
        }
    }

    private static void ArrangeWindow(
        MainWindow window,
        double width,
        double height)
    {
        window.Width = width;
        window.Height = height;
        window.Dispatcher.Invoke(
            static () => { },
            DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void ApplyResponsiveLayout(MainWindow window, double width)
    {
        window.UpdateResponsiveLayout(width);
        window.Dispatcher.Invoke(
            static () => { },
            DispatcherPriority.DataBind);
        window.UpdateLayout();
    }

    private static Thickness CombinedFrameInset(Border frame) =>
        new(
            frame.Padding.Left + frame.BorderThickness.Left,
            frame.Padding.Top + frame.BorderThickness.Top,
            frame.Padding.Right + frame.BorderThickness.Right,
            frame.Padding.Bottom + frame.BorderThickness.Bottom);

    private static MainWindow CreateWindow(
        (MainWindowViewModel ViewModel, IAppTextProvider Text) fixture,
        bool showActivated = false,
        string? stableImportPath = null,
        ReleaseHighlights? highlights = null,
        bool skipStartupHighlights = false)
    {
        var window = new MainWindow(
            fixture.ViewModel,
            fixture.Text,
            new DiagnosticReportService())
        {
            StableImportPath = stableImportPath,
            Highlights = highlights,
            SkipStartupHighlights = skipStartupHighlights,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000,
            ShowActivated = showActivated,
        };
        window.Show();
        window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        return window;
    }

    private static void CloseWindow(
        MainWindow? window,
        (MainWindowViewModel ViewModel, IAppTextProvider Text) fixture)
    {
        if (window is null)
        {
            fixture.ViewModel.Dispose();
        }
        else
        {
            window.CloseForShutdown();
        }
    }

    private static void AssertVisuallyCentered(
        Rect hostBounds,
        Rect surfaceBounds,
        double scale,
        DpiScale dpi,
        bool useLayoutRounding)
    {
        // FluentWindow enables layout rounding. Viewbox placement can therefore
        // round once in logical canvas units and once again in device pixels.
        // A centered surface may move by at most half of each unit.
        const double floatingPointTolerance = 0.000001;
        var horizontalOffset = Math.Abs(
            (surfaceBounds.Left + (surfaceBounds.Width / 2)) -
            (hostBounds.Left + (hostBounds.Width / 2)));
        var verticalOffset = Math.Abs(
            (surfaceBounds.Top + (surfaceBounds.Height / 2)) -
            (hostBounds.Top + (hostBounds.Height / 2)));
        var logicalRoundingAllowance = useLayoutRounding ? scale / 2 : 0;
        var horizontalTolerance = floatingPointTolerance;
        var verticalTolerance = floatingPointTolerance;
        if (useLayoutRounding)
        {
            horizontalTolerance +=
                logicalRoundingAllowance + (0.5 / dpi.DpiScaleX);
            verticalTolerance +=
                logicalRoundingAllowance + (0.5 / dpi.DpiScaleY);
        }

        Assert.True(
            horizontalOffset <= horizontalTolerance,
            $"PreviewSurface horizontal center offset " +
            $"{horizontalOffset:F6} exceeded layout-rounding tolerance " +
            $"{horizontalTolerance:F6}.");
        Assert.True(
            verticalOffset <= verticalTolerance,
            $"PreviewSurface vertical center offset " +
            $"{verticalOffset:F6} exceeded layout-rounding tolerance " +
            $"{verticalTolerance:F6}.");
    }

    private static FrameworkElement FindElement(
        FrameworkElement root,
        string name) =>
        Assert.IsAssignableFrom<FrameworkElement>(root.FindName(name));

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

    private static FrameworkElement? FindVisualElement(
        DependencyObject root,
        string name)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element && element.Name == name)
            {
                return element;
            }

            if (FindVisualElement(child, name) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static Rect GetBounds(
        FrameworkElement element,
        Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(
            new Rect(element.RenderSize));

    private static void AssertHitIsInsideModalLayer(
        UIElement root,
        DependencyObject modalLayer,
        Point point)
    {
        var hit = Assert.IsAssignableFrom<DependencyObject>(
            root.InputHitTest(point));
        for (var current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, modalLayer))
            {
                return;
            }
        }

        Assert.Fail($"Hit at {point} escaped the Wallpaper Engine modal layer.");
    }

    private static void AssertRectEqual(Rect expected, Rect actual)
    {
        Assert.Equal(expected.X, actual.X, precision: 6);
        Assert.Equal(expected.Y, actual.Y, precision: 6);
        Assert.Equal(expected.Width, actual.Width, precision: 6);
        Assert.Equal(expected.Height, actual.Height, precision: 6);
    }

    private sealed class RecordingCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public int ExecutionCount { get; private set; }

        public object? LastParameter { get; private set; }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            ExecutionCount++;
            LastParameter = parameter;
        }

        public void RaiseCanExecuteChanged() =>
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
