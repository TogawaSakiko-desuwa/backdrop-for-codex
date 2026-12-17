using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void RelinkFolderRequiresReviewAndKeepsTheNarrowWindowUsable()
    {
        StaTest.Run(() =>
        {
            var root = Directory.CreateTempSubdirectory("Backdrop-relink-");
            var bytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            File.WriteAllBytes(Path.Combine(root.FullName, "A.png"), bytes);
            File.WriteAllBytes(Path.Combine(root.FullName, "B.png"), bytes);
            var missing = MainWindowViewModelTests.MovedFiles(LocalMediaCatalog.Discover([root.FullName]).Entries.ToArray());
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider(), initial: missing);
            var owner = fixture.ViewModel;
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, 640, 520);
                Click(window.LibraryDrawerButton);
                ArrangeWindow(window, 640, 520);
                Click(window.LibraryPane.ProfilesSection.OpenLibraryButton);
                ArrangeWindow(window, 640, 520);
                var view = Assert.IsType<ProfileLibraryView>(window.GalleryHost.Content);
                var model = Assert.IsType<ProfileLibraryViewModel>(view.DataContext);
                Assert.True(view.LocateButton.IsVisible);
                Assert.False(model.MatchFolder);
                Assert.Equal(fixture.Text.GetString("ProfileLibrary_Locate"), AutomationProperties.GetName(view.LocateButton));
                Assert.True(GetBounds(view.DeleteButton, view).Right < GetBounds(view.LocateButton, view).Left);
                Click(view.MissingFilter);
                Assert.Equal(2, view.ProfileList.Items.Count);
                Click(view.SelectButton);
                Assert.False(view.LocateButton.IsVisible);
                Click(view.SelectAllButton);
                ArrangeWindow(window, 640, 520);
                Assert.True(model.MatchFolder);
                Assert.True(view.LocateButton.IsVisible);
                Assert.Equal(fixture.Text.GetString("ProfileLibrary_MatchFolder"), AutomationProperties.GetName(view.LocateButton));
                Assert.True(GetBounds(view.DeleteButton, view).Right < GetBounds(view.LocateButton, view).Left);

                foreach (var answer in new[] { ContentDialogResult.None, ContentDialogResult.Primary })
                {
                    var repair = window.RelinkSelectionAsync(model, (folder, kind, title) =>
                        folder && kind == MediaKind.Image && title == model.LocateLabel ? root.FullName : null);
                    PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog || repair.IsCompleted);
                    var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                    Assert.True(model.Busy);
                    Assert.False(view.ProfileList.IsEnabled);
                    Assert.False(view.DeleteButton.IsEnabled);
                    Assert.False(view.UndoButton.IsEnabled);
                    Assert.False(owner.IsDraftDirty);
                    dialog.Hide(answer);
                    PumpGalleryUntil(() => repair.IsCompleted);
                    Assert.True(repair.IsCompletedSuccessfully);
                    Assert.True(view.ProfileList.IsEnabled);
                    Assert.False(model.Busy);
                    Assert.Null(model.Error);
                    Assert.Equal(answer == ContentDialogResult.Primary, owner.IsDraftDirty);
                }

                Assert.False(view.LocateButton.IsVisible);
                Assert.Equal(ProfileFilter.All, model.Filter);
                Assert.DoesNotContain(owner.ProfileCards, card => card.IsMissing);
                Assert.True(view.UndoButton.IsEnabled);
                Assert.Same(owner.UndoCommand, view.UndoButton.Command);
                view.UndoButton.Command.Execute(null);
                PumpGalleryUntil(() => model.CanRelink);
                Assert.False(owner.IsDraftDirty);
                Assert.True(view.LocateButton.IsVisible);
                Assert.Equal(2, owner.ProfileCards.Count(card => card.IsMissing));

                var closed = window.RelinkSelectionAsync(model, (_, _, _) =>
                {
                    window.RaiseEvent(new KeyEventArgs(
                        Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    });
                    return root.FullName;
                });
                PumpGalleryUntil(() => closed.IsCompleted);
                Assert.True(closed.IsCompletedSuccessfully);
                Assert.Null(window.GalleryHost.Content);
                Assert.True(window.WorkbenchSurface.IsVisible);
                Assert.False(owner.IsDraftDirty);
            }
            finally
            {
                (window?.DialogHost.Content as ContentDialog)?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
                root.Delete(recursive: true);
            }
        });

        static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    [Theory]
    [InlineData(1360, false)]
    [InlineData(1024, true)]
    public void RelinkEntryIsAvailableForASingleMissingLocalProfile(int width, bool compact)
    {
        StaTest.Run(() =>
        {
            var absent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.png");
            var draft = MainWindowViewModelTests.MovedFiles(
                new LocalMediaEntry(absent, "missing.png", MediaKind.Image, DateTime.UnixEpoch));
            var only = draft with { Profiles = [draft.Profiles[1]] };
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(initial: only);
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, 700);
                ApplyResponsiveLayout(window, width);
                var section = window.LibraryPane.ProfilesSection;
                Assert.Equal(compact, section.IsCompact);
                Assert.True(Assert.Single(fixture.ViewModel.ProfileCards).CanRelink);
                var button = compact ? section.CompactLibraryButton : section.OpenLibraryButton;
                Assert.True(button.IsVisible);
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                ArrangeWindow(window, width, 700);
                var library = Assert.IsType<ProfileLibraryView>(window.GalleryHost.Content);
                Assert.True(library.LocateButton.IsVisible);
                Assert.True(library.LocateButton.IsEnabled);
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }
}
