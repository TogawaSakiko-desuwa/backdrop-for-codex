using System.IO;
using System.Reflection;

namespace BackdropForCodex.App.Services.Preferences;

/// <summary>Local previews and release candidates must not overwrite the installed release.</summary>
internal sealed record AppStoragePaths(string Settings, string Preferences, string? StableImport)
{
    public static string ProductVersion { get; } = ReadProductVersion();

    public static bool IsLocalPreview => IsLocalPreviewVersion(ProductVersion);

    internal string UpdatePreferences => Path.Combine(Path.GetDirectoryName(Preferences)!, "update-settings.json");

    // Renaming the executable or running elevated disables installation, but a
    // confirmed app reset must still revoke this channel's saved update consent.
    internal void ClearUpdatePreferences() => File.Delete(UpdatePreferences);

    private static bool IsLocalPreviewVersion(string version)
    {
        var product = version.Split('+', 2)[0];
        return product.Contains("-preview.local.", StringComparison.Ordinal) ||
            product.Contains("-rc.", StringComparison.OrdinalIgnoreCase);
    }

    public static AppStoragePaths ForCurrentUser()
    {
        var root = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new AppPreferencesStoreException(
                AppPreferencesStoreOperation.Read, "The settings location is unavailable.");
        }

        return Resolve(root, ProductVersion);
    }

    internal static AppStoragePaths Resolve(string localAppData, string version)
    {
        // Keep the original on-disk name across release upgrades and display-name changes.
        var stable = Path.Combine(localAppData, AppPreferencesStore.SettingsDirectoryName);
        var preview = IsLocalPreviewVersion(version);
        var directory = preview ? Path.Combine(stable, "Preview") : stable;
        return new(
            Path.Combine(directory, "settings.json"),
            Path.Combine(directory, AppPreferencesStore.SettingsFileName),
            preview ? Path.Combine(stable, "settings.json") : null);
    }

    private static string ReadProductVersion()
    {
        var assembly = typeof(AppStoragePaths).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+', 2)[0] ?? assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }
}
