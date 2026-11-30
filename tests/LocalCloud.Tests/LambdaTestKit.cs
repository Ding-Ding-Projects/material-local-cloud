using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Amazon.CloudWatchLogs;
using Amazon.CloudWatchLogs.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.Runtime;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Real runtimes, real function code and clients for the Lambda tests. A missing runtime fails the test; it never passes by skipping.</summary>
internal static class LambdaKit
{
    public const string Trust = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"lambda.amazonaws.com"},"Action":"sts:AssumeRole"}]}""";
    public const string HostSecretName = "MLC_TEST_HOST_SECRET";
    public static readonly string HostSecret = "host-secret-" + Guid.NewGuid().ToString("N");

    public static string RuntimesFolder { get; private set; } = "";

    [ModuleInitializer]
    internal static void Init()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "out", "runtimes")) && Directory.Exists(Path.Combine(dir.FullName, "build")))
            {
                RuntimesFolder = Path.Combine(dir.FullName, "out", "runtimes");
                break;
            }
        if (RuntimesFolder.Length > 0) System.Environment.SetEnvironmentVariable("MLC_LAMBDA_RUNTIMES", RuntimesFolder);
        // A variable of the host that no function may ever see.
        System.Environment.SetEnvironmentVariable(HostSecretName, HostSecret);
    }

    /// <summary>Fails with the exact fix when a runtime is not installed.</summary>
    public static void Require(string runtime)
    {
        var folder = runtime switch { "nodejs22.x" => "node22", "nodejs24.x" => "node24", "python3.12" => "python312", "python3.13" => "python313", _ => "" };
        if (folder.Length == 0) return;
        var exe = Path.Combine(RuntimesFolder, folder, runtime.StartsWith("node") ? "node.exe" : "python.exe");
        Assert.True(File.Exists(exe), $"Runtime {runtime} is not installed ({exe} is missing). Run build/get-lambda-runtimes.ps1 from the repository root. This test cannot pass without it.");
    }

    public static byte[] Zip(params (string Name, string Content)[] files) => ZipBytes(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Content))).ToArray());

    public static byte[] ZipBytes(params (string Name, byte[] Content)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(content);
            }
        return memory.ToArray();
    }

    public static byte[] DotnetZip() => ZipBytes(("LocalCloud.Lambda.Samples.dll", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LocalCloud.Lambda.Samples.dll"))));

    public static AmazonLambdaClient Lambda(this EngineFixture engine, AWSCredentials? credentials = null) => new(credentials ?? engine.Root, engine.Configure(new AmazonLambdaConfig { Timeout = TimeSpan.FromMinutes(2) }));

    public static AmazonCloudWatchLogsClient Logs(this EngineFixture engine) => new(engine.Root, engine.Configure(new AmazonCloudWatchLogsConfig()));

    public static async Task<string> RoleAsync(this EngineFixture engine, string name = "fn-role", string? policy = null)
    {
        var iam = new AmazonIdentityManagementServiceClient(engine.Root, engine.Configure(new AmazonIdentityManagementServiceConfig()));
        var role = (await iam.CreateRoleAsync(new CreateRoleRequest { RoleName = name, AssumeRolePolicyDocument = Trust })).Role;
        if (policy is not null) await iam.PutRolePolicyAsync(new PutRolePolicyRequest { RoleName = name, PolicyName = "inline", PolicyDocument = policy });
        return role.Arn;
    }

    public static async Task<FunctionConfiguration> CreateAsync(this EngineFixture engine, string name, string runtime, string handler, byte[] zip, string? role = null, Action<CreateFunctionRequest>? tweak = null)
    {
        Require(runtime);
        var request = new CreateFunctionRequest
        {
            FunctionName = name, Runtime = new Runtime(runtime), Handler = handler, Role = role ?? await engine.RoleAsync("role-" + name),
            Code = new FunctionCode { ZipFile = new MemoryStream(zip) }, Timeout = 10, MemorySize = 128,
        };
        tweak?.Invoke(request);
        var client = engine.Lambda();
        var created = await client.CreateFunctionAsync(request);
        await Eventually(async () => (await client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = name })).State == Amazon.Lambda.State.Active, "the function to become active");
        return new FunctionConfiguration { FunctionArn = created.FunctionArn, FunctionName = created.FunctionName, Role = created.Role };
    }

    public static async Task<JsonElement> InvokeAsync(this EngineFixture engine, string function, object payload, string? qualifier = null)
    {
        var response = await engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = function, Qualifier = qualifier, Payload = JsonSerializer.Serialize(payload) });
        Assert.Null(response.FunctionError);
        return JsonDocument.Parse(response.Payload.ToArray()).RootElement.Clone();
    }

    public static async Task Eventually(Func<Task<bool>> check, string what, int seconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try { if (await check()) return; }
            catch (Exception e) when (e is AmazonServiceException or System.InvalidOperationException) { }
            await Task.Delay(200);
        }
        Assert.Fail($"Timed out after {seconds} seconds waiting for {what}.");
    }

    public static async Task<List<string>> LogLinesAsync(this EngineFixture engine, string function)
    {
        var found = new List<(long Time, string Message)>();
        try
        {
            var logs = engine.Logs();
            var streams = (await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "/aws/lambda/" + function })).LogStreams;
            foreach (var stream in streams)
            {
                var events = await logs.GetLogEventsAsync(new GetLogEventsRequest { LogGroupName = "/aws/lambda/" + function, LogStreamName = stream.LogStreamName, StartFromHead = true });
                found.AddRange(events.Events.Select(e => (new DateTimeOffset(e.Timestamp!.Value, TimeSpan.Zero).ToUnixTimeMilliseconds(), e.Message.TrimEnd('\n'))));
            }
        }
        catch (Amazon.CloudWatchLogs.Model.ResourceNotFoundException) { }
        // Several log streams exist when several environments ran; order the events by time so tests read one story.
        return found.OrderBy(f => f.Time).Select(f => f.Message).ToList();
    }

    public static async Task<List<string>> WaitForLogAsync(this EngineFixture engine, string function, Func<List<string>, bool> done, string what, int seconds = 40)
    {
        List<string> last = [];
        await Eventually(async () => done(last = await engine.LogLinesAsync(function)), what, seconds);
        return last;
    }

    public static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public static async Task<bool> WaitDeadAsync(int pid, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (!ProcessAlive(pid)) return true;
            await Task.Delay(100);
        }
        return !ProcessAlive(pid);
    }

    // ---------------------------------------------------------------- function code

    public const string NodeCode = """
        const cp = require('child_process');
        let n = 0;
        exports.handler = async (event, context) => {
          n++;
          switch (event.op) {
            case 'echo': return event;
            case 'info': return { n, pid: process.pid, ppid: process.ppid, version: process.version, name: context.functionName, fnVersion: context.functionVersion, memory: context.memoryLimitInMB, remaining: context.getRemainingTimeInMillis(), env: Object.keys(process.env), region: process.env.AWS_REGION, cwd: process.cwd() };
            case 'throw': throw new Error('boom');
            case 'sleep': await new Promise(r => setTimeout(r, event.ms)); return 'slept';
            case 'spawn': { const c = cp.spawn(process.execPath, ['-e', 'setInterval(()=>{},1000)'], { stdio: 'ignore' }); return { child: c.pid, pid: process.pid }; }
            case 'log': console.log('hello-log ' + event.text); return 'ok';
            case 'alloc': { const a = []; for (let i = 0; i < event.mb; i++) a.push(Buffer.alloc(1024 * 1024, 1)); return 'allocated'; }
            case 'env': return process.env[event.name] ?? null;
            case 'layer': return require(event.module).value;
            case 'version': return context.functionVersion;
            case 'zipbomb': return 'x';
          }
          return { unknown: event };
        };
        """;

    public const string PythonCode = """
        import os, sys, json, hmac, hashlib, datetime, subprocess, time, urllib.request, urllib.error, urllib.parse
        n = 0

        def _h(k, m): return hmac.new(k, m.encode(), hashlib.sha256).digest()

        def aws(service, method, path, query='', body=b'', headers=None):
            ep = os.environ['AWS_ENDPOINT_URL'].rstrip('/')
            host = ep.split('://', 1)[1]
            region = os.environ['AWS_REGION']
            now = datetime.datetime.now(datetime.timezone.utc)
            amz = now.strftime('%Y%m%dT%H%M%SZ'); day = now.strftime('%Y%m%d')
            payload = hashlib.sha256(body).hexdigest()
            hd = {'host': host, 'x-amz-date': amz, 'x-amz-security-token': os.environ['AWS_SESSION_TOKEN'], 'x-amz-content-sha256': payload}
            if headers: hd.update({k.lower(): v for k, v in headers.items()})
            names = sorted(hd)
            canon = '\n'.join([method, urllib.parse.quote(path, safe='/-_.~'), query, ''.join(f'{k}:{hd[k].strip()}\n' for k in names), ';'.join(names), payload])
            scope = f'{day}/{region}/{service}/aws4_request'
            to_sign = '\n'.join(['AWS4-HMAC-SHA256', amz, scope, hashlib.sha256(canon.encode()).hexdigest()])
            key = _h(_h(_h(_h(('AWS4' + os.environ['AWS_SECRET_ACCESS_KEY']).encode(), day), region), service), 'aws4_request')
            sig = hmac.new(key, to_sign.encode(), hashlib.sha256).hexdigest()
            hd['authorization'] = f"AWS4-HMAC-SHA256 Credential={os.environ['AWS_ACCESS_KEY_ID']}/{scope}, SignedHeaders={';'.join(names)}, Signature={sig}"
            req = urllib.request.Request(ep + path + ('?' + query if query else ''), data=body if method != 'GET' else None, method=method, headers=hd)
            try:
                with urllib.request.urlopen(req, timeout=10) as r: return r.status, r.read().decode()
            except urllib.error.HTTPError as e: return e.code, e.read().decode()

        def handler(event, context):
            global n
            n += 1
            op = event.get('op')
            if op == 'echo': return event
            if op == 'info': return {'n': n, 'pid': os.getpid(), 'ppid': os.getppid(), 'version': sys.version.split()[0], 'name': context.function_name, 'fnVersion': context.function_version, 'memory': context.memory_limit_in_mb, 'remaining': context.get_remaining_time_in_millis(), 'env': list(os.environ.keys()), 'region': os.environ.get('AWS_REGION')}
            if op == 'throw': raise ValueError('boom')
            if op == 'sleep':
                time.sleep(event['ms'] / 1000); return 'slept'
            if op == 'spawn':
                p = subprocess.Popen([sys.executable, '-c', 'import time\nwhile True: time.sleep(1)'])
                return {'child': p.pid, 'pid': os.getpid()}
            if op == 'log':
                print('hello-log ' + event['text']); return 'ok'
            if op == 'env': return os.environ.get(event['name'])
            if op == 'layer':
                import importlib; return importlib.import_module(event['module']).value
            if op == 'whoami':
                return aws('sts', 'POST', '/', '', b'Action=GetCallerIdentity&Version=2011-06-15', {'content-type': 'application/x-www-form-urlencoded; charset=utf-8'})
            if op == 'api':
                import http.client
                hp, _, tok = os.environ['AWS_LAMBDA_RUNTIME_API'].partition('/')
                host, port = hp.split(':')
                def get(path):
                    c = http.client.HTTPConnection(host, int(port), timeout=5); c.request('GET', path); return c.getresponse().status
                return {'listens': host, 'own': len(tok), 'badToken': get('/' + 'f' * 48 + '/2018-06-01/runtime/invocation/next'), 'noToken': get('/2018-06-01/runtime/invocation/next'), 'token': tok}
            if op == 's3get': return aws('s3', 'GET', '/' + event['bucket'] + '/' + event['key'])
            if op == 's3put': return aws('s3', 'PUT', '/' + event['bucket'] + '/' + event['key'], '', event['body'].encode())
            return {'unknown': event}
        """;
}
