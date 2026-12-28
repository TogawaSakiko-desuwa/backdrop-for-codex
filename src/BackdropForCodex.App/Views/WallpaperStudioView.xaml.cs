using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class WallpaperStudioView : UserControl
{
    private Window? _window;

    internal WallpaperStudioView(WallpaperStudioViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        if (model.HasTimeline)
        {
            AnimationTab.IsChecked = true;
        }
        else
        {
            FrameTab.IsChecked = true;
        }
        AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(Slider_DragStarted), handledEventsToo: true);
        AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(Slider_DragCompleted), handledEventsToo: true);
        MovieButton.Checked += FormatChanged;
        MovieButton.Unchecked += FormatChanged;
        AnimationPanel.SizeChanged += (_, _) => ResizeSwatches(PaletteScroll.RenderSize);
        Loaded += Studio_Loaded;
        Unloaded += Studio_Unloaded;
        IsVisibleChanged += (_, _) => UpdatePreviewVisibility();
    }

    internal event EventHandler? BackRequested;

    internal event EventHandler? ExportRequested;

    internal event EventHandler? LocateRequested;

    private void LocateSource_Click(object sender, RoutedEventArgs e) =>
        LocateRequested?.Invoke(this, EventArgs.Empty);

    internal bool IsPickingSize => SizePicker.IsDropDownOpen || EasePicker.IsDropDownOpen;

    private WallpaperStudioViewModel Model => (WallpaperStudioViewModel)DataContext;

    internal void FocusEditor()
    {
        if (Model.HasTimeline)
        {
            VideoTimeline.FocusTimeline();
        }
        else if (Model.IsPhoto)
        {
            LookPicker.Focus();
        }
        else
        {
            PatternPicker.Focus();
        }
    }

    internal bool CloseLargePreview()
    {
        if (!Model.Expanded)
        {
            return false;
        }

        Model.Expanded = false;
        EnlargeButton.Focus();
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || IsPickingSize || !Model.CanEdit)
        {
            return;
        }

        switch (e.Key, Keyboard.Modifiers)
        {
            case (Key.Space, ModifierKeys.None) when Model.HasTimeline && Keyboard.FocusedElement is not ButtonBase:
                if (!e.IsRepeat)
                {
                    Model.Playing = !Model.Playing;
                }

                break;
            case (Key.O, ModifierKeys.Control) when !e.IsRepeat:
                ImportRequested?.Invoke(this, EventArgs.Empty);
                break;
            case (Key.S, ModifierKeys.Control | ModifierKeys.Shift) when !e.IsRepeat:
                SaveCopyRequested?.Invoke(this, EventArgs.Empty);
                break;
            case (Key.Z, ModifierKeys.Control):
                Model.Undo();
                break;
            case (Key.Y, ModifierKeys.Control):
            case (Key.Z, ModifierKeys.Control | ModifierKeys.Shift):
                Model.Redo();
                break;
            case (Key.F11, ModifierKeys.None) when !e.IsRepeat:
                ShowFullscreen();
                break;
            case (Key.F, ModifierKeys.None) when !e.IsRepeat:
                TogglePreview();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Studio_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Sidebar.Width = Math.Clamp(Math.Round(e.NewSize.Width * 0.27), 212, 312);
        var compact = e.NewSize.Width < 995;
        Grid.SetColumn(SourceTools, compact ? 1 : 2);
        LocalFileName.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        StudioHeading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SourceTools.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        SourceTools.Margin = compact ? new Thickness(4, 0, 0, 0) : new Thickness(0, 0, 18, 0);
        var narrow = e.NewSize.Width < 790;
        var showLabels = e.NewSize.Width >= 910;
        CompareText.Visibility = VaryText.Visibility = showLabels ? Visibility.Visible : Visibility.Collapsed;
        DesignButton.Width = PhotoButton.Width = narrow ? 66 : 90;
        StillButton.Width = MovieButton.Width = narrow ? 70 : 80;
        ImageMode.Width = narrow ? 82 : 98;
        FocusPick.Width = narrow ? 53 : 66;
        WorkspaceMode.Width = narrow ? 63 : 75;
        TargetName.MaxWidth = Math.Max(40, e.NewSize.Width - 570);
    }

    private void Studio_Loaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.StateChanged += Window_StateChanged;
        }

        Model.PropertyChanged += FocusModelChanged;
        ComparePressed.AddValueChanged(CompareButton, CompareChanged);
        UpdateFocusOverlay();
        UpdatePreviewVisibility();
    }

    private void Studio_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.StateChanged -= Window_StateChanged;
            _window = null;
        }

        _fullscreen?.Close();
        Model.PropertyChanged -= FocusModelChanged;
        ComparePressed.RemoveValueChanged(CompareButton, CompareChanged);
        Model.SetPreviewVisibility(false);
    }

    private void Window_StateChanged(object? sender, EventArgs e) => UpdatePreviewVisibility();

    private void UpdatePreviewVisibility() =>
        Model.SetPreviewVisibility(IsVisible && _window is { IsVisible: true, WindowState: not WindowState.Minimized });

    private void Format_Click(object sender, RoutedEventArgs e) => Model.Animated = sender == MovieButton;

    private void FormatChanged(object sender, RoutedEventArgs e)
    {
        PaletteScroll.ScrollToTop();
        ResizeSwatches(PaletteScroll.RenderSize);
    }

    private void CancelExport_Click(object sender, RoutedEventArgs e) => Model.CancelExport();

    private void PaletteScroll_SizeChanged(object sender, SizeChangedEventArgs e) => ResizeSwatches(e.NewSize);

    private void ResizeSwatches(Size size)
    {
        // Keep the entire colour ramp and both sliders available in a short window.
        // Use one outer scroller for text scaling, never a scroller inside a picker.
        // Undo/redo can restore the panel before WPF has measured it again.
        var motionHeight = MovieButton.IsChecked == true ? Math.Max(154, AnimationPanel.DesiredSize.Height) : 0;
        var height = size.Height - motionHeight;
        var showNames = height >= 445 && size.Width >= 245;
        var tileHeight = Math.Clamp(Math.Floor((height - 222) / 4) - (showNames ? 22 : 0), 24, 56);
        Resources["StudioSwatchHeight"] = tileHeight;
        Resources["StudioSwatchLabel"] = showNames ? Visibility.Visible : Visibility.Collapsed;
        PaletteName.Visibility = showNames ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Slider_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (e.OriginalSource is Thumb { TemplatedParent: Slider })
        {
            Model.BeginAdjustment();
        }
    }

    private void Slider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.OriginalSource is Thumb { TemplatedParent: Slider })
        {
            Model.EndAdjustment();
        }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Model.Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => Model.Redo();

    private void TogglePreview()
    {
        Model.Expanded = !Model.Expanded;
        EnlargeButton.Focus();
    }

    private void Enlarge_Click(object sender, RoutedEventArgs e) => TogglePreview();

    private void Vary_Click(object sender, RoutedEventArgs e) =>
        (DataContext as WallpaperStudioViewModel)?.Vary();

    private void Reset_Click(object sender, RoutedEventArgs e) =>
        (DataContext as WallpaperStudioViewModel)?.Reset();

    private void Back_Click(object sender, RoutedEventArgs e) =>
        BackRequested?.Invoke(this, EventArgs.Empty);

    private void Export_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, EventArgs.Empty);
}
