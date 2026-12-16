// Defines HTTP endpoints for uploads, job status, retries, and downloads.

using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PhotoBatch;

internal static class BatchEndpoints
{
    private const int MaxFiles = 20;
    internal const long MaxFileSize = 15 * 1024 * 1024;
    internal const long MaxRequestSize = MaxFiles * MaxFileSize + 1024 * 1024;

    internal static void MapBatchEndpoints(this WebApplication app)
    {
        var previewSlots = new SemaphoreSlim(2);
        app.Lifetime.ApplicationStopped.Register(() => previewSlots.Dispose());
        app.MapPost("/api/source-preview", async (HttpRequest request, CancellationToken cancellation) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest();
            var form = await ReadUploadAsync(request, cancellation);
            if (form is null || form.Files.Count != 1 || !ValidFile(form.Files[0])) return Results.BadRequest();
            var file = form.Files[0];
            await previewSlots.WaitAsync(cancellation);
            try
            {
                using var source = new MemoryStream((int)file.Length);
                await file.CopyToAsync(source, cancellation);
                using var image = ImageProcessor.Decode(source.GetBuffer(), file.FileName);
                return Results.File(image.ToByteArray(ImageMagick.MagickFormat.Png), "image/png");
            }
            catch (InvalidDataException error) { return Results.BadRequest(new {error = error.Message}); }
            finally { previewSlots.Release(); }
        });

        app.MapPost("/api/batches", async (HttpRequest request, JobsDb db, JobFiles storage, TimeProvider time,
            BatchRetention retention, WorkSignal signal, CancellationToken cancellation) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "Select image files first." });
            var form = await ReadUploadAsync(request, cancellation);
            if (form is null) return Results.BadRequest(new { error = "The upload could not be read." });
            Recipe? recipe;
            try { recipe = JsonSerializer.Deserialize<Recipe>(form["recipe"].ToString(), JsonSerializerOptions.Web); }
            catch (JsonException) { recipe = null; }
            if (recipe?.IsValid != true) return Results.BadRequest(new { error = "Choose valid export settings." });
            var inputs = form.Files.ToList();
            if (form.TryGetValue("sourceIds", out var manifest))
            {
                string?[]? tokens;
                try { tokens = JsonSerializer.Deserialize<string?[]>(manifest.ToString()); }
                catch (JsonException) { tokens = null; }
                if (tokens is null || tokens.Length is < 1 or > MaxFiles || tokens.Count(token => token is null) != inputs.Count)
                    return Results.BadRequest(new { error = "Invalid upload references." });
                var stored = await db.Images.AsNoTracking().Where(image => tokens.Contains(image.SourceKey) &&
                    db.Batches.Any(batch => batch.Id == image.BatchId && !batch.DeleteRequested))
                    .ToDictionaryAsync(image => image.SourceKey, cancellation);
                var uploads = new Queue<IFormFile>(inputs);
                inputs.Clear();
                foreach (var token in tokens)
                {
                    if (token is null) { inputs.Add(uploads.Dequeue()); continue; }
                    if (!stored.TryGetValue(token, out var image)) return Results.StatusCode(StatusCodes.Status410Gone);
                    try
                    {
                        var stream = new FileStream(storage.Source(token), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                        request.HttpContext.Response.RegisterForDispose(stream);
                        inputs.Add(new FormFile(stream, 0, stream.Length, "files", image.OriginalName));
                    }
                    catch (FileNotFoundException) { return Results.StatusCode(StatusCodes.Status410Gone); }
                }
            }
            if (inputs.Count is < 1 or > MaxFiles || inputs.Any(file => !ValidFile(file)))
                return Results.BadRequest(new { error = "Choose 1–20 supported images, up to 15 MB each." });
            CropBox[]? crops = null;
            if (recipe.Crop == "manual")
            {
                try { crops = JsonSerializer.Deserialize<CropBox[]>(form["crops"].ToString(), JsonSerializerOptions.Web); }
                catch (JsonException) { }
                if (crops?.Length != inputs.Count || crops.Any(box => box?.IsValid != true))
                    return Results.BadRequest(new { error = "Choose a valid crop for each image." });
            }
            MaskStroke[][]? edits = null;
            if (recipe.RemoveBackground && form.TryGetValue("maskEdits", out var maskJson))
            {
                try { edits = JsonSerializer.Deserialize<MaskStroke[][]>(maskJson.ToString(), JsonSerializerOptions.Web); }
                catch (JsonException) { }
                if (edits?.Length != inputs.Count || edits.Any(strokes => strokes is null ||
                    strokes.Length > 32 || strokes.Any(stroke => stroke?.IsValid != true) ||
                    strokes.Sum(stroke => stroke.Points.Length) > 512))
                    return Results.BadRequest(new { error = "The cutout edits are invalid or too long." });
            }
            var preview = form["preview"] == "true" && inputs.Count == 1;
            recipe = recipe with
            {
                Regions = crops is null ? null : [],
                MaskEdits = edits is null ? null : [],
                PrepareMaskPreview = recipe.RemoveBackground && preview
            };
            var now = time.GetUtcNow().UtcDateTime;
            var batch = new Batch
            {
                RecipeJson = "", CreatedAt = now, IsPreview = preview,
                ExpiresAtUtc = now + (preview ? retention.PreviewLifetime : retention.BatchLifetime)
            };
            try
            {
                foreach (var file in inputs)
                {
                    var input = new BatchImage
                    {
                        OriginalName = CleanFileName(file.FileName), SourceKey = Guid.NewGuid().ToString("N"),
                        SourceBytes = file.Length
                    };
                    if (crops != null) recipe.Regions![input.Id] = crops[batch.Images.Count];
                    if (edits is not null && edits[batch.Images.Count] is { Length: > 0 } strokes)
                        recipe.MaskEdits![input.Id] = strokes;
                    batch.Images.Add(input);
                    await using var output = File.Create(storage.Source(input.SourceKey));
                    await file.CopyToAsync(output, cancellation);
                }
                batch.RecipeJson = JsonSerializer.Serialize(recipe);
                db.Add(batch);
                await db.SaveChangesAsync(cancellation);
                signal.Notify();
                return Results.Accepted($"/api/batches/{batch.Id}", Describe(batch, storage));
            }
            catch
            {
                foreach (var input in batch.Images) File.Delete(storage.Source(input.SourceKey));
                throw;
            }
        });

        app.MapGet("/api/batches", (JobsDb db, CancellationToken cancellation) => db.Batches.AsNoTracking()
            .Where(batch => !batch.IsPreview && !batch.DeleteRequested).OrderByDescending(batch => batch.CreatedAt)
            .ThenByDescending(batch => batch.Id).Select(batch => batch.Id).ToListAsync(cancellation));

        app.MapGet("/api/batches/{id:guid}", async (Guid id, JobsDb db, JobFiles storage, CancellationToken cancellation) =>
        {
            var batch = await db.Batches.AsNoTracking().Include(job => job.Images).ThenInclude(image => image.Outputs)
                .SingleOrDefaultAsync(job => job.Id == id && !job.DeleteRequested, cancellation);
            return batch is null ? Results.NotFound() : Results.Ok(Describe(batch, storage));
        });

        app.MapDelete("/api/batches/{id:guid}", async (Guid id, JobsDb db, BatchCleanup cleanup, CancellationToken cancellation) =>
        {
            if (await cleanup.DeleteAsync(id, db, cancellation)) return Results.NoContent();
            return await db.Batches.AnyAsync(batch => batch.Id == id && !batch.DeleteRequested, cancellation)
                ? Results.Conflict(new { error = "Wait for this batch to finish before deleting it." })
                : Results.NotFound();
        });

        app.MapPost("/api/batches/{id:guid}/images/{imageId:guid}/retry",
            async (Guid id, Guid imageId, JobsDb db, WorkSignal signal, CancellationToken cancellation) =>
        {
            var requeued = await db.Images.Where(image => image.BatchId == id && image.Id == imageId && image.State == ImageState.Failed &&
                    db.Batches.Any(batch => batch.Id == id && !batch.DeleteRequested))
                .ExecuteUpdateAsync(update => update.SetProperty(image => image.State, ImageState.Queued)
                    .SetProperty(image => image.Error, (string?)null), cancellation);
            if (requeued == 1) signal.Notify();
            return requeued == 1 ? Results.Accepted() : Results.Conflict(new { error = "Only failed images can be retried." });
        });

        app.MapPost("/api/batches/{id:guid}/images/{imageId:guid}/replace",
            async (Guid id, Guid imageId, HttpRequest request, JobsDb db, JobFiles storage, WorkSignal signal, CancellationToken cancellation) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "Select a replacement image." });
            var form = await ReadUploadAsync(request, cancellation);
            if (form is null || form.Files.Count != 1 || !ValidFile(form.Files[0]))
                return Results.BadRequest(new { error = "Choose one supported image up to 15 MB." });
            var image = await db.Images.AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.BatchId == id && candidate.Id == imageId &&
                    db.Batches.Any(batch => batch.Id == id && !batch.DeleteRequested), cancellation);
            if (image?.State != ImageState.Failed)
                return Results.Conflict(new { error = "Only failed images can be replaced." });
            var file = form.Files[0];
            var key = Guid.NewGuid().ToString("N");
            var changed = false;
            try
            {
                await using (var output = File.Create(storage.Source(key)))
                    await file.CopyToAsync(output, cancellation);
                changed = await db.Images.Where(candidate => candidate.Id == imageId && candidate.State == ImageState.Failed &&
                    candidate.Attempts == image.Attempts && candidate.SourceKey == image.SourceKey &&
                    db.Batches.Any(batch => batch.Id == id && !batch.DeleteRequested))
                    .ExecuteUpdateAsync(update => update.SetProperty(candidate => candidate.State, ImageState.Queued)
                        .SetProperty(candidate => candidate.OriginalName, CleanFileName(file.FileName))
                        .SetProperty(candidate => candidate.SourceBytes, file.Length)
                        .SetProperty(candidate => candidate.SourceKey, key).SetProperty(candidate => candidate.Error, (string?)null), cancellation) == 1;
            }
            finally
            {
                var unused = changed ? image.SourceKey : key;
                File.Delete(storage.Source(unused));
                File.Delete(storage.SourcePreview(unused));
            }
            if (changed) signal.Notify();
            return changed ? Results.Accepted() : Results.Conflict(new { error = "The image changed. Refresh the batch and try again." });
        });

        app.MapGet("/api/batches/{id:guid}/images/{imageId:guid}/original", async (
            Guid id, Guid imageId, JobsDb db, JobFiles storage, CancellationToken cancellation) =>
        {
            var image = await db.Images.AsNoTracking().SingleOrDefaultAsync(input => input.BatchId == id && input.Id == imageId &&
                db.Batches.Any(batch => batch.Id == id && !batch.DeleteRequested), cancellation);
            if (image is null) return Results.NotFound();
            if (ImageProcessor.NeedsPreview(image.OriginalName) && File.Exists(storage.SourcePreview(image.SourceKey)))
                return OpenFile(storage.SourcePreview(image.SourceKey), "image/png");
            return OpenFile(storage.Source(image.SourceKey), ImageProcessor.MimeType(image.OriginalName));
        });

        app.MapGet("/api/batches/{id:guid}/outputs/{outputId:guid}", async (Guid id, Guid outputId, bool? download, bool? preview, bool? thumb, string? view,
            JobsDb db, JobFiles storage, CancellationToken cancellation) =>
        {
            var output = await Outputs(id, db).SingleOrDefaultAsync(item => item.Id == outputId, cancellation);
            if (output is null) return Results.NotFound();
            if (view is not null)
            {
                var path = view switch
                {
                    "aligned-source" => storage.AlignedSource(output.Id),
                    "mask-source" => storage.MaskSource(output.Id),
                    "mask-preview" => storage.MaskPreview(output.Id),
                    _ => null
                };
                return path is not null ? OpenFile(path, "image/png") : Results.NotFound();
            }
            if (thumb == true && File.Exists(storage.Thumbnail(output.Id)))
                return OpenFile(storage.Thumbnail(output.Id), "image/webp");
            if (preview == true && ImageProcessor.NeedsPreview(output.FileName))
                return OpenFile(storage.Preview(output.Id), "image/png");
            return OpenFile(storage.Output(output.Id), output.ContentType,
                download == true ? Path.GetFileName(output.FileName) : null);
        });

        app.MapGet("/api/batches/{id:guid}/zip", (Guid id, JobsDb db, JobFiles storage, BatchCleanup cleanup, CancellationToken cancellation) =>
            DownloadZip([id], db, storage, cleanup, cancellation));
        app.MapGet("/api/batches/zip", (Guid[] id, JobsDb db, JobFiles storage, BatchCleanup cleanup, CancellationToken cancellation) =>
            DownloadZip(id.Distinct().ToArray(), db, storage, cleanup, cancellation));
    }

    private static IResult OpenFile(string path, string type, string? name = null)
    {
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Results.File(stream, type, name);
        }
        catch (FileNotFoundException) { return Results.NotFound(); }
    }

    private static async Task<IFormCollection?> ReadUploadAsync(HttpRequest request, CancellationToken cancellation)
    {
        try { return await request.ReadFormAsync(cancellation); }
        catch (InvalidDataException) { return null; }
    }

    private static async Task<IResult> DownloadZip(Guid[] ids, JobsDb db, JobFiles storage, BatchCleanup cleanup, CancellationToken cancellation)
    {
        if (ids.Length is < 1 or > 25) return Results.BadRequest(new { error = "Choose up to 25 batches." });
        await cleanup.ArchiveGate.WaitAsync(cancellation);
        try { return await BuildArchive(ids, db, storage, cancellation); }
        finally { cleanup.ArchiveGate.Release(); }
    }

    private static async Task<IResult> BuildArchive(Guid[] ids, JobsDb db, JobFiles storage, CancellationToken cancellation)
    {
        var outputs = await (from output in db.Outputs.AsNoTracking()
                             join image in db.Images on output.BatchImageId equals image.Id
                             join batch in db.Batches on image.BatchId equals batch.Id
                             where ids.Contains(image.BatchId) && !batch.DeleteRequested && image.State == ImageState.Ready
                             orderby image.BatchId, output.FileName, output.Id
                             select new { output.Id, output.FileName, image.BatchId }).ToListAsync(cancellation);
        if (outputs.Count == 0) return Results.NotFound();
        var file = new FileStream(storage.Archive(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                string ArchiveName(string path, Guid batchId) => ids.Length == 1
                    ? path : $"batch-{Array.IndexOf(ids, batchId) + 1}/{path}";
                var originalNames = outputs.Select(output => ArchiveName(output.FileName, output.BatchId))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var output in outputs)
                {
                    await using var source = File.OpenRead(storage.Output(output.Id));
                    var name = ArchiveName(output.FileName, output.BatchId);
                    var extension = Path.GetExtension(name);
                    var stem = name[..(name.Length - extension.Length)];
                    if (!names.Add(name))
                    {
                        var copy = 2;
                        do { name = $"{stem}-{copy++}{extension}"; }
                        while (originalNames.Contains(name) || !names.Add(name));
                    }
                    await using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    await source.CopyToAsync(entry, cancellation);
                }
            }
            file.Position = 0;
            return Results.File(file, "application/zip", "pixel-relay.zip");
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static IQueryable<ImageOutput> Outputs(Guid batchId, JobsDb db) =>
        db.Outputs.AsNoTracking().Where(output =>
            db.Batches.Any(batch => batch.Id == batchId && !batch.DeleteRequested) &&
            db.Images.Any(image => image.Id == output.BatchImageId && image.BatchId == batchId && image.State == ImageState.Ready));

    private static string CleanFileName(string name) => Path.GetFileName(name.Replace('\\', '/'));
    private static bool ValidFile(IFormFile file) => file.Length is > 0 and <= MaxFileSize &&
        ImageProcessor.MimeType(CleanFileName(file.FileName)).Length != 0;
    private static object Describe(Batch batch, JobFiles storage) => new
    {
        batch.Id, batch.CreatedAt,
        ExpiresAtUtc = batch.ExpiresAtUtc is { } expiry ? DateTime.SpecifyKind(expiry, DateTimeKind.Utc) : (DateTime?)null,
        Recipe = JsonSerializer.Deserialize<Recipe>(batch.RecipeJson),
        Images = batch.Images.Select(image => new
        {
            image.Id, image.OriginalName, image.SourceBytes, SourceToken = image.SourceKey, image.State, image.Attempts, image.Error,
            Outputs = image.Outputs.OrderByDescending(output => output.Width * output.Height)
                .Select(output => new
                {
                    output.Id, output.FileName, output.ContentType, output.Width, output.Height, output.Bytes, output.KeptOriginal,
                    HasAlignedSource = File.Exists(storage.AlignedSource(output.Id)),
                    HasMaskPreview = File.Exists(storage.MaskPreview(output.Id))
                })
        })
    };
}
