using System.Reflection;
using BackdropForCodex.Core.Dynamic;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Dynamic;

public sealed class PuppeteerEncodedWallpaperPageSinkTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedTransfer_ReleasesTheHandleWithoutSendingTheFinalAppend(bool cancel)
    {
        var page = DispatchProxy.Create<IPage, TransferProxy>();
        var handle = DispatchProxy.Create<IJSHandle, TransferProxy>();
        var first = (TransferProxy)(object)page;
        var next = (TransferProxy)(object)handle;
        first.Handle = handle;
        await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
        using var stop = new CancellationTokenSource();
        var segment = new EncodedWallpaperSegment(
            1, 1, EncodedWallpaperSegmentKind.Media, true, new byte[2 * 1024 * 1024 + 3]);

        var append = sink.AppendAsync(segment, stop.Token);
        try
        {
            // The second CDP round trip is still in flight. A cancelled caller can
            // leave immediately, but the handle must remain alive until it returns.
            await next.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(append.IsCompleted);
            Assert.False(next.Released.Task.IsCompleted);
            Assert.True(first.Length > 0 && next.Length > 0);
            Assert.True(first.Length + next.Length < segment.Payload.Length);
            Assert.Equal(0, first.Length % 3);
            Assert.Equal(0, next.Length % 3);

            if (cancel)
            {
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => append.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(next.Released.Task.IsCompleted);
            }
            else
            {
                next.Response.SetException(new IOException("Connection closed during transfer."));
                await Assert.ThrowsAsync<IOException>(() => append);
            }
        }
        finally
        {
            next.Response.TrySetResult(2);
        }

        await next.Released.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, next.TransferCount);
        Assert.Equal(1, next.ReleaseCount);
        Assert.Equal(0, first.AppendCount);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1852:Seal internal types",
        Justification = "DispatchProxy requires a non-sealed proxy base type.")]
    private class TransferProxy : DispatchProxy
    {
        public IJSHandle? Handle { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<int> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Length { get; private set; }

        public int TransferCount { get; private set; }

        public int AppendCount { get; private set; }

        public int ReleaseCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IJSHandle.DisposeAsync):
                    ReleaseCount++;
                    Released.TrySetResult();
                    return ValueTask.CompletedTask;
                case nameof(IPage.EvaluateFunctionAsync) when Handle is not null:
                    AppendCount++;
                    throw new InvalidOperationException("An interrupted segment must not reach the player.");
                case nameof(IPage.EvaluateFunctionHandleAsync):
                case nameof(IJSHandle.EvaluateFunctionAsync):
                    var arguments = Assert.IsType<object[]>(args![1]);
                    Length = Assert.IsType<ReadOnlyMemory<byte>>(Assert.Single(arguments)).Length;
                    TransferCount++;
                    Started.TrySetResult();
                    return Handle is null ? Response.Task : Task.FromResult(Handle);
                default:
                    throw new InvalidOperationException($"Unexpected operation {targetMethod?.Name}.");
            }
        }
    }
}
