// Downsamples large reductions in linear light with alpha-weighted pixel coverage.

using System.Numerics;
using ImageMagick;

namespace PhotoBatch;

internal static class AreaResize
{
    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i =>
    {
        var s = i / 255f;
        return s <= .04045f ? s / 12.92f : MathF.Pow((s + .055f) / 1.055f, 2.4f);
    }).ToArray();

    private static byte Srgb(float value)
    {
        var s = value <= .0031308f ? 12.92f * value : 1.055f * MathF.Pow(value, 1 / 2.4f) - .055f;
        return (byte)Math.Clamp(MathF.Round(255 * s), 0, 255);
    }

    internal static void Resize(IMagickImage<byte> image, int width, int height)
    {
        var dx = (double)image.Width / width;
        var dy = (double)image.Height / height;
        var sums = new Vector4[width];
        var result = new byte[4 * width * height];
        using (var pixels = image.GetPixels())
        {
            for (var y = 0; y < height; y++)
            {
                Array.Clear(sums);
                var top = y * dy;
                var bottom = Math.Min(image.Height, (y + 1) * dy);
                for (var sy = (int)top; sy < bottom; sy++)
                {
                    var row = pixels.ToByteArray(0, sy, image.Width, 1, PixelMapping.RGBA)
                        ?? throw new InvalidDataException("Cannot read the image row.");
                    var rows = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
                    for (var x = 0; x < width; x++)
                    {
                        var left = x * dx;
                        var right = Math.Min(image.Width, (x + 1) * dx);
                        var subtotal = Vector4.Zero;
                        for (var sx = (int)left; sx < right; sx++)
                        {
                            var i = sx * 4;
                            var area = rows * (Math.Min(right, sx + 1) - Math.Max(left, sx));
                            var color = new Vector4(Linear[row[i]], Linear[row[i + 1]], Linear[row[i + 2]], 1);
                            subtotal += color * (float)(area * row[i + 3]);
                        }
                        sums[x] += subtotal;
                    }
                }
                for (var x = 0; x < width; x++)
                {
                    var sum = sums[x];
                    if (sum.W == 0) continue;
                    var i = 4 * (y * width + x);
                    result[i] = Srgb(sum.X / sum.W);
                    result[i + 1] = Srgb(sum.Y / sum.W);
                    result[i + 2] = Srgb(sum.Z / sum.W);
                    result[i + 3] = (byte)Math.Clamp(Math.Round(sum.W / (dx * dy)), 0, 255);
                }
            }
        }
        image.ReadPixels(result, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
    }
}
