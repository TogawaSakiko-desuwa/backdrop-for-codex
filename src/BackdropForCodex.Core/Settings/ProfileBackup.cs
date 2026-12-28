using System.Text.Json;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.Core.Settings;

/// <summary>Profile data only. The caller protects the bytes for the current Windows account.</summary>
public static class ProfileBackup
{
    public const string Extension = ".backdrop";
    private static readonly SettingsDocumentCodec Codec = new(null);

    public static byte[] Export(SettingsV3 draft) => Codec.SerializeVersion3(ProfilesOnly(draft));

    private static SettingsV3 ProfilesOnly(SettingsV3 draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        draft.Validate();
        var assigned = draft.Profiles.Select(profile => profile.MediaId).OfType<Guid>().ToHashSet();
        var profiles = new SettingsV3
        {
            Profiles = draft.Profiles,
            RegionBindings = draft.RegionBindings,
            MediaCatalog = draft.MediaCatalog.Where(item => assigned.Contains(item.MediaId)).ToArray(),
        }.CreateSnapshot();
        ValidateProfileData(profiles);
        return profiles;
    }

    public static SettingsV3 Restore(SettingsV3 draft, byte[] bytes) => Merge(draft, ReadSnapshot(bytes));

    public static SettingsV3 ImportStableSettings(SettingsV3 draft, string path)
    {
        // The application supplies the installed release's fixed path. Opening its
        // repository would risk a migration or recovery write in the other channel.
        var source = LocalFileExport.ValidateLocation(path, ".json", mustExist: true);
        using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is 0 or > SettingsRepository.MaximumDocumentBytes)
        {
            throw new InvalidDataException("Invalid settings length.");
        }

        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return Merge(draft, ProfilesOnly(ReadSnapshot(bytes)));
    }

    private static SettingsV3 ReadSnapshot(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.LongLength is 0 or > SettingsRepository.MaximumDocumentBytes)
        {
            throw new InvalidDataException("Invalid profile backup length.");
        }

        try
        {
            if (SettingsDocumentCodec.ReadSchemaVersion(bytes) != SettingsV3.CurrentSchemaVersion)
            {
                throw new InvalidDataException("Unsupported profile backup version.");
            }

            return Codec.DeserializeVersion3(bytes);
        }
        catch (Exception exception) when (exception is JsonException or SettingsValidationException or
            MediaReferenceValidationException or ArgumentException)
        {
            throw new InvalidDataException("Invalid profile backup.", exception);
        }
    }

    private static SettingsV3 Merge(SettingsV3 draft, SettingsV3 backup)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ValidateProfileData(backup);
        // A file may have been relinked after the backup. Never repoint a current
        // recent entry when the backup still uses its ID for the old location.
        var remap = new Dictionary<Guid, Guid>();
        var catalog = backup.MediaCatalog.ToArray();
        var reserved = catalog.Select(item => item.MediaId).ToHashSet();
        for (var index = 0; index < catalog.Length; index++)
        {
            var item = catalog[index];
            if (draft.RecentMediaIds.Contains(item.MediaId) && draft.FindMedia(item.MediaId) != item)
            {
                // Reopening the same backup should keep a previous remapping.
                var previous = draft.MediaCatalog.FirstOrDefault(candidate =>
                    !reserved.Contains(candidate.MediaId) && candidate with { MediaId = item.MediaId } == item);
                var id = previous?.MediaId ?? Guid.CreateVersion7();
                reserved.Add(id);
                remap.Add(item.MediaId, id);
                catalog[index] = item with { MediaId = id };
            }
        }

        var result = draft.WithEditorValuesFrom(backup with
        {
            Profiles = backup.Profiles.Select(profile => profile.MediaId is { } mediaId &&
                remap.TryGetValue(mediaId, out var mapped)
                    ? profile with { MediaId = mapped }
                    : profile).ToArray(),
            MediaCatalog = catalog,
            RegionSwitchingEnabled = draft.RegionSwitchingEnabled,
            AutomaticReadability = draft.AutomaticReadability,
        });
        _ = Codec.SerializeVersion3(result);
        return result;
    }

    public static string ValidateLocation(string path, bool mustExist) =>
        LocalFileExport.ValidateLocation(path, Extension, mustExist);

    private static void ValidateProfileData(SettingsV3 data)
    {
        var assigned = data.Profiles.Select(profile => profile.MediaId).OfType<Guid>().ToHashSet();
        if (data.AcceptedCdpRisk || data.RegionSwitchingEnabled || data.RecentMediaIds.Count != 0 ||
            assigned.Count != data.MediaCatalog.Count ||
            data.MediaCatalog.Any(item => item.SourceKind != MediaSourceKind.WallpaperEngineWorkshopProject &&
                !LocalMediaCatalog.IsLocalPath(item.SourceIdentifier)))
        {
            throw new InvalidDataException("Unexpected data in profile backup.");
        }
    }
}
