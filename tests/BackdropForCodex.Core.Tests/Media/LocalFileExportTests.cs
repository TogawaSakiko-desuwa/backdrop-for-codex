using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.Media;

public sealed class LocalFileExportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileCreatedOrEditedDuringRenderingSurvivesTheExport(bool existing)
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-export-");
        var path = Path.Combine(folder.FullName, "Artwork.png");
        try
        {
            if (existing)
            {
                File.WriteAllText(path, "first");
            }

            Assert.ThrowsAny<IOException>(() => LocalFileExport.Write(path, ".png", overwrite: true, stream =>
            {
                stream.Write("finished"u8);
                File.WriteAllText(path, "other version");
            }, default));

            Assert.Equal("other version", File.ReadAllText(path));
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void FailureOrCancellationAfterWritingLeavesTheOriginalFileAlone()
    {
        var folder = Directory.CreateTempSubdirectory("Backdrop-export-");
        var path = Path.Combine(folder.FullName, "Profiles.backdrop");
        try
        {
            File.WriteAllText(path, "first");
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<InvalidOperationException>(() =>
                LocalFileExport.Write(path, ".backdrop", overwrite: true, stream =>
                {
                    stream.WriteByte(3);
                    throw new InvalidOperationException();
                }, default));
            Assert.Throws<OperationCanceledException>(() =>
                LocalFileExport.Write(path, ".backdrop", overwrite: true, stream =>
                {
                    stream.WriteByte(5);
                    cancellation.Cancel();
                }, cancellation.Token));
            Assert.Equal("first", File.ReadAllText(path));
            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("gallery.png")]
    [InlineData(@"C:\Images\file.png:stream.png")]
    [InlineData(@"\\network\share\file.png")]
    [InlineData(@"C:\Images\file.backdrop")]
    public void UnsupportedPathsAreRejectedBeforeAnyArtworkIsRendered(string path)
    {
        var rendered = false;
        Assert.Throws<InvalidDataException>(() =>
            LocalFileExport.Write(path, ".png", overwrite: false, _ => rendered = true, default));
        Assert.False(rendered);
    }
}
