using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

public sealed partial class WallpaperEditorViewModel
{
    private WallpaperAppearance? _appearance;
    private bool _automaticReadability;
    private ReadabilityRecommendation? _recommendation;
    private int _selectedArea;
    private bool _refreshingGlass;

    public WallpaperAppearance? Appearance
    {
        get => _appearance;
        private set
        {
            if (SetProperty(ref _appearance, value == new WallpaperAppearance() ? null : value))
            {
                NotifyDraftChanged(readabilityChanged: true);
            }
        }
    }

    public bool AutomaticReadability
    {
        get => _automaticReadability;
        set
        {
            if (SetProperty(ref _automaticReadability, value))
            {
                NotifyDraftChanged(readabilityChanged: true);
            }
        }
    }

    // Samples only affect presentation. A decoded frame must never create a draft or undo entry.
    internal void SetRecommendation(ReadabilityRecommendation? value)
    {
        if (_recommendation != value)
        {
            _recommendation = value;
            if (AutomaticReadability && !_isApplyingSettings)
            {
                RefreshGlass();
            }
        }
    }

    private ReadabilityRecommendation Effective => AutomaticReadability && _recommendation is { } sample
        ? sample : new(PanelOpacity, BlurPx, DarkOverlay, LightOverlay);

    public PanelAppearance SharedGlass => new(Effective.PanelOpacity, Effective.BlurPx);
    public PanelAppearance SidebarGlass => Appearance?.Sidebar ?? SharedGlass;
    public PanelAppearance ConversationGlass => Appearance?.Conversation ?? SharedGlass;
    public PanelAppearance ComposerGlass => Appearance?.Composer ?? SharedGlass;
    public double MaxBlur => Math.Max(Math.Max(SharedGlass.BlurPx, SidebarGlass.BlurPx),
        Math.Max(ConversationGlass.BlurPx, ComposerGlass.BlurPx));

    public string DarkTintHex => $"#{Appearance?.DarkTint ?? 0:X6}";
    public string LightTintHex => $"#{Appearance?.LightTint ?? 0xffffff:X6}";

    internal void SetTint(bool light, int? rgb)
    {
        if (!IsEditingEnabled || rgb is < 0 or > 0xffffff)
        {
            return;
        }

        var current = Appearance ?? new();
        Appearance = light ? current with { LightTint = rgb } : current with { DarkTint = rgb };
    }

    public int SelectedArea
    {
        get => _selectedArea;
        set
        {
            if (value is >= 0 and <= 3 && SetProperty(ref _selectedArea, value))
            {
                RefreshGlass();
            }
        }
    }

    private PanelAppearance? AreaOverride => SelectedArea switch
    {
        1 => Appearance?.Sidebar,
        2 => Appearance?.Conversation,
        3 => Appearance?.Composer,
        _ => null,
    };

    public bool HasAreaOverride => AreaOverride is not null;
    public double MinimumOpacity => SelectedArea == 0 ? .60 : 0;
    public double MaximumOpacity => SelectedArea == 0 ? .95 : 1;
    public double SelectedOpacity
    {
        get => (AreaOverride ?? SharedGlass).Opacity;
        set
        {
            if (CanAdjust && double.IsFinite(value) && Math.Abs(value - SelectedOpacity) > .000001)
            {
                var opacity = Math.Clamp(value, MinimumOpacity, MaximumOpacity);
                if (SelectedArea == 0)
                {
                    AdjustShared(() => PanelOpacity = opacity);
                }
                else
                {
                    SetArea((AreaOverride ?? SharedGlass) with { Opacity = opacity });
                }
            }
        }
    }

    public double SelectedBlur
    {
        get => (AreaOverride ?? SharedGlass).BlurPx;
        set
        {
            if (CanAdjust && double.IsFinite(value) && Math.Abs(value - SelectedBlur) > .000001)
            {
                var blur = Math.Clamp(value, 0, 24);
                if (SelectedArea == 0)
                {
                    AdjustShared(() => BlurPx = blur);
                }
                else
                {
                    SetArea((AreaOverride ?? SharedGlass) with { BlurPx = blur });
                }
            }
        }
    }

    public double EffectiveDarkOverlay
    {
        get => Effective.DarkOverlay;
        set
        {
            if (CanAdjust && double.IsFinite(value) && Math.Abs(value - EffectiveDarkOverlay) > .000001)
            {
                AdjustShared(() => DarkOverlay = value);
            }
        }
    }

    public double EffectiveLightOverlay
    {
        get => Effective.LightOverlay;
        set
        {
            if (CanAdjust && double.IsFinite(value) && Math.Abs(value - EffectiveLightOverlay) > .000001)
            {
                AdjustShared(() => LightOverlay = value);
            }
        }
    }

    // Switching slider ranges can temporarily coerce the old value into the new range.
    private bool CanAdjust => !_refreshingGlass && !_isApplyingSettings && IsEditingEnabled;

    internal void ResetArea() => SetArea(null);

    private void SetArea(PanelAppearance? panel)
    {
        if (!CanAdjust)
        {
            return;
        }

        var current = Appearance ?? new();
        Appearance = SelectedArea switch
        {
            1 => current with { Sidebar = panel },
            2 => current with { Conversation = panel },
            3 => current with { Composer = panel },
            _ => Appearance,
        };
    }

    private void AdjustShared(Action change)
    {
        if (!AutomaticReadability)
        {
            change();
            return;
        }

        // Start a manual edit at the displayed recommendation, as a single undo step.
        var current = Effective;
        RunBatch(() =>
        {
            AutomaticReadability = false;
            PanelOpacity = current.PanelOpacity;
            BlurPx = current.BlurPx;
            DarkOverlay = current.DarkOverlay;
            LightOverlay = current.LightOverlay;
            change();
        });
    }

    private void RefreshGlass()
    {
        _refreshingGlass = true;
        try
        {
            OnPropertyChanged(nameof(SharedGlass));
            OnPropertyChanged(nameof(SidebarGlass));
            OnPropertyChanged(nameof(ConversationGlass));
            OnPropertyChanged(nameof(ComposerGlass));
            OnPropertyChanged(nameof(MaxBlur));
            OnPropertyChanged(nameof(DarkTintHex));
            OnPropertyChanged(nameof(LightTintHex));
            OnPropertyChanged(nameof(HasAreaOverride));
            OnPropertyChanged(nameof(MinimumOpacity));
            OnPropertyChanged(nameof(MaximumOpacity));
            OnPropertyChanged(nameof(SelectedOpacity));
            OnPropertyChanged(nameof(SelectedBlur));
            OnPropertyChanged(nameof(EffectiveDarkOverlay));
            OnPropertyChanged(nameof(EffectiveLightOverlay));
        }
        finally
        {
            _refreshingGlass = false;
        }
    }
}
