using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(640, 520)]
    [InlineData(980, 620)]
    [InlineData(1360, 865)]
    public void ProfileLibraryFiltersPromotesAndEditsWithoutLeavingTheGrid(int width, int height)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var owner = fixture.ViewModel;
            var root = Directory.CreateTempSubdirectory("Backdrop-profiles-");
            MainWindow? window = null;
            try
            {
                var bytes = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                for (var index = 1; index <= 90; index++)
                {
                    File.WriteAllBytes(Path.Combine(root.FullName, $"Sky {index:D2}.png"), bytes);
                }

                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                var frame = GetBounds(window.CalibrationFrame, window);
                var section = window.LibraryPane.ProfilesSection;
                Assert.False(section.OpenLibraryButton.IsVisible);
                var entries = LocalMediaCatalog.Discover([root.FullName]).Entries.OrderBy(entry => entry.Name).ToArray();
                var read = owner.UseGalleryAsync(entries, createProfiles: true, default);
                PumpGalleryUntil(() => read.IsCompleted);
                Assert.True(read.IsCompletedSuccessfully);
                var custom = width == 640;
                if (custom)
                {
                    owner.Editor.PanelOpacity = .72;
                }

                ArrangeWindow(window, width, height);
                if (window.LibraryDrawerButton.IsVisible)
                {
                    Click(window.LibraryDrawerButton);
                    ArrangeWindow(window, width, height);
                }

                var button = section.IsCompact ? section.CompactLibraryButton : section.OpenLibraryButton;
                Assert.True(button.IsVisible);
                Assert.NotEmpty(AutomationProperties.GetName(button));
                Click(button);
                ArrangeWindow(window, width, height);
                var view = Assert.IsType<ProfileLibraryView>(window.GalleryHost.Content);
                var profiles = Assert.IsType<ProfileLibraryViewModel>(view.DataContext);
                var list = view.ProfileList;
                Assert.False(window.WorkbenchSurface.IsVisible);
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.S, ModifierKeys.Control));
                Assert.False(window.TryExecuteWorkbenchShortcut(Key.Z, ModifierKeys.Control));
                Assert.True(window.OpenLocalPathsAsync([entries[10].Path]).IsCompletedSuccessfully);
                Assert.Equal(91, list.Items.Count);
                Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
                Assert.InRange(FindVisualDescendants<MediaThumbnail>(list).Count(), 2, 44);
                Assert.True(GetBounds(view.MissingFilter, view).Right < GetBounds(view.UndoButton, view).Left);
                var buttonBounds = GetBounds(view.UseButton, view);
                Assert.True(buttonBounds.Right <= view.ActualWidth,
                    $"Use={buttonBounds} in {view.ActualWidth} x {view.ActualHeight}. Grid={GetBounds(list, view)}");
                Assert.Equal("Sky 01", profiles.Current?.Name);
                var original = owner.ConfigurationState.Draft;
                Click(view.SelectButton);
                Assert.False(view.UseButton.IsVisible);
                Assert.False(view.DeleteButton.IsEnabled);
                profiles.Query = "Sky 05";
                Click(view.SelectAllButton);
                profiles.Query = "Sky 08";
                Click(view.SelectAllButton);
                profiles.Query = string.Empty;
                Assert.Equal(2, list.SelectedItems.Count);
                Assert.True(SettingsV3Comparer.DurableEquals(original, owner.ConfigurationState.Draft));
                Assert.True(view.FrontButton.IsEnabled);
                Click(view.FrontButton);
                ArrangeWindow(window, width, height);
                Assert.Equal(["Sky 05", "Sky 08"], owner.ProfileCards.Take(2).Select(card => card.Name));
                Assert.Equal(2, list.SelectedItems.Count);
                Assert.False(view.FrontButton.IsEnabled);
                Assert.Equal("Sky 01", owner.SelectedProfileCard?.Name);

                Assert.Equal(
                    fixture.Text.GetString("ProfileLibrary_Look"),
                    UIElementAutomationPeer.CreatePeerForElement(view.LookButton)?.GetName());
                Click(view.LookButton);
                ArrangeWindow(window, width, height);
                Assert.True(view.LookStrip.IsVisible);
                var escape = new KeyEventArgs(
                    Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                window.RaiseEvent(escape);
                Assert.True(escape.Handled);
                Assert.False(view.LookStrip.IsVisible);
                Assert.Same(view, window.GalleryHost.Content);
                Click(view.LookButton);
                ArrangeWindow(window, width, height);
                var choices = FindVisualDescendants<Button>(view.LookStrip).ToArray();
                Assert.Equal(custom ? 7 : 6, choices.Length);
                Assert.True(GetBounds(choices[0], view).Right < GetBounds(choices[1], view).Left);
                if (custom)
                {
                    Click(choices[0]);
                    ArrangeWindow(window, width, height);
                    Assert.Equal(2, list.SelectedItems.Count);
                    Assert.All(owner.ConfigurationState.Draft.Profiles.Take(2),
                        item => Assert.Equal(.72, item.PanelOpacity));
                    Click(view.LookButton);
                    ArrangeWindow(window, width, height);
                    choices = FindVisualDescendants<Button>(view.LookStrip).ToArray();
                    Assert.Equal(7, choices.Length);
                }

                Click(choices[custom ? 4 : 3]);
                Assert.False(view.LookStrip.IsVisible);
                Assert.All(owner.ConfigurationState.Draft.Profiles.Take(2),
                    item => Assert.True(owner.Editor.Presets[3].Matches(item)));
                owner.DeleteProfilePromptAsync = args => Task.FromResult(args.Count == 2);
                Click(view.DeleteButton);
                PumpGalleryUntil(() => owner.ProfileCards.Count == 89);
                Assert.True(window.GalleryHost.IsVisible);
                owner.UndoCommand.Execute(null);
                PumpGalleryUntil(() => list.Items.Count == 91);
                Assert.False(profiles.Multiple);
                profiles.Query = "Sky 05";
                Assert.Single(list.Items);
                Click(view.UseButton);
                ArrangeWindow(window, width, height);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.Null(window.GalleryHost.Content);
                Assert.Equal("Sky 05", owner.SelectedProfileCard?.Name);
                Assert.Same(owner.Editor.Presets[3], owner.Editor.CurrentPreset);
                Assert.Equal(frame, GetBounds(window.CalibrationFrame, window));
            }
            finally
            {
                CloseWindow(window, fixture);
                root.Delete(recursive: true);
            }
        });

        static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
}
