using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Tests.Infrastructure;
using Xunit;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class VideoLoopTests
{
    private static readonly VideoEdits Clip = new(TimeSpan.Zero, TimeSpan.FromSeconds(3), 100, false, 80, 50);
    private static readonly ArtworkSize Target = new(160, 96);

    [Fact]
    public void KeyframesClampOutsideThePathAndApplyHoldBeforeSegmentEasing()
    {
        var edits = new PhotoEdits();
        var clip = Clip with
        {
            Keyframes = [new(.1, 10, 90, 50, FocusEase.Linear), new(.5, 90, 10, 0, FocusEase.In), new(.9, 10, 90)],
        };
        clip.Validate(clip.End);
        (double X, double Y) At(double phase) => clip.FocusAt(edits, phase * clip.End);
        Assert.Equal((10d, 90d), At(0));
        Assert.Equal((10d, 90d), At(.3));
        Assert.Equal(50, At(.4).X, 6);
        Assert.Equal(50, At(.4).Y, 6);
        Assert.Equal((90d, 10d), At(.5));
        Assert.Equal(70, At(.7).X, 6);
        Assert.Equal(30, At(.7).Y, 6);
        Assert.Equal((10d, 90d), At(1));
        clip = clip with { Keyframes = [new(0, 0, 0, 0, FocusEase.Out), new(1, 100, 100)] };
        Assert.Equal((75d, 75d), At(.5));
        clip = clip with { Keyframes = [new(.5, 40, 31)] };
        Assert.Equal((40d, 31d), At(1));
        Assert.Equal((40d, 31d), At(0));
    }

    [Fact]
    public void SlowDecodingCannotTurnEachFollowingPreviewRequestIntoAFullSeek()
    {
        var clip = Clip with { Speed = 300 };
        var tick = VideoEdits.NextOutputFrame(TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, VideoEdits.PreviewOverrun(tick));
        var stalled = TimeSpan.FromMilliseconds(780);
        var next = stalled - VideoEdits.PreviewOverrun(stalled);
        Assert.Equal(clip.SourceTime(2), clip.PlaybackPosition(next, out _));
        Assert.Equal(24, clip.FrameCount);
    }

    [Fact]
    public void QuarterSpeedResumesTheDisplayedSampleAfterConvertingToTimelineSeconds()
    {
        var clip = Clip with { Start = TimeSpan.FromMilliseconds(320), Speed = 25 };
        var sample = clip.SourceTime(48);
        var position = VideoEdits.FromTimeline(sample.TotalSeconds);
        Assert.Equal(sample, clip.PlaybackPosition(clip.PlaybackOffset(position), out _));
        Assert.Equal(sample, position);
    }

    [Fact]
    public void InvalidTracksAndUnknownEffectsAreRejectedBeforeRendering()
    {
        foreach (var invalid in new[]
        {
            Clip with { Loop = (LoopMode)99 }, Clip with { Effect = (PhotoEffect)99 }, Clip with { Strength = 101 },
            Clip with { Keyframes = [null!] }, Clip with { Keyframes = [new(0, 50, 50, 91)] },
            Clip with { Keyframes = [new(double.NaN, 1, 1)] }, Clip with { Keyframes = [new(1.01, 50, 50)] },
            Clip with { Keyframes = [new(.4, 50, 50), new(.3, 50, 50)] },
            Clip with { Keyframes = [new(.4, 50, 50), new(.4, 50, 50)] },
            Clip with { Keyframes = [new(.4, 50, 50, 0, (FocusEase)100)] },
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Validate(Clip.End));
        }
    }

    [Theory]
    [InlineData(25)]
    [InlineData(55)]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(185)]
    [InlineData(300)]
    public void LoopsUseTheSameSamplesForPlaybackAndEncoding(int speed)
    {
        var trimmed = Clip with { Start = TimeSpan.FromSeconds(.25), End = TimeSpan.FromSeconds(2.75), Speed = speed };
        var reverse = trimmed with { Loop = LoopMode.PingPong };
        Assert.Equal(trimmed.FrameCount * 2 - 2, reverse.FrameCount);
        Assert.Equal(trimmed.SourceTime(trimmed.FrameCount - 2), reverse.SourceTime(trimmed.FrameCount));
        Assert.Equal(trimmed.SourceTime(1), reverse.SourceTime(reverse.FrameCount - 1));
        var dissolve = trimmed with { Loop = LoopMode.Dissolve };
        Assert.Equal(200d / speed, dissolve.Duration.TotalSeconds, 6);
        Assert.Equal(TimeSpan.FromSeconds(.75), dissolve.SourceTime(0));
        foreach (var clip in new[] { trimmed, reverse, dissolve })
        {
            var period = TimeSpan.FromTicks(clip.FrameCount * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);
            Assert.Equal(period, clip.OutputDuration);
            Assert.Equal(clip.SourceTime(0), clip.PlaybackPosition(period, out _));
            var beforeEnd = clip.PlaybackOffset(clip.End - TimeSpan.FromTicks(1));
            Assert.Equal(clip.LastPreviewSample, clip.PlaybackPosition(beforeEnd, out _));
            for (var i = 0; i < 3 * clip.FrameCount; i++)
            {
                var index = i % clip.FrameCount;
                var time = clip.SourceTime(index);
                Assert.InRange(time, clip.Start, clip.End - TimeSpan.FromTicks(1));
                var clock = TimeSpan.FromTicks(i * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);
                Assert.Equal(time, clip.PlaybackPosition(clock, out var reversing));
                Assert.Equal(time, clip.SourceTime(clip.FrameIndex(time)));
                Assert.Equal(clip.Loop == LoopMode.PingPong && index > clip.FrameCount / 2, reversing);
                Assert.Equal(clip.SourceTime((i + 1) % clip.FrameCount),
                    clip.PlaybackPosition(VideoEdits.NextOutputFrame(clock), out _));
                var playhead = VideoEdits.FromTimeline(time.TotalSeconds);
                Assert.Equal(time, clip.PlaybackPosition(clip.PlaybackOffset(playhead, reversing), out var resumed));
                Assert.Equal(reversing, resumed);
            }
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task RenderAndDecodeBothLoopModesAcrossTheJoinAndTheReversedSection()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-joins-");
        try
        {
            var path = Path.Combine(directory.FullName, "original.mp4");
            await ArtworkMovie.ExportFramesAsync(path, Target, 72, (i, pixels) =>
                Array.Fill(pixels, i switch
                {
                    < 24 => unchecked((int)0xffff0000),
                    < 48 => unchecked((int)0xff00ff00),
                    _ => unchecked((int)0xff0000ff),
                }), false, null, default);
            using var source = await VideoArtwork.OpenAsync(path, default);
            var dissolve = Clip with { End = source.Duration, Loop = LoopMode.Dissolve };
            var blend = await VideoEditor.RenderAsync(source, new(), dissolve, TimeSpan.FromSeconds(2.75), Target, default);
            CheckColor(Pixels(blend), 128, 0, 128);
            var fadePath = Path.Combine(directory.FullName, "fade.mp4");
            await VideoEditor.ExportAsync(source, new(), dissolve, Target, fadePath, false, null, default);
            using var fade = await VideoArtwork.OpenAsync(fadePath, default);
            Assert.InRange(fade.Duration.TotalSeconds, 2.49, 2.51);
            CheckColor(fade.ReadFrame(TimeSpan.Zero, default), 255, 0, 0);
            CheckColor(fade.ReadFrame(TimeSpan.FromSeconds(2.25), default), 128, 0, 128);
            CheckColor(fade.ReadFrame(fade.Duration, default), 235, 0, 20);
            var reverse = Clip with { End = source.Duration, Loop = LoopMode.PingPong };
            var bouncePath = Path.Combine(directory.FullName, "reverse.mp4");
            await VideoEditor.ExportAsync(source, new(), reverse, Target, bouncePath, false, null, default);
            using var bounce = await VideoArtwork.OpenAsync(bouncePath, default);
            Assert.InRange(Math.Abs((bounce.Duration - reverse.Duration).TotalSeconds), 0, .01);
            CheckColor(bounce.ReadFrame(TimeSpan.FromSeconds(1.5), default), 0, 255, 0);
            CheckColor(bounce.ReadFrame(TimeSpan.FromSeconds(3.5), default), 0, 0, 255);
            CheckColor(bounce.ReadFrame(TimeSpan.FromSeconds(4.5), default), 0, 255, 0);
            CheckColor(bounce.ReadFrame(TimeSpan.FromSeconds(5.5), default), 255, 0, 0);

            var edits = new PhotoEdits { Zoom = 120, Blur = 8, Saturation = -20 };
            foreach (var mode in new[] { LoopMode.Normal, LoopMode.Dissolve, LoopMode.PingPong })
            {
                var clip = Clip with
                {
                    End = source.Duration,
                    Loop = mode,
                    Speed = 185,
                    Keyframes = [new(0, 0, 0), new(1, 100, 100)],
                };
                var expected = new byte[clip.FrameCount][];
                for (var i = 0; i < expected.Length; i++)
                {
                    var seek = await VideoEditor.RenderAsync(source, edits, clip, clip.SourceTime(i), Target, default);
                    expected[i] = Pixels(seek);
                }

                for (var i = 0; i < 2 * expected.Length; i += i < expected.Length ? 2 : 1)
                {
                    var index = i % expected.Length;
                    var clock = TimeSpan.FromTicks(i * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);
                    var playback = await VideoEditor.RenderAsync(source, edits, clip,
                        clip.PlaybackPosition(clock, out _), Target, default, playback: true);
                    Assert.True(expected[index].AsSpan().SequenceEqual(Pixels(playback)),
                        $"{mode} loop frame {i} differs from a direct seek.");
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task ForwardPreviewKeepsEditedSamplesAcrossRewindsSkippedTicksResizesAndCancellation()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-forward-loop-");
        try
        {
            var path = Path.Combine(directory.FullName, "forward.mp4");
            await ExportMovingGradientAsync(path);
            using var source = await VideoArtwork.OpenAsync(path, default);
            var edits = new PhotoEdits { Zoom = 138, Mirror = true, Contrast = 15 };
            var target = new ArtworkSize(720, 404);
            foreach (var mode in new[] { LoopMode.Normal, LoopMode.Dissolve })
            {
                var clip = Clip with
                {
                    Start = TimeSpan.FromSeconds(.125),
                    End = TimeSpan.FromSeconds(2.875),
                    Loop = mode,
                    Speed = 80,
                    Keyframes = [new(0, 4, 89), new(1, 96, 15)],
                };
                var end = clip.FrameCount;
                int[] steps = [end - 27, end - 14, end - 10, end - 2, end - 1, 0, 1, 3, end - 3, 2, 0];
                var expected = new Dictionary<int, byte[]>();
                foreach (var index in steps.Distinct())
                {
                    expected[index] = Pixels(await VideoEditor.RenderAsync(source, edits, clip,
                        clip.SourceTime(index), target, default));
                }

                using var stop = new CancellationTokenSource();
                await using (var playback = new VideoEditor.ForwardPreview(source, edits, clip, stop.Token))
                {
                    foreach (var index in steps)
                    {
                        var at = clip.SourceTime(index);
                        var frame = await playback.RenderAsync(at, target).WaitAsync(TimeSpan.FromSeconds(10));
                        Assert.True(expected[index].AsSpan().SequenceEqual(Pixels(frame)),
                            $"Unexpected {mode} frame at {index}.");
                        Assert.Same(frame, await playback.RenderAsync(at, target));
                    }

                    var resized = await playback.RenderAsync(clip.SourceTime(end - 10), Target);
                    Assert.Equal(Target.Width, resized.PixelWidth);
                    var restored = await playback.RenderAsync(clip.SourceTime(1), target);
                    Assert.True(expected[1].AsSpan().SequenceEqual(Pixels(restored)));
                    stop.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                        playback.RenderAsync(clip.SourceTime(2), target));
                }

                var still = await VideoEditor.RenderAsync(source, edits, clip, clip.SourceTime(0), target, default);
                Assert.True(expected[0].AsSpan().SequenceEqual(Pixels(still)));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Task ExportMovingGradientAsync(string path) =>
        ArtworkMovie.ExportFramesAsync(path, Target, 72, (i, pixels) =>
        {
            for (var p = 0; p < pixels.Length; p++)
            {
                pixels[p] = unchecked((int)0xff000000) | (i * 3 << 16) | (p % Target.Width << 8) | (p / Target.Width);
            }
        }, false, null, default);

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task LongReturnPassReusesTheTailAndReadsEarlierBlocksAtTheirEditedSourceTimes()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-long-return-");
        try
        {
            var path = Path.Combine(directory.FullName, "return.mp4");
            await ExportMovingGradientAsync(path);
            using var source = await VideoArtwork.OpenAsync(path, default);
            var clip = Clip with
            {
                Start = TimeSpan.FromSeconds(.125),
                End = TimeSpan.FromSeconds(2.875),
                Loop = LoopMode.PingPong,
                Speed = 80,
                Keyframes = [new(0, 2, 97), new(1, 98, 2)],
            };
            var edits = new PhotoEdits { Zoom = 160, Mirror = true, Contrast = 20 };
            var target = new ArtworkSize(720, 404);
            var last = clip.FrameCount / 2;
            var dropped = last - 4;
            var expected = new Dictionary<int, byte[]>();
            foreach (var index in new[] { 0, 1, 21, 38, 52, 53, 54, last - 1 })
            {
                expected[index] = Pixels(await VideoEditor.RenderAsync(source, edits, clip,
                    clip.SourceTime(index), target, default));
            }

            // Simulate a busy UI that missed the turn and all intervening
            // forward frames. An empty slot is not a decoded return block.
            await using (var skipped = new VideoEditor.PingPongPreview(source, edits, clip, default))
            {
                await skipped.RenderAsync(clip.SourceTime(last - 42), false, target);
                var next = await skipped.RenderAsync(clip.SourceTime(last - 1), true, target);
                Assert.NotNull(next);
                Assert.True(expected[last - 1].AsSpan().SequenceEqual(Pixels(next)));
            }

            using var stop = new CancellationTokenSource();
            await using (var playback = new VideoEditor.PingPongPreview(source, edits, clip, stop.Token))
            {
                // The UI might not tick for an entire return leg after a
                // near-end start. The next forward tail can start earlier.
                Assert.NotNull(await playback.RenderAsync(clip.SourceTime(last - 12), false, target));
                BitmapSource? tail = null;
                for (var i = last - 32; i <= last; i++)
                {
                    if (i != dropped)
                    {
                        var frame = await playback.RenderAsync(clip.SourceTime(i), false, target);
                        Assert.NotNull(frame);
                        if (i == last - 1)
                        {
                            tail = frame;
                        }
                    }
                }

                for (var i = last - 1; i >= 0; i--)
                {
                    var frame = await playback.RenderAsync(clip.SourceTime(i), i != 0, target);
                    if (i == dropped)
                    {
                        Assert.Null(frame);
                        continue;
                    }

                    Assert.NotNull(frame);
                    if (i == last - 1)
                    {
                        Assert.Same(tail, frame);
                        Assert.Same(frame, await playback.RenderAsync(clip.SourceTime(i), true, target));
                    }

                    if (expected.TryGetValue(i, out var pixels))
                    {
                        Assert.True(pixels.AsSpan().SequenceEqual(Pixels(frame)), $"Incorrect reverse frame {i}.");
                    }
                }

                var resumed = await playback.RenderAsync(clip.SourceTime(last - 1), true, target);
                Assert.NotNull(resumed);
                Assert.True(expected[last - 1].AsSpan().SequenceEqual(Pixels(resumed)));
                var jumped = await playback.RenderAsync(clip.SourceTime(1), true, target)
                    .WaitAsync(TimeSpan.FromSeconds(10));
                Assert.NotNull(jumped);
                Assert.True(expected[1].AsSpan().SequenceEqual(Pixels(jumped)));
                var resized = await playback.RenderAsync(clip.SourceTime(last - 2), true, new(640, 360));
                Assert.NotNull(resized);
                Assert.Equal(640, resized.PixelWidth);
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    playback.RenderAsync(clip.SourceTime(last - 3), true, new(640, 360)));
            }

            var seek = await VideoEditor.RenderAsync(source, edits, clip, clip.Start, target, default);
            Assert.True(expected[0].AsSpan().SequenceEqual(Pixels(seek)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [IntegrationFact("BACKDROP_FOR_CODEX_RUN_STUDIO_VIDEO")]
    [Trait("Category", "Integration")]
    public async Task AnimatedPhotosLoopUseTheSamePreviewAndProtectOriginalIdentity()
    {
        var directory = Directory.CreateTempSubdirectory("Backdrop-photo-loop-");
        try
        {
            var path = Path.Combine(directory.FullName, "source.png");
            await ArtworkExporter.ExportPngAsync(path, ArtworkRecipe.For(ArtworkPattern.Ridges), new(352, 192), false, default);
            var original = await File.ReadAllBytesAsync(path);
            var source = await PhotoArtwork.OpenAsync(path, default);
            var edits = new PhotoEdits { Brightness = 5, Contrast = 12, FocusX = 34, Zoom = 115, Mirror = true };
            var clip = Clip with { End = VideoEditor.PhotoDuration, Speed = 300, Strength = 85 };
            foreach (var effect in new[] { PhotoEffect.Pan, PhotoEffect.Push, PhotoEffect.Breathe })
            {
                var motion = clip with { Effect = effect };
                async Task<byte[]> At(TimeSpan at) => Pixels(await VideoEditor.RenderAsync(source, edits, motion, at, Target, default));
                var start = await At(TimeSpan.Zero);
                var quarter = await At(motion.End / 4);
                Assert.NotEqual(start, quarter);
                Assert.Equal(start, await At(motion.End));
                var paused = motion with { Strength = 0 };
                var initial = await VideoEditor.RenderAsync(source, edits, paused, TimeSpan.Zero, Target, default);
                var later = await VideoEditor.RenderAsync(source, edits, paused, motion.End / 4, Target, default);
                Assert.Equal(Pixels(initial), Pixels(later));
                var output = Path.Combine(directory.FullName, effect + ".mp4");
                await VideoEditor.ExportAsync(source, edits, motion, Target, output, false, null, default);
                using var movie = await VideoArtwork.OpenAsync(output, default);
                Assert.InRange(movie.Duration.TotalSeconds, 1.99, 2.01);
                var encoded = movie.ReadFrame(TimeSpan.FromSeconds(.5), default);
                double mean = quarter.Zip(encoded, (left, right) => Math.Abs(left - right)).Average();
                Assert.InRange(mean, 0, 12);
            }

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                VideoEditor.ExportAsync(source, edits, clip, Target, path, true, null, default));
            var moved = Path.Combine(directory.FullName, "source.mp4");
            File.Move(path, moved);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                VideoEditor.ExportAsync(source, edits, clip, Target, moved, true, null, default));
            Assert.Equal(original, await File.ReadAllBytesAsync(moved));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static void CheckColor(byte[] frame, int r, int g, int b)
    {
        var offset = (Target.Height / 2 * Target.Width + Target.Width / 2) * 4;
        Assert.InRange((int)frame[offset + 2], r - 30, r + 30);
        Assert.InRange((int)frame[offset + 1], g - 30, g + 30);
        Assert.InRange((int)frame[offset], b - 30, b + 30);
        Assert.Equal(255, frame[offset + 3]);
    }
}
