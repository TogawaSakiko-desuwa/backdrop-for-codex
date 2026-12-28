using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.Views;

public sealed class StudioOptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public partial class WallpaperStudioView
{
    private void Inspector_Changed(object sender, RoutedEventArgs e) => PaletteScroll?.ScrollToTop();

    private void Effect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string option } && Enum.TryParse<PhotoEffect>(option, out var effect))
        {
            Model.SelectEffect(effect);
        }
    }

    private void Loop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string option } && Enum.TryParse<LoopMode>(option, out var loop))
        {
            Model.SelectLoop(loop);
        }
    }

    private void ChooseFocus_Click(object sender, RoutedEventArgs e)
    {
        Model.FocusMode = true;
        Model.Playing = false;
    }

    private void Keys_Click(object sender, RoutedEventArgs e)
    {
        Model.CreateFocusPath();
        Model.FocusMode = true;
        Model.Playing = false;
    }

    private void KeyStep_Click(object sender, RoutedEventArgs e)
    {
        var keys = Model.FocusKeys;
        if (keys.Count == 0)
        {
            return;
        }

        var next = sender == NextKey;
        var index = Model.SelectedKeyIndex;
        if (index < 0)
        {
            var phase = (Model.Position - Model.TrimStart) / (Model.TrimEnd - Model.TrimStart);
            var following = keys.TakeWhile(k => k.Position < phase).Count();
            index = next ? following : following - 1;
        }
        else
        {
            index += next ? 1 : -1;
        }

        Model.SelectFocusKey((index + keys.Count) % keys.Count);
    }
}
