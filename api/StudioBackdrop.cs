// Estimates a smooth studio background and separates its color from antialiased edges.

using System.Numerics;

namespace PhotoBatch;

internal sealed class StudioBackdrop(Vector3 topLeft, Vector3 topRight, Vector3 bottomLeft, Vector3 bottomRight,
    int width, int height)
{
    private static readonly (int X, int Y)[] Directions = [(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,-1),(1,-1),(-1,1)];

    internal static Vector3 Color(byte[] rgba, int index) =>
        new(rgba[4 * index], rgba[4 * index + 1], rgba[4 * index + 2]);

    internal Vector3 At(int x, int y)
    {
        var u = (float)x / (width - 1);
        var v = (float)y / (height - 1);
        return Vector3.Lerp(Vector3.Lerp(topLeft, topRight, u), Vector3.Lerp(bottomLeft, bottomRight, u), v);
    }

    internal static StudioBackdrop? Estimate(byte[] rgba, int width, int height)
    {
        if (width < 8 || height < 8) return null;
        var model = new StudioBackdrop(Color(rgba, 0), Color(rgba, width - 1),
            Color(rgba, (height - 1) * width), Color(rgba, height * width - 1), width, height);
        var matched = 0;
        bool Matches(int x, int y)
        {
            var index = y * width + x;
            return rgba[4 * index + 3] == 255 && Vector3.DistanceSquared(model.At(x, y), Color(rgba, index)) <= 225;
        }
        for (var i = 0; i < 32; i++)
        {
            var x = i * (width - 1) / 31;
            var y = i * (height - 1) / 31;
            if (Matches(x, 0)) matched++;
            if (Matches(x, height - 1)) matched++;
            if (Matches(0, y)) matched++;
            if (Matches(width - 1, y)) matched++;
        }
        return matched >= 120 ? model : null;
    }

    internal void Refine(byte[] rgba, byte[] region, CancellationToken cancellation)
    {
        for (var y = 1; y < height - 1; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 1; x < width - 1; x++)
            {
                var index = y * width + x;
                var side = region[index] & 3;
                if (side <= 1 && ((region[index - 1] & 1) != side || (region[index + 1] & 1) != side ||
                    (region[index - width] & 1) != side || (region[index + width] & 1) != side)) region[index] |= 4;
            }
        }
        for (var y = 1; y < height - 1; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (var x = 1; x < width - 1; x++)
            {
                var index = y * width + x;
                if ((region[index] & 4) == 0) continue;
                var background = At(x, y);
                var observed = Color(rgba, index) - background;
                var bestError = 64f;
                foreach (var (dx, dy) in Directions)
                {
                    var fx = x + 3 * dx;
                    var fy = y + 3 * dy;
                    var bx = x - 2 * dx;
                    var by = y - 2 * dy;
                    if ((uint)fx >= width || (uint)fy >= height || (uint)bx >= width || (uint)by >= height) continue;
                    var outside = by * width + bx;
                    var inside = fy * width + fx;
                    var near = index + 2 * (dy * width + dx);
                    if (region[outside] != 1 || region[inside] != 0 || region[near] != 0 ||
                        Vector3.DistanceSquared(Color(rgba, outside), At(bx, by)) > 225) continue;
                    var foreground = Color(rgba, inside);
                    if (Vector3.DistanceSquared(Color(rgba, near), foreground) > 64) continue;
                    var contrast = foreground - background;
                    var norm = contrast.LengthSquared();
                    if (norm < 1600) continue;
                    var coverage = Math.Clamp(Vector3.Dot(observed, contrast) / norm, 0, 1);
                    var error = (observed - contrast * coverage).LengthSquared();
                    if (error >= bestError) continue;
                    bestError = error;
                    var offset = 4 * index;
                    rgba[offset] = (byte)foreground.X;
                    rgba[offset + 1] = (byte)foreground.Y;
                    rgba[offset + 2] = (byte)foreground.Z;
                    rgba[offset + 3] = coverage < .012f ? (byte)0 : coverage > .988f ? (byte)255 : (byte)MathF.Round(255 * coverage);
                }
            }
        }
    }
}
