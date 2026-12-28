using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Injection;

namespace BackdropForCodex.App.Views;

public partial class TransitionPicker : UserControl
{
    private readonly TransitionPreferences _preferences;
    private readonly IAppTextProvider _text;
    private bool _syncing = true;
    private bool _dragging;
    private bool _requestedPreview;

    internal TransitionPicker(TransitionPreferences preferences, IAppTextProvider text)
    {
        _preferences = preferences;
        _text = text;
        InitializeComponent();
        DurationSlider.Maximum = WallpaperTransition.MaximumMs;
        DurationSlider.Minimum = WallpaperTransition.MinimumMs;
        Refresh();
        if (preferences.LoadFailed)
        {
            ShowError(text.GetStringOrFallback("Transition_LoadFailed", "Couldn’t load transitions."));
        }
    }

    private void Refresh()
    {
        _syncing = true;
        var transition = _preferences.Current;
        var selected = transition.Mode switch
        {
            WallpaperTransitionMode.Crossfade => Crossfade,
            WallpaperTransitionMode.Fade => Fade,
            _ => Off,
        };
        selected.IsChecked = true;
        CurrentMode.Text = selected.Content.ToString();
        DurationSlider.Value = transition.DurationMs;
        DurationPanel.IsEnabled = transition.Mode != WallpaperTransitionMode.Off;
        DurationPanel.Opacity = DurationPanel.IsEnabled ? 1 : 0.55;
        Options.IsEnabled = !_preferences.NeedsReset;
        ErrorPanel.Visibility = Visibility.Collapsed;
        _syncing = false;
    }

    private void ShowError(string message)
    {
        ErrorMessage.Text = message;
        ResetTransition.Visibility = _preferences.NeedsReset ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void Mode_Checked(object sender, RoutedEventArgs args)
    {
        if (!_syncing)
        {
            Commit();
        }
    }

    private void Duration_DragStarted(object sender, DragStartedEventArgs args) => _dragging = true;

    private void Duration_DragCompleted(object sender, DragCompletedEventArgs args)
    {
        _dragging = false;
        Commit();
    }

    private void Duration_Changed(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        Seconds.Text = string.Format(CultureInfo.CurrentCulture,
            _text.GetStringOrFallback("Transition_Seconds", "{0:0.##} s"), args.NewValue / 1000);
        if (!_syncing && !_dragging)
        {
            Commit();
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs args) => Commit(reset: true);

    private void Commit(bool reset = false)
    {
        try
        {
            if (reset)
            {
                _preferences.Reset();
            }
            else
            {
                var mode = Fade.IsChecked == true ? WallpaperTransitionMode.Fade :
                    Crossfade.IsChecked == true ? WallpaperTransitionMode.Crossfade : WallpaperTransitionMode.Off;
                var next = new WallpaperTransition(mode, (int)DurationSlider.Value);
                if (_preferences.Current != next)
                {
                    _preferences.Save(next);
                }
            }

            Refresh();
            Replay();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Refresh();
            ShowError(_text.GetStringOrFallback("Transition_SaveFailed", "Couldn’t save transitions."));
        }
    }

    private async void Section_Expanded(object sender, RoutedEventArgs args)
    {
        if (_requestedPreview)
        {
            return;
        }

        _requestedPreview = true;
        try
        {
            Incoming.Source = await ArtworkThumbnails.GetAsync(ArtworkPattern.Ridges);
            Outgoing.Source = await ArtworkThumbnails.GetAsync(ArtworkPattern.Silk);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            _requestedPreview = false;
        }
    }

    private void Replay_Click(object sender, RoutedEventArgs args) => Replay();

    private void Replay()
    {
        if (Outgoing.Source is null || Incoming.Source is null)
        {
            return;
        }

        Incoming.BeginAnimation(OpacityProperty, null);
        Outgoing.BeginAnimation(OpacityProperty, null);
        (Incoming.Source, Outgoing.Source) = (Outgoing.Source, Incoming.Source);
        var transition = _preferences.Current;
        if (transition.Mode == WallpaperTransitionMode.Off ||
            !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            return;
        }

        var through = transition.Mode == WallpaperTransitionMode.Fade;
        var duration = TimeSpan.FromMilliseconds(through ? transition.DurationMs / 2.0 : transition.DurationMs);
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        Outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration)
        {
            EasingFunction = ease,
            FillBehavior = FillBehavior.Stop,
        });
        if (through)
        {
            Incoming.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(0, TimeSpan.Zero),
                    new DiscreteDoubleKeyFrame(0, duration),
                    new EasingDoubleKeyFrame(1, duration + duration, ease),
                },
                FillBehavior = FillBehavior.Stop,
            });
        }
    }
}
