using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.Views;

public partial class SwitchingDialogContent : UserControl
{
    private sealed record Choice(Guid ProfileId, string Name, MediaReference? Media)
    {
        public string? Path => Media?.SourceKind is MediaSourceKind.LocalFile ? Media.SourceIdentifier : null;
    }

    private sealed class TimeRow(ObservableCollection<Choice> profiles, int minute, Guid? profileId)
    {
        public ObservableCollection<Choice> Profiles => profiles;
        public string Start { get; set; } = new TimeOnly(minute / 60, minute % 60).ToString("HH:mm", CultureInfo.InvariantCulture);
        public Guid? ProfileId { get; set; } = profileId;

        public int Minute => TimeOnly.TryParseExact(Start, "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var start) ? start.Hour * 60 + start.Minute : -1;
    }

    private readonly ISwitchingController _controller;
    private readonly IAppTextProvider _text;
    private readonly ObservableCollection<Choice> _profiles = [];
    private readonly ObservableCollection<Choice> _playlist = [];
    private readonly ObservableCollection<TimeRow> _times = [];
    private readonly bool _needsReset;
    private bool _ordering;
    private Guid? _albumId;
    private string? _albumName;

    internal Guid? AlbumId => Mode == SwitchingMode.Playlist ? _albumId : null;
    internal Guid[] PlaylistOrder => _playlist.Select(item => item.ProfileId).ToArray();

    internal event Action? Changed;
    internal event Action? FilesRequested;

    internal SwitchingDialogContent(ISwitchingController controller, SettingsV3 saved, IAppTextProvider text,
        bool showDraft = false)
    {
        _controller = controller;
        _text = text;
        _needsReset = controller.NeedsReset;
        InitializeComponent();
        if (_needsReset)
        {
            RecoveryHint.Visibility = Visibility.Visible;
            Editor.Visibility = Visibility.Collapsed;
            return;
        }

        var media = saved.MediaCatalog.ToDictionary(item => item.MediaId);
        foreach (var item in showDraft ? SwitchingController.Choices(saved) : controller.Profiles)
        {
            _profiles.Add(new(item.ProfileId, DisplayName(item.Name),
                item.MediaId is { } id ? media.GetValueOrDefault(id) : null));
        }

        var rules = controller.Rules;
        var available = _profiles.ToDictionary(profile => profile.ProfileId);
        Interval.Text = rules.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
        Queue.ItemsSource = _profiles;
        Ordered.ItemsSource = _playlist;
        foreach (var id in rules.Playlist)
        {
            if (available.TryGetValue(id, out var choice))
            {
                Queue.SelectedItems.Add(choice);
            }
        }

        Shuffle.IsChecked = rules.Shuffle;
        _albumId = rules.GalleryAlbumId;
        foreach (var entry in rules.Schedule.OrderBy(item => item.MinuteOfDay))
        {
            _times.Add(new(_profiles, entry.MinuteOfDay, available.GetValueOrDefault(entry.ProfileId)?.ProfileId));
        }

        TimeRows.ItemsSource = _times;
        AddTime.IsEnabled = _times.Count < 24;
        LightProfile.ItemsSource = _profiles;
        DarkProfile.ItemsSource = _profiles;
        LightProfile.SelectedValue = rules.LightProfileId;
        DarkProfile.SelectedValue = rules.DarkProfileId;
        var selected = rules.Mode switch
        {
            SwitchingMode.Schedule => ScheduleMode,
            SwitchingMode.Theme => ThemeMode,
            _ => PlaylistMode,
        };
        selected.IsChecked = true;
    }

    private string DisplayName(string name) => name == "Global" ? _text.GetString("Profile_DefaultName") : name;

    internal void LoadPlaylist(IEnumerable<Guid> ordered, Guid? albumId, string? albumName)
    {
        var profiles = _profiles.ToDictionary(p => p.ProfileId);
        Queue.UnselectAll();
        foreach (var id in ordered)
        {
            if (profiles.TryGetValue(id, out var choice))
            {
                Queue.SelectedItems.Add(choice);
            }
        }

        _albumId = albumId;
        _albumName = albumName;
        PlaylistMode.IsChecked = true;
        RefreshActions();
    }

    internal SwitchingMode Mode => ScheduleMode.IsChecked == true ? SwitchingMode.Schedule
        : ThemeMode.IsChecked == true ? SwitchingMode.Theme : SwitchingMode.Playlist;

    internal bool NeedsFiles => !_needsReset && _profiles.Count < (Mode == SwitchingMode.Playlist ? 2 : 1);
    internal bool NeedsSelection => !NeedsFiles && !_needsReset && Mode == SwitchingMode.Playlist && _playlist.Count < 2;
    internal string ActionLabel => _text.GetString(_needsReset ? "SmartEditor_Reset"
        : NeedsFiles ? (_profiles.Count == 0 ? "SmartEditor_Choose" : "SmartEditor_AddAnother")
        : NeedsSelection ? "SmartEditor_SelectAll"
        : Mode == SwitchingMode.Playlist ? "SmartEditor_SavePlaylist"
        : Mode == SwitchingMode.Theme ? "SmartEditor_SaveTheme" : "SmartEditor_SaveSchedule");

    internal void SizeToWindow(double available)
    {
        var rows = Math.Clamp((int)((available - 520) / 117) + 1, 1, 3);
        Queue.Height = Ordered.Height = 117 * Math.Min(rows, Math.Max(1, (_profiles.Count + 2) / 3)) + 4;
        TimeScroller.MaxHeight = 108 + 54 * Math.Clamp((int)((available - 494) / 54), 0, 4);
        LightArtwork.Height = DarkArtwork.Height = 86 + Math.Clamp(available - 520, 0, 44);
    }

    internal void AppendProfiles(SettingsV3 staged, int previousCount)
    {
        foreach (var profile in staged.Profiles.Skip(previousCount))
        {
            var choice = new Choice(profile.ProfileId, DisplayName(profile.Name),
                profile.MediaId is { } id ? staged.FindMedia(id) : null);
            _profiles.Add(choice);
            if (Mode == SwitchingMode.Playlist)
            {
                Queue.SelectedItems.Add(choice);
            }
        }

        if (Mode == SwitchingMode.Playlist && _profiles.Count == 2 && _playlist.Count == 1)
        {
            Queue.SelectedItems.Add(_profiles.First(p => !_playlist.Contains(p)));
        }

        RefreshMode();
        if (Mode == SwitchingMode.Playlist && _playlist.Count > 0)
        {
            Queue.ScrollIntoView(_playlist[^1]);
        }
    }

    private void Mode_Checked(object sender, RoutedEventArgs e) => RefreshMode();

    private void RefreshMode()
    {
        var empty = _profiles.Count == 0;
        ErrorText.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _text.GetString(Mode switch
        {
            SwitchingMode.Playlist => "SmartEditor_EmptyPlaylist",
            SwitchingMode.Schedule => "SmartEditor_EmptySchedule",
            _ => "SmartEditor_EmptyTheme",
        });
        Actions.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PlaylistPanel.Visibility = !empty && Mode == SwitchingMode.Playlist ? Visibility.Visible : Visibility.Collapsed;
        SchedulePanel.Visibility = !empty && Mode == SwitchingMode.Schedule ? Visibility.Visible : Visibility.Collapsed;
        ThemePanel.Visibility = !empty && Mode == SwitchingMode.Theme ? Visibility.Visible : Visibility.Collapsed;
        if (!empty && Mode == SwitchingMode.Schedule && _times.Count == 0)
        {
            AddTimeRow();
            if (_profiles.Count > 1)
            {
                _times.Add(new(_profiles, 18 * 60, _profiles[1].ProfileId));
            }
        }

        if (!empty && Mode == SwitchingMode.Theme)
        {
            if (LightProfile.SelectedIndex < 0)
            {
                LightProfile.SelectedIndex = 0;
            }

            if (DarkProfile.SelectedIndex < 0)
            {
                DarkProfile.SelectedIndex = Math.Min(1, _profiles.Count - 1);
            }
        }

        RefreshActions();
    }

    private void RefreshActions()
    {
        var sortable = Mode == SwitchingMode.Playlist && _playlist.Count >= 2 && Shuffle.IsChecked != true;
        _ordering &= sortable;
        Queue.Visibility = _ordering ? Visibility.Collapsed : Visibility.Visible;
        OrderPanel.Visibility = _ordering ? Visibility.Visible : Visibility.Collapsed;
        Reorder.Visibility = sortable ? Visibility.Visible : Visibility.Collapsed;
        Reorder.Content = _text.GetString(_ordering ? "SmartEditor_Done" : "SmartEditor_Order");
        SelectionLabel.Text = Mode switch
        {
            SwitchingMode.Playlist when _albumName is not null => _albumName + " · " +
                _playlist.Count.ToString(CultureInfo.CurrentCulture),
            SwitchingMode.Playlist when NeedsSelection => _text.GetString(
                _playlist.Count == 0 ? "SmartEditor_ChooseTwo" : "SmartEditor_ChooseOne"),
            SwitchingMode.Playlist => string.Format(CultureInfo.CurrentCulture,
                _text.GetString("SmartEditor_Selected"), _playlist.Count),
            SwitchingMode.Schedule => _text.GetString("SmartEditor_Daily"),
            _ => _text.GetString("SmartEditor_Codex"),
        };
        Changed?.Invoke();
    }

    private void Queue_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _albumId = null;
        _albumName = null;
        foreach (Choice item in e.RemovedItems)
        {
            _playlist.Remove(item);
        }

        foreach (Choice item in e.AddedItems)
        {
            _playlist.Add(item);
        }

        ErrorText.Visibility = Visibility.Collapsed;
        RefreshActions();
    }

    private void Shuffle_Changed(object sender, RoutedEventArgs e) => RefreshActions();

    private void AddFiles_Click(object sender, RoutedEventArgs e) => FilesRequested?.Invoke();

    private void ThemeArtwork_Click(object sender, RoutedEventArgs e)
    {
        var picker = sender == LightArtwork ? LightProfile : DarkProfile;
        picker.Focus();
        picker.IsDropDownOpen = true;
    }

    private void Reorder_Click(object sender, RoutedEventArgs e)
    {
        _ordering = !_ordering;
        if (_ordering && Ordered.SelectedIndex < 0)
        {
            Ordered.SelectedIndex = 0;
        }

        RefreshActions();
    }

    private void Order_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateOrderButtons();

    private void UpdateOrderButtons()
    {
        MoveUp.IsEnabled = Ordered.SelectedIndex > 0;
        MoveDown.IsEnabled = Ordered.SelectedIndex >= 0 && Ordered.SelectedIndex < _playlist.Count - 1;
    }

    private void MoveProfile_Click(object sender, RoutedEventArgs e)
    {
        var index = Ordered.SelectedIndex;
        var target = index + (sender == MoveUp ? -1 : 1);
        if (index >= 0 && target >= 0 && target < _playlist.Count)
        {
            _playlist.Move(index, target);
            Ordered.SelectedIndex = target;
            Ordered.ScrollIntoView(_playlist[target]);
            UpdateOrderButtons();
        }
    }

    private void AddTime_Click(object sender, RoutedEventArgs e)
    {
        AddTimeRow();
        TimeScroller.ScrollToEnd();
    }

    private void AddTimeRow()
    {
        if (_times.Count >= 24 || _profiles.Count == 0)
        {
            return;
        }

        var occupied = _times.Select(row => row.Minute).ToHashSet();
        var start = _times.LastOrDefault()?.Minute ?? -1;
        var minute = start < 0 ? 480 : (start + 360) % 1440;
        while (occupied.Contains(minute))
        {
            minute = (minute + 60) % 1440;
        }

        _times.Add(new(_profiles, minute, _profiles[_times.Count % _profiles.Count].ProfileId));
        AddTime.IsEnabled = _times.Count < 24;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void RemoveTime_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TimeRow row })
        {
            _times.Remove(row);
            AddTime.IsEnabled = true;
            ErrorText.Visibility = Visibility.Collapsed;
        }
    }

    internal bool TrySave(bool disable = false)
    {
        try
        {
            if (_needsReset)
            {
                _controller.Reset();
            }
            else if (disable)
            {
                _controller.Save(_controller.Rules with { Mode = SwitchingMode.Off });
            }
            else if (BuildRules() is { } rules)
            {
                _controller.Save(rules);
            }
            else
            {
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            return ShowError(_text.GetString("SmartEditor_SaveFailed"));
        }
    }

    internal SwitchingRules? BuildRules()
    {
        var mode = Mode;
        if (_profiles.Count == 0)
        {
            ShowError(_text.GetString("SmartEditor_Choose"));
            return null;
        }

        if (mode == SwitchingMode.Playlist && _playlist.Count < 2)
        {
            ShowError(_text.GetString("SmartEditor_Minimum"));
            return null;
        }

        if (!int.TryParse(Interval.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var interval) ||
            interval is < 1 or > 1440)
        {
            if (mode == SwitchingMode.Playlist)
            {
                ShowError(_text.GetString("SmartEditor_BadInterval"));
                return null;
            }

            interval = _controller.Rules.IntervalMinutes;
        }

        var light = LightProfile.SelectedValue as Guid?;
        var dark = DarkProfile.SelectedValue as Guid?;
        if (mode == SwitchingMode.Theme && (light is null || dark is null))
        {
            ShowError(_text.GetString("SmartEditor_Both"));
            return null;
        }

        var validTimes = _times.All(item => item.Minute >= 0 && item.ProfileId.HasValue)
            && _times.DistinctBy(item => item.Minute).Count() == _times.Count;
        if (mode == SwitchingMode.Schedule && (_times.Count == 0 || !validTimes))
        {
            ShowError(_text.GetString("SmartEditor_BadTime"));
            return null;
        }

        return new SwitchingRules
        {
            Mode = mode,
            IntervalMinutes = interval,
            Shuffle = Shuffle.IsChecked == true,
            Playlist = PlaylistOrder,
            GalleryAlbumId = _albumId,
            Schedule = validTimes
                ? _times.OrderBy(row => row.Minute).Select(row => new ScheduleEntry(row.Minute, row.ProfileId!.Value)).ToArray()
                : _controller.Rules.Schedule,
            LightProfileId = light,
            DarkProfileId = dark,
        };
    }

    internal bool ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        ErrorText.BringIntoView();
        var peer = UIElementAutomationPeer.FromElement(ErrorText) ?? UIElementAutomationPeer.CreatePeerForElement(ErrorText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return false;
    }
}
