using System.IO;
using System.Reflection;

namespace BackdropForCodex.App.Services.Preferences;

/// <summary>The private preview must never save new settings over the installed release.</summary>
internal sealed record AppStoragePaths(string Settings, string Preferences, string? StableImport)
{
    public static string ProductVersion { get; } = ReadProductVersion();

    public static bool IsLocalPreview => IsLocalPreviewVersion(ProductVersion);

    private static bool IsLocalPreviewVersion(string version) =>
        version.Split('+', 2)[0].Contains("-preview.local.", StringComparison.Ordinal);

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
