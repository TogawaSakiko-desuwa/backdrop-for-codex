using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class WallpaperInspectorView
{
    private static readonly int[] DarkColors =
        [0x000000, 0x141820, 0x10243D, 0x003833, 0x30214A, 0x441C29,
         0x353639, 0x243855, 0x005065, 0x285232, 0x593457, 0x65412C];
    private static readonly int[] LightColors =
        [0xffffff, 0xEDF0F5, 0xE3EEFF, 0xD4F6EE, 0xEDE6FF, 0xFFE5EC,
         0xD6DBE3, 0xC8DCF6, 0xBBECF5, 0xDFF3CB, 0xF7D6FB, 0xFFE7CC];

    private bool _editingLightTint;

    private void ResetArea_Click(object sender, RoutedEventArgs e) =>
        (DataContext as WallpaperEditorViewModel)?.ResetArea();

    private void PickTint_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WallpaperEditorViewModel { IsEditingEnabled: true } editor)
        {
            return;
        }

        var anchor = (FrameworkElement)sender;
        _editingLightTint = anchor == LightTintButton;
        TintTitle.Text = AutomationProperties.GetName(anchor);
        TintColors.Children.Clear();
        foreach (var color in _editingLightTint ? LightColors : DarkColors)
        {
            var hex = $"#{color:X6}";
            var choice = new Button
            {
                ToolTip = hex,
                Height = 32,
                Padding = new Thickness(2),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = new Border
                {
                    Width = 25,
                    Height = 25,
                    CornerRadius = new CornerRadius(13),
                    Background = FromRgb(color),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(68, 128, 128, 128)),
                },
            };
            AutomationProperties.SetName(choice, hex);
            choice.Click += (_, _) => TintInput.Text = hex;
            TintColors.Children.Add(choice);
        }

        TintInput.Text = _editingLightTint ? editor.LightTintHex : editor.DarkTintHex;
        TintFlyout.PlacementTarget = anchor;
        TintFlyout.IsOpen = true;
        TintInput.Focus();
        TintInput.SelectAll();
    }

    private static SolidColorBrush FromRgb(int rgb) =>
        new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private int? ReadTint()
    {
        var value = TintInput.Text.AsSpan();
        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            value = value[1..];
        }

        return value.Length == 6 && int.TryParse(value, NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out var rgb) ? rgb : null;
    }

    private void TintInput_Changed(object sender, TextChangedEventArgs e)
    {
        var rgb = ReadTint();
        ConfirmTint.IsEnabled = rgb.HasValue;
        ColorSample.Background = rgb is { } color ? FromRgb(color) : Brushes.Transparent;
    }

    private void DefaultTint_Click(object sender, RoutedEventArgs e) => CommitTint(null);

    private void ConfirmTint_Click(object sender, RoutedEventArgs e)
    {
        if (ReadTint() is { } color)
        {
            CommitTint(color);
        }
    }

    private void CommitTint(int? color)
    {
        TintFlyout.IsOpen = false;
        (DataContext as WallpaperEditorViewModel)?.SetTint(_editingLightTint, color);
        TintFlyout.PlacementTarget?.Focus();
    }

    private void Color_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TintFlyout.IsOpen = false;
            TintFlyout.PlacementTarget?.Focus();
        }
        else if (e.Key == Key.Enter && e.OriginalSource == TintInput && ReadTint() is { } color)
        {
            e.Handled = true;
            CommitTint(color);
        }
    }
}
