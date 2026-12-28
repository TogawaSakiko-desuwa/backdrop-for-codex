using BackdropForCodex.App.Services.Switching;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class SwitchingStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("backdrop-rules-");
    private string FilePath => Path.Combine(_directory.FullName, "switching.json");

    [Fact]
    public void MissingFileIsOffAndReadingItDoesNotCreateAnyFiles()
    {
        var store = new SwitchingStore(Path.Combine(_directory.FullName, "missing", "switching.json"));
        Assert.Equal(SwitchingMode.Off, store.Load().Mode);
        store.Reset();
        Assert.Empty(_directory.EnumerateFileSystemInfos());
        store.Save(new SwitchingRules { IntervalMinutes = 60 });
        Assert.Equal(60, store.Load().IntervalMinutes);
    }

    [Fact]
    public void RoundTripPreservesOrderAndInactiveRulesIndependentlyOfWallpaperSettings()
    {
        var store = new SwitchingStore(FilePath);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var rules = new SwitchingRules
        {
            Mode = SwitchingMode.Playlist,
            Playlist = [second, first],
            IntervalMinutes = 37,
            Shuffle = true,
            Schedule = [new(22 * 60, second), new(9 * 60, first)],
            LightProfileId = first,
            DarkProfileId = second,
        };
        store.Save(rules);
        var saved = new SwitchingStore(FilePath).Load();
        Assert.Equal(rules.Mode, saved.Mode);
        Assert.Equal(rules.Playlist, saved.Playlist);
        Assert.Equal(rules.Schedule, saved.Schedule);
        Assert.Equal(37, saved.IntervalMinutes);
        Assert.True(saved.Shuffle);
        Assert.Equal(first, saved.LightProfileId);
        Assert.Equal(second, saved.DarkProfileId);
        store.Save(saved with { Mode = SwitchingMode.Schedule });
        Assert.Equal(SwitchingMode.Schedule, store.Load().Mode);
        Assert.Single(_directory.EnumerateFiles());
        store.Reset();
        Assert.Equal(SwitchingMode.Off, store.Load().Mode);
        Assert.Empty(_directory.EnumerateFiles());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"rules":{"mode":0}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{}}""")]
    [InlineData("""{"schemaVersion":2,"rules":{"mode":0}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":0,"unknown":true}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":0,"mode":1}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":1,"playlist":null}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":2,"schedule":[null]}}""")]
    [InlineData("""{"schemaVersion":1,"rules":{"mode":2,"schedule":[{"profileId":"01900000-0000-7000-9000-000000000000"}]}}""")]
    public void InvalidOrFutureDocumentsCannotBeOverwrittenBeforeExplicitReset(string content)
    {
        File.WriteAllText(FilePath, content);
        var store = new SwitchingStore(FilePath);
        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidDataException>(() => store.Save(new SwitchingRules()));
        Assert.Throws<InvalidDataException>(() => new SwitchingStore(FilePath).Save(new SwitchingRules()));
        Assert.Equal(content, File.ReadAllText(FilePath));
        store.Reset();
        store.Save(new SwitchingRules());
        Assert.Equal(SwitchingMode.Off, store.Load().Mode);
    }

    [Fact]
    public void OversizedDocumentsAreRejectedBeforePublicationOrParsing()
    {
        var store = new SwitchingStore(FilePath);
        var oversized = new SwitchingRules
        {
            Playlist = Enumerable.Range(0, 8000).Select(_ => Guid.CreateVersion7()).ToArray(),
        };
        Assert.Throws<InvalidDataException>(() => store.Save(oversized));
        Assert.Empty(_directory.EnumerateFiles());
        File.WriteAllBytes(FilePath, new byte[256 * 1024 + 1]);
        Assert.Throws<InvalidDataException>(() => store.Load());
        Assert.Throws<InvalidDataException>(() => store.Save(new SwitchingRules()));
        Assert.Equal(256 * 1024 + 1, new FileInfo(FilePath).Length);
    }

    [Fact]
    public void ExistingDocumentSurvivesInvalidEditsAndSharingViolations()
    {
        var store = new SwitchingStore(FilePath);
        store.Save(new SwitchingRules { IntervalMinutes = 5 });
        Assert.Throws<InvalidDataException>(() => store.Save(new SwitchingRules { IntervalMinutes = -1 }));
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => store.Save(new SwitchingRules()));
        }

        Assert.Equal(5, store.Load().IntervalMinutes);
        Assert.Single(_directory.EnumerateFiles());
    }

    [Fact]
    public void RejectsNetworkPathsBeforeAccessingTheShare()
    {
        var store = new SwitchingStore(@"\\unused.invalid\share\switching.json");
        Assert.Throws<UnauthorizedAccessException>(() => store.Load());
        Assert.Throws<UnauthorizedAccessException>(() => store.Save(new SwitchingRules()));
        Assert.Throws<UnauthorizedAccessException>(store.Reset);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
