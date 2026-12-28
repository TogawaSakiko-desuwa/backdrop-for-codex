using BackdropForCodex.Core.Injection;

namespace BackdropForCodex.Core.Runtime;

public sealed partial class WallpaperCoordinator
{
    /// <summary>Only the current verified work page can supply a theme preference.</summary>
    public bool? CodexUsesDarkTheme =>
        _injectionSession is PuppeteerWallpaperSession { IsActive: true } session
            ? session.UsesDarkTheme
            : null;
}
