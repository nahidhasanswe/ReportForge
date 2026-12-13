// Some tests measure time (a render under a limit, a time limit that must fire) and others start a browser. Run together they
// starve each other on a small CI machine, so the tests of this assembly run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
