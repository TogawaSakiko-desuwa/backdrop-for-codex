using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Settings;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void ResetForgetsVisibleMediaStateAndDropsThePreviousGalleryLocation()
    {
        StaTest.Run(() =>
        {
            var folder = Directory.CreateTempSubdirectory("Backdrop-reset-session-");
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                var file = Path.Combine(folder.FullName, "gallery.png");
                File.WriteAllBytes(file, Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                window = CreateWindow(fixture);
                window.StudioFolder = Path.Combine(folder.FullName, "Studio");
                ArrangeWindow(window, 1360, 865);
                var load = window.OpenLocalPathsAsync([folder.FullName]);
                PumpGalleryUntil(() => load.IsCompleted);
                var gallery = Assert.IsType<LocalGalleryView>(window.GalleryHost.Content);
                gallery.PreviewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => gallery.LargeImage.Source is not null);
                var generation = MediaThumbnailInvalidationHub.ObserveSource(file);
                Assert.True(gallery.CloseLargePreview());
                gallery.BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(window.HasGallerySources);
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var studio = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                studio.VaryButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1, Assert.IsType<WallpaperStudioViewModel>(studio.DataContext).Recipe.Variation);
                studio.BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                window.PreviewTools.LightButton.IsChecked = true;
                var last = Assert.IsType<System.Windows.Controls.MenuItem>(
                    window.PreviewTools.AspectButton.ContextMenu.Items[6]);
                last.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Assert.Equal("9:16", window.PreviewTools.AspectLabel.Text);

                window.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var settings = Assert.IsType<SettingsDialogContent>(dialog.Content);
                settings.ResetButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog next && next != dialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                Assert.True(window.HasGallerySources);
                dialog.Hide(ContentDialogResult.Primary);
                dialog = null;
                PumpGalleryUntil(() => fixture.ViewModel.StatusTitle == fixture.Text.GetString("Status_ResetCompleteTitle"));

                Assert.False(window.HasGallerySources);
                Assert.True(File.Exists(file));
                Assert.True(MediaThumbnailInvalidationHub.ObserveSource(file) > generation);
                Assert.Equal("16:9", window.PreviewTools.AspectLabel.Text);
                Assert.False(window.PreviewView.IsLightPreview);
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var fresh = Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);
                Assert.Equal(0, Assert.IsType<WallpaperStudioViewModel>(fresh.DataContext).Recipe.Variation);
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
                folder.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void StableImportRequiresConfirmationAndSupportsUndoInAShortWindow()
    {
        StaTest.Run(() =>
        {
            var folder = Directory.CreateTempSubdirectory("Backdrop-stable-import-");
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                var path = Path.Combine(folder.FullName, "settings.json");
                var initial = SettingsV3.CreateDefault();
                var source = initial with
                {
                    Profiles = [initial.Profiles[0] with { BlurPx = 23 }],
                    AcceptedCdpRisk = true,
                };
                var bytes = new SettingsDocumentCodec(null).SerializeVersion3(source.CreateSnapshot());
                File.WriteAllBytes(path, bytes);
                window = CreateWindow(fixture, stableImportPath: path);
                ArrangeWindow(window, 640, 520);
                var previousBlur = fixture.ViewModel.Editor.BlurPx;
                window.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var settings = Assert.IsType<SettingsDialogContent>(dialog.Content);
                ArrangeWindow(window, 640, 520);
                Assert.True(settings.ImportProfilesButton.IsVisible);
                Assert.True(GetBounds(settings.ProfileBackupLabel, settings).Right <
                    GetBounds(settings.ImportProfilesButton, settings).Left);
                Assert.True(GetBounds(settings.ImportProfilesButton, settings).Right <
                    GetBounds(settings.BackupProfilesButton, settings).Left);
                Assert.True(settings.ImportProfilesButton.IsEnabled);
                Assert.True(fixture.ViewModel.CanUseProfileBackup);
                settings.ImportProfilesButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog next && next != dialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                Assert.Equal(fixture.Text.GetString("ProfileBackup_Load"), dialog.PrimaryButtonText);
                Assert.Equal(previousBlur, fixture.ViewModel.Editor.BlurPx);
                dialog.Hide(ContentDialogResult.Primary);
                dialog = null;
                PumpGalleryUntil(() => fixture.ViewModel.Editor.BlurPx == 23);
                Assert.False(fixture.ViewModel.Editor.AcceptedCdpRisk);
                fixture.ViewModel.UndoCommand.Execute(null);
                Assert.Equal(previousBlur, fixture.ViewModel.Editor.BlurPx);
                Assert.False(fixture.ViewModel.IsDraftDirty);
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
                folder.Delete(recursive: true);
            }
        });
    }

    [Theory]
    [InlineData(640, 520, false)]
    [InlineData(640, 520, true)]
    [InlineData(980, 620, true)]
    public void SettingsDialogKeepsActionsVisibleAndDetailsOptional(int width, int height, bool accepted)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider(),
                initial: BackdropForCodex.Core.Settings.SettingsV3.CreateDefault() with { AcceptedCdpRisk = accepted });
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                window = CreateWindow(fixture);
                ArrangeWindow(window, width, height);
                window.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var settings = Assert.IsType<SettingsDialogContent>(dialog.Content);
                ArrangeWindow(window, width, height);
                Assert.False(settings.PrivacyExpander.IsExpanded);
                Assert.False(settings.LicensesExpander.IsExpanded);
                Assert.Equal(accepted, settings.RevokeRiskButton.IsVisible);
                Assert.True(settings.ResetButton.IsVisible);
                Assert.All(FindVisualDescendants<ScrollViewer>(dialog).Where(view => view.IsVisible),
                    view => Assert.InRange(view.ScrollableHeight, 0, 1));
                Assert.True(settings.DiagnosticExportButton.IsVisible);
                Assert.True(settings.BackupProfilesButton.IsVisible);
                Assert.False(settings.ImportProfilesButton.IsVisible);
                Assert.True(settings.RestoreProfilesButton.IsEnabled);
                Assert.True(GetBounds(settings.ProfileBackupLabel, settings).Right <
                    GetBounds(settings.BackupProfilesButton, settings).Left);
                Assert.True(GetBounds(settings.BackupProfilesButton, settings).Right <
                    GetBounds(settings.RestoreProfilesButton, settings).Left);
                var resetBounds = GetBounds(settings.ResetButton, dialog);
                var exportBounds = GetBounds(settings.DiagnosticExportButton, dialog);
                Assert.True(exportBounds.Right < resetBounds.Left);
                Assert.True(resetBounds.Right < dialog.ActualWidth);
                Assert.True(resetBounds.Bottom < dialog.ActualHeight);
                Assert.True(settings.RiskStateText.IsVisible);
                Assert.True(GetBounds(settings.RiskLabel, settings).Right < GetBounds(settings.RiskStateText, settings).Left);
                var originalWidth = settings.ActualWidth;
                settings.PrivacyExpander.IsExpanded = true;
                ArrangeWindow(window, width, height);
                Assert.True(Assert.IsType<System.Windows.Controls.TextBlock>(settings.PrivacyExpander.Content).IsVisible);
                Assert.Equal(originalWidth, settings.ActualWidth);
                settings.PrivacyExpander.IsExpanded = false;
                settings.LicensesExpander.IsExpanded = true;
                ArrangeWindow(window, width, height);
                Assert.True(Assert.IsType<StackPanel>(settings.LicensesExpander.Content).IsVisible);
                Assert.Equal(originalWidth, settings.ActualWidth);
                Assert.Equal(accepted, fixture.ViewModel.Editor.AcceptedCdpRisk);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
            }
        });
    }
}
