using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Updates;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Fact]
    public void TitleBarKeepsSettingsAndSwitchingReachableAsNoticesChangeAndTheWindowResizes()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                var updates = new TestUpdates();
                window = CreateWindow(fixture);
                window.AttachUpdates(updates);
                window.AttachSwitching(new TestSwitching());
                ReadOnlySpan<int> widths = [1280, 640, 1024, 1440, 640];
                foreach (var width in widths)
                {
                    ArrangeWindow(window, width, 640);
                    AssertCaptionFits();
                    updates.SetMode(UpdateMode.Manual);
                    ArrangeWindow(window, width, 640);
                    AssertCaptionFits();
                    updates.Publish(UpdateStatus.Available);
                    ArrangeWindow(window, width, 640);
                    AssertCaptionFits();
                }

                void AssertCaptionFits()
                {
                    var minimize = FindVisualDescendants<TitleBarButton>(window)
                        .Single(button => button.ButtonType == TitleBarButtonType.Minimize);
                    var settings = GetBounds(window.SettingsButton, window);
                    Assert.True(settings.Right <= GetBounds(minimize, window).Left);
                    Assert.True(GetBounds(window.SwitchingButton, window).Right <= settings.Left);
                }
            }
            finally
            {
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-CN")]
    public void UpdatesWaitForChoiceAndKeepTheWorkbenchUndisturbed(string language)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            var original = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                var controller = new TestUpdates();
                window = CreateWindow(fixture);
                ArrangeWindow(window, 640, 520);
                Assert.False(window.UpdateNoticeButton.IsVisible);
                Assert.Null(TrayController.CreateUpdateItem(window, fixture.Text));
                window.Hide();
                window.AttachUpdates(controller);
                var trayItem = TrayController.CreateUpdateItem(window, fixture.Text);
                Assert.NotNull(trayItem);
                Assert.False(window.IsVisible);
                Assert.Null(window.DialogHost.Content);
                window.OpenWorkbench();
                ArrangeWindow(window, 640, 520);
                Assert.True(window.UpdateNoticeButton.IsVisible);
                Assert.Equal(fixture.Text.GetString("Updates_Setup"), window.UpdateNoticeButton.Content);
                window.UpdateNoticeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var page = Assert.IsType<UpdateDialogContent>(dialog.Content);
                ArrangeWindow(window, 640, 520);
                Assert.True(page.ManualMode.IsChecked);
                Assert.False(controller.HasChosenMode);
                Assert.Null(controller.LastChecked);
                Assert.False(page.LastCheckText.IsVisible);
                Assert.Equal(fixture.Text.GetString("Updates_Idle"), page.UpdateStatusText.Text);
                Assert.Contains("GitHub", page.UpdateModeLabel.Text, StringComparison.Ordinal);
                Assert.Equal(fixture.Text.GetString("Updates_Approval"), page.AutomaticMode.ToolTip);
                Assert.Equal(page.AutomaticMode.ToolTip, System.Windows.Automation.AutomationProperties.GetHelpText(page.AutomaticMode));
                Assert.True(GetBounds(page.ManualMode, dialog).Bottom <= GetBounds(page.NotifyMode, dialog).Top);
                Assert.True(GetBounds(page.NotifyMode, dialog).Bottom <= GetBounds(page.AutomaticMode, dialog).Top);
                Assert.Contains(controller.CurrentVersion.ToString(), page.VersionSummary.Text, StringComparison.Ordinal);
                Assert.All(FindVisualDescendants<ScrollViewer>(dialog).Where(view => view.IsVisible),
                    view => Assert.InRange(view.ScrollableHeight, 0, 1));
                foreach (var radio in new[] { page.AutomaticMode, page.NotifyMode, page.ManualMode })
                {
                    Assert.True(radio.ActualHeight >= 32);
                    Assert.True(GetBounds(radio, dialog).Right < dialog.ActualWidth);
                }

                page.ManualMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(controller.HasChosenMode);
                Assert.False(window.UpdateNoticeButton.IsVisible);
                Assert.Equal(fixture.Text.GetString("Updates_Title"), trayItem.Header);
                controller.Publish(UpdateStatus.Downloading);
                Assert.Equal(fixture.Text.GetString("Updates_Downloading"), trayItem.Header);
                controller.Publish(UpdateStatus.Idle);
                page.AutomaticMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateMode.Automatic, controller.Mode);
                page.NotifyMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateMode.Notify, controller.Mode);
                dialog.Hide(ContentDialogResult.None);
                dialog = null;
                StaTest.PumpUntil(() => window.DialogHost.Content is null && !page.IsLoaded);
                window.Hide();
                controller.Publish(UpdateStatus.Available);
                Assert.False(window.IsVisible);
                Assert.Equal(fixture.Text.GetString("Updates_Available"), window.UpdateNoticeButton.Content);
                Assert.Equal(fixture.Text.GetString("Updates_Idle"), page.UpdateStatusText.Text);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
            }
        });
    }

    [Fact]
    public void TrayExitCanProceedWithTheUpdateDialogOpen()
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            try
            {
                window = CreateWindow(fixture);
                var updates = new TestUpdates();
                updates.Publish(UpdateStatus.Ready);
                window.AttachUpdates(updates);
                var dialog = window.ShowUpdatesAsync();
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog { Content: UpdateDialogContent });
                var exited = false;
                var exit = window.RequestShutdownAsync(() =>
                {
                    exited = true;
                    return Task.CompletedTask;
                });
                StaTest.PumpUntil(() => exit.IsCompleted);
                Assert.True(exit.IsCompletedSuccessfully);
                Assert.True(exited);
                Assert.True(dialog.IsCompletedSuccessfully);
                Assert.Null(window.DialogHost.Content);
            }
            finally
            {
                (window?.DialogHost.Content as ContentDialog)?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
            }
        });
    }

    [Theory]
    [InlineData(1, "Updates_Available")]
    [InlineData(2, "Updates_Approval")]
    public void SettingsCanCheckAndDownloadAnUpdateWithoutLeavingTheDialog(int latestMajor, string statusKey)
    {
        StaTest.Run(() =>
        {
            var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
            MainWindow? window = null;
            ContentDialog? dialog = null;
            try
            {
                var controller = new TestUpdates(latestMajor);
                controller.SetMode(UpdateMode.Manual);
                window = CreateWindow(fixture);
                window.AttachUpdates(controller);
                ArrangeWindow(window, 640, 520);
                window.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var settings = Assert.IsType<SettingsDialogContent>(dialog.Content);
                ArrangeWindow(window, 640, 520);
                Assert.True(settings.UpdateSettingsButton.IsVisible);
                settings.UpdateSettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog { Content: UpdateDialogContent });
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var page = Assert.IsType<UpdateDialogContent>(dialog.Content);
                ArrangeWindow(window, 640, 520);
                page.UpdateActionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateStatus.Available, controller.Status);
                Assert.Contains("v1.6.1", page.VersionSummary.Text, StringComparison.Ordinal);
                Assert.Contains($"v{latestMajor}.8.0", page.VersionSummary.Text, StringComparison.Ordinal);
                Assert.True(page.LastCheckText.IsVisible);
                Assert.NotEqual(fixture.Text.GetString("Updates_Idle"), page.LastCheckText.Text);
                Assert.Equal(fixture.Text.GetString(statusKey), page.UpdateStatusText.Text);
                Assert.True(page.RefreshOfferButton.IsVisible);
                page.RefreshOfferButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(2, controller.CheckCount);
                Assert.Equal(fixture.Text.GetString("Updates_Download"), page.UpdateActionButton.Content);
                page.UpdateActionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateStatus.Downloading, controller.Status);
                Assert.False(page.RefreshOfferButton.IsVisible);
                Assert.True(page.UpdateActionButton.IsEnabled);
                Assert.Equal(fixture.Text.GetString("Updates_CancelDownload"), page.UpdateActionButton.Content);
                page.UpdateActionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateStatus.Available, controller.Status);
                page.UpdateActionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateStatus.Downloading, controller.Status);
                controller.Publish(UpdateStatus.Ready);
                Assert.True(page.UpdateActionButton.IsVisible);
                Assert.True(page.UpdateActionButton.IsEnabled);
                Assert.Equal(fixture.Text.GetString("Updates_Cancel"), page.UpdateActionButton.Content);
                Assert.Equal(fixture.Text.GetString("Updates_ReadyHint"), page.UpdateStatusText.Text);
                page.UpdateActionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(UpdateStatus.Available, controller.Status);
                Assert.Equal(fixture.Text.GetString("Updates_Download"), page.UpdateActionButton.Content);
                controller.Publish(UpdateStatus.InstallFailed);
                Assert.Equal(fixture.Text.GetString("Updates_InstallFailedHint"), page.UpdateStatusText.Text);
                Assert.Equal(fixture.Text.GetString("Updates_InstallFailed"), window.UpdateNoticeButton.Content);
                Assert.False(page.UpdateActionButton.IsEnabled);
                Assert.True(page.ReleaseNotesButton.IsEnabled);
                controller.Publish(UpdateStatus.RolledBack);
                Assert.Equal(fixture.Text.GetString("Updates_RollbackHint"), page.UpdateStatusText.Text);
                Assert.True(page.UpdateActionButton.IsEnabled);
                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                dialog?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
            }
        });
    }

    private sealed class TestUpdates(int latestMajor = 2) : IUpdateController
    {
        public event EventHandler? Changed;
        public UpdateMode Mode { get; private set; }
        public bool HasChosenMode { get; private set; }
        public UpdateStatus Status { get; private set; }
        public bool IsReady => Status == UpdateStatus.Ready;
        internal int CheckCount { get; private set; }
        public Version CurrentVersion { get; } = new(1, 6, 1);
        public Version? LatestVersion { get; private set; }
        public DateTimeOffset? LastChecked { get; private set; }

        public void SetMode(UpdateMode mode)
        {
            Mode = mode;
            HasChosenMode = true;
            Publish(Status);
        }

        public void Publish(UpdateStatus status)
        {
            Status = status;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task CheckAsync()
        {
            CheckCount++;
            LastChecked = DateTimeOffset.UtcNow;
            LatestVersion = new Version(latestMajor, 8, 0);
            Publish(UpdateStatus.Available);
            return Task.CompletedTask;
        }

        public Task DownloadAsync()
        {
            Publish(UpdateStatus.Downloading);
            return Task.CompletedTask;
        }

        public void CancelPending() => Publish(UpdateStatus.Available);
    }
}
