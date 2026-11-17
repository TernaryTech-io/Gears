using GearsApp.Worker;

// The worker host. It runs the pipelines in .gears/pipelines with the node types in this project
// and in the packages it references. `dotnet run -- gears-work describe` lists them.
return await GearsWorker.RunAsync(args, services =>
{
    // Register the services your node types take in their constructors here.
});
