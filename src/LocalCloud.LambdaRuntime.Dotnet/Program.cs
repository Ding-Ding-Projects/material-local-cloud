using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace LocalCloud.LambdaRuntime;

/// <summary>
/// .NET entry point for the local Lambda service. The handler string is Assembly::Namespace.Type::Method.
/// It speaks the Lambda Runtime API on the loopback address in AWS_LAMBDA_RUNTIME_API (host:port/token).
/// </summary>
public static class Program
{
    private static long _deadline;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public static async Task<int> Main()
    {
        var api = Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API") ?? "";
        var slash = api.IndexOf('/');
        var baseUri = new Uri("http://" + (slash < 0 ? api : api[..slash]) + (slash < 0 ? "" : api[slash..]) + "/");
        using var http = new HttpClient { BaseAddress = baseUri, Timeout = Timeout.InfiniteTimeSpan };
        var root = Environment.GetEnvironmentVariable("LAMBDA_TASK_ROOT") ?? ".";
        var opt = Environment.GetEnvironmentVariable("AWS_LAMBDA_OPT_DIR");
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            foreach (var folder in new[] { root, opt, opt is null ? null : Path.Combine(opt, "dotnet") })
            {
                if (folder is null) continue;
                var file = Path.Combine(folder, name.Name + ".dll");
                if (File.Exists(file)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
            }
            return null;
        };

        object? instance;
        MethodInfo method;
        try { (method, instance) = Load(root); }
        catch (Exception e)
        {
            var type = e is HandlerException h ? h.Kind : e.GetType().Name;
            await Post(http, "2018-06-01/runtime/init/error", Error(e, type), type);
            return 1;
        }

        for (;;)
        {
            using var next = await http.GetAsync("2018-06-01/runtime/invocation/next");
            var id = next.Headers.GetValues("Lambda-Runtime-Aws-Request-Id").First();
            _deadline = long.Parse(next.Headers.GetValues("Lambda-Runtime-Deadline-Ms").First());
            var headers = next.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.First());
            var body = await next.Content.ReadAsByteArrayAsync();
            byte[]? payload = null;
            Exception? failure = null;
            try { payload = await Run(method, instance, body, headers); }
            catch (Exception e) { failure = e is TargetInvocationException { InnerException: { } inner } ? inner : e; }
            Console.Out.Write("\u0001MLC-END " + id + "\n");
            Console.Out.Flush();
            if (failure is null) await Post(http, $"2018-06-01/runtime/invocation/{id}/response", payload!, null);
            else await Post(http, $"2018-06-01/runtime/invocation/{id}/error", Error(failure, failure.GetType().Name), failure.GetType().Name);
        }
    }

    private sealed class HandlerException(string kind, string message) : Exception(message) { public string Kind { get; } = kind; }

    private static (MethodInfo, object?) Load(string root)
    {
        var spec = Environment.GetEnvironmentVariable("_HANDLER") ?? "";
        var parts = spec.Split("::");
        if (parts.Length != 3) throw new HandlerException("Runtime.MalformedHandlerName", $"Bad handler '{spec}'. Expected Assembly::Namespace.Type::Method.");
        var file = Path.GetFullPath(Path.Combine(root, parts[0] + ".dll"));
        if (!file.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            throw new HandlerException("Runtime.ImportModuleError", $"Could not find assembly '{parts[0]}'.");
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
        var type = assembly.GetType(parts[1]) ?? throw new HandlerException("Runtime.TypeLoadError", $"Could not find type '{parts[1]}'.");
        var method = type.GetMethod(parts[2], BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
            ?? throw new HandlerException("Runtime.HandlerNotFound", $"Could not find method '{parts[2]}' on '{parts[1]}'.");
        if (method.GetParameters().Length > 2) throw new HandlerException("Runtime.HandlerNotFound", "A handler takes at most an input and a context.");
        return (method, method.IsStatic ? null : Activator.CreateInstance(type, true));
    }

    private static async Task<byte[]> Run(MethodInfo method, object? instance, byte[] body, Dictionary<string, string> headers)
    {
        var parameters = method.GetParameters();
        var args = new object?[parameters.Length];
        var inputSeen = false;
        var input = body.Length == 0 ? "null"u8.ToArray() : body;
        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (type.FullName == "Amazon.Lambda.Core.ILambdaContext" || (type.IsInterface && type.Name == "ILambdaContext")) args[i] = Context(type, headers);
            else if (!inputSeen)
            {
                inputSeen = true;
                args[i] = type == typeof(Stream) ? new MemoryStream(body)
                    : type == typeof(byte[]) ? body
                    : type == typeof(JsonDocument) ? JsonDocument.Parse(input)
                    : JsonSerializer.Deserialize(input, type, Json);
            }
            else args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
        }
        var result = method.Invoke(instance, args);
        if (result is Task task)
        {
            await task;
            result = task.GetType().IsGenericType ? task.GetType().GetProperty("Result")!.GetValue(task) : null;
            if (result?.GetType().FullName == "System.Threading.Tasks.VoidTaskResult") result = null;
        }
        if (result is Stream stream) { using var copy = new MemoryStream(); await stream.CopyToAsync(copy); return copy.ToArray(); }
        return JsonSerializer.SerializeToUtf8Bytes(result, Json);
    }

    private static object Context(Type iface, Dictionary<string, string> headers)
    {
        var create = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create))!.MakeGenericMethod(iface, typeof(ContextProxy));
        var proxy = create.Invoke(null, null)!;
        ((ContextProxy)proxy).Headers = headers;
        return proxy;
    }

    public class ContextProxy : DispatchProxy
    {
        public Dictionary<string, string> Headers { get; set; } = new();

        protected override object? Invoke(MethodInfo? target, object?[]? args)
        {
            var name = target!.Name.StartsWith("get_", StringComparison.Ordinal) ? target.Name[4..] : target.Name;
            object? value = name switch
            {
                "AwsRequestId" => Headers.GetValueOrDefault("lambda-runtime-aws-request-id"),
                "FunctionName" => Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME"),
                "FunctionVersion" => Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_VERSION"),
                "InvokedFunctionArn" => Headers.GetValueOrDefault("lambda-runtime-invoked-function-arn"),
                "LogGroupName" => Environment.GetEnvironmentVariable("AWS_LAMBDA_LOG_GROUP_NAME"),
                "LogStreamName" => Environment.GetEnvironmentVariable("AWS_LAMBDA_LOG_STREAM_NAME"),
                "MemoryLimitInMB" => int.Parse(Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_MEMORY_SIZE") ?? "128"),
                "RemainingTime" => TimeSpan.FromMilliseconds(Math.Max(0, _deadline - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())),
                _ => null,
            };
            return value ?? (target.ReturnType.IsValueType && target.ReturnType != typeof(void) ? Activator.CreateInstance(target.ReturnType) : null);
        }
    }

    private static byte[] Error(Exception e, string type) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        errorType = type,
        errorMessage = e.Message,
        stackTrace = (e.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray(),
    });

    private static async Task Post(HttpClient http, string route, byte[] body, string? errorType)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = content };
        if (errorType is not null) request.Headers.Add("Lambda-Runtime-Function-Error-Type", errorType);
        using var response = await http.SendAsync(request);
    }
}
