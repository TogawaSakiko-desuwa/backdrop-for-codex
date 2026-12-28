using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Injection;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class TransitionPreferencesTests
{
    [Fact]
    public void PickerPersistsEachSelectionAndDurationAndResetRestoresCut()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-transition-");
        var path = Path.Combine(directory.FullName, "transition.json");
        try
        {
            StaTest.Run(() =>
            {
                var published = new List<WallpaperTransition>();
                var preferences = new TransitionPreferences(path, published.Add);
                var view = new TransitionPicker(preferences, new AppTextProvider());
                Assert.False(File.Exists(path));
                Assert.Single(published);
                Assert.Equal(new WallpaperTransition(), published[0]);
                Assert.False(view.TransitionSection.IsExpanded);
                Assert.False(view.DurationSlider.IsEnabled);
                view.TransitionSection.IsExpanded = true;
                StaTest.PumpUntil(() => view.Incoming.Source is not null && view.Outgoing.Source is not null);
                var oldPreview = view.Incoming.Source;
                view.Crossfade.IsChecked = true;
                Assert.NotSame(oldPreview, view.Incoming.Source);
                Assert.True(view.DurationSlider.IsEnabled);
                view.DurationSlider.Value = 850;
                Assert.Equal(new WallpaperTransition(WallpaperTransitionMode.Crossfade, 850), published[^1]);
                view.Fade.IsChecked = true;
                var restored = new TransitionPreferences(path, published.Add);
                Assert.Equal(new WallpaperTransition(WallpaperTransitionMode.Fade, 850), restored.Current);
                view.Off.IsChecked = true;
                Assert.Equal(new WallpaperTransition(WallpaperTransitionMode.Off, 850), published[^1]);
                Assert.False(view.DurationSlider.IsEnabled);
                preferences.Reset();
                Assert.Equal(new WallpaperTransition(), published[^1]);
                Assert.False(File.Exists(path));
            });
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"rules":{"mode":0,"durationMs":450}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":3,"durationMs":450}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":1,"durationMs":0}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":1,"durationMs":1501}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":1}}""")]
    public void InvalidSettingsAreProtectedUntilExplicitReset(string json)
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-transition-");
        var path = Path.Combine(directory.FullName, "transition.json");
        try
        {
            File.WriteAllText(path, json);
            var published = new List<WallpaperTransition>();
            var preferences = new TransitionPreferences(path, published.Add);
            Assert.True(preferences.NeedsReset);
            Assert.Throws<InvalidDataException>(() => preferences.Save(new(WallpaperTransitionMode.Fade)));
            Assert.Single(published);
            Assert.Equal(new WallpaperTransition(), published[0]);
            Assert.Equal(json, File.ReadAllText(path));
            preferences.Reset();
            Assert.False(preferences.NeedsReset);
            preferences.Save(new(WallpaperTransitionMode.Crossfade));
            Assert.Equal(WallpaperTransitionMode.Crossfade, published[^1].Mode);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }
}
