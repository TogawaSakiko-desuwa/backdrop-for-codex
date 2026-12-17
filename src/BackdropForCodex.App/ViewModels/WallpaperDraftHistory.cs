using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

/// <summary>
/// In-memory undo for the editor. Hold the workspace's immutable snapshots, never media
/// buffers or leases. Navigation copies only editable values onto the current settings.
/// </summary>
internal sealed class WallpaperDraftHistory
{
    internal const int Capacity = 50;

    private readonly List<SettingsV3> _past = [];
    private readonly List<SettingsV3> _future = [];
    private SettingsV3? _draft;
    private SettingsV3? _saved;
    private SettingsV3? _gestureStart;
    private bool _navigating;

    public bool CanUndo => _past.Count != 0;

    public bool CanRedo => _future.Count != 0;

    public void Reset(WallpaperWorkspaceState workspace)
    {
        _past.Clear();
        _future.Clear();
        _draft = workspace.Draft;
        _saved = workspace.SavedDesired;
        _gestureStart = null;
    }

    public void Observe(WallpaperWorkspaceState workspace)
    {
        if (_draft is null)
        {
            return;
        }

        var previous = _draft;
        var savedChanged = !ReferenceEquals(_saved, workspace.SavedDesired);
        _draft = workspace.Draft;
        _saved = workspace.SavedDesired;
        if (_navigating || _gestureStart is not null ||
            SettingsV3Comparer.UiDirtyEquals(previous, _draft))
        {
            return;
        }

        // A commit may have normalized provider metadata or reordered recent media.
        // That is still the same user edit.
        if (savedChanged && SettingsV3Comparer.UiDirtyEquals(_draft, _saved))
        {
            return;
        }

        Remember(previous);
    }

    public void BeginGesture(WallpaperWorkspaceState workspace)
    {
        Observe(workspace);
        _gestureStart ??= _draft;
    }

    public void EndGesture(WallpaperWorkspaceState workspace)
    {
        if (_gestureStart is not { } before)
        {
            return;
        }

        Observe(workspace);
        _gestureStart = null;
        if (!SettingsV3Comparer.UiDirtyEquals(before, _draft))
        {
            Remember(before);
        }
    }

    public void Navigate(bool redo, WallpaperWorkspaceState workspace, Action<SettingsV3> restore)
    {
        EndGesture(workspace);
        Observe(workspace);
        var source = redo ? _future : _past;
        var destination = redo ? _past : _future;
        if (_navigating || source.Count == 0)
        {
            return;
        }

        var target = workspace.Draft.WithEditorValuesFrom(source[^1]);
        _navigating = true;
        try
        {
            restore(target);
            source.RemoveAt(source.Count - 1);
            destination.Add(workspace.Draft);
        }
        finally
        {
            _navigating = false;
        }
    }

    private void Remember(SettingsV3 before)
    {
        if (_past.Count == Capacity)
        {
            _past.RemoveAt(0);
        }

        _past.Add(before);
        _future.Clear();
    }
}
