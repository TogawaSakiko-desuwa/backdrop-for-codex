using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using BackdropForCodex.App.Services.Preferences;

namespace BackdropForCodex.App.Services.Updates;

/// <summary>
/// The installed EXE stays at the shortcut target until its signed successor has actually
/// initialized. Only a normal tray exit publishes the pending manifest. A crash during
/// the first launch leaves the original program and a consumed (non-retryable) manifest.
/// </summary>
internal sealed class PortableUpdate(string executable, Version current, UpdateFeed feed)
{
    private const string StagingName = ".backdrop-updates";
    private const string FileName = "BackdropForCodex.exe";
    private readonly string _directory = Path.Combine(Path.GetDirectoryName(executable)!, StagingName);

    internal string Executable { get; } = executable;
    internal Version Current { get; } = current;
    internal UpdateFeed Feed { get; } = feed;
    internal string Pending => Path.Combine(_directory, "pending.json");
    internal string Trial => Path.Combine(_directory, "trial.json");
    internal string Backup => Path.Combine(_directory, "previous.bak");
    internal string Candidate(Version version) => Path.Combine(_directory, $"v{version}.exe");

    internal static PortableUpdate? ForCurrentProcess(bool trial)
    {
        var key = typeof(PortableUpdate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "BackdropUpdatePublicKey")?.Value;
        if (string.IsNullOrEmpty(key) || AppStoragePaths.IsLocalPreview ||
            !Version.TryParse(AppStoragePaths.ProductVersion, out var version) ||
            version.Build < 0 || version.Revision >= 0 || Environment.ProcessPath is not { } path)
        {
            return null;
        }

        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            return null;
        }

        var host = trial ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, FileName) : path;
        var install = new PortableUpdate(host, version, new UpdateFeed(key));
        return string.Equals(path, trial ? install.Candidate(version) : Path.Combine(Path.GetDirectoryName(path)!, FileName),
            StringComparison.OrdinalIgnoreCase) ? install : null;
    }

    private void ValidateDirectory(bool create)
    {
        var root = Path.GetPathRoot(Executable)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
        {
            throw new UnauthorizedAccessException();
        }

        for (var directory = new DirectoryInfo(Path.GetDirectoryName(Executable)!);
             directory is not null; directory = directory.Parent)
        {
            RejectLink(directory.FullName);
        }

        RejectLink(Executable);
        if (create)
        {
            Directory.CreateDirectory(_directory);
        }

        RejectLink(_directory);
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException();
        }
    }

    internal async Task StageAsync(UpdateManifest manifest, CancellationToken token)
    {
        if (manifest.Version <= Current)
        {
            throw new InvalidDataException();
        }

        ValidateDirectory(create: true);
        var path = Candidate(manifest.Version);
        // A cancelled/crashed session may have left a complete but uncommitted download.
        if (File.Exists(path))
        {
            RejectLink(path);
            File.Delete(path);
        }

        await Feed.DownloadAsync(manifest, path, token).ConfigureAwait(false);
    }

    internal void Publish(UpdateManifest manifest)
    {
        ValidateDirectory(create: false);
        if (manifest != Feed.Verify(manifest.Envelope) || manifest.Version <= Current)
        {
            throw new InvalidDataException();
        }

        WriteAtomic(Pending, manifest.Envelope);
    }

    internal static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    internal static byte[] ReadBounded(string path, int limit)
    {
        RejectLink(path);
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > limit)
        {
            throw new InvalidDataException();
        }

        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private UpdateManifest ReadTrial() => Feed.Verify(ReadBounded(Trial, UpdateFeed.MaxEnvelopeBytes));

    private static FileStream OpenVerified(string path, UpdateManifest manifest)
    {
        RejectLink(path);
        var stream = File.OpenRead(path);
        try
        {
            if (stream.Length is <= 0 or > 512 * 1024 * 1024 ||
                !Convert.ToHexString(SHA256.HashData(stream)).Equals(manifest.ExeSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException();
            }

            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Called by the original program before taking the single-instance mutex.
    internal bool TryActivate(Func<string, bool> launch, out Version? rejected)
    {
        rejected = null;
        if (!Directory.Exists(_directory))
        {
            return false;
        }

        try
        {
            ValidateDirectory(create: false);
            if (File.Exists(Trial))
            {
                var interrupted = ReadTrial();
                if (interrupted.Version > Current)
                {
                    rejected = interrupted.Version;
                }

                Discard(interrupted.Version);
                File.Delete(Trial);
            }

            // A successfully promoted trial still had its image mapped until the last exit.
            Discard(Current);
            if (!File.Exists(Pending))
            {
                return false;
            }

            File.Move(Pending, Trial);
            var manifest = ReadTrial();
            if (manifest.Version <= Current)
            {
                File.Delete(Trial);
                return false;
            }

            rejected = manifest.Version;
            var candidate = Candidate(manifest.Version);
            using (OpenVerified(candidate, manifest))
            {
                if (launch(candidate))
                {
                    rejected = null;
                    return true;
                }
            }

            Discard(manifest.Version);
            File.Delete(Trial);
        }
        catch (Exception)
        {
            // Malformed state, sharing violations or an inaccessible directory must never
            // prevent the user from starting the original executable.
            rejected ??= Current;
            TryDeleteTrial();
        }

        return false;
    }

    internal void Discard(Version version)
    {
        ValidateDirectory(create: false);
        File.Delete(Candidate(version));
    }

    private void TryDeleteTrial()
    {
        try
        {
            ValidateDirectory(create: false);
            File.Delete(Trial);
        }
        catch (Exception)
        {
            // No executable is selected by a trial manifest alone.
        }
    }

    // Called only by the new app, after its workbench and notification area initialized.
    internal async Task PromoteAsync()
    {
        ValidateDirectory(create: false);
        var manifest = ReadTrial();
        if (manifest.Version != Current)
        {
            throw new InvalidDataException();
        }

        using var source = OpenVerified(Candidate(Current), manifest);
        byte[] previousHash;
        using (var previous = File.OpenRead(Executable))
        {
            previousHash = SHA256.HashData(previous);
        }

        var temp = Path.Combine(_directory, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                source.CopyTo(output);
                output.Flush(true);
            }

            // Windows may keep the launcher's image mapped briefly while it exits.
            for (var attempt = 0; ; attempt++)
            {
                ValidateDirectory(create: false);
                if (File.Exists(Backup))
                {
                    RejectLink(Backup);
                }

                // ReplaceFile needs the temporary image closed. Recheck on each retry.
                OpenVerified(temp, manifest).Dispose();

                try
                {
                    File.Replace(temp, Executable, Backup);
                    break;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Windows can report a failure after moving the original into its backup.
                    if (!File.Exists(Executable))
                    {
                        RejectLink(Backup);
                        using (var backup = File.OpenRead(Backup))
                        {
                            if (!SHA256.HashData(backup).AsSpan().SequenceEqual(previousHash))
                            {
                                throw;
                            }
                        }

                        File.Move(Backup, Executable);
                        throw;
                    }

                    if (attempt >= 10)
                    {
                        throw;
                    }

                    await Task.Delay(100).ConfigureAwait(false);
                }
            }

            TryDeleteTrial();
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
