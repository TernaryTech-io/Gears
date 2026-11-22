using GearsApp.Worker;

// The worker host. It runs the pipelines in .gears/pipelines with the node types of the node
// projects in nodes/. `dotnet run -- gears-work describe` lists them. A node project registers the
// services its node types take with an IGearsNodeServices class; this file is yours for anything else.
return await GearsWorker.RunAsync(args, services =>
{
});
