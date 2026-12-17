using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
public sealed class MediaThumbnailLoadingTests
{
    [Fact]
    public void VisibleCardsFollowSourceChangesAndDetachedCardsDoNotRefresh()
    {
        StaTest.Run(() =>
        {
            var root = Directory.CreateTempSubdirectory("Backdrop-thumbnail-refresh-");
            var file = Path.Combine(root.FullName, "test.png");
            var thumbnail = new MediaThumbnail { LocalPath = file };
            var window = new Window
            {
                Content = thumbnail,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Width = 160,
                Height = 90,
            };
            try
            {
                WritePixel(40);
                window.Show();
                WaitFor(() => ReadPixel() == 40);
                WritePixel(210);
                MediaThumbnailInvalidationHub.InvalidateSource(file);
                WaitFor(() => ReadPixel() == 210);
                window.Content = null;
                Pump();
                Assert.False(thumbnail.HasImage);
                MediaThumbnailInvalidationHub.InvalidateSource(file);
                Pump();
                Assert.False(thumbnail.HasImage);
            }
            finally
            {
                window.Close();
                root.Delete(recursive: true);
            }

            void WritePixel(byte blue)
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(
                    1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { blue, 0, 0, 255 }, 4)));
                using var output = File.Create(file);
                png.Save(output);
            }

            int ReadPixel()
            {
                if (!thumbnail.HasImage || thumbnail.ActualWidth < 8 || thumbnail.ActualHeight < 8)
                {
                    return -1;
                }

                var target = new RenderTargetBitmap(12, 12, 96, 96, PixelFormats.Pbgra32);
                target.Render(thumbnail);
                var pixel = new byte[4];
                target.CopyPixels(new Int32Rect(7, 7, 1, 1), pixel, 4, 0);
                return pixel[0];
            }
        });
    }

    [Fact]
    public void RecyclingAndHidingACardCancelItsReadAndDiscardLateResults()
    {
        StaTest.Run(() =>
        {
            var reads = new ThumbnailReads();
            var loader = new MediaThumbnailLoader(reads, AppWallpaperSources.Preview);
            var thumbnail = new MediaThumbnail(loader) { Reference = Reference(1) };
            var window = new Window
            {
                Content = thumbnail,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
                Width = 240,
                Height = 135,
            };
            try
            {
                window.Show();
                WaitFor(() => reads.Calls.Count == 1);
                var first = Assert.Single(reads.Calls);
                Assert.NotEqual(Environment.CurrentManagedThreadId, first.ThreadId);
                thumbnail.Reference = Reference(2);
                thumbnail.Reference = Reference(3);
                WaitFor(() => reads.Calls.Count == 2);
                Assert.True(first.Token.IsCancellationRequested);
                var current = reads.Calls.Last();
                Assert.Equal("3", current.Id);
                first.Complete();
                Pump();
                Assert.False(thumbnail.HasImage);

                thumbnail.Visibility = Visibility.Collapsed;
                Assert.True(current.Token.IsCancellationRequested);
                current.Complete();
                Pump();
                Assert.False(thumbnail.HasImage);
                thumbnail.Visibility = Visibility.Visible;
                WaitFor(() => reads.Calls.Count == 3);
                reads.Calls.Last().Complete();
                WaitFor(() => thumbnail.HasImage);
                window.Content = null;
                WaitFor(() => !thumbnail.HasImage);
            }
            finally
            {
                window.Close();
                foreach (var call in reads.Calls)
                {
                    call.Complete();
                }
            }
        });
    }

    [Fact]
    public async Task APageOfQueuedReadsCanBeDroppedBeforeTheyReachTheProvider()
    {
        var reads = new ThumbnailReads();
        var loader = new MediaThumbnailLoader(reads, AppWallpaperSources.Preview);
        using var stop = new CancellationTokenSource();
        var requests = Enumerable.Range(1, 64)
            .Select(index => loader.LoadAsync(Reference(index), null, stop.Token)).ToArray();
        try
        {
            await reads.Saturated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(MediaThumbnailLoader.ParallelReads, reads.Calls.Count);
        }
        finally
        {
            await stop.CancelAsync();
            foreach (var call in reads.Calls)
            {
                call.Complete();
            }
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(requests));
        Assert.All(requests, request => Assert.True(request.IsCanceled));
        Assert.Equal(MediaThumbnailLoader.ParallelReads, reads.Calls.Count);
    }

    [Fact]
    public async Task CancelingQueuedVideosSkipsTheirLeasesAndKeepsAnActiveReadOutOfTheCache()
    {
        using var preview = new BlockedVideo();
        using var stop = new CancellationTokenSource();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        var request = LocalVideoThumbnailCache.LoadAsync(path, preview, stop.Token);
        try
        {
            await preview.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queued = Enumerable.Range(0, 50)
                .Select(_ => LocalVideoThumbnailCache.LoadAsync(path, preview, stop.Token)).ToArray();
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.All(queued, pending => Assert.True(pending.IsCanceled));
            Assert.Equal(1, preview.Opens);
        }
        finally
        {
            preview.Release.Set();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(1, preview.Closed);
        Assert.Null(await LocalVideoThumbnailCache.LoadAsync(path, preview));
        Assert.Equal(2, preview.Opens);
        Assert.Equal(2, preview.Closed);
    }

    private static MediaReference Reference(int id) => new()
    {
        MediaId = Guid.CreateVersion7(),
        SourceKind = MediaSourceKind.WallpaperEngineWorkshopProject,
        SourceIdentifier = id.ToString(CultureInfo.InvariantCulture),
    };

    private static void WaitFor(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(3))
        {
            Pump();
            Thread.Yield();
        }

        Assert.True(condition());
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private sealed record Read(string Id, int ThreadId, CancellationToken Token)
    {
        public TaskCompletionSource<BitmapSource?> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete()
        {
            var image = BitmapSource.Create(
                1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 20, 30, 40, 255 }, 4);
            image.Freeze();
            Result.TrySetResult(image);
        }
    }

    private sealed class ThumbnailReads : IWallpaperThumbnailPreviewService
    {
        public ConcurrentQueue<Read> Calls { get; } = new();

        public TaskCompletionSource Saturated { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<BitmapSource?> LoadAsync(
            MediaReference reference,
            int decodePixelWidth,
            CancellationToken cancellationToken = default)
        {
            var call = new Read(reference.SourceIdentifier, Environment.CurrentManagedThreadId, cancellationToken);
            Calls.Enqueue(call);
            if (Calls.Count == MediaThumbnailLoader.ParallelReads)
            {
                Saturated.TrySetResult();
            }

            return call.Result.Task;
        }
    }

    private sealed class BlockedVideo : ISafeMediaPreviewService, IDisposable
    {
        private int _opens;
        private int _closed;

        public ManualResetEventSlim Release { get; } = new();

        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Opens => Volatile.Read(ref _opens);

        public int Closed => Volatile.Read(ref _closed);

        public ISafeMediaPreviewLease Acquire(string mediaPath)
        {
            Interlocked.Increment(ref _opens);
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(8)))
            {
                throw new TimeoutException();
            }

            return new Lease(this);
        }

        public ISafeMediaPreviewLease Acquire(MediaReference reference) => throw new NotSupportedException();

        public bool IsAvailable(MediaReference reference) => false;

        public bool IsAvailable(string mediaPath) => false;

        public void Dispose() => Release.Dispose();

        private sealed class Lease(BlockedVideo owner) : ISafeMediaPreviewLease
        {
            public MediaFileMetadata Metadata { get; } =
                new(MediaFormat.Png, MediaKind.Image, "image/png", 1, 1, 1);

            public BitmapSource LoadBitmap(int decodePixelWidth) => throw new NotSupportedException();

            public Uri CreateVideoSource() => throw new NotSupportedException();

            public void Dispose() => Interlocked.Increment(ref owner._closed);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
