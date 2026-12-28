using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool MoveProfilesToFront(IReadOnlySet<Guid> selection)
    {
        var draft = _wallpaper.Workspace.Draft;
        if (!CanEditProfiles(draft, selection) ||
            draft.Profiles.Take(selection.Count).All(item => selection.Contains(item.ProfileId)))
        {
            return false;
        }

        // Partition in the saved order, even when the library is filtered.
        var profiles = draft.Profiles.OrderByDescending(item => selection.Contains(item.ProfileId)).ToArray();
        _wallpaper.ReplaceDraft(draft with { Profiles = profiles });
        Settings.RefreshWorkspace();
        return true;
    }

    internal IReadOnlyList<ReadabilityPreset> GetProfileLooks()
    {
        if (Editor.CurrentPreset is not null)
        {
            return Editor.Presets;
        }

        var current = new ReadabilityPreset(
            _text.GetString("ProfileLibrary_Current"),
            Editor.SharedGlass.Opacity,
            Editor.SharedGlass.BlurPx,
            Editor.EffectiveDarkOverlay,
            Editor.EffectiveLightOverlay,
            Editor.Appearance);
        return [current, .. Editor.Presets];
    }

    internal bool ApplyProfileLook(IReadOnlySet<Guid> selection, ReadabilityPreset look)
    {
        var draft = _wallpaper.Workspace.Draft;
        if (!CanEditProfiles(draft, selection) || !GetProfileLooks().Contains(look))
        {
            return false;
        }

        var profiles = draft.Profiles.Select(profile => selection.Contains(profile.ProfileId)
            ? profile with
            {
                PanelOpacity = look.PanelOpacity,
                BlurPx = look.BlurPx,
                DarkOverlay = look.DarkOverlay,
                LightOverlay = look.LightOverlay,
                Appearance = look.Appearance,
            }
            : profile).ToArray();

        if (draft.Profiles.SequenceEqual(profiles))
        {
            return false;
        }

        RestoreDraft(draft with { Profiles = profiles });
        return true;
    }

    internal async Task<bool> RemoveProfilesAsync(IReadOnlySet<Guid> selection)
    {
        var draft = _wallpaper.Workspace.Draft;
        var removed = selection.ToHashSet();
        if (DeleteProfilePromptAsync is null || !CanEditProfiles(draft, removed) ||
            removed.Count == draft.Profiles.Count)
        {
            return false;
        }

        var remaining = draft.Profiles.Where(item => !removed.Contains(item.ProfileId)).ToArray();
        var needsDirectMedia = draft.RegionBindings.Any(pair =>
            pair.Key is SemanticRegion.Home or SemanticRegion.Conversation && removed.Contains(pair.Value));
        var replacement = needsDirectMedia
            ? remaining.FirstOrDefault(item => RegionWallpaperPlan.CanBind(draft, item)) ?? remaining[0]
            : remaining[0];
        var first = ProfileCards.First(card => removed.Contains(card.ProfileId));
        var fallback = ProfileCards.First(card => card.ProfileId == replacement.ProfileId);
        var request = new ProfileDeleteRequestedEventArgs(
            first.ProfileId, first.DisplayName, fallback.ProfileId, fallback.DisplayName)
        {
            Count = removed.Count,
            ReassignsRegions = draft.RegionBindings.Values.Any(removed.Contains),
        };

        if (!await DeleteProfilePromptAsync(request).ConfigureAwait(true) ||
            _isDisposed || !CanEditDraft ||
            !SettingsV3Comparer.DurableEquals(draft, _wallpaper.Workspace.Draft) ||
            !remaining.Any(item => item.ProfileId == request.ReplacementProfileId))
        {
            return false;
        }

        var bindings = draft.RegionBindings.ToDictionary(
            pair => pair.Key,
            pair => removed.Contains(pair.Value) ? request.ReplacementProfileId : pair.Value);
        // Retain the catalog, including media used by recents and unassigned sources.
        // Replacing the whole draft makes any number of deletions one undoable edit.
        RestoreDraft(draft with { Profiles = remaining, RegionBindings = bindings });
        return true;
    }

    private bool CanEditProfiles(SettingsV3 draft, IReadOnlySet<Guid> selection) =>
        !_isDisposed && CanEditDraft && selection.Count > 0 &&
        draft.Profiles.Count(item => selection.Contains(item.ProfileId)) == selection.Count;
}
