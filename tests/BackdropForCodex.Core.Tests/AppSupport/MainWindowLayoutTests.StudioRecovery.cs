using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using BackdropForCodex.App;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Wpf.Ui.Controls;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed partial class MainWindowLayoutTests
{
    private static void AnswerStudioDialog(MainWindow window, string key, ContentDialogResult choice)
    {
        PumpStudioUntil(() => window.DialogHost.Content is ContentDialog { IsLoaded: true });
        var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
        Assert.Equal(new AppTextProvider().GetString(key), dialog.Title);
        dialog.Hide(choice);
        PumpStudioUntil(() => window.DialogHost.Content != dialog);
    }

    private static void StudioTask(Task task)
    {
        PumpStudioUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void PumpStudioUntil(Func<bool> completed)
    {
        // A dismissed dialog can leave render messages in the queue for seconds.
        // Observe the dialog or task directly while input and painting continue.
        if (!completed())
        {
            var frame = new DispatcherFrame();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.Loaded)
            {
                Interval = TimeSpan.FromMilliseconds(10),
            };
            timer.Tick += (_, _) =>
            {
                if (completed() || watch.Elapsed >= TimeSpan.FromSeconds(4))
                {
                    frame.Continue = false;
                }
            };
            timer.Start();
            try
            {
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
            }
        }

        Assert.True(completed());
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Loaded);
    }

    private static void WithStudioWindow(string folder, Action<MainWindow, MainWindowViewModel> action)
    {
        var fixture = MainWindowViewModelTests.CreateLayoutFixture(textProvider: new AppTextProvider());
        var window = CreateWindow(fixture);
        try
        {
            window.StudioFolder = Path.Combine(folder, "Studio");
            ArrangeWindow(window, 980, 620);
            action(window, fixture.ViewModel);
        }
        finally
        {
            (window.DialogHost.Content as ContentDialog)?.Hide(ContentDialogResult.None);
            CloseWindow(window, fixture);
        }
    }

    private static WallpaperStudioView ActiveStudio(MainWindow window) =>
        Assert.IsType<WallpaperStudioView>(window.StudioHost.Content);

    private static WallpaperStudioViewModel StudioModel(MainWindow window) =>
        Assert.IsType<WallpaperStudioViewModel>(ActiveStudio(window).DataContext);

    [Fact]
    public async Task StudioRecoveryDoesNotReplaceTheSelectedLibraryRecipe()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-recipe-");
        try
        {
            var file = Path.Combine(root.FullName, "Silk.png");
            var silk = ArtworkRecipe.For(ArtworkPattern.Silk);
            var size = ArtworkSize.Sizes[0];
            await ArtworkExporter.ExportPngAsync(file, silk, size, false, default);
            var baseline = new StudioProject(ArtworkRecipe.For(ArtworkPattern.Aurora), size, ArtworkMotion.Still,
                null, null, null);
            var edit = baseline with { Recipe = baseline.Recipe with { Hue = -50 } };
            await StudioProject.WriteDraftAsync(Path.Combine(root.FullName, "Studio"),
                new StudioDraft(new StudioDraftEdit(edit, baseline, null), null), default);
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, owner) =>
            {
                owner.SelectMedia(file);
                var open = window.LibraryPane.CompactStudioButton;
                open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(edit.Recipe, StudioModel(window).Recipe);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(silk, StudioModel(window).Recipe);
                Assert.False(StudioModel(window).HasUnsavedEdits);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioUseCanKeepAnUnpublishedDesignWhileOnlyAddingTheCurrentPhotoToTheProfile()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-use-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, owner) =>
            {
                window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                StudioModel(window).Hue = 75;
                StudioTask(window.ImportStudioPhotoAsync(MakePhoto(root.FullName)));
                var local = StudioModel(window);
                local.Exposure = 21;
                var use = window.UseStudioArtworkAsync();
                AnswerStudioDialog(window, "Project_KeepDesignTitle", ContentDialogResult.None);
                StudioTask(use);
                Assert.Same(local, StudioModel(window));
                Assert.False(owner.IsDraftDirty);
                use = window.UseStudioArtworkAsync();
                AnswerStudioDialog(window, "Project_KeepDesignTitle", ContentDialogResult.Primary);
                StudioTask(use);
                Assert.Null(window.StudioHost.Content);
                var output = Assert.Single(Directory.GetFiles(window.StudioFolder!));
                Assert.Equal(output, owner.Editor.SelectedMediaPath);
                var read = StudioProject.ReadDraftAsync(window.StudioFolder!, default);
                StudioTask(read);
                var retained = Assert.IsType<StudioDraft>(read.GetAwaiter().GetResult());
                Assert.Null(retained.Other);
                Assert.Null(retained.Active.Current.SourcePath);
                Assert.Equal(75, retained.Active.Current.Recipe.Hue);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioReadOnlyCheckpointWarnsWithoutTrappingTheUserAfterExportAndDiscard()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-readonly-");
        var path = StudioProject.DraftPath(Path.Combine(root.FullName, "Studio"));
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                StudioTask(window.ImportStudioPhotoAsync(MakePhoto(root.FullName)));
                var model = StudioModel(window);
                model.Zoom = 140;
                StudioTask(window.FlushStudioDraftAsync());
                var bytes = File.ReadAllBytes(path);
                File.SetAttributes(path, FileAttributes.ReadOnly);
                var copy = Path.Combine(root.FullName, "Saved.png");
                StudioTask(window.SaveStudioCopyAsync(copy));
                Assert.True(File.Exists(copy));
                Assert.True(model.HasUnsavedEdits);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                AnswerStudioDialog(window, "Project_DraftRemains", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Secondary);
                AnswerStudioDialog(window, "Project_DraftRemains", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.True(StudioModel(window).IsDesign);
            }));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }

            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioUnreadableDraftNeedsExplicitDiscardAndBlockedStorageDoesNotPreventExport()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-bad-draft-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                var photo = MakePhoto(root.FullName);
                var path = StudioProject.DraftPath(window.StudioFolder!);
                var folder = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, "corrupt");
                var open = window.ImportStudioPhotoAsync(photo);
                AnswerStudioDialog(window, "Project_Unreadable", ContentDialogResult.None);
                StudioTask(open);
                Assert.True(File.Exists(path));
                Assert.Null(window.StudioHost.Content);
                open = window.ImportStudioPhotoAsync(photo);
                AnswerStudioDialog(window, "Project_Unreadable", ContentDialogResult.Primary);
                StudioTask(open);
                Assert.False(File.Exists(path));

                Directory.Delete(folder);
                File.WriteAllText(folder, "blocked");
                var model = StudioModel(window);
                model.Exposure = 41;
                var save = window.FlushStudioDraftAsync();
                StudioTask(save);
                Assert.False(save.GetAwaiter().GetResult());
                Assert.True(model.HasUnsavedEdits);
                Assert.Equal(new AppTextProvider().GetString("Project_DraftFailed"), model.Error);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.IsEnabled);
                Assert.Same(model, StudioModel(window));
                var copy = Path.Combine(root.FullName, "Saved.png");
                StudioTask(window.SaveStudioCopyAsync(copy));
                Assert.True(File.Exists(copy));
                Assert.True(model.HasUnsavedEdits);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                Assert.Null(window.StudioHost.Content);
                Assert.Equal("blocked", File.ReadAllText(folder));
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioMissingDraftSourceCanBeSkippedWithoutLosingTheDesign()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-missing-source-");
        try
        {
            StaTest.Run(() =>
            {
                var photo = MakePhoto(root.FullName);
                WithStudioWindow(root.FullName, (window, _) =>
                {
                    window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    StudioModel(window).Brightness = 15;
                    StudioTask(window.ImportStudioPhotoAsync(photo));
                    StudioModel(window).Zoom = 128;
                    StudioTask(window.FlushStudioDraftAsync());
                });

                File.Delete(photo);
                WithStudioWindow(root.FullName, (window, _) =>
                {
                    window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                    AnswerStudioDialog(window, "Project_FindTitle", ContentDialogResult.None);
                    Assert.Null(window.StudioHost.Content);
                    Assert.True(StudioProject.DraftExists(window.StudioFolder!));
                    window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                    AnswerStudioDialog(window, "Project_FindTitle", ContentDialogResult.Secondary);
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    Assert.True(StudioModel(window).IsDesign);
                    Assert.Equal(15, StudioModel(window).Brightness);
                    ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                    PumpGalleryUntil(() => window.StudioHost.Content is null);
                    Assert.False(StudioProject.DraftExists(window.StudioFolder!));
                });
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioAutosavesBeforeContinuousInputStops()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-input-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var folder = window.StudioFolder!;
                var path = StudioProject.DraftPath(folder);
                var model = StudioModel(window);
                Assert.False(File.Exists(path));

                // Always queue the next input before returning, as during a sustained drag.
                DispatcherOperation? input = null;
                var ticks = 0;
                void QueueInput()
                {
                    ticks++;
                    input = window.Dispatcher.InvokeAsync(QueueInput, DispatcherPriority.Input);
                }

                model.Hue = 81;
                QueueInput();
                try
                {
                    PumpStudioUntil(() => File.Exists(path));
                    Assert.True(ticks > 1);
                }
                finally
                {
                    input?.Abort();
                }

                var read = StudioProject.ReadDraftAsync(folder, default);
                StudioTask(read);
                Assert.Equal(81, read.GetAwaiter().GetResult()!.Active.Current.Recipe.Hue);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioAutosavesBothSourcesAndResumesOnlyOnRequestAfterAnInterruptedSession()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-interrupted-studio-");
        try
        {
            StaTest.Run(() =>
            {
                var photo = MakePhoto(root.FullName);
                var path = StudioProject.DraftPath(Path.Combine(root.FullName, "Studio"));
                LocalFileIdentity DraftIdentity()
                {
                    using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    return WindowsLocalFileIdentity.Read(handle, path);
                }

                WithStudioWindow(root.FullName, (window, _) =>
                {
                    window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    StudioModel(window).Hue = 81;
                    StudioTask(window.FlushStudioDraftAsync());
                    StudioTask(window.ImportStudioPhotoAsync(photo));
                    var designOnly = DraftIdentity();
                    var model = StudioModel(window);
                    model.Contrast = 32;
                    model.SelectEffect(PhotoEffect.Push);
                    model.CreateFocusPath();
                    model.KeyHold = 17;
                    // The timer publishes by atomic replacement. Observe that replacement
                    // without depending on the runner's clock or blocking delete sharing.
                    PumpStudioUntil(() => DraftIdentity() != designOnly);
                    var read = StudioProject.ReadDraftAsync(window.StudioFolder!, default);
                    StudioTask(read);
                    Assert.Equal(photo, read.GetAwaiter().GetResult()!.Active.Current.SourcePath);
                    Assert.DoesNotContain(photo, Encoding.UTF8.GetString(File.ReadAllBytes(path)), StringComparison.OrdinalIgnoreCase);
                    // Tear down the window without any Back/Exit confirmation.
                });

                WithStudioWindow(root.FullName, (window, owner) =>
                {
                    Assert.Null(window.DialogHost.Content);
                    Assert.Null(window.StudioHost.Content);
                    window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.None);
                    Assert.Null(window.StudioHost.Content);
                    Assert.True(File.Exists(path));
                    window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                    PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                    var restored = StudioModel(window);
                    Assert.True(restored.HasUnsavedEdits);
                    Assert.Equal(photo, restored.SourcePath);
                    Assert.Equal(32, restored.Contrast);
                    Assert.Equal(PhotoEffect.Push, restored.Effect);
                    Assert.Equal(17, restored.FocusKeys[0].Hold);
                    ActiveStudio(window).DesignButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(81, StudioModel(window).Hue);
                    Assert.True(StudioModel(window).HasUnsavedEdits);
                    ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    AnswerStudioDialog(window, "Project_KeepBothTitle", ContentDialogResult.Secondary);
                    PumpGalleryUntil(() => window.StudioHost.Content is null);
                    Assert.False(File.Exists(path));
                    Assert.False(owner.IsDraftDirty);
                });
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioReplacementProtectsTheInactiveEditAndOnlyPromptsAfterTheNewFileOpens()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-replace-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                var photo = MakePhoto(root.FullName);
                var copy = Path.Combine(root.FullName, "Copy.png");
                File.Copy(photo, copy);
                StudioTask(window.ImportStudioPhotoAsync(photo));
                var original = StudioModel(window);
                original.Exposure = 9;
                StudioTask(window.FlushStudioDraftAsync());
                ActiveStudio(window).DesignButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var design = StudioModel(window);
                design.Hue = 12;
                StudioTask(window.ImportStudioPhotoAsync(Path.Combine(root.FullName, "missing.png")));
                Assert.Null(window.DialogHost.Content);
                var replacement = window.ImportStudioPhotoAsync(copy);
                AnswerStudioDialog(window, "Project_ReplaceTitle", ContentDialogResult.None);
                StudioTask(replacement);
                Assert.Same(design, StudioModel(window));
                ActiveStudio(window).PhotoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Same(original, StudioModel(window));
                Assert.Equal(9, original.Exposure);

                replacement = window.ImportStudioPhotoAsync(copy);
                AnswerStudioDialog(window, "Project_ReplaceTitle", ContentDialogResult.Primary);
                StudioTask(replacement);
                Assert.False(original.CanEdit);
                Assert.Equal(copy, StudioModel(window).SourcePath);
                Assert.False(StudioModel(window).HasUnsavedEdits);
                var read = StudioProject.ReadDraftAsync(window.StudioFolder!, default);
                StudioTask(read);
                var remaining = Assert.IsType<StudioDraft>(read.GetAwaiter().GetResult());
                Assert.Null(remaining.Other);
                Assert.Null(remaining.Active.Current.SourcePath);
                Assert.Equal(12, remaining.Active.Current.Recipe.Hue);
                ActiveStudio(window).DesignButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Same(design, StudioModel(window));
                design.Undo();
                Assert.False(design.HasUnsavedEdits);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                Assert.Null(window.DialogHost.Content);
                Assert.False(StudioProject.DraftExists(window.StudioFolder!));
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioHidingToTrayKeepsEditsAndExitingCanBeCancelledOrKeepARecoverableDraft()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-tray-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, owner) =>
            {
                StudioTask(owner.MarkTrayTipShownAsync());
                window.PreviewView.AuroraSample.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var studio = StudioModel(window);
                studio.Hue = 17;
                window.Close();
                PumpGalleryUntil(() => !window.IsVisible && StudioProject.DraftExists(window.StudioFolder!));
                Assert.Null(window.DialogHost.Content);
                Assert.Same(studio, StudioModel(window));
                var exits = 0;
                Task Exit()
                {
                    exits++;
                    return Task.CompletedTask;
                }

                var shutdown = window.RequestShutdownAsync(Exit);
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.None);
                StudioTask(shutdown);
                Assert.True(window.IsVisible);
                Assert.Equal(0, exits);
                Assert.Equal(17, studio.Hue);
                studio.Hue = 33;
                shutdown = window.RequestShutdownAsync(Exit);
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Primary);
                StudioTask(shutdown);
                Assert.Equal(1, exits);
                Assert.Null(window.StudioHost.Content);
                var read = StudioProject.ReadDraftAsync(window.StudioFolder!, default);
                StudioTask(read);
                Assert.Equal(33, read.GetAwaiter().GetResult()!.Active.Current.Recipe.Hue);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioExportProtectsUnselectedProjectsAndKeepsTheEditablePhotoDraft()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-saveas-");
        try
        {
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, owner) =>
            {
                var photo = MakePhoto(root.FullName);
                StudioTask(window.ImportStudioPhotoAsync(photo));
                StudioModel(window).Exposure = 5;
                StudioTask(window.FlushStudioDraftAsync());
                StudioTask(window.UseStudioArtworkAsync());
                var output = Assert.Single(Directory.GetFiles(window.StudioFolder!));
                Assert.False(StudioProject.DraftExists(window.StudioFolder!));
                var bytes = File.ReadAllBytes(output);
                var archive = File.ReadAllBytes(StudioProject.ArchivePath(output));
                owner.SelectMedia(photo);
                StudioTask(window.ImportStudioPhotoAsync(photo));
                var model = StudioModel(window);
                model.Exposure = -30;
                StudioTask(window.FlushStudioDraftAsync());
                var alias = Path.Combine(window.StudioFolder!, "..", "Studio", Path.GetFileName(output));
                StudioTask(window.SaveStudioCopyAsync(alias));
                Assert.Equal(new AppTextProvider().GetString("Project_KeepOutput"), model.Error);
                Assert.Equal(bytes, File.ReadAllBytes(output));
                Assert.Equal(archive, File.ReadAllBytes(StudioProject.ArchivePath(output)));
                Assert.True(model.HasUnsavedEdits);
                Assert.True(StudioProject.DraftExists(window.StudioFolder!));

                var copy = Path.Combine(root.FullName, "Saved.png");
                StudioTask(window.SaveStudioCopyAsync(copy));
                Assert.True(File.Exists(copy));
                Assert.Null(model.Error);
                Assert.True(StudioProject.DraftExists(window.StudioFolder!));
                Assert.True(model.HasUnsavedEdits);
                model.Undo();
                Assert.False(model.HasUnsavedEdits);
                model.Redo();
                Assert.True(model.HasUnsavedEdits);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_RecoverTitle", ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(photo, StudioModel(window).SourcePath);
                Assert.Equal(-30, StudioModel(window).Exposure);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void StudioMaySetAsideAMissingSourceAndEditAnotherWallpaperWithoutLosingEitherDraft()
    {
        var root = Directory.CreateTempSubdirectory("Backdrop-studio-set-aside-");
        try
        {
            var photo = MakePhoto(root.FullName);
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                StudioTask(window.ImportStudioPhotoAsync(photo));
                StudioModel(window).Exposure = 17;
                StudioTask(window.FlushStudioDraftAsync());
            }));

            var offline = Path.Combine(root.FullName, "moved.png");
            File.Move(photo, offline);
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog { Content: StudioDraftPicker });
                var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var picker = Assert.IsType<StudioDraftPicker>(dialog.Content);
                Assert.Equal(Path.GetFileName(photo), picker.DraftName.Text);
                picker.SetAside.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                var design = StudioModel(window);
                Assert.True(design.IsDesign);
                design.Hue = 50;
                StudioTask(window.FlushStudioDraftAsync());
            }));

            File.Move(offline, photo);
            StaTest.Run(() => WithStudioWindow(root.FullName, (window, _) =>
            {
                window.PreviewView.OpenStudioButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpGalleryUntil(() => window.DialogHost.Content is ContentDialog { Content: StudioDraftPicker });
                var dialog = Assert.IsType<ContentDialog>(window.DialogHost.Content);
                var picker = Assert.IsType<StudioDraftPicker>(dialog.Content);
                Assert.Equal(2, picker.Drafts.Items.Count);
                Assert.Equal(50, picker.Selected.Active.Current.Recipe.Hue);
                picker.Drafts.SelectedIndex = 1;
                dialog.Hide(ContentDialogResult.Primary);
                PumpGalleryUntil(() => window.StudioHost.Content is WallpaperStudioView);
                Assert.Equal(photo, StudioModel(window).SourcePath);
                Assert.Equal(17, StudioModel(window).Exposure);
                ActiveStudio(window).BackButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AnswerStudioDialog(window, "Project_KeepTitle", ContentDialogResult.Secondary);
                PumpGalleryUntil(() => window.StudioHost.Content is null);
                var read = StudioProject.ReadDraftAsync(window.StudioFolder!, default);
                StudioTask(read);
                var retained = Assert.IsType<StudioDraft>(read.GetAwaiter().GetResult());
                Assert.Equal(50, retained.Active.Current.Recipe.Hue);
                Assert.Null(retained.Deferred);
            }));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
