namespace BackdropForCodex.App.Services.Studio;

internal sealed record PhotoEdits
{
    public int Brightness { get; init; }
    public int Contrast { get; init; }
    public int Saturation { get; init; }
    public int Hue { get; init; }
    public int Blur { get; init; }
    public int Zoom { get; init; } = 100;
    public int FocusX { get; init; } = 50;
    public int FocusY { get; init; } = 50;
    public int QuarterTurns { get; init; }
    public bool Mirror { get; init; }

    internal void Validate()
    {
        if (Brightness is < -100 or > 100 || Contrast is < -100 or > 100 ||
            Saturation is < -100 or > 100 || Hue is < -180 or > 180 ||
            Blur is < 0 or > 24 || Zoom is < 100 or > 300 ||
            FocusX is < 0 or > 100 || FocusY is < 0 or > 100 ||
            QuarterTurns is < 0 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(PhotoEdits));
        }
    }
}
