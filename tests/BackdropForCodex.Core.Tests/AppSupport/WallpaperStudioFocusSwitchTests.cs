using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperStudioFocusSwitchTests : IDisposable
{
    private static readonly ArtworkRecipe Recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
    private static readonly ArtworkSize Size = new(160, 96);
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("Backdrop-focus-switch-");

    [Fact]
    public async Task SwitchingFocusModesRestoresKeysAndRoundTripPoints()
    {
        var source = await OpenPhotoAsync("Source.png");
        Task<StudioDraftEdit>? draft = null;
        StaTest.Run(() =>
        {
            using var studio = OpenMotion(source);
            studio.SetMovingFocus(true);
            studio.SetFocusPosition(15, 65);
            studio.SelectFocusPoint(true);
            studio.SetFocusPosition(78, 24);
            studio.Zoom = 110;

            studio.CreateFocusPath();
            Assert.Equal(new FocusKeyframe(.5, 78, 24), studio.FocusKeys[1]);
            studio.SelectFocusKey(1);
            studio.SetFocusPosition(57, 82);
            studio.MoveFocusKey(1, .4375);
            studio.KeyHold = 46;
            studio.SelectEase(FocusEase.Out);
            var keys = studio.FocusKeys.ToArray();
            Assert.Equal(new FocusKeyframe(.4375, 57, 82, 46, FocusEase.Out), keys[1]);

            studio.SetMovingFocus(false);
            Assert.True(studio.StaticFocus);
            Assert.True(studio.CanRestoreFocusPath);
            Assert.Empty(studio.FocusKeys);
            var fixedClip = Assert.IsType<VideoEdits>(studio.Clip);
            Assert.Equal((57d, 82d), fixedClip.FocusAt(studio.Edits, TimeSpan.FromSeconds(1)));
            draft = studio.CaptureDraftAsync(default);
            StaTest.PumpUntil(() => draft.IsCompleted);

            studio.SetFocusPosition(28, 36);
            studio.SetMovingFocus(true);
            Assert.True(studio.MovingFocus);
            Assert.True(studio.CanRestoreFocusPath);
            Assert.Empty(studio.FocusKeys);
            Assert.Equal((15, 65), (studio.Horizontal, studio.Vertical));
            Assert.Equal(110, studio.Zoom);
            studio.SelectFocusPoint(true);
            Assert.Equal((78, 24), (studio.Horizontal, studio.Vertical));
            studio.SetFocusPosition(74, 31);

            studio.CreateFocusPath();
            Assert.Equal(keys, studio.FocusKeys.ToArray());
            Assert.False(studio.CanRestoreFocusPath);
            Assert.Equal(110, studio.Zoom);
            studio.SetMovingFocus(true);
            Assert.Equal((74, 31), (studio.Clip!.EndX, studio.Clip.EndY));
        });

        var savedClip = Assert.IsType<VideoEdits>((await draft!).Current.Clip);
        Assert.False(savedClip.MoveFocus);
        Assert.Null(savedClip.Keyframes);
    }

    [Fact]
    public async Task UndoAndRedoRestoreInactiveCoordinatesBeforeAndAfterTransforms()
    {
        var source = await OpenPhotoAsync("Source.png");
        StaTest.Run(() =>
        {
            using var studio = OpenMotion(source);
            studio.SetMovingFocus(true);
            studio.SetFocusPosition(10, 20);
            studio.SelectFocusPoint(true);
            studio.SetFocusPosition(60, 80);
            studio.CreateFocusPath();
            studio.SelectFocusKey(1);
            studio.SetFocusPosition(39, 65);
            studio.KeyHold = 50;
            var keys = studio.FocusKeys.ToArray();

            studio.SetMovingFocus(false);
            studio.MirrorPhoto();
            studio.RotatePhoto();
            studio.Undo();
            studio.Undo();
            studio.Undo();
            Assert.Equal(keys, studio.FocusKeys.ToArray());
            Assert.False(studio.Edits.Mirror);
            Assert.Equal(0, studio.Edits.QuarterTurns);

            studio.Redo();
            studio.Redo();
            studio.Redo();
            Assert.True(studio.StaticFocus);
            Assert.True(studio.CanRestoreFocusPath);
            Assert.True(studio.Edits.Mirror);
            Assert.Equal(3, studio.Edits.QuarterTurns);
            studio.CreateFocusPath();
            var transformed = keys.Select(k => k with { X = 100 - k.Y, Y = 100 - k.X }).ToArray();
            Assert.Equal(transformed, studio.FocusKeys.ToArray());
            studio.SetMovingFocus(true);
            Assert.Equal((80, 90), (studio.Horizontal, studio.Vertical));
            studio.SelectFocusPoint(true);
            Assert.Equal((20, 40), (studio.Horizontal, studio.Vertical));
        });
    }

    [Fact]
    public async Task RemovingTheLastKeyAndResetClearPathsForTheCurrentSource()
    {
        var source = await OpenPhotoAsync("Source.png");
        var replacement = await OpenPhotoAsync("Replacement.png");
        StaTest.Run(() =>
        {
            using var studio = OpenMotion(source);
            studio.Position = 1.5;
            studio.AddFocusKey();
            studio.SetFocusPosition(25, 75);
            studio.SetMovingFocus(false);
            studio.CreateFocusPath();
            Assert.Single(studio.FocusKeys);
            studio.RemoveFocusKey();
            Assert.True(studio.StaticFocus);
            Assert.False(studio.CanRestoreFocusPath);
            studio.Undo();
            Assert.Equal(new FocusKeyframe(.25, 25, 75), Assert.Single(studio.FocusKeys));
            studio.Redo();
            studio.CreateFocusPath();
            Assert.Equal(2, studio.FocusKeys.Count);
            studio.SetMovingFocus(false);
            Assert.True(studio.CanRestoreFocusPath);

            using var next = OpenMotion(replacement);
            Assert.False(next.CanRestoreFocusPath);
            next.CreateFocusPath();
            Assert.Equal(new FocusKeyframe(0, 50, 50), next.FocusKeys[0]);

            studio.SelectEffect(PhotoEffect.Still);
            Assert.False(studio.CanRestoreFocusPath);
            studio.Undo();
            Assert.True(studio.CanRestoreFocusPath);
            studio.Reset();
            Assert.False(studio.HasTimeline);
            Assert.False(studio.CanRestoreFocusPath);
            studio.Undo();
            Assert.True(studio.CanRestoreFocusPath);
            studio.Redo();
            studio.SelectEffect(PhotoEffect.Pan);
            studio.CreateFocusPath();
            Assert.Equal(new FocusKeyframe(0, 50, 50), studio.FocusKeys[0]);
        });
    }

    [Fact]
    public async Task InsertUsesTheExactPlayheadAndChecksInactivePathsForDuplicatesAndCapacity()
    {
        var source = await OpenPhotoAsync("Source.png");
        StaTest.Run(() =>
        {
            using var studio = OpenMotion(source);
            studio.Position = 2.25;
            studio.AddFocusKey();
            var first = Assert.Single(studio.FocusKeys);
            Assert.Equal(.375, first.Position);
            Assert.Equal(2.25, studio.Position);
            studio.SetMovingFocus(false);
            Assert.False(studio.CanAddKey);
            studio.AddFocusKey();
            Assert.True(studio.StaticFocus);

            studio.Position = 3;
            studio.AddFocusKey();
            Assert.Equal(first, studio.FocusKeys[0]);
            Assert.Equal(.5, studio.FocusKeys[1].Position);
            Assert.Equal(3, studio.Position);
            for (var i = 1; i <= WallpaperStudioViewModel.MaxFocusKeys - 2; i++)
            {
                studio.Position = .06 * i;
                studio.AddFocusKey();
            }

            var keys = studio.FocusKeys.ToArray();
            Assert.Equal(WallpaperStudioViewModel.MaxFocusKeys, keys.Length);
            studio.SetMovingFocus(false);
            studio.Position = 4;
            Assert.False(studio.CanAddKey);
            studio.AddFocusKey();
            Assert.True(studio.StaticFocus);
            studio.CreateFocusPath();
            Assert.Equal(keys, studio.FocusKeys.ToArray());
        });
    }

    private async Task<PhotoArtwork> OpenPhotoAsync(string name)
    {
        var path = Path.Combine(_folder.FullName, name);
        await ArtworkExporter.ExportPngAsync(path, Recipe, Size, false, default);
        return await PhotoArtwork.OpenAsync(path, default);
    }

    private static WallpaperStudioViewModel OpenMotion(PhotoArtwork source)
    {
        var studio = new WallpaperStudioViewModel(new AppTextProvider(), Recipe, Size, photo: source);
        studio.SelectEffect(PhotoEffect.Pan);
        return studio;
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
