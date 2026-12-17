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

internal sealed class WallpaperStudioViewModel : ObservableObject, IDisposable
{
    private readonly IAppTextProvider _text;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pending;
    private BitmapSource? _preview;
    private string? _error;
    private ArtworkRecipe _recipe;
    private ArtworkSize _size;
    private bool _exporting;
    private bool _disposed;

    internal WallpaperStudioViewModel(IAppTextProvider text, ArtworkRecipe recipe, ArtworkSize size)
    {
        _text = text;
        _recipe = recipe;
        _size = size;
        Patterns = Enum.GetValues<ArtworkPattern>()
            .Select(pattern => new StudioPatternChoice(pattern, text.GetString($"Studio_Pattern_{pattern}")))
            .ToArray();
        Palettes = Enum.GetValues<ArtworkPalette>()
            .Select(palette => new StudioPaletteChoice(
                palette, text.GetString($"Studio_Palette_{palette}"), CreateSample(palette)))
            .ToArray();
        ThumbnailsReady = LoadThumbnailsAsync();
        QueuePreview(immediate: true);
    }

    public IReadOnlyList<StudioPatternChoice> Patterns { get; }

    public IReadOnlyList<StudioPaletteChoice> Palettes { get; }

    public IReadOnlyList<ArtworkSize> Sizes { get; } = ArtworkSize.Sizes;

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
            var ratio = _size.Ratio;
            if (CanEdit && Sizes.Contains(value) && SetProperty(ref _size, value) &&
                Math.Abs(ratio - _size.Ratio) > 0.0001)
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

    public bool CanEdit => !_disposed && !IsExporting;

    internal ArtworkRecipe Recipe => _recipe;

    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    internal Task ThumbnailsReady { get; }

    internal void Vary() => SetRecipe(_recipe with { Variation = (_recipe.Variation + 1) % ArtworkRecipe.VariationCount });

    internal void Reset() => SetRecipe(ArtworkRecipe.For(_recipe.Pattern));

    internal async Task<bool> ExportAsync(string fileName, bool overwrite)
    {
        if (!CanEdit)
        {
            return false;
        }

        IsExporting = true;
        Error = null;
        try
        {
            await ArtworkExporter.ExportPngAsync(fileName, _recipe, _size, overwrite, _lifetime.Token);
            return !_disposed;
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return false;
        }
        catch (Exception)
        {
            Error = _text.GetString("Studio_WriteFailed");
            return false;
        }
        finally
        {
            IsExporting = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pending?.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
        Preview = null;
    }

    private void SetRecipe(ArtworkRecipe recipe, bool continuous = false)
    {
        if (!CanEdit || recipe == _recipe)
        {
            return;
        }

        recipe.Validate();
        var previous = _recipe;
        _recipe = recipe;
        if (previous.Pattern != recipe.Pattern)
        {
            OnPropertyChanged(nameof(Pattern));
        }

        if (previous.Palette != recipe.Palette)
        {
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

        QueuePreview(immediate: !continuous);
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

            // All offered resolutions are divisible by four. Limit previews to about
            // one megapixel while preserving the exact export aspect ratio.
            var divisor = size.Width >= 3000 ? 4 : 2;
            var image = await Task.Run(() =>
                ArtworkRenderer.Render(recipe, size.Width / divisor, size.Height / divisor, token), token);
            if (!_disposed && _pending == request)
            {
                Preview = image;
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
            }

            request.Dispose();
        }
    }

    private static LinearGradientBrush CreateSample(ArtworkPalette palette)
    {
        static Color ToColor(Vector3 value) => Color.FromRgb((byte)value.X, (byte)value.Y, (byte)value.Z);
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
