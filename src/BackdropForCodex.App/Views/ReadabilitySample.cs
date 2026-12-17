using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.Views;

/// <summary>One still image for the entire picker, including when a video is playing.</summary>
internal sealed record ReadabilitySample(ReadabilityPreset Preset, BitmapSource Image, bool Selected)
{
    private const int Width = 288;
    private const int Height = 162;
    private static readonly Rect Bounds = new(0, 0, Width, Height);

    internal static ReadabilitySample[] Create(WallpaperEditorViewModel editor, WallpaperPreviewView? preview)
    {
        var source = CaptureSource(preview);
        var light = preview?.IsLightPreview == true;
        return editor.Presets
            .Select(preset => new ReadabilitySample(preset, Render(preset, source, light), preset == editor.CurrentPreset))
            .ToArray();
    }

    internal static ReadabilitySample[] CreateForProfiles(
        IReadOnlyList<ReadabilityPreset> presets,
        IReadOnlyList<WallpaperProfile> profiles,
        MediaThumbnail? thumbnail,
        bool light)
    {
        var source = CaptureSource(null, thumbnail);
        return presets.Select(preset => new ReadabilitySample(
            preset, Render(preset, source, light), profiles.All(preset.Matches))).ToArray();
    }

    private static RenderTargetBitmap CaptureSource(
        WallpaperPreviewView? preview, MediaThumbnail? thumbnail = null)
    {
        Brush background = preview switch
        {
            _ when thumbnail is { HasImage: true } =>
                new VisualBrush(thumbnail) { Stretch = Stretch.UniformToFill },
            { HasMediaPreview: true, MediaViewport.IsVisible: true } =>
                new VisualBrush(preview.MediaViewport) { Stretch = Stretch.UniformToFill },
            { ImagePreview.Source: { } image } => new ImageBrush(image) { Stretch = Stretch.UniformToFill },
            { RidgesArt.ImageSource: { } sample } => new ImageBrush(sample) { Stretch = Stretch.UniformToFill },
            _ => new LinearGradientBrush(Color.FromRgb(99, 169, 204), Color.FromRgb(28, 31, 67), 80),
        };
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(background, null, Bounds);
        }

        return Snapshot(visual);
    }

    private static RenderTargetBitmap Render(ReadabilityPreset preset, BitmapSource source, bool light)
    {
        var backdrop = new DrawingVisual();
        using (var drawing = backdrop.RenderOpen())
        {
            drawing.DrawImage(source, Bounds);
            drawing.PushOpacity(light ? preset.LightOverlay : preset.DarkOverlay);
            drawing.DrawRectangle(light ? Brushes.White : Brushes.Black, null, Bounds);
            drawing.Pop();
        }

        var result = new DrawingVisual();
        using (var drawing = result.RenderOpen())
        {
            drawing.DrawDrawing(backdrop.Drawing);
            var panes = new GeometryGroup();
            panes.Children.Add(new RectangleGeometry(new Rect(5, 5, 60, 152), 4, 4));
            panes.Children.Add(new RectangleGeometry(new Rect(69, 5, 214, 12), 3, 3));
            panes.Children.Add(new RectangleGeometry(new Rect(190, 63, 80, 15), 5, 5));
            panes.Children.Add(new RectangleGeometry(new Rect(80, 139, 190, 18), 5, 5));
            drawing.PushClip(panes);
            if (preset.BlurPx > 0)
            {
                backdrop.Effect = new BlurEffect { Radius = preset.BlurPx * Width / WallpaperPreviewView.PreviewDesignWidth };
                drawing.DrawRectangle(new VisualBrush(backdrop), null, Bounds);
            }

            drawing.PushOpacity(preset.PanelOpacity);
            drawing.DrawRectangle(light ? Brushes.White : new SolidColorBrush(Color.FromRgb(31, 33, 36)), null, Bounds);
            drawing.Pop();
            drawing.Pop();
            var ink = light ? Brushes.Black : Brushes.White;
            drawing.PushOpacity(.56);
            drawing.DrawRoundedRectangle(ink, null, new Rect(12, 13, 26, 3), 1.5, 1.5);
            drawing.DrawRoundedRectangle(ink, null, new Rect(76, 10, 30, 2), 1, 1);
            drawing.DrawRoundedRectangle(ink, null, new Rect(80, 86, 100, 2), 1, 1);
            drawing.DrawRoundedRectangle(ink, null, new Rect(80, 92, 80, 2), 1, 1);
            drawing.DrawEllipse(ink, null, new Point(260, 148), 4, 4);
            drawing.Pop();
        }

        return Snapshot(result);
    }

    private static RenderTargetBitmap Snapshot(Visual visual)
    {
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
