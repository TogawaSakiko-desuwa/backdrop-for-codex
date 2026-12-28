using System.Text.Json;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

public sealed partial class SettingsRepository
{
    private static readonly SettingsDocumentCodec RollbackCodec = new(serializerOptions: null);

    private static bool IsVersion161Document(byte[] bytes)
    {
        try
        {
            if (SettingsDocumentCodec.ReadSchemaVersion(bytes) != SettingsV3.CurrentSchemaVersion)
            {
                return false;
            }

            // v1.6.1 rejects unknown properties even when their values are null or false.
            // Check the serialized shape, since those values disappear from a V3 snapshot.
            using var document = JsonDocument.Parse(bytes);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("automaticReadability", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (property.Name.Equals("profiles", StringComparison.OrdinalIgnoreCase) &&
                    ContainsProfileAppearance(property.Value))
                {
                    return false;
                }
            }

            _ = RollbackCodec.DeserializeVersion3(bytes);
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or SettingsValidationException or MediaReferenceValidationException)
        {
            return false;
        }
    }

    private static bool ContainsProfileAppearance(JsonElement profiles)
    {
        if (profiles.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        return profiles.EnumerateArray().Any(profile =>
            profile.ValueKind == JsonValueKind.Object &&
            profile.EnumerateObject().Any(property =>
                property.Name.Equals("appearance", StringComparison.OrdinalIgnoreCase)));
    }

    private async Task<FileStream> PreserveVersion161BackupAsync(
        byte[] originalBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            var wasMissing = ReadVersion161BackupAttributes() is null;
            if (wasMissing)
            {
                await PublishVersion161BackupAsync(originalBytes, cancellationToken).ConfigureAwait(false);
            }

            var attributes = ReadVersion161BackupAttributes();
            if (attributes is null || !IsRegularBackupFile(attributes.Value))
            {
                throw new IOException("The rollback backup path does not contain a regular file.");
            }

            var backup = OpenDocument(_version161BackupPath);
            try
            {
                var backupBytes = await ReadDocumentAsync(backup, cancellationToken).ConfigureAwait(false);
                if (originalBytes.AsSpan().SequenceEqual(backupBytes))
                {
                    // This also finishes publication after a crash between the move and the
                    // read-only attribute update. The original is still present in this case.
                    SetReadOnly(_version161BackupPath);
                }
                else if (wasMissing || (attributes.Value & FileAttributes.ReadOnly) == 0 ||
                         !IsVersion161Document(backupBytes))
                {
                    throw new IOException("The existing file is not the original settings or a protected rollback backup.");
                }

                // Deny modification and deletion until the settings replacement has committed.
                return backup;
            }
            catch
            {
                await backup.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingsRepositoryException(
                $"Could not preserve {Version161BackupFileName} before saving settings.",
                exception,
                SettingsRepositoryFailureReason.RollbackBackupUnavailable);
        }
    }

    private async Task PublishVersion161BackupAsync(
        byte[] originalBytes,
        CancellationToken cancellationToken)
    {
        string? temporaryPath = await WriteTemporaryDocumentAsync(
                _version161BackupPath, originalBytes, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var verificationBytes = await ReadDocumentAsync(temporaryPath, cancellationToken)
                .ConfigureAwait(false);
            if (!originalBytes.AsSpan().SequenceEqual(verificationBytes))
            {
                throw new IOException("The rollback backup could not be verified.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _version161BackupPath);
            temporaryPath = null;
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task<bool> IsManagedVersion161BackupAsync(CancellationToken cancellationToken)
    {
        try
        {
            var attributes = ReadVersion161BackupAttributes();
            if (attributes is null || !IsRegularBackupFile(attributes.Value) ||
                (attributes.Value & FileAttributes.ReadOnly) == 0)
            {
                return false;
            }

            var bytes = await ReadDocumentAsync(_version161BackupPath, cancellationToken)
                .ConfigureAwait(false);
            return IsVersion161Document(bytes);
        }
        catch (SettingsDocumentTooLargeException)
        {
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingsRepositoryException(
                $"Could not inspect {Version161BackupFileName} before resetting settings.",
                exception,
                SettingsRepositoryFailureReason.RollbackBackupUnavailable);
        }
    }

    private FileAttributes? ReadVersion161BackupAttributes()
    {
        try
        {
            return File.GetAttributes(_version161BackupPath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool IsRegularBackupFile(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
}
