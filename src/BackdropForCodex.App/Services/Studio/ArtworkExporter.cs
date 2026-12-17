using System.Windows.Media.Imaging;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Studio;

internal readonly record struct ArtworkSize(int Width, int Height)
{
    public double Ratio => (double)Width / Height;

    public string DisplayName => $"{Width} × {Height}";

    internal static IReadOnlyList<ArtworkSize> Sizes { get; } = Array.AsReadOnly<ArtworkSize>(
    [
        new(1920, 1080),
        new(2560, 1440),
        new(2560, 1600),
        new(3440, 1440),
        new(3840, 2160),
    ]);
}

internal static class ArtworkExporter
{
    internal static Task ExportPngAsync(
        string destination,
        ArtworkRecipe recipe,
        ArtworkSize size,
        bool overwrite,
        CancellationToken cancellationToken) =>
        Task.Run(() => LocalFileExport.Write(destination, ".png", overwrite, file =>
        {
            var image = ArtworkRenderer.Render(recipe, size.Width, size.Height, cancellationToken);
            var metadata = new BitmapMetadata("png");
            metadata.SetQuery("/tEXt/{str=Backdrop}", recipe.Encode());
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
            png.Save(file);
        }, cancellationToken), cancellationToken);
}
