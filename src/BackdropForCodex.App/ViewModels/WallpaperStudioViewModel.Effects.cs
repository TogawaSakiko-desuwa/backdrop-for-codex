using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private const int PhotoSeconds = 6;

    public PhotoEffect Effect => _clip?.Effect ?? PhotoEffect.Still;
    public LoopMode Loop => _clip?.Loop ?? LoopMode.Normal;
    public int EffectStrength
    {
        get => _clip?.Strength ?? 60;
        set
        {
            if (IsPhotoMotion && _clip is { } clip)
            {
                SetClip(clip with { Strength = Math.Clamp(value, 0, 100) }, null);
            }
        }
    }

    internal void SelectLoop(LoopMode mode)
    {
        if (IsVideo && _clip is { } clip && Loop != mode)
        {
            SetClip(clip with { Loop = mode }, null);
            Playing = true;
        }
    }

    internal void SelectEffect(PhotoEffect effect)
    {
        if (!IsPhoto || !CanEdit || Effect == effect)
        {
            return;
        }

        var clip = _clip ?? new VideoEdits(TimeSpan.Zero, TimeSpan.FromSeconds(PhotoSeconds), 100, false, 80, 50);
        var native = Oriented(Edits);
        var still = effect == PhotoEffect.Still;
        var size = Size == LocalSize(Edits) && still ? native : still ? Size : VideoSize(Size);
        _position = 0;
        _showOriginal = false;
        CommitEdit(Document with { Clip = still ? null : clip with { Effect = effect }, Size = size });
        Playing = !still;
    }

    private void NotifyMotionOptions()
    {
        OnPropertyChanged(nameof(Effect));
        OnPropertyChanged(nameof(Loop));
        OnPropertyChanged(nameof(EffectStrength));
    }
}
