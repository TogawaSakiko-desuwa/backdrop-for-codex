using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class WallpaperStudioView
{
    private static readonly DependencyPropertyDescriptor ComparePressed =
        DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));

    private void CompareChanged(object? sender, EventArgs e) => Model.ShowOriginalVideo(CompareButton.IsPressed);

    private void FocusMotion_Click(object sender, RoutedEventArgs e)
    {
        Model.SetMovingFocus(sender == MovingButton);
        Model.FocusMode = true;
    }

    private void FocusPoint_Click(object sender, RoutedEventArgs e)
    {
        Model.FocusMode = true;
        Model.SelectFocusPoint(sender == TurnPointButton);
    }

    private void Recenter_Click(object sender, RoutedEventArgs e) => Model.SetFocusPosition(50, 50);

    private void FocusModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Model.FocusMode) && Model.FocusMode && Model.HasTimeline)
        {
            AnimationTab.IsChecked = true;
        }

        if (e.PropertyName is nameof(Model.FocusPosition) or nameof(Model.FocusMode) or nameof(Model.FocusKeys))
        {
            UpdateFocusOverlay();
        }
    }

    private void FocusOverlay_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFocusOverlay();

    private void UpdateFocusOverlay()
    {
        if (DataContext is not WallpaperStudioViewModel { FocusMode: true } model)
        {
            return;
        }

        // Use the image surface, excluding the letterbox around portrait and ultrawide crops.
        var width = FocusOverlay.ActualWidth;
        var height = FocusOverlay.ActualHeight;
        var current = model.FocusPosition;
        FocusPath.X1 = width * current.X;
        FocusPath.Y1 = height * current.Y;
        Canvas.SetLeft(CurrentPoint, FocusPath.X1 - CurrentPoint.Width / 2);
        Canvas.SetTop(CurrentPoint, FocusPath.Y1 - CurrentPoint.Height / 2);
        if (model.HasFocusKeys)
        {
            DrawFocusPath(model, width, height);
        }
        else if (model.Clip is { MoveFocus: true } clip)
        {
            FocusPath.X2 = width * (model.EndFocusSelected ? model.Edits.FocusX : clip.EndX) / 100;
            FocusPath.Y2 = height * (model.EndFocusSelected ? model.Edits.FocusY : clip.EndY) / 100;
            Canvas.SetLeft(SecondPoint, FocusPath.X2 - SecondPoint.Width / 2);
            Canvas.SetTop(SecondPoint, FocusPath.Y2 - SecondPoint.Height / 2);
        }
    }

    private void DrawFocusPath(WallpaperStudioViewModel model, double width, double height)
    {
        KeyDots.Children.Clear();
        var path = new Polyline
        {
            Stroke = Brushes.White,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 3, 3 },
        };
        KeyDots.Children.Add(path);
        for (var i = 0; i < model.FocusKeys.Count; i++)
        {
            var key = model.FocusKeys[i];
            var pos = new Point(key.X * width / 100, key.Y * height / 100);
            path.Points.Add(pos);
            if (i == model.SelectedKeyIndex)
            {
                continue;
            }

            var marker = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(190, 12, 18, 26)),
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(System.Globalization.CultureInfo.CurrentCulture),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    Foreground = Brushes.White,
                },
            };
            Canvas.SetLeft(marker, pos.X - 11);
            Canvas.SetTop(marker, pos.Y - 11);
            KeyDots.Children.Add(marker);
        }
    }

    private bool SelectCanvasKey(Point point)
    {
        for (var i = Model.FocusKeys.Count - 1; i >= 0; i--)
        {
            var key = Model.FocusKeys[i];
            var location = new Point(key.X * FocusOverlay.ActualWidth / 100, key.Y * FocusOverlay.ActualHeight / 100);
            if ((location - point).Length < 14)
            {
                Model.SelectFocusKey(i);
                return true;
            }
        }

        return false;
    }

    private void PickFocus(Point position)
    {
        static int Percent(double value, double length) =>
            (int)Math.Round(100 * Math.Clamp(value / Math.Max(1, length), 0, 1));

        Model.SetFocusPosition(Percent(position.X, FocusOverlay.ActualWidth), Percent(position.Y, FocusOverlay.ActualHeight));
    }
}
