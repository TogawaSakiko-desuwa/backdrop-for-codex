using System.IO;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class VideoArtworkTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("Backdrop-video-input-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task RejectsNetworkImagesAndInvalidContainersBeforeDecoding()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            VideoArtwork.OpenAsync(@"\\invalid.example\album\movie.mp4", default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            VideoArtwork.OpenAsync("https://invalid.example/movie.mp4", default));
        var path = Path.Combine(_folder.FullName, "movie.mp4");
        await File.WriteAllTextAsync(path, "invalid");
        await Assert.ThrowsAsync<MediaValidationException>(() => VideoArtwork.OpenAsync(path, default));
        var image = Path.ChangeExtension(path, ".png");
        File.Move(path, image);
        await Assert.ThrowsAsync<InvalidDataException>(() => VideoArtwork.OpenAsync(image, default));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VideoArtwork.OpenAsync(image, cancel.Token));
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task SequentialH264AndArbitrarySeeksMatchIncludingTheLastFrame()
    {
        var path = Path.Combine(_folder.FullName, "moon.mp4");
        var size = new ArtworkSize(320, 180);
        var motion = new ArtworkMotion(true, 200, 75);
        await ArtworkMovie.ExportAsync(path, ArtworkRecipe.For(ArtworkPattern.Lake), size, motion, false, null, default);
        var original = await File.ReadAllBytesAsync(path);
        using var video = await VideoArtwork.OpenAsync(path, default);
        Assert.Equal(path, video.SourcePath);
        Assert.Equal(size, video.OriginalSize);
        Assert.InRange(video.Duration.TotalSeconds, 2.99, 3.01);
        Assert.Throws<IOException>(() => File.Delete(path));
        var frames = new byte[motion.Count][];
        for (var index = 0; index < frames.Length; index++)
        {
            var at = TimeSpan.FromTicks(index * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);
            var frame = video.ReadFrame(at, default);
            frames[index] = frame;
            Assert.Equal(size.Width * size.Height * 4, frame.Length);
            if (index > 0)
            {
                Assert.False(frame.AsSpan().SequenceEqual(frames[index - 1]));
            }
        }

        var first = frames[0];
        Assert.True(first[2] < first[^2]);
        Assert.True(Enumerable.Range(0, size.Width * size.Height).All(i => first[i * 4 + 3] == byte.MaxValue));
        Assert.Equal(frames[^1], video.ReadFrame(video.Duration, default));
        Assert.Equal(frames[^1], video.ReadFrame(TimeSpan.MaxValue, default));
        Assert.Equal(first, video.ReadFrame(TimeSpan.MinValue, default));
        var requests = new[] { 0, 54, 36, 23, 45, 71 };
        await Task.WhenAll(requests.Select(index => Task.Run(() =>
        {
            var at = TimeSpan.FromTicks(index * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);
            Assert.Equal(frames[index], video.ReadFrame(at, default));
        })));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        Assert.ThrowsAny<OperationCanceledException>(() => video.ReadFrame(TimeSpan.Zero, cancel.Token));
        Assert.Equal(first, video.ReadFrame(TimeSpan.Zero, default));
        video.Dispose();
        Assert.ThrowsAny<OperationCanceledException>(() => video.ReadFrame(TimeSpan.Zero, default));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));

        // Rotate the test track 90 degrees clockwise using its MP4 track matrix.
        var header = original.AsSpan().IndexOf("tkhd"u8);
        Assert.True(header > 0);
        int matrix = header + 44 + (original[header + 4] == 1 ? 12 : 0);
        Convert.FromHexString("000000000001000000000000FFFF0000000000000000000000B400000000000040000000")
            .CopyTo(original, matrix);
        await File.WriteAllBytesAsync(path, original);
        using var rotated = await VideoArtwork.OpenAsync(path, default);
        Assert.Equal(new ArtworkSize(size.Height, size.Width), rotated.OriginalSize);
        var result = rotated.ReadFrame(TimeSpan.Zero, default);
        for (int y = 0; y < size.Height; y += 7)
        {
            for (int x = 0; x < size.Width; x += 7)
            {
                int from = (y * size.Width + x) * 4;
                int to = (x * size.Height + size.Height - 1 - y) * 4;
                Assert.True(first.AsSpan(from, 4).SequenceEqual(result.AsSpan(to, 4)));
            }
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task VariableRatePreviewUsesOriginalPresentationTimesEvenAfterASeek()
    {
        // Four synthetic H.264 frames at 0, 100, 400 and 700 ms (1920 x 64).
        // Converting to their average rate of 5 fps moves two of the cuts.
        var bytes = Convert.FromBase64String(
            "AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAAIZnJlZQAAAWFtZGF0AAAAUGWIhAS//ubA+ZZVDVd//Wk9K/jNIuUl" +
            "4pMMreD6cQDLkNDy58AAAAMAAAMAAAMAAAMAAF5bYVUrU6H7v/EAAAMAAAMAAIwAAAMAGjAAAA2ZAAAAU2WIggGP/u5U/gU3Ux6d" +
            "NVNIZEntdeOrC8lPG1FX+m9QuIxhx5LcAAADAAADAAADAAADAAAHzM1bHMgxrZp4SAAAAwAAAwAD9AAAAwCtAAADAE1AAAAAU2WI" +
            "hAZ//u6CvgU2zRA/BspCxlCzc+OqC9NDfFdX+m9QuIxhx5LcAAADAAADAAADAAADAAAHzNC3bHJq/oO4SAAAAwAAAwAD+AAAAwCX" +
            "AAADAE1BAAAAU2WIggGf/u6CvgU3WobXwz0BCs8nnPjqgvTQ3xXV/pvULiMYceS3AAADAAADAAADAAADAAADAfM0Ldscmr+g7hIA" +
            "AAMAAAMAAP4AAAMAJcAAABNQAAADDG1vb3YAAABsbXZoZAAAAAAAAAAAAAAAAAAAA+gAAAMgAAEAAAEAAAAAAAAAAAAAAAABAAAA" +
            "AAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAJbdHJhawAAAFx0a2hk" +
            "AAAAAwAAAAAAAAAAAAAAAQAAAAAAAAMgAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAQAAA" +
            "AAeAAAAAQAAAAAAAJGVkdHMAAAAcZWxzdAAAAAAAAAABAAADIAAAAAAAAQAAAAAB021kaWEAAAAgbWRoZAAAAAAAAAAAAAAAAAAA" +
            "KAAAACAAVcQAAAAAAC1oZGxyAAAAAAAAAAB2aWRlAAAAAAAAAAAAAAAAVmlkZW9IYW5kbGVyAAAAAX5taW5mAAAAFHZtaGQAAAAB" +
            "AAAAAAAAAAAAAAAkZGluZgAAABxkcmVmAAAAAAAAAAEAAAAMdXJsIAAAAAEAAAE+c3RibAAAALpzdHNkAAAAAAAAAAEAAACqYXZj" +
            "MQAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAeAAEAASAAAAEgAAAAAAAAAAQxMYXZjIGxpYngyNjQAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "ABj//wAAADBhdmNDAWQQH//hABRnZBAfrLgPBNgIgAAAAwCAAAAKAgEABWjuHLIs/fj4AAAAABBwYXNwAAAAAQAAAAEAAAAUYnRy" +
            "dAAAAAAAAA16AAANegAAAChzdHRzAAAAAAAAAAMAAAABAAAEAAAAAAIAAAwAAAAAAQAABAAAAAAcc3RzYwAAAAAAAAABAAAAAQAA" +
            "AAQAAAABAAAAJHN0c3oAAAAAAAAAAAAAAAQAAABUAAAAVwAAAFcAAABXAAAAFHN0Y28AAAAAAAAAAQAAADAAAAA9dWR0YQAAADVt" +
            "ZXRhAAAAAAAAACFoZGxyAAAAAAAAAABtZGlyYXBwbAAAAAAAAAAAAAAAAAhpbHN0");
        var path = Path.Combine(_folder.FullName, "variable.mp4");
        await File.WriteAllBytesAsync(path, bytes);
        using var video = await VideoArtwork.OpenAsync(path, default);
        var clip = new VideoEdits(TimeSpan.Zero, video.Duration, 100, false, 50, 50);
        var size = new ArtworkSize(160, 90);
        var pixels = new byte[size.Width * size.Height * 4];
        foreach (var ms in new[] { 0, 99, 100, 120, 399, 400, 660, 699, 700, 790, 125, 650, 0 })
        {
            var image = await VideoEditor.RenderAsync(video, new(), clip, TimeSpan.FromMilliseconds(ms), size, default);
            image.CopyPixels(pixels, size.Width * 4, 0);
            (int R, int G, int B) expected = ms switch
            {
                < 100 => (255, 0, 0),
                < 400 => (0, 0, 255),
                < 700 => (0, 128, 0),
                _ => (255, 255, 0),
            };
            var center = (size.Height / 2 * size.Width + size.Width / 2) * 4;
            Assert.InRange(Math.Abs(pixels[center + 2] - expected.R), 0, 12);
            Assert.InRange(Math.Abs(pixels[center + 1] - expected.G), 0, 12);
            Assert.InRange(Math.Abs(pixels[center] - expected.B), 0, 12);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_WEBM")]
    [Trait("Category", "Integration")]
    public async Task WebMCanRewindEvenWhenWindowsDoesNotSupportIndexedSeeks()
    {
        // Eight synthetic solid-colour VP8 keyframes, 64 x 64 at four fps.
        var bytes = Convert.FromBase64String(
            "GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZ0NVFUmpZqIq17GDD0JARImIQJ9AAAAAAABNgIV0ZXN0c1dB" +
            "hXRlc3RzFlSua6OuodeBAXPFgQGDgQGGhVZfVlA4I+ODhA7msoDghrCBQLqBQB9DtnXN54EAo8iBAACAsAMAnQEqQABAAD4ZDIVC" +
            "IQRBAAQAYS0gDsAfgAAEDdTUAV4hbkAA/v7iaX//+2aP7Zo/tmj/7Zo//+bArmufc0AAAAAfQ7Z1w+eB+qO+gQAAgDADAJ0BKkAA" +
            "QAA+GQyFQiEEQQAEAGEtIAACBupqAK8QtyAA/v7OmP//82Af/82Af/82Af+acAAAAAAfQ7Z1zueCAfSjyIEAAICwAwCdASpAAEAA" +
            "PhkMhUIhBEEABABhLSAOwB+AAAQN1NQBXiFuQAD+/que///uwv92F/uwv/3YX//+WfP4bOjAAAAAAB9DtnXQ54IC7qPKgQAAgLAD" +
            "AJ0BKkAAQAA+GQyFQiEEQQAEAGEtIA7AH4AABA3U1AFeIW5AAP7+iB7//+e0fntH57R/57R//92T/bJ/tk/9wgAAAAAfQ7Z10OeC" +
            "A+ijyoEAAICwAwCdASpAAEAAPhkMhUIhBEEABABhLSAOwB+AAAQN1NQBXiFuQAD+/lRi//+0s/Us/Us/x5f//0cb9HG/Rxv/RcAA" +
            "AAAAH0O2dcznggTio8aBAACAcAMAnQEqQABAAD4ZDIVCIQRBAAQAYS0gDsAABA3U1AFeIW5AAP7+F/v/7UwSRlL///7sL/+7C//u" +
            "wv/3WAAAAAAAH0O2dcznggXco8aBAACAcAMAnQEqQABAAD4ZDIVCIQRBAAQAYS0gDsAABA3U1AFeIW5AAP79rgf/9bXtvDKD//+V" +
            "If/lSH/5Uh/8pEAAAAAAH0O2ddDnggbWo8qBAACA8AMAnQEqQABAAD4ZDIVCIQRBAAQAYS0gDsAfgB+AAARcYBdTUAV1AAD+/UsZ" +
            "//9uzTGP394n//+v5/6/n/r+f/18AAAAABxTu2vzu4uzgQC3hveBAfGBT7uLs4H6t4b3gQHxgaG7jLOCAfS3hveBAfGB6buNs4IC" +
            "7reH94EB8YIBPLuNs4ID6LeH94EB8YIBkbuNs4IE4reH94EB8YIB5ruNs4IF3LeH94EB8YICN7uNs4IG1reH94EB8YICiA==");
        var path = Path.Combine(_folder.FullName, "sample.webm");
        await File.WriteAllBytesAsync(path, bytes);
        using var video = await VideoArtwork.OpenAsync(path, default);
        Assert.Equal(new ArtworkSize(64, 64), video.OriginalSize);
        Assert.Equal(TimeSpan.FromSeconds(2), video.Duration);
        var first = video.ReadFrame(TimeSpan.Zero, default);
        var last = video.ReadFrame(video.Duration, default);
        Assert.True(first[0] > 180 && first[2] < 40);
        Assert.True(last[2] > 180 && last[0] < 40);
        Assert.Equal(first, video.ReadFrame(TimeSpan.Zero, default));
        Assert.Equal(last, video.ReadFrame(video.Duration, default));
    }
}
