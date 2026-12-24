using System.Reflection;
using System.Text.Json;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using PuppeteerSharp;
using Xunit;

namespace BackdropForCodex.Core.Tests.Dynamic;

public sealed class PuppeteerEncodedWallpaperPageSinkTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedTransfer_DetachesWithoutSendingTheFinalAppend(bool cancel)
    {
        var (page, transfer) = CreatePage();
        await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
        using var stop = new CancellationTokenSource();
        var segment = new EncodedWallpaperSegment(
            1, 1, EncodedWallpaperSegmentKind.Media, true, new byte[2 * 1024 * 1024 + 3]);

        var append = sink.AppendAsync(segment, stop.Token);
        try
        {
            // An interrupted caller may leave while the second write is still
            // in flight. Detach as soon as the underlying call finishes.
            var started = await Task.WhenAny(transfer.Started.Task, append).WaitAsync(TimeSpan.FromSeconds(5));
            if (started == append)
            {
                await append;
                Assert.Fail("Expected the second transfer before the final append.");
            }

            Assert.False(append.IsCompleted);
            Assert.False(transfer.Released.Task.IsCompleted);
            Assert.Equal(2, transfer.Lengths.Count);
            Assert.All(transfer.Lengths, length =>
            {
                Assert.InRange(length, 1, 144 * 1024);
                Assert.Equal(0, length % 3);
            });
            Assert.True(transfer.Lengths.Sum() < segment.Payload.Length);
            if (cancel)
            {
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => append.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(transfer.Released.Task.IsCompleted);
            }
            else
            {
                transfer.Response.SetException(new IOException("Connection closed during transfer."));
                await Assert.ThrowsAsync<IOException>(() => append);
            }
        }
        finally
        {
            transfer.Response.TrySetResult(JsonSerializer.SerializeToElement(new { }));
        }

        await transfer.Released.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, transfer.Lengths.Count);
        Assert.Equal(1, transfer.ReleaseCount);
        Assert.Equal(0, transfer.AppendCount);
    }

    [Theory]
    [InlineData("not-node", 0)]
    [InlineData("unbound", 0)]
    [InlineData("short", 1)]
    [InlineData("exception", 1)]
    public async Task InvalidTransferStopsBeforePublicationAndDetaches(string error, int writeCount)
    {
        var (page, transfer) = CreatePage();
        transfer.Error = error;
        await using var sink = new PuppeteerEncodedWallpaperPageSink(page);
        var segment = new EncodedWallpaperSegment(
            1, 1, EncodedWallpaperSegmentKind.Media, true, new byte[2048]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sink.AppendAsync(segment));
        Assert.Equal(writeCount, transfer.Lengths.Count);
        Assert.Equal(1, transfer.ReleaseCount);
        Assert.Equal(0, transfer.AppendCount);
    }

    private static (IPage Page, TransferProxy Transfer) CreatePage()
    {
        var page = DispatchProxy.Create<IPage, TransferProxy>();
        var session = DispatchProxy.Create<ICDPSession, TransferProxy>();
        ((TransferProxy)(object)page).Session = session;
        return (page, (TransferProxy)(object)session);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1852:Seal internal types",
        Justification = "DispatchProxy requires a non-sealed proxy base type.")]
    private class TransferProxy : DispatchProxy
    {
        public ICDPSession? Session { get; set; }

        internal string? Error { get; set; }

        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<JsonElement> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal List<int> Lengths { get; } = [];

        internal int AppendCount { get; private set; }

        internal int ReleaseCount { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IPage.CreateCDPSessionAsync):
                    return Task.FromResult(Session!);
                case nameof(ICDPSession.DetachAsync):
                    ReleaseCount++;
                    Released.TrySetResult();
                    return Task.CompletedTask;
                case nameof(ICDPSession.SendAsync):
                    return Send(Assert.IsType<string>(args![0]), args[1]!);
                default:
                    throw new InvalidOperationException($"Unexpected operation {targetMethod?.Name}.");
            }
        }

        private Task<JsonElement> Send(string method, object args)
        {
            static Task<JsonElement> Reply(object value) => Task.FromResult(JsonSerializer.SerializeToElement(value));
            var command = JsonSerializer.SerializeToElement(args);
            switch (method)
            {
                case "Runtime.evaluate":
                    Assert.True(command.GetProperty("expression").GetString()!.Length < 4096);
                    return Reply(new { result = new { subtype = Error == "not-node" ? "array" : "node", objectId = "own" } });
                case "DOM.getDocument":
                    Assert.Equal(0, command.GetProperty("depth").GetInt32());
                    return Reply(new { root = new { nodeType = 9 } });
                case "DOM.requestNode":
                    Assert.Equal("own", command.GetProperty("objectId").GetString());
                    return Reply(new { nodeId = Error == "unbound" ? 0 : 3 });
                case "DOM.setNodeValue":
                    Assert.Equal(3, command.GetProperty("nodeId").GetInt32());
                    Lengths.Add(command.GetProperty("value").GetBytesFromBase64().Length);
                    if (Lengths.Count == 2)
                    {
                        Started.TrySetResult();
                        return Response.Task;
                    }

                    return Reply(new { });
                case "Runtime.callFunctionOn":
                    Assert.Equal("own", command.GetProperty("objectId").GetString());
                    if (command.GetProperty("functionDeclaration").GetString() ==
                        EncodedStreamInjectionScriptModule.ReadPartFunction)
                    {
                        return Error == "exception"
                            ? Reply(new { exceptionDetails = new { } })
                            : Reply(new { result = new { value = Lengths.Sum() - (Error == "short" ? 1 : 0) } });
                    }

                    AppendCount++;
                    throw new InvalidOperationException("An interrupted segment must not reach the player.");
                default:
                    throw new InvalidOperationException($"Unexpected command {method}.");
            }
        }
    }
}
