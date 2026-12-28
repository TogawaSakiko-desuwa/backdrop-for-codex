using System.IO;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BackdropForCodex.App.ViewModels;

internal sealed class PhotoLook(string name, PhotoEdits edits) : ObservableObject
{
    private BitmapSource? _thumbnail;

    public string Name { get; } = name;
    internal PhotoEdits Edits { get; } = edits;

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        internal set => SetProperty(ref _thumbnail, value);
    }
}

internal sealed partial class WallpaperStudioViewModel
{
    private readonly PhotoArtwork? _photo;
    private PhotoEdits? _edits;
    private bool _applying;
    private bool _loadingPhoto;

    public bool IsPhoto => _photo is not null;
    public bool IsLocal => IsPhoto || IsVideo;
    public bool IsDesign => !IsLocal;
    public string? SourcePath => _photo?.SourcePath ?? _video?.SourcePath;
    public string PhotoName => Path.GetFileName(SourcePath) ?? string.Empty;
    public IReadOnlyList<PhotoLook> PhotoLooks { get; }

    public bool LoadingPhoto
    {
        get => _loadingPhoto;
        internal set
        {
            if (SetProperty(ref _loadingPhoto, value))
            {
                if (value)
                {
                    StopPlayback();
                }

                OnPropertyChanged(nameof(CanEdit));
            }
        }
    }

    internal void ShowError(string key) => Error = _text.GetString(key);

    public PhotoEdits Edits => _edits ?? new();

    public PhotoLook? ActiveLook
    {
        get => PhotoLooks.FirstOrDefault(look => look.Edits == Colors(Edits));
        set
        {
            if (value is null || !PhotoLooks.Contains(value))
            {
                return;
            }

            var preset = value.Edits;
            SetPhoto(Edits with
            {
                Brightness = preset.Brightness,
                Contrast = preset.Contrast,
                Saturation = preset.Saturation,
                Hue = preset.Hue,
                Blur = preset.Blur,
            });
        }
    }

    public int Exposure
    {
        get => Edits.Brightness;
        set => SetPhoto(Edits with { Brightness = Math.Clamp(value, -100, 100) }, continuous: true);
    }

    public int Contrast
    {
        get => Edits.Contrast;
        set => SetPhoto(Edits with { Contrast = Math.Clamp(value, -100, 100) }, continuous: true);
    }

    public int Saturation
    {
        get => Edits.Saturation;
        set => SetPhoto(Edits with { Saturation = Math.Clamp(value, -100, 100) }, continuous: true);
    }

    public int ColorShift
    {
        get => Edits.Hue;
        set => SetPhoto(Edits with { Hue = Math.Clamp(value, -180, 180) }, continuous: true);
    }

    public int Softness
    {
        get => Edits.Blur;
        set => SetPhoto(Edits with { Blur = Math.Clamp(value, 0, 24) }, continuous: true);
    }

    public int Zoom
    {
        get => Edits.Zoom;
        set => SetPhoto(Edits with { Zoom = Math.Clamp(value, MovingFocus || HasFocusKeys ? 101 : 100, 300) }, continuous: true);
    }

    public int Horizontal
    {
        get => CurrentFocus.X;
        set => SetFocusPosition(value, Vertical);
    }

    public int Vertical
    {
        get => CurrentFocus.Y;
        set => SetFocusPosition(Horizontal, value);
    }

    public bool PanX => IsLocal && (Zoom > 100 || Oriented(Edits).Ratio > Size.Ratio + .0001);
    public bool PanY => IsLocal && (Zoom > 100 || Oriented(Edits).Ratio < Size.Ratio - .0001);
    public bool CanPan => PanX || PanY;

    internal void MoveCrop(PhotoEdits start, double dx, double dy)
    {
        if (!CanPan || !double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return;
        }

        var factor = Oriented(start).Ratio / Size.Ratio;
        var xRange = Math.Max(1, factor) * start.Zoom / 100d - 1;
        var yRange = Math.Max(1, 1 / factor) * start.Zoom / 100d - 1;
        static int Adjust(int value, double delta, double range) =>
            range <= .0001 ? value : (int)Math.Clamp(Math.Round(value - delta * 100 / range), 0, 100);
        SetFocusPosition(Adjust(start.FocusX, dx, xRange), Adjust(start.FocusY, dy, yRange));
    }

    internal void MirrorPhoto()
    {
        if (CanEdit && IsLocal)
        {
            CommitEdit(TransformFocus(Document with { Photo = Edits with { Mirror = !Edits.Mirror } },
                static (x, y) => (100 - x, y)));
        }
    }

    internal void RotatePhoto()
    {
        if (!CanEdit || !IsLocal)
        {
            return;
        }

        var edit = Edits;
        var next = edit with
        {
            QuarterTurns = (edit.QuarterTurns + (edit.Mirror ? 3 : 1)) % 4,
        };
        CommitEdit(TransformFocus(Document with
        {
            Photo = next,
            Size = Size == LocalSize(edit) ? LocalSize(next) : Size,
        }, static (x, y) => (100 - y, x)));
    }

    private ArtworkSize Oriented(PhotoEdits edits) => edits.QuarterTurns % 2 == 0
        ? OriginalSize : new(OriginalSize.Height, OriginalSize.Width);

    private ArtworkSize LocalSize(PhotoEdits edits) => IsPhotoMotion ? VideoSize(Oriented(edits)) : Oriented(edits);

    private static ArtworkSize[] PhotoSizes(ArtworkSize native) =>
        ArtworkSize.Sizes.Prepend(native).Distinct().ToArray();

    private void SetPhoto(PhotoEdits edits, bool continuous = false)
    {
        if (_applying || !IsLocal || !CanEdit || _edits == edits)
        {
            return;
        }

        CommitEdit(Document with { Photo = edits }, continuous);
    }

    private void ApplyPhotoState(StudioState next)
    {
        if (next.Photo is not { } update || _edits is not { } previous)
        {
            return;
        }

        _applying = true;
        try
        {
            _edits = update;
            _size = next.Size;
            if (LocalSize(previous) != LocalSize(update) || Sizes[0] != LocalSize(update))
            {
                Sizes = PhotoSizes(LocalSize(update));
                OnPropertyChanged(nameof(Sizes));
            }

            OnPropertyChanged(nameof(Size));
            OnPropertyChanged(nameof(Edits));
            OnPropertyChanged(nameof(FocusPosition));
            OnPropertyChanged(nameof(Exposure));
            OnPropertyChanged(nameof(Contrast));
            OnPropertyChanged(nameof(Saturation));
            OnPropertyChanged(nameof(ColorShift));
            OnPropertyChanged(nameof(Softness));
            OnPropertyChanged(nameof(Zoom));
            OnPropertyChanged(nameof(PanX));
            OnPropertyChanged(nameof(PanY));
            OnPropertyChanged(nameof(CanPan));
            OnPropertyChanged(nameof(Horizontal));
            OnPropertyChanged(nameof(Vertical));
            OnPropertyChanged(nameof(ActiveLook));
        }
        finally
        {
            _applying = false;
        }
    }

    private static PhotoEdits Colors(PhotoEdits edits) => new()
    {
        Brightness = edits.Brightness,
        Contrast = edits.Contrast,
        Saturation = edits.Saturation,
        Hue = edits.Hue,
        Blur = edits.Blur,
    };

    private PhotoLook[] CreateLooks() => !IsPhoto ? [] :
    [
        new(_text.GetString("Studio_Original"), new()),
        new(_text.GetString("Studio_Fresh"), new() { Brightness = 10, Contrast = 12, Saturation = 20 }),
        new(_text.GetString("Studio_Soft"), new() { Brightness = 9, Contrast = -20, Saturation = -20, Blur = 2 }),
        new(_text.GetString("Studio_Vivid"), new() { Contrast = 24, Saturation = 44 }),
        new(_text.GetString("Studio_Quiet"), new() { Brightness = -22, Saturation = -36, Contrast = -8 }),
        new(_text.GetString("Studio_Ink"), new() { Saturation = -100, Contrast = 22 }),
        new(_text.GetString("Studio_Diffuse"), new() { Brightness = -5, Saturation = 18, Blur = 18 }),
    ];

    private async Task LoadLooksAsync(PhotoArtwork source, CancellationToken token)
    {
        try
        {
            foreach (var look in PhotoLooks)
            {
                var preview = await source.RenderAsync(look.Edits, new(192, 108), token);
                token.ThrowIfCancellationRequested();
                look.Thumbnail = preview;
                if (VideoFrames.Count == 0)
                {
                    // Every source frame of a still image is identical.
                    VideoFrames = Enumerable.Repeat(preview, TimelineFrames).ToArray();
                    OnPropertyChanged(nameof(VideoFrames));
                }
            }
        }
        catch (Exception)
        {
            // The full preview and named presets remain usable without thumbnails.
        }
    }

    private async Task RenderPhotoPreviewAsync(PhotoArtwork source, PhotoEdits edits, ArtworkSize size,
        bool expanded, CancellationTokenSource request)
    {
        ArtworkSize FitPreview(ArtworkSize original)
        {
            var scale = Math.Min(1, (expanded ? 1920d : 1120d) / Math.Max(original.Width, original.Height));
            return new(Math.Max(1, (int)Math.Round(original.Width * scale)),
                Math.Max(1, (int)Math.Round(original.Height * scale)));
        }

        var image = await source.RenderAsync(edits, FitPreview(size), request.Token);
        if (_disposed || _pending != request)
        {
            return;
        }

        Preview = image;
        if (Document == _original)
        {
            OriginalPreview = image;
        }
        else if (OriginalPreview is null || OriginalPreview.PixelWidth < FitPreview(OriginalSize).Width)
        {
            var original = await source.RenderAsync(new(), FitPreview(OriginalSize), request.Token);
            if (!_disposed && _pending == request)
            {
                OriginalPreview = original;
            }
        }
    }
}
