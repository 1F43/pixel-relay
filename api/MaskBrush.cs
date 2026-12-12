// Applies per-image restore and erase strokes to the generated alpha mask.

using ImageMagick;

namespace PhotoBatch;

public sealed record MaskPoint(double X, double Y)
{
    public bool IsValid => X is >= 0 and <= 1 && Y is >= 0 and <= 1;
}

public sealed record MaskStroke(string Mode, double Radius, MaskPoint[] Points)
{
    public bool IsValid => Mode is "restore" or "erase" && Radius is >= .002 and <= .1 &&
        Points is { Length: > 0 and <= 128 } && Points.All(point => point?.IsValid == true);
}

internal static class MaskBrush
{
    internal static void Apply(MagickImage image, byte[] pixels, MaskStroke[] strokes, CancellationToken cancellation)
    {
        if (strokes.Length == 0) return;
        var width = (int)image.Width;
        var height = (int)image.Height;
        using var collection = image.GetPixels();
        var source = collection.ToByteArray(PixelMapping.RGBA)
            ?? throw new InvalidDataException("Unable to read the source alpha channel.");
        foreach (var stroke in strokes)
        {
            var radius = stroke.Radius * Math.Min(width, height);
            var previous = stroke.Points[0];
            foreach (var point in stroke.Points)
            {
                PaintSegment(previous, point, radius, stroke.Mode == "restore");
                previous = point;
            }
        }

        void PaintSegment(MaskPoint start, MaskPoint end, double radius, bool restore)
        {
            var x = start.X * width;
            var y = start.Y * height;
            var dx = end.X * width - x;
            var dy = end.Y * height - y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            var steps = Math.Max(1, (int)Math.Ceiling(length / Math.Max(1, radius)));
            for (var step = 0; step < steps; step++)
            {
                cancellation.ThrowIfCancellationRequested();
                var from = (double)step / steps;
                var to = (double)(step + 1) / steps;
                PaintSpan(x + dx * from, y + dy * from, dx * (to - from), dy * (to - from), radius, restore);
            }
        }

        void PaintSpan(double x, double y, double dx, double dy, double radius, bool restore)
        {
            var lengthSquared = dx * dx + dy * dy;
            var minX = Math.Max(0, (int)Math.Floor(Math.Min(x, x + dx) - radius));
            var maxX = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(x, x + dx) + radius));
            var minY = Math.Max(0, (int)Math.Floor(Math.Min(y, y + dy) - radius));
            var maxY = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(y, y + dy) + radius));
            var radiusSquared = radius * radius;
            for (var row = minY; row <= maxY; row++)
            {
                for (var col = minX; col <= maxX; col++)
                {
                    var px = col + .5 - x;
                    var py = row + .5 - y;
                    var t = lengthSquared == 0 ? 0 : Math.Clamp((px * dx + py * dy) / lengthSquared, 0, 1);
                    px -= t * dx;
                    py -= t * dy;
                    var squared = px * px + py * py;
                    if (squared >= radiusSquared) continue;
                    var index = (row * width + col) * 4 + 3;
                    var strength = radius < 2 ? 1 : Math.Clamp(radius - Math.Sqrt(squared), 0, 1);
                    var edge = (byte)Math.Round(source[index] * strength);
                    pixels[index] = restore ? Math.Max(pixels[index], edge) : Math.Min(pixels[index], (byte)(source[index] - edge));
                }
            }
        }
    }
}
