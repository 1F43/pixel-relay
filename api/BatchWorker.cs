// Claims and processes queued images with a bounded number of workers.

using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

namespace PhotoBatch;

internal sealed class WorkSignal
{
    private readonly Channel<bool> pending = Channel.CreateBounded<bool>(1);
    public void Notify() => pending.Writer.TryWrite(true);
    public async Task WaitAsync(CancellationToken cancellation)
    {
        using var rescan = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        rescan.CancelAfter(TimeSpan.FromSeconds(30));
        try { await pending.Reader.ReadAsync(rescan.Token); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
    }
}

internal sealed class BatchWorker(IServiceScopeFactory scopes, IImageProcessor processor, JobFiles files, WorkSignal signal,
    IConfiguration configuration, ILogger<BatchWorker> logger) : BackgroundService
{
    private readonly int parallelism = Math.Clamp(configuration.GetValue("Parallelism", 2), 1, 8);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<JobsDb>();
                var candidates = await db.Images.Where(image => image.State == ImageState.Queued)
                    .OrderBy(image => image.BatchId).Select(image => image.Id)
                    .Take(parallelism * 2).ToListAsync(stoppingToken);
                if (candidates.Count > 0)
                    await Parallel.ForEachAsync(candidates,
                        new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = stoppingToken },
                        ProcessAsync);
                else
                    await signal.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError(exception, "The batch worker will retry looking for queued images.");
                await Task.Delay(1000, stoppingToken);
            }
        }
    }

    private async ValueTask ProcessAsync(Guid id, CancellationToken cancellation)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<JobsDb>();
        var claimed = await db.Images.Where(image => image.Id == id && image.State == ImageState.Queued)
            .ExecuteUpdateAsync(change => change.SetProperty(image => image.State, ImageState.Processing)
                .SetProperty(image => image.Attempts, image => image.Attempts + 1), cancellation);
        if (claimed == 0) return;

        BatchImage? input = null;
        List<ImageOutput> outputs = [];
        try
        {
            input = await db.Images.SingleAsync(image => image.Id == id, cancellation);
            var json = await db.Batches.Where(batch => batch.Id == input.BatchId)
                .Select(batch => batch.RecipeJson).SingleAsync(cancellation);
            var recipe = JsonSerializer.Deserialize<Recipe>(json)
                ?? throw new InvalidDataException("The saved workflow could not be read.");
            outputs = await processor.ProcessAsync(input, recipe, cancellation);
            foreach (var output in outputs) output.BatchImageId = input.Id;
            db.Outputs.AddRange(outputs);
            input.State = ImageState.Ready;
            input.Error = null;
            await db.SaveChangesAsync(cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            foreach (var output in outputs) files.DeleteOutput(output.Id);
            throw;
        }
        catch (Exception exception)
        {
            foreach (var output in outputs) files.DeleteOutput(output.Id);
            logger.LogWarning(exception, "Image {ImageId} in batch {BatchId} failed.", id, input?.BatchId);
            var message = exception is InvalidDataException ? exception.Message : "Processing failed. Try again or replace the image.";
            await db.Images.Where(image => image.Id == id && image.State == ImageState.Processing)
                .ExecuteUpdateAsync(change => change.SetProperty(image => image.State, ImageState.Failed)
                    .SetProperty(image => image.Error, message), cancellation);
        }
    }
}
