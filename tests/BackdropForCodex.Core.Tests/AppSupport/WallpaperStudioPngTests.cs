using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperStudioPngTests
{
    [Fact]
    public async Task StudioOutputCarriesOnlyNumericArtworkParametersInAStandardPngTextChunk()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-artwork-document-");
        try
        {
            var destination = Path.Combine(directory.FullName, "private-name.png");
            var artwork = new ArtworkRecipe(ArtworkPattern.Orbit, ArtworkPalette.Moon, 8191, -180, 50);
            var size = new ArtworkSize(320, 180);
            await ArtworkExporter.ExportPngAsync(destination, artwork, size, false, CancellationToken.None);

            var contents = await File.ReadAllBytesAsync(destination);
            Assert.DoesNotContain("private-name", Encoding.ASCII.GetString(contents), StringComparison.Ordinal);
            var marker = contents.AsSpan().IndexOf("tEXtBackdrop\0"u8);
            Assert.InRange(marker, 8, 1024);
            Assert.Equal(artwork, ArtworkDocument.ReadRecipe(contents));
            for (var prefix = 0; prefix < marker + 22; prefix++)
            {
                Assert.Null(ArtworkDocument.ReadRecipe(contents.AsSpan(0, prefix)));
            }

            var broken = contents.ToArray();
            broken[marker + 15] ^= 1;
            Assert.Null(ArtworkDocument.ReadRecipe(broken));
            Array.Fill(broken, (byte)255, marker - 4, 4);
            Assert.Null(ArtworkDocument.ReadRecipe(broken));
            Assert.Null(await ArtworkDocument.TryOpenAsync(Reference(destination)));
            using var input = new MemoryStream(contents);
            var decoder = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var metadata = Assert.IsType<BitmapMetadata>(decoder.Frames[0].Metadata);
            Assert.Equal("1:3:7:8191:-180:50", metadata.GetQuery("/tEXt/{str=Backdrop}"));
            Assert.Equal(320, decoder.Frames[0].PixelWidth);
            Assert.Equal(180, decoder.Frames[0].PixelHeight);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("1:1:0:0:0:0:extra")]
    [InlineData("0:0:0:0:0:0")]
    [InlineData("2:1:1:1:0:0")]
    [InlineData("1:4:0:0:0:0")]
    [InlineData("1:1:8:0:0:0")]
    [InlineData("1:1:1:8192:0:0")]
    [InlineData("1:1:1:1:-181:0")]
    [InlineData("1:1:1:1:0:51")]
    [InlineData("1:1:1:1:0:+1")]
    [InlineData("1:1:1:2147483648:0:0")]
    [InlineData("file://not-a-recipe")]
    public void InvalidRecipesCannotChooseRenderOptions(string text)
    {
        Assert.Null(ArtworkRecipe.Decode(text));
    }

    [Fact]
    public async Task StudioCanRecoverTheRecipeFromARenamedFileWithoutAnyOtherState()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-reopen-");
        try
        {
            var destination = Path.Combine(directory.FullName, "临时.png");
            var renamed = Path.Combine(directory.FullName, "Moved.PNG");
            var artwork = new ArtworkRecipe(ArtworkPattern.Aurora, ArtworkPalette.Ember, 3714, -153, -27);
            var size = ArtworkSize.Sizes[0];
            await ArtworkExporter.ExportPngAsync(destination, artwork, size, false, CancellationToken.None);
            File.Move(destination, renamed);
            Assert.Null(await ArtworkDocument.TryOpenAsync(Reference(destination)));
            var current = Reference(renamed);
            Assert.Equal(new ArtworkDocument(artwork, size), await ArtworkDocument.TryOpenAsync(current));
            Assert.Null(await ArtworkDocument.TryOpenAsync(current with
            {
                SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
            }));
            using var stop = new CancellationTokenSource();
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ArtworkDocument.TryOpenAsync(current, stop.Token));
            await File.WriteAllTextAsync(renamed, "invalid file");
            Assert.Null(await ArtworkDocument.TryOpenAsync(current));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static MediaReference Reference(string path) => new()
    {
        MediaId = Guid.CreateVersion7(),
        SourceIdentifier = path,
        SourceKind = MediaSourceKind.LocalFile,
        LastKnownKind = MediaKind.Image,
    };
}
