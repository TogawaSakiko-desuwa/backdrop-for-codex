using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowViewModelTests
{
    [Fact]
    public async Task ProfileLibrarySearchRemembersHiddenMarksAndPreviewsNeverSelectAProfileForTheUser()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var model = new ProfileLibraryViewModel(editor, new AppTextProvider());
        Assert.Equal(5, model.VisibleEntries.Count);
        Assert.Equal("Sunrise", model.Current?.Name);
        Assert.NotEmpty(model.Current!.Badge);
        model.Query = " SUNSET 2 ";
        Assert.Equal("Sunrise", Assert.Single(model.VisibleEntries).Name);
        model.Multiple = true;
        model.SelectVisible();
        model.Query = string.Empty;
        model.Filter = ProfileFilter.Video;
        Assert.Empty(model.VisibleSelection);
        model.SelectVisible();
        Assert.Equal(2, model.Selection.Count);
        Assert.False(model.CanUse);
        Assert.True(model.CanRemove);
        Assert.True(model.CanPromote);
        model.Filter = ProfileFilter.All;
        Assert.Equal(2, model.VisibleSelection.Count());
        model.SelectVisible();
        Assert.False(model.CanRemove);
        Assert.False(model.CanPromote);
        model.ClearSelection();
        Assert.Empty(model.Selection);
        model.Multiple = false;
        model.Filter = ProfileFilter.Video;
        Assert.Equal("Morning video", model.Current?.Name);
        Assert.False(editor.IsDraftDirty);
        Assert.True(model.UseCurrent());
        Assert.Equal(original.Profiles[1].ProfileId, editor.SelectedProfileCard?.ProfileId);
        Assert.True(editor.IsDraftDirty);
        editor.UndoCommand.Execute(null);
        model.Refresh();
        Assert.False(editor.IsDraftDirty);
        Assert.Equal(original.Profiles[3].ProfileId, editor.SelectedProfileCard?.ProfileId);
    }

    [Fact]
    public async Task ProfileLibraryPromotesWithoutChangingTheCurrentProfileOrPageAssignments()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        using var preferences = new FakeAppPreferencesStore();
        var preview = new ReferenceOnlyPreviewService();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: preview);
        await editor.InitializeAsync();
        var before = preview.ProbeCount;
        var keep = editor.SelectedProfileCard;
        var ids = original.Profiles.Select(profile => profile.ProfileId).ToArray();
        var chosen = new HashSet<Guid> { ids[3], ids[1] };
        Assert.True(editor.MoveProfilesToFront(chosen));
        var draft = wallpaper.Workspace.Draft;
        Assert.Equal([ids[1], ids[3], ids[0], ids[2], ids[4]], draft.Profiles.Select(p => p.ProfileId));
        Assert.Equal(original.RegionBindings, draft.RegionBindings);
        Assert.Same(keep, editor.SelectedProfileCard);
        Assert.Equal(before, preview.ProbeCount);
        Assert.True(SettingsV3Comparer.DurableEquals(original, editor.SavedDesired));
        Assert.False(editor.MoveProfilesToFront(chosen));
        Assert.False(editor.MoveProfilesToFront(new HashSet<Guid> { ids[2], Guid.CreateVersion7() }));
        editor.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(original, wallpaper.Workspace.Draft));
        Assert.False(editor.UndoCommand.CanExecute(null));
        editor.RedoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(draft, wallpaper.Workspace.Draft));
        await editor.SaveDraftCommand.ExecuteAsync(null);
        Assert.True(SettingsV3Comparer.DurableEquals(draft, editor.SavedDesired));
        Assert.False(editor.IsDraftDirty);
    }

    [Fact]
    public async Task ProfileLibraryBatchLookRetainsEveryOtherProfileValueAndUndoesInOneStep()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        wallpaper.SeedActive(original);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var selected = new HashSet<Guid> { original.Profiles[1].ProfileId, original.Profiles[3].ProfileId };
        var look = editor.Editor.Presets[^1];
        Assert.False(editor.ApplyProfileLook(selected, look with { BlurPx = 90 }));
        Assert.True(editor.ApplyProfileLook(selected, look));
        Assert.False(editor.ApplyProfileLook(selected, look));
        var updated = wallpaper.Workspace.Draft;
        for (var index = 0; index < original.Profiles.Count; index++)
        {
            var profile = original.Profiles[index];
            var expected = !selected.Contains(profile.ProfileId) ? profile : profile with
            {
                BlurPx = look.BlurPx,
                DarkOverlay = look.DarkOverlay,
                PanelOpacity = look.PanelOpacity,
                LightOverlay = look.LightOverlay,
                Appearance = look.Appearance,
            };
            Assert.Equal(expected, updated.Profiles[index]);
        }

        Assert.Equal(look, editor.Editor.CurrentPreset);
        Assert.Equal(original.RegionBindings, updated.RegionBindings);
        Assert.True(SettingsV3Comparer.DurableEquals(original, editor.ActiveSnapshot));
        Assert.True(SettingsV3Comparer.DurableEquals(original, editor.SavedDesired));
        editor.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(original, wallpaper.Workspace.Draft));
        Assert.False(editor.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task ProfileLibraryCopiesTheLatestCustomLookWithoutCopyingCropOrMedia()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        using var preferences = new FakeAppPreferencesStore();
        using var model = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await model.InitializeAsync();
        model.Editor.PanelOpacity = .73;
        model.Editor.BlurPx = 17;
        model.Editor.DarkOverlay = .58;
        var stale = model.GetProfileLooks()[0];
        model.Editor.LightOverlay = .46;
        var before = wallpaper.Workspace.Draft;
        var target = before.Profiles[2];
        var selection = new HashSet<Guid> { target.ProfileId };
        Assert.False(model.ApplyProfileLook(selection, stale));
        var choices = model.GetProfileLooks();
        Assert.Equal(7, choices.Count);
        Assert.True(model.ApplyProfileLook(selection, choices[0]));
        Assert.Equal(target with
        {
            PanelOpacity = .73,
            BlurPx = 17,
            DarkOverlay = .58,
            LightOverlay = .46,
        }, wallpaper.Workspace.Draft.Profiles[2]);
        model.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(before, wallpaper.Workspace.Draft));
    }

    [Fact]
    public async Task ProfileLibraryBatchRemovalRequiresConfirmationAndPreservesSurvivingLinks()
    {
        var original = CreateLibrarySettings();
        var wallpaper = new FakeWallpaperApplicationService(original);
        using var preferences = new FakeAppPreferencesStore();
        using var editor = CreateViewModel(wallpaper, preferences, previewMedia: new ReferenceOnlyPreviewService());
        await editor.InitializeAsync();
        var remove = new HashSet<Guid> { original.Profiles[1].ProfileId, original.Profiles[4].ProfileId };
        var prompts = 0;
        editor.DeleteProfilePromptAsync = request =>
        {
            prompts++;
            Assert.Equal(2, request.Count);
            Assert.True(request.ReassignsRegions);
            Assert.Equal(original.Profiles[0].ProfileId, request.ReplacementProfileId);
            return Task.FromResult(prompts == 2);
        };

        Assert.False(await editor.RemoveProfilesAsync(original.Profiles.Select(item => item.ProfileId).ToHashSet()));
        Assert.False(await editor.RemoveProfilesAsync(new HashSet<Guid> { Guid.CreateVersion7() }));
        Assert.Equal(0, prompts);
        Assert.False(await editor.RemoveProfilesAsync(remove));
        Assert.False(editor.IsDraftDirty);
        Assert.True(await editor.RemoveProfilesAsync(remove));
        var draft = wallpaper.Workspace.Draft;
        Assert.Equal(3, draft.Profiles.Count);
        Assert.Equal(original.Profiles[3], draft.ResolveProfile(SemanticRegion.Global));
        Assert.Equal(original.Profiles[0], draft.ResolveProfile(SemanticRegion.Home));
        Assert.Equal(original.Profiles[2], draft.ResolveProfile(SemanticRegion.Conversation));
        Assert.Equal(original.MediaCatalog, draft.MediaCatalog);
        Assert.Equal(original.RecentMediaIds, draft.RecentMediaIds);
        Assert.Equal(original.Profiles[3].ProfileId, editor.SelectedProfileCard?.ProfileId);
        editor.UndoCommand.Execute(null);
        Assert.True(SettingsV3Comparer.DurableEquals(original, wallpaper.Workspace.Draft));
        Assert.False(editor.UndoCommand.CanExecute(null));

        editor.DeleteProfilePromptAsync = _ =>
        {
            editor.SetFocus(0.37, 0.43);
            return Task.FromResult(true);
        };
        Assert.False(await editor.RemoveProfilesAsync(remove));
        Assert.Equal(5, editor.ProfileCards.Count);
        Assert.Equal(0.37, editor.Editor.FocusX);
    }

    private static SettingsV3 CreateLibrarySettings()
    {
        var baseline = CreatePageSettings();
        var local = Enumerable.Range(1, 3).Select(index => new MediaReference
        {
            SourceKind = MediaSourceKind.LocalFile,
            SourceIdentifier = $@"C:\Backdrop-test\Sunset {index}.png",
            LastKnownKind = MediaKind.Image,
            MediaId = Guid.CreateVersion7(),
        }).ToArray();
        var gallery = LocalMediaProfileImport.Append(baseline, local);
        var profiles = gallery.Profiles.ToArray();
        profiles[3] = profiles[3] with { Name = "Sunrise", FocusX = 0.81, Volume = 0.23, SoundEnabled = true };
        return (gallery with
        {
            Profiles = profiles,
            RegionBindings = new Dictionary<SemanticRegion, Guid>(gallery.RegionBindings)
            {
                [SemanticRegion.Global] = profiles[3].ProfileId,
                [SemanticRegion.Conversation] = profiles[2].ProfileId,
            },
            RecentMediaIds = [local[2].MediaId],
        }).CreateSnapshot();
    }
}
