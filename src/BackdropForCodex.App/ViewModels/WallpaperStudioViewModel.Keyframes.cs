using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    internal const int MaxFocusKeys = 32;
    public IReadOnlyList<FocusKeyframe> FocusKeys => _clip?.Keyframes ?? [];
    public bool HasFocusKeys => FocusKeys.Count > 0;
    public bool CanRestoreFocusPath => _inactiveFocus.Keyframes is not null;
    private IReadOnlyList<FocusKeyframe> KeysForInsertion => _inactiveFocus.Keyframes ?? FocusKeys;
    private double ClipSpan => TrimEnd - TrimStart;
    private double Phase => ClipSpan > 0 ? Math.Clamp((Position - TrimStart) / ClipSpan, 0, 1) : 0;
    private double KeyGap => Math.Min(.01, .001 / Math.Max(.001, ClipSpan));

    public int SelectedKeyIndex => KeyAtPlayhead(FocusKeys);

    private int KeyAtPlayhead(IReadOnlyList<FocusKeyframe> keys)
    {
        if (Position < TrimStart || Position > TrimEnd)
        {
            return -1;
        }

        var phase = Phase;
        for (var i = 0; i < keys.Count; i++)
        {
            if (Math.Abs(keys[i].Position - phase) < KeyGap)
            {
                return i;
            }
        }

        return -1;
    }

    public bool CanAddKey => HasTimeline && Position >= TrimStart && Position <= TrimEnd &&
        KeysForInsertion.Count < MaxFocusKeys && KeyAtPlayhead(KeysForInsertion) < 0;
    public bool KeySelected => SelectedKeyIndex >= 0;
    public bool CanEaseKey => SelectedKeyIndex >= 0 && SelectedKeyIndex + 1 < FocusKeys.Count;
    public string KeyLabel => KeySelected ? $"{SelectedKeyIndex + 1} / {FocusKeys.Count}" : $"– / {FocusKeys.Count}";

    private FocusKeyframe? SelectedKey => KeySelected ? FocusKeys[SelectedKeyIndex] : null;
    public FocusEase Ease => SelectedKey?.Ease ?? FocusEase.Smooth;
    public int EaseIndex
    {
        get => (int)Ease;
        set
        {
            if (value >= 0 && Enum.IsDefined((FocusEase)value))
            {
                SelectEase((FocusEase)value);
            }
        }
    }

    public int KeyHold
    {
        get => SelectedKey?.Hold ?? 0;
        set
        {
            if (CanEaseKey && SelectedKey is { } key)
            {
                UpdateKey(key with { Hold = Math.Clamp(value, 0, 90) });
            }
        }
    }

    public string HoldLabel
    {
        get
        {
            if (!CanEaseKey)
            {
                return "0 s";
            }

            var index = SelectedKeyIndex;
            var interval = FocusKeys[index + 1].Position - FocusKeys[index].Position;
            return $"{interval * ClipSpan * KeyHold / VideoSpeed:0.##} s";
        }
    }

    private (int X, int Y) CurrentFocus
    {
        get
        {
            if (SelectedKey is { } key)
            {
                return (key.X, key.Y);
            }

            if (HasFocusKeys)
            {
                var point = _clip!.FocusAt(Edits, VideoEdits.FromTimeline(Position));
                return ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            }

            return EndFocusSelected ? (_clip!.EndX, _clip.EndY) : (Edits.FocusX, Edits.FocusY);
        }
    }

    internal void SelectEase(FocusEase ease)
    {
        if (CanEaseKey && SelectedKey is { } key)
        {
            UpdateKey(key with { Ease = ease });
        }
    }

    private void UpdateKey(FocusKeyframe key)
    {
        if (_applying || !CanEdit || Playing || _clip is not { Keyframes: { } path } clip ||
            !KeySelected || key == SelectedKey)
        {
            return;
        }

        var copy = path.ToArray();
        copy[SelectedKeyIndex] = key;
        CommitEdit(Document with { Clip = clip with { Keyframes = copy } }, continuous: true);
    }

    private FocusKeyframe[] InitialPath()
    {
        var first = new FocusKeyframe(0, Edits.FocusX, Edits.FocusY);
        if (_clip is { MoveFocus: true } clip)
        {
            return [first, new(.5, clip.EndX, clip.EndY), first with { Position = 1 }];
        }

        return [first, new(1, first.X <= 50 ? first.X + 30 : first.X - 30, first.Y)];
    }

    internal void CreateFocusPath()
    {
        if (!CanEdit || _clip is null || HasFocusKeys)
        {
            return;
        }

        var path = _inactiveFocus.Keyframes ?? InitialPath();
        CommitPath(path, 0);
    }

    internal void AddFocusKey()
    {
        if (!CanEdit || !CanAddKey)
        {
            return;
        }

        StopPlayback();
        var point = _clip!.FocusAt(Edits, VideoEdits.FromTimeline(Position));
        InsertKey((int)Math.Round(point.X), (int)Math.Round(point.Y));
    }

    private void SetKeyPosition(int x, int y)
    {
        StopPlayback();
        if (SelectedKey is { } key)
        {
            UpdateKey(key with { X = x, Y = y });
        }
        else if (CanAddKey)
        {
            InsertKey(x, y);
        }
    }

    private void InsertKey(int x, int y)
    {
        var keys = KeysForInsertion.ToList();
        if (keys.Count == 0 && MovingFocus)
        {
            keys.AddRange(InitialPath());
        }

        var phase = Phase;
        var index = KeyAtPlayhead(keys);
        if (index < 0)
        {
            index = keys.FindIndex(k => k.Position > phase);
            index = index < 0 ? keys.Count : index;
            keys.Insert(index, new(phase, x, y));
        }

        CommitPath(keys.ToArray(), index);
    }

    private void CommitPath(FocusKeyframe[] keys, int index)
    {
        _position = KeyTime(keys[index]);
        var clip = _clip!;
        var inactive = MovingFocus ? CaptureActiveFocus(clip) : _inactiveFocus;
        CommitEdit(Document with
        {
            Photo = Edits with { Zoom = HasFocusKeys ? Zoom : FocusMotionZoom },
            Clip = clip with { MoveFocus = false, Keyframes = keys },
            InactiveFocus = inactive with { Keyframes = null },
        });
        FocusMode = true;
    }

    internal void RemoveFocusKey()
    {
        if (!CanEdit || _clip is not { } clip || SelectedKeyIndex < 0)
        {
            return;
        }

        var index = SelectedKeyIndex;
        var keys = FocusKeys.ToList();
        var selected = keys[index];
        keys.RemoveAt(index);
        if (keys.Count == 0)
        {
            CommitEdit(Document with
            {
                Photo = Edits with { FocusX = selected.X, FocusY = selected.Y },
                Clip = clip with { Keyframes = null, MoveFocus = false },
            });
            return;
        }

        CommitPath(keys.ToArray(), Math.Min(index, keys.Count - 1));
    }

    private double KeyTime(FocusKeyframe key) => key.Position == 1 ? TrimEnd : TrimStart + key.Position * ClipSpan;

    internal void SelectFocusKey(int index)
    {
        if (CanEdit && index >= 0 && index < FocusKeys.Count)
        {
            Position = KeyTime(FocusKeys[index]);
            FocusMode = true;
        }
    }

    internal void MoveFocusKey(int index, double normalizedPosition)
    {
        if (!CanEdit || !double.IsFinite(normalizedPosition) || index < 0 || index >= FocusKeys.Count)
        {
            return;
        }

        var path = FocusKeys.ToArray();
        var min = index == 0 ? 0 : path[index - 1].Position + 2 * KeyGap;
        var max = index == path.Length - 1 ? 1 : path[index + 1].Position - 2 * KeyGap;
        if (max < min)
        {
            return;
        }

        var phase = Math.Clamp(normalizedPosition, min, max);
        if (Math.Abs(path[index].Position - phase) < 1e-9)
        {
            return;
        }

        path[index] = path[index] with { Position = phase };
        CommitPath(path, index);
    }

    private void NotifyPlayhead()
    {
        OnPropertyChanged(nameof(SelectedKeyIndex));
        OnPropertyChanged(nameof(CanAddKey));
        OnPropertyChanged(nameof(KeySelected));
        OnPropertyChanged(nameof(CanEaseKey));
        OnPropertyChanged(nameof(KeyLabel));
        OnPropertyChanged(nameof(EaseIndex));
        OnPropertyChanged(nameof(KeyHold));
        OnPropertyChanged(nameof(HoldLabel));
    }

    private void NotifyFocusSelection()
    {
        NotifyPlayhead();
        OnPropertyChanged(nameof(MovingFocus));
        OnPropertyChanged(nameof(StaticFocus));
        OnPropertyChanged(nameof(StartFocusSelected));
        OnPropertyChanged(nameof(EndFocusSelected));
        OnPropertyChanged(nameof(Horizontal));
        OnPropertyChanged(nameof(Vertical));
        OnPropertyChanged(nameof(FocusPosition));
    }
}
