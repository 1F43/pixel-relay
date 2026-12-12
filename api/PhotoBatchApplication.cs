// Configures the application, database, and worker.

using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace PhotoBatch;

internal static class PhotoBatchApplication
{
    internal static async Task<WebApplication> CreateAsync(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        SQLitePCL.Batteries_V2.Init();
        ImageMagick.ResourceLimits.Thread = 2;
        ImageMagick.ResourceLimits.Width = 32000;
        ImageMagick.ResourceLimits.Height = 32000;
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = BatchEndpoints.MaxRequestSize);
        builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = BatchEndpoints.MaxFileSize + 1024);
        builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var root = Path.GetFullPath(builder.Configuration["PhotoBatchData"] ?? "../.local/data");
        Directory.CreateDirectory(root);
        builder.Services.AddDbContext<JobsDb>(options => options.UseSqlite(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "jobs.db") }.ToString()));
        builder.Services.AddSingleton(new JobFiles(root));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(services => BatchRetention.Read(services.GetRequiredService<IConfiguration>()));
        builder.Services.AddSingleton<SubjectMask>();
        builder.Services.AddSingleton<IImageProcessor, ImageProcessor>();
        builder.Services.AddSingleton<BatchCleanup>();
        builder.Services.AddSingleton<WorkSignal>();
        builder.Services.AddHostedService(services => services.GetRequiredService<BatchCleanup>());
        builder.Services.AddHostedService<BatchWorker>();
        configure?.Invoke(builder);
        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<JobsDb>();
            await db.Database.EnsureCreatedAsync();
            var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var retention = scope.ServiceProvider.GetRequiredService<BatchRetention>();
            await BatchCleanup.UpgradeAsync(db, time.GetUtcNow().UtcDateTime, retention);
            await db.Database.ExecuteSqlRawAsync("CREATE INDEX IF NOT EXISTS IX_Images_SourceKey ON Images (SourceKey)");
            await db.Images.Where(image => image.State == ImageState.Processing)
                .ExecuteUpdateAsync(update => update.SetProperty(image => image.State, ImageState.Queued));
        }

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapGet("/api/health", () => Results.Ok(new { status = "ready" }));
        app.MapBatchEndpoints();
        return app;
    }
}
