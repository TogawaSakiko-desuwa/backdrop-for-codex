using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal sealed partial class PhotoArtwork
{
    private BitmapSource Render(PhotoEdits edits, ArtworkSize target, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(edits);
        return Render(_original, edits, (edits.FocusX, edits.FocusY), target, token);
    }

    // A decoder owns the source bytes. Wrap them without copying or introducing
    // a file-backed PhotoArtwork whose lifetime could outlast this frame.
    private static Raster VideoRaster(byte[] source, ArtworkSize size)
    {
        ValidateSize(size);
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Length, size.Width * size.Height * 4);
        return new Raster(size.Width, size.Height, source, opaque: true);
    }

    internal static BitmapSource RenderVideoFrame(byte[] source, ArtworkSize size, PhotoEdits edits,
        (double X, double Y) focus, ArtworkSize target, CancellationToken token) =>
        Render(VideoRaster(source, size), edits, focus, target, token);

    internal static void DrawVideoFrame(Raster source, PhotoEdits edits,
        (double X, double Y) focus, ArtworkSize target, int[] pixels, CancellationToken token) =>
        Draw(source, edits, focus, target, pixels, token);

    private static BitmapSource Render(Raster source, PhotoEdits edits,
        (double X, double Y) focus, ArtworkSize target, CancellationToken token)
    {
        edits.Validate();
        return Preview(target, pixels => Draw(source, edits, focus, target, pixels, token), token);
    }

    internal static BitmapSource Preview(ArtworkSize target, Action<int[]> draw, CancellationToken token)
    {
        ValidateSize(target);
        token.ThrowIfCancellationRequested();

        // WPF copies pixels into the frozen surface. Only pool preview-sized
        // intermediates, so exporting a large photo never pins a huge pool entry.
        int length = target.Width * target.Height;
        bool pool = length <= 2 * 1024 * 1024;
        var pixels = pool ? ArrayPool<int>.Shared.Rent(length) : GC.AllocateUninitializedArray<int>(length);
        try
        {
            draw(pixels);

            token.ThrowIfCancellationRequested();
            var image = BitmapSource.Create(target.Width, target.Height, 96, 96,
                PixelFormats.Bgra32, null, pixels, target.Width * 4);
            image.Freeze();
            token.ThrowIfCancellationRequested();
            return image;
        }
        finally
        {
            if (pool)
            {
                ArrayPool<int>.Shared.Return(pixels);
            }
        }
    }

    private static void Draw(Raster original, PhotoEdits edits, (double X, double Y) focus,
        ArtworkSize target, int[] pixels, CancellationToken token, double zoomFactor = 1)
    {
        token.ThrowIfCancellationRequested();
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
            CancellationToken = token,
        };
        var tone = new Tone(edits);
        if (tone.Identity && !edits.Mirror && edits.QuarterTurns == 0 && edits.Zoom == 100 && zoomFactor == 1 &&
            edits.Blur == 0 && original.Width == target.Width && original.Height == target.Height)
        {
            Buffer.BlockCopy(original.Bytes, 0, pixels, 0, target.Width * target.Height * 4);
            return;
        }

        bool swap = edits.QuarterTurns % 2 == 1;
        int width = swap ? original.Height : original.Width;
        int height = swap ? original.Width : original.Height;
        double scale = Math.Min((double)width / target.Width, (double)height / target.Height) * 100 / edits.Zoom / zoomFactor;
        var raster = original;
        for (double reduction = scale; reduction >= 2; reduction /= 2)
        {
            raster = raster.HalfSize(options);
        }

        // Map visual coordinates back to the original buffer. Changing the
        // orientation never resamples or overwrites the source pixels.
        int w = raster.Width;
        int h = raster.Height;
        var (origin, stepX, stepY) = edits.QuarterTurns switch
        {
            1 => (w * (h - 1), -w, 1),
            2 => (w * h - 1, -1, -w),
            3 => (w - 1, w, -1),
            _ => (0, 1, w),
        };
        if (edits.Mirror)
        {
            origin += ((swap ? h : w) - 1) * stepX;
            stepX = -stepX;
        }

        var columns = Samples(swap ? h : w, target.Width, scale / width, focus.X, stepX);
        var rows = Samples(swap ? w : h, target.Height, scale / height, focus.Y, stepY);
        Parallel.For(0, target.Height, options, y =>
        {
            var source = MemoryMarshal.Cast<byte, uint>(raster.Bytes);
            var destination = MemoryMarshal.Cast<int, uint>(pixels.AsSpan()).Slice(y * target.Width, target.Width);
            var row = rows[y];
            int top = origin + row.Left;
            int bottom = origin + row.Right;
            for (int x = 0; x < destination.Length; x++)
            {
                ref readonly var col = ref columns[x];
                uint first = source[top + col.Left];
                if (col.Weight == 0 && row.Weight == 0 && tone.Identity)
                {
                    destination[x] = first;
                    continue;
                }

                var a = Vector4.Lerp(Read(first), Read(source[top + col.Right]), col.Weight);
                var b = Vector4.Lerp(Read(source[bottom + col.Left]), Read(source[bottom + col.Right]), col.Weight);
                var pixel = Vector4.Lerp(a, b, row.Weight);
                destination[x] = Write(tone.Identity ? pixel : tone.Apply(pixel));
            }
        });
        if (edits.Blur != 0)
        {
            // Radius is specified at 1080p and scales with both preview and export.
            var radius = Math.Max(1, (int)Math.Round(edits.Blur * Math.Min(target.Width, target.Height) / 1080d));
            Blur(pixels, target, radius, options);
        }
    }

    private readonly record struct Sample(int Left, int Right, float Weight);

    private static Sample[] Samples(int length, int count, double fraction, double focus, int stride)
    {
        double step = length * fraction;
        double start = (length - count * step) * focus / 100;
        var result = new Sample[count];
        for (int i = 0; i < count; i++)
        {
            double point = Math.Clamp(start + (i + 0.5) * step - 0.5, 0, length - 1);
            var left = (int)point;
            result[i] = new Sample(left * stride, Math.Min(left + 1, length - 1) * stride, (float)(point - left));
        }

        return result;
    }

    // Store straight BGRA for PNG and WPF, filter premultiplied channels to
    // prevent transparent edges from bleeding colour into opaque pixels.
    private static Vector4 Read(uint value)
    {
        float alpha = value >> 24;
        return new Vector4(new Vector3((value >> 16) & 255, (value >> 8) & 255, value & 255) * (alpha / 255), alpha);
    }

    private static uint Write(Vector4 value)
    {
        if (value.W < 0.5f)
        {
            return 0;
        }

        var rgb = Vector3.Clamp(new Vector3(value.X, value.Y, value.Z) * (255f / value.W),
            Vector3.Zero, new Vector3(255)) + new Vector3(0.5f);
        return (uint)(value.W + 0.5f) << 24 | (uint)rgb.X << 16 | (uint)rgb.Y << 8 | (uint)rgb.Z;
    }

    private readonly struct Tone(PhotoEdits edits)
    {
        internal readonly bool Identity = edits.Hue == 0 && edits.Saturation == 0 &&
            edits.Brightness == 0 && edits.Contrast == 0;
        private readonly Matrix4x4 _hue = Matrix4x4.CreateFromAxisAngle(
            Vector3.Normalize(Vector3.One), edits.Hue * (MathF.PI / 180f));
        private readonly float _saturation = 1 + edits.Saturation / 100f;
        private readonly float _contrast = 1 + edits.Contrast / 100f;
        private readonly float _offset = (edits.Brightness - edits.Contrast / 2f) / 100f;

        internal Vector4 Apply(Vector4 color)
        {
            var rgb = Vector3.Transform(new Vector3(color.X, color.Y, color.Z), _hue);
            var gray = Vector3.Dot(rgb, new Vector3(0.2126f, 0.7152f, 0.0722f));
            rgb = Vector3.Lerp(new Vector3(gray), rgb, _saturation);
            return new Vector4(rgb * _contrast + new Vector3(_offset * color.W), color.W);
        }
    }

    // Cache progressively smaller levels only when a preview needs them.
    // All levels together use at most about one third of the original raster.
    internal sealed class Raster(int width, int height, byte[] bytes, bool opaque = false)
    {
        private readonly Lock _gate = new();
        private Raster? _half;
        private bool _halfReady;
        internal int Width { get; } = width;
        internal int Height { get; } = height;
        internal byte[] Bytes { get; } = bytes;

        // Only the video reader replaces the original pixels. Its gate holds
        // through drawing, so the existing level buffers can be refilled.
        internal void InvalidateLevels()
        {
            _halfReady = false;
            _half?.InvalidateLevels();
        }

        internal Raster HalfSize(ParallelOptions options)
        {
            lock (_gate)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                if (_halfReady)
                {
                    return _half!;
                }

                int w = (Width + 1) / 2;
                int h = (Height + 1) / 2;
                var half = _half ??= new Raster(w, h, GC.AllocateUninitializedArray<byte>(w * h * 4), opaque);
                Parallel.For(0, h, options, y =>
                {
                    var source = MemoryMarshal.Cast<byte, uint>(Bytes);
                    var result = MemoryMarshal.Cast<byte, uint>(half.Bytes.AsSpan());
                    int row = 2 * y * Width;
                    int next = Math.Min(2 * y + 1, Height - 1) * Width;
                    for (int x = 0; x < w; x++)
                    {
                        int l = 2 * x;
                        int r = Math.Min(l + 1, Width - 1);
                        var a = source[row + l];
                        var b = source[row + r];
                        var c = source[next + l];
                        var d = source[next + r];
                        result[y * w + x] = opaque ? AverageOpaque(a, b, c, d) :
                            Write((Read(a) + Read(b) + Read(c) + Read(d)) * 0.25f);
                    }
                });
                _halfReady = true;
                return half;
            }
        }

        private static uint AverageOpaque(uint a, uint b, uint c, uint d)
        {
            const uint rbMask = 0x00ff00ff;
            const uint gMask = 0x0000ff00;
            var rb = (a & rbMask) + (b & rbMask) + (c & rbMask) + (d & rbMask);
            var green = (a & gMask) + (b & gMask) + (c & gMask) + (d & gMask);
            return 0xff000000 | ((rb + 0x00020002) >> 2 & rbMask) | ((green + 0x00000200) >> 2 & gMask);
        }
    }

    // Three separable box passes approximate a Gaussian. Each worker holds one
    // scan line instead of another full-resolution copy of the image.
    private static void Blur(int[] pixels, ArtworkSize size, int radius, ParallelOptions options)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            BlurLines(pixels, size.Height, size.Width, size.Width, 1, radius, options);
            BlurLines(pixels, size.Width, size.Height, 1, size.Width, radius, options);
        }
    }

    private static void BlurLines(
        int[] pixels, int count, int length, int offset, int stride, int radius, ParallelOptions options)
    {
        Parallel.For(0, count, options, () => ArrayPool<uint>.Shared.Rent(length), (line, _, buffer) =>
        {
            var image = MemoryMarshal.Cast<int, uint>(pixels.AsSpan());
            int start = line * offset;
            for (int i = 0; i < length; i++)
            {
                buffer[i] = image[start + i * stride];
            }

            var sum = Read(buffer[0]) * radius;
            for (int i = 0; i <= radius; i++)
            {
                sum += Read(buffer[Math.Min(i, length - 1)]);
            }

            float inverse = 1f / (2 * radius + 1);
            for (int i = 0; i < length; i++)
            {
                image[start + i * stride] = Write(sum * inverse);
                sum += Read(buffer[Math.Min(i + radius + 1, length - 1)]) - Read(buffer[Math.Max(0, i - radius)]);
            }

            return buffer;
        }, buffer => ArrayPool<uint>.Shared.Return(buffer));
    }
}
