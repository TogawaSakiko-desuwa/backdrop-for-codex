namespace BackdropForCodex.Core.Dynamic;

/// <summary>
/// Media Foundation, the MP4 initialization segment and MediaSource must agree
/// on the AVC level. Use the padded macroblock limits from H.264 table A-1.
/// </summary>
internal readonly record struct H264StreamFormat(byte Level, int Bitrate, bool RequiresHardware)
{
    internal string MimeType => $"video/mp4; codecs=\"avc1.6400{Level:X2}\"";

    internal static H264StreamFormat For(int width, int height, double frameRate) =>
        Resolve(width, height, frameRate) ?? throw new DynamicWallpaperUnavailableException(
            DynamicWallpaperCapabilityReasonCode.CodecUnavailable);

    internal static H264StreamFormat? Match(EncodedWallpaperStreamDescriptor descriptor)
    {
        var format = Resolve(descriptor.Width, descriptor.Height, descriptor.FrameRate);
        return format is { } value &&
            string.Equals(value.MimeType, descriptor.MimeType, StringComparison.OrdinalIgnoreCase)
                ? value
                : null;
    }

    private static H264StreamFormat? Resolve(int width, int height, double frameRate)
    {
        if ((width & 1) != 0 || (height & 1) != 0)
        {
            return null;
        }

        var blocks = ((width + 15) / 16) * ((height + 15) / 16);
        var rate = blocks * frameRate;
        return (blocks, rate) switch
        {
            ( <= 8192, <= 245760) when width * height <= 1280 * 720 && frameRate <= 30 =>
                new(40, 4_000_000, false),
            ( <= 8192, <= 245760) => new(40, 8_000_000, true),
            ( <= 8704, <= 522240) => new(42, 12_000_000, true),
            ( <= 22080, <= 589824) => new(50, 14_000_000, true),
            ( <= 36864, <= 983040) => new(51, 20_000_000, true),
            _ => null,
        };
    }
}
