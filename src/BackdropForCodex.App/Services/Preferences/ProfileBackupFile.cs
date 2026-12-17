using System.IO;
using System.Security.Cryptography;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.Services.Preferences;

/// <summary>A single local file, bound to the Windows user who made the backup.</summary>
internal static class ProfileBackupFile
{
    private const long MaximumFileBytes = SettingsRepository.MaximumDocumentBytes + (64 * 1024);
    private static readonly byte[] Header = "BackdropForCodex.Profiles.1\n"u8.ToArray();

    internal static Task SaveAsync(
        string path, SettingsV3 draft, bool overwrite, CancellationToken cancellationToken = default) =>
        Task.Run(() => LocalFileExport.Write(path, ProfileBackup.Extension, overwrite, file =>
        {
            var bytes = ProfileBackup.Export(draft);
            var protectedBytes = ProtectedData.Protect(bytes, Header, DataProtectionScope.CurrentUser);
            if (Header.Length + protectedBytes.Length > MaximumFileBytes)
            {
                throw new InvalidDataException("The protected profile backup exceeds the size limit.");
            }

            file.Write(Header);
            file.Write(protectedBytes);
        }, cancellationToken), cancellationToken);

    internal static Task<SettingsV3> ReadAsync(
        string path, SettingsV3 draft, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var source = ProfileBackup.ValidateLocation(path, mustExist: true);
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length <= Header.Length || input.Length > MaximumFileBytes)
            {
                throw new InvalidDataException("Invalid profile backup length.");
            }

            Span<byte> header = stackalloc byte[Header.Length];
            input.ReadExactly(header);
            if (!header.SequenceEqual(Header))
            {
                throw new InvalidDataException("Unrecognized profile backup.");
            }

            var protectedBytes = new byte[input.Length - Header.Length];
            input.ReadExactly(protectedBytes);
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = ProtectedData.Unprotect(protectedBytes, Header, DataProtectionScope.CurrentUser);
            return ProfileBackup.Restore(draft, bytes);
        }, cancellationToken);
}
