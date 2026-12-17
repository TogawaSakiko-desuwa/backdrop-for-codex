using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperPreviewViewLayoutTests
{
    [Fact]
    public void EmptyAndUnavailableHintsDoNotOverlapTheMockConversation()
    {
        StaTest.Run(() =>
        {
            var view = new WallpaperPreviewView();
            view.Measure(new Size(512, 288));
            view.Arrange(new Rect(0, 0, 512, 288));
            view.UpdateLayout();
            var empty = FindElement(view, "EmptyPreview");
            var unavailable = FindElement(view, "UnavailablePreview");
            var exchange = FindElement(view, "PreviewExchange");
            Assert.Equal(Visibility.Visible, empty.Visibility);
            Assert.NotEqual(Visibility.Visible, exchange.Visibility);
            empty.Visibility = Visibility.Collapsed;
            Assert.Equal(Visibility.Visible, exchange.Visibility);
            unavailable.Visibility = Visibility.Visible;
            Assert.NotEqual(Visibility.Visible, exchange.Visibility);
            Assert.Equal(1, empty.TransformToAncestor(view).Transform(new Point(1, 0)).X -
                empty.TransformToAncestor(view).Transform(new Point(0, 0)).X, 4);
        });
    }

    [Fact]
    public void WorkshopVideoUsesReferencePreviewBoundaryAndReleasesLease()
    {
        StaTest.Run(
            () =>
            {
                var preview = new RecordingPreviewService();
                var view = new WallpaperPreviewView(preview)
                {
                    MediaReference = new MediaReference
                    {
                        MediaId = Guid.CreateVersion7(),
                        SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
                        SourceIdentifier = "123456",
                        LastKnownKind = MediaKind.Video,
                    },
                };

                view.RaiseEvent(
                    new RoutedEventArgs(FrameworkElement.LoadedEvent, view));

                WaitForVideoPublication(view);
                var acquired = Assert.Single(preview.AcquiredReferences);
                Assert.Equal(
                    MediaSourceKind.WallpaperEngineWorkshopProject,
                    acquired.SourceKind);
                Assert.Equal("123456", acquired.SourceIdentifier);
                Assert.Equal(0, preview.PathAcquireCount);
                Assert.False(preview.LeaseDisposed);
                Assert.True(view.HasMediaPreview);
                var video = view.VideoPreview.Source;
                for (var i = 0; i < 30; i++)
                {
                    view.IsComparing = i % 3 != 0;
                    view.IsLightPreview = i % 2 == 0;
                    view.ComparisonSlider.Value = i / 30d;
                }

                Assert.Same(video, view.VideoPreview.Source);
                Assert.Single(preview.AcquiredReferences);
                Assert.False(preview.LeaseDisposed);

                view.ReleaseMedia();

                Assert.False(view.HasMediaPreview);
                Assert.False(view.IsComparing);
                Assert.True(preview.LeaseDisposed);
            });
    }

    [Fact]
    public void MissingVideoCannotClearANewerImage()
    {
        StaTest.Run(() =>
        {
            var view = new WallpaperPreviewView(new RecordingPreviewService());
            var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
            view.ImagePreview.Source = image;
            view.VideoPreview.RaiseEvent(new RoutedEventArgs(MediaElement.MediaEndedEvent, view.VideoPreview));
            Assert.Same(image, view.ImagePreview.Source);
            view.ReleaseMedia();
        });
    }

    private static void WaitForVideoPublication(WallpaperPreviewView view)
    {
        // This test provider returns a synthetic URI. Stop at publication, before
        // the platform asynchronously reports that the mock file does not exist.
        var frame = new DispatcherFrame();
        var change = DependencyPropertyDescriptor.FromProperty(
            WallpaperPreviewView.HasMediaPreviewProperty, typeof(WallpaperPreviewView));
        var timer = new DispatcherTimer(
            TimeSpan.FromSeconds(5), DispatcherPriority.Send, Stop, view.Dispatcher);
        change.AddValueChanged(view, Stop);
        try
        {
            if (!view.HasMediaPreview)
            {
                Dispatcher.PushFrame(frame);
            }
        }
        finally
        {
            change.RemoveValueChanged(view, Stop);
            timer.Stop();
        }

        Assert.True(view.HasMediaPreview);
        void Stop(object? sender, EventArgs args) => frame.Continue = false;
    }

    [Fact]
    public void NonDirectReferenceShowsUnavailableStateWithoutPathPreview()
    {
        StaTest.Run(
            () =>
            {
                var preview = new RecordingPreviewService();
                var view = new WallpaperPreviewView(preview)
                {
                    MediaReference = new MediaReference
                    {
                        MediaId = Guid.CreateVersion7(),
                        SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
                        SourceIdentifier = "123456",
                        LastKnownKind = MediaKind.None,
                    },
                };

                view.RaiseEvent(
                    new RoutedEventArgs(FrameworkElement.LoadedEvent, view));

                Assert.Equal(
                    Visibility.Visible,
                    FindElement(view, "UnavailablePreview").Visibility);
                Assert.Empty(preview.AcquiredReferences);
                Assert.Equal(0, preview.PathAcquireCount);
                view.ReleaseMedia();
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedProviderFailuresShowUnavailableState(bool rendererUnavailable)
    {
        StaTest.Run(
            () =>
            {
                var descriptor = new WallpaperSourceDescriptor(
                    MediaSourceKind.WallpaperEngineWorkshopProject,
                    "123456",
                    "Workshop scene",
                    WallpaperContentKind.Scene,
                    WallpaperDeliveryKind.WallpaperEngineWindow,
                    WallpaperDeliveryCapabilities.DynamicFrames);
                Exception failure = rendererUnavailable
                    ? new WallpaperRendererUnavailableException(descriptor)
                    : new WallpaperSourceCapabilityException(
                        "The provider did not expose direct media capability.");
                var preview = new ThrowingPreviewService(failure);
                var view = new WallpaperPreviewView(preview)
                {
                    MediaReference = new MediaReference
                    {
                        MediaId = Guid.CreateVersion7(),
                        SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
                        SourceIdentifier = "123456",
                        LastKnownKind = MediaKind.Video,
                    },
                };

                view.RaiseEvent(
                    new RoutedEventArgs(FrameworkElement.LoadedEvent, view));

                StaTest.PumpUntil(() => FindElement(view, "UnavailablePreview").Visibility == Visibility.Visible);
                Assert.Equal(
                    Visibility.Visible,
                    FindElement(view, "UnavailablePreview").Visibility);
                view.ReleaseMedia();
            });
    }

    [Fact]
    public void PreviewHost_FillsItsParentAndMaximizesTheVisibleCanvas()
    {
        StaTest.Run(
            () =>
            {
                AssertParentLayout(
                    ArrangePreviewInParent(width: 871, height: 290));
                AssertParentLayout(
                    ArrangePreviewInParent(width: 1458, height: 746));
                AssertParentLayout(
                    ArrangePreviewInParent(width: 592, height: 120));
            });
    }

    [Fact]
    public void PreviewCard_UsesOneUniformScaleAtEveryWindowSize()
    {
        StaTest.Run(
            () =>
            {
                var normal = ArrangePreview(width: 1000, height: 300);
                var fullscreen = ArrangePreview(width: 1500, height: 500);
                var minimum = ArrangePreview(width: 592, height: 120);

                AssertSnapshot(normal);
                AssertSnapshot(fullscreen);
                AssertSnapshot(minimum);

                Assert.True(
                    fullscreen.BadgeBounds.Width > normal.BadgeBounds.Width,
                    "The simulated Codex badge should grow when the preview grows.");
            });
    }

    [Fact]
    public void SurfaceMinimumHeight_IsAppliedToTheOuterPreviewHost()
    {
        StaTest.Run(
            () =>
            {
                var view = new WallpaperPreviewView
                {
                    SurfaceMinimumHeight = 120,
                };
                view.Measure(
                    new Size(
                        WallpaperPreviewView.PreviewDesignWidth,
                        WallpaperPreviewView.PreviewDesignHeight));
                view.Arrange(
                    new Rect(
                        0,
                        0,
                        WallpaperPreviewView.PreviewDesignWidth,
                        WallpaperPreviewView.PreviewDesignHeight));
                view.UpdateLayout();

                var host = FindElement(view, "PreviewHost");
                var card = FindElement(view, "PreviewCard");
                var surface = FindElement(view, "PreviewSurface");

                Assert.Equal(120, host.MinHeight);
                Assert.IsType<Border>(card);
                Assert.Equal(
                    WallpaperPreviewView.PreviewDesignWidth,
                    card.Width);
                Assert.Equal(
                    WallpaperPreviewView.PreviewDesignHeight,
                    card.Height);
                Assert.Equal(card.Width, surface.ActualWidth);
                Assert.Equal(card.Height, surface.ActualHeight);
            });
    }

    [Fact]
    public void PreviewViewbox_PreservesLogicalPointerCoordinates()
    {
        StaTest.Run(
            () =>
            {
                var view = new WallpaperPreviewView
                {
                    SurfaceMinimumHeight = 220,
                };
                view.Measure(new Size(1500, 500));
                view.Arrange(new Rect(0, 0, 1500, 500));
                view.UpdateLayout();

                var host = FindElement(view, "PreviewHost");
                var focusSurface =
                    FindElement(view, "FocusInteractionSurface");
                var logicalPoint = new Point(
                    focusSurface.ActualWidth * 0.3,
                    focusSurface.ActualHeight * 0.7);
                var transform = focusSurface.TransformToAncestor(host);
                var projectedPoint = transform.Transform(logicalPoint);
                var inverse = Assert.IsAssignableFrom<GeneralTransform>(
                    transform.Inverse);
                var recoveredPoint = inverse.Transform(projectedPoint);

                Assert.Equal(logicalPoint.X, recoveredPoint.X, precision: 6);
                Assert.Equal(logicalPoint.Y, recoveredPoint.Y, precision: 6);
            });
    }

    private static PreviewLayoutSnapshot ArrangePreview(
        double width,
        double height)
    {
        var view = new WallpaperPreviewView
        {
            SurfaceMinimumHeight = width < 960 ? 120 : 220,
        };
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();

        var host = FindElement(view, "PreviewHost");
        var card = FindElement(view, "PreviewCard");
        var surface = FindElement(view, "PreviewSurface");
        var badge = FindElement(view, "CodexBadge");
        var cardBounds = GetBounds(card, host);
        var surfaceBounds = GetBounds(surface, host);
        var badgeBounds = GetBounds(badge, host);

        return new PreviewLayoutSnapshot(
            host.RenderSize,
            card.RenderSize,
            cardBounds,
            surface.RenderSize,
            surfaceBounds,
            badge.RenderSize,
            badgeBounds);
    }

    private static ParentLayoutSnapshot ArrangePreviewInParent(
        double width,
        double height)
    {
        var parent = new Grid();
        var view = new WallpaperPreviewView
        {
            SurfaceMinimumHeight = width < 960 ? 120 : 220,
        };
        parent.Children.Add(view);
        parent.Measure(new Size(width, height));
        parent.Arrange(new Rect(0, 0, width, height));
        parent.UpdateLayout();

        var host = FindElement(view, "PreviewHost");
        var card = FindElement(view, "PreviewCard");
        var surface = FindElement(view, "PreviewSurface");
        return new ParentLayoutSnapshot(
            parent.RenderSize,
            GetBounds(host, parent),
            GetBounds(card, parent),
            GetBounds(surface, parent));
    }

    private static void AssertParentLayout(ParentLayoutSnapshot snapshot)
    {
        Assert.Equal(
            new Rect(snapshot.ParentSize),
            snapshot.HostBounds);
        var expectedScale = Math.Min(
            snapshot.ParentSize.Width /
            WallpaperPreviewView.PreviewDesignWidth,
            snapshot.ParentSize.Height /
            WallpaperPreviewView.PreviewDesignHeight);
        Assert.Equal(
            WallpaperPreviewView.PreviewDesignWidth * expectedScale,
            snapshot.CardBounds.Width,
            precision: 6);
        Assert.Equal(
            WallpaperPreviewView.PreviewDesignHeight * expectedScale,
            snapshot.CardBounds.Height,
            precision: 6);
        AssertRectEqual(snapshot.CardBounds, snapshot.SurfaceBounds);
        Assert.Equal(
            snapshot.CardBounds.Left,
            snapshot.ParentSize.Width - snapshot.CardBounds.Right,
            precision: 6);
        Assert.Equal(
            snapshot.CardBounds.Top,
            snapshot.ParentSize.Height - snapshot.CardBounds.Bottom,
            precision: 6);
    }

    private static void AssertSnapshot(PreviewLayoutSnapshot snapshot)
    {
        Assert.Equal(
            WallpaperPreviewView.PreviewDesignWidth,
            snapshot.LogicalCardSize.Width);
        Assert.Equal(
            WallpaperPreviewView.PreviewDesignHeight,
            snapshot.LogicalCardSize.Height);
        Assert.Equal(
            snapshot.LogicalCardSize,
            snapshot.LogicalSurfaceSize);
        AssertRectEqual(snapshot.CardBounds, snapshot.SurfaceBounds);
        Assert.Equal(
            snapshot.CardBounds.Width / snapshot.LogicalCardSize.Width,
            snapshot.CardBounds.Height / snapshot.LogicalCardSize.Height,
            precision: 6);
        Assert.Equal(
            snapshot.CardBounds.Left,
            snapshot.HostSize.Width - snapshot.CardBounds.Right,
            precision: 6);
        Assert.Equal(
            snapshot.CardBounds.Top,
            snapshot.HostSize.Height - snapshot.CardBounds.Bottom,
            precision: 6);
        Assert.True(snapshot.CardBounds.Left >= -0.001);
        Assert.True(snapshot.CardBounds.Top >= -0.001);
        Assert.True(snapshot.CardBounds.Right <= snapshot.HostSize.Width + 0.001);
        Assert.True(snapshot.CardBounds.Bottom <= snapshot.HostSize.Height + 0.001);
        Assert.Equal(
            snapshot.CardScale,
            snapshot.BadgeScale,
            precision: 6);
    }

    private static void AssertRectEqual(Rect expected, Rect actual)
    {
        Assert.Equal(expected.X, actual.X, precision: 6);
        Assert.Equal(expected.Y, actual.Y, precision: 6);
        Assert.Equal(expected.Width, actual.Width, precision: 6);
        Assert.Equal(expected.Height, actual.Height, precision: 6);
    }

    private static FrameworkElement FindElement(
        FrameworkElement view,
        string name) =>
        Assert.IsAssignableFrom<FrameworkElement>(view.FindName(name));

    private static Rect GetBounds(
        FrameworkElement element,
        Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(
            new Rect(element.RenderSize));

    private sealed record PreviewLayoutSnapshot(
        Size HostSize,
        Size LogicalCardSize,
        Rect CardBounds,
        Size LogicalSurfaceSize,
        Rect SurfaceBounds,
        Size LogicalBadgeSize,
        Rect BadgeBounds)
    {
        public double CardScale => CardBounds.Width / LogicalCardSize.Width;

        public double BadgeScale => BadgeBounds.Width / LogicalBadgeSize.Width;
    }

    private sealed record ParentLayoutSnapshot(
        Size ParentSize,
        Rect HostBounds,
        Rect CardBounds,
        Rect SurfaceBounds);

    private sealed class RecordingPreviewService : ISafeMediaPreviewService
    {
        public List<MediaReference> AcquiredReferences { get; } = [];

        public int PathAcquireCount { get; private set; }

        public bool LeaseDisposed { get; private set; }

        public ISafeMediaPreviewLease Acquire(MediaReference reference)
        {
            AcquiredReferences.Add(reference.Snapshot());
            return new RecordingPreviewLease(
                () => LeaseDisposed = true);
        }

        public ISafeMediaPreviewLease Acquire(string mediaPath)
        {
            _ = mediaPath;
            PathAcquireCount++;
            throw new InvalidOperationException(
                "Provider identifiers must not use the local-path preview overload.");
        }

        public bool IsAvailable(MediaReference reference)
        {
            _ = reference;
            return true;
        }

        public bool IsAvailable(string mediaPath)
        {
            _ = mediaPath;
            return true;
        }
    }

    private sealed class ThrowingPreviewService(Exception failure)
        : ISafeMediaPreviewService
    {
        public ISafeMediaPreviewLease Acquire(MediaReference reference)
        {
            _ = reference;
            throw failure;
        }

        public ISafeMediaPreviewLease Acquire(string mediaPath)
        {
            _ = mediaPath;
            throw failure;
        }

        public bool IsAvailable(MediaReference reference)
        {
            _ = reference;
            return false;
        }

        public bool IsAvailable(string mediaPath)
        {
            _ = mediaPath;
            return false;
        }
    }

    private sealed class RecordingPreviewLease(Action onDispose)
        : ISafeMediaPreviewLease
    {
        private bool _isDisposed;

        public MediaFileMetadata Metadata { get; } =
            new(MediaFormat.Mp4, MediaKind.Video, "video/mp4", 128);

        public BitmapSource LoadBitmap(int decodePixelWidth)
        {
            _ = decodePixelWidth;
            throw new InvalidOperationException();
        }

        public Uri CreateVideoSource() =>
            new("file:///C:/resolved/workshop-preview.mp4");

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            onDispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
