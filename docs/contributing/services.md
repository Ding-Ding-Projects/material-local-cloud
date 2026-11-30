# Adding a service

Each service is one project, `src/LocalCloud.Services.<Name>`, and one test file or folder in
`tests/LocalCloud.Tests`. The host finds every public `IAwsService` at start, so nothing else needs
editing. Use `src/LocalCloud.Services.Iam` as the pattern.

## Rules

1. A service has one public constructor that takes `EngineServices`.
2. Call `context.Authorize(...)` for every operation before reading or changing state. Pass the
   resource policy when the resource has one.
3. State lives in `context.Store(...)`. Change it inside one `Write` so a stopped process leaves
   nothing half done. Never hold state only in memory unless it is a cache or a wait handle.
4. Time comes from `context.Now` or `engine.Clock.Now`, never from the system clock.
5. Reach another service only through `TargetDispatcher`, `IKeyService` or an interface shared with
   `engine.Share<T>()`. Service projects never reference each other, except that a service may
   reference `LocalCloud.Services.Iam` for credentials.
6. Open no network connection. `IsolationTests` refuses outbound clients.
7. Encrypt secrets at rest with `engine.Keys` or `IKeyService`. Never log request bodies.
8. An operation or parameter that is not built throws `AwsException.NotBuilt` or a clear validation
   error. Never accept a setting that has no effect without listing it in the parity notes.
9. Validate input before use, bound every loop, page size and body, and follow the published error
   codes, limits, pagination and timestamps.
10. List finished operations in `Operations`. Only operations covered by a passing test belong there.

## Proof

Tests use the official .NET SDK against a real engine (`EngineFixture`). Cover success, the common
errors, denied access, pagination, a restart and concurrency where it matters. Break each important
rule on purpose once and see the test fail.

## Parity notes

Write `docs/parity/<service>.md` with three lists: built, partial (say what is missing) and unbuilt.
