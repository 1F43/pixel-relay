// Defines the job data, database mapping, and file storage paths.

using Microsoft.EntityFrameworkCore;

namespace PhotoBatch;

public enum ImageState { Queued, Processing, Ready, Failed }

public sealed record CropBox(double X, double Y, double Width, double Height)
{
    public bool IsValid => X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
                           X + Width <= 1.000001 && Y + Height <= 1.000001;
}

public sealed record Recipe(string Format, string Sizes, string Crop, int Quality, bool RemoveBackground,
    int? MaxEdge = null, int? TargetKB = null, int Tolerance = 48, Dictionary<Guid, CropBox>? Regions = null,
    string BackgroundMode = "plain", int? Width = null, int? Height = null, bool ResizeToTarget = false,
    string Matte = "white", string FrameFit = "fill", string FileNaming = "variant",
    Dictionary<Guid, MaskStroke[]>? MaskEdits = null, bool PrepareMaskPreview = false, bool CompressionOnly = false)
{
    public bool IsValid =>
        Format is "auto" or "webp" or "jpeg" or "png" or "avif" or "gif" or "bmp" or "tiff" or "webp-lossless" or "png8"
            or "jxl" or "jp2" or "ico" or "psd" or "qoi" or "tga" &&
        (Sizes is "original" or "web" or "thumbnail" or "both" ||
         Sizes == "custom" && MaxEdge is >= 1 and <= 12000 ||
         Sizes == "exact" && Width is >= 1 and <= 12000 && Height is >= 1 and <= 12000 &&
         (long)Width.Value * Height.Value <= 24_000_000 && Format != "ico") &&
        Crop is "fit" or "square" or "wide" or "portrait" or "manual" &&
        Quality is >= 1 and <= 100 && Tolerance is >= 1 and <= 150 &&
        BackgroundMode is "plain" or "subject" && Matte is "white" or "black" &&
        FrameFit is "fill" or "pad" &&
        FileNaming is "variant" or "original" &&
        (!RemoveBackground || Format is not ("jpeg" or "bmp")) &&
        (!ResizeToTarget || TargetKB.HasValue && Sizes != "exact") &&
        (TargetKB is null || TargetKB is >= 1 and <= 15360 && Format is "auto" or "jpeg" or "webp");
}

public sealed class Batch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAtUtc { get; set; }
    public bool DeleteRequested { get; set; }
    public bool IsPreview { get; set; }
    public required string RecipeJson { get; set; }
    public List<BatchImage> Images { get; set; } = [];
}

public sealed class BatchImage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BatchId { get; set; }
    public required string OriginalName { get; set; }
    public required string SourceKey { get; set; }
    public long SourceBytes { get; set; }
    public ImageState State { get; set; }
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public List<ImageOutput> Outputs { get; set; } = [];
}

public sealed class ImageOutput
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BatchImageId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public bool KeptOriginal { get; set; }
}

public sealed class JobsDb(DbContextOptions<JobsDb> options) : DbContext(options)
{
    public DbSet<Batch> Batches => Set<Batch>();
    public DbSet<BatchImage> Images => Set<BatchImage>();
    public DbSet<ImageOutput> Outputs => Set<ImageOutput>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<BatchImage>().HasIndex(image => new { image.State, image.BatchId });
        model.Entity<BatchImage>().Property(image => image.State).HasConversion<string>();
    }
}

public sealed class JobFiles(string root)
{
    public string Source(string key) => Path.Combine(root, $"source-{key}");
    public string Output(Guid id) => Path.Combine(root, $"output-{id:N}");
    public string SourcePreview(string key) => Source(key) + ".png";
    public string Thumbnail(Guid id) => Output(id) + ".thumb";
    public string Preview(Guid id) => Output(id) + ".png";
    public string AlignedSource(Guid id) => Output(id) + ".before.png";
    public string MaskSource(Guid id) => Output(id) + ".mask-source.png";
    public string MaskPreview(Guid id) => Output(id) + ".mask-preview.png";
    public void DeleteOutput(Guid id)
    {
        File.Delete(Output(id));
        File.Delete(Thumbnail(id));
        File.Delete(Preview(id));
        File.Delete(AlignedSource(id));
        File.Delete(MaskSource(id));
        File.Delete(MaskPreview(id));
    }
    public string Archive() => Path.Combine(root, $"archive-{Guid.NewGuid():N}.zip");
}
