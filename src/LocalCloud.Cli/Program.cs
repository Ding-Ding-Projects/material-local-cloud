using System.Text.Json.Nodes;
using LocalCloud.Client;

const string Usage = """
    mlc start [--port N] [--iam enforce|log|off] [--data FOLDER]   start the local cloud
    mlc stop                                                        stop it
    mlc status                                                      show health and services
    mlc env [--shell powershell|cmd|bash]                           print settings for AWS tools
    """;

var command = args.Length > 0 ? args[0] : "";
string? Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var data = Path.GetFullPath(Option("--data") ?? EngineConnection.DefaultDataFolder);
var connection = EngineConnection.Load(data);
var running = connection is not null && EngineProcess.IsRunning(connection);

switch (command)
{
    case "start":
        if (running) { Console.WriteLine($"Already running at {connection!.Endpoint}"); return 0; }
        if (EngineProcess.FindExecutable() is not { } executable) { Console.Error.WriteLine("mlc-engine.exe was not found beside mlc.exe."); return 5; }
        var extra = new List<string>();
        foreach (var name in new[] { "--port", "--iam", "--region" })
            if (Option(name) is { } value) { extra.Add(name); extra.Add(value); }
        var result = await EngineProcess.StartAsync(executable, data, extra);
        if (result.Connection is null) { Console.Error.WriteLine(result.Error); return 1; }
        Console.WriteLine($"Running at {result.Connection.Endpoint}");
        return 0;
    case "stop":
        if (!running) { Console.WriteLine("Not running."); return 0; }
        if (!await EngineProcess.StopAsync(connection!)) { Console.Error.WriteLine("The engine did not stop in time."); return 1; }
        Console.WriteLine("Stopped.");
        return 0;
    case "status":
        if (!running) { Console.WriteLine("Not running."); return 3; }
        using (var client = new EngineClient(connection!))
        {
            var health = await client.ControlAsync<JsonObject>("/health");
            Console.WriteLine($"Running at {connection!.Endpoint} (permissions: {health!["iam"]})");
            Console.WriteLine("Services: " + string.Join(", ", health["services"]!.AsArray().Select(s => s!.GetValue<string>())));
        }
        return 0;
    case "env":
        if (!running) { Console.Error.WriteLine("Start the engine first: mlc start"); return 3; }
        var values = new (string, string)[]
        {
            ("AWS_ENDPOINT_URL", connection!.Endpoint), ("AWS_ACCESS_KEY_ID", connection.AccessKeyId), ("AWS_SECRET_ACCESS_KEY", connection.SecretAccessKey),
            ("AWS_DEFAULT_REGION", connection.Region), ("AWS_REGION", connection.Region), ("AWS_EC2_METADATA_DISABLED", "true"),
        };
        foreach (var (name, value) in values)
            Console.WriteLine((Option("--shell") ?? "powershell") switch { "cmd" => $"set {name}={value}", "bash" => $"export {name}='{value}'", _ => $"$env:{name} = '{value}'" });
        return 0;
    default:
        Console.Error.WriteLine(Usage);
        return 2;
}
