using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public sealed class TimelineClock : IValueConverter
{
    internal static string Format(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
        {
            return "–";
        }

        var ticks = (long)Math.Round(seconds * 100, MidpointRounding.AwayFromZero);
        var minutes = ticks / 6000;
        return minutes < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{ticks / 100 % 60:00}.{ticks % 100:00}")
            : string.Create(CultureInfo.InvariantCulture,
                $"{minutes / 60}:{minutes % 60:00}:{ticks / 100 % 60:00}.{ticks % 100:00}");
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double seconds ? Format(seconds) : "–";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class StudioTimeline : UserControl
{
    private sealed record Gesture(WallpaperStudioViewModel Model, Slider Target, double Offset, int KeyIndex);

    private Gesture? _gesture;

    public StudioTimeline()
    {
        InitializeComponent();
    }

    private WallpaperStudioViewModel? Editor => DataContext is WallpaperStudioViewModel
    { HasTimeline: true, CanEdit: true, SourceSeconds: > 0 } model ? model : null;

    internal void FocusTimeline()
    {
        if (Rail.IsVisible)
        {
            Playhead.Focus();
        }
        else
        {
            PlayButton.Focus();
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is { } model)
        {
            model.Playing = !model.Playing;
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => Editor?.ResetTrim();

    private void Film_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Film.Clip = new RectangleGeometry(new Rect(e.NewSize), 4, 4);
        UpdateRange();
        UpdateScale();
    }

    private void Trim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateRange();

    private void UpdateRange()
    {
        if (Film is null || EndGrip is null || Film.ActualWidth <= 0 ||
            DataContext is not WallpaperStudioViewModel { HasTimeline: true, SourceSeconds: > 0 } model)
        {
            return;
        }

        var scale = Film.ActualWidth / model.SourceSeconds;
        Before.Width = model.TrimStart * scale;
        After.Width = (model.SourceSeconds - model.TrimEnd) * scale;
        SelectedRange.Margin = new Thickness(Before.Width, 0, After.Width, 0);
        DrawKeys();
    }

    private void Rail_Pressed(object sender, MouseButtonEventArgs e)
    {
        if (Editor is null || Film.ActualWidth <= 0 || !Rail.CaptureMouse())
        {
            return;
        }

        e.Handled = true;
        BeginScrub(e.GetPosition(Film));
    }

    private void Rail_Moved(object sender, MouseEventArgs e)
    {
        if (_gesture is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            ScrubTo(e.GetPosition(Film).X);
            e.Handled = true;
        }
    }

    private void Rail_Released(object sender, MouseButtonEventArgs e)
    {
        if (_gesture is not null)
        {
            ScrubTo(e.GetPosition(Film).X);
            FinishScrub();
            e.Handled = true;
        }
    }

    private void Rail_CaptureLost(object sender, MouseEventArgs e)
    {
        if (!Rail.IsMouseCaptured)
        {
            FinishScrub();
        }
    }

    private void Timeline_Loaded(object sender, RoutedEventArgs e)
    {
        Attach(DataContext);
        UpdateRange();
        UpdateScale();
    }

    private void Timeline_Unloaded(object sender, RoutedEventArgs e)
    {
        FinishScrub();
        FinishPan();
        DetachViewportFilm(DataContext);
        Detach(DataContext);
    }

    private void Timeline_ContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        FinishScrub();
        FinishPan();
        DetachViewportFilm(e.OldValue);
        Detach(e.OldValue);
        if (IsLoaded)
        {
            Attach(e.NewValue);
        }

        SetViewport(1, 0);
        UpdateRange();
    }

    private void Attach(object? context)
    {
        if (context is WallpaperStudioViewModel model)
        {
            model.PropertyChanged -= EditorChanged;
            model.PropertyChanged += EditorChanged;
        }
    }

    private void Detach(object? context)
    {
        if (context is WallpaperStudioViewModel model)
        {
            model.PropertyChanged -= EditorChanged;
        }
    }

    private void EditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(WallpaperStudioViewModel.ViewportFilm):
                DrawViewportFilm();
                break;
            case nameof(WallpaperStudioViewModel.SourceSeconds):
                SetViewport(1, 0);
                UpdateRange();
                break;
            case nameof(WallpaperStudioViewModel.FocusKeys):
                DrawKeys();
                break;
            case nameof(WallpaperStudioViewModel.SelectedKeyIndex):
                HighlightKey();
                break;
            case nameof(WallpaperStudioViewModel.Position):
                if (_gesture is null && _pan is null && Zoom > 1 && Editor is { } model)
                {
                    Reveal(model.Position / model.SourceSeconds);
                }

                break;
        }
    }

    // Capture at rail level before WPF starts a Thumb drag. Use absolute pointer
    // coordinates so a skipped frame or a clamp at the opposite grip causes no drift.
    internal void BeginScrub(Point point)
    {
        if (Editor is not { } model || Film.ActualWidth <= 0 || _gesture is not null)
        {
            return;
        }

        var scale = Film.ActualWidth / model.SourceSeconds;
        var start = model.TrimStart * scale;
        var end = model.TrimEnd * scale;
        // Trim handles end above the keyframe lane, including at the exact in/out points.
        var onStrip = model.IsVideo && point.Y >= 0 && point.Y <= Film.ActualHeight &&
            (!model.HasFocusKeys || point.Y < Film.ActualHeight - KeyBand.Height);
        var key = HitKey(model, point);
        var target = onStrip && point.X < start && point.X >= start - Film.Margin.Left ? StartGrip
            : onStrip && point.X > end && point.X <= end + Film.Margin.Right ? EndGrip : Playhead;
        if (key >= 0)
        {
            _gesture = new(model, Playhead, point.X - KeyCenter(model, key), key);
            Playhead.Focus();
            model.SelectFocusKey(key);
            model.BeginAdjustment();
            return;
        }

        var offset = target == StartGrip ? point.X - start : target == EndGrip ? point.X - end : 0;
        _gesture = new(model, target, offset, -1);
        target.Focus();
        model.Playing = false;
        if (target != Playhead)
        {
            model.BeginAdjustment();
        }

        ScrubTo(point.X);
    }

    internal void ScrubTo(double x)
    {
        if (_gesture is { } gesture && Editor == gesture.Model && Film.ActualWidth > 0)
        {
            var seconds = (x - gesture.Offset) / Film.ActualWidth * gesture.Model.SourceSeconds;
            if (gesture.KeyIndex >= 0)
            {
                var span = gesture.Model.TrimEnd - gesture.Model.TrimStart;
                gesture.Model.MoveFocusKey(gesture.KeyIndex, (seconds - gesture.Model.TrimStart) / span);
            }
            else
            {
                MoveTo(gesture.Model, gesture.Target, seconds);
            }
        }
    }

    internal void FinishScrub()
    {
        if (_gesture is not { } gesture)
        {
            return;
        }

        _gesture = null;
        if (Rail.IsMouseCaptured)
        {
            Rail.ReleaseMouseCapture();
        }

        if (gesture.Target != Playhead || gesture.KeyIndex >= 0)
        {
            gesture.Model.EndAdjustment();
        }
    }

    private void MoveTo(WallpaperStudioViewModel model, Slider target, double seconds)
    {
        seconds = Math.Clamp(seconds, 0, model.SourceSeconds);
        if (target == StartGrip)
        {
            model.TrimStart = seconds;
            seconds = model.TrimStart;
        }
        else if (target == EndGrip)
        {
            model.TrimEnd = seconds;
            seconds = model.TrimEnd;
        }

        // Always preview the accepted trim boundary, including minimum-length clamps.
        model.Position = seconds;
    }

    private void Rail_KeyDown(object sender, KeyEventArgs e)
    {
        if (Editor is not { } model || e.OriginalSource is not Slider target || _gesture is not null)
        {
            return;
        }

        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
            {
                model.Playing = !model.Playing;
            }

            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Insert or Key.Delete)
        {
            if (!e.IsRepeat && e.Key == Key.Insert)
            {
                model.AddFocusKey();
            }
            else if (!e.IsRepeat)
            {
                model.RemoveFocusKey();
            }

            e.Handled = true;
            return;
        }

        var step = Keyboard.Modifiers switch
        {
            ModifierKeys.Control => 0.01,
            ModifierKeys.Shift => target.LargeChange,
            ModifierKeys.None => target.SmallChange,
            _ => 0,
        };
        var next = e.Key switch
        {
            Key.Left or Key.Down => target.Value - step,
            Key.Right or Key.Up => target.Value + step,
            Key.PageDown => target.Value - target.LargeChange,
            Key.PageUp => target.Value + target.LargeChange,
            Key.Home => 0,
            Key.End => model.SourceSeconds,
            _ => double.NaN,
        };
        if (!double.IsNaN(next) && step > 0)
        {
            model.Playing = false;
            MoveTo(model, target, next);
            e.Handled = true;
        }
    }
}
