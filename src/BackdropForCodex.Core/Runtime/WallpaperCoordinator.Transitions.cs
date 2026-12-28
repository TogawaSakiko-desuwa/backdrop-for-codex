using BackdropForCodex.Core.Injection;

namespace BackdropForCodex.Core.Runtime;

public sealed partial class WallpaperCoordinator
{
    public void SetTransition(WallpaperTransition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (_injectionSession is PuppeteerWallpaperSession session)
        {
            session.Transition = transition;
        }
    }
}
