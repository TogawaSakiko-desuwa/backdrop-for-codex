using System.Windows;
using System.Windows.Media;
using BackdropForCodex.App.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BackdropForCodex.App.Views;

public sealed partial class WallpaperPreviewView
{
    private static readonly DependencyPropertyKey HasMediaPreviewPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(HasMediaPreview), typeof(bool), typeof(WallpaperPreviewView),
            new PropertyMetadata(false));

    public static readonly DependencyProperty HasMediaPreviewProperty = HasMediaPreviewPropertyKey.DependencyProperty;

    public static readonly DependencyProperty IsLightPreviewProperty =
        DependencyProperty.Register(nameof(IsLightPreview), typeof(bool), typeof(WallpaperPreviewView),
            new PropertyMetadata(false, OverlayPropertyChanged));

    public static readonly DependencyProperty IsComparingProperty =
        DependencyProperty.Register(nameof(IsComparing), typeof(bool), typeof(WallpaperPreviewView),
            new PropertyMetadata(false, ComparisonChanged));

    private GeometryGroup? _glassGeometry;
    private ThemesDictionary? _previewResources;
    private ThemesDictionary? _darkPalette;
    private ThemesDictionary? _lightPalette;

    public bool HasMediaPreview => (bool)GetValue(HasMediaPreviewProperty);

    public bool IsLightPreview
    {
        get => (bool)GetValue(IsLightPreviewProperty);
        set => SetValue(IsLightPreviewProperty, value);
    }

    public bool IsComparing
    {
        get => (bool)GetValue(IsComparingProperty);
        set => SetValue(IsComparingProperty, value);
    }

    private void SetPreviewAvailable(bool available)
    {
        PreviewThemeOverlay.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        SetValue(HasMediaPreviewPropertyKey, available);
        if (!_showingStudio && !IsStudioMirror)
        {
            AnalyzeWallpaper(available);
        }
        UpdateViewport();
        if (!available)
        {
            SetCurrentValue(IsComparingProperty, false);
        }
    }

    private void UpdatePreviewThemeOverlay()
    {
        var appTheme = ApplicationThemeManager.GetAppTheme();
        var requested = SystemParameters.HighContrast || appTheme == ApplicationTheme.HighContrast
            ? ApplicationTheme.HighContrast
            : IsLightPreview ? ApplicationTheme.Light : ApplicationTheme.Dark;

        // Scope the opposite palette to the mock. The shell and the live client keep their own themes.
        var localPalette = requested == appTheme || requested == ApplicationTheme.HighContrast
            ? null
            : requested == ApplicationTheme.Light
                ? _lightPalette ??= new ThemesDictionary { Theme = ApplicationTheme.Light }
                : _darkPalette ??= new ThemesDictionary { Theme = ApplicationTheme.Dark };
        if (!ReferenceEquals(_previewResources, localPalette))
        {
            var dictionaries = PreviewCard.Resources.MergedDictionaries;
            if (_previewResources is not null)
            {
                dictionaries.Remove(_previewResources);
            }

            _previewResources = localPalette;
            if (_previewResources is not null)
            {
                dictionaries.Add(_previewResources);
            }
        }

        var overlay = PreviewThemeOverlayResolver.Resolve(
            requested,
            requested == ApplicationTheme.HighContrast ? ApplicationThemeManager.GetSystemTheme() : SystemTheme.Unknown,
            DarkOverlay,
            LightOverlay);
        PreviewThemeOverlay.Background = TintBrush(
            requested == ApplicationTheme.HighContrast ? null : Appearance, overlay.IsLight);
        PreviewThemeOverlay.Opacity = overlay.Opacity;
    }

    private static void ComparisonChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var preview = (WallpaperPreviewView)sender;
        var comparing = (bool)e.NewValue;
        preview.ComparisonSlider.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        preview.FocusInteractionSurface.Visibility = comparing || preview.StudioFrame is not null
            ? Visibility.Collapsed : Visibility.Visible;
        preview.UpdateComparisonClips();
    }

    private void ComparisonSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsComparing)
        {
            UpdateComparisonClips();
        }
    }

    // Both sides use the very same bitmap or video frame. The only moving parts
    // are the clips on the tint, glass sampling region and mock window.
    private void UpdateComparisonClips()
    {
        if (!IsComparing)
        {
            PreviewThemeOverlay.Clip = null;
            PreviewChromeLayer.Clip = null;
            GlassBlurClipHost.Clip = _glassGeometry;
            return;
        }

        var width = PreviewSurface.ActualWidth;
        var height = PreviewSurface.ActualHeight;
        var position = width * ComparisonSlider.Value;
        var visible = new Rect(position, 0, width - position, height);
        var clip = new RectangleGeometry(visible);
        clip.Freeze();
        PreviewThemeOverlay.Clip = clip;
        if (_glassGeometry is not null)
        {
            var glass = new CombinedGeometry(GeometryCombineMode.Intersect, _glassGeometry, clip);
            glass.Freeze();
            GlassBlurClipHost.Clip = glass;
        }

        visible.Offset(-PreviewChromeLayer.Margin.Left, -PreviewChromeLayer.Margin.Top);
        var panels = new RectangleGeometry(visible);
        panels.Freeze();
        PreviewChromeLayer.Clip = panels;
    }
}
