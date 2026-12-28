using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class WallpaperInspectorView : UserControl
{
    public WallpaperInspectorView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                ClosePresetGallery(restoreFocus: false);
            }
        };
    }

    internal WallpaperPreviewView? Preview { get; set; }

    internal void FocusReadability()
    {
        ClosePresetGallery(restoreFocus: false);
        UpdateLayout();
        AutoReadabilityToggle.Focus();
        var top = ReadabilityControls.TranslatePoint(default, InspectorScroller).Y;
        InspectorScroller.ScrollToVerticalOffset(InspectorScroller.VerticalOffset + top - 40);
    }

    private WallpaperEditorViewModel? _galleryEditor;
    private double _offsetBeforePresets;

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (ClosePresetGallery() || DataContext is not WallpaperEditorViewModel { IsEditingEnabled: true } editor)
        {
            return;
        }

        PresetGallery.ItemsSource = ReadabilitySample.Create(editor, Preview);
        _offsetBeforePresets = InspectorScroller.VerticalOffset;
        _galleryEditor = editor;
        editor.DraftChanged += Editor_DraftChanged;
        ReadabilityControls.Visibility = Visibility.Hidden;
        PresetGallery.Visibility = Visibility.Visible;
        PresetGallery.UpdateLayout();
        PresetGallery.BringIntoView();
        PresetGallery.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void UsePreset_Click(object sender, RoutedEventArgs e)
    {
        if (_galleryEditor is { } editor && sender is Button { DataContext: ReadabilitySample sample })
        {
            ClosePresetGallery();
            editor.ApplyPreset(sample.Preset);
        }
    }

    private void Editor_DraftChanged(object? sender, EventArgs e) => ClosePresetGallery(restoreFocus: false);

    internal bool ClosePresetGallery(bool restoreFocus = true)
    {
        if (_galleryEditor is null)
        {
            return false;
        }

        _galleryEditor.DraftChanged -= Editor_DraftChanged;
        _galleryEditor = null;
        PresetGallery.Visibility = Visibility.Collapsed;
        PresetGallery.ItemsSource = null;
        ReadabilityControls.Visibility = Visibility.Visible;
        if (restoreFocus)
        {
            PresetButton.Focus();
        }

        // Showing all four samples can scroll a short inspector past the sliders.
        InspectorScroller.ScrollToVerticalOffset(_offsetBeforePresets);
        return true;
    }

    public event RoutedEventHandler? ChooseMediaRequested;

    public event RoutedEventHandler? EditWallpaperRequested;

    private void EditImage_Click(object sender, RoutedEventArgs e) =>
        EditWallpaperRequested?.Invoke(this, e);

    public event RoutedEventHandler? ClearMediaRequested;

    public event RoutedEventHandler? CenterFocusRequested;

    private void ChooseMedia_Click(object sender, RoutedEventArgs e) =>
        ChooseMediaRequested?.Invoke(this, e);

    private void ClearMedia_Click(object sender, RoutedEventArgs e) =>
        ClearMediaRequested?.Invoke(this, e);

    private void CenterFocus_Click(object sender, RoutedEventArgs e) =>
        CenterFocusRequested?.Invoke(this, e);
}
