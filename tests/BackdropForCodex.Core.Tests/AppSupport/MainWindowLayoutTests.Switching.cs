using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Wpf.Ui.Controls;
using Xunit;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void SmartSwitchingEditsOnlyLocalRulesAndHandlesSmallWindows(string language)
    {
        StaTest.Run(() =>
        {
            var original = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                var controller = new TestSwitching();
                window = CreateWindow(fixture);
                window.AttachUpdates(new TestUpdates());
                window.AttachSwitching(controller);
                ArrangeWindow(window, 1280, 800);
                Assert.True(window.SwitchingLabel.IsVisible);
                ArrangeWindow(window, 640, 520);
                Assert.False(window.SwitchingLabel.IsVisible);
                Assert.True(window.SwitchingButton.IsVisible);
                Assert.True(GetBounds(window.SwitchingButton, window).Right <= GetBounds(window.SettingsButton, window).Left);
                Assert.True(GetBounds(window.UpdateNoticeButton, window).Right <= GetBounds(window.SwitchingButton, window).Left);

                var page = OpenRules();
                Assert.True(page.PlaylistMode.IsChecked);
                Assert.Equal(SwitchingMode.Off, controller.Rules.Mode);
                Assert.Equal(fixture.Text.GetString("SmartEditor_SelectAll"), dialog!.PrimaryButtonText);
                page.Queue.SelectedItems.Add(page.Queue.Items[0]);
                Assert.Equal(fixture.Text.GetString("SmartEditor_ChooseOne"), page.SelectionLabel.Text);
                dialog.Hide(ContentDialogResult.Primary);
                Assert.Equal(3, page.Queue.SelectedItems.Count);
                page.Queue.SelectedItems.Remove(page.Queue.Items[2]);
                Assert.True(dialog.IsPrimaryButtonEnabled);
                Assert.Equal(2, page.Queue.SelectedItems.Count);
                ClickSwitchingButton(page.Reorder);
                Assert.False(page.MoveUp.IsEnabled);
                ClickSwitchingButton(page.MoveDown);
                Assert.True(page.MoveUp.IsEnabled);
                ClickSwitchingButton(page.MoveUp);
                ClickSwitchingButton(page.Reorder);
                page.Queue.SelectedItems.Remove(page.Queue.Items[0]);
                Assert.Single(page.Queue.SelectedItems);
                page.Queue.SelectedItems.Add(page.Queue.Items[0]);
                page.Interval.Text = "1441";
                dialog.Hide(ContentDialogResult.Primary);
                Assert.Equal(fixture.Text.GetString("SmartEditor_BadInterval"), page.ErrorText.Text);
                Assert.Equal(SwitchingMode.Off, controller.Rules.Mode);
                page.Interval.Text = "8";
                page.Shuffle.IsChecked = true;
                SaveRules();
                Assert.True(controller.Rules.Shuffle);
                Assert.Equal(8, controller.Rules.IntervalMinutes);
                Assert.Equal([controller.Profiles[1].ProfileId, controller.Profiles[0].ProfileId], controller.Rules.Playlist);

                page = OpenRules();
                Assert.True(page.PlaylistPanel.IsVisible);
                Assert.True(page.Shuffle.IsChecked);
                Assert.Equal("8", page.Interval.Text);
                Assert.Equal(2, page.Queue.SelectedItems.Count);
                Assert.True(GetBounds(page.Queue, dialog!).Right <= dialog!.ActualWidth);
                Assert.True(GetBounds(page.Interval, dialog).Bottom < dialog.ActualHeight - 54);
                page.ThemeMode.IsChecked = true;
                Assert.Equal(0, page.LightProfile.SelectedIndex);
                Assert.Equal(1, page.DarkProfile.SelectedIndex);
                page.DarkProfile.SelectedIndex = -1;
                dialog.Hide(ContentDialogResult.Primary);
                Assert.Equal(fixture.Text.GetString("SmartEditor_Both"), page.ErrorText.Text);
                page.DarkProfile.SelectedIndex = 1;
                SaveRules();
                Assert.Equal(SwitchingMode.Theme, controller.Rules.Mode);
                Assert.Equal(controller.Profiles[0].ProfileId, controller.Rules.LightProfileId);
                Assert.Equal(controller.Profiles[1].ProfileId, controller.Rules.DarkProfileId);

                page = OpenRules();
                Assert.True(page.ThemePanel.IsVisible);
                Assert.Equal(1, page.DarkProfile.SelectedIndex);
                page.PlaylistMode.IsChecked = true;
                dialog!.Hide(ContentDialogResult.None);
                StaTest.PumpUntil(() => window.DialogHost.Content is null);
                Assert.Equal(SwitchingMode.Theme, controller.Rules.Mode);
                Assert.False(fixture.ViewModel.IsDraftDirty);
                page = OpenRules();
                dialog!.Hide(ContentDialogResult.Secondary);
                StaTest.PumpUntil(() => window.DialogHost.Content is null);
                Assert.Equal(SwitchingMode.Off, controller.Rules.Mode);
                Assert.Equal(2, controller.Rules.Playlist.Length);

                SwitchingDialogContent OpenRules()
                {
                    ClickSwitchingButton(window.SwitchingButton);
                    StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                    dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                    ArrangeWindow(window, 640, 520);
                    return Assert.IsType<SwitchingDialogContent>(dialog.Content);
                }

                void SaveRules()
                {
                    dialog!.Hide(ContentDialogResult.Primary);
                    StaTest.PumpUntil(() => window.DialogHost.Content is null);
                    dialog = null;
                }
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
                CultureInfo.CurrentUICulture = original;
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SmartSwitchingSetsAnEligibleGlobalOnlyOnSaveWhenNeeded(bool project, bool independentPage)
    {
        StaTest.Run(() =>
        {
            var initial = MainWindowViewModelTests.CreateSettings(
                recentMedia: [("day.png", MediaKind.Image), ("night.png", MediaKind.Image)]);
            var scene = new MediaReference
            {
                MediaId = Guid.CreateVersion7(),
                SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
                SourceIdentifier = "67890",
                LastKnownContentKind = WallpaperContentKind.Scene,
            };
            var global = initial.Profiles[0] with { MediaId = project ? scene.MediaId : null };
            var day = WallpaperProfile.CreateDefault("Day") with { MediaId = initial.MediaCatalog[0].MediaId };
            var night = WallpaperProfile.CreateDefault("Night") with { MediaId = initial.MediaCatalog[1].MediaId };
            initial = (initial with
            {
                MediaCatalog = project ? [.. initial.MediaCatalog, scene] : initial.MediaCatalog,
                Profiles = [global, day, night],
                RegionSwitchingEnabled = independentPage,
                RegionBindings = new Dictionary<SemanticRegion, Guid>
                {
                    [SemanticRegion.Global] = global.ProfileId,
                    [SemanticRegion.Home] = day.ProfileId,
                },
            }).CreateSnapshot();
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider(), initial: initial);
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                var controller = new TestSwitching { Profiles = SwitchingController.Choices(initial) };
                window.AttachSwitching(controller);
                CompleteDialog(save: false);
                CompleteDialog(save: true);

                void CompleteDialog(bool save)
                {
                    var finished = window.ShowSwitchingAsync(() => []);
                    StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                    var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                    var editor = Assert.IsType<SwitchingDialogContent>(dialog.Content);
                    editor.Queue.SelectedItems.Add(editor.Queue.Items[1]);
                    editor.Queue.SelectedItems.Add(editor.Queue.Items[0]);
                    Assert.Equal(fixture.Text.GetString(independentPage ? "SmartEditor_SavePlaylist" : "SmartEditor_SaveGlobal"),
                        dialog.PrimaryButtonText);
                    dialog.Hide(save ? ContentDialogResult.Primary : ContentDialogResult.None);
                    StaTest.PumpUntil(() => finished.IsCompleted);
                    Assert.True(finished.IsCompletedSuccessfully);
                    var settings = fixture.ViewModel.SavedDesired;
                    Assert.Equal(save && !independentPage ? night : global, settings.ResolveProfile(SemanticRegion.Global));
                    Assert.Equal(day, settings.ResolveProfile(SemanticRegion.Home));
                    Assert.Equal(global, settings.Profiles[0]);
                    Assert.False(fixture.ViewModel.IsDraftDirty);
                    Assert.False(fixture.ViewModel.IsActive);
                    Assert.Equal(save ? SwitchingMode.Playlist : SwitchingMode.Off, controller.Rules.Mode);
                }
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void SmartSwitchingChoosesLocalFilesInPlaceAndCommitsOnlyWhenRequested()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            var folder = Directory.CreateTempSubdirectory("Backdrop-switching-dialog-");
            MainWindow? window = null;
            try
            {
                var first = Path.Combine(folder.FullName, "Day.png");
                var second = Path.Combine(folder.FullName, "Night.png");
                var extra = Path.Combine(folder.FullName, "NotSelected.png");
                var pixel = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
                File.WriteAllBytes(first, pixel);
                File.WriteAllBytes(second, pixel);
                File.WriteAllBytes(extra, pixel);
                window = CreateWindow(fixture);
                var rules = new TestSwitching { Profiles = [] };
                window.AttachSwitching(rules);
                ChooseAndClose(save: false);
                ChooseAndClose(save: true);
                var saved = fixture.ViewModel.SavedDesired;
                Assert.Equal(saved.Profiles.Skip(2).Select(p => p.ProfileId), rules.Rules.Playlist);
                Assert.Equal(rules.Rules.Playlist[0], saved.RegionBindings[SemanticRegion.Global]);

                void ChooseAndClose(bool save)
                {
                    var finished = window.ShowSwitchingAsync(() => [extra, first, second]);
                    StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                    var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                    var content = Assert.IsType<SwitchingDialogContent>(dialog.Content);
                    Assert.True(content.NeedsFiles);
                    dialog.Hide(ContentDialogResult.Primary);
                    StaTest.PumpUntil(() => content.IsEnabled && content.Queue.SelectedItems.Count == 3);
                    content.Queue.SelectedItems.Remove(content.Queue.Items[0]);
                    Assert.Equal(fixture.Text.GetString("SmartEditor_SaveGlobal"), dialog.PrimaryButtonText);
                    Assert.Empty(fixture.ViewModel.SavedDesired.MediaCatalog);
                    Assert.False(fixture.ViewModel.IsDraftDirty);
                    Assert.Equal(SwitchingMode.Off, rules.Rules.Mode);
                    dialog.Hide(save ? ContentDialogResult.Primary : ContentDialogResult.None);
                    StaTest.PumpUntil(() => finished.IsCompleted);
                    Assert.True(finished.IsCompletedSuccessfully);
                    Assert.Equal(save ? 3 : 0, fixture.ViewModel.SavedDesired.MediaCatalog.Count);
                    Assert.Equal(save ? SwitchingMode.Playlist : SwitchingMode.Off, rules.Rules.Mode);
                    Assert.False(fixture.ViewModel.IsActive);
                }

            }
            finally
            {
                CloseWindow(window, fixture);
                DeleteGalleryFixture(folder);
            }
        });
    }

    [Fact]
    public void SmartSwitchingValidatesTimesAndSavesDailyEntriesChronologically()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                var controller = new TestSwitching();
                window = CreateWindow(fixture);
                window.AttachSwitching(controller);
                ClickSwitchingButton(window.SwitchingButton);
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var page = Assert.IsType<SwitchingDialogContent>(dialog.Content);
                page.ScheduleMode.IsChecked = true;
                Assert.Equal(2, page.TimeRows.Items.Count);
                ClickSwitchingButton(page.AddTime);
                ArrangeWindow(window, 640, 520);
                var remove = FindVisualDescendants<Button>(page.TimeRows).First();
                ClickSwitchingButton(remove);
                ArrangeWindow(window, 640, 520);
                var inputs = FindVisualDescendants<TextBox>(page.TimeRows).Where(input => input.IsVisible).ToArray();
                var profiles = FindVisualDescendants<ComboBox>(page.TimeRows).ToArray();
                Assert.Equal(2, inputs.Length);
                Assert.Equal(2, profiles.Length);
                profiles[0].SelectedIndex = 1;
                profiles[1].SelectedIndex = 0;
                inputs[0].Text = "23:59";
                inputs[1].Text = "24:00";
                Assert.False(page.TrySave());
                inputs[1].Text = "23:59";
                Assert.False(page.TrySave());
                Assert.Equal(fixture.Text.GetString("SmartEditor_BadTime"), page.ErrorText.Text);
                inputs[1].Text = "00:00";
                Assert.True(page.TrySave());
                Assert.Equal(SwitchingMode.Schedule, controller.Rules.Mode);
                Assert.Equal(
                    [new ScheduleEntry(0, controller.Profiles[0].ProfileId), new ScheduleEntry(1439, controller.Profiles[1].ProfileId)],
                    controller.Rules.Schedule);
                for (var i = 0; i < 22; i++)
                {
                    ClickSwitchingButton(page.AddTime);
                }

                Assert.False(page.AddTime.IsEnabled);
                Assert.Equal(24, page.TimeRows.Items.Count);
                Assert.True(page.TrySave());
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void SmartSwitchingEmptyProfilesAndUnreadableRulesRequireExplicitUserAction()
    {
        StaTest.Run(() =>
        {
            var text = new AppTextProvider();
            var empty = new TestSwitching { Profiles = [] };
            var page = new SwitchingDialogContent(empty, SettingsV3.CreateDefault(), text);
            page.ScheduleMode.IsChecked = true;
            Assert.Equal(Visibility.Visible, page.EmptyPanel.Visibility);
            Assert.True(page.NeedsFiles);
            Assert.Equal(text.GetString("SmartEditor_Choose"), page.ActionLabel);
            Assert.False(page.TrySave());
            empty.FailSave = true;
            Assert.False(page.TrySave(disable: true));
            Assert.Equal(text.GetString("SmartEditor_SaveFailed"), page.ErrorText.Text);
            empty.FailSave = false;
            Assert.True(page.TrySave(disable: true));

            var protectedRules = new TestSwitching { NeedsReset = true };
            var recovery = new SwitchingDialogContent(protectedRules, SettingsV3.CreateDefault(), text);
            Assert.True(protectedRules.NeedsReset);
            Assert.Equal(Visibility.Visible, recovery.RecoveryHint.Visibility);
            Assert.True(recovery.TrySave());
            Assert.False(protectedRules.NeedsReset);
        });
    }

    private static void ClickSwitchingButton(ButtonBase button) =>
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private sealed class TestSwitching : ISwitchingController
    {
        public SwitchingRules Rules { get; private set; } = new();
        public bool NeedsReset { get; set; }
        public bool FailSave { get; set; }
        public IReadOnlyList<SwitchingProfile> Profiles { get; init; } =
        [
            new(Guid.CreateVersion7(), new string('L', 120)),
            new(Guid.CreateVersion7(), "Moon"),
            new(Guid.CreateVersion7(), "Lake"),
        ];

        public Guid StartingProfile(SwitchingRules rules) => rules.Playlist[0];

        public void Save(SwitchingRules rules)
        {
            if (FailSave)
            {
                throw new UnauthorizedAccessException();
            }

            rules.Validate();
            Rules = rules;
        }

        public void Reset() => NeedsReset = false;
    }
}
