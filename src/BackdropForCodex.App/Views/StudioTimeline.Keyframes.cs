using System.Windows;
using System.Windows.Controls;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class StudioTimeline
{
    private void AddKey_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { } model)
        {
            return;
        }

        if (model.HasFocusKeys)
        {
            model.AddFocusKey();
        }
        else
        {
            model.CreateFocusPath();
        }
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e) => Editor?.RemoveFocusKey();

    private void JumpKey_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is not { HasFocusKeys: true } model)
        {
            return;
        }

        var count = model.FocusKeys.Count;
        var next = sender == NextKey;
        var index = model.SelectedKeyIndex;
        if (index >= 0)
        {
            model.SelectFocusKey((index + (next ? 1 : count - 1)) % count);
            return;
        }

        var phase = (model.Position - model.TrimStart) / (model.TrimEnd - model.TrimStart);
        var after = 0;
        while (after < count && model.FocusKeys[after].Position <= phase)
        {
            after++;
        }

        model.SelectFocusKey((after + (next ? 0 : count - 1)) % count);
    }

    private double KeyCenter(WallpaperStudioViewModel model, int index) =>
        KeySeconds(model, index) * Film.ActualWidth / model.SourceSeconds;

    private static double KeySeconds(WallpaperStudioViewModel model, int index) =>
        model.TrimStart + model.FocusKeys[index].Position * (model.TrimEnd - model.TrimStart);

    private int HitKey(WallpaperStudioViewModel model, Point point)
    {
        if (point.Y < Film.ActualHeight - KeyBand.Height || point.Y > Film.ActualHeight)
        {
            return -1;
        }

        var best = -1;
        var radius = 10d;
        for (var i = 0; i < model.FocusKeys.Count; i++)
        {
            var distance = Math.Abs(KeyCenter(model, i) - point.X);
            if (distance <= radius)
            {
                best = i;
                radius = distance;
            }
        }

        return best;
    }

    private void DrawKeys()
    {
        if (DataContext is not WallpaperStudioViewModel { HasTimeline: true } model || Keys is null)
        {
            return;
        }

        KeyBand.Visibility = model.HasFocusKeys ? Visibility.Visible : Visibility.Collapsed;
        while (Keys.Children.Count > model.FocusKeys.Count)
        {
            Keys.Children.RemoveAt(Keys.Children.Count - 1);
        }

        for (var i = 0; i < model.FocusKeys.Count; i++)
        {
            if (Keys.Children.Count <= i)
            {
                var key = new Button { Style = (Style)FindResource("Diamond") };
                key.Click += Key_Click;
                Keys.Children.Add(key);
            }

            var marker = (Button)Keys.Children[i];
            marker.ToolTip = TimelineClock.Format(KeySeconds(model, i));
            Canvas.SetLeft(marker, KeyCenter(model, i) - marker.Width / 2);
        }

        HighlightKey();
    }

    private void Key_Click(object sender, RoutedEventArgs e) =>
        Editor?.SelectFocusKey(Keys.Children.IndexOf((Button)sender));

    private void HighlightKey()
    {
        if (DataContext is not WallpaperStudioViewModel model)
        {
            return;
        }

        var index = model.SelectedKeyIndex;
        for (var i = 0; i < Keys.Children.Count; i++)
        {
            var marker = (Button)Keys.Children[i];
            marker.Tag = i == index ? "selected" : null;
            Panel.SetZIndex(marker, i == index ? 1 : 0);
        }
    }
}
