using System.IO;

namespace BackdropForCodex.App.Services.Preferences;

/// <summary>
/// The marker is independent of both settings schemas so that opening the workbench
/// does not rewrite the user's profile or prevent a downgrade.
/// </summary>
internal sealed class ReleaseHighlights
{
    private readonly string _seen;

    internal ReleaseHighlights(AppStoragePaths paths)
    {
        _seen = Path.Combine(Path.GetDirectoryName(paths.Settings)!, "whats-new-v1.7.seen");
        // Sample before initialization, which may create files on a clean installation.
        HasSeen = File.Exists(_seen);
        IsUpgrade = File.Exists(paths.Settings) || File.Exists(paths.Preferences);
    }

    internal bool IsUpgrade { get; }
    internal bool HasSeen { get; }

    internal bool TryMarkSeen()
    {
        if (HasSeen)
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_seen)!);
            using var marker = new FileStream(_seen, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never interrupt startup or repeat this dialog on a read-only profile.
            return false;
        }
    }
}
