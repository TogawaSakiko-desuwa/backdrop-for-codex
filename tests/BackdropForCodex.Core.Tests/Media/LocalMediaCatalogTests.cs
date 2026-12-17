using System.IO;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.Media;

public sealed class LocalMediaCatalogTests
{
    [Fact]
    public void DiscoveryIsShallowDeduplicatedAndDoesNotReadImageOrVideoContents()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-gallery-");
        try
        {
            var child = root.CreateSubdirectory("child");
            var sky = Path.Combine(root.FullName, "天空.JPG");
            var movie = Path.Combine(root.FullName, "sunset.WEBM");
            var hidden = Path.Combine(root.FullName, "hidden.png");
            File.WriteAllText(sky, "not a real image");
            File.WriteAllText(movie, "not a real video");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(root.FullName, "note.txt"), "note");
            File.WriteAllText(Path.Combine(child.FullName, "other.webp"), "other");
            using var locked = File.Open(sky, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var scan = LocalMediaCatalog.Discover(
                [sky, root.FullName, sky.ToUpperInvariant(), movie, root.FullName]);
            Assert.False(scan.Truncated);
            Assert.Equal(0, scan.UnavailableSources);
            Assert.Equal(2, scan.Entries.Count);
            var image = Assert.Single(scan.Entries, entry => entry.Kind == MediaKind.Image);
            Assert.Equal(sky, image.Path);
            Assert.Equal(16, image.SizeBytes);
            Assert.Equal("天空.JPG", image.Name);
            var video = Assert.Single(scan.Entries, entry => entry.Kind == MediaKind.Video);
            Assert.Equal(movie, video.Path);
            Assert.Equal(File.GetLastWriteTimeUtc(movie), video.ModifiedUtc);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.png")]
    [InlineData(@"Q:relative.jpg")]
    [InlineData(@"C:\folder\file.png:stream.jpg")]
    [InlineData(@"\\unused\share\pic.png")]
    [InlineData("//unused/share/pic.png")]
    [InlineData(@"\\?\UNC\unused\share\pic.png")]
    [InlineData(@"\\.\pipe\sample.mp4")]
    [InlineData("https://example.invalid/unused.png")]
    public void NonLocalAndNonFilePathsAreRejectedWithoutBeingOpened(string input)
    {
        Assert.False(LocalMediaCatalog.IsLocalPath(input));
        var scan = LocalMediaCatalog.Discover([input]);
        Assert.Empty(scan.Entries);
        Assert.Equal(1, scan.UnavailableSources);
    }

    [Fact]
    public void DiscoverySeparatesInaccessibleFromEmptyFoldersAndObservesCancellation()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-gallery-");
        try
        {
            var folder = root.CreateSubdirectory("selected.2026");
            var first = LocalMediaCatalog.Discover([folder.FullName]);
            Assert.Empty(first.Entries);
            Assert.Equal(0, first.UnavailableSources);
            folder.Delete();
            var missing = LocalMediaCatalog.Discover([folder.FullName]);
            Assert.Empty(missing.Entries);
            Assert.Equal(1, missing.UnavailableSources);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                LocalMediaCatalog.Discover([root.FullName], stop.Token));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void TheSizeLimitIsAppliedToDistinctSupportedItemsOnly()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-gallery-");
        try
        {
            string[] paths = ["first.mp4", "other.png", "third.jpg"];
            var inputs = paths.Select(name => Path.Combine(root.FullName, name)).ToArray();
            foreach (var path in inputs)
            {
                File.WriteAllBytes(path, []);
            }

            var exact = LocalMediaCatalog.Discover([inputs[0], inputs[1], inputs[0]], 2, default);
            Assert.Equal(2, exact.Entries.Count);
            Assert.False(exact.Truncated);
            var more = LocalMediaCatalog.Discover(inputs, 2, default);
            Assert.Equal(inputs.Take(2), more.Entries.Select(entry => entry.Path));
            Assert.True(more.Truncated);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("photo.jpg", MediaKind.Image)]
    [InlineData("PICTURE.JPEG", MediaKind.Image)]
    [InlineData("图.png", MediaKind.Image)]
    [InlineData("image.webp", MediaKind.Image)]
    [InlineData("MOVIE.mp4", MediaKind.Video)]
    [InlineData("film.WEBM", MediaKind.Video)]
    [InlineData("readme.mp4.exe", MediaKind.None)]
    [InlineData("image.png.lnk", MediaKind.None)]
    public void GallerySharesTheEditorMediaTypes(string name, MediaKind expected) =>
        Assert.Equal(expected, LocalMediaCatalog.InferKind(name));
}
