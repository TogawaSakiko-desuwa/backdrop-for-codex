using System.Windows;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private readonly record struct RoundTripFocus((int X, int Y) Start, (int X, int Y) End);

    // Keep inactive modes in the editing session and its history. The clip holds
    // the active focus used by rendering and project saves.
    private readonly record struct InactiveFocus(FocusKeyframe[]? Keyframes, RoundTripFocus? RoundTrip);
    private InactiveFocus _inactiveFocus;

    private bool _editEnd;
    private bool _focusMode;

    public bool MovingFocus => !HasFocusKeys && _clip?.MoveFocus == true;
    public bool StaticFocus => !MovingFocus && !HasFocusKeys;
    public bool EndFocusSelected => MovingFocus && _editEnd;
    public bool StartFocusSelected => !EndFocusSelected;
    public Point FocusPosition => new(Horizontal / 100d, Vertical / 100d);
    public bool FocusMode
    {
        get => _focusMode;
        set
        {
            if (IsLocal && SetProperty(ref _focusMode, value) && value)
            {
                if (HasFocusKeys)
                {
                    StopPlayback();
                }
                else
                {
                    SelectFocusPoint(EndFocusSelected);
                }
            }
        }
    }

    internal void SetMovingFocus(bool moving)
    {
        if (!CanEdit || _clip is not { } clip || (moving == MovingFocus && !HasFocusKeys))
        {
            return;
        }

        var inactive = CaptureActiveFocus(clip);
        _editEnd = false;
        if (moving)
        {
            _position = TrimStart;
            var start = Edits;
            var points = inactive.RoundTrip ?? new RoundTripFocus(
                (start.FocusX, start.FocusY),
                (start.FocusX <= 50 ? Math.Min(start.FocusX + 35, 100) : Math.Max(start.FocusX - 35, 0), start.FocusY));
            CommitEdit(Document with
            {
                Photo = start with { Zoom = FocusMotionZoom, FocusX = points.Start.X, FocusY = points.Start.Y },
                Clip = clip with { MoveFocus = true, Keyframes = null, EndX = points.End.X, EndY = points.End.Y },
                InactiveFocus = inactive with { RoundTrip = null },
            });
        }
        else
        {
            CommitEdit(Document with
            {
                Photo = Edits with { FocusX = Horizontal, FocusY = Vertical },
                Clip = clip with { MoveFocus = false, Keyframes = null, EndX = 80, EndY = 50 },
                InactiveFocus = inactive,
            });
        }

        FocusMode = true;
    }

    // A full-frame source has no spare pixels to pan over.
    private int FocusMotionZoom => Zoom == 100 ? 120 : Zoom;

    private InactiveFocus CaptureActiveFocus(VideoEdits clip)
    {
        if (clip.Keyframes is { Length: > 0 } keys)
        {
            return _inactiveFocus with { Keyframes = keys };
        }

        if (clip.MoveFocus)
        {
            return _inactiveFocus with { RoundTrip = new((Edits.FocusX, Edits.FocusY), (clip.EndX, clip.EndY)) };
        }

        return _inactiveFocus;
    }

    private static StudioState TransformFocus(StudioState next, Func<int, int, (int X, int Y)> transform)
    {
        FocusKeyframe[]? TransformKeys(FocusKeyframe[]? keys) => keys?.Select(key =>
        {
            var (x, y) = transform(key.X, key.Y);
            return key with { X = x, Y = y };
        }).ToArray();

        var clip = next.Clip;
        if (clip is not null)
        {
            var (x, y) = transform(clip.EndX, clip.EndY);
            clip = clip with { EndX = x, EndY = y, Keyframes = TransformKeys(clip.Keyframes) };
        }

        var inactive = next.InactiveFocus;
        if (inactive.RoundTrip is { } points)
        {
            inactive = inactive with { RoundTrip = new(transform(points.Start.X, points.Start.Y), transform(points.End.X, points.End.Y)) };
        }

        var photo = next.Photo!;
        var (startX, startY) = transform(photo.FocusX, photo.FocusY);
        return next with
        {
            Photo = photo with { FocusX = startX, FocusY = startY },
            Clip = clip,
            InactiveFocus = inactive with { Keyframes = TransformKeys(inactive.Keyframes) },
        };
    }

    private double SelectedPointTime => EndFocusSelected ? (TrimStart + TrimEnd) / 2d : TrimStart;

    internal void SelectFocusPoint(bool end)
    {
        _editEnd = MovingFocus && end;
        if (MovingFocus)
        {
            Position = SelectedPointTime;
        }
        else
        {
            StopPlayback();
        }

        OnPropertyChanged(nameof(StartFocusSelected));
        OnPropertyChanged(nameof(EndFocusSelected));
        OnPropertyChanged(nameof(Horizontal));
        OnPropertyChanged(nameof(Vertical));
        OnPropertyChanged(nameof(FocusPosition));
    }

    internal void SetFocusPosition(int horizontal, int vertical)
    {
        if (_applying || !CanEdit || !IsLocal)
        {
            return;
        }

        var x = Math.Clamp(horizontal, 0, 100);
        var y = Math.Clamp(vertical, 0, 100);
        if (x == Horizontal && y == Vertical)
        {
            return;
        }

        if (HasFocusKeys)
        {
            SetKeyPosition(x, y);
            return;
        }

        if (MovingFocus)
        {
            _position = SelectedPointTime;
        }

        var photo = Edits;
        if ((!PanX && x != Horizontal) || (!PanY && y != Vertical))
        {
            photo = photo with { Zoom = Math.Max(120, photo.Zoom) };
        }

        var next = EndFocusSelected
            ? Document with { Photo = photo, Clip = _clip! with { EndX = x, EndY = y } }
            : Document with { Photo = photo with { FocusX = x, FocusY = y } };
        CommitEdit(next, continuous: true);
    }
}
