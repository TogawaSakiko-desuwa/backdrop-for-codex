using System.Windows;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class VideoTrimPreviewTests
{
    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task RightTrimUsesTheLastInRangeSampleAndKeepsTheExactEndpointKeyEditable()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-video-trim-");
        try
        {
            var path = Path.Combine(folder.FullName, "cut.mp4");
            var size = new ArtworkSize(160, 96);
            await ArtworkMovie.ExportFramesAsync(path, size, 48, (frame, pixels) =>
            {
                for (var y = 0; y < size.Height; y++)
                {
                    for (var x = 0; x < size.Width; x++)
                    {
                        pixels[y * size.Width + x] = (int)(frame switch
                        {
                            < 12 => 0xff00ff00,
                            >= 24 => 0xffffff00,
                            _ when x < size.Width / 2 => 0xffff0000,
                            _ => 0xff0000ff,
                        });
                    }
                }
            }, false, null, default);

            foreach (var (mode, speed) in new[]
            {
                (LoopMode.Normal, 25), (LoopMode.Normal, 100), (LoopMode.PingPong, 185), (LoopMode.Dissolve, 300),
            })
            {
                using var source = await VideoArtwork.OpenAsync(path, default);
                StaTest.Run(() =>
                {
                    var recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
                    using var model = new WallpaperStudioViewModel(new AppTextProvider(), recipe, size, video: source);
                    model.TrimStart = .15;
                    model.TrimEnd = .9;
                    model.VideoSpeed = speed;
                    model.SelectLoop(mode);
                    model.CreateFocusPath();
                    model.Zoom = 220;
                    model.Horizontal = 0;
                    model.SelectFocusKey(1);
                    model.Horizontal = 100;
                    model.TrimEnd = 1;

                    StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                    Assert.Null(model.Error);
                    Assert.Equal(model.TrimEnd, model.Position);
                    Assert.Equal(1, model.SelectedKeyIndex);
                    Assert.Equal(100, model.Horizontal);
                    var pixel = CenterPixel(model, size);
                    if (mode == LoopMode.Dissolve)
                    {
                        // The head is green. The blue contribution from the selected tail
                        // sample survives the final output blend. The next scene is yellow.
                        Assert.InRange(pixel.R, 0, 12);
                        Assert.InRange(pixel.G, 32, 223);
                        Assert.InRange(pixel.B, 32, 223);
                    }
                    else
                    {
                        Assert.InRange(pixel.R, 0, 12);
                        Assert.InRange(pixel.G, 0, 12);
                        Assert.InRange(pixel.B, 243, 255);
                    }

                    model.Horizontal = 0;
                    StaTest.PumpUntil(() => model.PreviewReady.IsCompleted);
                    Assert.Equal(1, model.SelectedKeyIndex);
                    pixel = CenterPixel(model, size);
                    Assert.InRange(pixel.R, 25, 255);
                    Assert.InRange(pixel.B, 0, 12);
                });
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static (int R, int G, int B) CenterPixel(WallpaperStudioViewModel model, ArtworkSize size)
    {
        var pixels = new byte[4];
        Assert.NotNull(model.Preview);
        model.Preview.CopyPixels(new Int32Rect(size.Width / 2, size.Height / 2, 1, 1), pixels, 4, 0);
        return (pixels[2], pixels[1], pixels[0]);
    }
}
