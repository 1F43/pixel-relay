// Tests recipe validation and plain backdrop removal.

using ImageMagick;
using PhotoBatch;
using Xunit;

public sealed class RecipeTests
{
    [Theory]
    [InlineData(255, 188, 255)]
    [InlineData(0, 0, 128)]
    public void DownsamplingAveragesLightAndExcludesInvisibleColors(byte whiteAlpha, byte expectedGray, byte expectedAlpha)
    {
        var pixels = new byte[16 * 16 * 4];
        for (var i = 0; i < 256; i++)
        {
            var white = i % 2 == 0;
            var value = white ? (byte)255 : (byte)0;
            pixels[4 * i] = pixels[4 * i + 1] = pixels[4 * i + 2] = value;
            pixels[4 * i + 3] = white ? whiteAlpha : (byte)255;
        }
        using var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings(16, 16, StorageType.Char, PixelMapping.RGBA));
        AreaResize.Resize(image, 2, 2);
        using var output = image.GetPixels();
        Assert.Equal(new[] {expectedGray, expectedGray, expectedGray, expectedAlpha}, output.ToByteArray(PixelMapping.RGBA)![..4]);
    }

    [Fact]
    public void PlainBackdropRemovesAShadedBackgroundAndRecoversBlendedEdges()
    {
        const int width = 120;
        const int height = 40;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var bg = (byte)(168 + 80 * x / (width - 1));
                var coverage = y is >= 8 and <= 32 && x is >= 30 and <= 90 ? x == 30 ? .5 : 1 : 0;
                var i = 4 * (y * width + x);
                for (var c = 0; c < 3; c++) pixels[i + c] = (byte)Math.Round(bg * (1 - coverage) + 42 * coverage);
                pixels[i + 3] = 255;
            }
        ImageProcessor.RemoveBorderColor(pixels, width, height, CancellationToken.None);
        var middle = 4 * 20 * width;
        Assert.Equal(0, pixels[middle + 110 * 4 + 3]);
        Assert.InRange(pixels[middle + 30 * 4 + 3], 124, 131);
        Assert.InRange(pixels[middle + 30 * 4], 41, 43);
        Assert.Equal(255, pixels[middle + 60 * 4 + 3]);
    }

    [Fact]
    public void GuidedMaskKeepsASharpColorEdge()
    {
        var mask = new float[320 * 320];
        for (var row = 0; row < 320; row++)
            Array.Fill(mask, 1f, row * 320, 160);
        var guide = new byte[320 * 3];
        for (var col = 0; col < 320; col++)
            guide[col * 3 + (col < 160 ? 0 : 2)] = 255;
        var pixels = new byte[640 * 4];
        for (var col = 0; col < 640; col++)
        {
            pixels[col * 4 + (col < 320 ? 0 : 2)] = 255;
            pixels[col * 4 + 3] = 255;
        }
        SubjectMask.ApplyAlpha(pixels, 640, 1, mask, guide, 320, 1, 0, 159, CancellationToken.None);
        Assert.InRange(pixels[319 * 4 + 3], 235, 255);
        Assert.InRange(pixels[320 * 4 + 3], 0, 20);
    }

    [Fact]
    public void MaskConfidenceDoesNotMakeSolidInteriorsTranslucent()
    {
        const int edge = 320;
        var mask = new float[edge * edge];
        var guide = new byte[edge * 3];
        var pixels = new byte[edge * 4];
        for (var y = 0; y < edge; y++)
        {
            Array.Fill(mask, .62f, y * edge + 40, 240);
            mask[y * edge + 80] = 1;
        }
        for (var x = 0; x < edge; x++) pixels[x * 4 + 3] = 255;
        pixels[161 * 4 + 3] = 112;

        SubjectMask.ApplyAlpha(pixels, edge, 1, mask, guide, edge, 1, 0, 159, CancellationToken.None);

        Assert.Equal(255, pixels[160 * 4 + 3]);
        Assert.Equal(112, pixels[161 * 4 + 3]);
        Assert.Equal(0, pixels[10 * 4 + 3]);
        Assert.InRange(pixels[40 * 4 + 3], 1, 254);
    }

    [Theory]
    [InlineData("png", true, true)]
    [InlineData("webp", true, true)]
    [InlineData("jpeg", true, false)]
    [InlineData("jpeg", false, true)]
    [InlineData("svg", false, false)]
    public void ChecksFormatAndTransparency(string format, bool retainsTransparency, bool expected)
    {
        Assert.Equal(expected, new Recipe(format, "both", "fit", 82, retainsTransparency).IsValid);
    }

    [Fact]
    public void RemovesConnectedBackdropAndPreservesEnclosedPixels()
    {
        var pixels = Enumerable.Repeat((byte)255, 25 * 4).ToArray();
        for (var y = 1; y < 4; y++)
            for (var x = 1; x < 4; x++)
                if (x != 2 || y != 2) Array.Clear(pixels, 4 * (y * 5 + x), 3);
        ImageProcessor.RemoveBorderColor(pixels, 5, 5, CancellationToken.None);
        Assert.Equal(0, pixels[3]);
        Assert.Equal(255, pixels[6 * 4 + 3]);
        Assert.Equal(255, pixels[12 * 4 + 3]);
    }

    [Fact]
    public void PlainBackdropPreservesTranslucentArtworkAndAWhiteInterior()
    {
        const int edge = 40;
        var pixels = Enumerable.Repeat((byte)255, edge * edge * 4).ToArray();
        for (var y = 8; y < 32; y++)
            for (var x = 8; x < 32; x++)
            {
                if (x is > 12 and < 27 && y is > 12 and < 27) continue;
                var offset = (y * edge + x) * 4;
                pixels[offset] = 55;
                pixels[offset + 1] = 85;
                pixels[offset + 2] = 135;
                pixels[offset + 3] = x == 8 ? (byte)96 : (byte)255;
            }

        ImageProcessor.RemoveBorderColor(pixels, edge, edge, CancellationToken.None);
        byte AlphaAt(int x, int y) => pixels[(y * edge + x) * 4 + 3];
        Assert.Equal(0, AlphaAt(7, 16));
        Assert.Equal(96, AlphaAt(8, 16));
        Assert.Equal(255, AlphaAt(10, 16));
        Assert.Equal(255, AlphaAt(20, 20));
    }

    [Fact]
    public void ASubjectInTheTopLeftDoesNotSetTheBackdropColor()
    {
        var pixels = Enumerable.Repeat((byte)255, 16 * 4).ToArray();
        Array.Clear(pixels, 0, 3);
        ImageProcessor.RemoveBorderColor(pixels, 4, 4, CancellationToken.None);
        Assert.Equal(255, pixels[3]);
        Assert.Equal(0, pixels[7]);
        Assert.Equal(0, pixels[^1]);
    }

    [Fact]
    public void RejectsInvalidCropsAndUnsupportedLimits()
    {
        Assert.False(new CropBox(.8, .5, .3, .1).IsValid);
        Assert.True(new CropBox(.25, .25, .75, .75).IsValid);
        var recipe = new Recipe("webp", "custom", "fit", 90, false, 300, 50);
        Assert.True(recipe.IsValid);
        Assert.False((recipe with { Format = "png" }).IsValid);
        Assert.False((recipe with { MaxEdge = 0 }).IsValid);
    }
}
