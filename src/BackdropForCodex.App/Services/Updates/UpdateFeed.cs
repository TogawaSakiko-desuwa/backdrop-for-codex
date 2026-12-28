using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace BackdropForCodex.App.Services.Updates;

internal sealed record UpdateManifest(Version Version, long Size, string Sha256, string ExeSha256, byte[] Envelope);

internal sealed class UpdateFeed(string publicKey, HttpClient client)
{
    internal const int MaxEnvelopeBytes = 16 * 1024;
    private const int MaxZipBytes = 256 * 1024 * 1024;
    private const int MaxExeBytes = 512 * 1024 * 1024;
    private const string Repository = "TogawaSakiko-desuwa/backdrop-for-codex";
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 16 };
    private static readonly HttpClient SharedClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });

    internal UpdateFeed(string publicKey) : this(publicKey, SharedClient) { }

    internal async Task<UpdateManifest?> CheckAsync(Version current, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var release = await ReadJsonAsync(Latest, 512 * 1024, timeout.Token).ConfigureAwait(false);
        using var document = JsonDocument.Parse(release, StrictJson);
        var metadata = document.RootElement;
        if (metadata.GetProperty("draft").GetBoolean() || metadata.GetProperty("prerelease").GetBoolean() ||
            metadata.GetProperty("tag_name").GetString() is not ['v', .. var tag])
        {
            throw new InvalidDataException("Expected a stable release.");
        }

        var version = ParseVersion(tag);
        if (version <= current)
        {
            return null;
        }

        // Derive both asset URLs locally. No URLs from the release metadata are followed.
        var envelope = await ReadJsonAsync(Asset(version, "update.json"), MaxEnvelopeBytes, timeout.Token)
            .ConfigureAwait(false);
        var manifest = Verify(envelope);
        return manifest.Version == version
            ? manifest
            : throw new InvalidDataException("The signed version does not match the release.");
    }

    internal UpdateManifest Verify(byte[] envelope)
    {
        if (envelope.Length is 0 or > MaxEnvelopeBytes)
        {
            throw new InvalidDataException("Invalid update manifest length.");
        }

        using var document = JsonDocument.Parse(envelope, StrictJson);
        var payload = document.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = document.RootElement.GetProperty("signature").GetBytesFromBase64();
        var key = Convert.FromBase64String(publicKey);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out var bytesRead);
        if (document.RootElement.GetPropertyCount() != 2 || bytesRead != key.Length ||
            verifier.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            signature.Length != 64 || !verifier.VerifyData(
                payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            throw new InvalidDataException("The release signature is invalid.");
        }

        using var signed = JsonDocument.Parse(payload, StrictJson);
        var data = signed.RootElement;
        var version = ParseVersion(data.GetProperty("version").GetString());
        var size = data.GetProperty("size").GetInt64();
        var sha256 = data.GetProperty("sha256").GetString();
        var exeSha256 = data.GetProperty("exeSha256").GetString();
        if (data.GetPropertyCount() != 4 || size is <= 0 or > MaxZipBytes ||
            sha256 is not { Length: 64 } || !sha256.All(Uri.IsHexDigit) ||
            exeSha256 is not { Length: 64 } || !exeSha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Invalid release size or digest.");
        }

        return new(version, size, sha256, exeSha256, envelope);
    }

    internal async Task DownloadAsync(
        UpdateManifest manifest, string destinationExe, CancellationToken cancellationToken)
    {
        if (manifest != Verify(manifest.Envelope))
        {
            throw new InvalidDataException("The update no longer matches its signed manifest.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        using var response = await GetAsync(Asset(manifest.Version, "win-x64.zip"), token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != manifest.Size)
        {
            throw new InvalidDataException("Unexpected download size.");
        }

        var temporary = Path.Combine(Path.GetDirectoryName(destinationExe)!, Path.GetRandomFileName());
        await using var zip = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await using var download = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await CopyVerifiedAsync(download, zip, manifest.Size, manifest.Sha256, token).ConfigureAwait(false);

        // Never use archive paths as filesystem paths, or unpack other files into a portable install.
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var executables = archive.Entries
            .Where(entry => entry.FullName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (executables is not [{ FullName: "BackdropForCodex.exe", Length: > 0 and <= MaxExeBytes } entry])
        {
            throw new InvalidDataException("Expected one top-level BackdropForCodex.exe.");
        }

        await using var input = await entry.OpenAsync(token).ConfigureAwait(false);
        var stagedExe = temporary + ".partial";
        var output = new FileStream(stagedExe, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 65536, FileOptions.Asynchronous);
        try
        {
            await using (output)
            {
                await CopyVerifiedAsync(input, output, entry.Length, manifest.ExeSha256, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            File.Move(stagedExe, destinationExe);
        }
        catch
        {
            File.Delete(stagedExe);
            throw;
        }
    }

    private static Version ParseVersion(string? value) =>
        Version.TryParse(value, out var version) && version.Build >= 0 && version.Revision == -1 &&
        version.ToString() == value
            ? version
            : throw new InvalidDataException("Expected a three-part stable version.");

    private static Uri Asset(Version version, string suffix) =>
        new($"https://github.com/{Repository}/releases/download/v{version}/BackdropForCodex-v{version}-{suffix}");

    private async Task<byte[]> ReadJsonAsync(Uri uri, int limit, CancellationToken token)
    {
        using var response = await GetAsync(uri, token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(limit, token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken token)
    {
        // GitHub redirects a release asset once to a signed CDN URL. Never forward credentials.
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("BackdropForCodex");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return response;
            }

            using (response)
            {
                if (attempt != 0 || uri == Latest ||
                    response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect) ||
                    response.Headers.Location is not
                    {
                        IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "", Fragment: "",
                        Host: "release-assets.githubusercontent.com" or "objects.githubusercontent.com",
                    } location)
                {
                    throw new HttpRequestException("Unexpected response from the release service.", null, response.StatusCode);
                }

                uri = location;
            }
        }
    }

    private static async Task CopyVerifiedAsync(
        Stream source, Stream destination, long size, string sha256, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > size)
            {
                throw new InvalidDataException("The file exceeds its expected length.");
            }

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }

        if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The file failed integrity verification.");
        }
    }
}
