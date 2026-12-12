// Expires old jobs and removes their files with retryable deletion.

using Microsoft.EntityFrameworkCore;

namespace PhotoBatch;

internal sealed record BatchRetention(TimeSpan PreviewLifetime, TimeSpan BatchLifetime)
{
    internal static BatchRetention Read(IConfiguration configuration)
    {
        var preview = configuration.GetValue("Retention:PreviewLifetime", TimeSpan.FromHours(1));
        var batch = configuration.GetValue("Retention:BatchLifetime", TimeSpan.FromDays(1));
        if (preview <= TimeSpan.Zero || batch <= TimeSpan.Zero)
            throw new InvalidOperationException("Preview and batch retention must be positive durations.");
        return new(preview, batch);
    }
}

internal sealed class BatchCleanup(IServiceScopeFactory scopes, JobFiles files, TimeProvider time,
    ILogger<BatchCleanup> logger) : BackgroundService
{
    internal SemaphoreSlim ArchiveGate { get; } = new(1);

    internal static async Task UpgradeAsync(JobsDb db, DateTime now, BatchRetention retention)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA table_info('Batches')";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
            }
            await using var transaction = await db.Database.BeginTransactionAsync();
            var outputColumns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Outputs')").ToListAsync();
            if (outputColumns.Count > 0 && !outputColumns.Contains(nameof(ImageOutput.KeptOriginal)))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Outputs ADD COLUMN KeptOriginal INTEGER NOT NULL DEFAULT 0");
            if (!columns.Contains(nameof(Batch.IsPreview)))
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Batches ADD COLUMN IsPreview INTEGER NOT NULL DEFAULT 0");
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE Batches SET IsPreview = 1 WHERE json_extract(
                        CASE WHEN json_valid(RecipeJson) THEN RecipeJson END, '$.PrepareMaskPreview') = 1
                    """);
            }
            if (!columns.Contains(nameof(Batch.ExpiresAtUtc)))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Batches ADD COLUMN ExpiresAtUtc TEXT NULL");
            if (!columns.Contains(nameof(Batch.DeleteRequested)))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Batches ADD COLUMN DeleteRequested INTEGER NOT NULL DEFAULT 0");
            await db.Database.ExecuteSqlRawAsync("""
                CREATE INDEX IF NOT EXISTS IX_Batches_DeleteRequested_ExpiresAtUtc
                ON Batches (DeleteRequested, ExpiresAtUtc)
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE Batches
                SET ExpiresAtUtc = CASE
                    WHEN json_extract(CASE WHEN json_valid(RecipeJson) THEN RecipeJson END, '$.PrepareMaskPreview') = 1
                    THEN {now + retention.PreviewLifetime}
                    ELSE {now + retention.BatchLifetime}
                END
                WHERE ExpiresAtUtc IS NULL
                """);
            await transaction.CommitAsync();
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static IQueryable<Batch> IdleBatches(JobsDb db) => db.Batches.Where(batch =>
        !batch.DeleteRequested && !batch.Images.Any(image =>
            image.State == ImageState.Queued || image.State == ImageState.Processing));

    internal async Task<bool> DeleteAsync(Guid id, JobsDb db, CancellationToken cancellation)
    {
        if (await IdleBatches(db).Where(batch => batch.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(batch => batch.DeleteRequested, true), cancellation) == 0)
            return false;
        await SweepAsync(id, db, cancellation);
        return true;
    }

    internal async Task RunOnceAsync(CancellationToken cancellation)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JobsDb>();
        var now = time.GetUtcNow().UtcDateTime;
        await IdleBatches(db).Where(batch => batch.ExpiresAtUtc <= now)
            .ExecuteUpdateAsync(set => set.SetProperty(batch => batch.DeleteRequested, true), cancellation);
        var ids = await db.Batches.Where(batch => batch.DeleteRequested).Select(batch => batch.Id)
            .ToListAsync(cancellation);
        foreach (var id in ids) await SweepAsync(id, db, cancellation);
    }

    private async Task SweepAsync(Guid id, JobsDb db, CancellationToken cancellation)
    {
        await ArchiveGate.WaitAsync(cancellation);
        try
        {
            var batch = await db.Batches.AsNoTracking().Include(item => item.Images).ThenInclude(image => image.Outputs)
                .SingleOrDefaultAsync(item => item.Id == id && item.DeleteRequested, cancellation);
            if (batch is null) return;
            foreach (var image in batch.Images)
            {
                cancellation.ThrowIfCancellationRequested();
                File.Delete(files.Source(image.SourceKey));
                File.Delete(files.SourcePreview(image.SourceKey));
                foreach (var output in image.Outputs) files.DeleteOutput(output.Id);
            }
            await db.Batches.Where(item => item.Id == id && item.DeleteRequested).ExecuteDeleteAsync(cancellation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "File cleanup for batch {BatchId} will be retried.", id);
        }
        finally { ArchiveGate.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), time);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Batch cleanup will be retried.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public override void Dispose()
    {
        base.Dispose();
        ArchiveGate.Dispose();
    }
}
