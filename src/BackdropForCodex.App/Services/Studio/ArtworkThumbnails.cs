using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal static class ArtworkThumbnails
{
    // The entry cards and the editor share four small immutable thumbnails. They are
    // created only after a visible view asks for them. No user files enter this cache.
    private static readonly Lazy<Task<BitmapSource[]>> Images = new(() =>
        Task.Run(() => Enum.GetValues<ArtworkPattern>()
            .Select(pattern => ArtworkRenderer.Render(ArtworkRecipe.For(pattern), 352, 198))
            .ToArray()));

    internal static async Task<BitmapSource> GetAsync(ArtworkPattern pattern)
    {
        var images = await Images.Value.ConfigureAwait(false);
        return images[(int)pattern];
    }
}
