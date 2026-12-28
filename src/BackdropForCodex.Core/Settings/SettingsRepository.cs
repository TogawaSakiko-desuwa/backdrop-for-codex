using System.Text.Json;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

/// <summary>
/// Owns the Settings V3 document, strict legacy migration, and same-directory atomic publication.
/// </summary>
public sealed partial class SettingsRepository : ISettingsRepository
{
    public const long MaximumDocumentBytes = 1024 * 1024;

    public const string Version1BackupFileName = "settings.v1.backup.json";

    public const string Version2BackupFileName = "settings.v2.backup.json";
    public const string Version161BackupFileName = "settings.v1.6.1.backup.json";
    internal const string WriteLockFileName = ".settings.write-lock";

    private readonly string _settingsPath;
    private readonly string _directoryPath;
    private readonly string _version1BackupPath;
    private readonly string _version2BackupPath;
    private readonly string _version161BackupPath;
    private readonly string _writeLockPath;
    private readonly SettingsDocumentCodec _documentCodec;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposeState;

    public SettingsRepository(
        string settingsPath,
        JsonSerializerOptions? serializerOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        _settingsPath = Path.GetFullPath(settingsPath);

        _directoryPath = Path.GetDirectoryName(_settingsPath)
            ?? throw new ArgumentException(
                "The settings location must have a parent directory.",
                nameof(settingsPath));
        _version1BackupPath = Path.Combine(_directoryPath, Version1BackupFileName);
        _version2BackupPath = Path.Combine(_directoryPath, Version2BackupFileName);
        _version161BackupPath = Path.Combine(_directoryPath, Version161BackupFileName);
        _writeLockPath = Path.Combine(_directoryPath, WriteLockFileName);

        var fileName = Path.GetFileName(_settingsPath);
        if (fileName.Equals(Version1BackupFileName, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(Version2BackupFileName, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(Version161BackupFileName, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(WriteLockFileName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The settings document cannot use a reserved repository file name.",
                nameof(settingsPath));
        }

        _documentCodec = new SettingsDocumentCodec(serializerOptions);
    }

    public bool HasVersion1Backup
    {
        get
        {
            ThrowIfDisposed();
            return File.Exists(_version1BackupPath);
        }
    }

    public bool HasVersion2Backup
    {
        get
        {
            ThrowIfDisposed();
            return File.Exists(_version2BackupPath);
        }
    }

    public async Task<SettingsLoadResult> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SettingsV3> SaveAsync(
        SettingsV3 settings,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(settings);
        var canonicalSettings = settings.Snapshot();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var expectedDocument = await EnsureExistingDocumentCanBeReplacedAsync(
                    cancellationToken)
                .ConfigureAwait(false);
            await PublishAsync(
                    canonicalSettings,
                    cancellationToken,
                    expectedDocument)
                .ConfigureAwait(false);
            return canonicalSettings;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SettingsLoadResult> RestoreVersion1BackupAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (!Directory.Exists(_directoryPath))
            {
                return Recovery(SettingsRecoveryReason.Version1BackupInvalid);
            }

            using var writeLock = AcquireWriteLock();
            byte[] backupBytes;
            try
            {
                backupBytes = await ReadDocumentAsync(
                        _version1BackupPath,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return Recovery(SettingsRecoveryReason.Version1BackupInvalid);
            }

            SettingsV1 version1;
            try
            {
                var schemaVersion = SettingsDocumentCodec.ReadSchemaVersion(backupBytes);
                if (schemaVersion != SettingsV1.CurrentSchemaVersion)
                {
                    return Recovery(SettingsRecoveryReason.Version1BackupInvalid);
                }

                version1 = _documentCodec.DeserializeVersion1(backupBytes);
            }
            catch (Exception exception) when (
                exception is JsonException or SettingsValidationException)
            {
                return Recovery(SettingsRecoveryReason.Version1BackupInvalid);
            }

            try
            {
                var migrated = SettingsV2Migrator.Migrate(
                    SettingsV1Migrator.Migrate(version1));
                await PublishAsync(migrated, cancellationToken, writeLockHeld: true)
                    .ConfigureAwait(false);
                return new SettingsLoadResult.Ready(
                    migrated,
                    MigratedFromVersion1: true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SettingsRepositoryException exception) when (
                exception.Reason != SettingsRepositoryFailureReason.Unspecified)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or
                UnauthorizedAccessException or
                JsonException or
                SettingsValidationException or
                MediaReferenceValidationException or
                ArgumentException or
                NotSupportedException)
            {
                return Recovery(SettingsRecoveryReason.MigrationFailed);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SettingsV3> ResetAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (Directory.Exists(_directoryPath))
                {
                    using var writeLock = AcquireWriteLock();
                    var deleteRollbackBackup = await IsManagedVersion161BackupAsync(cancellationToken)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    DeleteFileIfPresent(_settingsPath, clearReadOnly: true);
                    DeleteFileIfPresent(_version1BackupPath, clearReadOnly: true);
                    DeleteFileIfPresent(_version2BackupPath, clearReadOnly: true);
                    if (deleteRollbackBackup)
                    {
                        DeleteFileIfPresent(_version161BackupPath, clearReadOnly: true);
                    }
                }
            }
            catch (SettingsRepositoryException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new SettingsRepositoryException(
                    "The settings repository could not be reset.",
                    exception);
            }

            return SettingsV3.CreateDefault().Snapshot();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _ = Interlocked.Exchange(ref _disposeState, 1);
        // The semaphore intentionally remains undisposed. An operation can pass the public
        // disposed check immediately before Dispose and already be waiting on the gate; retaining
        // the private semaphore lets that admitted caller observe the second check and unwind
        // without masking a completed write or becoming permanently stranded.
        GC.SuppressFinalize(this);
    }

    private async Task<SettingsLoadResult> LoadCoreAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsPath))
        {
            return new SettingsLoadResult.Ready(
                SettingsV3.CreateDefault().Snapshot(),
                MigratedFromVersion1: false);
        }

        byte[] documentBytes;
        try
        {
            documentBytes = await ReadDocumentAsync(_settingsPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SettingsDocumentTooLargeException)
        {
            return Recovery(SettingsRecoveryReason.DocumentTooLarge);
        }
        catch (FileNotFoundException)
        {
            return new SettingsLoadResult.Ready(
                SettingsV3.CreateDefault().Snapshot(),
                MigratedFromVersion1: false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return Recovery(SettingsRecoveryReason.DocumentCouldNotBeRead);
        }

        int schemaVersion;
        try
        {
            schemaVersion = SettingsDocumentCodec.ReadSchemaVersion(documentBytes);
        }
        catch (JsonException)
        {
            return Recovery(SettingsRecoveryReason.InvalidDocument);
        }

        if (schemaVersion > SettingsV3.CurrentSchemaVersion)
        {
            return new SettingsLoadResult.FutureReadOnly(
                schemaVersion,
                HasVersion1Backup,
                HasVersion2Backup);
        }

        if (schemaVersion == SettingsV3.CurrentSchemaVersion)
        {
            try
            {
                var settings = _documentCodec.DeserializeVersion3(documentBytes);
                return new SettingsLoadResult.Ready(
                    settings,
                    MigratedFromVersion1: false);
            }
            catch (Exception exception) when (
                exception is JsonException or
                SettingsValidationException or
                MediaReferenceValidationException)
            {
                return Recovery(SettingsRecoveryReason.InvalidDocument);
            }
        }

        if (schemaVersion == SettingsV2.CurrentSchemaVersion)
        {
            SettingsV2 version2;
            try
            {
                version2 = _documentCodec.DeserializeVersion2(documentBytes);
            }
            catch (Exception exception) when (
                exception is JsonException or
                SettingsValidationException or
                MediaReferenceValidationException)
            {
                return Recovery(SettingsRecoveryReason.InvalidDocument);
            }

            try
            {
                var migrated = SettingsV2Migrator.Migrate(version2);
                await PublishAsync(
                        migrated,
                        cancellationToken,
                        ExpectedDocumentState.Present(documentBytes),
                        SettingsV2.CurrentSchemaVersion)
                    .ConfigureAwait(false);
                return new SettingsLoadResult.Ready(
                    migrated,
                    MigratedFromVersion1: false,
                    MigratedFromVersion2: true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Version2BackupConflictException)
            {
                return Recovery(SettingsRecoveryReason.Version2BackupConflict);
            }
            catch (Exception exception) when (
                exception is IOException or
                UnauthorizedAccessException or
                JsonException or
                SettingsValidationException or
                MediaReferenceValidationException or
                ArgumentException or
                NotSupportedException)
            {
                return Recovery(SettingsRecoveryReason.MigrationFailed);
            }
        }

        if (schemaVersion != SettingsV1.CurrentSchemaVersion)
        {
            return Recovery(SettingsRecoveryReason.InvalidDocument);
        }

        SettingsV1 version1;
        try
        {
            version1 = _documentCodec.DeserializeVersion1(documentBytes);
        }
        catch (Exception exception) when (
            exception is JsonException or SettingsValidationException)
        {
            return Recovery(SettingsRecoveryReason.InvalidDocument);
        }

        try
        {
            var migrated = SettingsV2Migrator.Migrate(
                SettingsV1Migrator.Migrate(version1));
            await PublishAsync(
                    migrated,
                    cancellationToken,
                    ExpectedDocumentState.Present(documentBytes),
                    SettingsV1.CurrentSchemaVersion)
                .ConfigureAwait(false);
            return new SettingsLoadResult.Ready(
                migrated,
                MigratedFromVersion1: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Version1BackupConflictException)
        {
            return Recovery(SettingsRecoveryReason.Version1BackupConflict);
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException or
            SettingsValidationException or
            MediaReferenceValidationException or
            ArgumentException or
            NotSupportedException)
        {
            return Recovery(SettingsRecoveryReason.MigrationFailed);
        }
    }

    private SettingsLoadResult.RecoveryRequired Recovery(SettingsRecoveryReason reason) =>
        new(
            reason,
            File.Exists(_version1BackupPath),
            File.Exists(_version2BackupPath));

    private async Task<ExpectedDocumentState> EnsureExistingDocumentCanBeReplacedAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var state = await ReadCurrentDocumentAsync(cancellationToken).ConfigureAwait(false);
            if (!state.Exists)
            {
                return state;
            }

            var documentBytes = state.Bytes;
            var schemaVersion = SettingsDocumentCodec.ReadSchemaVersion(documentBytes);
            if (schemaVersion != SettingsV3.CurrentSchemaVersion)
            {
                throw new SettingsRepositoryException(
                    "Save refused because the current document is not a writable V3 document.");
            }

            _ = _documentCodec.DeserializeVersion3(documentBytes);
            return state;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SettingsRepositoryException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            JsonException or
            SettingsValidationException or
            MediaReferenceValidationException)
        {
            throw new SettingsRepositoryException(
                "Save refused because the current document requires recovery.",
                exception);
        }
    }

    private Task EnsureVersion1BackupAsync(
        byte[] originalBytes,
        CancellationToken cancellationToken) =>
        EnsureLegacyBackupAsync(
            originalBytes,
            _version1BackupPath,
            "V1",
            innerException => innerException is null
                ? new Version1BackupConflictException()
                : new Version1BackupConflictException(innerException),
            cancellationToken);

    private Task EnsureVersion2BackupAsync(
        byte[] originalBytes,
        CancellationToken cancellationToken) =>
        EnsureLegacyBackupAsync(
            originalBytes,
            _version2BackupPath,
            "V2",
            innerException => innerException is null
                ? new Version2BackupConflictException()
                : new Version2BackupConflictException(innerException),
            cancellationToken);

    private static async Task EnsureLegacyBackupAsync(
        byte[] originalBytes,
        string backupPath,
        string versionLabel,
        Func<Exception?, IOException> createConflictException,
        CancellationToken cancellationToken)
    {
        if (File.Exists(backupPath))
        {
            await VerifyExistingLegacyBackupAsync(
                    originalBytes,
                    backupPath,
                    createConflictException,
                    cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var directoryPath = Path.GetDirectoryName(backupPath)
            ?? throw new SettingsRepositoryException(
                $"The {versionLabel} backup location has no parent directory.");
        Directory.CreateDirectory(directoryPath);
        string? temporaryPath = await WriteTemporaryDocumentAsync(
                backupPath, originalBytes, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var verificationBytes = await ReadDocumentAsync(
                    temporaryPath,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!originalBytes.AsSpan().SequenceEqual(verificationBytes))
            {
                throw new IOException($"The {versionLabel} backup could not be verified.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporaryPath, backupPath);
                temporaryPath = null;
            }
            catch (IOException) when (File.Exists(backupPath))
            {
                await VerifyExistingLegacyBackupAsync(
                        originalBytes,
                        backupPath,
                        createConflictException,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            SetReadOnly(backupPath);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private static async Task VerifyExistingLegacyBackupAsync(
        byte[] originalBytes,
        string backupPath,
        Func<Exception?, IOException> createConflictException,
        CancellationToken cancellationToken)
    {
        byte[] backupBytes;
        try
        {
            backupBytes = await ReadDocumentAsync(
                    backupPath,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SettingsDocumentTooLargeException exception)
        {
            throw createConflictException(exception);
        }

        if (!originalBytes.AsSpan().SequenceEqual(backupBytes))
        {
            throw createConflictException(null);
        }

        SetReadOnly(backupPath);
    }

    private async Task PublishAsync(
        SettingsV3 settings,
        CancellationToken cancellationToken,
        ExpectedDocumentState? expectedDocument = null,
        int sourceSchemaVersion = SettingsV3.CurrentSchemaVersion,
        bool writeLockHeld = false)
    {
        var documentBytes = _documentCodec.SerializeVersion3(settings);
        if (expectedDocument is { Exists: true } && expectedDocument.Bytes.AsSpan().SequenceEqual(documentBytes))
        {
            // A repeated Apply still validates the exact file that was inspected. Avoid
            // creating, flushing and replacing a temporary copy of identical bytes.
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureExpectedDocumentUnchangedAsync(expectedDocument, cancellationToken).ConfigureAwait(false);
            return;
        }

        string? temporaryPath = null;
        try
        {
            Directory.CreateDirectory(_directoryPath);
            temporaryPath = await WriteTemporaryDocumentAsync(
                    _settingsPath, documentBytes, cancellationToken)
                .ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            using var writeLock = writeLockHeld ? null : AcquireWriteLock();
            var current = expectedDocument ?? await ReadVersion1RestoreTargetAsync(cancellationToken)
                .ConfigureAwait(false);
            if (current is not null)
            {
                await EnsureExpectedDocumentUnchangedAsync(current, cancellationToken)
                    .ConfigureAwait(false);
            }

            await using var rollbackBackup = await PreserveOriginalAsync(
                    current, sourceSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            if (current is { Exists: true })
            {
                await EnsureExpectedDocumentUnchangedAsync(current, cancellationToken)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            PublishTemporaryFile(temporaryPath, current?.Exists ?? true);
            temporaryPath = null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is SettingsRepositoryException or Version1BackupConflictException or
                Version2BackupConflictException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingsRepositoryException(
                "Settings could not be saved.",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task<FileStream?> PreserveOriginalAsync(
        ExpectedDocumentState? current,
        int sourceSchemaVersion,
        CancellationToken cancellationToken)
    {
        if (current is not { Exists: true })
        {
            return null;
        }

        switch (sourceSchemaVersion)
        {
            case SettingsV1.CurrentSchemaVersion:
                await EnsureVersion1BackupAsync(current.Bytes, cancellationToken).ConfigureAwait(false);
                return null;
            case SettingsV2.CurrentSchemaVersion:
                await EnsureVersion2BackupAsync(current.Bytes, cancellationToken).ConfigureAwait(false);
                return null;
            default:
                if (IsVersion161Document(current.Bytes))
                {
                    return await PreserveVersion161BackupAsync(current.Bytes, cancellationToken)
                        .ConfigureAwait(false);
                }

                return null;
        }
    }

    private async Task<ExpectedDocumentState?> ReadVersion1RestoreTargetAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await ReadCurrentDocumentAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SettingsDocumentTooLargeException)
        {
            // Explicit recovery may replace an oversized file, which cannot be a rollback candidate.
            return null;
        }
    }

    private async Task<ExpectedDocumentState> ReadCurrentDocumentAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await ReadDocumentAsync(_settingsPath, cancellationToken).ConfigureAwait(false);
            return ExpectedDocumentState.Present(bytes);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ExpectedDocumentState.Missing;
        }
    }

    private static async Task<string> WriteTemporaryDocumentAsync(
        string destinationPath,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        var temporaryPath = Path.Combine(
            Path.GetDirectoryName(destinationPath)!,
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        try
        {
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            return temporaryPath;
        }
        catch
        {
            TryDeleteTemporaryFile(temporaryPath);
            throw;
        }
    }

    private static async Task<byte[]> ReadDocumentAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = OpenDocument(path);
        return await ReadDocumentAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static FileStream OpenDocument(string path) =>
        new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<byte[]> ReadDocumentAsync(
        FileStream stream,
        CancellationToken cancellationToken)
    {
        if (stream.Length > MaximumDocumentBytes)
        {
            throw new SettingsDocumentTooLargeException();
        }

        using var memory = new MemoryStream(
            capacity: checked((int)Math.Min(stream.Length, MaximumDocumentBytes)));
        await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        if (memory.Length > MaximumDocumentBytes)
        {
            throw new SettingsDocumentTooLargeException();
        }

        return memory.ToArray();
    }

    private async Task EnsureExpectedDocumentUnchangedAsync(
        ExpectedDocumentState expectedDocument,
        CancellationToken cancellationToken)
    {
        ExpectedDocumentState current;
        try
        {
            current = await ReadCurrentDocumentAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingsRepositoryException(
                "Settings changed while an update was being prepared.",
                exception);
        }

        if (expectedDocument.Exists != current.Exists ||
            !expectedDocument.Bytes.AsSpan().SequenceEqual(current.Bytes))
        {
            throw new SettingsRepositoryException(
                "Settings changed while an update was being prepared.");
        }
    }

    private void PublishTemporaryFile(string temporaryPath, bool replaceExisting)
    {
        if (replaceExisting)
        {
            File.Replace(
                temporaryPath,
                _settingsPath,
                destinationBackupFileName: null,
                ignoreMetadataErrors: true);
            return;
        }

        File.Move(temporaryPath, _settingsPath);
    }

    private FileStream AcquireWriteLock()
    {
        try
        {
            // Keep the empty file in place so all processes targeting this directory use the
            // same guard. The operating system releases the exclusive handle on process exit.
            return new FileStream(_writeLockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new SettingsRepositoryException(
                "The settings write lock is unavailable. Close other instances and check folder access.",
                exception,
                SettingsRepositoryFailureReason.WriteLocked);
        }
    }

    private static void SetReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) == 0)
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
        }

        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) == 0)
        {
            throw new IOException("The legacy settings backup could not be marked read-only.");
        }
    }

    private static void DeleteFileIfPresent(string path, bool clearReadOnly)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var originalAttributes = File.GetAttributes(path);
        try
        {
            if (clearReadOnly &&
                (originalAttributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(
                    path,
                    originalAttributes & ~FileAttributes.ReadOnly);
            }

            File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(path))
            {
                try
                {
                    File.SetAttributes(path, originalAttributes);
                }
                catch (Exception attributeException) when (
                    attributeException is IOException or UnauthorizedAccessException)
                {
                    // Preserve the deletion failure as the primary error. The caller reports
                    // reset failure, and the next load still treats the surviving backup as
                    // recovery material rather than publishing new settings over it.
                }
            }

            throw;
        }
    }

    private static void TryDeleteTemporaryFile(string? temporaryPath)
    {
        if (temporaryPath is null)
        {
            return;
        }

        try
        {
            File.Delete(temporaryPath);
        }
        catch (IOException)
        {
            // Best effort cleanup of a private, unpublished temporary file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup of a private, unpublished temporary file.
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);

    private sealed class SettingsDocumentTooLargeException : IOException
    {
    }

    private sealed class Version1BackupConflictException : IOException
    {
        internal Version1BackupConflictException()
        {
        }

        internal Version1BackupConflictException(Exception innerException)
            : base("The existing V1 backup does not match the source document.", innerException)
        {
        }
    }

    private sealed class Version2BackupConflictException : IOException
    {
        internal Version2BackupConflictException()
        {
        }

        internal Version2BackupConflictException(Exception innerException)
            : base("The existing V2 backup does not match the source document.", innerException)
        {
        }
    }

    private sealed record ExpectedDocumentState(bool Exists, byte[] Bytes)
    {
        internal static ExpectedDocumentState Missing { get; } =
            new(Exists: false, Array.Empty<byte>());

        internal static ExpectedDocumentState Present(byte[] bytes) =>
            new(Exists: true, bytes.ToArray());
    }
}
