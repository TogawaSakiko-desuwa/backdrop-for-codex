using System.Globalization;
using System.Numerics;

namespace BackdropForCodex.App.Services.Studio;

// These IDs are part of the version 1 PNG recipe format.
internal enum ArtworkPattern
{
    Ridges = 0,
    Silk = 1,
    Aurora = 2,
    Orbit = 3,
    Lake = 4,
    Washi = 5,
    Bloom = 6,
    Prism = 7,
}

internal enum ArtworkPalette
{
    Dusk = 0,
    Ocean = 1,
    Iris = 2,
    Ember = 3,
    Lagoon = 4,
    Forest = 5,
    Clay = 6,
    Moon = 7,
    Starlight = 8,
    Vermilion = 9,
    Sorbet = 10,
    Glacier = 11,
}

internal readonly record struct ArtworkRecipe(
    ArtworkPattern Pattern,
    ArtworkPalette Palette,
    int Variation = 0,
    int Hue = 0,
    int Brightness = 0)
{
    internal static ArtworkRecipe For(ArtworkPattern pattern) =>
        new(pattern, pattern switch
        {
            ArtworkPattern.Ridges => ArtworkPalette.Dusk,
            ArtworkPattern.Silk => ArtworkPalette.Iris,
            ArtworkPattern.Aurora => ArtworkPalette.Lagoon,
            ArtworkPattern.Orbit => ArtworkPalette.Ember,
            ArtworkPattern.Lake => ArtworkPalette.Starlight,
            ArtworkPattern.Washi => ArtworkPalette.Vermilion,
            ArtworkPattern.Bloom => ArtworkPalette.Sorbet,
            ArtworkPattern.Prism => ArtworkPalette.Glacier,
            _ => throw new ArgumentOutOfRangeException(nameof(pattern)),
        });

    internal const int VariationCount = 8192;

    private bool IsValid => Enum.IsDefined(Pattern) && Enum.IsDefined(Palette) &&
        Variation is >= 0 and < VariationCount && Hue is >= -180 and <= 180 && Brightness is >= -50 and <= 50;

    internal void Validate()
    {
        if (!IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(ArtworkRecipe));
        }
    }

    internal string Encode() => FormattableString.Invariant(
        $"1:{(int)Pattern}:{(int)Palette}:{Variation}:{Hue}:{Brightness}");

    internal static ArtworkRecipe? Decode(string text)
    {
        var fields = text.Split(':');
        if (fields.Length != 6 || fields[0] != "1")
        {
            return null;
        }

        Span<int> values = stackalloc int[5];
        for (var i = 0; i < values.Length; i++)
        {
            if (!int.TryParse(fields[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out values[i]))
            {
                return null;
            }
        }

        var recipe = new ArtworkRecipe(
            (ArtworkPattern)values[0], (ArtworkPalette)values[1], values[2], values[3], values[4]);
        return recipe.IsValid && recipe.Encode() == text ? recipe : null;
    }
}

internal readonly record struct ArtworkColors(
    Vector3 Ink, Vector3 Shadow, Vector3 Midtone, Vector3 Accent, Vector3 Highlight)
{
    internal static ArtworkColors From(ArtworkPalette palette, int hue = 0)
    {
        var (ink, shadow, mid, accent, light) = palette switch
        {
            ArtworkPalette.Dusk => (0x11142C, 0x343C74, 0x9F709C, 0xFF946F, 0xFFF0B9),
            ArtworkPalette.Ocean => (0x041329, 0x102C6A, 0x145CD2, 0x54DAF9, 0xE7FFFF),
            ArtworkPalette.Iris => (0x0A0B25, 0x2E2585, 0x8057FF, 0xFF87CA, 0xFFE7EB),
            ArtworkPalette.Ember => (0x160D19, 0x51213B, 0xB73745, 0xFF862E, 0xFFEEAD),
            ArtworkPalette.Lagoon => (0x050D20, 0x122558, 0x1C8193, 0x4AE3B2, 0xD4FFDA),
            ArtworkPalette.Forest => (0x061C20, 0x10413B, 0x3E8775, 0xB5D68A, 0xFFF0C2),
            ArtworkPalette.Clay => (0x221F2B, 0x5B3E54, 0xC57573, 0xF5BDA0, 0xFFF1E2),
            ArtworkPalette.Moon => (0x080D14, 0x1A2430, 0x4B6179, 0x9BAFC9, 0xF4F8FF),
            ArtworkPalette.Starlight => (0x050B25, 0x192F6B, 0x697EDC, 0xFFAB96, 0xFFF3D8),
            ArtworkPalette.Vermilion => (0x10283C, 0x155064, 0x559A94, 0xE95838, 0xFFEDCC),
            ArtworkPalette.Sorbet => (0x291747, 0x854B92, 0xEE7099, 0xFFAB6B, 0xFFF8CE),
            ArtworkPalette.Glacier => (0x0A0923, 0x4238A4, 0x478DE8, 0x71F0EF, 0xEFFFFD),
            _ => throw new ArgumentOutOfRangeException(nameof(palette)),
        };

        var rotation = Matrix4x4.CreateFromAxisAngle(
            Vector3.Normalize(Vector3.One), hue * MathF.PI / 180);
        Vector3 Rotate(int rgb)
        {
            var color = new Vector3(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
            return Vector3.Clamp(Vector3.Transform(color, rotation), Vector3.Zero, new Vector3(255));
        }

        return new ArtworkColors(Rotate(ink), Rotate(shadow), Rotate(mid), Rotate(accent), Rotate(light));
    }
}
