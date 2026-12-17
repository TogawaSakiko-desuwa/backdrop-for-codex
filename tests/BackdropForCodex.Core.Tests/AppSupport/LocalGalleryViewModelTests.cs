using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class LocalGalleryViewModelTests
{
    private static readonly LocalMediaEntry First =
        new(@"C:\sky\Sky 2.png", "Sky 2.png", MediaKind.Image, DateTime.UnixEpoch);
    private static readonly LocalMediaEntry Second =
        new(@"C:\sky\Sky 10.png", "Sky 10.png", MediaKind.Image, DateTime.UnixEpoch.AddHours(2));
    private static readonly LocalMediaEntry Video =
        new(@"C:\sky\Wave.mp4", "Wave.mp4", MediaKind.Video, DateTime.UnixEpoch.AddHours(1));

    [Fact]
    public void FileNamesUseNumericOrderAndFiltersKeepOnlyMatchingMedia()
    {
        var gallery = CreateGallery();
        Assert.Equal([First, Second, Video], gallery.VisibleEntries);
        Assert.Equal(First, gallery.Current);
        gallery.NewestFirst = true;
        Assert.Equal([Second, Video, First], gallery.VisibleEntries);
        Assert.Equal(First, gallery.Current);
        gallery.Filter = MediaKind.Video;
        Assert.Equal(Video, Assert.Single(gallery.VisibleEntries));
        Assert.Equal(Video, Assert.Single(gallery.Selection));
        gallery.Query = "  SKY  ";
        Assert.Empty(gallery.VisibleEntries);
        Assert.Empty(gallery.Selection);
        Assert.False(gallery.CanUse);
        gallery.Filter = MediaKind.None;
        Assert.Equal([Second, First], gallery.VisibleEntries);
        Assert.Equal(Second, Assert.Single(gallery.Selection));
        gallery.PickAnother();
        Assert.Equal(First, Assert.Single(gallery.Selection));
    }

    [Fact]
    public void MultipleSelectionSurvivesFilteringAndSortingButDoesNotIncludeHiddenFilesByAccident()
    {
        var gallery = CreateGallery();
        gallery.Multiple = true;
        Assert.Empty(gallery.Selection);
        gallery.Filter = MediaKind.Image;
        gallery.SelectVisible();
        Assert.Equal([First, Second], gallery.Selection);
        gallery.Filter = MediaKind.Video;
        Assert.Empty(gallery.VisibleSelection);
        gallery.UpdateSelection([Video], []);
        Assert.Equal([First, Second, Video], gallery.Selection);
        Assert.Equal([Video], gallery.VisibleSelection);
        gallery.NewestFirst = true;
        gallery.UpdateSelection([], [Video]);
        Assert.Equal([Second, First], gallery.Selection);
        Assert.True(gallery.CanUse);
        gallery.ClearSelection();
        Assert.False(gallery.CanUse);
        gallery.Multiple = false;
        Assert.Equal([Video], gallery.Selection);
    }

    [Fact]
    public void RefreshMatchesByPathDropsMissingFilesAndUsesTheNewMetadata()
    {
        var gallery = CreateGallery();
        gallery.Multiple = true;
        gallery.UpdateSelection([First, Video], []);
        var changed = Video with { ModifiedUtc = DateTime.UtcNow };
        gallery.SetScan(new LocalMediaScan([Second, changed], 0, false), refresh: true);
        Assert.Equal(changed, Assert.Single(gallery.Selection));
        Assert.True(gallery.Multiple);
        gallery.Query = "Wave";
        gallery.SetScan(new LocalMediaScan([First], 0, false), refresh: false);
        Assert.False(gallery.Multiple);
        Assert.Empty(gallery.Query);
        Assert.Equal(First, Assert.Single(gallery.Selection));
    }

    [Fact]
    public void LargePreviewCyclesTheFilteredResultsAndCannotDisplayAnotherFilesDimensions()
    {
        var gallery = CreateGallery();
        gallery.Filter = MediaKind.Image;
        gallery.Step(-1);
        Assert.Equal(1, gallery.CurrentIndex);
        Assert.Equal(Second, gallery.Current);
        gallery.ShowDimensions(First, 800, 600);
        Assert.DoesNotContain("800", gallery.SelectionLabel, StringComparison.Ordinal);
        gallery.ShowDimensions(Second, 1920, 1080);
        Assert.Contains("1920 × 1080", gallery.SelectionLabel, StringComparison.Ordinal);
        gallery.Step(1);
        Assert.Equal(0, gallery.CurrentIndex);
        Assert.Equal(First, gallery.Current);
        Assert.DoesNotContain("1920", gallery.SelectionLabel, StringComparison.Ordinal);
        Assert.DoesNotContain(First.Name, gallery.SelectionLabel, StringComparison.OrdinalIgnoreCase);
        gallery.Multiple = true;
        gallery.Step(1);
        Assert.Empty(gallery.Selection);
    }

    [Fact]
    public void EmptyAndInterruptedScansDoNotOfferAnAction()
    {
        var gallery = CreateGallery();
        gallery.SetScan(new LocalMediaScan([], 1, false), refresh: false);
        Assert.False(gallery.CanUse);
        Assert.NotEmpty(gallery.EmptyLabel);
        gallery.PickAnother();
        Assert.Empty(gallery.Selection);
        gallery.SetScan(new LocalMediaScan([Video], 0, true), refresh: false);
        Assert.NotEmpty(gallery.Notice);
        gallery.Busy = true;
        Assert.False(gallery.CanUse);
        gallery.Busy = false;
        Assert.True(gallery.CanUse);
        gallery.PickAnother();
        Assert.Equal(Video, Assert.Single(gallery.Selection));
    }

    private static LocalGalleryViewModel CreateGallery()
    {
        var gallery = new LocalGalleryViewModel(new AppTextProvider());
        gallery.SetScan(new LocalMediaScan([Video, Second, First], 0, false), refresh: false);
        return gallery;
    }
}
