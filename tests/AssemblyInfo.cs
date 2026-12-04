// The real-loader tests (Kiln.TestKit) share process-wide state (registries, staging, the loader). Run tests one at a time
// so they cannot race; the whole suite still takes about a second.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
