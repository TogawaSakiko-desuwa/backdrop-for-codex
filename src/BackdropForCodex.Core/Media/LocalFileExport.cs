using System.ComponentModel;

namespace BackdropForCodex.Core.Media;

/// <summary>Publishes a completed local export without truncating an earlier file during encoding.</summary>
public static class LocalFileExport
{
    private sealed record FileVersion(LocalFileIdentity Identity, long Length, DateTime ModifiedAt);

    public static void Write(
        string path,
        string extension,
        bool overwrite,
        Action<Stream> encode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encode);
        cancellationToken.ThrowIfCancellationRequested();
        var destination = ValidateLocation(path, extension, mustExist: false);
        var original = ReadVersion(destination);
        if (original is not null && !overwrite)
        {
            throw new IOException("The destination already exists.");
        }

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".backdrop-{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                encode(file);
                file.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Rendering a large image can take seconds. A new file at this name
            // isn't the one the user approved replacing in the save picker.
            _ = ValidateLocation(destination, extension, mustExist: false);
            if (original is not null && ReadVersion(destination) != original)
            {
                throw new IOException("The destination changed during export.");
            }

            File.Move(temporary, destination, overwrite: original is not null);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    internal static string ValidateLocation(string path, string extension, bool mustExist)
    {
        if (!LocalMediaCatalog.IsLocalPath(path) ||
            !string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Select a local file with the expected extension.");
        }

        var fullPath = Path.GetFullPath(path);
        WindowsLocalFileIdentity.EnsureInputPathTargetsLocalVolume(fullPath);
        _ = WindowsLocalFileIdentity.ReadAttributesWithoutLinks(Path.GetDirectoryName(fullPath)!);
        if (mustExist || File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            var attributes = WindowsLocalFileIdentity.ReadAttributesWithoutLinks(fullPath);
            if ((attributes & (FileAttributes.Device | FileAttributes.Directory | FileAttributes.Offline)) != 0)
            {
                throw new InvalidDataException("Select a regular local file.");
            }
        }

        return fullPath;
    }

    private static FileVersion? ReadVersion(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var resolved = WindowsLocalFileIdentity.ResolveFinalPath(handle);
            return new FileVersion(WindowsLocalFileIdentity.Read(handle, resolved),
                RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle));
        }
        catch (Win32Exception exception)
        {
            throw new IOException("Cannot check the export destination.", exception);
        }
    }
}
