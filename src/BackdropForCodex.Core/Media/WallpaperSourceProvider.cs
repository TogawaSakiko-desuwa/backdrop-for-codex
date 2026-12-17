using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BackdropForCodex.Core.Media;

public sealed record LocalFileIdentity(uint VolumeSerialNumber, ulong FileIndex);

/// <summary>
/// A caller-owned lifetime token for one validated media object. For path-backed media, the final
/// path, file identity, and metadata describe the same object retained by the lease's open handle.
/// The caller must dispose the lease when use ends; its snapshots are not authorization after the
/// retained resource has been released.
/// </summary>
public interface IDirectMediaLease : IAsyncDisposable
{
    MediaReference Reference { get; }

    string ResolvedPath { get; }

    LocalFileIdentity FileIdentity { get; }

    MediaFileMetadata Metadata { get; }
}

/// <summary>
/// Separates durable or advisory source metadata from the caller-owned lease required for runtime
/// use. Resolving or validating a reference does not transfer ownership and cannot replace a live
/// <see cref="IDirectMediaLease"/>.
/// </summary>
public interface IWallpaperSourceProvider
{
    MediaSourceKind SourceKind { get; }

    /// <summary>
    /// Discovers already-known sources without scanning arbitrary user directories. Local-file
    /// selection is user-directed, so its provider returns an empty collection.
    /// </summary>
    ValueTask<IReadOnlyList<WallpaperSourceDescriptor>> DiscoverAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves and normalizes a durable source reference. This is metadata preparation only and is
    /// never an authorization substitute for acquiring a lease.
    /// </summary>
    ValueTask<WallpaperSourceResolution> ResolveAsync(
        MediaReference reference,
        CancellationToken cancellationToken = default);
}

public interface IDirectMediaSourceProvider : IWallpaperSourceProvider
{
    /// <summary>
    /// Acquires and transfers a caller-owned direct-media lease. A path-backed provider must open the
    /// source first, resolve its final target, and validate identity and metadata through that same
    /// retained handle so validation does not depend on reopening a mutable path. Ownership
    /// transfers only on successful completion; the provider releases provisional resources on
    /// failure or cancellation, and the caller must dispose a successfully returned lease.
    /// </summary>
    ValueTask<IDirectMediaLease> AcquireDirectMediaLeaseAsync(
        MediaReference reference,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Opens one read-only local file handle, resolves its final target, validates that target through
/// the same handle, and transfers that handle into the returned lease. Failure or cancellation
/// closes any provisional handle; disposing the lease releases the successful pin.
/// </summary>
public sealed class LocalFileWallpaperSourceProvider : IDirectMediaSourceProvider
{
    private readonly IMediaStreamInspector _inspector;

    public LocalFileWallpaperSourceProvider(IMediaStreamInspector? inspector = null)
    {
        _inspector = inspector ?? new MediaFileInspector();
    }

    public MediaSourceKind SourceKind => MediaSourceKind.LocalFile;

    public ValueTask<IReadOnlyList<WallpaperSourceDescriptor>> DiscoverAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<WallpaperSourceDescriptor>>(
            Array.Empty<WallpaperSourceDescriptor>());
    }

    public async ValueTask<WallpaperSourceResolution> ResolveAsync(
        MediaReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        await using var lease = await AcquireDirectMediaLeaseAsync(reference, cancellationToken)
            .ConfigureAwait(false);
        return DescribeLease(lease);
    }

    /// <summary>Resolves the file and keeps that same inspected handle open for the caller.</summary>
    public async ValueTask<(WallpaperSourceResolution Resolution, IDirectMediaLease Lease)>
        AcquireResolvedLeaseAsync(MediaReference reference, CancellationToken cancellationToken = default)
    {
        var lease = await AcquireDirectMediaLeaseAsync(reference, cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolution = DescribeLease(lease);
            if (resolution.CanonicalReference.MediaId != reference.MediaId ||
                resolution.CanonicalReference.SourceKind != reference.SourceKind)
            {
                throw new WallpaperSourceCapabilityException("The acquired local media identity changed.");
            }

            return (resolution, lease);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private WallpaperSourceResolution DescribeLease(IDirectMediaLease lease)
    {
        var contentKind = lease.Metadata.Kind switch
        {
            MediaKind.Image => WallpaperContentKind.Image,
            MediaKind.Video => WallpaperContentKind.Video,
            _ => throw new WallpaperSourceCapabilityException(
                "The validated local media has no direct delivery contract."),
        };
        var displayName = Path.GetFileName(lease.ResolvedPath);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = "Local media";
        }

        var descriptor = new WallpaperSourceDescriptor(
            SourceKind,
            lease.Reference.SourceIdentifier,
            displayName,
            contentKind,
            WallpaperDeliveryKind.DirectMedia,
            WallpaperDeliveryCapabilities.None);
        return new WallpaperSourceResolution(lease.Reference, descriptor, lease.Metadata);
    }

    public async ValueTask<IDirectMediaLease> AcquireDirectMediaLeaseAsync(
        MediaReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var snapshot = reference.Snapshot();
        if (snapshot.SourceKind != SourceKind)
        {
            throw new MediaSourceNotSupportedException(snapshot.SourceKind);
        }

        cancellationToken.ThrowIfCancellationRequested();
        FileStream? stream = null;
        try
        {
            stream = OpenReadLease(snapshot.SourceIdentifier);
            var resolvedPath = WindowsLocalFileIdentity.ResolveFinalPath(stream.SafeFileHandle);
            var identity = WindowsLocalFileIdentity.Read(stream.SafeFileHandle, resolvedPath);
            var metadata = await _inspector
                .InspectAsync(stream, resolvedPath, cancellationToken)
                .ConfigureAwait(false);

            var lease = new LocalFileMediaLease(
                snapshot with
                {
                    SourceIdentifier = resolvedPath,
                    LastKnownKind = metadata.Kind,
                },
                resolvedPath,
                identity,
                metadata,
                stream);
            stream = null;
            return lease;
        }
        catch (MediaValidationException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (FileNotFoundException exception)
        {
            throw new MediaValidationException("The media file was not found.", exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            throw new MediaValidationException("The media file was not found.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new MediaValidationException("The media file could not be opened.", exception);
        }
        catch (IOException exception)
        {
            throw new MediaValidationException("The media file could not be read.", exception);
        }
        catch (Win32Exception exception)
        {
            throw new MediaValidationException("The media file identity could not be verified.", exception);
        }
        finally
        {
            stream?.Dispose();
        }
    }

    private static FileStream OpenReadLease(string path)
    {
        if (IsNetworkOrUnsupportedDevicePath(path))
        {
            throw new MediaValidationException("Network media paths are not supported.");
        }

        // Reject mapped network drives before opening the path. The final handle is checked again
        // below because a local-looking path can still traverse a reparse point.
        WindowsLocalFileIdentity.EnsureInputPathTargetsLocalVolume(path);

        // FileShare.Read keeps the selected object readable by Chromium while preventing ordinary
        // writes, replacement, rename, and deletion for the complete injection lifetime.
        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static bool IsNetworkOrUnsupportedDevicePath(string path)
    {
        const string extendedDosPrefix = @"\\?\";
        if (!path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        // Extended-length DOS paths are local candidates; the opened handle and its resolved
        // volume are still verified below. UNC, device, and volume-GUID inputs are rejected.
        return !path.StartsWith(extendedDosPrefix, StringComparison.Ordinal) ||
            path.Length < extendedDosPrefix.Length + 3 ||
            !char.IsAsciiLetter(path[extendedDosPrefix.Length]) ||
            path[extendedDosPrefix.Length + 1] != ':' ||
            path[extendedDosPrefix.Length + 2] != '\\';
    }

    internal sealed class LocalFileMediaLease(
        MediaReference reference,
        string resolvedPath,
        LocalFileIdentity fileIdentity,
        MediaFileMetadata metadata,
        IDisposable stream) : IDirectMediaLease
    {
        private readonly SemaphoreSlim _disposeGate = new(1, 1);
        private IDisposable? _stream =
            stream ?? throw new ArgumentNullException(nameof(stream));

        public MediaReference Reference { get; } = reference;

        public string ResolvedPath { get; } = resolvedPath;

        public LocalFileIdentity FileIdentity { get; } = fileIdentity;

        public MediaFileMetadata Metadata { get; } = metadata;

        public async ValueTask DisposeAsync()
        {
            await _disposeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var retainedStream = _stream;
                if (retainedStream is null)
                {
                    return;
                }

                retainedStream.Dispose();
                _stream = null;
            }
            finally
            {
                _disposeGate.Release();
            }
        }

        public override string ToString() =>
            $"{nameof(LocalFileMediaLease)} {{ Metadata = {Metadata}, FileIdentity = {FileIdentity}, ResolvedPath = <redacted> }}";
    }
}

internal static class WindowsLocalFileIdentity
{
    private const uint FileTypeDisk = 0x0001;
    private const uint FileAttributeDirectory = 0x0010;

    public static void EnsureInputPathTargetsLocalVolume(string path) =>
        EnsureLocalPath(NormalizeDosPath(path));

    // Walk from the root so a junction cannot redirect the next metadata lookup.
    // Preview and runtime still pin and inspect the final file independently.
    internal static FileAttributes ReadAttributesWithoutLinks(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ??
            throw new InvalidDataException("The local path has no volume root.");
        var current = root;
        var attributes = FileAttributes.Directory;
        foreach (var segment in fullPath[root.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Reparse-point paths are not supported.");
            }
        }

        return attributes;
    }

    public static string ResolveFinalPath(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Local media leases require Windows.");
        }

        var capacity = 512;
        while (true)
        {
            var builder = new StringBuilder(capacity);
            var length = GetFinalPathNameByHandle(
                handle,
                builder,
                checked((uint)builder.Capacity),
                flags: 0);
            if (length == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            if (length < builder.Capacity)
            {
                var resolvedPath = NormalizeDosPath(builder.ToString());
                EnsureLocalPath(resolvedPath);
                return resolvedPath;
            }

            capacity = checked((int)length + 1);
        }
    }

    public static LocalFileIdentity Read(SafeFileHandle handle, string resolvedPath)
    {
        if (GetFileType(handle) != FileTypeDisk)
        {
            throw new MediaValidationException("The media source is not a regular disk file.");
        }

        if (!GetFileInformationByHandle(handle, out var information))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        if ((information.FileAttributes & FileAttributeDirectory) != 0)
        {
            throw new MediaValidationException("The media source is not a regular file.");
        }

        EnsureLocalPath(resolvedPath);
        var fileIndex = ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow;
        return new LocalFileIdentity(information.VolumeSerialNumber, fileIndex);
    }

    private static string NormalizeDosPath(string path)
    {
        const string extendedUncPrefix = @"\\?\UNC\";
        const string extendedDosPrefix = @"\\?\";

        if (path.StartsWith(extendedUncPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[extendedUncPrefix.Length..];
        }

        if (path.StartsWith(extendedDosPrefix, StringComparison.Ordinal))
        {
            return path[extendedDosPrefix.Length..];
        }

        return path;
    }

    private static void EnsureLocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new MediaValidationException("Network media paths are not supported.");
        }

        var root = Path.GetPathRoot(path);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new MediaValidationException("The media file did not resolve to a local volume.");
        }

        DriveType driveType;
        try
        {
            driveType = new DriveInfo(root).DriveType;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new MediaValidationException(
                "The media file did not resolve to a stable local volume.",
                exception);
        }

        if (driveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown)
        {
            throw new MediaValidationException(
                "The media file did not resolve to a stable local volume.");
        }
    }

    [SuppressMessage(
        "Performance",
        "CA1838:Avoid StringBuilder parameters for P/Invokes",
        Justification = "GetFinalPathNameByHandle writes into a caller-owned bounded character buffer.")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        StringBuilder filePath,
        uint filePathLength,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(SafeFileHandle file);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}

public sealed class MediaSourceNotSupportedException : NotSupportedException
{
    public MediaSourceNotSupportedException(MediaSourceKind sourceKind)
        : base($"No wallpaper source provider is available for {sourceKind}.")
    {
        SourceKind = sourceKind;
    }

    public MediaSourceKind SourceKind { get; }
}
