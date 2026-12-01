# Lambda parity

## Partial
Functions, versions, aliases with weights, layers, permissions, synchronous and asynchronous calls, retries and
destinations, concurrency, queue and table stream sources run on real Node 22 and 24, Python 3.12 and 3.13 and .NET 10.

- A function runs as a separate process with limits. This is not a security sandbox: a function can read what the current
  Windows user can read. Run only code you trust.
- Ending every process when the engine is killed has not been proved separately from the runtime's own exit.
- Deliberate-failure proof exists for the runtime token only.
- The Node runtime check fails now and then (two of three repeats on 2026-11-30). The cause is not known.
- The operation list is wider than the tested set. The parallelisation factor above 1 is refused.
- The installer does not yet carry the language runtimes; a missing runtime is reported clearly.

## Unbuilt
Console page, function addresses, container images, code signing, response streaming, network attachment, arm64 and
custom runtimes.
