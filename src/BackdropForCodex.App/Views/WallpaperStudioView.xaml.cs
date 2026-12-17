using System.Windows;
using System.Windows.Controls;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class WallpaperStudioView : UserControl
{
    internal WallpaperStudioView(WallpaperStudioViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }

    internal event EventHandler? BackRequested;

    internal event EventHandler? ExportRequested;

    internal bool IsPickingSize => SizePicker.IsDropDownOpen;

    internal void FocusEditor() => PatternPicker.Focus();

    private void Vary_Click(object sender, RoutedEventArgs e) =>
        (DataContext as WallpaperStudioViewModel)?.Vary();

    private void Reset_Click(object sender, RoutedEventArgs e) =>
        (DataContext as WallpaperStudioViewModel)?.Reset();

    private void Back_Click(object sender, RoutedEventArgs e) =>
        BackRequested?.Invoke(this, EventArgs.Empty);

    private void Export_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, EventArgs.Empty);
}
