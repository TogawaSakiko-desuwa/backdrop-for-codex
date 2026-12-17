using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

/// <summary>
/// A source-aware projection of a durable wallpaper profile for the profile strip. Provider
/// identifiers are retained as immutable references and are never included in accessible names.
/// A local path is exposed separately only for the current thumbnail converter.
/// </summary>
public sealed record WallpaperProfileCardItem
{
    internal WallpaperProfileCardItem(
        Guid profileId,
        string name,
        string displayName,
        Guid? mediaId,
        MediaReference? mediaReference,
        string? previewPath,
        MediaKind mediaKind,
        bool isMissing,
        string mediaDisplayName,
        string subtitle,
        string automationName,
        string actionsAutomationName)
    {
        ProfileId = profileId;
        Name = name;
        DisplayName = displayName;
        MediaId = mediaId;
        _mediaReference = mediaReference?.Snapshot();
        PreviewPath = previewPath;
        MediaKind = mediaKind;
        IsMissing = isMissing;
        MediaDisplayName = mediaDisplayName;
        Subtitle = subtitle;
        AutomationName = automationName;
        ActionsAutomationName = actionsAutomationName;
    }

    public Guid ProfileId { get; }

    public string Name { get; }

    public string DisplayName { get; }

    public Guid? MediaId { get; }

    private readonly MediaReference? _mediaReference;

    public MediaReference? MediaReference => _mediaReference?.Snapshot();

    internal MediaReference? ReferenceSnapshot => _mediaReference;

    /// <summary>
    /// Local path consumed only by <see cref="Converters.MediaThumbnailConverter"/>.
    /// </summary>
    public string? PreviewPath { get; }

    public MediaKind MediaKind { get; }

    public bool IsOfficial => MediaId is null;

    public bool IsImagePreviewAvailable =>
        !IsMissing &&
        PreviewPath is not null &&
        MediaKind == MediaKind.Image;

    public bool IsVideo => !IsMissing && MediaKind == MediaKind.Video;

    public bool IsMissing { get; }

    public bool CanRelink => IsMissing && _mediaReference?.SourceKind == MediaSourceKind.LocalFile;

    public string MediaDisplayName { get; }

    public string Subtitle { get; }

    public string AutomationName { get; }

    public string ActionsAutomationName { get; }
}

/// <summary>
/// Converts a validated settings snapshot into immutable profile-strip items.
/// Runtime and editing state deliberately remain outside this projection.
/// </summary>
public sealed class WallpaperProfileCardProjection
{
    private readonly IAppTextProvider _text;
    private readonly ISafeMediaPreviewService _previewMedia;

    public WallpaperProfileCardProjection(
        IAppTextProvider text,
        ISafeMediaPreviewService? previewMedia = null)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _previewMedia = previewMedia ?? AppWallpaperSources.Preview;
    }

    public IReadOnlyList<WallpaperProfileCardItem> CreateItems(SettingsV3 settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return CreateItems(settings.CreateSnapshot(), null, null, null);
    }

    internal IReadOnlyList<WallpaperProfileCardItem> CreateItems(
        SettingsV3 snapshot,
        IReadOnlyList<WallpaperProfileCardItem>? previous,
        IReadOnlySet<string>? invalidatedPaths,
        IReadOnlySet<string>? availablePaths)
    {
        var mediaById = snapshot.MediaCatalog.ToDictionary(media => media.MediaId);
        var availability = new Dictionary<Guid, bool>();
        var existing = previous?.ToDictionary(item => item.ProfileId);
        var cards = new WallpaperProfileCardItem[snapshot.Profiles.Count];
        for (var index = 0; index < cards.Length; index++)
        {
            var profile = snapshot.Profiles[index];
            var prior = existing?.GetValueOrDefault(profile.ProfileId);
            var media = profile.MediaId is { } id ? mediaById[id] : null;
            if (media is { SourceKind: MediaSourceKind.LocalFile } local)
            {
                if (availablePaths?.Contains(local.SourceIdentifier) == true)
                {
                    availability[local.MediaId] = true;
                }
                else if (invalidatedPaths?.Contains(local.SourceIdentifier) != true &&
                         prior is not null && prior.ReferenceSnapshot == local)
                {
                    // Renaming one card must not probe every other file. Missing files
                    // are retried by the workspace; watcher notifications bypass reuse.
                    if (profile.Name == prior.Name)
                    {
                        cards[index] = prior;
                        continue;
                    }

                    availability[local.MediaId] = !prior.IsMissing;
                }
            }
            else if (prior is not null && prior.ReferenceSnapshot == media && prior.Name == profile.Name)
            {
                // Reordering existing cards must not rescan Workshop projects.
                cards[index] = prior;
                continue;
            }

            cards[index] = CreateItem(profile, mediaById, availability);
        }

        return new ReadOnlyCollection<WallpaperProfileCardItem>(cards);
    }

    private WallpaperProfileCardItem CreateItem(
        WallpaperProfile profile,
        Dictionary<Guid, MediaReference> mediaById,
        Dictionary<Guid, bool> availabilityByMediaId)
    {
        var displayName = string.Equals(profile.Name, "Global", StringComparison.Ordinal)
                ? _text.GetStringOrFallback("Profile_DefaultName", "Default")
                : profile.Name;
        if (profile.MediaId is not { } mediaId)
        {
            var official = _text.GetStringOrFallback("Profile_Official", "Official background");
            return CreateCard(
                profile,
                displayName,
                mediaId: null,
                mediaReference: null,
                previewPath: null,
                mediaKind: MediaKind.None,
                isMissing: false,
                mediaDisplayName: official,
                subtitle: official);
        }

        var media = mediaById[mediaId];
        var previewPath = media.SourceKind == MediaSourceKind.LocalFile
            ? media.SourceIdentifier
            : null;
        var isMissing =
            media.LastKnownKind is MediaKind.Image or MediaKind.Video &&
            !IsAvailable(media, availabilityByMediaId);
        var subtitle = isMissing
            ? _text.GetStringOrFallback("Profile_MediaMissing", "Media missing")
            : media.LastKnownKind switch
            {
                MediaKind.Image => _text.GetStringOrFallback("Media_Image", "Image"),
                MediaKind.Video => _text.GetStringOrFallback("Media_Video", "Video"),
                _ => _text.GetStringOrFallback("Profile_Media", "Media"),
            };
        var mediaDisplayName = previewPath is null
            ? subtitle
            : Path.GetFileName(previewPath);

        return CreateCard(
            profile,
            displayName,
            mediaId,
            media,
            previewPath,
            media.LastKnownKind,
            isMissing,
            mediaDisplayName,
            subtitle);
    }

    private bool IsAvailable(
        MediaReference reference,
        Dictionary<Guid, bool> availabilityByMediaId)
    {
        var mediaId = reference.MediaId;
        if (availabilityByMediaId.TryGetValue(mediaId, out var isAvailable))
        {
            return isAvailable;
        }

        isAvailable = _previewMedia.IsAvailable(reference);
        availabilityByMediaId.Add(mediaId, isAvailable);
        return isAvailable;
    }

    private WallpaperProfileCardItem CreateCard(
        WallpaperProfile profile,
        string displayName,
        Guid? mediaId,
        MediaReference? mediaReference,
        string? previewPath,
        MediaKind mediaKind,
        bool isMissing,
        string mediaDisplayName,
        string subtitle)
    {
        var automationName = FormatLocalized(
            "Profile_AutomationName",
            "{0}, {1}",
            displayName,
            subtitle);
        var actionsAutomationName = FormatLocalized(
            "Profile_ActionsAutomationName",
            "More actions for {0}",
            displayName);

        return new WallpaperProfileCardItem(
            profile.ProfileId,
            profile.Name,
            displayName,
            mediaId,
            mediaReference,
            previewPath,
            mediaKind,
            isMissing,
            mediaDisplayName,
            subtitle,
            automationName,
            actionsAutomationName);
    }

    private string FormatLocalized(string key, string fallback, params object[] arguments) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _text.GetStringOrFallback(key, fallback),
            arguments);
}
