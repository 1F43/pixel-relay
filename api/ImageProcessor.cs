// Decodes, edits, and exports images and their previews.

using ImageMagick;

namespace PhotoBatch;

public interface IImageProcessor
{
    Task<List<ImageOutput>> ProcessAsync(BatchImage input, Recipe recipe, CancellationToken cancellation);
}

public sealed class ImageProcessor(JobFiles files, SubjectMask subjects) : IImageProcessor
{
    public async Task<List<ImageOutput>> ProcessAsync(BatchImage input, Recipe recipe, CancellationToken cancellation)
    {
        var source = await File.ReadAllBytesAsync(files.Source(input.SourceKey), cancellation);
        using var image = Decode(source, input.OriginalName, out var inputFormat);
        using var original = recipe.Crop != "fit" || recipe.Sizes == "exact" || recipe.RemoveBackground
            ? image.Clone() : null;
        if (NeedsPreview(input.OriginalName))
            await File.WriteAllBytesAsync(files.SourcePreview(input.SourceKey), image.ToByteArray(MagickFormat.Png), cancellation);
        if (recipe.RemoveBackground)
        {
            byte[] pixels;
            using (var data = image.GetPixels())
                pixels = data.ToByteArray(PixelMapping.RGBA) ?? throw new InvalidDataException("Unable to read pixels.");
            if (recipe.BackgroundMode == "subject") subjects.Apply(image, pixels, cancellation);
            else RemoveBorderColor(pixels, (int)image.Width, (int)image.Height, cancellation, recipe.Tolerance);
            if (recipe.MaskEdits?.TryGetValue(input.Id, out var strokes) == true)
                MaskBrush.Apply(image, pixels, strokes, cancellation);
            for (var offset = 0; offset < pixels.Length; offset += 4)
                if (pixels[offset + 3] == 0)
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 0;
            var settings = new PixelReadSettings(image.Width, image.Height, StorageType.Char, PixelMapping.RGBA);
            image.ReadPixels(pixels, settings);
        }
        using var maskPreview = recipe.PrepareMaskPreview ? image.Clone() : null;
        if (recipe.Format is "jpeg" or "bmp")
        {
            image.BackgroundColor = recipe.Matte == "black" ? MagickColors.Black : MagickColors.White;
            image.Alpha(AlphaAction.Remove);
        }
        Crop(image, recipe, input.Id);
        var (encoder, extension) = recipe.Format switch
        {
            "jpeg" => (MagickFormat.Jpeg, "jpg"),
            "png" => (MagickFormat.Png, "png"),
            "avif" => (MagickFormat.Avif, "avif"),
            "gif" => (MagickFormat.Gif, "gif"),
            "bmp" => (MagickFormat.Bmp3, "bmp"),
            "tiff" => (MagickFormat.Tiff, "tiff"),
            "png8" => (MagickFormat.Png8, "png"),
            "jxl" => (MagickFormat.Jxl, "jxl"),
            "jp2" => (MagickFormat.Jp2, "jp2"),
            "ico" => (MagickFormat.Ico, "ico"),
            "psd" => (MagickFormat.Psd, "psd"),
            "qoi" => (MagickFormat.Qoi, "qoi"),
            "tga" => (MagickFormat.Tga, "tga"),
            "auto" or "webp" or "webp-lossless" => (MagickFormat.WebP, "webp"),
            _ => throw new InvalidDataException("Unknown output format.")
        };
        var sizes = recipe.Sizes switch
        {
            "web" => new[] { ("web", 1600) },
            "thumbnail" => [("thumbnails", 400)],
            "both" => [("web", 1600), ("thumbnails", 400)],
            "custom" => [("images", recipe.MaxEdge!.Value)],
            _ => [("images", int.MaxValue)]
        };
        var results = new List<ImageOutput>();
        if (original is not null && !recipe.RemoveBackground) Crop(original, recipe, input.Id);
        try
        {
            foreach (var (folder, limit) in sizes)
            {
                cancellation.ThrowIfCancellationRequested();
                using var output = image.Clone();
                output.FilterType = FilterType.Lanczos;
                if (recipe.Sizes == "exact") ResizeExact(output, recipe);
                else Fit(output, (uint)(encoder == MagickFormat.Ico ? Math.Min(256, limit) : limit));
                var originalExtension = inputFormat == MagickFormat.Jpeg ? "jpg" : inputFormat.ToString().ToLowerInvariant();
                var canKeepOriginal = !recipe.RemoveBackground && recipe.Crop == "fit" && recipe.Sizes != "exact" &&
                    output.Width == image.Width && output.Height == image.Height && MimeType("." + originalExtension).Length != 0 &&
                    (recipe.Format == "auto" || (recipe.CompressionOnly && encoder == inputFormat)) &&
                    (recipe.TargetKB is null || source.Length <= recipe.TargetKB * 1024);
                var encoded = canKeepOriginal && recipe.TargetKB.HasValue ? source : Encode(output, encoder, recipe, cancellation);
                var keptOriginal = canKeepOriginal && encoded.Length >= source.Length &&
                    output.Width == image.Width && output.Height == image.Height;
                var outputExtension = keptOriginal ? originalExtension : extension;
                if (keptOriginal) encoded = source;
                var file = new ImageOutput
                {
                    FileName = ExportName(input.OriginalName, folder, outputExtension, recipe.FileNaming),
                    ContentType = MimeType("." + outputExtension), Width = (int)output.Width, Height = (int)output.Height,
                    Bytes = encoded.Length, KeptOriginal = keptOriginal
                };
                results.Add(file);
                await File.WriteAllBytesAsync(files.Output(file.Id), encoded, cancellation);
                if (results.Count == 1 && maskPreview is not null && original is not null)
                {
                    using var sourcePreview = original.Clone();
                    Fit(sourcePreview, 1200);
                    Fit(maskPreview, 1200);
                    await File.WriteAllBytesAsync(files.MaskSource(file.Id), sourcePreview.ToByteArray(MagickFormat.Png), cancellation);
                    await File.WriteAllBytesAsync(files.MaskPreview(file.Id), maskPreview.ToByteArray(MagickFormat.Png), cancellation);
                }
                if (original is not null)
                {
                    using var aligned = original.Clone();
                    aligned.FilterType = FilterType.Lanczos;
                    if (recipe.RemoveBackground) Crop(aligned, recipe, input.Id);
                    if (recipe.Sizes == "exact") ResizeExact(aligned, recipe);
                    ResizeToDimensions(aligned, output.Width, output.Height);
                    Fit(aligned, 1600);
                    await File.WriteAllBytesAsync(files.AlignedSource(file.Id), aligned.ToByteArray(MagickFormat.Png), cancellation);
                }
                if (NeedsPreview(file.FileName))
                {
                    using var preview = Decode(encoded, file.FileName);
                    await File.WriteAllBytesAsync(files.Preview(file.Id), preview.ToByteArray(MagickFormat.Png), cancellation);
                }
                Fit(output, 112);
                output.Quality = 78;
                await File.WriteAllBytesAsync(files.Thumbnail(file.Id), output.ToByteArray(MagickFormat.WebP), cancellation);
            }
            return results;
        }
        catch
        {
            foreach (var file in results) files.DeleteOutput(file.Id);
            throw;
        }
    }

    private static string ExportName(string originalName, string folder, string extension, string naming)
    {
        var stem = new string(Path.GetFileNameWithoutExtension(originalName)
            .Where(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or ' ').Take(80).ToArray()).Trim();
        if (stem.Length == 0) stem = "image";
        var suffix = naming == "variant" ? folder switch { "web" => "-web", "thumbnails" => "-thumb", _ => "" } : "";
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) stem = "_" + stem;
        return $"{folder}/{stem}{suffix}.{extension}";
    }

    internal static string MimeType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jfif" => "image/jpeg", ".png" => "image/png",
        ".webp" => "image/webp", ".avif" => "image/avif", ".gif" => "image/gif", ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff", ".jxl" => "image/jxl", ".jp2" => "image/jp2",
        ".heic" => "image/heic", ".heif" => "image/heif", ".ico" => "image/x-icon",
        ".psd" => "image/vnd.adobe.photoshop", ".qoi" => "image/qoi", ".tga" => "image/x-tga",
        _ => ""
    };

    internal static bool NeedsPreview(string name) => MimeType(name) is not
        ("image/jpeg" or "image/png" or "image/webp" or "image/avif" or "image/gif" or "image/bmp");

    internal static MagickImage Decode(byte[] source, string name) => Decode(source, name, out _);

    private static MagickImage Decode(byte[] source, string name, out MagickFormat format)
    {
        ReadOnlySpan<byte> bytes = source;
        format = bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? MagickFormat.Png
            : bytes.StartsWith(new byte[] { 255, 216, 255 }) ? MagickFormat.Jpeg
            : bytes.StartsWith("RIFF"u8) && bytes.Length >= 12 && bytes[8..12].SequenceEqual("WEBP"u8) ? MagickFormat.WebP
            : bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) ? MagickFormat.Gif
            : bytes.StartsWith("BM"u8) ? MagickFormat.Bmp
            : bytes.Length >= 12 && bytes[4..12].SequenceEqual("ftypavif"u8) ? MagickFormat.Avif
            : bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8) &&
              (bytes[8..12].SequenceEqual("heic"u8) || bytes[8..12].SequenceEqual("heix"u8) ||
               bytes[8..12].SequenceEqual("mif1"u8) || bytes[8..12].SequenceEqual("hevc"u8)) ? MagickFormat.Heic
            : bytes.StartsWith("II*\0"u8) || bytes.StartsWith("MM\0*"u8) ? MagickFormat.Tiff
            : bytes.StartsWith("8BPS"u8) ? MagickFormat.Psd
            : bytes.StartsWith("qoif"u8) ? MagickFormat.Qoi
            : bytes.StartsWith(new byte[] { 0, 0, 1, 0 }) ? MagickFormat.Ico
            : bytes.StartsWith(new byte[] { 255, 10 }) || bytes.StartsWith(new byte[] { 0,0,0,12,74,88,76,32 }) ? MagickFormat.Jxl
            : bytes.StartsWith(new byte[] { 0,0,0,12,106,80,32,32 }) ? MagickFormat.Jp2
            : MimeType(name) == "image/x-tga" && bytes.Length >= 18 && bytes[2] is 1 or 2 or 3 or 9 or 10 or 11 ? MagickFormat.Tga
            : throw new InvalidDataException("Unsupported or damaged image. Replace it and try again.");
        var settings = new MagickReadSettings { Format = format, FrameCount = 1 };
        try
        {
            var info = new MagickImageInfo(source, settings);
            if ((long)info.Width * info.Height > 24_000_000)
                throw new InvalidDataException("The source exceeds 24 megapixels.");
            var image = new MagickImage(source, settings);
            try
            {
                image.AutoOrient();
                if (image.GetColorProfile() is null || !image.TransformColorSpace(ColorProfiles.SRGB))
                    image.ColorSpace = ColorSpace.sRGB;
                image.Strip();
                image.ResetPage();
                return image;
            }
            catch { image.Dispose(); throw; }
        }
        catch (MagickException error)
        {
            throw new InvalidDataException("The file could not be decoded. Replace it with a valid image.", error);
        }
    }

    private static void Crop(IMagickImage<byte> image, Recipe recipe, Guid id)
    {
        if (recipe.Crop == "fit") return;
        if (recipe.Crop == "manual")
        {
            var box = recipe.Regions![id];
            var x = Math.Min(image.Width - 1, (uint)Math.Round(box.X * image.Width));
            var y = Math.Min(image.Height - 1, (uint)Math.Round(box.Y * image.Height));
            var width = Math.Clamp((uint)Math.Round(box.Width * image.Width), 1, image.Width - x);
            var height = Math.Clamp((uint)Math.Round(box.Height * image.Height), 1, image.Height - y);
            image.Crop(new MagickGeometry((int)x, (int)y, width, height));
        }
        else
        {
            var ratio = recipe.Crop switch { "wide" => 16d / 9, "portrait" => 4d / 5, _ => 1d };
            var width = Math.Min(image.Width, image.Height * ratio);
            image.Crop(Math.Max(1, (uint)Math.Round(width)), Math.Max(1, (uint)Math.Round(width / ratio)), Gravity.Center);
        }
        image.ResetPage();
    }

    private static void Fit(IMagickImage<byte> image, uint edge)
    {
        var longest = Math.Max(image.Width, image.Height);
        if (longest <= edge) return;
        var scale = (double)edge / longest;
        ResizeToDimensions(image, Math.Max(1, (uint)Math.Round(image.Width * scale, MidpointRounding.AwayFromZero)),
            Math.Max(1, (uint)Math.Round(image.Height * scale, MidpointRounding.AwayFromZero)));
    }

    private static void ResizeExact(IMagickImage<byte> image, Recipe recipe)
    {
        var width = (uint)recipe.Width!.Value;
        var height = (uint)recipe.Height!.Value;
        if (recipe.FrameFit == "pad")
        {
            if (image.Width == width && image.Height == height) return;
            var scale = Math.Min((double)width / image.Width, (double)height / image.Height);
            ResizeToDimensions(image, Math.Max(1, (uint)Math.Round(image.Width * scale, MidpointRounding.AwayFromZero)),
                Math.Max(1, (uint)Math.Round(image.Height * scale, MidpointRounding.AwayFromZero)));
            var opaque = recipe.Format is "jpeg" or "bmp";
            var fill = opaque
                ? recipe.Matte == "black" ? MagickColors.Black : MagickColors.White
                : MagickColors.Transparent;
            if (!opaque) image.Alpha(AlphaAction.Set);
            image.Extent(width, height, Gravity.Center, fill);
            image.ResetPage();
            return;
        }
        var ratio = (double)width / height;
        var cropWidth = Math.Min(image.Width, image.Height * ratio);
        var innerWidth = Math.Max(1, (uint)Math.Round(cropWidth));
        var innerHeight = Math.Max(1, (uint)Math.Round(cropWidth / ratio));
        if (innerWidth != image.Width || innerHeight != image.Height)
        {
            image.Crop(innerWidth, innerHeight, Gravity.Center);
            image.ResetPage();
        }
        ResizeToDimensions(image, width, height);
    }

    private static void ResizeToDimensions(IMagickImage<byte> image, uint width, uint height)
    {
        if (image.Width >= width && image.Height >= height && (image.Width >= width * 2 || image.Height >= height * 2))
            AreaResize.Resize(image, (int)width, (int)height);
        else if (image.Width != width || image.Height != height)
            image.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true });
    }

    private static byte[] Encode(IMagickImage<byte> image, MagickFormat format, Recipe recipe, CancellationToken cancellation)
    {
        if (format == MagickFormat.Png8 && image.HasAlpha)
        {
            using var indexed = image.Clone();
            if (indexed.TotalColors > 256) indexed.ColorType = ColorType.PaletteAlpha;
            indexed.Settings.SetDefine(MagickFormat.Png, "exclude-chunk", "bKGD");
            indexed.Settings.SetDefine(MagickFormat.Png, "compression-level", 9);
            return indexed.ToByteArray(MagickFormat.Png);
        }
        if (format == MagickFormat.Avif) image.Settings.SetDefine(MagickFormat.Heic, "speed", 7);
        if (format == MagickFormat.Tiff) image.Settings.Compression = CompressionMethod.Zip;
        if (recipe.Format == "webp-lossless") image.Settings.SetDefine(MagickFormat.WebP, "lossless", true);
        else if (format is MagickFormat.Jpeg or MagickFormat.WebP or MagickFormat.Avif or MagickFormat.Jxl or MagickFormat.Jp2)
            image.Quality = (uint)recipe.Quality;
        if (format is MagickFormat.Png or MagickFormat.Png8)
            image.Settings.SetDefine(MagickFormat.Png, "compression-level", 9);
        var graphic = (recipe.Format == "auto" || format == MagickFormat.Jpeg) && IsLimitedPalette(image);
        if (format == MagickFormat.Jpeg && (recipe.Quality >= 85 || graphic))
            image.Settings.SetDefine(MagickFormat.Jpeg, "sampling-factor", "4:4:4");
        if (format == MagickFormat.WebP)
        {
            image.Settings.SetDefine(format, "use-sharp-yuv", true);
            if (graphic)
            {
                using var lossless = image.Clone();
                lossless.Settings.SetDefine(format, "lossless", true);
                var bytes = lossless.ToByteArray(format);
                if (recipe.TargetKB is null || bytes.Length <= recipe.TargetKB * 1024) return bytes;
            }
        }
        if (recipe.TargetKB is not int target) return image.ToByteArray(format);

        var byteLimit = target * 1024;
        var lowestQuality = recipe.ResizeToTarget ? Math.Min(45, recipe.Quality) : 1;
        var encoded = FitFileSize(image, format, recipe.Quality, lowestQuality, byteLimit, cancellation, out var smallest);
        if (encoded is not null) return encoded;
        if (!recipe.ResizeToTarget)
            throw new InvalidDataException($"Can't fit {target} KB. Raise the limit or reduce dimensions.");

        var upper = Math.Max(image.Width, image.Height);
        uint lower = 0;
        for (var pass = 0; upper - lower > 1 && pass < 10; pass++)
        {
            cancellation.ThrowIfCancellationRequested();
            var scale = Math.Clamp(Math.Sqrt((double)byteLimit / smallest) * .92, .15, .85);
            var edge = lower == 0
                ? Math.Max(1, (uint)Math.Floor(upper * scale))
                : lower + (upper - lower) / 2;
            using var candidate = image.Clone();
            Fit(candidate, edge);
            candidate.Quality = (uint)lowestQuality;
            var size = candidate.ToByteArray(format).Length;
            if (size <= byteLimit) lower = edge;
            else
            {
                upper = edge;
                smallest = size;
            }
        }
        if (lower > 0)
        {
            Fit(image, lower);
            encoded = FitFileSize(image, format, recipe.Quality, lowestQuality, byteLimit, cancellation, out _);
            if (encoded is not null) return encoded;
        }
        throw new InvalidDataException($"Can't fit {target} KB. Raise the limit or reduce dimensions.");
    }

    private static bool IsLimitedPalette(IMagickImage<byte> image)
    {
        using var sample = image.Clone();
        if (Math.Max(sample.Width, sample.Height) > 96) sample.Sample(96, 96);
        using var pixels = sample.GetPixels();
        var rgba = pixels.ToByteArray(PixelMapping.RGBA);
        if (rgba is null) return false;
        var colors = new HashSet<uint>();
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] == 0) continue;
            colors.Add(BitConverter.ToUInt32(rgba, i));
            if (colors.Count > 128) return false;
        }
        return true;
    }

    private static byte[]? FitFileSize(IMagickImage<byte> image, MagickFormat format, int quality, int lowestQuality, int limit,
        CancellationToken cancellation, out int smallest)
    {
        image.Quality = (uint)quality;
        var encoded = image.ToByteArray(format);
        smallest = encoded.Length;
        if (smallest <= limit) return encoded;
        byte[]? best = null;
        int low = lowestQuality, high = quality - 1;
        while (low <= high)
        {
            cancellation.ThrowIfCancellationRequested();
            var level = (low + high) / 2;
            image.Quality = (uint)level;
            var attempt = image.ToByteArray(format);
            smallest = Math.Min(smallest, attempt.Length);
            if (attempt.Length <= limit)
            {
                best = attempt;
                low = level + 1;
            }
            else high = level - 1;
        }
        return best;
    }

    internal static void RemoveBorderColor(byte[] pixels, int width, int height, CancellationToken cancellation, int tolerance = 48)
    {
        var counts = new int[4096];
        var representatives = new int[4096];
        var best = 0;
        var seed = -1;
        var edgePixels = 0;
        var transparentEdgePixels = 0;
        void Sample(int x, int y)
        {
            var offset = (y * width + x) * 4;
            edgePixels++;
            if (pixels[offset + 3] < 128)
            {
                transparentEdgePixels++;
                return;
            }
            var bucket = (pixels[offset] & 240) << 4 | (pixels[offset + 1] & 240) | pixels[offset + 2] >> 4;
            if (counts[bucket]++ == 0) representatives[bucket] = offset;
            if (counts[bucket] <= best) return;
            best = counts[bucket];
            seed = representatives[bucket];
        }
        for (var x = 0; x < width; x++)
        {
            Sample(x, 0);
            if (height > 1) Sample(x, height - 1);
        }
        for (var y = 1; y + 1 < height; y++)
        {
            Sample(0, y);
            if (width > 1) Sample(width - 1, y);
        }
        if (seed < 0 || 2 * transparentEdgePixels >= edgePixels) return;

        var backdrop = StudioBackdrop.Estimate(pixels, width, height);
        var region = backdrop is null ? null : new byte[width * height];
        if (region is not null)
            for (var i = 0; i < region.Length; i++)
                if (pixels[4 * i + 3] != 255) region[i] = 2;
        var dominant = StudioBackdrop.Color(pixels, seed / 4);
        var queue = new Queue<int>();
        void Add(int x, int y)
        {
            var index = y * width + x;
            var offset = index * 4;
            if (pixels[offset + 3] == 0) return;
            var background = backdrop?.At(x, y) ?? dominant;
            if (System.Numerics.Vector3.DistanceSquared(StudioBackdrop.Color(pixels, index), background) > tolerance * tolerance) return;
            pixels[offset + 3] = 0;
            if (region is not null) region[index] |= 1;
            queue.Enqueue(index);
        }
        for (var x = 0; x < width; x++)
        {
            Add(x, 0);
            Add(x, height - 1);
        }
        for (var y = 1; y < height - 1; y++)
        {
            Add(0, y);
            Add(width - 1, y);
        }
        var processed = 0;
        while (queue.TryDequeue(out var position))
        {
            if ((processed++ & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            var x = position % width;
            var y = position / width;
            if (x > 0) Add(x - 1, y);
            if (y > 0) Add(x, y - 1);
            if (x + 1 < width) Add(x + 1, y);
            if (y + 1 < height) Add(x, y + 1);
        }
        if (backdrop is not null && region is not null) backdrop.Refine(pixels, region, cancellation);
    }
}
