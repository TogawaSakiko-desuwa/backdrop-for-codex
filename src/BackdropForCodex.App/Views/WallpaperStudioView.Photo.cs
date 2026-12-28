using System.Windows;
using System.Windows.Input;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App.Views;

public partial class WallpaperStudioView
{
    private Point _cropStart;
    private PhotoEdits? _cropBefore;

    internal event EventHandler? ImportRequested;
    internal event EventHandler? SourceRequested;
    internal event EventHandler? SaveCopyRequested;

    internal void SetContext(WallpaperEditorViewModel editor, string? profile, bool light, Size viewport, bool inContext)
    {
        StudioMock.DataContext = editor;
        StudioMock.SurfaceMinimumHeight = 0;
        StudioMock.SelectViewport(viewport);
        StudioMock.IsLightPreview = light;
        ThemeIcon.Symbol = light ? SymbolRegular.WeatherMoon24 : SymbolRegular.WeatherSunny24;
        if (inContext)
        {
            WorkspaceMode.IsChecked = true;
        }

        TargetName.Text = profile;
        TargetName.ToolTip = profile;
    }

    internal void ShowDrop(bool show) => DropPhoto.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        if ((sender == PhotoButton) != Model.IsLocal)
        {
            // Do not leave the new tab selected if the picker is dismissed.
            DesignButton.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Model.IsDesign);
            PhotoButton.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Model.IsLocal);
            SourceRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e) => ImportRequested?.Invoke(this, EventArgs.Empty);

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveCopyRequested?.Invoke(this, EventArgs.Empty);

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        StudioMock.IsLightPreview = !StudioMock.IsLightPreview;
        ThemeIcon.Symbol = StudioMock.IsLightPreview ? SymbolRegular.WeatherMoon24 : SymbolRegular.WeatherSunny24;
    }

    private void Rotate_Click(object sender, RoutedEventArgs e) => Model.RotatePhoto();

    private void Mirror_Click(object sender, RoutedEventArgs e) => Model.MirrorPhoto();

    private void Crop_Start(object sender, MouseButtonEventArgs e)
    {
        if (!Model.CanEdit || (!Model.FocusMode && !Model.CanPan) ||
            FocusOverlay.ActualWidth <= 0 || FocusOverlay.ActualHeight <= 0 || !ArtworkFrame.CaptureMouse())
        {
            return;
        }

        _cropStart = e.GetPosition(FocusOverlay);
        _cropBefore = Model.Edits with { FocusX = Model.Horizontal, FocusY = Model.Vertical };
        Model.BeginAdjustment();
        if (Model.FocusMode)
        {
            if (Model.MovingFocus && (_cropStart - new Point(FocusPath.X2, FocusPath.Y2)).Length < 14)
            {
                Model.SelectFocusPoint(!Model.EndFocusSelected);
            }
            else if (!SelectCanvasKey(_cropStart))
            {
                PickFocus(_cropStart);
            }
        }

        e.Handled = true;
    }

    private void Crop_Move(object sender, MouseEventArgs e)
    {
        if (_cropBefore is { } start && ArtworkFrame.IsMouseCaptured)
        {
            var point = e.GetPosition(FocusOverlay);
            if (Model.FocusMode)
            {
                PickFocus(point);
            }
            else
            {
                var delta = point - _cropStart;
                Model.MoveCrop(start, delta.X / FocusOverlay.ActualWidth, delta.Y / FocusOverlay.ActualHeight);
            }

            e.Handled = true;
        }
    }

    private void Crop_End(object sender, MouseButtonEventArgs e)
    {
        if (ArtworkFrame.IsMouseCaptured)
        {
            ArtworkFrame.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void Crop_Lost(object sender, MouseEventArgs e)
    {
        if (_cropBefore is not null)
        {
            _cropBefore = null;
            Model.EndAdjustment();
        }
    }

    private void Crop_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Model.IsLocal && Model.CanEdit)
        {
            Model.Zoom += Math.Sign(e.Delta) * 5;
            e.Handled = true;
        }
    }
}
