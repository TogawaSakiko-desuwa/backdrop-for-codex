using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.Views;

public sealed partial class WallpaperPreviewView
{
    public static readonly DependencyProperty AppearanceProperty =
        DependencyProperty.Register(nameof(Appearance), typeof(WallpaperAppearance), typeof(WallpaperPreviewView),
            new PropertyMetadata(null, AppearanceChanged));

    public static readonly DependencyProperty SharedBlurProperty =
        DependencyProperty.Register(nameof(SharedBlur), typeof(double), typeof(WallpaperPreviewView),
            new PropertyMetadata(14d, AppearanceChanged));

    public WallpaperAppearance? Appearance
    {
        get => (WallpaperAppearance?)GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    public double SharedBlur
    {
        get => (double)GetValue(SharedBlurProperty);
        set => SetValue(SharedBlurProperty, value);
    }

    private static void AppearanceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var view = (WallpaperPreviewView)sender;
        if (e.Property == AppearanceProperty)
        {
            view.UpdatePreviewThemeOverlay();
        }

        view.ScheduleGlassClipUpdate();
    }

    internal static Brush TintBrush(WallpaperAppearance? appearance, bool light)
    {
        if ((light ? appearance?.LightTint : appearance?.DarkTint) is not { } rgb)
        {
            return light ? Brushes.White : Brushes.Black;
        }

        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    // All radii read from the same image or video decoder. Allocate extra layers only
    // for distinct non-zero overrides, retaining the single-layer default preview.
    private void UpdateBlurLayers(Dictionary<double, GeometryGroup> groups)
    {
        GlassBlurVisual.Clip = groups.Count <= 1 ? null : groups.GetValueOrDefault(SharedBlur);
        GlassBlurVisual.Visibility = groups.ContainsKey(SharedBlur) ? Visibility.Visible : Visibility.Collapsed;
        var children = GlassBlurClipHost.Children;
        var index = 1;
        foreach (var (radius, shape) in groups)
        {
            if (radius == SharedBlur || radius == 0)
            {
                continue;
            }

            if (index >= children.Count)
            {
                children.Add(new Rectangle
                {
                    Fill = new VisualBrush(BackdropSource) { Stretch = Stretch.Fill },
                    Effect = new BlurEffect { RenderingBias = RenderingBias.Performance },
                });
            }

            var layer = (Rectangle)children[index++];
            layer.Clip = shape;
            ((BlurEffect)layer.Effect).Radius = radius;
        }

        if (children.Count > index)
        {
            children.RemoveRange(index, children.Count - index);
        }
    }

    private void AnalyzeWallpaper(bool available)
    {
        if (DataContext is not WallpaperEditorViewModel editor)
        {
            return;
        }

        if (!available || (ImagePreview.Source is null && !(_previewMediaReady && IsCurrentVideo)))
        {
            editor.SetRecommendation(null);
            return;
        }

        const int width = 32, height = 18;
        try
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                var rect = new Rect(0, 0, width, height);
                if (ImagePreview.Source is { } image)
                {
                    context.DrawImage(image, rect);
                }
                else
                {
                    context.DrawRectangle(new VisualBrush(VideoPreview) { Stretch = Stretch.Fill }, null, rect);
                }
            }

            var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var pixels = new byte[width * height * 4];
            new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
            editor.SetRecommendation(ReadabilityRecommendation.Estimate(pixels));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or COMException or NotSupportedException)
        {
            editor.SetRecommendation(null);
        }
    }
}
