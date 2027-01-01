using Xunit;

// Process-wide Win32 handle-leak audits (ConPtySessionTests, ConPtyHandleAuditTests) and
// latency/throughput benchmarks measure process-global handles, threads, and timing.
// Disabling cross-collection parallelization prevents concurrent child-process spawning
// (CliHookSecretProviderTests) and Win32 Credential Manager RPC initialization from
// skewing process-wide handle deltas.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
