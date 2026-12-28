using System.IO;
using System.Security.Cryptography;
using System.Text;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class StudioProjectTests : IDisposable
{
    private static readonly ArtworkRecipe Recipe = ArtworkRecipe.For(ArtworkPattern.Lake);
    private static readonly ArtworkSize Small = new(320, 180);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Backdrop-Project-Store-");

    private string Studio => Directory.CreateDirectory(Path.Combine(_root.FullName, "Studio")).FullName;
    private string Image => Path.Combine(_root.FullName, "Original.png");

    [Fact]
    public async Task RecoveryIsBoundToThePrivateFolderCappedAndUnaffectedByCancelledWrites()
    {
        var design = new StudioProject(Recipe, ArtworkSize.Sizes[1], ArtworkMotion.Still, null, null, null);
        var edited = design with { Recipe = Recipe with { Hue = 24 } };
        var draft = new StudioDraft(new StudioDraftEdit(edited, design, null), null);
        await StudioProject.WriteDraftAsync(Studio, draft, default);
        var path = StudioProject.DraftPath(Studio);
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(draft, await StudioProject.ReadDraftAsync(Studio, default));
        Assert.Empty(Directory.GetFiles(Studio));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StudioProject.WriteDraftAsync(Studio, null, cancelled.Token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));

        var outside = _root.CreateSubdirectory("Other").FullName;
        var other = StudioProject.DraftPath(outside);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(path, other);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => StudioProject.ReadDraftAsync(outside, default));
        await File.WriteAllBytesAsync(other, new byte[128 * 1024 + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => StudioProject.ReadDraftAsync(outside, default));
        Assert.Equal(draft, await StudioProject.ReadDraftAsync(Studio, default));
        await StudioProject.WriteDraftAsync(Studio, null, default);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task AProjectWithAMovedSourceRetainsItsFingerprintAndRejectsChangedOutputs()
    {
        await ArtworkExporter.ExportPngAsync(Image, Recipe, Small, false, default);
        var photo = await PhotoArtwork.OpenAsync(Image, default);
        var output = Path.Combine(Studio, "Saved.png");
        var original = new StudioProject(Recipe, Small, ArtworkMotion.Still, new(), null, Image);
        var staged = StudioProject.Stage(output);
        await photo.ExportAsync(original.Photo!, Small, staged, false, default);
        await original.PublishAsync(staged, output, photo, null, default);
        var archive = StudioProject.ArchivePath(output);
        var bytes = await File.ReadAllBytesAsync(archive);
        var relocated = Path.Combine(_root.FullName, "Moved.png");
        File.Move(Image, relocated);

        var project = Assert.IsType<StudioProject>(await StudioProject.ReadAsync(Studio, output, default));
        Assert.Throws<InvalidDataException>(() => project.WithSource(@"\\server\share\image.png"));
        Assert.Throws<InvalidDataException>(() => project.WithSource(Path.Combine(Studio, "Other.mp4")));
        var moved = project.WithSource(relocated);
        var verified = await moved.VerifySourceAsync(await PhotoArtwork.OpenAsync(relocated, default), null, default);
        await ArtworkExporter.ExportPngAsync(output, Recipe with { Hue = 92 }, Small, true, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => project.RelinkAsync(Studio, output, verified, default));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(archive));
    }

    [Fact]
    public async Task TemplateProjectReopensAsAnEditableDesign()
    {
        var recipe = new ArtworkRecipe(ArtworkPattern.Washi, ArtworkPalette.Forest, 10, -36, 17);
        var output = Path.Combine(Studio, "Design.png");
        var project = new StudioProject(recipe, ArtworkSize.Sizes[0], ArtworkMotion.Still, null, null, null);
        var staged = StudioProject.Stage(output);
        await ArtworkExporter.ExportPngAsync(staged, recipe, project.Size, false, default);
        await project.PublishAsync(staged, output, null, null, default);
        var saved = await StudioProject.ReadAsync(Studio, output, default);
        Assert.NotNull(saved);
        Assert.Equal(project, saved);
        Task<WallpaperStudioViewModel>? opening = null;
        StaTest.Run(() => opening = WallpaperStudioViewModel.OpenProjectAsync(new AppTextProvider(), saved, default));
        var restored = await opening!;
        StaTest.Run(() =>
        {
            using var model = restored;
            Assert.True(model.IsDesign);
            Assert.Equal(recipe, model.Recipe);
            Assert.Equal(project.Size, model.Size);
        });
    }

    [Fact]
    public async Task ArchivesAreLocalProtectedAndBoundToTheSpecificRenderedFile()
    {
        await ArtworkExporter.ExportPngAsync(Image, Recipe, Small, false, default);
        var photo = await PhotoArtwork.OpenAsync(Image, default);
        var output = Path.Combine(Studio, "Art.png");
        var archive = StudioProject.ArchivePath(output);
        var project = new StudioProject(Recipe, Small, ArtworkMotion.Still, new() { Contrast = 32 }, null, photo.SourcePath);
        var staged = StudioProject.Stage(output);
        await photo.ExportAsync(project.Photo!, Small, staged, false, default);
        await project.PublishAsync(staged, output, photo, null, default);

        var saved = await StudioProject.ReadAsync(Studio, output, default);
        Assert.NotNull(saved);
        Assert.Equal(project.Photo, saved.Photo);
        await saved.VerifySourceAsync(photo, null, default);
        var bytes = await File.ReadAllBytesAsync(archive);
        Assert.DoesNotContain(Image, Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Image, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(output)), StringComparison.OrdinalIgnoreCase);

        var outside = Path.Combine(_root.FullName, "Art.png");
        File.Copy(output, outside);
        Assert.Null(await StudioProject.ReadAsync(Studio, outside, default));
        var copy = Path.Combine(Studio, "Other.png");
        File.Copy(output, copy);
        Assert.Null(await StudioProject.ReadAsync(Studio, copy, default));
        File.Copy(archive, StudioProject.ArchivePath(copy));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => StudioProject.ReadAsync(Studio, copy, default));

        await ArtworkExporter.ExportPngAsync(Image, Recipe with { Hue = 80 }, Small, true, default);
        var changed = await PhotoArtwork.OpenAsync(Image, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => saved.VerifySourceAsync(changed, null, default));
        File.Copy(Image, output, true);
        await Assert.ThrowsAsync<InvalidDataException>(() => StudioProject.ReadAsync(Studio, output, default));
        bytes[^4] ^= 0x8;
        await File.WriteAllBytesAsync(archive, bytes);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => StudioProject.ReadAsync(Studio, output, default));
    }

    [Fact]
    public async Task ArchiveCollisionLeavesNoFlattenedGalleryItemAndDoesNotReplaceAnExistingArchive()
    {
        await ArtworkExporter.ExportPngAsync(Image, Recipe, Small, false, default);
        var photo = await PhotoArtwork.OpenAsync(Image, default);
        var output = Path.Combine(Studio, "Blocked.png");
        var archive = StudioProject.ArchivePath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        await File.WriteAllTextAsync(archive, "keep");
        StaTest.Run(() =>
        {
            using var model = new WallpaperStudioViewModel(new AppTextProvider(), Recipe, Small, photo: photo);
            var render = model.ExportProjectAsync(output);
            StaTest.PumpUntil(() => render.IsCompleted);
            Assert.Equal(new AppTextProvider().GetString("Project_SaveFailed"), model.Error);
            Assert.True(model.CanEdit);
        });
        Assert.False(File.Exists(output));
        Assert.Equal("keep", await File.ReadAllTextAsync(archive));
        Assert.Equal(archive, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(archive)!)));
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task AnimatedPhotosAndEditedMoviesKeepTheirOriginalMediaAndKeyframes()
    {
        await ArtworkExporter.ExportPngAsync(Image, Recipe, Small, false, default);
        var videoPath = Path.Combine(_root.FullName, "Original.mp4");
        await ArtworkMovie.ExportAsync(videoPath, Recipe, Small, new(true, 200, 60), false, null, default);
        foreach (var isPhoto in new[] { true, false })
        {
            var photo = isPhoto ? await PhotoArtwork.OpenAsync(Image, default) : null;
            var video = isPhoto ? null : await VideoArtwork.OpenAsync(videoPath, default);
            var output = Path.Combine(Studio, isPhoto ? "From photo.mp4" : "From video.mp4");
            var text = new AppTextProvider();
            VideoEdits? saved = null;
            StaTest.Run(() =>
            {
                using var original = new WallpaperStudioViewModel(text, Recipe, Small, photo: photo, video: video);
                if (isPhoto)
                {
                    original.SelectEffect(PhotoEffect.Push);
                    original.EffectStrength = 73;
                }
                else
                {
                    original.TrimStart = .3;
                    original.TrimEnd = 1.85;
                    original.SelectLoop(LoopMode.PingPong);
                }

                original.VideoSpeed = 200;
                original.CreateFocusPath();
                original.Position = 1.25;
                original.AddFocusKey();
                original.SetFocusPosition(26, 67);
                original.KeyHold = 45;
                original.SelectEase(FocusEase.Out);
                saved = original.Clip;
                Assert.Equal(3, original.FocusKeys.Count);
                Assert.Equal(45, original.FocusKeys[1].Hold);
                var render = original.ExportProjectAsync(output);
                StaTest.PumpUntil(() => render.IsCompleted);
                Assert.Null(original.Error);
            });

            var project = await StudioProject.ReadAsync(Studio, output, default);
            Assert.NotNull(project);
            Task<WallpaperStudioViewModel>? opening = null;
            StaTest.Run(() => opening = WallpaperStudioViewModel.OpenProjectAsync(text, project, default));
            var restored = await opening!;
            StaTest.Run(() =>
            {
                using var model = restored;
                Assert.Equal(isPhoto, model.IsPhotoMotion);
                Assert.Equal(!isPhoto, model.IsVideo);
                Assert.Equal(project.Clip, model.Clip);
                Assert.Equal(project.SourcePath, model.SourcePath);
                Assert.False(model.CanUndo);
            });
            Assert.NotNull(saved);
            Assert.Equal(isPhoto ? Image : videoPath, project.SourcePath);
            Assert.NotNull(project.Clip);
            Assert.Equal(saved.Keyframes, project.Clip.Keyframes);
            Assert.Equal(saved with { Keyframes = null }, project.Clip with { Keyframes = null });
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
