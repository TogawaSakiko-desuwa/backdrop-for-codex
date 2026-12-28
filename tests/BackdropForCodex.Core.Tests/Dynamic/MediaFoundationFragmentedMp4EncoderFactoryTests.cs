using System.Runtime.InteropServices;
using BackdropForCodex.Core.Dynamic;
using Xunit;

namespace BackdropForCodex.Core.Tests.Dynamic;

public sealed class MediaFoundationFragmentedMp4EncoderFactoryTests
{
    [Fact]
    public void TransientActivationErrorsDoNotPermanentlyDowngradeTheHardwareTier()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var format = H264StreamFormat.For(1920, 1080, 30);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var attempts = new List<bool>();
            var busy = Marshal.GetExceptionForHR(unchecked((int)0x887A000A), -1); // DXGI_ERROR_WAS_STILL_DRAWING
            Assert.IsType<COMException>(busy);
            Assert.Throws<COMException>(() =>
                factory.CreateUnpreparedWriter<bool>(format, factory.Mode, failedPrefetch: false, continuous =>
                {
                    attempts.Add(continuous);
                    throw busy;
                }));
            Assert.Equal([true, false], attempts);
        }

        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.Mode);
        Assert.True(factory.CreateUnpreparedWriter(format, factory.Mode, false, continuous => continuous));
    }

    [Fact]
    public void PlainStartupCanRecoverAndOnlyRepeatedConfigurationFailuresAdvanceTheMode()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var format = H264StreamFormat.For(1920, 1080, 30);
        static bool Create(bool continuous) => continuous ? throw new NotSupportedException() : true;
        Assert.True(factory.CreateUnpreparedWriter(format, factory.Mode, failedPrefetch: false, Create));
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.Mode);
        Assert.Throws<DynamicWallpaperUnavailableException>(() =>
            factory.CreateUnpreparedWriter(format, factory.Mode, failedPrefetch: true, Create));
        Assert.Equal(MediaFoundationEncodingMode.RequestKeyFrames, factory.Mode);

        var fallback = H264StreamFormat.For(1280, 720, 15);
        Assert.False(factory.CreateUnpreparedWriter(fallback, factory.Mode, false, continuous => continuous));
    }

    [Fact]
    public void LateDriverFailuresCannotSkipTheSecondHardwareModeOrUndoAFallback()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.Mode);
        var failure = factory.RejectMode(MediaFoundationEncodingMode.FixedGop);
        Assert.Equal(DynamicWallpaperCapabilityReasonCode.EncodingFailed, failure.ReasonCode);
        _ = factory.RejectMode(MediaFoundationEncodingMode.FixedGop);
        Assert.Equal(MediaFoundationEncodingMode.RequestKeyFrames, factory.Mode);

        var rejected = new NotSupportedException();
        failure = factory.RejectMode(MediaFoundationEncodingMode.RequestKeyFrames, rejected);
        Assert.Equal(DynamicWallpaperCapabilityReasonCode.CodecUnavailable, failure.ReasonCode);
        Assert.Same(rejected, failure.InnerException);
        _ = factory.RejectMode(MediaFoundationEncodingMode.FixedGop);
        Assert.Equal(MediaFoundationEncodingMode.SystemEncoder, factory.Mode);
    }

    [Fact]
    public void SlowLiveHardwareLowersTheTierWithoutBlacklistingTheCodec()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var format = H264StreamFormat.For(2560, 1440, 60);
        var boundary = new MediaFoundationFragmentBoundaryState(60, isPrimary: true);
        for (var i = 0; i < 90; i++)
        {
            boundary.RecordFrame();
        }

        boundary.MarkLiveGroupPublished();
        Assert.Equal(30, boundary.PendingFrameCount);
        boundary.MarkFragmentPublished();
        var failure = factory.RepeatedGroupTimeout(
            MediaFoundationEncodingMode.FixedGop, format, boundary.HasPublishedLiveGroup);
        Assert.Equal(DynamicWallpaperCapabilityReasonCode.SustainedStreamBackpressure, failure.ReasonCode);
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.ModeFor(format.Level));

        boundary.ResetForCapturePause();
        Assert.False(boundary.HasPublishedLiveGroup);
    }

    [Fact]
    public void FinalizedFragmentsAloneDoNotProveThatALiveCutWorks()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var format = H264StreamFormat.For(2560, 1440, 60);
        var boundary = new MediaFoundationFragmentBoundaryState(60, isPrimary: true);
        for (var i = 0; i < 90; i++)
        {
            boundary.RecordFrame();
        }

        boundary.MarkFragmentPublished();
        var failure = factory.RepeatedGroupTimeout(
            MediaFoundationEncodingMode.FixedGop, format, boundary.HasPublishedLiveGroup);
        Assert.Equal(DynamicWallpaperCapabilityReasonCode.EncodingFailed, failure.ReasonCode);
        Assert.Equal(MediaFoundationEncodingMode.RequestKeyFrames, factory.ModeFor(format.Level));
    }

    [Fact]
    public void RejectingQuadHd60LeavesHardwareModesAvailableForLowerAvcLevels()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var quadHd60 = H264StreamFormat.For(2560, 1440, 60);
        _ = factory.RejectMode(MediaFoundationEncodingMode.FixedGop, level: quadHd60.Level);
        _ = factory.RejectMode(MediaFoundationEncodingMode.RequestKeyFrames, level: quadHd60.Level);

        Assert.Equal(MediaFoundationEncodingMode.SystemEncoder, factory.ModeFor(quadHd60.Level));
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.ModeFor(H264StreamFormat.For(2560, 1440, 30).Level));
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.ModeFor(H264StreamFormat.For(1920, 1080, 60).Level));
        Assert.Equal(MediaFoundationEncodingMode.FixedGop, factory.Mode);
    }

    [Fact]
    public async Task SystemEncoderLeavesThePrimaryTierToHardware()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        _ = factory.RejectMode(MediaFoundationEncodingMode.FixedGop);
        _ = factory.RejectMode(MediaFoundationEncodingMode.RequestKeyFrames);
        var profile = DynamicWallpaperRenderProfiles.Primary;
        var descriptor = new EncodedWallpaperStreamDescriptor(
            21, "video/mp4; codecs=\"avc1.640028\"", profile.Width, profile.Height, profile.FrameRate);

        var failure = await Assert.ThrowsAsync<DynamicWallpaperUnavailableException>(
            () => factory.StartAsync(descriptor).AsTask());
        Assert.Equal(DynamicWallpaperCapabilityReasonCode.CodecUnavailable, failure.ReasonCode);
    }

    [Theory]
    [InlineData(120, 240)]
    [InlineData(144, 144)]
    [InlineData(240, 240)]
    public void HighRefreshRatesFitTheNativeFragmentSampleLimit(int frameRate, int samples) =>
        Assert.Equal(samples, MediaFoundationFragmentCadence.GetSteadyStateFrameCount(
            frameRate,
            isPrimary: false));

    [Fact]
    public void EveryAdaptiveRenderProfileIsAcceptedByTheEncoderContract()
    {
        foreach (var profile in DynamicWallpaperRenderProfiles.InPreferenceOrder)
        {
            var descriptor = new EncodedWallpaperStreamDescriptor(
                generation: 41,
                "video/mp4; codecs=\"avc1.640028\"",
                profile.Width,
                profile.Height,
                profile.FrameRate);

            Assert.True(
                MediaFoundationFragmentedMp4EncoderFactory.IsSupportedProfile(descriptor),
                $"The {profile.Width}x{profile.Height}@{profile.FrameRate} profile was rejected.");
        }
    }

    [Theory]
    [InlineData(1920, 1080, 60, "64002a")]
    [InlineData(2560, 1440, 30, "640032")]
    [InlineData(2560, 1440, 60, "640033")]
    public void HighRateStreamsMustAdvertiseTheMatchingAvcLevel(
        int width, int height, int fps, string codec)
    {
        var valid = new EncodedWallpaperStreamDescriptor(
            41, $"video/mp4; codecs=\"avc1.{codec}\"", width, height, fps);
        var mismatched = new EncodedWallpaperStreamDescriptor(
            41, DynamicWallpaperActivationFactory.H264MimeType, width, height, fps);
        Assert.True(MediaFoundationFragmentedMp4EncoderFactory.IsSupportedProfile(valid));
        Assert.False(MediaFoundationFragmentedMp4EncoderFactory.IsSupportedProfile(mismatched));
    }

    [Fact]
    public void NonPresetRenderProfileIsAcceptedByTheEncoderContract()
    {
        var descriptor = new EncodedWallpaperStreamDescriptor(
            generation: 41,
            "video/mp4; codecs=\"avc1.640028\"",
            width: 640,
            height: 480,
            frameRate: 24);

        Assert.True(MediaFoundationFragmentedMp4EncoderFactory.IsSupportedProfile(descriptor));
    }

    [Fact]
    public void PauseResetDiscardsPendingFramesAndRestartsTheInitialCadence()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(
            frameRate: 15,
            isPrimary: false);

        for (var frame = 0; frame < 15; frame++)
        {
            Assert.Equal(frame == 14, boundary.RecordFrame());
        }

        boundary.ValidateFragmentForPublication(startsWithKeyFrame: true);
        boundary.MarkFragmentPublished();
        Assert.Equal(30, boundary.RequiredFrameCount);

        for (var frame = 0; frame < 7; frame++)
        {
            Assert.False(boundary.RecordFrame());
        }

        boundary.ResetForCapturePause();

        Assert.Equal(0, boundary.PendingFrameCount);
        Assert.Equal(15, boundary.RequiredFrameCount);
        for (var frame = 0; frame < 15; frame++)
        {
            Assert.Equal(frame == 14, boundary.RecordFrame());
        }
    }

    [Fact]
    public void LivePublicationKeepsFramesAlreadySubmittedForTheNextGroup()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(frameRate: 15, isPrimary: false);
        for (var frame = 0; frame < 15; frame++)
        {
            boundary.RecordFrame();
        }

        boundary.MarkFragmentPublished();
        for (var frame = 0; frame < 33; frame++)
        {
            Assert.Equal(frame >= 29, boundary.RecordFrame());
        }

        boundary.MarkLiveGroupPublished();
        Assert.Equal(3, boundary.PendingFrameCount);
        Assert.Throws<InvalidOperationException>(boundary.MarkLiveGroupPublished);
        for (var frame = 0; frame < 27; frame++)
        {
            Assert.Equal(frame == 26, boundary.RecordFrame());
        }

        boundary.MarkLiveGroupPublished();
        Assert.Equal(0, boundary.PendingFrameCount);
        boundary.ResetForCapturePause();
        Assert.Equal(15, boundary.RequiredFrameCount);
    }

    [Fact]
    public void PrimaryCanPublishItsFirstLiveGroupWithoutReopeningTheEncoder()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(frameRate: 30, isPrimary: true);
        for (var frame = 0; frame < 29; frame++)
        {
            Assert.False(boundary.RecordFrame());
        }

        Assert.Throws<InvalidOperationException>(boundary.MarkLiveGroupPublished);
        Assert.Throws<DynamicWallpaperUnavailableException>(() =>
            boundary.FlushPendingFragmentForCompletion(() => Assert.Fail("Incomplete first group.")));

        for (var frame = 0; frame < 4; frame++)
        {
            Assert.True(boundary.RecordFrame());
        }

        boundary.ValidateFragmentForPublication(startsWithKeyFrame: true);
        boundary.MarkLiveGroupPublished();
        Assert.Equal(3, boundary.PendingFrameCount);
        var tail = false;
        boundary.FlushPendingFragmentForCompletion(() => tail = true);
        Assert.True(tail);

        boundary.ResetForCapturePause();
        for (var frame = 0; frame < 30; frame++)
        {
            boundary.RecordFrame();
        }

        Assert.Throws<DynamicWallpaperUnavailableException>(() =>
            boundary.ValidateFragmentForPublication(startsWithKeyFrame: false));
        boundary.ValidateFragmentForPublication(startsWithKeyFrame: true);
        boundary.MarkLiveGroupPublished();
        Assert.Equal(0, boundary.PendingFrameCount);
    }

    [Fact]
    public void CompletionCanFlushAFullFirstGroupBeforeItsLiveCutArrives()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(frameRate: 60, isPrimary: true);
        for (var frame = 0; frame < 60; frame++)
        {
            boundary.RecordFrame();
        }

        var calls = 0;
        boundary.FlushPendingFragmentForCompletion(() => calls++);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void LowerTierRequiresItsShortInitialGroupBeforeLivePublication()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(frameRate: 15, isPrimary: false);
        for (var frame = 0; frame < 15; frame++)
        {
            boundary.RecordFrame();
        }

        Assert.Throws<InvalidOperationException>(boundary.MarkLiveGroupPublished);
        boundary.MarkFragmentPublished();
        Assert.Equal(30, boundary.RequiredFrameCount);
    }

    [Fact]
    public void AResumedFragmentMustStartWithANewKeyFrame()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(
            frameRate: 15,
            isPrimary: false);
        boundary.RecordFrame();
        boundary.ResetForCapturePause();
        for (var frame = 0; frame < 15; frame++)
        {
            boundary.RecordFrame();
        }

        var exception = Assert.Throws<DynamicWallpaperUnavailableException>(() =>
            boundary.ValidateFragmentForPublication(startsWithKeyFrame: false));

        Assert.Equal(
            DynamicWallpaperCapabilityReasonCode.EncodingFailed,
            exception.ReasonCode);
        boundary.ValidateFragmentForPublication(startsWithKeyFrame: true);
    }

    [Fact]
    public void CompleteRejectsAnIncompleteInitialFragmentBeforeItsPublishCallback()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(
            frameRate: 15,
            isPrimary: false);
        var publishCalls = 0;
        for (var frame = 0; frame < 14; frame++)
        {
            boundary.RecordFrame();
        }

        var exception = Assert.Throws<DynamicWallpaperUnavailableException>(() =>
            boundary.FlushPendingFragmentForCompletion(() => publishCalls++));

        Assert.Equal(
            DynamicWallpaperCapabilityReasonCode.EncodingFailed,
            exception.ReasonCode);
        Assert.Equal(0, publishCalls);
    }

    [Fact]
    public void CompleteMayPublishATerminalPartialOnlyAfterTheInitialFragment()
    {
        var boundary = new MediaFoundationFragmentBoundaryState(
            frameRate: 15,
            isPrimary: false);
        for (var frame = 0; frame < 15; frame++)
        {
            boundary.RecordFrame();
        }

        boundary.MarkFragmentPublished();
        for (var frame = 0; frame < 7; frame++)
        {
            boundary.RecordFrame();
        }

        var publishCalls = 0;
        boundary.FlushPendingFragmentForCompletion(() => publishCalls++);

        Assert.Equal(1, publishCalls);
    }

    [Fact]
    public void FallbackUsesOneSecondStartupThenTwoSecondSteadyFragments()
    {
        var initialFrameCount = MediaFoundationFragmentCadence.GetInitialFrameCount(
            frameRate: 15);
        var steadyStateFrameCount =
            MediaFoundationFragmentCadence.GetSteadyStateFrameCount(
                frameRate: 15,
                isPrimary: false);

        Assert.Equal(15, initialFrameCount);
        Assert.Equal(30, steadyStateFrameCount);
        Assert.True(MediaFoundationFragmentCadence.IsFragmentBoundary(
            completedFrameCount: 15,
            initialFrameCount,
            steadyStateFrameCount));
        Assert.False(MediaFoundationFragmentCadence.IsFragmentBoundary(
            completedFrameCount: 30,
            initialFrameCount,
            steadyStateFrameCount));
        Assert.True(MediaFoundationFragmentCadence.IsFragmentBoundary(
            completedFrameCount: 45,
            initialFrameCount,
            steadyStateFrameCount));
    }

    [Fact]
    public void PrimaryKeepsOneSecondFragmentsThroughout()
    {
        var initialFrameCount = MediaFoundationFragmentCadence.GetInitialFrameCount(
            frameRate: 30);
        var steadyStateFrameCount =
            MediaFoundationFragmentCadence.GetSteadyStateFrameCount(
                frameRate: 30,
                isPrimary: true);

        Assert.Equal(30, initialFrameCount);
        Assert.Equal(30, steadyStateFrameCount);
        Assert.True(MediaFoundationFragmentCadence.IsFragmentBoundary(
            completedFrameCount: 30,
            initialFrameCount,
            steadyStateFrameCount));
        Assert.True(MediaFoundationFragmentCadence.IsFragmentBoundary(
            completedFrameCount: 60,
            initialFrameCount,
            steadyStateFrameCount));
    }

    [Fact]
    public async Task ProbeReturnsATypedHardwareH264Capability()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();

        var capability = await factory.ProbeAsync();

        Assert.True(
            capability.IsAvailable ||
            capability.ReasonCode is
                DynamicWallpaperCapabilityReasonCode.UnsupportedOperatingSystem or
                DynamicWallpaperCapabilityReasonCode.HardwareEncoderUnavailable or
                DynamicWallpaperCapabilityReasonCode.CodecUnavailable);
    }

    [Fact]
    public async Task StartRejectsDimensionsUnsupportedByH264ChromaSampling()
    {
        var factory = new MediaFoundationFragmentedMp4EncoderFactory();
        var descriptor = new EncodedWallpaperStreamDescriptor(
            generation: 29,
            "video/mp4; codecs=\"avc1.640028\"",
            width: 641,
            height: 480,
            frameRate: 24);

        var exception = await Assert.ThrowsAsync<DynamicWallpaperUnavailableException>(
            () => factory.StartAsync(descriptor).AsTask());

        Assert.Equal(
            DynamicWallpaperCapabilityReasonCode.CodecUnavailable,
            exception.ReasonCode);
    }

    [Fact]
    public async Task QueuedEncoderOperationIsRejectedCleanlyWhenDisposalStarts()
    {
        var gate = new MediaFoundationEncoderOperationGate();
        var owner = new object();
        await gate.WaitAsync(owner);
        var queuedOperation = gate.WaitAsync(owner).AsTask();

        Assert.True(gate.TryBeginDispose());
        var disposal = gate.WaitForDisposalAsync().AsTask();
        gate.Release();

        await disposal.WaitAsync(TimeSpan.FromSeconds(1));
        gate.MarkDisposeCompleted();
        gate.Release();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => queuedOperation);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            gate.WaitAsync(owner).AsTask());
        Assert.False(gate.TryBeginDispose());
    }

    [Fact]
    public async Task NextFragmentWriterIsPreparedOffThePacedPathAndAdoptedForItsDevice()
    {
        var prefetch = new MediaFoundationFragmentWriterPrefetch<FakeFragmentWriter>();
        using var releaseBuild = new ManualResetEventSlim();
        var writer = new FakeFragmentWriter();
        var builds = 0;

        prefetch.Start(new nint(7), () =>
        {
            Interlocked.Increment(ref builds);
            releaseBuild.Wait();
            return writer;
        });

        Assert.True(prefetch.IsPending);
        var take = prefetch.TakeAsync(new nint(7)).AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(take.IsCompleted);

        releaseBuild.Set();

        Assert.Same(writer, await take.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, builds);
        Assert.Equal(0, writer.DisposeCount);
        Assert.False(prefetch.IsPending);
        Assert.Null(await prefetch.TakeAsync(new nint(7)));
    }

    [Fact]
    public async Task FailedWriterPreparationLeavesTheBoundaryToBuildItsOwnWriter()
    {
        var prefetch = new MediaFoundationFragmentWriterPrefetch<FakeFragmentWriter>();
        prefetch.Start(
            new nint(7),
            () => throw new InvalidOperationException("fixture encoder activation failed"));

        Assert.Null(await prefetch.TakeAsync(new nint(7)));
        Assert.False(prefetch.IsPending);

        var writer = new FakeFragmentWriter();
        prefetch.Start(new nint(7), () => writer);
        Assert.Same(writer, await prefetch.TakeAsync(new nint(7)));
    }

    [Fact]
    public async Task WriterPreparedForAnotherDeviceIsReleasedInsteadOfAdopted()
    {
        var prefetch = new MediaFoundationFragmentWriterPrefetch<FakeFragmentWriter>();
        var writer = new FakeFragmentWriter();
        prefetch.Start(new nint(7), () => writer);

        Assert.Null(await prefetch.TakeAsync(new nint(8)));

        Assert.Equal(1, writer.DisposeCount);
        Assert.False(prefetch.IsPending);
    }

    [Fact]
    public async Task DiscardWaitsForARunningPreparationAndReleasesItsWriter()
    {
        var prefetch = new MediaFoundationFragmentWriterPrefetch<FakeFragmentWriter>();
        await prefetch.DiscardAsync();

        using var releaseBuild = new ManualResetEventSlim();
        var writer = new FakeFragmentWriter();
        prefetch.Start(new nint(7), () =>
        {
            releaseBuild.Wait();
            return writer;
        });
        var discard = prefetch.DiscardAsync().AsTask();
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        Assert.False(discard.IsCompleted);

        releaseBuild.Set();
        await discard.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, writer.DisposeCount);
        Assert.False(prefetch.IsPending);
        prefetch.Start(
            new nint(7),
            () => throw new InvalidOperationException("fixture encoder activation failed"));
        await prefetch.DiscardAsync();
        Assert.False(prefetch.IsPending);
    }

    [Fact]
    public async Task OnlyOneWriterPreparationForAKnownDeviceMayBePending()
    {
        var prefetch = new MediaFoundationFragmentWriterPrefetch<FakeFragmentWriter>();

        Assert.Throws<ArgumentException>(() =>
            prefetch.Start(nint.Zero, static () => new FakeFragmentWriter()));
        Assert.False(prefetch.IsPending);

        using var releaseBuild = new ManualResetEventSlim();
        var writer = new FakeFragmentWriter();
        prefetch.Start(new nint(7), () =>
        {
            releaseBuild.Wait();
            return writer;
        });

        Assert.Throws<InvalidOperationException>(() =>
            prefetch.Start(new nint(7), static () => new FakeFragmentWriter()));
        releaseBuild.Set();
        await prefetch.DiscardAsync();
        Assert.Equal(1, writer.DisposeCount);
    }

    [Fact]
    public async Task EncoderDisposalAdmissionCanRetryAfterTheFirstCleanupFails()
    {
        var gate = new MediaFoundationEncoderOperationGate();

        Assert.True(gate.TryBeginDispose());
        await gate.WaitForDisposalAsync();
        gate.Release();

        Assert.True(gate.TryBeginDispose());
        await gate.WaitForDisposalAsync();
        gate.MarkDisposeCompleted();
        gate.Release();

        Assert.True(gate.IsDisposeCompleted);
        Assert.False(gate.TryBeginDispose());
    }

    private sealed class FakeFragmentWriter : IDisposable
    {
        private int _disposeCount;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }
}
