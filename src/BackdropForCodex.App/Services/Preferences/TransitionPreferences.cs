using System.IO;
using System.Text.Json.Serialization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Injection;

namespace BackdropForCodex.App.Services.Preferences;

internal sealed class TransitionPreferences
{
    private sealed class Settings
    {
        [JsonRequired]
        public WallpaperTransitionMode Mode { get; init; }

        [JsonRequired]
        public int DurationMs { get; init; } = new WallpaperTransition().DurationMs;

        public void Validate()
        {
            if (!Enum.IsDefined(Mode) || DurationMs is < WallpaperTransition.MinimumMs or > WallpaperTransition.MaximumMs)
            {
                throw new InvalidDataException("Invalid wallpaper transition.");
            }
        }
    }

    private readonly LocalDocumentStore<Settings> _store;
    private readonly Action<WallpaperTransition> _publish;

    public TransitionPreferences(string path, Action<WallpaperTransition> publish)
    {
        _store = new(path, 4096, settings => settings.Validate());
        _publish = publish;
        try
        {
            var settings = _store.Load();
            Current = new(settings.Mode, settings.DurationMs);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            NeedsReset = error is InvalidDataException;
            LoadFailed = true;
        }

        _publish(Current);
    }

    public WallpaperTransition Current { get; private set; } = new();

    public bool NeedsReset { get; private set; }

    public bool LoadFailed { get; private set; }

    public void Save(WallpaperTransition transition)
    {
        try
        {
            _store.Save(new Settings { Mode = transition.Mode, DurationMs = transition.DurationMs });
        }
        catch (InvalidDataException)
        {
            NeedsReset = true;
            throw;
        }

        Apply(transition);
    }

    public void Reset()
    {
        _store.Reset();
        Apply(new());
    }

    private void Apply(WallpaperTransition transition)
    {
        NeedsReset = LoadFailed = false;
        Current = transition;
        _publish(transition);
    }
}
