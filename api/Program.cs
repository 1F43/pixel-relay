// Starts the Pixel Relay web application.

using PhotoBatch;

var app = await PhotoBatchApplication.CreateAsync(args);
await app.RunAsync();
