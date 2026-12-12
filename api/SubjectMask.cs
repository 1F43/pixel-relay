// Runs subject detection and applies its mask to the source alpha channel.

using ImageMagick;
using Microsoft.ML.OnnxRuntime;

namespace PhotoBatch;

public sealed class SubjectMask : IDisposable
{
    private const int Edge = 320;
    private const int Plane = Edge * Edge;
    private const float ForegroundScore = .46f;
    private static readonly float[] Mean = [.485f, .456f, .406f];
    private static readonly float[] Deviation = [.229f, .224f, .225f];
    private readonly Lazy<InferenceSession> model = new(OpenModel);

    private static InferenceSession OpenModel()
    {
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        return new InferenceSession(Path.Combine(AppContext.BaseDirectory, "Models", "u2netp.onnx"), options);
    }

    public void Apply(MagickImage image, byte[] pixels, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var longestEdge = Math.Max(image.Width, image.Height);
        var inputWidth = Math.Max(1, (int)Math.Round(image.Width * (double)Edge / longestEdge));
        var inputHeight = Math.Max(1, (int)Math.Round(image.Height * (double)Edge / longestEdge));
        var padLeft = (Edge - inputWidth) / 2;
        var padTop = (Edge - inputHeight) / 2;
        using var sample = image.Clone();
        sample.FilterType = FilterType.Lanczos;
        sample.Resize(new MagickGeometry((uint)inputWidth, (uint)inputHeight) { IgnoreAspectRatio = true });
        using var samplePixels = sample.GetPixels();
        var rgb = samplePixels.ToByteArray(PixelMapping.RGB)
            ?? throw new InvalidDataException("Unable to read pixels for subject detection.");
        var tensor = new float[Plane * 3];
        var range = Math.Max(1f, rgb.Max());
        for (var y = 0; y < Edge; y++)
        {
            var row = Math.Clamp(y - padTop, 0, inputHeight - 1) * inputWidth;
            for (var x = 0; x < Edge; x++)
            {
                var source = (row + Math.Clamp(x - padLeft, 0, inputWidth - 1)) * 3;
                var destination = y * Edge + x;
                for (var channel = 0; channel < 3; channel++)
                    tensor[channel * Plane + destination] = (rgb[source + channel] / range - Mean[channel]) / Deviation[channel];
            }
        }

        var session = model.Value;
        using var input = OrtValue.CreateTensorValueFromMemory(tensor, [1, 3, Edge, Edge]);
        using var options = new RunOptions();
        using var registration = cancellation.Register(() => options.Terminate = true);
        try
        {
            var inputs = new Dictionary<string, OrtValue> { [session.InputNames[0]] = input };
            using var result = session.Run(options, inputs, [session.OutputNames[0]]);
            var backdrop = image.HasAlpha ? null : StudioBackdrop.Estimate(pixels, (int)image.Width, (int)image.Height);
            ApplyAlpha(pixels, (int)image.Width, (int)image.Height,
                result.First().GetTensorDataAsSpan<float>(), rgb, inputWidth, inputHeight, padLeft, padTop, cancellation);
            if (backdrop is not null)
            {
                var region = new byte[pixels.Length / 4];
                for (var i = 0; i < region.Length; i++)
                    region[i] = pixels[i * 4 + 3] < 128 ? (byte)1 : (byte)0;
                backdrop.Refine(pixels, region, cancellation);
            }
        }
        catch (OnnxRuntimeException) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
    }

    internal static void ApplyAlpha(byte[] pixels, int width, int height, ReadOnlySpan<float> mask, byte[] guide,
        int inputWidth, int inputHeight, int padLeft, int padTop, CancellationToken cancellation)
    {
        var min = 1f;
        var max = 0f;
        foreach (var value in mask)
        {
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }
        if (!float.IsFinite(max - min) || max < .2f || max - min < .05f)
            throw new InvalidDataException("Couldn't find a clear subject. Try a different image or use Plain backdrop.");

        var range = max - min;
        var boundaryDistance = BoundaryDistance(mask, min + ForegroundScore * range);
        var horizontal = new (int First, int Second, float Mix)[width];
        for (var x = 0; x < width; x++)
        {
            var coordinate = Math.Clamp(padLeft + (x + .5f) * inputWidth / width - .5f, 0, Edge - 1);
            var first = (int)coordinate;
            horizontal[x] = (first, Math.Min(first + 1, Edge - 1), coordinate - first);
        }
        for (var y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var coordinate = Math.Clamp(padTop + (y + .5f) * inputHeight / height - .5f, 0, Edge - 1);
            var row = (int)coordinate;
            var nextRow = Math.Min(row + 1, Edge - 1);
            var upper = mask.Slice(row * Edge, Edge);
            var lower = mask.Slice(nextRow * Edge, Edge);
            var guideTop = Math.Clamp(row - padTop, 0, inputHeight - 1) * inputWidth;
            var guideBottom = Math.Clamp(nextRow - padTop, 0, inputHeight - 1) * inputWidth;
            var verticalMix = coordinate - row;
            for (var x = 0; x < width; x++)
            {
                var (left, right, mix) = horizontal[x];
                var topLeft = upper[left];
                var topRight = upper[right];
                var bottomLeft = lower[left];
                var bottomRight = lower[right];
                var top = topLeft + (topRight - topLeft) * mix;
                var bottom = bottomLeft + (bottomRight - bottomLeft) * mix;
                var interpolated = top + (bottom - top) * verticalMix;
                var score = (interpolated - min) / range;
                var offset = (y * width + x) * 4;
                var maskIndex = (verticalMix < .5f ? row : nextRow) * Edge + (mix < .5f ? left : right);
                if (boundaryDistance[maskIndex] >= 2)
                {
                    if (score < ForegroundScore) pixels[offset + 3] = 0;
                    continue;
                }
                if (score is > .04f and < .96f)
                {
                    var guideLeft = Math.Clamp(left - padLeft, 0, inputWidth - 1);
                    var guideRight = Math.Clamp(right - padLeft, 0, inputWidth - 1);
                    var a = (1 - mix) * (1 - verticalMix) * ColorWeight(pixels, offset, guide, (guideTop + guideLeft) * 3);
                    var b = mix * (1 - verticalMix) * ColorWeight(pixels, offset, guide, (guideTop + guideRight) * 3);
                    var c = (1 - mix) * verticalMix * ColorWeight(pixels, offset, guide, (guideBottom + guideLeft) * 3);
                    var d = mix * verticalMix * ColorWeight(pixels, offset, guide, (guideBottom + guideRight) * 3);
                    var guided = (a * topLeft + b * topRight + c * bottomLeft + d * bottomRight) / (a + b + c + d);
                    score = (.25f * interpolated + .75f * guided - min) / range;
                }
                var edge = Math.Clamp((score - .16f) / .60f, 0, 1);
                var opacity = edge * edge * (3 - 2 * edge);
                pixels[offset + 3] = (byte)MathF.Round(pixels[offset + 3] * opacity);
            }
        }
    }

    private static byte[] BoundaryDistance(ReadOnlySpan<float> mask, float foreground)
    {
        var distance = new byte[Plane];
        Array.Fill(distance, (byte)2);
        for (var y = 0; y < Edge; y++)
            for (var x = 0; x < Edge; x++)
            {
                var index = y * Edge + x;
                var inside = mask[index] >= foreground;
                if (x > 0 && inside != (mask[index - 1] >= foreground))
                    distance[index] = distance[index - 1] = 0;
                if (y > 0 && inside != (mask[index - Edge] >= foreground))
                    distance[index] = distance[index - Edge] = 0;
            }

        for (var y = 0; y < Edge; y++)
            for (var x = 0; x < Edge; x++)
            {
                var index = y * Edge + x;
                if (distance[index] == 0) continue;
                if ((x > 0 && distance[index - 1] == 0) || (x + 1 < Edge && distance[index + 1] == 0) ||
                    (y > 0 && distance[index - Edge] == 0) || (y + 1 < Edge && distance[index + Edge] == 0))
                    distance[index] = 1;
            }
        return distance;
    }

    private static float ColorWeight(byte[] pixels, int offset, byte[] guide, int index)
    {
        var red = pixels[offset] - guide[index];
        var green = pixels[offset + 1] - guide[index + 1];
        var blue = pixels[offset + 2] - guide[index + 2];
        return 1f / (1 + (red * red + green * green + blue * blue) / 1800f);
    }

    public void Dispose()
    {
        if (model.IsValueCreated) model.Value.Dispose();
    }
}
