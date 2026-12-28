using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.Views;

internal partial class ReleaseHighlightsView : UserControl
{
    internal ReleaseHighlightsView()
    {
        InitializeComponent();
    }

    internal void FitToWindow(double height)
    {
        // Leave the two smaller actions fully in view at the minimum window size.
        HeroRow.Height = new System.Windows.GridLength(Math.Clamp(height - 406, 114, 164));
    }

    internal async Task PrepareArtworkAsync()
    {
        // Never load a user's wallpaper or a remote image in this dialog.
        var lake = await Task.Run(() => ArtworkRenderer.Render(ArtworkRecipe.For(ArtworkPattern.Lake), 984, 328));
        StudioButton.Background = ArtworkBrush(lake);
        SwitchingButton.Background = ArtworkBrush(await ArtworkThumbnails.GetAsync(ArtworkPattern.Silk));
        Evening.Background = ArtworkBrush(await ArtworkThumbnails.GetAsync(ArtworkPattern.Aurora));
        Morning.Background = ArtworkBrush(await ArtworkThumbnails.GetAsync(ArtworkPattern.Ridges));
        ReadabilityButton.Background = ArtworkBrush(await ArtworkThumbnails.GetAsync(ArtworkPattern.Prism));
    }

    private static ImageBrush ArtworkBrush(BitmapSource source) =>
        new(source) { Stretch = Stretch.UniformToFill };
}
