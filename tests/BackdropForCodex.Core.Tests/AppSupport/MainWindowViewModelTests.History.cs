using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public async Task HistoryCoalescesDragsAndKeepsSeparateEditsAndRedoBranches()
    {
        var wallpaper = new FakeWallpaperApplicationService(CreatePageSettings(globalHasMedia: true));
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var baseline = wallpaper.Workspace.Draft;
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.False(editor.RedoCommand.CanExecute(null));

        editor.BeginEditGesture();
        for (var index = 1; index <= 100; index++)
        {
            editor.SetFocus(index / 100d, .25);
        }
        editor.EndEditGesture();
        Assert.True(editor.UndoCommand.CanExecute(null));
        Assert.Equal(1, editor.Editor.FocusX);
        Assert.Equal(.25, editor.Editor.FocusY);

        editor.BeginEditGesture();
        for (var blur = 0; blur <= 10; blur++)
        {
            editor.Editor.BlurPx = blur;
        }
        editor.EndEditGesture();
        editor.UndoCommand.Execute(null);
        Assert.Equal(Global(baseline).BlurPx, editor.Editor.BlurPx);
        Assert.Equal(1, editor.Editor.FocusX);
        editor.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(baseline, wallpaper.Workspace.Draft));
        Assert.False(editor.IsDraftDirty);
        Assert.False(editor.UndoCommand.CanExecute(null));

        editor.RedoCommand.Execute(null);
        Assert.Equal(1, editor.Editor.FocusX);
        Assert.True(editor.RedoCommand.CanExecute(null));
        editor.BeginEditGesture();
        editor.Editor.BlurPx = 5;
        editor.Editor.BlurPx = Global(baseline).BlurPx;
        editor.EndEditGesture();
        Assert.True(editor.RedoCommand.CanExecute(null));
        editor.RedoCommand.Execute(null);
        Assert.Equal(10, editor.Editor.BlurPx);
        Assert.False(editor.RedoCommand.CanExecute(null));

        editor.UndoCommand.Execute(null);
        editor.Editor.DarkOverlay = .11;
        Assert.False(editor.RedoCommand.CanExecute(null));
        Assert.Equal(0, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task HistoryRestoresDeletedProfileSelectionAndPageBindingsTogether()
    {
        var wallpaper = new FakeWallpaperApplicationService(CreatePageSettings());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var homeId = wallpaper.Workspace.Draft.RegionBindings[SemanticRegion.Home];
        var home = editor.ProfileCards.Single(card => card.ProfileId == homeId);
        editor.SelectedProfileCard = home;
        editor.RenameProfilePromptAsync = _ => Task.FromResult<string?>("Northern sky");
        await editor.RenameProfileCommand.ExecuteAsync(home);
        editor.Regions.Conversation = editor.Regions.Choices.Single(choice => choice.ProfileId == homeId);
        var beforeDelete = wallpaper.Workspace.Draft;
        editor.DeleteProfilePromptAsync = _ => Task.FromResult(true);
        await editor.DeleteProfileCommand.ExecuteAsync(editor.SelectedProfileCard);
        var afterDelete = wallpaper.Workspace.Draft;
        Assert.Single(editor.ProfileCards);

        editor.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(beforeDelete, wallpaper.Workspace.Draft));
        Assert.Equal(2, editor.ProfileCards.Count);
        Assert.Equal("Northern sky", editor.SelectedProfileCard?.Name);
        Assert.Equal(homeId, editor.SelectedProfileCard?.ProfileId);
        Assert.Equal(homeId, editor.Regions.Home?.ProfileId);
        Assert.Equal(homeId, editor.Regions.Conversation?.ProfileId);
        Assert.Equal(Global(beforeDelete).MediaId, editor.Editor.SelectedMediaReference?.MediaId);

        editor.RedoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(afterDelete, wallpaper.Workspace.Draft));
        Assert.Single(editor.ProfileCards);
        editor.UndoCommand.Execute(null);
        editor.UndoCommand.Execute(null);
        Assert.Null(editor.Regions.Conversation?.ProfileId);
        editor.UndoCommand.Execute(null);
        Assert.Equal("Morning video", editor.SelectedProfileCard?.Name);
        editor.UndoCommand.Execute(null);
        Assert.Equal(Global(wallpaper.Workspace.SavedDesired).ProfileId, editor.SelectedProfileCard?.ProfileId);
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task HistoryNeverChangesConsentRecentsSavedSettingsOrTheRunningWallpaper()
    {
        var initial = CreateSettings(
            selectedMediaPath: @"C:\work\video.mp4",
            selectedMediaKind: MediaKind.Video,
            acceptedCdpRisk: true,
            recentMedia: [(@"C:\work\video.mp4", MediaKind.Video)]);
        var wallpaper = new FakeWallpaperApplicationService(initial);
        wallpaper.SeedActive(initial);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var active = editor.ActiveSnapshot;
        editor.Editor.BlurPx = 3;
        await editor.SaveDraftCommand.ExecuteAsync(null);
        await editor.RevokeRiskAsync();
        await editor.ClearRecentsAsync();
        var saved = editor.SavedDesired;
        var saves = wallpaper.SaveCallCount;

        editor.UndoCommand.Execute(null);
        Assert.True(editor.IsDraftDirty);
        Assert.Equal(Global(initial).BlurPx, editor.Editor.BlurPx);
        Assert.False(editor.Editor.AcceptedCdpRisk);
        Assert.False(wallpaper.Workspace.Draft.AcceptedCdpRisk);
        Assert.Empty(wallpaper.Workspace.Draft.RecentMediaIds);
        Assert.Empty(editor.Recents);
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.True(SettingsV3Comparer.DurableEquals(saved, editor.SavedDesired));
        Assert.True(SettingsV3Comparer.DurableEquals(active, editor.ActiveSnapshot));

        editor.RedoCommand.Execute(null);
        Assert.False(editor.IsDraftDirty);
        Assert.False(editor.Editor.AcceptedCdpRisk);
        Assert.Empty(editor.Recents);
        Assert.Equal(3, editor.Editor.BlurPx);
        Assert.Equal(saves, wallpaper.SaveCallCount);
        Assert.Equal(0, wallpaper.ApplyCallCount);
    }

    [Fact]
    public async Task HistoryTreatsAReadabilityPresetAsOneEditWithoutReplacingTheMediaOrCrop()
    {
        var wallpaper = new FakeWallpaperApplicationService(CreatePageSettings(globalHasMedia: true));
        using var preferences = new FakeAppPreferencesStore();
        using var model = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await model.InitializeAsync();
        var editor = model.Editor;
        Assert.Equal(4, editor.Presets.Count);
        Assert.Equal(editor.Presets[1], editor.CurrentPreset);
        model.SetFocus(.29, .61);
        var before = wallpaper.Workspace.Draft;
        var notifications = 0;
        editor.DraftChanged += (_, _) => notifications++;
        var preset = editor.Presets[^1];
        editor.ApplyPreset(preset);
        editor.ApplyPreset(preset);
        Assert.Equal(1, notifications);
        Assert.Same(preset, editor.CurrentPreset);
        Assert.Equal(preset.Name, editor.PresetLabel);
        Assert.Equal(preset.BlurPx, editor.BlurPx);
        Assert.Equal(preset.DarkOverlay, editor.DarkOverlay);
        Assert.Equal(preset.LightOverlay, editor.LightOverlay);
        Assert.Equal(preset.PanelOpacity, editor.PanelOpacity);
        Assert.Equal(.29, editor.FocusX);
        Assert.Equal(.61, editor.FocusY);
        Assert.Equal(Global(before).MediaId, Global(wallpaper.Workspace.Draft).MediaId);
        Assert.True(editor.AcceptedCdpRisk);

        model.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(before, wallpaper.Workspace.Draft));
        Assert.Same(editor.Presets[1], editor.CurrentPreset);
        model.RedoCommand.Execute(null);
        Assert.Same(preset, editor.CurrentPreset);
        editor.BlurPx = 9;
        Assert.Null(editor.CurrentPreset);
        Assert.Equal("Custom", editor.PresetLabel);
        model.UndoCommand.Execute(null);
        await model.SaveDraftCommand.ExecuteAsync(null);
        Assert.False(model.IsDraftDirty);
        var reopened = new WallpaperEditorViewModel(new FallbackTextProvider(), new ReferenceOnlyPreviewService());
        reopened.ApplySettings(model.SavedDesired);
        Assert.Equal(preset.Name, reopened.CurrentPreset?.Name);
        reopened.SetEditingEnabled(false);
        reopened.ApplyPreset(reopened.Presets[0]);
        Assert.Equal(preset.Name, reopened.CurrentPreset?.Name);
    }

    [Fact]
    public async Task HistoryIsBoundedAndResetLeavesNoWayBackToOldSettings()
    {
        var wallpaper = new FakeWallpaperApplicationService(SettingsV3.CreateDefault());
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences);
        await editor.InitializeAsync();
        for (var i = 0; i < 250; i++)
        {
            editor.Editor.BlurPx = i % 10;
        }

        var undoCount = 0;
        while (editor.UndoCommand.CanExecute(null) && undoCount < 251)
        {
            editor.UndoCommand.Execute(null);
            undoCount++;
        }

        Assert.Equal(WallpaperDraftHistory.Capacity, undoCount);
        editor.RedoCommand.Execute(null);
        Assert.True(editor.UndoCommand.CanExecute(null));
        Assert.True(editor.RedoCommand.CanExecute(null));
        await editor.ResetEverythingAsync();
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.False(editor.RedoCommand.CanExecute(null));
        Assert.False(editor.IsDraftDirty);
    }
}
