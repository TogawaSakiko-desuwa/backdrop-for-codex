using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Appearance;

public static class AppIcon
{
    // WIC can return the 16 px frame first, regardless of the ICO directory order.
    // Pick frames explicitly so WPF never enlarges the smallest image for Settings.
    static AppIcon()
    {
        var icon = new IconBitmapDecoder(
            new Uri("pack://application:,,,/BackdropForCodex;component/Resources/Backdrop.ico"),
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        Small = icon.Frames.Single(frame => frame.PixelWidth == 32);
        Large = icon.Frames.Single(frame => frame.PixelWidth == 96);
    }

    public static BitmapFrame Small { get; }

    public static BitmapFrame Large { get; }
}
