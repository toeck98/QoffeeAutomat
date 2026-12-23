// Test classes run in parallel (one collection per class, at most as many at once as there are processors). The hub and every simulated agent
// of a test run on a TestServer of their own (InMemoryApp) with a data directory of their own, and nothing is configured through the
// environment of the process. A class that measures or changes state of the whole process joins the collection "ProcessState", which xUnit
// runs on its own after the parallel collections (see ProcessStateGroup).
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerClass, DisableTestParallelization = false)]
