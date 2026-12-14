// Tests batch endpoints against SQLite and the background worker.

using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PhotoBatch;
using Xunit;

public sealed class BatchApiTests
{
    private static readonly Recipe WebImages = new("png", "both", "fit", 85, false);

    [Fact]
    public async Task IndexedPngPreservesAPaletteOfTranslucentColors()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var pixels = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            pixels[4 * i + 1] = 180;
            pixels[4 * i + 3] = (byte)i;
        }
        using var source = new MagickImage();
        source.ReadPixels(pixels, new PixelReadSettings(256, 1, StorageType.Char, PixelMapping.RGBA));
        using var upload = Upload(WebImages with { Format = "png8", Sizes = "original" }, source.ToByteArray(MagickFormat.Png));
        using var response = await client.PostAsync("/api/batches", upload);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var result = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        var encoded = await client.GetByteArrayAsync($"{location}/outputs/{result.Id}");
        Assert.Equal(3, encoded[25]);
        using var decoded = new MagickImage(encoded);
        using var colors = decoded.GetPixels();
        var rgba = colors.ToByteArray(PixelMapping.RGBA)!;
        for (var i = 0; i < 256; i++) Assert.Equal((byte)i, rgba[i * 4 + 3]);
    }

    [Fact]
    public async Task CompressionKeepsTheSmallerOriginalAndHonorsAnExplicitConversion()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
        foreach (var format in new[] { "auto", "png" })
        {
            using var upload = Upload(WebImages with { Format = format, Sizes = "original", CompressionOnly = true }, gif, fileName: "pixel.gif");
            using var response = await client.PostAsync("/api/batches", upload);
            var location = Assert.IsType<Uri>(response.Headers.Location);
            var result = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
            var encoded = await client.GetByteArrayAsync($"{location}/outputs/{result.Id}");
            if (format == "auto")
            {
                Assert.EndsWith(".gif", result.FileName);
                Assert.Equal(gif, encoded);
            }
            else
            {
                Assert.EndsWith(".png", result.FileName);
                Assert.Equal(137, encoded[0]);
            }
        }
    }

    [Fact]
    public async Task SeparatesTheCoffeeCupFromTheTableAndKeepsTheImageSize()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var source = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "coffee.jpg"));
        var recipe = WebImages with { Sizes = "original", RemoveBackground = true, BackgroundMode = "subject" };
        using var upload = Upload(recipe, source, fileName: "coffee.jpg");
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var status = Assert.Single((await WaitForBatch(client, location)).Images);
        Assert.Equal("Ready", status.State);
        var output = Assert.Single(status.Outputs);
        using var result = new MagickImage(await client.GetByteArrayAsync($"{location}/outputs/{output.Id}"));
        Assert.Equal((600u, 400u), (result.Width, result.Height));
        using var pixels = result.GetPixels();
        var rgba = pixels.ToByteArray(PixelMapping.RGBA)!;
        Assert.Equal(new byte[] {0, 0, 0, 0}, rgba.AsSpan(4 * (40 * 600 + 550), 4).ToArray());
        Assert.InRange(rgba[4 * (135 * 600 + 290) + 3], 240, 255);
        Assert.InRange(rgba[4 * (250 * 600 + 220) + 3], 220, 255);
    }

    [Fact]
    public async Task ProducesTheRequestedDimensionsAndMatte()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        using var transparent = new MagickImage(MagickColors.Transparent, 640, 480);
        var recipe = WebImages with { Sizes = "exact", Width = 320, Height = 512, Format = "jpeg", Matte = "black" };
        using var upload = Upload(recipe, transparent.ToByteArray(MagickFormat.Png));
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var output = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        using var result = new MagickImage(await client.GetByteArrayAsync($"{location}/outputs/{output.Id}"));
        Assert.Equal((320u, 512u), (result.Width, result.Height));
        using var pixels = result.GetPixels();
        var rgb = pixels.ToByteArray(PixelMapping.RGB)!;
        Assert.All(rgb.Take(3), channel => Assert.InRange(channel, 0, 8));
    }

    [Fact]
    public async Task FitsTheWholePhotoOnAnExactTransparentCanvas()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var recipe = WebImages with { Sizes = "exact", Width = 320, Height = 480, FrameFit = "pad" };
        using var upload = Upload(recipe, Png());
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var output = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        using var result = new MagickImage(await client.GetByteArrayAsync($"{location}/outputs/{output.Id}"));
        Assert.Equal((320u, 480u), (result.Width, result.Height));
        using var pixels = result.GetPixels();
        var rgba = pixels.ToByteArray(PixelMapping.RGBA)!;
        byte AlphaAt(int y) => rgba[4 * (y * 320 + 160) + 3];
        Assert.Equal(0, AlphaAt(119));
        Assert.Equal(255, AlphaAt(120));
        Assert.Equal(255, AlphaAt(359));
        Assert.Equal(0, AlphaAt(360));
    }

    [Fact]
    public async Task ConvertingAnAdobeRgbImageUsesItsEmbeddedProfile()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        using var source = new MagickImage(new MagickColor("#53a3c4"), 32, 32);
        source.SetProfile(ColorProfiles.AdobeRGB1998);
        var sourceFile = source.ToByteArray(MagickFormat.Png);
        using var reference = new MagickImage(sourceFile);
        Assert.True(reference.TransformColorSpace(ColorProfiles.SRGB));
        using var upload = Upload(WebImages with { Sizes = "original" }, sourceFile);
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var output = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        using var result = new MagickImage(await client.GetByteArrayAsync($"{location}/outputs/{output.Id}"));
        using var expectedPixels = reference.GetPixels();
        using var actualPixels = result.GetPixels();
        Assert.Equal(expectedPixels.ToByteArray(PixelMapping.RGB), actualPixels.ToByteArray(PixelMapping.RGB));
    }

    [Fact]
    public async Task ReducesDimensionsToMeetATightByteLimitWhenAllowed()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var pixels = new byte[640 * 480 * 3];
        new Random(83).NextBytes(pixels);
        using var image = new MagickImage();
        image.ReadPixels(pixels, new PixelReadSettings(640, 480, StorageType.Char, PixelMapping.RGB));
        var recipe = WebImages with { Sizes = "original", Format = "jpeg", TargetKB = 1, ResizeToTarget = true };
        using var upload = Upload(recipe, image.ToByteArray(MagickFormat.Png));
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var output = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        Assert.InRange(output.Width, 1, 639);
        var encoded = await client.GetByteArrayAsync($"{location}/outputs/{output.Id}");
        Assert.InRange(encoded.Length, 1, 1024);
        using var result = new MagickImage(encoded);
        Assert.InRange(result.Quality, 45u, 85u);
    }

    [Fact]
    public async Task ConvertsACropAndServesTheOutputAndArchive()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        using var upload = Upload(WebImages with { Crop = "manual" }, Png(), new CropBox(.125, 0, .75, .75));
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);

        var image = Assert.Single((await WaitForBatch(client, location)).Images);
        Assert.Equal("Ready", image.State);
        Assert.Equal(1, image.Attempts);
        Assert.Collection(image.Outputs,
            output => Assert.Equal((480, 360), (output.Width, output.Height)),
            output => Assert.Equal((400, 300), (output.Width, output.Height)));

        var first = image.Outputs[0];
        var outputUrl = $"{location}/outputs/{first.Id}";
        using var download = await client.GetAsync(outputUrl + "?download=true");
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        using var exported = new MagickImage(await download.Content.ReadAsByteArrayAsync());
        Assert.Equal((480u, 360u), (exported.Width, exported.Height));
        using var aligned = new MagickImage(await client.GetByteArrayAsync(outputUrl + "?view=aligned-source"));
        Assert.Equal((exported.Width, exported.Height), (aligned.Width, aligned.Height));
        Assert.Equal(exported.Signature, aligned.Signature);

        using var thumb = await client.GetAsync(outputUrl + "?thumb=true");
        Assert.Equal("image/webp", thumb.Content.Headers.ContentType?.MediaType);
        using var thumbnail = new MagickImage(await thumb.Content.ReadAsByteArrayAsync());
        Assert.Equal(112u, thumbnail.Width);

        await using var zip = await client.GetStreamAsync($"{location}/zip");
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        Assert.Equal(image.Outputs.Select(output => output.FileName).Order(),
            archive.Entries.Select(entry => entry.FullName).Order());
        foreach (var output in image.Outputs)
            Assert.Equal(output.Bytes, archive.GetEntry(output.FileName)?.Length);
    }

    [Fact]
    public async Task DuplicateInputNamesHaveDistinctArchiveEntries()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var png = Png();
        using var upload = Upload(WebImages, png, fileName: "portrait.png");
        upload.Add(new ByteArrayContent(png), "files", "Portrait.png");
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var status = await WaitForBatch(client, location);
        Assert.All(status.Images, image => Assert.Equal("Ready", image.State));
        await using var zip = await client.GetStreamAsync($"{location}/zip");
        using var archive = new ZipArchive(zip);
        Assert.Equal(new[] { "thumbnails/portrait-thumb-2.png", "thumbnails/portrait-thumb.png",
            "web/portrait-web-2.png", "web/portrait-web.png" },
            archive.Entries.Select(entry => entry.FullName.ToLowerInvariant()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BrushEditsAffectBothTheExportAndUncroppedPreview()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        using var upload = Upload(WebImages with { Sizes = "exact", Width = 320, Height = 240, RemoveBackground = true }, Png());
        MaskStroke[][] edits = [[new("restore", .05, [new(.5, .5), new(.6, .5)]), new("erase", .02, [new(.5, .5)])]];
        upload.Add(new StringContent("true"), "preview");
        upload.Add(new StringContent(JsonSerializer.Serialize(edits, JsonSerializerOptions.Web)), "maskEdits");
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);
        var output = Assert.Single(Assert.Single((await WaitForBatch(client, location)).Images).Outputs);
        var url = $"{location}/outputs/{output.Id}";
        using var result = new MagickImage(await client.GetByteArrayAsync(url));
        using var preview = new MagickImage(await client.GetByteArrayAsync(url + "?view=mask-preview"));
        Assert.Equal((320u, 240u), (result.Width, result.Height));
        Assert.Equal((640u, 480u), (preview.Width, preview.Height));
        foreach (var image in new[] {result, preview})
        {
            using var pixels = image.GetPixels();
            var rgba = pixels.ToByteArray(PixelMapping.RGBA)!;
            byte At(double x) => rgba[4 * ((int)image.Width * (int)(image.Height * .5) + (int)(image.Width * x)) + 3];
            Assert.Equal(0, At(.5));
            Assert.Equal(255, At(.6));
        }
    }

    [Fact]
    public async Task RejectsBadUploadsBeforePersistingSources()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        using var malformed = new StringContent("missing multipart boundary");
        malformed.Headers.ContentType = new("multipart/form-data");
        using var malformedResponse = await client.PostAsync("/api/batches", malformed);
        Assert.Equal(HttpStatusCode.BadRequest, malformedResponse.StatusCode);

        using var missingCrop = Upload(WebImages with { Crop = "manual" }, Png());
        using var cropResponse = await client.PostAsync("/api/batches", missingCrop);
        Assert.Equal(HttpStatusCode.BadRequest, cropResponse.StatusCode);

        using var invalidRecipe = Upload(WebImages with { Format = "jpeg", RemoveBackground = true }, Png());
        using var recipeResponse = await client.PostAsync("/api/batches", invalidRecipe);
        Assert.Equal(HttpStatusCode.BadRequest, recipeResponse.StatusCode);
        Assert.Empty(Directory.EnumerateFiles(data.Path, "source-*"));
    }

    [Fact]
    public async Task RetryAndReplacementKeepTheOtherImagesReady()
    {
        using var data = new BatchData();
        await using var app = await StartAsync(data.Path);
        using var client = app.GetTestClient();
        var png = Png();
        using var upload = Upload(WebImages, png);
        upload.Add(new ByteArrayContent([0, 1, 2]), "files", "broken.png");
        using var batchResponse = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, batchResponse.StatusCode);
        var location = Assert.IsType<Uri>(batchResponse.Headers.Location);
        var batch = await WaitForBatch(client, location);
        var ready = Assert.Single(batch.Images, image => image.State == "Ready");
        var failed = Assert.Single(batch.Images, image => image.State == "Failed");
        using var readyRetry = await client.PostAsync($"{location}/images/{ready.Id}/retry", null);
        Assert.Equal(HttpStatusCode.Conflict, readyRetry.StatusCode);

        var failedUrl = $"{location}/images/{failed.Id}";
        using var retry = await client.PostAsync($"{failedUrl}/retry", null);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        batch = await WaitForBatch(client, location);
        var retried = Assert.Single(batch.Images, image => image.Id == failed.Id);
        Assert.Equal("Failed", retried.State);
        Assert.Equal(2, retried.Attempts);

        using var replacement = new MultipartFormDataContent();
        replacement.Add(new ByteArrayContent(png), "file", "replacement.png");
        using var replace = await client.PostAsync($"{failedUrl}/replace", replacement);
        Assert.Equal(HttpStatusCode.Accepted, replace.StatusCode);

        batch = await WaitForBatch(client, location);
        Assert.All(batch.Images, image => Assert.Equal("Ready", image.State));
        var recovered = Assert.Single(batch.Images, image => image.Id == failed.Id);
        Assert.Equal(3, recovered.Attempts);
        Assert.Equal("replacement.png", recovered.OriginalName);
        Assert.Equal(ready.Outputs, batch.Images.Single(image => image.Id == ready.Id).Outputs, EqualityComparer<OutputStatus>.Default);
    }

    [Fact]
    public async Task RestartsAnInterruptedJobFromTheSameDatabaseAndSource()
    {
        using var data = new BatchData();
        using var subjects = new SubjectMask();
        var interrupted = new PausedProcessor(new ImageProcessor(new JobFiles(data.Path), subjects), slots: 1);
        Uri location;
        await using (var app = await StartAsync(data.Path, interrupted))
        {
            using var client = app.GetTestClient();
            using var upload = Upload(WebImages, Png());
            using var response = await client.PostAsync("/api/batches", upload);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            location = Assert.IsType<Uri>(response.Headers.Location);
            await interrupted.SlotsOccupied.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var active = Assert.Single((await client.GetFromJsonAsync<BatchStatus>(location))!.Images);
            Assert.Equal("Processing", active.State);
            Assert.Equal(1, active.Attempts);
            await app.StopAsync();
        }

        await using var restarted = await StartAsync(data.Path);
        using var nextClient = restarted.GetTestClient();
        var finished = Assert.Single((await WaitForBatch(nextClient, location)).Images);
        Assert.Equal("Ready", finished.State);
        Assert.Equal(2, finished.Attempts);
        Assert.Equal(2, finished.Outputs.Length);
    }

    [Fact]
    public async Task KeepsExcessImagesQueuedWhenAllWorkerSlotsAreOccupied()
    {
        using var data = new BatchData();
        using var subjects = new SubjectMask();
        var processor = new PausedProcessor(new ImageProcessor(new JobFiles(data.Path), subjects), slots: 2);
        var clock = new TestClock();
        await using var app = await StartAsync(data.Path, processor, clock);
        using var client = app.GetTestClient();
        var png = Png();
        using var upload = Upload(WebImages, png);
        upload.Add(new ByteArrayContent(png), "files", "second.png");
        upload.Add(new ByteArrayContent(png), "files", "third.png");
        using var response = await client.PostAsync("/api/batches", upload);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var location = Assert.IsType<Uri>(response.Headers.Location);

        await processor.SlotsOccupied.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var active = (await client.GetFromJsonAsync<BatchStatus>(location))!.Images;
        Assert.Equal(2, active.Count(image => image.State == "Processing" && image.Attempts == 1));
        Assert.Single(active, image => image.State == "Queued" && image.Attempts == 0);
        using var refused = await client.DeleteAsync(location);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        clock.Advance(TimeSpan.FromDays(1));
        var cleanup = app.Services.GetRequiredService<BatchCleanup>();
        await cleanup.RunOnceAsync(default);
        using var stillActive = await client.GetAsync(location);
        Assert.Equal(HttpStatusCode.OK, stillActive.StatusCode);

        processor.Resume.TrySetResult();
        Assert.All((await WaitForBatch(client, location)).Images, image =>
        {
            Assert.Equal("Ready", image.State);
            Assert.Equal(1, image.Attempts);
        });
        await cleanup.RunOnceAsync(default);
        using var expired = await client.GetAsync(location);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
    }

    [Fact]
    public async Task ExpiresPreviewsFirstAndDeletesEveryFileWhenAStoredBatchIsRemoved()
    {
        using var data = new BatchData();
        var clock = new TestClock();
        await using var app = await StartAsync(data.Path, clock: clock);
        using var client = app.GetTestClient();
        using var preview = Upload(WebImages, Png());
        using var saved = Upload(WebImages, Png());
        preview.Add(new StringContent("true"), "preview");
        using var previewResponse = await client.PostAsync("/api/batches", preview);
        using var savedResponse = await client.PostAsync("/api/batches", saved);
        var previewUrl = Assert.IsType<Uri>(previewResponse.Headers.Location);
        var savedUrl = Assert.IsType<Uri>(savedResponse.Headers.Location);
        var previewBatch = await WaitForBatch(client, previewUrl);
        var savedBatch = await WaitForBatch(client, savedUrl);
        Assert.Equal(clock.GetUtcNow().AddHours(1), previewBatch.ExpiresAtUtc);
        Assert.Equal(clock.GetUtcNow().AddDays(1), savedBatch.ExpiresAtUtc);
        var exported = Assert.Single(savedBatch.Images).Outputs[0];

        clock.Advance(TimeSpan.FromHours(1));
        await app.Services.GetRequiredService<BatchCleanup>().RunOnceAsync(default);
        using var removedPreview = await client.GetAsync(previewUrl);
        Assert.Equal(HttpStatusCode.NotFound, removedPreview.StatusCode);
        Assert.Single(Directory.EnumerateFiles(data.Path, "source-*"));
        var outputUrl = $"{savedUrl}/outputs/{exported.Id}";
        using var retained = await client.GetAsync(outputUrl);
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);

        using var deleted = await client.DeleteAsync(savedUrl);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var missingOutput = await client.GetAsync(outputUrl);
        using var missingZip = await client.GetAsync($"{savedUrl}/zip");
        Assert.Equal(HttpStatusCode.NotFound, missingOutput.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingZip.StatusCode);
        Assert.Empty(Directory.EnumerateFiles(data.Path, "source-*"));
        Assert.Empty(Directory.EnumerateFiles(data.Path, "output-*"));
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobsDb>();
        Assert.Empty(await db.Batches.ToListAsync());
        Assert.Empty(await db.Images.ToListAsync());
        Assert.Empty(await db.Outputs.ToListAsync());
    }

    [Fact]
    public async Task GivesExistingPreviewsAndBatchesAOneTimeGracePeriod()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JobsDb(new DbContextOptionsBuilder<JobsDb>().UseSqlite(connection).Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE Batches (Id TEXT PRIMARY KEY, CreatedAt TEXT NOT NULL, RecipeJson TEXT NOT NULL);
            INSERT INTO Batches VALUES ('90a350dc-8735-42e8-8429-ab7839b8c14d', '2025-01-01', {0});
            INSERT INTO Batches VALUES ('a33ea268-61cf-4f25-b9d9-c34f5bd29500', '2025-01-01', {1});
            """, "{\"PrepareMaskPreview\":true}", "{}");
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var configuration = new ConfigurationManager
        {
            ["Retention:PreviewLifetime"] = "00:30:00",
            ["Retention:BatchLifetime"] = "2.00:00:00"
        };
        var retention = BatchRetention.Read(configuration);
        await BatchCleanup.UpgradeAsync(db, now, retention);
        await BatchCleanup.UpgradeAsync(db, now.AddHours(1), retention);
        var dates = await db.Batches.OrderBy(batch => batch.Id).Select(batch => batch.ExpiresAtUtc).ToListAsync();
        Assert.Equal(new DateTime?[] { now.AddMinutes(30), now.AddDays(2) }, dates);
    }

    private static async Task<WebApplication> StartAsync(string path, IImageProcessor? processor = null, TimeProvider? clock = null)
    {
        var app = await PhotoBatchApplication.CreateAsync(["--PhotoBatchData", path, "--Parallelism", "2"], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            if (processor is not null) builder.Services.AddSingleton<IImageProcessor>(processor);
            if (clock is not null) builder.Services.AddSingleton(clock);
        });
        await app.StartAsync();
        return app;
    }

    private static MultipartFormDataContent Upload(Recipe recipe, byte[] source, CropBox? crop = null, string fileName = "source.png")
    {
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(JsonSerializer.Serialize(recipe, JsonSerializerOptions.Web)), "recipe");
        content.Add(new ByteArrayContent(source), "files", fileName);
        if (crop is not null)
            content.Add(new StringContent(JsonSerializer.Serialize(new[] { crop }, JsonSerializerOptions.Web)), "crops");
        return content;
    }

    private static byte[] Png()
    {
        using var image = new MagickImage(MagickColors.Coral, 640, 480);
        return image.ToByteArray(MagickFormat.Png);
    }

    private static async Task<BatchStatus> WaitForBatch(HttpClient client, Uri location)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var batch = await client.GetFromJsonAsync<BatchStatus>(location, timeout.Token)
                ?? throw new InvalidDataException("The batch response was empty.");
            if (batch.Images.All(image => image.State is "Ready" or "Failed")) return batch;
            await Task.Delay(50, timeout.Token);
        }
    }

    private sealed record BatchStatus(ImageStatus[] Images, DateTimeOffset ExpiresAtUtc);
    private sealed record ImageStatus(Guid Id, string OriginalName, string State, int Attempts, OutputStatus[] Outputs);
    private sealed record OutputStatus(Guid Id, string FileName, int Width, int Height, long Bytes);

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class BatchData : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "batch-tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class PausedProcessor(IImageProcessor inner, int slots) : IImageProcessor
    {
        private int started;
        public TaskCompletionSource SlotsOccupied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<List<ImageOutput>> ProcessAsync(BatchImage input, Recipe recipe, CancellationToken cancellation)
        {
            if (Interlocked.Increment(ref started) == slots) SlotsOccupied.TrySetResult();
            await Resume.Task.WaitAsync(cancellation);
            return await inner.ProcessAsync(input, recipe, cancellation);
        }
    }
}
