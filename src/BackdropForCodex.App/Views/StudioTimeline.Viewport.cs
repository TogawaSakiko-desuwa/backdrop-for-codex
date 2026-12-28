using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class StudioTimeline
{
    private const double Gutter = 18; // Space outside the film for each trim handle.
    private static readonly double[] Intervals =
        [.01, .02, .05, .1, .2, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
    private (double Pointer, double Start)? _pan;
    private bool _updatingScale;
    private int _tiles;
    private readonly List<Rectangle> _ticks = [];
    private readonly List<TextBlock> _labels = [];
    private IReadOnlyList<ViewportFilmFrame>? _drawnViewportFilm;
    private Size _viewportFilmSize;

    internal double Zoom { get; private set; } = 1;
    internal double ViewStart { get; private set; }
    private double TrackWidth => Math.Max(1, Viewport.ActualWidth - 2 * Gutter);
    private double Duration => (DataContext as WallpaperStudioViewModel)?.SourceSeconds ?? Playhead.Maximum;
    private double MaximumZoom => Math.Clamp(Math.Ceiling(Duration * 2), 8, 256);

    private void Timeline_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var longTime = Duration >= 3600;
        TrimValues.Visibility = width >= (longTime ? 965 : 832) ? Visibility.Visible : Visibility.Collapsed;
        RangeLabel.Visibility = width >= 1020 ? Visibility.Visible : Visibility.Collapsed;
        ScaleLabel.Visibility = width >= 1020 ? Visibility.Visible : Visibility.Collapsed;
        AddLabel.Visibility = width >= (longTime ? 760 : 680) ? Visibility.Visible : Visibility.Collapsed;
        PreviousKey.Visibility = NextKey.Visibility = longTime && width < 680 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => SetViewport(Zoom, ViewStart);

    private void Fit_Click(object sender, RoutedEventArgs e) => SetViewport(1, 0);

    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is { } model)
        {
            var needle = (model.Position / model.SourceSeconds - ViewStart) * Zoom;
            ZoomAt(sender == ZoomIn ? 2 : .5, needle is >= 0 and <= 1 ? needle : .5);
        }
    }

    private void Viewport_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Editor is null || _gesture is not null || _pan is not null)
        {
            return;
        }

        var steps = e.Delta / 120d;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            PanBy(-steps * .15);
        }
        else
        {
            ZoomAt(Math.Pow(2, steps / 2), (e.GetPosition(Viewport).X - Gutter) / TrackWidth);
        }

        e.Handled = true;
    }

    private void Viewport_Down(object sender, MouseButtonEventArgs e)
    {
        if (Zoom > 1 && e.ChangedButton == MouseButton.Middle && _gesture is null && Viewport.CaptureMouse())
        {
            _pan = (e.GetPosition(Viewport).X, ViewStart);
            Viewport.ForceCursor = true;
            Viewport.Cursor = Cursors.ScrollWE;
            QueueViewportFilm();
            e.Handled = true;
        }
    }

    private void Viewport_Move(object sender, MouseEventArgs e)
    {
        if (_pan is { } anchor)
        {
            SetViewport(Zoom, anchor.Start + (anchor.Pointer - e.GetPosition(Viewport).X) / (TrackWidth * Zoom));
            e.Handled = true;
        }
    }

    private void Viewport_Up(object sender, MouseButtonEventArgs e)
    {
        if (_pan is not null && e.ChangedButton == MouseButton.Middle)
        {
            FinishPan();
            e.Handled = true;
        }
    }

    private void Viewport_CaptureLost(object sender, MouseEventArgs e)
    {
        if (_pan is not null && !Viewport.IsMouseCaptured)
        {
            FinishPan();
        }
    }

    private void FinishPan()
    {
        if (_pan is null)
        {
            return;
        }

        _pan = null;
        Viewport.ForceCursor = false;
        Viewport.Cursor = null;
        if (Viewport.IsMouseCaptured)
        {
            Viewport.ReleaseMouseCapture();
        }

        QueueViewportFilm();
    }

    // ViewStart and Zoom are relative to the complete source. Resizing the window
    // preserves the same span and every scrub still uses real source seconds.
    internal void ZoomAt(double factor, double pointer)
    {
        var next = Math.Clamp(Zoom * factor, 1, MaximumZoom);
        var fixedPoint = Math.Clamp(pointer, 0, 1);
        SetViewport(next, ViewStart + fixedPoint * (1 / Zoom - 1 / next));
    }

    internal void PanBy(double portion) => SetViewport(Zoom, ViewStart + portion / Zoom);

    private void Reveal(double position)
    {
        if (position < ViewStart || position > ViewStart + 1 / Zoom)
        {
            SetViewport(Zoom, position - .5 / Zoom);
        }
    }

    private void SetViewport(double zoom, double start)
    {
        if (Rail is null || Overview is null)
        {
            return;
        }

        Zoom = Math.Clamp(zoom, 1, MaximumZoom);
        ViewStart = Math.Clamp(start, 0, 1 - 1 / Zoom);
        _updatingScale = true;
        try
        {
            Rail.Width = TrackWidth * Zoom + 2 * Gutter;
            Canvas.SetLeft(Rail, -ViewStart * TrackWidth * Zoom);
            ZoomIn.IsEnabled = Zoom < MaximumZoom;
            ZoomOut.IsEnabled = Fit.IsEnabled = Zoom > 1;
            ScaleLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{Zoom:0.#}×");
            Overview.Visibility = Zoom > 1 ? Visibility.Visible : Visibility.Collapsed;
            Overview.ViewportSize = 1 / Zoom;
            Overview.Maximum = 1 - 1 / Zoom;
            Overview.LargeChange = .8 / Zoom;
            Overview.SmallChange = .1 / Zoom;
            Overview.Value = ViewStart;
        }
        finally
        {
            _updatingScale = false;
        }

        UpdateScale();
    }

    private void Overview_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updatingScale)
        {
            SetViewport(Zoom, e.NewValue);
        }
    }

    private void UpdateScale()
    {
        var duration = Duration;
        if (duration <= 0 || Viewport.ActualWidth <= 2 * Gutter)
        {
            return;
        }

        var span = TrackWidth * Zoom;
        // Keep the overview usable while the current viewport is being sampled.
        var tiles = Math.Max(1, (int)Math.Round(span / 900));
        if (_tiles != tiles)
        {
            Resources["TileViewport"] = new Rect(0, 0, 1d / tiles, 1);
            _tiles = tiles;
        }

        QueueViewportFilm();
        DrawViewportFilm();

        var spacing = duration * 95 / span;
        var interval = Intervals.FirstOrDefault(t => t >= spacing, Math.Ceiling(spacing / 3600) * 3600);
        var first = (int)Math.Floor(ViewStart * duration / interval);
        var last = (int)Math.Ceiling((ViewStart + 1 / Zoom) * duration / interval);
        var tickCount = 0;
        var labelCount = 0;
        for (var i = first; i <= last; i++)
        {
            var major = i * interval;
            for (var part = 0; part < 5; part++)
            {
                var time = major + interval * part / 5;
                var offset = (time / duration - ViewStart) * span;
                if (offset < -Gutter || offset > TrackWidth + Gutter || time > duration)
                {
                    continue;
                }

                var x = time / duration * span;
                var tick = RulerElement(_ticks, tickCount++, static () =>
                {
                    var mark = new Rectangle { Width = 1 };
                    mark.SetResourceReference(Shape.FillProperty, "TextFillColorSecondaryBrush");
                    return mark;
                });
                tick.Height = part == 0 ? 8 : 4;
                tick.Opacity = part == 0 ? 1 : .6;
                Canvas.SetLeft(tick, x);
                Canvas.SetTop(tick, 20 - tick.Height);
                if (part != 0 || offset < -1 || offset + 68 > TrackWidth + Gutter)
                {
                    continue;
                }

                var value = TimelineClock.Format(time);
                var text = RulerElement(_labels, labelCount++, static () =>
                {
                    var label = new TextBlock { FontSize = 12 };
                    label.SetResourceReference(ForegroundProperty, "TextFillColorSecondaryBrush");
                    return label;
                });
                text.Text = interval < 1 ? value : value[..^3];
                Canvas.SetLeft(text, x + 5);
            }
        }

        for (var i = tickCount; i < _ticks.Count; i++)
        {
            _ticks[i].Visibility = Visibility.Collapsed;
        }

        for (var i = labelCount; i < _labels.Count; i++)
        {
            _labels[i].Visibility = Visibility.Collapsed;
        }
    }

    // Pool only the visible ruler's high-water mark, independent of source length.
    private T RulerElement<T>(List<T> pool, int index, Func<T> create) where T : FrameworkElement
    {
        if (index == pool.Count)
        {
            var item = create();
            pool.Add(item);
            Ruler.Children.Add(item);
        }

        pool[index].Visibility = Visibility.Visible;
        return pool[index];
    }

    private void QueueViewportFilm()
    {
        if (IsLoaded && Viewport.ActualWidth > 2 * Gutter &&
            DataContext is WallpaperStudioViewModel { IsVideo: true } model)
        {
            var span = TrackWidth * Zoom;
            var plan = Zoom > 1
                ? ViewportFilmPlan.Create(model.VideoDuration, ViewStart - Gutter / span,
                    Viewport.ActualWidth / span, Viewport.ActualWidth)
                : (ViewportFilmPlan?)null;
            model.SetTimelineViewport(plan, _pan is not null);
        }
    }

    private void DrawViewportFilm()
    {
        if (ViewportFrames is null)
        {
            return;
        }

        var model = DataContext as WallpaperStudioViewModel;
        var frames = Zoom > 1 ? model?.ViewportFilm : null;
        var size = new Size(TrackWidth * Zoom, Film.ActualHeight);
        if (ReferenceEquals(_drawnViewportFilm, frames) && _viewportFilmSize == size)
        {
            return;
        }

        _viewportFilmSize = size;
        _drawnViewportFilm = frames;
        var count = frames?.Count ?? 0;
        if (ViewportFrames.Children.Count > count)
        {
            ViewportFrames.Children.RemoveRange(count, ViewportFrames.Children.Count - count);
        }

        if (frames is null || model is null || model.VideoDuration.Ticks <= 0)
        {
            return;
        }

        var scale = size.Width / model.VideoDuration.Ticks;
        for (var i = 0; i < frames.Count; i++)
        {
            if (i == ViewportFrames.Children.Count)
            {
                var cell = new Border();
                RenderOptions.SetBitmapScalingMode(cell, BitmapScalingMode.HighQuality);
                ViewportFrames.Children.Add(cell);
            }

            var tile = (Border)ViewportFrames.Children[i];
            var frame = frames[i];
            if (tile.Background is not ImageBrush current || !ReferenceEquals(current.ImageSource, frame.Image))
            {
                var brush = new ImageBrush(frame.Image) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                tile.Background = brush;
            }

            Canvas.SetLeft(tile, frame.Slot.Start * scale);
            tile.Width = (frame.Slot.End - frame.Slot.Start) * scale;
            tile.Height = size.Height;
        }
    }

    private void DetachViewportFilm(object? context)
    {
        if (context is WallpaperStudioViewModel { IsVideo: true } model)
        {
            model.DetachTimelineViewport();
        }

        ViewportFrames?.Children.Clear();
        _drawnViewportFilm = null;
    }
}
