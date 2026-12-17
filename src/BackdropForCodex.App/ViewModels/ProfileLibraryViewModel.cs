using System.Globalization;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BackdropForCodex.App.ViewModels;

internal enum ProfileFilter
{
    All,
    Image,
    Video,
    Dynamic,
    Missing,
}

internal sealed record ProfileLibraryItem(
    WallpaperProfileCardItem Card, WallpaperProfile Profile, string Badge)
{
    public Guid Id => Card.ProfileId;
    public string Name => Card.DisplayName;
    public string MediaName => Card.ReferenceSnapshot?.LastKnownDisplayName ?? Card.MediaDisplayName;
    public bool Dynamic => Card.ReferenceSnapshot?.LastKnownContentKind is
        WallpaperContentKind.Scene or WallpaperContentKind.Web;
}

/// <summary>Browsing never changes the active draft until a profile or batch action is chosen.</summary>
internal sealed class ProfileLibraryViewModel : ObservableObject, IGalleryOperation
{
    private readonly IAppTextProvider _text;
    private readonly HashSet<Guid> _marked = [];
    private ProfileLibraryItem[] _all = [];
    private ProfileLibraryItem[] _visible = [];
    private string _query = string.Empty;
    private bool _multiple;
    private bool _busy;
    private string? _error;
    private ProfileFilter _filter;

    public ProfileLibraryViewModel(MainWindowViewModel workspace, IAppTextProvider text)
    {
        Workspace = workspace;
        _text = text;
        Refresh();
    }

    internal event EventHandler? DisplayChanged;

    public MainWindowViewModel Workspace { get; }

    public ProfileLibraryItem? Current { get; private set; }

    public IReadOnlyList<ProfileLibraryItem> VisibleEntries => _visible;

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                FilterItems();
            }
        }
    }

    public ProfileFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                FilterItems();
            }
        }
    }

    public bool Multiple
    {
        get => _multiple;
        set
        {
            if (SetProperty(ref _multiple, value))
            {
                _marked.Clear();
                OnPropertyChanged(nameof(ModeLabel));
                NotifySelection(displayChanged: true);
            }
        }
    }

    public string ModeLabel => _text.GetString(Multiple ? "Gallery_Done" : "Gallery_Multiple");

    public string CountLabel => _visible.Length.ToString("N0", CultureInfo.CurrentCulture);

    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanUse));
            }
        }
    }

    public bool CanEdit => !Busy;

    public string? Error
    {
        get => _error;
        set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(SelectionLabel));
            }
        }
    }

    public string SelectionLabel => Error ?? (Multiple
        ? string.Format(CultureInfo.CurrentCulture, _text.GetString("Gallery_Selected"), _marked.Count)
        : string.Empty);

    public bool CanRelink => RelinkKind != MediaKind.None;

    internal MediaKind RelinkKind { get; private set; }

    internal bool MatchFolder { get; private set; }

    public string LocateLabel => _text.GetString(MatchFolder ? "ProfileLibrary_MatchFolder" : "ProfileLibrary_Locate");

    public bool CanUse => CanEdit && !Multiple && Current is not null;

    public bool HasSelection => Multiple ? _marked.Count != 0 : Current is not null;

    public bool CanRemove => HasSelection && (Multiple ? _marked.Count : 1) < _all.Length;

    public bool CanPromote => Multiple
        ? _marked.Count != 0 && !_all.Take(_marked.Count).All(item => _marked.Contains(item.Id))
        : Current is not null && _all[0].Id != Current.Id;

    public IReadOnlySet<Guid> Selection => Multiple
        ? _marked.ToHashSet()
        : Current is null ? new HashSet<Guid>() : new HashSet<Guid> { Current.Id };

    public IEnumerable<ProfileLibraryItem> VisibleSelection =>
        _visible.Where(item => _marked.Contains(item.Id));

    public void Refresh()
    {
        var draft = Workspace.ConfigurationState.Draft;
        var profiles = draft.Profiles.ToDictionary(profile => profile.ProfileId);
        var active = draft.RegionBindings[SemanticRegion.Global];
        _all = Workspace.ProfileCards.Where(card => profiles.ContainsKey(card.ProfileId))
            .Select(card => new ProfileLibraryItem(card, profiles[card.ProfileId], Badge(card.ProfileId)))
            .ToArray();
        _marked.IntersectWith(_all.Select(item => item.Id));
        if (Current is null || !profiles.ContainsKey(Current.Id))
        {
            Current = _all.FirstOrDefault(item => item.Id == active);
        }

        FilterItems();

        string Badge(Guid id)
        {
            var labels = new List<string>(3);
            if (id == active)
            {
                labels.Add(_text.GetString("ProfileLibrary_Current"));
            }

            if (draft.RegionSwitchingEnabled)
            {
                if (draft.RegionBindings.GetValueOrDefault(SemanticRegion.Home) == id)
                {
                    labels.Add(_text.GetString("Region_Home"));
                }

                if (draft.RegionBindings.GetValueOrDefault(SemanticRegion.Conversation) == id)
                {
                    labels.Add(_text.GetString("Region_Conversation"));
                }
            }

            return string.Join(" · ", labels);
        }
    }

    internal void UpdateSelection(IEnumerable<ProfileLibraryItem> added, IEnumerable<ProfileLibraryItem> removed)
    {
        if (Multiple)
        {
            _marked.ExceptWith(removed.Select(item => item.Id));
            _marked.UnionWith(added.Select(item => item.Id));
        }
        else
        {
            Current = added.FirstOrDefault();
        }

        NotifySelection(displayChanged: false);
    }

    internal void SelectVisible()
    {
        if (Multiple)
        {
            _marked.UnionWith(_visible.Select(item => item.Id));
            NotifySelection(displayChanged: true);
        }
    }

    internal void ClearSelection()
    {
        _marked.Clear();
        NotifySelection(displayChanged: true);
    }

    internal void OnRelinked()
    {
        if (Filter == ProfileFilter.Missing)
        {
            var stillMissing = Workspace.ProfileCards.Where(card => card.IsMissing)
                .Select(card => card.ProfileId).ToHashSet();
            if (stillMissing.Count == 0)
            {
                _filter = ProfileFilter.All;
                OnPropertyChanged(nameof(Filter));
            }
            else
            {
                _marked.IntersectWith(stillMissing);
            }
        }

        Refresh();
    }

    internal bool UseCurrent()
    {
        if (!CanUse || !Workspace.CanEditDraft ||
            Workspace.ProfileCards.FirstOrDefault(card => card.ProfileId == Current?.Id) is not { } selected)
        {
            return false;
        }

        Workspace.SelectedProfileCard = selected;
        return true;
    }

    private void FilterItems()
    {
        var query = Query.Trim();
        _visible = _all.Where(item =>
            (Filter switch
            {
                ProfileFilter.Image => item.Card.MediaKind == MediaKind.Image,
                ProfileFilter.Video => item.Card.MediaKind == MediaKind.Video,
                ProfileFilter.Dynamic => item.Dynamic,
                ProfileFilter.Missing => item.Card.IsMissing,
                _ => true,
            }) &&
            (query.Length == 0 || item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.MediaName.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();

        Current = _visible.FirstOrDefault(item => item.Id == Current?.Id) ?? _visible.FirstOrDefault();
        OnPropertyChanged(nameof(VisibleEntries));
        OnPropertyChanged(nameof(CountLabel));
        NotifySelection(displayChanged: true);
    }

    private void NotifySelection(bool displayChanged)
    {
        Error = null;
        var missing = Multiple
            ? _all.Where(item => _marked.Contains(item.Id) && item.Card.CanRelink)
                .DistinctBy(item => item.Card.MediaId).Take(2).ToArray()
            : Current?.Card.CanRelink == true ? [Current] : [];
        RelinkKind = missing.FirstOrDefault()?.Card.MediaKind ?? MediaKind.None;
        MatchFolder = missing.Length > 1;
        OnPropertyChanged(nameof(CanRelink));
        OnPropertyChanged(nameof(LocateLabel));
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(CanUse));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanPromote));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(SelectionLabel));
        if (displayChanged)
        {
            DisplayChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
