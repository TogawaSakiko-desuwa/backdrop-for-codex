using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BackdropForCodex.App.ViewModels;

internal sealed class StudioPatternChoice(ArtworkPattern pattern, string name) : ObservableObject
{
    private BitmapSource? _thumbnail;

    public ArtworkPattern Pattern { get; } = pattern;

    public string Name { get; } = name;

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        internal set => SetProperty(ref _thumbnail, value);
    }
}

internal sealed record StudioPaletteChoice(ArtworkPalette Palette, string Name, Brush Sample);

internal sealed partial class WallpaperStudioViewModel : ObservableObject, IDisposable
{
    private readonly record struct StudioState(ArtworkRecipe Recipe, ArtworkSize Size, ArtworkMotion Motion,
        PhotoEdits? Photo, VideoEdits? Clip, InactiveFocus InactiveFocus = default);

    private const int HistoryLimit = 64;
    private readonly IAppTextProvider _text;
    private readonly StudioState _original;
    private readonly List<StudioState> _undo = [];
    private readonly List<StudioState> _redo = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pending;
    private BitmapSource? _preview;
    private BitmapSource? _originalPreview;
    private StudioState? _dragStart;
    private string? _error;
    private ArtworkRecipe _recipe;
    private ArtworkSize _size;
    private bool _expanded;
    private bool _exporting;
    private bool _disposed;

    internal WallpaperStudioViewModel(
        IAppTextProvider text, ArtworkRecipe recipe, ArtworkSize size, ArtworkMotion? motion = null,
        PhotoArtwork? photo = null, VideoArtwork? video = null)
    {
        _text = text;
        _photo = photo;
        _video = video;
        _edits = IsDesign ? null : new PhotoEdits();
        if (photo is not null)
        {
            size = photo.OriginalSize;
            Sizes = PhotoSizes(size);
        }

        if (video is not null)
        {
            size = VideoSize(video.OriginalSize);
            Sizes = PhotoSizes(size);
            _clip = new(TimeSpan.Zero, video.Duration, 100, false, 80, 50);
        }

        _motion = IsDesign ? motion ?? ArtworkMotion.Still : ArtworkMotion.Still;
        _original = new StudioState(recipe, size, _motion, _edits, _clip);
        _recipe = recipe;
        _size = size;
        SavedProject = CurrentProject;
        Patterns = Enum.GetValues<ArtworkPattern>()
            .Select(pattern => new StudioPatternChoice(pattern, text.GetString($"Studio_Pattern_{pattern}")))
            .ToArray();
        Palettes = Enum.GetValues<ArtworkPalette>()
            .Select(palette => new StudioPaletteChoice(
                palette, text.GetString($"Studio_Palette_{palette}"), CreateSample(palette)))
            .ToArray();
        HueSpectrum = CreateSpectrum(recipe.Palette);
        PhotoLooks = CreateLooks();
        QueuePreview(immediate: true);
        ThumbnailsReady = video is not null ? LoadVideoFramesAsync(video, PreviewReady) :
            photo is null ? LoadThumbnailsAsync() : LoadLooksAsync(photo, _lifetime.Token);
    }

    public IReadOnlyList<StudioPatternChoice> Patterns { get; }

    public IReadOnlyList<StudioPaletteChoice> Palettes { get; }

    public IReadOnlyList<ArtworkSize> Sizes { get; private set; } = ArtworkSize.Sizes;

    public StudioPatternChoice Pattern
    {
        get => Patterns[(int)_recipe.Pattern];
        set
        {
            if (value is null || value.Pattern == _recipe.Pattern)
            {
                return;
            }

            var useRecommended = _recipe.Palette == ArtworkRecipe.For(_recipe.Pattern).Palette;
            SetRecipe(_recipe with
            {
                Pattern = value.Pattern,
                Palette = useRecommended ? ArtworkRecipe.For(value.Pattern).Palette : _recipe.Palette,
            });
        }
    }

    public StudioPaletteChoice Palette
    {
        get => Palettes[(int)_recipe.Palette];
        set
        {
            if (value is not null)
            {
                SetRecipe(_recipe with { Palette = value.Palette });
            }
        }
    }

    public ArtworkSize Size
    {
        get => _size;
        set
        {
            if (!_applying && CanEdit && Sizes.Contains(value) && value != _size)
            {
                CommitEdit(Document with { Size = value });
            }
        }
    }

    public Brush HueSpectrum { get; private set; }

    public ArtworkSize OriginalSize => _original.Size;

    public BitmapSource? OriginalPreview
    {
        get => _originalPreview;
        private set
        {
            if (SetProperty(ref _originalPreview, value))
            {
                OnPropertyChanged(nameof(CanCompare));
            }
        }
    }

    public bool CanCompare => OriginalPreview is not null && (Document with { InactiveFocus = default }) != _original;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (CanEdit && SetProperty(ref _expanded, value) && !Playing && (value || ProducesVideo))
            {
                QueuePreview(immediate: true);
            }
        }
    }

    public int Hue
    {
        get => _recipe.Hue;
        set => SetRecipe(_recipe with { Hue = value }, continuous: true);
    }

    public int Brightness
    {
        get => _recipe.Brightness;
        set => SetRecipe(_recipe with { Brightness = value }, continuous: true);
    }

    public BitmapSource? Preview
    {
        get => _preview;
        private set => SetProperty(ref _preview, value);
    }

    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public bool IsExporting
    {
        get => _exporting;
        private set
        {
            if (SetProperty(ref _exporting, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(ExportLabel));
            }
        }
    }

    public string ExportLabel => _text.GetString(IsExporting ? "Studio_Exporting" : "Studio_Render");

    public bool CanEdit => !_disposed && !IsExporting && !LoadingPhoto;

    internal ArtworkRecipe Recipe => _recipe;

    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    internal Task ThumbnailsReady { get; private set; }

    internal void Vary() => SetRecipe(_recipe with { Variation = (_recipe.Variation + 1) % ArtworkRecipe.VariationCount });

    internal void Reset()
    {
        if (IsLocal && CanEdit && Document != _original)
        {
            CommitEdit(_original);
        }
        else if (IsDesign)
        {
            SetRecipe(ArtworkRecipe.For(_recipe.Pattern));
        }
    }

    private StudioState Document => new(_recipe, _size, _motion, _edits, _clip, _inactiveFocus);

    // A thumb drag can produce hundreds of intermediate values. Keep only the
    // document before the gesture so Ctrl+Z reverses that whole adjustment.
    internal void BeginAdjustment() => _dragStart ??= Document;

    internal void EndAdjustment()
    {
        if (_dragStart is { } before && before != Document)
        {
            RecordEdit(before);
        }

        _dragStart = null;
    }

    internal void Undo() => StepHistory(_undo, _redo);

    internal void Redo() => StepHistory(_redo, _undo);

    private void StepHistory(List<StudioState> from, List<StudioState> to)
    {
        if (!CanEdit || _dragStart.HasValue || from.Count == 0)
        {
            return;
        }

        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Document);
        ApplyDocument(next, immediate: true);
        NotifyHistory();
    }

    private void NotifyHistory()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void RecordEdit(StudioState before)
    {
        if (_undo.Count == HistoryLimit)
        {
            _undo.RemoveAt(0);
        }

        _undo.Add(before);
        _redo.Clear();
        NotifyHistory();
    }

    internal async Task<bool> ExportAsync(string fileName, bool overwrite, Func<CancellationToken, Task>? commit = null,
        IReadOnlyList<string?>? protectedPaths = null, string? studioFolder = null)
    {
        if (!CanEdit)
        {
            return false;
        }

        if (_clip is { } videoClip &&
            (videoClip.Duration > VideoEditor.MaximumDuration || videoClip.Duration < VideoEditor.MinimumDuration))
        {
            ShowError("Studio_VideoLength");
            return false;
        }

        IsExporting = true;
        StopPlayback();
        Error = null;
        using var export = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _export = export;
        try
        {
            if (commit is null && !await CanSaveCopyAsync(fileName, protectedPaths, studioFolder, export.Token))
            {
                return false;
            }

            if (_photo is not null && _edits is not null && !IsPhotoMotion)
            {
                await _photo.ExportAsync(_edits, _size, fileName, overwrite, export.Token);
            }
            else if (ProducesVideo)
            {
                StopAnimation();
                _pending?.Cancel();
                ExportProgress = 0;
                var progress = new Progress<int>(percent =>
                {
                    if (_export == export)
                    {
                        ExportProgress = percent;
                    }
                });
                if (_video is not null && _edits is not null && _clip is not null)
                {
                    _timelineWork?.Cancel();
                    await VideoEditor.ExportAsync(_video, _edits, _clip, _size, fileName, overwrite, progress, export.Token);
                }
                else if (_photo is not null && _edits is not null && _clip is not null)
                {
                    await VideoEditor.ExportAsync(_photo, _edits, _clip, _size, fileName, overwrite, progress, export.Token);
                }
                else
                {
                    await ArtworkMovie.ExportAsync(fileName, _recipe, _size, _motion, overwrite, progress, export.Token);
                }
            }
            else
            {
                await ArtworkExporter.ExportPngAsync(fileName, _recipe, _size, overwrite, export.Token);
            }

            if (commit is not null)
            {
                export.Token.ThrowIfCancellationRequested();
                await commit(export.Token);
            }

            // Only a saved project or a template PNG can reopen with editable parameters.
            // Exporting a flattened photo or movie must not erase its recovery checkpoint.
            if (!_disposed && (commit is not null || (IsDesign && !ProducesVideo)))
            {
                SavedProject = CurrentProject;
                DocumentChanged?.Invoke(this, EventArgs.Empty);
            }

            return !_disposed;
        }
        catch (OperationCanceledException) when (export.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception)
        {
            Error = _text.GetString(ProducesVideo ? "Studio_MovieFailed" : "Studio_WriteFailed");
            return false;
        }
        finally
        {
            _export = null;
            IsExporting = false;
            if (HasTimeline && !_disposed && Error is null)
            {
                QueuePreview(immediate: true);
                ResumeTimeline();
            }
            else if (Animated)
            {
                StartAnimation();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopPlayback();
        StopAnimation();
        _pending?.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _video?.Dispose();
        VideoFrames = [];
        Preview = null;
        OriginalPreview = null;
    }

    private void SetRecipe(ArtworkRecipe recipe, bool continuous = false)
    {
        if (!CanEdit || IsLocal || recipe == _recipe)
        {
            return;
        }

        recipe.Validate();
        CommitEdit(Document with { Recipe = recipe }, continuous);
    }

    private void CommitEdit(StudioState next, bool continuous = false)
    {
        if (_dragStart is null)
        {
            RecordEdit(Document);
        }

        ApplyDocument(next, immediate: !continuous);
    }

    private void ApplyDocument(StudioState next, bool immediate)
    {
        var previous = _recipe;
        var recipe = next.Recipe;
        _recipe = recipe;
        if (next.Motion != _motion)
        {
            _motion = next.Motion;
            OnPropertyChanged(nameof(Animated));
            OnPropertyChanged(nameof(ProducesVideo));
            OnPropertyChanged(nameof(Still));
            OnPropertyChanged(nameof(Speed));
            OnPropertyChanged(nameof(DurationLabel));
            OnPropertyChanged(nameof(Strength));
        }

        var couldRestoreFocusPath = CanRestoreFocusPath;
        _inactiveFocus = next.Clip is null ? default : next.InactiveFocus;
        ApplyClip(next);
        if (couldRestoreFocusPath != CanRestoreFocusPath)
        {
            OnPropertyChanged(nameof(CanRestoreFocusPath));
        }

        ApplyPhotoState(next);
        SetProperty(ref _size, next.Size, nameof(Size));
        if (previous.Pattern != recipe.Pattern)
        {
            OnPropertyChanged(nameof(Pattern));
        }

        if (previous.Palette != recipe.Palette)
        {
            HueSpectrum = CreateSpectrum(recipe.Palette);
            OnPropertyChanged(nameof(HueSpectrum));
            OnPropertyChanged(nameof(Palette));
        }

        if (previous.Hue != recipe.Hue)
        {
            OnPropertyChanged(nameof(Hue));
        }

        if (previous.Brightness != recipe.Brightness)
        {
            OnPropertyChanged(nameof(Brightness));
        }

        OnPropertyChanged(nameof(CanCompare));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        QueuePreview(immediate);
    }

    private async Task LoadThumbnailsAsync()
    {
        try
        {
            foreach (var item in Patterns)
            {
                var image = await ArtworkThumbnails.GetAsync(item.Pattern);
                if (_disposed)
                {
                    return;
                }

                item.Thumbnail = image;
            }
        }
        catch (Exception)
        {
            // Keep all designs available by name even if the thumbnail cache failed.
        }
    }

    private void QueuePreview(bool immediate)
    {
        _pending?.Cancel();
        StopPlayback();
        StopAnimation();
        Error = null;
        var request = new CancellationTokenSource();
        _pending = request;
        PreviewReady = RenderPreviewAsync(request, _recipe, _size, immediate);
    }

    private async Task RenderPreviewAsync(
        CancellationTokenSource request, ArtworkRecipe recipe, ArtworkSize size, bool immediate)
    {
        var token = request.Token;
        try
        {
            if (!immediate)
            {
                await Task.Delay(45, token);
            }

            // Keep normal edits light. A larger inspection view gets up to
            // 1920 × 1080 without changing the independent PNG output size.
            var expanded = Expanded;
            if (_clip is not null)
            {
                await RenderVideoPreviewAsync(_clip, Edits, size, request);
                return;
            }

            if (_photo is not null && _edits is { } edits)
            {
                await RenderPhotoPreviewAsync(_photo, edits, size, expanded, request);
                return;
            }

            var scaleTo = Animated ? MotionSize(size) : new ArtworkSize(
                size.Width / PreviewDivisor(size, expanded), size.Height / PreviewDivisor(size, expanded));
            var frame = Animated ? new MotionFrame(_turns, Strength) : default;
            var image = await Task.Run(() =>
                ArtworkRenderer.RenderFrame(recipe, scaleTo.Width, scaleTo.Height, frame, token), token);
            if (!_disposed && _pending == request)
            {
                Preview = image;
                if (!Animated && recipe == _original.Recipe && size == _original.Size)
                {
                    OriginalPreview = image;
                }
                else
                {
                    // The first render may have been interrupted by an immediate edit.
                    // Compare always uses the document as it was when the studio opened.
                    var initial = _original.Size;
                    var scale = PreviewDivisor(initial, expanded && !Animated);
                    if (OriginalPreview is null || OriginalPreview.PixelWidth < initial.Width / scale)
                    {
                        var original = await Task.Run(() => ArtworkRenderer.Render(
                            _original.Recipe, initial.Width / scale, initial.Height / scale, token), token);
                        if (!_disposed && _pending == request)
                        {
                            OriginalPreview = original;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!_disposed && _pending == request)
            {
                Error = _text.GetString("Studio_PreviewFailed");
            }
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                if (!token.IsCancellationRequested && Error is null)
                {
                    StartAnimation();
                }
            }

            request.Dispose();
        }
    }

    private static int PreviewDivisor(ArtworkSize size, bool expanded) =>
        expanded ? (size.Width <= 1920 ? 1 : 2) : (size.Width >= 3000 ? 4 : 2);

    private static Color ToColor(Vector3 value) => Color.FromRgb((byte)value.X, (byte)value.Y, (byte)value.Z);

    private static LinearGradientBrush CreateSpectrum(ArtworkPalette palette)
    {
        var stops = new GradientStopCollection();
        for (var angle = -180; angle <= 180; angle += 30)
        {
            stops.Add(new GradientStop(ToColor(ArtworkColors.From(palette, angle).Accent), (angle + 180) / 360d));
        }

        var brush = new LinearGradientBrush(stops, 0);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateSample(ArtworkPalette palette)
    {
        var colors = ArtworkColors.From(palette);
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(ToColor(colors.Ink), 0),
                new(ToColor(colors.Shadow), 0.22),
                new(ToColor(colors.Midtone), 0.48),
                new(ToColor(colors.Accent), 0.80),
                new(ToColor(colors.Highlight), 1),
            },
            -22);
        brush.Freeze();
        return brush;
    }
}
