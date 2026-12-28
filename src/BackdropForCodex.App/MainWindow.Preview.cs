using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private void ConnectPreviewTools()
    {
        PreviewPane.SizeChanged += (_, _) => PlacePreviewTools();
        CalibrationFrame.SizeChanged += (_, _) => PlacePreviewTools();
        PreviewTools.EnlargeButton.Checked += PreviewExpansionChanged;
        PreviewTools.EnlargeButton.Unchecked += PreviewExpansionChanged;
        PreviewTools.IsVisibleChanged += PreviewTools_VisibilityChanged;
        ConnectOverlaySlider(InspectorPane.LightOverlaySlider, PreviewTools.LightButton);
        ConnectOverlaySlider(InspectorPane.DarkOverlaySlider, PreviewTools.DarkButton);
        InspectorPane.LightTintButton.Click += (_, _) => SelectTintTheme(PreviewTools.LightButton);
        InspectorPane.DarkTintButton.Click += (_, _) => SelectTintTheme(PreviewTools.DarkButton);
    }

    private void SelectTintTheme(RadioButton previewButton)
    {
        if (PreviewView.HasMediaPreview && !IsWorkbenchHighContrast)
        {
            previewButton.IsChecked = true;
        }
    }

    private void ConnectOverlaySlider(Slider slider, RadioButton previewButton)
    {
        // Only direct manipulation switches the mock. Loading a profile or applying
        // a look can change both slider values without changing the preview theme.
        void SelectTheme() => SelectTintTheme(previewButton);

        slider.PreviewMouseLeftButtonDown += (_, _) => SelectTheme();
        slider.GotKeyboardFocus += (_, _) => SelectTheme();
        slider.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler((_, _) => SelectTheme()),
            handledEventsToo: true);
    }

    private void PlacePreviewTools() =>
        PreviewTools.Place(PreviewPane.ActualHeight, CalibrationFrame.ActualHeight);

    private void PreviewTools_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (PreviewTools.IsVisible)
        {
            PlacePreviewTools();
        }
        else if (PreviewTools.EnlargeButton.IsChecked == true)
        {
            // A source change clears the old image synchronously and can immediately
            // reuse this view. Exit only if no preview is left after the refresh.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!PreviewView.HasMediaPreview)
                {
                    CloseExpandedPreview();
                }
            });
        }
    }

    private void PreviewExpansionChanged(object sender, RoutedEventArgs e)
    {
        var expanded = PreviewTools.EnlargeButton.IsChecked == true;
        if (_studio is null && GalleryHost.Content is null)
        {
            FooterCommandBar.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        }

        UpdateResponsiveLayout(ActualWidth);
    }

    private void ArrangeExpandedPreview()
    {
        // Leave the same visual and player in place, even across responsive breakpoints.
        _isLibraryDrawerOpen = false;
        LibraryScrim.Visibility = Visibility.Collapsed;
        LibraryPane.Visibility = Visibility.Collapsed;
        InspectorHost.Visibility = Visibility.Collapsed;
        MobileToolbar.Visibility = Visibility.Collapsed;
        MobileToolbarRow.Height = new GridLength(0);
        LibraryColumn.Width = new GridLength(0);
        InspectorColumn.Width = new GridLength(0);
        PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
        Grid.SetRow(PreviewPane, 1);
        Grid.SetColumn(PreviewPane, 0);
        Grid.SetColumnSpan(PreviewPane, 3);
        PreviewPane.Visibility = Visibility.Visible;
        PreviewView.SurfaceMinimumHeight = 120;
    }

    private bool CloseExpandedPreview()
    {
        if (PreviewTools.EnlargeButton.IsChecked != true)
        {
            return false;
        }

        PreviewTools.EnlargeButton.IsChecked = false;
        return true;
    }
}
