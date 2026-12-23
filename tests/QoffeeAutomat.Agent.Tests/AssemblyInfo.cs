// Test classes run in parallel (one collection per class, at most as many at once as there are processors). Every agent of a test runs on a
// TestServer of its own (InMemoryApp) with a data directory of its own, and nothing is configured through the environment of the process.
// A class that changes state of the whole process (Console.SetOut, for example) joins a collection with DisableParallelization, which xUnit
// runs on its own after the parallel collections (see CommandLineTests).
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerClass, DisableTestParallelization = false)]
