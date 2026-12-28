using System.Globalization;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.Core.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BackdropForCodex.App.ViewModels;

internal interface IGalleryOperation
{
    bool Busy { get; set; }
    string? Error { get; set; }
}

internal sealed class LocalGalleryViewModel(IAppTextProvider text) : ObservableObject, IGalleryOperation
{
    private readonly HashSet<string> _marked = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringComparer _names = StringComparer.Create(
        CultureInfo.CurrentCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
    private LocalMediaEntry[] _entries = [];
    private LocalMediaEntry[] _visible = [];
    private bool _busy;
    private bool _multiple;
    private bool _newestFirst;
    private MediaKind _filter;
    private string _query = string.Empty;
    private string _notice = string.Empty;
    private string? _error;
    private string? _details;

    // The view restores native ListBox selection after its items have changed.
    internal event EventHandler? DisplayChanged;

    public IReadOnlyList<LocalMediaEntry> VisibleEntries => _visible;

    public IReadOnlySet<string> Favorites { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    internal void UpdateFavorites(IEnumerable<string> paths)
    {
        Favorites = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(Favorites));
    }

    public LocalMediaEntry? Current { get; private set; }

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

    public bool Multiple
    {
        get => _multiple;
        set
        {
            if (SetProperty(ref _multiple, value))
            {
                _marked.Clear();
                OnPropertyChanged(nameof(ModeLabel));
                OnPropertyChanged(nameof(ActionLabel));
                RefreshVisibleEntries();
            }
        }
    }

    public bool NewestFirst
    {
        get => _newestFirst;
        set
        {
            if (SetProperty(ref _newestFirst, value))
            {
                SortEntries();
                RefreshVisibleEntries();
            }
        }
    }

    public MediaKind Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                RefreshVisibleEntries();
            }
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                RefreshVisibleEntries();
            }
        }
    }

    public string? Error
    {
        get => _error;
        set => SetProperty(ref _error, value);
    }

    public string Notice => _notice;

    public string EmptyLabel => _entries.Length != 0
        ? text.GetString("Gallery_NoResults")
        : _notice.Length == 0
            ? text.GetString("Gallery_NoFiles")
            : text.GetString("Gallery_Unavailable");

    public string ModeLabel => text.GetString(Multiple ? "Gallery_Done" : "Gallery_Multiple");

    public string ActionLabel => text.GetString(Multiple ? "Gallery_Create" : "Gallery_Use");

    internal string PlaybackLabel(bool paused) => text.GetString(paused ? "Gallery_Play" : "Gallery_Pause");

    public string SelectionLabel => Multiple
        ? FormatCount("Gallery_Selected", _marked.Count)
        : _details ?? (Current is { } current ? Describe(current, null, null) : string.Empty);

    public int CurrentIndex { get; private set; } = -1;

    public string CountLabel => VisibleEntries.Count.ToString("N0", CultureInfo.CurrentCulture);

    public bool CanUse => CanEdit && (Multiple ? _marked.Count > 0 : Current is not null);

    public IReadOnlyList<LocalMediaEntry> Selection => Multiple
        ? _entries.Where(IsMarked).ToArray()
        : Current is null ? [] : [Current];

    public IEnumerable<LocalMediaEntry> VisibleSelection => Multiple
        ? VisibleEntries.Where(IsMarked)
        : Selection;

    internal void SetScan(LocalMediaScan scan, bool refresh)
    {
        Error = null;
        _entries = scan.Entries.ToArray();
        if (refresh)
        {
            _marked.IntersectWith(_entries.Select(entry => entry.Path));
        }
        else
        {
            _marked.Clear();
            Current = null;
            _filter = MediaKind.None;
            _query = string.Empty;
            _multiple = false;
            OnPropertyChanged(nameof(Filter));
            OnPropertyChanged(nameof(Query));
            OnPropertyChanged(nameof(Multiple));
            OnPropertyChanged(nameof(ModeLabel));
            OnPropertyChanged(nameof(ActionLabel));
        }

        _notice = scan.Truncated
            ? FormatCount("Gallery_ShowingLimit", _entries.Length)
            : scan.UnavailableSources == 0
                ? string.Empty
                : FormatCount("Gallery_FailedCount", scan.UnavailableSources);
        OnPropertyChanged(nameof(Notice));
        SortEntries();
        RefreshVisibleEntries();
    }

    internal void UpdateSelection(
        IEnumerable<LocalMediaEntry> added,
        IEnumerable<LocalMediaEntry> removed)
    {
        if (Multiple)
        {
            _marked.ExceptWith(removed.Select(entry => entry.Path));
            _marked.UnionWith(added.Select(entry => entry.Path));
        }
        else
        {
            Current = added.FirstOrDefault();
        }

        NotifySelection();
    }

    internal void SelectVisible()
    {
        _marked.UnionWith(VisibleEntries.Select(entry => entry.Path));
        NotifySelection();
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ClearSelection()
    {
        _marked.Clear();
        NotifySelection();
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void PickAnother()
    {
        if (Busy || Multiple || VisibleEntries.Count < 2)
        {
            return;
        }

        var index = Random.Shared.Next(VisibleEntries.Count - 1);
        SelectIndex(index == CurrentIndex ? VisibleEntries.Count - 1 : index);
    }

    internal void Step(int direction)
    {
        if (Busy || Multiple || VisibleEntries.Count < 2)
        {
            return;
        }

        SelectIndex((CurrentIndex + direction + VisibleEntries.Count) % VisibleEntries.Count);
    }

    internal void ShowDimensions(LocalMediaEntry entry, int? width, int? height, long? bytes = null)
    {
        if (!Multiple && Current == entry)
        {
            _details = Describe(bytes is { } size ? entry with { SizeBytes = size } : entry, width, height);
            OnPropertyChanged(nameof(SelectionLabel));
        }
    }

    internal void ClearDetails(LocalMediaEntry entry)
    {
        if (!Multiple && Current == entry)
        {
            _details = string.Empty;
            OnPropertyChanged(nameof(SelectionLabel));
        }
    }

    private static string Describe(LocalMediaEntry entry, int? width, int? height)
    {
        var format = System.IO.Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant();
        var size = entry.SizeBytes switch
        {
            >= 1_073_741_824 => $"{entry.SizeBytes / 1_073_741_824d:0.##} GB",
            >= 1_048_576 => $"{entry.SizeBytes / 1_048_576d:0.##} MB",
            >= 1024 => $"{entry.SizeBytes / 1024d:0.#} KB",
            _ => $"{entry.SizeBytes} B",
        };
        return width > 0 && height > 0
            ? $"{width} × {height}   ·   {format}   ·   {size}"
            : $"{format}   ·   {size}";
    }

    private void SelectIndex(int index)
    {
        Current = VisibleEntries[index];
        NotifySelection();
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SortEntries()
    {
        var ordered = NewestFirst
            ? _entries.OrderByDescending(entry => entry.ModifiedUtc).ThenBy(entry => entry.Name, _names)
            : _entries.OrderBy(entry => entry.Name, _names);
        _entries = ordered.ThenBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void RefreshVisibleEntries()
    {
        var query = Query.Trim();
        _visible = _entries.Where(entry =>
            (Filter == MediaKind.None || entry.Kind == Filter) &&
            (query.Length == 0 || entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();
        var previousPath = Current?.Path;
        Current = VisibleEntries.FirstOrDefault(entry =>
            string.Equals(entry.Path, previousPath, StringComparison.OrdinalIgnoreCase))
            ?? (VisibleEntries.Count == 0 ? null : VisibleEntries[0]);
        OnPropertyChanged(nameof(VisibleEntries));
        OnPropertyChanged(nameof(EmptyLabel));
        OnPropertyChanged(nameof(CountLabel));
        NotifySelection();
        DisplayChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifySelection()
    {
        Error = null;
        _details = null;
        CurrentIndex = Current is null ? -1 : Array.IndexOf(_visible, Current);
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(CurrentIndex));
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(CanUse));
    }

    private string FormatCount(string key, int count) =>
        string.Format(CultureInfo.CurrentCulture, text.GetString(key), count);

    private bool IsMarked(LocalMediaEntry entry) => _marked.Contains(entry.Path);
}
