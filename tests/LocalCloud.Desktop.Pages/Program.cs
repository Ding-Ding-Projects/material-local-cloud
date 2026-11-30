using LocalCloud.Desktop.PageChecks;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

// Checks for the service pages. With no arguments the Ops classes run against a real engine process on a temporary data folder.
//   --ui <folder> [page ...]   builds the pages with real data on a hidden desktop and writes PNGs to the folder.
// Exit code 1 when any check fails.
Loc.Register(KitStrings.With(new Dictionary<string, Str>()));

if (args.Length > 0 && args[0] == "--ui") return UiSmoke.Run(args.Skip(1).ToArray());

var filter = args.Length > 0 ? args[0] : "";
var executable = Environment.GetEnvironmentVariable("MLC_ENGINE") is { Length: > 0 } custom ? custom : null;
(string Name, Func<EngineRun, Task> Run)[] suites =
[
    ("kit", KitChecks.Run),
    ("sqs", SqsChecks.Run),
    ("sns", SnsChecks.Run),
    ("dynamodb", DynamoDbChecks.Run),
    ("kms", KmsChecks.Run),
    ("secrets", SecretsChecks.Run),
    ("parameters", ParametersChecks.Run),
    ("iam", IamChecks.Run),
    ("logs", LogsChecks.Run),
    ("cloudwatch", CloudWatchChecks.Run),
    ("events", EventsChecks.Run),
    ("s3", S3Checks.Run),
    ("topology", TopologyChecks.Run),
];
foreach (var (name, run) in suites)
{
    if (filter.Length > 0 && filter != name) continue;
    Console.WriteLine("--- " + name);
    // Each suite gets its own empty engine, so no suite sees what another one made.
    try { using var engine = await EngineRun.StartAsync(executable); Console.WriteLine("engine " + engine.Connection.Endpoint + " region " + engine.Connection.Region + " account " + engine.Connection.Account); await run(engine); }
    catch (Exception e) { T.Check(name + " suite ran to the end", false, e.GetType().Name + ": " + e.Message + " @ " + e.StackTrace?.Split((char)10).FirstOrDefault(l => l.Contains("PageChecks"))); }
}

Console.WriteLine($"{T.Passed} passed, {T.Failures} failed");
return T.Failures == 0 ? 0 : 1;
