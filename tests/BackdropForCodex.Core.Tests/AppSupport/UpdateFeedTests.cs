using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BackdropForCodex.App.Services.Updates;
using Xunit;
using static BackdropForCodex.Core.Tests.AppSupport.UpdateTestData;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class UpdateFeedTests : IDisposable
{
    private const string Latest = "https://api.github.com/repos/TogawaSakiko-desuwa/backdrop-for-codex/releases/latest";
    private const string Asset = "https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases/download/v1.10.0/BackdropForCodex-v1.10.0-";
    private const string Cdn = "https://release-assets.githubusercontent.com/release/123?token=example";
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("backdrop-update-");
    private string PublicKey => Convert.ToBase64String(_signer.ExportSubjectPublicKeyInfo());
    private string Destination => Path.Combine(_directory.FullName, "new.exe");

    [Fact]
    public async Task StableUpdate_UsesOnlyFixedAssetNamesAndStagesJustTheVerifiedExecutable()
    {
        var archive = Archive(Exe, "licenses/NOTICE", "README.md");
        var signed = Sign(archive);
        using var handler = new ReleaseHandler(Release(), Redirect(Cdn), Ok(signed), Redirect(Cdn), Ok(archive));
        using var client = new HttpClient(handler);
        var feed = new UpdateFeed(PublicKey, client);

        var update = await feed.CheckAsync(new Version(1, 9, 9, 0), CancellationToken.None);
        Assert.NotNull(update);
        Assert.Equal(new Version(1, 10, 0), update.Version);
        Assert.Equal(signed, update.Envelope);
        await feed.DownloadAsync(update, Destination, CancellationToken.None);

        Assert.Equal([Latest, Asset + "update.json", Cdn, Asset + "win-x64.zip", Cdn], handler.Urls);
        Assert.Equal(Executable, await File.ReadAllBytesAsync(Destination));
        Assert.Single(_directory.EnumerateFiles());
    }

    [Theory]
    [InlineData("v1.9.9")]
    [InlineData("v1.10.0")]
    public async Task CurrentOrOlderRelease_DoesNotFetchAssets(string tag)
    {
        using var handler = new ReleaseHandler(Release(tag));
        using var client = new HttpClient(handler);
        Assert.Null(await new UpdateFeed(PublicKey, client).CheckAsync(new Version(1, 10, 0), CancellationToken.None));
        Assert.Equal([Latest], handler.Urls);
    }

    [Theory]
    [InlineData("v1.10.0", true, false)]
    [InlineData("v1.10.0", false, true)]
    [InlineData("v1.10.0-preview", false, false)]
    [InlineData("v1.10.0.1", false, false)]
    [InlineData("v1.010.0", false, false)]
    [InlineData("v1.10.0/other", false, false)]
    [InlineData("1.10.0", false, false)]
    public async Task RejectsNonStableOrAmbiguousReleases(string tag, bool draft, bool prerelease)
    {
        using var handler = new ReleaseHandler(Release(tag, draft, prerelease));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new UpdateFeed(PublicKey, client).CheckAsync(new Version(1, 0, 0), CancellationToken.None));
        Assert.Equal([Latest], handler.Urls);
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("https://objects.githubusercontent.com.invalid/file")]
    [InlineData("https://user@objects.githubusercontent.com/file")]
    [InlineData("https://objects.githubusercontent.com:444/file")]
    [InlineData("/relative")]
    [InlineData("https://127.0.0.1/")]
    public async Task RefusesUntrustedRedirectBeforeFollowingIt(string target)
    {
        using var handler = new ReleaseHandler(Release(), Redirect(target));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new UpdateFeed(PublicKey, client).CheckAsync(new Version(1, 0, 0), CancellationToken.None));
        Assert.Equal([Latest, Asset + "update.json"], handler.Urls);
    }

    [Fact]
    public async Task RefusesRedirectChains()
    {
        using var handler = new ReleaseHandler(Release(), Redirect(Cdn), Redirect(Cdn));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new UpdateFeed(PublicKey, client).CheckAsync(new Version(1, 0, 0), CancellationToken.None));
        Assert.Equal([Latest, Asset + "update.json", Cdn], handler.Urls);
    }

    [Fact]
    public async Task RefusesMismatchedSignedVersion()
    {
        using var handler = new ReleaseHandler(Release("v1.10.1"), Ok(Sign(Archive(Exe))));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new UpdateFeed(PublicKey, client).CheckAsync(new Version(1, 0, 0), CancellationToken.None));
    }

    [Fact]
    public void VerificationRequiresPinnedKeyAndStrictSignedFields()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var archive = Archive(Exe);
        var wrongFeed = new UpdateFeed(Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()));
        Assert.Throws<InvalidDataException>(() => wrongFeed.Verify(Sign(archive)));
        var feed = new UpdateFeed(PublicKey);
        Assert.Throws<InvalidDataException>(() => feed.Verify(Sign(archive, size: 0)));
        Assert.Throws<InvalidDataException>(() => feed.Verify(Sign(archive, size: long.MaxValue)));
        Assert.Throws<InvalidDataException>(() => feed.Verify(Sign(archive, sha256: new string('g', 64))));
        Assert.Throws<InvalidDataException>(() => feed.Verify(Sign(archive, exeSha256: "abc")));
        Assert.Throws<InvalidDataException>(() => feed.Verify(new byte[UpdateFeed.MaxEnvelopeBytes + 1]));
        Assert.Throws<JsonException>(() => feed.Verify("""{"payload":"","payload":"","signature":""}"""u8.ToArray()));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("length")]
    [InlineData("executable")]
    [InlineData("duplicate")]
    [InlineData("nested")]
    [InlineData("other")]
    [InlineData("traversal")]
    public async Task FailedDownloadLeavesNoExecutableOrTemporaryFiles(string failure)
    {
        var archive = failure switch
        {
            "duplicate" => Archive(Exe, Exe),
            "nested" => Archive("app/" + Exe),
            "other" => Archive(Exe, "other.exe"),
            "traversal" => Archive("../" + Exe),
            _ => Archive(Exe),
        };
        var signed = Sign(archive,
            size: failure == "length" ? archive.Length + 1 : null,
            sha256: failure == "zip" ? new string('0', 64) : null,
            exeSha256: failure == "executable" ? new string('0', 64) : null);
        using var handler = new ReleaseHandler(Ok(archive));
        using var client = new HttpClient(handler);
        var feed = new UpdateFeed(PublicKey, client);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            feed.DownloadAsync(feed.Verify(signed), Destination, CancellationToken.None));
        Assert.Empty(_directory.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task DownloadNeverOverwritesAnExistingFile()
    {
        var archive = Archive(Exe);
        using var handler = new ReleaseHandler(Ok(archive));
        using var client = new HttpClient(handler);
        var feed = new UpdateFeed(PublicKey, client);
        await File.WriteAllTextAsync(Destination, "original");
        await Assert.ThrowsAsync<IOException>(() =>
            feed.DownloadAsync(feed.Verify(Sign(archive)), Destination, CancellationToken.None));
        Assert.Equal("original", await File.ReadAllTextAsync(Destination));
        Assert.Single(_directory.EnumerateFiles());
    }

    private byte[] Sign(byte[] archive, long? size = null, string? sha256 = null, string? exeSha256 = null) =>
        CreateEnvelope(_signer, archive, size, sha256, exeSha256);

    private static HttpResponseMessage Release(string tag = "v1.10.0", bool draft = false, bool prerelease = false) =>
        Ok(JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft, prerelease, url = "https://untrusted.invalid" }));

    private static HttpResponseMessage Redirect(string target) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) } };

    public void Dispose()
    {
        _signer.Dispose();
        _directory.Delete(recursive: true);
    }
}

internal static class UpdateTestData
{
    internal const string Exe = "BackdropForCodex.exe";
    internal static readonly byte[] Executable = "test executable"u8.ToArray();

    internal static byte[] CreateEnvelope(
        ECDsa signer, byte[] archive, long? size = null, string? sha256 = null, string? exeSha256 = null)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = "1.10.0",
            size = size ?? archive.Length,
            sha256 = sha256 ?? Convert.ToHexStringLower(SHA256.HashData(archive)),
            exeSha256 = exeSha256 ?? Convert.ToHexStringLower(SHA256.HashData(Executable)),
        });
        var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
    }

    internal static byte[] Archive(params string[] names)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(Executable);
            }
        }
        return buffer.ToArray();
    }

    internal static HttpResponseMessage Ok(byte[] content) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    internal sealed class ReleaseHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.NotEmpty(request.Headers.UserAgent);
            Assert.Null(request.Headers.Authorization);
            Urls.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(responses[Urls.Count - 1]);
        }
    }

}
