using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ReleaseHighlightsRespectFirstInstallUpgradeAndHiddenLaunch(bool existing, bool enhancedLaunch)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = AppStoragePaths.Resolve(root.FullName, "1.7.0");
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Settings)!);
            if (existing)
            {
                File.WriteAllText(paths.Settings, "untouched");
            }

            var highlights = new ReleaseHighlights(paths);
            Assert.Equal(existing, highlights.IsUpgrade);
            Assert.False(highlights.HasSeen);
            StaTest.Run(() =>
            {
                var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
                MainWindow? window = null;
                try
                {
                    window = CreateWindow(fixture, highlights: highlights, skipStartupHighlights: enhancedLaunch);
                    if (existing && !enhancedLaunch)
                    {
                        StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                        var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                        Assert.IsType<ReleaseHighlightsView>(dialog.Content);
                        dialog.Hide(ContentDialogResult.None);
                        StaTest.PumpUntil(() => window.DialogHost.Content is null);
                        Assert.False(fixture.ViewModel.IsDraftDirty);
                    }
                    else
                    {
                        Assert.Null(window.DialogHost.Content);
                    }
                }
                finally
                {
                    CloseWindow(window, fixture);
                }
            });

            Assert.Equal(!existing || !enhancedLaunch, new ReleaseHighlights(paths).HasSeen);
            if (existing)
            {
                Assert.Equal("untouched", File.ReadAllText(paths.Settings));
            }
            else
            {
                Assert.False(File.Exists(paths.Settings));
            }

            Assert.False(File.Exists(paths.Preferences));
            Assert.False(new ReleaseHighlights(AppStoragePaths.Resolve(root.FullName, "1.7.0-rc.1")).HasSeen);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReleaseHighlightsCannotReplaceOrRepeatAMarker()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = AppStoragePaths.Resolve(root.FullName, "1.7.0");
            var first = new ReleaseHighlights(paths);
            var concurrent = new ReleaseHighlights(paths);
            Assert.True(first.TryMarkSeen());
            Assert.False(concurrent.TryMarkSeen());
            var marker = Assert.Single(root.GetFiles("*.seen", SearchOption.AllDirectories));
            Assert.Equal(0, marker.Length);
            File.WriteAllText(marker.FullName, "preserve");
            Assert.False(new ReleaseHighlights(paths).TryMarkSeen());
            Assert.Equal("preserve", File.ReadAllText(marker.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("zh-CN", "Studio_Title")]
    [InlineData("en-US", "SmartEditor_Title")]
    [InlineData("zh-CN", "Glass_Auto")]
    public void SettingsReopensHighlightsWithDirectActionsInAShortWindow(string language, string action)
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
                window.AttachUpdates(new TestUpdates());
                window.AttachSwitching(new TestSwitching());
                ArrangeWindow(window, 640, 520);
                window.SettingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog);
                var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var settings = Assert.IsType<SettingsDialogContent>(dialog.Content);
                settings.WhatsNewButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog { Content: ReleaseHighlightsView });
                dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var page = Assert.IsType<ReleaseHighlightsView>(dialog.Content);
                ArrangeWindow(window, 640, 520);
                Assert.Equal(fixture.Text.GetString("Highlights_Title"), dialog.Title);
                var entry = action switch
                {
                    "Studio_Title" => page.StudioButton,
                    "Glass_Auto" => page.ReadabilityButton,
                    _ => page.SwitchingButton,
                };
                Assert.True(entry.IsVisible && entry.IsEnabled);
                Assert.Equal(fixture.Text.GetString(action), AutomationProperties.GetName(entry));
                var bounds = GetBounds(entry, window);
                Assert.True(bounds.Left >= 0 && bounds.Right <= window.ActualWidth);
                Assert.True(bounds.Top >= 0 && bounds.Bottom <= window.ActualHeight - 96);
                var initial = fixture.ViewModel.Editor.AutomaticReadability;
                entry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                switch (action)
                {
                    case "Studio_Title":
                        StaTest.PumpUntil(() => window.StudioHost.Content is WallpaperStudioView);
                        break;
                    case "Glass_Auto":
                        StaTest.PumpUntil(() => window.DialogHost.Content is null && window.InspectorPane.IsVisible);
                        Assert.Equal(initial, fixture.ViewModel.Editor.AutomaticReadability);
                        break;
                    default:
                        StaTest.PumpUntil(() => window.DialogHost.Content is ContentDialog { Content: SwitchingDialogContent });
                        break;
                }

                Assert.False(fixture.ViewModel.IsDraftDirty);
            }
            finally
            {
                (window?.DialogHost.Content as ContentDialog)?.Hide(ContentDialogResult.None);
                CloseWindow(window, fixture);
                CultureInfo.CurrentUICulture = original;
            }
        });
    }
}
