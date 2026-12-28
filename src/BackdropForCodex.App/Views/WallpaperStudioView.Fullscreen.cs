using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace BackdropForCodex.App.Views;

public partial class WallpaperStudioView
{
    private Window? _fullscreen;

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ShowFullscreen();

    internal FrameworkElement CreateFullscreenSurface()
    {
        var preview = new Binding(nameof(Model.Preview)) { Source = Model, Mode = BindingMode.OneWay };
        if (WorkspaceMode.IsChecked == true)
        {
            var mock = new WallpaperPreviewView
            {
                DataContext = StudioMock.DataContext,
                IsStudioMirror = true,
                IsLightPreview = StudioMock.IsLightPreview,
                SurfaceMinimumHeight = 0,
                IsHitTestVisible = false,
            };
            foreach (var property in new[] { WallpaperPreviewView.FitProperty, WallpaperPreviewView.FocusXProperty,
                WallpaperPreviewView.FocusYProperty, WallpaperPreviewView.AppearanceProperty, WallpaperPreviewView.SharedBlurProperty,
                WallpaperPreviewView.DarkOverlayProperty, WallpaperPreviewView.LightOverlayProperty })
            {
                mock.SetBinding(property, new Binding(property.Name) { Source = StudioMock, Mode = BindingMode.OneWay });
            }

            mock.SelectViewport(StudioMock.SelectedViewport);
            mock.SetBinding(WallpaperPreviewView.StudioFrameProperty, preview);
            return new AspectRatioDecorator { Ratio = mock.ViewportRatio, Child = mock };
        }

        var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        image.SetBinding(Image.SourceProperty, preview);
        return image;
    }

    private void ShowFullscreen()
    {
        if (_window is null || _fullscreen is not null || !Model.CanEdit)
        {
            return;
        }

        CreateFullscreenWindow(_window).Show();
    }

    internal Window CreateFullscreenWindow(Window owner)
    {
        var model = Model;
        var wasExpanded = model.Expanded;
        var wasPlaying = model.Playing;
        var screen = new Window
        {
            Style = null,
            Owner = owner,
            Title = owner.Title,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = 640,
            Height = 360,
            ShowInTaskbar = false,
            Background = Brushes.Black,
            Cursor = Cursors.None,
            Content = CreateFullscreenSurface(),
        };
        _fullscreen = screen;
        screen.Loaded += (_, _) =>
        {
            // Maximize after positioning, on the monitor containing the studio.
            screen.WindowState = WindowState.Maximized;
            model.Expanded = true;
            model.Playing = true;
        };
        screen.PreviewKeyDown += (_, key) =>
        {
            if (key.Key is Key.Escape or Key.F11)
            {
                key.Handled = true;
                if (!key.IsRepeat)
                {
                    screen.Close();
                }
            }
            else if (key.Key == Key.Space && model.HasTimeline)
            {
                key.Handled = true;
                if (!key.IsRepeat)
                {
                    model.Playing = !model.Playing;
                }
            }
        };
        screen.MouseLeftButtonDown += (_, click) =>
        {
            if (click.ClickCount == 2)
            {
                screen.Close();
            }
        };
        screen.Closed += (_, _) =>
        {
            _fullscreen = null;
            model.Expanded = wasExpanded;
            model.Playing = wasPlaying && IsLoaded && IsVisible;
            if (IsLoaded && IsVisible)
            {
                FullscreenButton.Focus();
            }
        };
        return screen;
    }
}
