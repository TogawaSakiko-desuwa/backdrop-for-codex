using System.Globalization;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Wallpaper;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BackdropForCodex.App.ViewModels;

public sealed record RegionProfileChoice(Guid? ProfileId, string Name, bool CanSelect)
{
    public WallpaperProfileCardItem? Preview { get; init; }

    public Guid Key => ProfileId ?? Guid.Empty;

    public override string ToString() => Name;
}

/// <summary>
/// Edits only the two preview bindings on the existing draft. A null profile ID means
/// follow Global. Selecting an empty profile explicitly requests the official background.
/// </summary>
public sealed class RegionBindingsViewModel : ObservableObject
{
    private readonly IWallpaperApplicationService _wallpaper;
    private readonly IAppTextProvider _text;
    private readonly Func<bool> _canEdit;
    private bool _refreshing;
    private (bool Enabled, Guid Home, Guid Conversation) _lastSelection;

    internal RegionBindingsViewModel(
        IWallpaperApplicationService wallpaper, IAppTextProvider text, Func<bool> canEdit)
    {
        _wallpaper = wallpaper;
        _text = text;
        _canEdit = canEdit;
    }

    public IReadOnlyList<RegionProfileChoice> Choices { get; private set; } = [];

    public bool Enabled
    {
        get => _wallpaper.Workspace.Draft.RegionSwitchingEnabled;
        set
        {
            if (!_refreshing && _canEdit() && Enabled != value)
            {
                _wallpaper.ReplaceDraft(_wallpaper.Workspace.Draft with { RegionSwitchingEnabled = value });
            }
        }
    }

    public string GlobalHint { get; private set; } = string.Empty;

    public RegionProfileChoice? Home
    {
        get => Selected(SemanticRegion.Home);
        set => Select(SemanticRegion.Home, value);
    }

    public RegionProfileChoice? Conversation
    {
        get => Selected(SemanticRegion.Conversation);
        set => Select(SemanticRegion.Conversation, value);
    }

    // Key the WPF selection by profile identity. Thumbnails and the global
    // choice can change while a picker is collapsed. Null is a list reset.
    public Guid? HomeKey
    {
        get => Home?.Key;
        set => Home = Choices.FirstOrDefault(choice => choice.Key == value);
    }

    public Guid? ConversationKey
    {
        get => Conversation?.Key;
        set => Conversation = Choices.FirstOrDefault(choice => choice.Key == value);
    }

    private RegionProfileChoice? Selected(SemanticRegion region)
    {
        var bindings = _wallpaper.Workspace.Draft.RegionBindings;
        return bindings.TryGetValue(region, out var id)
            ? Choices.FirstOrDefault(choice => choice.ProfileId == id)
            : Choices.Count == 0 ? null : Choices[0];
    }

    private void Select(SemanticRegion region, RegionProfileChoice? choice)
    {
        if (_refreshing || !Enabled || !_canEdit() || choice is not { CanSelect: true } ||
            !Choices.Contains(choice) || choice == Selected(region))
        {
            return;
        }

        var draft = _wallpaper.Workspace.Draft;
        var bindings = new Dictionary<SemanticRegion, Guid>(draft.RegionBindings);
        if (choice.ProfileId is { } id)
        {
            bindings[region] = id;
        }
        else
        {
            bindings.Remove(region);
        }

        _wallpaper.ReplaceDraft(draft with { RegionBindings = bindings });
    }

    internal void Refresh(IReadOnlyList<WallpaperProfileCardItem>? profiles = null)
    {
        var draft = _wallpaper.Workspace.Draft;
        var selection = (
            draft.RegionSwitchingEnabled,
            draft.RegionBindings.GetValueOrDefault(SemanticRegion.Home),
            draft.RegionBindings.GetValueOrDefault(SemanticRegion.Conversation));
        if (profiles is null && selection == _lastSelection)
        {
            return;
        }

        _lastSelection = selection;
        // A ComboBox can clear its selection while WPF replaces ItemsSource.
        // Never interpret that notification as a request to drop a saved binding.
        _refreshing = true;
        try
        {
            if (profiles is not null)
            {
                var global = draft.ResolveProfile(SemanticRegion.Global);
                var choices = new List<RegionProfileChoice>(profiles.Count + 1)
                {
                    new(null, _text.GetStringOrFallback("Region_FollowGlobal", "Use global profile"), true)
                    {
                        Preview = profiles.First(card => card.ProfileId == global.ProfileId),
                    },
                };
                foreach (var card in profiles)
                {
                    var direct = card.IsOfficial || card.MediaKind is MediaKind.Image or MediaKind.Video;
                    var name = card.IsOfficial
                        ? string.Format(CultureInfo.CurrentCulture,
                            _text.GetStringOrFallback("Region_OfficialChoice", "{0} · Official"), card.DisplayName)
                        : card.DisplayName;
                    choices.Add(new RegionProfileChoice(card.ProfileId, name, direct) { Preview = card });
                }

                GlobalHint = RegionWallpaperPlan.CanBind(draft, global)
                    ? string.Format(CultureInfo.CurrentCulture,
                        _text.GetStringOrFallback("Region_GlobalHint", "Global · {0}"),
                        choices.First(choice => choice.ProfileId == global.ProfileId).Name)
                    : _text.GetStringOrFallback("Region_DynamicHint", "Switching pauses for Scene and Web profiles.");
                Choices = choices.AsReadOnly();
                OnPropertyChanged(nameof(Choices));
                OnPropertyChanged(nameof(GlobalHint));
            }

            OnPropertyChanged(nameof(Enabled));
            OnPropertyChanged(nameof(Home));
            OnPropertyChanged(nameof(Conversation));
            OnPropertyChanged(nameof(HomeKey));
            OnPropertyChanged(nameof(ConversationKey));
        }
        finally
        {
            _refreshing = false;
        }
    }
}
