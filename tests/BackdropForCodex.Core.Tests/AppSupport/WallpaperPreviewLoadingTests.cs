using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

[Collection("Wpf")]
public sealed class WallpaperPreviewLoadingTests
{
    [Fact]
    public void DirectPreviewReadsOffThreadSkipsObsoleteRequestsAndNeverPublishesAfterRelease()
    {
        StaTest.Run(() =>
        {
            var dispatcherThread = Environment.CurrentManagedThreadId;
            using var reads = new PreviewReads(dispatcherThread);
            var view = new WallpaperPreviewView(reads) { MediaReference = Reference(1) };
            var window = new Window
            {
                Content = view,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Width = 400,
                Height = 240,
            };
            try
            {
                window.Show();
                StaTest.PumpUntil(() => !reads.Requests.IsEmpty);
                var first = Assert.Single(reads.Requests);
                Assert.NotEqual(dispatcherThread, first.Thread);
                Assert.False(view.HasMediaPreview);
                Assert.False(view.EmptyPreview.IsVisible);
                view.MediaReference = Reference(2);
                Pump();
                view.MediaReference = Reference(3);
                Pump();
                Assert.Single(reads.Requests);
                reads.Ready.Set();
                StaTest.PumpUntil(() => view.HasMediaPreview);
                var image = Assert.IsAssignableFrom<BitmapSource>(view.ImagePreview.Source);
                Assert.True(image.IsFrozen);
                var pixel = new byte[4];
                image.CopyPixels(pixel, 4, 0);
                Assert.Equal(3, pixel[0]);
                Assert.Equal([1, 3], reads.Requests.Select(item => item.Id));
                Assert.Equal(2, reads.Closed);
                Assert.False(reads.DecodedOnUi);
                Assert.Equal(1600, reads.MaxSide);

                reads.Ready.Reset();
                view.MediaReference = Reference(4);
                StaTest.PumpUntil(() => reads.Requests.Count == 3);
                view.ReleaseMedia();
                reads.Ready.Set();
                StaTest.PumpUntil(() => reads.Closed == 3);
                Pump();
                Assert.False(view.HasMediaPreview);
                Assert.Null(view.ImagePreview.Source);
                Assert.Null(view.VideoPreview.Source);
            }
            finally
            {
                reads.Ready.Set();
                window.Close();
            }
        });
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static MediaReference Reference(int index) => new()
    {
        MediaId = Guid.CreateVersion7(),
        SourceKind = MediaSourceKind.LocalFile,
        SourceIdentifier = $@"C:\Gallery\{index}.png",
        LastKnownKind = MediaKind.Image,
    };

    private sealed class PreviewReads(int dispatcherThread) : ISafeMediaPreviewService, IDisposable
    {
        public ConcurrentQueue<(int Id, int Thread)> Requests { get; } = new();
        public ManualResetEventSlim Ready { get; } = new();
        public bool DecodedOnUi { get; private set; }
        public int MaxSide { get; private set; }
        public int Closed => Volatile.Read(ref _closed);
        private int _closed;

        public ISafeMediaPreviewLease Acquire(MediaReference reference)
        {
            var id = int.Parse(Path.GetFileNameWithoutExtension(reference.SourceIdentifier),
                System.Globalization.CultureInfo.InvariantCulture);
            var thread = Environment.CurrentManagedThreadId;
            Requests.Enqueue((id, thread));
            if (thread != dispatcherThread && !Ready.Wait(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException();
            }

            return new Lease(this, (byte)id);
        }

        public ISafeMediaPreviewLease Acquire(string mediaPath) => throw new NotSupportedException();
        public bool IsAvailable(MediaReference reference) => true;
        public bool IsAvailable(string mediaPath) => true;
        public void Dispose() => Ready.Dispose();

        private sealed class Lease(PreviewReads reads, byte id) : ISafeMediaPreviewLease
        {
            public MediaFileMetadata Metadata { get; } =
                new(MediaFormat.Png, MediaKind.Image, "image/png", 16, 1, 1);

            public BitmapSource LoadBitmap(int decodePixelWidth)
            {
                reads.MaxSide = decodePixelWidth;
                reads.DecodedOnUi |= Environment.CurrentManagedThreadId == reads.DispatcherThread;
                var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                    new byte[] { id, 0, 0, 255 }, 4);
                image.Freeze();
                return image;
            }

            public Uri CreateVideoSource() => throw new NotSupportedException();
            public void Dispose() => Interlocked.Increment(ref reads._closed);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }

        private int DispatcherThread => dispatcherThread;
    }
}
