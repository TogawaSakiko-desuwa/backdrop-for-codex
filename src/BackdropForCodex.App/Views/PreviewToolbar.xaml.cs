using System.Windows;
using System.Windows.Controls;

namespace BackdropForCodex.App.Views;

public partial class PreviewToolbar : UserControl
{
    public static readonly DependencyProperty IsDockedProperty =
        DependencyProperty.Register(nameof(IsDocked), typeof(bool), typeof(PreviewToolbar));

    public PreviewToolbar()
    {
        InitializeComponent();
        AddViewport("16:9", 960, 540);
        AddViewport("16:10", 960, 600);
        AddViewport("21:9", 1260, 540);
        AddViewport("4:3", 960, 720);
        AddViewport("1:1", 800, 800);
        AddViewport("3:4", 600, 800);
        AddViewport("9:16", 540, 960);
    }

    private void AddViewport(string label, int width, int height)
    {
        var item = new MenuItem
        {
            Header = label,
            MinHeight = 32,
            IsCheckable = true,
            IsChecked = label == AspectLabel.Text,
        };
        item.Click += (_, _) => SelectViewport(item, width, height);
        AspectButton.ContextMenu.Items.Add(item);
    }

    internal void Reset()
    {
        DarkButton.IsChecked = true;
        CompareButton.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
        SelectViewport((MenuItem)AspectButton.ContextMenu.Items[0], 960, 540);
    }

    private void SelectViewport(MenuItem item, int width, int height)
    {
        if (DataContext is WallpaperPreviewView preview)
        {
            AspectLabel.Text = (string)item.Header;
            foreach (MenuItem option in AspectButton.ContextMenu.Items)
            {
                option.IsChecked = option == item;
            }

            preview.SelectViewport(new Size(width, height));
        }
    }

    private void AspectButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = AspectButton.ContextMenu;
        menu.PlacementTarget = AspectButton;
        menu.IsOpen = true;
    }

    private void AspectMenu_Opened(object sender, RoutedEventArgs e) =>
        AspectButton.IsChecked = true;

    private void AspectMenu_Closed(object sender, RoutedEventArgs e) =>
        AspectButton.IsChecked = false;

    public bool IsDocked
    {
        get => (bool)GetValue(IsDockedProperty);
        private set => SetValue(IsDockedProperty, value);
    }

    internal void Place(double viewportHeight, double frameHeight)
    {
        // The toolbar floats over the frame on shorter displays. It never shrinks the artwork.
        var gap = (viewportHeight - frameHeight) / 2;
        IsDocked = gap >= 66;
        Margin = new Thickness(0, 0, 0, IsDocked ? Math.Floor(gap - 56) : 12);
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (DataContext is WallpaperPreviewView preview)
        {
            preview.IsLightPreview = sender == LightButton;
        }
    }
}
