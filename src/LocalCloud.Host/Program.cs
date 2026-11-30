using System.Text.Json;
using LocalCloud.Core;
using LocalCloud.Host;
using LocalCloud.Services.Iam;

var options = new EngineOptions
{
    DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "engine"),
};
for (var i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
    switch (args[i])
    {
        case "--data": options.DataFolder = Path.GetFullPath(Next()); break;
        case "--port": options.Port = int.Parse(Next()); break;
        case "--region": options.DefaultRegion = Next(); break;
        case "--iam": options.IamMode = Enum.Parse<IamMode>(Next(), true); break;
        case "--allow-lan": options.AllowLan = true; break;
        default: Console.Error.WriteLine($"Unknown option {args[i]}."); return 2;
    }
}

Engine engine;
try { engine = new Engine(options); }
catch (IOException)
{
    Console.Error.WriteLine("Another engine already uses this data folder.");
    return 3;
}
await using (engine)
{
    try { await engine.StartAsync(); }
    catch (IOException e)
    {
        Console.Error.WriteLine($"The engine could not listen on port {options.Port}: {e.Message}");
        return 4;
    }
    // The console and the command line read this file. It is readable only by the current user's profile.
    var root = engine.Services.Shared<CredentialStore>()!.RootKey(options.DefaultAccount);
    var connection = Path.Combine(options.DataFolder, "connection.json");
    await File.WriteAllTextAsync(connection, JsonSerializer.Serialize(new { endpoint = options.BaseUrl, region = options.DefaultRegion, account = options.DefaultAccount, accessKeyId = root.Id, secretAccessKey = root.Secret, controlToken = engine.ControlToken, pid = Environment.ProcessId }));
    Console.WriteLine($"Material Local Cloud engine listening on {options.BaseUrl}");
    var done = new TaskCompletionSource();
    engine.StopRequested += () => done.TrySetResult();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
    AppDomain.CurrentDomain.ProcessExit += (_, _) => done.TrySetResult();
    await done.Task;
    File.Delete(connection);
}
return 0;
