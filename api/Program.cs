// Starts the Photo Batch web application.

using PhotoBatch;

var app = await PhotoBatchApplication.CreateAsync(args);
await app.RunAsync();
