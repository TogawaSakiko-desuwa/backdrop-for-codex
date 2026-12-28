using System.Security.Cryptography;
using BackdropForCodex.App.Services.Updates;
using Xunit;
using static BackdropForCodex.Core.Tests.AppSupport.UpdateTestData;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class PortableUpdateTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("backdrop-portable-");
    private readonly HttpClient _client;
    private readonly PortableUpdate _installed;
    private readonly UpdateManifest _manifest;
    private string Candidate => _installed.Candidate(_manifest.Version);
    private const string Original = "original executable";

    public PortableUpdateTests()
    {
        var path = Path.Combine(_directory.FullName, Exe);
        File.WriteAllText(path, Original);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var archive = Archive(Exe);
        _client = new HttpClient(new ReleaseHandler(Ok(archive)));
        var feed = new UpdateFeed(Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()), _client);
        _manifest = feed.Verify(CreateEnvelope(signer, archive));
        _installed = new PortableUpdate(path, new Version(1, 9, 9), feed);
    }

    [Fact]
    public async Task OnlySuccessfulTrialReplacesOriginalWithVerifiedFileAndKeepsBackup()
    {
        await _installed.StageAsync(_manifest, CancellationToken.None);
        Assert.Equal(Executable, await File.ReadAllBytesAsync(Candidate));
        Assert.False(File.Exists(_installed.Pending));
        Assert.False(_installed.TryActivate(_ => true, out var beforePublication));
        Assert.Null(beforePublication);

        _installed.Publish(_manifest);
        Assert.Equal(_manifest.Envelope, await File.ReadAllBytesAsync(_installed.Pending));
        string? launched = null;
        Assert.True(_installed.TryActivate(path => { launched = path; return true; }, out var rejected));
        Assert.Null(rejected);
        Assert.Equal(Candidate, launched);
        Assert.False(File.Exists(_installed.Pending));
        Assert.Equal(_manifest.Envelope, await File.ReadAllBytesAsync(_installed.Trial));
        Assert.Equal(Original, await File.ReadAllTextAsync(_installed.Executable));
        Assert.False(File.Exists(_installed.Backup));

        var trial = new PortableUpdate(_installed.Executable, _manifest.Version, _installed.Feed);
        await trial.PromoteAsync();
        Assert.Equal(Executable, await File.ReadAllBytesAsync(_installed.Executable));
        Assert.Equal(Original, await File.ReadAllTextAsync(_installed.Backup));
        Assert.False(File.Exists(_installed.Trial));
        Assert.False(trial.TryActivate(_ => true, out var afterPromotion));
        Assert.Null(afterPromotion);
        Assert.False(File.Exists(Candidate));
    }

    [Theory]
    [InlineData("1.10.0")]
    [InlineData("1.11.0")]
    public async Task EqualOrOlderSignedPackagesCannotBeStagedPublishedOrActivated(string version)
    {
        await StageAndPublishAsync();
        var newer = new PortableUpdate(_installed.Executable, Version.Parse(version), _installed.Feed);
        await Assert.ThrowsAsync<InvalidDataException>(() => newer.StageAsync(_manifest, CancellationToken.None));
        Assert.Throws<InvalidDataException>(() => newer.Publish(_manifest));
        Assert.False(newer.TryActivate(_ => true, out _));
        Assert.False(File.Exists(newer.Pending));
        Assert.False(File.Exists(newer.Trial));
        Assert.Equal(Original, await File.ReadAllTextAsync(newer.Executable));
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("oversized")]
    [InlineData("missing")]
    [InlineData("modified")]
    public async Task InvalidPackageCannotReachLaunchCallback(string damage)
    {
        await StageAndPublishAsync();
        switch (damage)
        {
            case "wrong-key":
                using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                {
                    await File.WriteAllBytesAsync(_installed.Pending, CreateEnvelope(other, Archive(Exe)));
                }
                break;
            case "oversized":
                await File.WriteAllBytesAsync(_installed.Pending, new byte[UpdateFeed.MaxEnvelopeBytes + 1]);
                break;
            case "missing":
                File.Delete(Candidate);
                break;
            case "modified":
                await File.WriteAllTextAsync(Candidate, "modified");
                break;
        }

        var launches = 0;
        Assert.False(_installed.TryActivate(_ => ++launches > 0, out var rejected));
        Assert.Equal(0, launches);
        Assert.NotNull(rejected);
        AssertOriginalIntact();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaunchFailureFallsBackAndDoesNotRetry(bool throws)
    {
        await StageAndPublishAsync();
        Assert.False(_installed.TryActivate(_ => throws ? throw new IOException() : false, out var rejected));
        Assert.Equal(_manifest.Version, rejected);
        AssertOriginalIntact();
        Assert.False(_installed.TryActivate(_ => true, out var next));
        Assert.Null(next);
    }

    [Fact]
    public async Task InterruptedFirstLaunchLeavesOriginalUsable()
    {
        await StageAndPublishAsync();
        Assert.True(_installed.TryActivate(_ => true, out _));
        Assert.False(_installed.TryActivate(_ => true, out var rejected));
        Assert.Equal(_manifest.Version, rejected);
        AssertOriginalIntact();
        Assert.False(File.Exists(Candidate));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("signature")]
    [InlineData("executable")]
    public async Task PromotionRevalidatesTrialBeforeReplacingOriginal(string damage)
    {
        await StageAndPublishAsync();
        Assert.True(_installed.TryActivate(_ => true, out _));
        if (damage == "signature")
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await File.WriteAllBytesAsync(_installed.Trial, CreateEnvelope(other, Archive(Exe)));
        }
        else if (damage == "executable")
        {
            await File.WriteAllTextAsync(Candidate, "modified");
        }

        var version = damage == "version" ? new Version(1, 11, 0) : _manifest.Version;
        var trial = new PortableUpdate(_installed.Executable, version, _installed.Feed);
        await Assert.ThrowsAsync<InvalidDataException>(trial.PromoteAsync);
        Assert.Equal(Original, await File.ReadAllTextAsync(_installed.Executable));
        Assert.False(File.Exists(_installed.Backup));
    }

    [Fact]
    public async Task CancellationBeforeDownloadLeavesNoPendingPackage()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _installed.StageAsync(_manifest, cancellation.Token));
        Assert.False(File.Exists(Candidate));
        AssertOriginalIntact();
    }

    [Fact]
    public async Task RejectsRedirectedStagingDirectoryWhenSymbolicLinksAreAvailable()
    {
        var target = _directory.CreateSubdirectory("separate");
        var link = Path.GetDirectoryName(_installed.Pending)!;
        try
        {
            Directory.CreateSymbolicLink(link, target.FullName);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return;
        }

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _installed.StageAsync(_manifest, CancellationToken.None));
        Assert.Throws<UnauthorizedAccessException>(() => _installed.Publish(_manifest));
        Assert.False(_installed.TryActivate(_ => true, out _));
        Assert.Empty(target.EnumerateFileSystemInfos());
        AssertOriginalIntact();
    }

    private async Task StageAndPublishAsync()
    {
        await _installed.StageAsync(_manifest, CancellationToken.None);
        _installed.Publish(_manifest);
    }

    private void AssertOriginalIntact()
    {
        Assert.Equal(Original, File.ReadAllText(_installed.Executable));
        Assert.False(File.Exists(_installed.Pending));
        Assert.False(File.Exists(_installed.Trial));
        Assert.False(File.Exists(_installed.Backup));
    }

    public void Dispose()
    {
        _client.Dispose();
        _directory.Delete(recursive: true);
    }
}
