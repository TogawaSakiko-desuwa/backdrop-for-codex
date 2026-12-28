using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class PhotoArtworkTests : IDisposable
{
    private const uint Red = 0xffff0000;
    private const uint Green = 0xff00ff00;
    private const uint Blue = 0xff0000ff;
    private const uint Yellow = 0xffffff00;
    private const uint Black = 0xff000000;
    private const uint White = 0xffffffff;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("Backdrop-photo-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task RotationAndVisualMirrorLeaveTheSourceUntouched()
    {
        var path = SaveImage(3, 2, [Red, Green, Blue, White, Black, Yellow]);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        Assert.Equal(path, photo.SourcePath);
        Assert.Equal(new ArtworkSize(3, 2), photo.OriginalSize);
        var edits = new PhotoEdits { QuarterTurns = 1 };
        Assert.Equal<uint[]>([White, Red, Black, Green, Yellow, Blue], await Pixels(photo, edits, 2, 3));
        Assert.Equal<uint[]>([Red, White, Green, Black, Blue, Yellow], await Pixels(photo, edits with { Mirror = true }, 2, 3));
        Assert.Equal<uint[]>([Blue, Yellow, Green, Black, Red, White], await Pixels(photo, edits with { QuarterTurns = 3 }, 2, 3));
        Assert.Equal<uint[]>([Yellow, Black, White, Blue, Green, Red], await Pixels(photo, edits with { QuarterTurns = 2 }, 3, 2));
        Assert.Equal<uint[]>([Red, Green, Blue, White, Black, Yellow], await Pixels(photo, new PhotoEdits(), 3, 2));
    }

    [Fact]
    public async Task FitAndZoomUseTheVisibleCropRangeAfterRotation()
    {
        var path = SaveImage(4, 2, [Red, Green, Blue, Yellow, Black, White, Yellow, Green]);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        var edit = new PhotoEdits();
        Assert.Equal<uint[]>([Green, Blue, White, Yellow], await Pixels(photo, edit, 2, 2));
        Assert.Equal<uint[]>([Red, Green, Black, White], await Pixels(photo, edit with { FocusX = 0 }, 2, 2));
        Assert.Equal<uint[]>([Blue, Yellow, Yellow, Green], await Pixels(photo, edit with { FocusX = 100 }, 2, 2));
        Assert.Equal<uint[]>([Yellow, Blue, Green, Yellow], await Pixels(photo, edit with { QuarterTurns = 1, FocusY = 100 }, 2, 2));
        Assert.Equal<uint[]>([Green], await Pixels(photo, edit with { Zoom = 200, FocusX = 100, FocusY = 100 }, 1, 1));
    }

    [Fact]
    public async Task ToneBlurAndDownsamplingPreserveTransparencyAndResetCleanly()
    {
        var path = SaveImage(4, 2, [Red, 0, Black, White, Red, 0, White, Black]);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        Assert.Equal<uint[]>([0x80ff0000u, 0xff808080u], await Pixels(photo, new(), 2, 1));
        Assert.Equal(Green, (await Pixels(photo, new() { Hue = 120 }, 4, 2))[0]);
        Assert.Equal(0xff363636u, (await Pixels(photo, new() { Saturation = -100 }, 4, 2))[0]);
        Assert.Equal(0xff808080u, (await Pixels(photo, new() { Contrast = -100 }, 4, 2))[0]);
        Assert.Equal(White, (await Pixels(photo, new() { Brightness = 100 }, 4, 2))[2]);
        Assert.Equal(Black, (await Pixels(photo, new() { Brightness = -100 }, 4, 2))[3]);
        var blurred = await Pixels(photo, new() { Blur = 24 }, 4, 2);
        Assert.InRange(blurred[1] >> 24, 1u, 254u);
        Assert.NotEqual(White, blurred[3]);
        Assert.Equal(Red, (await Pixels(photo, new(), 4, 2))[0]);
    }

    [Fact]
    public async Task EditedPngMatchesThePreviewAndNeverReplacesTheInput()
    {
        var path = SaveImage(2, 2, [Red, Green, Blue, Yellow]);
        var bytes = await File.ReadAllBytesAsync(path);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        var edit = new PhotoEdits { QuarterTurns = 1, Contrast = 30, Saturation = -40, Brightness = -10, Blur = 3 };
        var size = new ArtworkSize(320, 180);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            photo.ExportAsync(edit, size, Path.Combine(_folder.FullName, ".", "SOURCE.PNG"), true, default));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        var copy = Path.Combine(_folder.FullName, "copy.png");
        await photo.ExportAsync(edit, size, copy, false, default);
        await Assert.ThrowsAsync<IOException>(() => photo.ExportAsync(edit, size, copy, false, default));
        var output = await PhotoArtwork.OpenAsync(copy, default);
        Assert.Equal(size, output.OriginalSize);
        Assert.Equal(await Pixels(photo, edit, size.Width, size.Height), await Pixels(output, new(), size.Width, size.Height));
        var moved = Path.Combine(_folder.FullName, "renamed.png");
        File.Move(path, moved);
        await Assert.ThrowsAsync<InvalidDataException>(() => photo.ExportAsync(edit, size, moved, true, default));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(moved));
        File.Delete(moved);
        await photo.ExportAsync(new(), photo.OriginalSize, copy, true, default);
        Assert.Equal(photo.OriginalSize, (await PhotoArtwork.OpenAsync(copy, default)).OriginalSize);
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task ATruncatedPngIsRejectedBeforeDecoding()
    {
        var path = SaveImage(2, 2, [Red, White, Yellow, Green]);
        var bytes = await File.ReadAllBytesAsync(path);
        var offset = bytes.AsSpan().IndexOf("IDAT"u8);
        Assert.True(offset > 0);
        await File.WriteAllBytesAsync(path, bytes[..(offset + 4)]);
        await Assert.ThrowsAsync<InvalidDataException>(() => PhotoArtwork.OpenAsync(path, default));
    }

    [Fact]
    public async Task InvalidImagesAndUnsupportedEditsAreRejectedBeforePublishing()
    {
        var path = SaveImage(1, 1, [Blue]);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            photo.RenderAsync(new() { Zoom = 301 }, photo.OriginalSize, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            photo.RenderAsync(new(), new ArtworkSize(8192, 8192), default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PhotoArtwork.OpenAsync(@"\\example.invalid\share\photo.jpg", default));
        var encoded = await File.ReadAllBytesAsync(path);
        BinaryPrimitives.WriteInt32BigEndian(encoded.AsSpan(16), MediaFileInspector.MaximumImageDimension + 1);
        await File.WriteAllBytesAsync(path, encoded);
        await Assert.ThrowsAsync<MediaValidationException>(() => PhotoArtwork.OpenAsync(path, default));
        BinaryPrimitives.WriteInt32BigEndian(encoded.AsSpan(16), 1);
        "acTL"u8.CopyTo(encoded.AsSpan(37));
        await File.WriteAllBytesAsync(path, encoded);
        await Assert.ThrowsAsync<InvalidDataException>(() => PhotoArtwork.OpenAsync(path, default));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PhotoArtwork.OpenAsync(path, cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            photo.RenderAsync(new(), photo.OriginalSize, cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            photo.ExportAsync(new(), photo.OriginalSize, Path.Combine(_folder.FullName, "copy.png"), false, cancel.Token));
        Assert.Single(_folder.GetFiles());
    }

    [Fact]
    public async Task JpegUsesExifOrientationBeforeUserRotation()
    {
        var path = SaveImage(3, 2, [Red, Green, Blue, Yellow, Black, White], jpeg: true);
        var photo = await PhotoArtwork.OpenAsync(path, default);
        Assert.Equal(new ArtworkSize(2, 3), photo.OriginalSize);
        var rendered = await photo.RenderAsync(new() { QuarterTurns = 3 }, new ArtworkSize(3, 2), default);
        Assert.Equal(3, rendered.PixelWidth);
        Assert.Equal(2, rendered.PixelHeight);
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_WEBP")]
    [Trait("Category", "Integration")]
    public async Task StaticWebPDecodesWithTheInstalledWindowsCodec()
    {
        var path = Path.Combine(_folder.FullName, "test.webp");
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(
            "UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA"));
        var photo = await PhotoArtwork.OpenAsync(path, default);
        Assert.Equal(new ArtworkSize(1, 1), photo.OriginalSize);
        Assert.Single(await Pixels(photo, new(), 1, 1));
    }

    private string SaveImage(int width, int height, uint[] pixels, bool jpeg = false)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder() : new PngBitmapEncoder();
        BitmapMetadata? metadata = null;
        if (jpeg)
        {
            metadata = new BitmapMetadata("jpg");
            metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        }

        encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
        var path = Path.Combine(_folder.FullName, jpeg ? "source.jpg" : "source.png");
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static async Task<uint[]> Pixels(PhotoArtwork photo, PhotoEdits edits, int width, int height)
    {
        var image = await photo.RenderAsync(edits, new ArtworkSize(width, height), default);
        Assert.True(image.IsFrozen);
        var pixels = new uint[width * height];
        image.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }
}
