using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

/// <summary>How to start one supported runtime.</summary>
public sealed record RuntimeSpec(string Identifier, string Folder, string Kind, string Executable, int MemoryAllowanceMb)
{
    public string Family => Kind;
}

/// <summary>Finds the runtimes on disk and builds their command lines.</summary>
public sealed class RuntimeLocator
{
    public const string RuntimesVariable = "MLC_LAMBDA_RUNTIMES";
    public const string DotnetVariable = "MLC_LAMBDA_DOTNET";

    private static readonly IReadOnlyDictionary<string, RuntimeSpec> Supported = new[]
    {
        new RuntimeSpec("nodejs22.x", "node22", "node", "node.exe", 160),
        new RuntimeSpec("nodejs24.x", "node24", "node", "node.exe", 160),
        new RuntimeSpec("python3.12", "python312", "python", "python.exe", 64),
        new RuntimeSpec("python3.13", "python313", "python", "python.exe", 64),
        new RuntimeSpec("dotnet10", "dotnet10", "dotnet", "dotnet.exe", 192),
    }.ToDictionary(r => r.Identifier, StringComparer.Ordinal);

    /// <summary>Runtime names AWS offers that this engine does not build.</summary>
    private static readonly string[] KnownUnbuilt =
    [
        "nodejs12.x", "nodejs14.x", "nodejs16.x", "nodejs18.x", "nodejs20.x", "python3.7", "python3.8", "python3.9", "python3.10", "python3.11",
        "dotnetcore3.1", "dotnet6", "dotnet8", "dotnet9", "java8", "java8.al2", "java11", "java17", "java21", "java25", "ruby2.7", "ruby3.2", "ruby3.3", "ruby3.4",
        "go1.x", "provided", "provided.al2", "provided.al2023",
    ];

    public static IReadOnlyCollection<string> Identifiers => Supported.Keys.ToList();

    /// <summary>Returns the spec for a runtime name; unknown names are a validation error and known but unbuilt names are not built.</summary>
    public static RuntimeSpec Get(string runtime)
    {
        if (Supported.TryGetValue(runtime, out var spec)) return spec;
        if (KnownUnbuilt.Contains(runtime, StringComparer.Ordinal))
            throw new AwsException("InvalidParameterValueException", $"Runtime {runtime} is not built in Material Local Cloud. Built runtimes: {string.Join(", ", Supported.Keys)}.", 501);
        throw new AwsException("InvalidParameterValueException", $"Value {runtime} at 'runtime' failed to satisfy constraint: Member must satisfy enum value set: [{string.Join(", ", Supported.Keys.Concat(KnownUnbuilt))}]");
    }

    public string RuntimesFolder { get; } =
        Environment.GetEnvironmentVariable(RuntimesVariable) is { Length: > 0 } custom ? Path.GetFullPath(custom) : Path.Combine(AppContext.BaseDirectory, "runtimes");

    public string BootstrapFolder { get; } = Path.Combine(AppContext.BaseDirectory, "lambda-bootstrap");

    /// <summary>The program and arguments that start a runtime, or an error that says exactly what is missing.</summary>
    public (string Program, List<string> Arguments, string RuntimeDirectory) CommandFor(RuntimeSpec spec, string dataFolder)
    {
        switch (spec.Kind)
        {
            case "node":
            {
                var folder = Path.Combine(RuntimesFolder, spec.Folder);
                var exe = Path.Combine(folder, spec.Executable);
                Require(spec, exe);
                return (exe, [Require(spec, Path.Combine(BootstrapFolder, "node", "bootstrap.js"))], folder);
            }
            case "python":
            {
                var folder = Path.Combine(RuntimesFolder, spec.Folder);
                var exe = Path.Combine(folder, spec.Executable);
                Require(spec, exe);
                return (exe, ["-X", "utf8", Require(spec, Path.Combine(BootstrapFolder, "python", "bootstrap.py"))], folder);
            }
            default:
            {
                var dotnet = FindDotnet();
                var bootstrap = Require(spec, Path.Combine(AppContext.BaseDirectory, "LocalCloud.LambdaRuntime.Dotnet.dll"));
                var config = Path.Combine(dataFolder, "lambda", "dotnet.runtimeconfig.json");
                if (!File.Exists(config))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(config)!);
                    File.WriteAllText(config, """{"runtimeOptions":{"tfm":"net10.0","rollForward":"LatestMinor","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
                }
                return (dotnet, ["exec", "--runtimeconfig", config, bootstrap], Path.GetDirectoryName(dotnet)!);
            }
        }
    }

    private string Require(RuntimeSpec spec, string path) =>
        File.Exists(path) ? path : throw new AwsException("ServiceException",
            $"Runtime {spec.Identifier} is not installed: {path} does not exist. Run build/get-lambda-runtimes.ps1, or set {RuntimesVariable} to a folder that holds {spec.Folder}.", 500);

    private string FindDotnet()
    {
        var bundled = Path.Combine(RuntimesFolder, "dotnet10", "dotnet.exe");
        if (File.Exists(bundled)) return bundled;
        if (Environment.GetEnvironmentVariable(DotnetVariable) is { Length: > 0 } custom && File.Exists(custom)) return Path.GetFullPath(custom);
        if (Environment.ProcessPath is { } self && Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return self;
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (File.Exists(program)) return program;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { if (File.Exists(Path.Combine(folder, "dotnet.exe"))) return Path.Combine(folder, "dotnet.exe"); } catch (ArgumentException) { }
        }
        throw new AwsException("ServiceException", $"Runtime dotnet10 is not installed: no dotnet.exe was found. Place one in {Path.Combine(RuntimesFolder, "dotnet10")} or set {DotnetVariable}.", 500);
    }
}
