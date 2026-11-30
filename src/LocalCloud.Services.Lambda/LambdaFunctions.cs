using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;
using LocalCloud.Services.Iam;

namespace LocalCloud.Services.Lambda;

public sealed partial class LambdaService
{
    private const long MaxZipBytes = 52_428_800;
    private static readonly string[] ReservedVariables =
    [
        "_HANDLER", "_X_AMZN_TRACE_ID", "AWS_DEFAULT_REGION", "AWS_REGION", "AWS_EXECUTION_ENV", "AWS_LAMBDA_FUNCTION_NAME", "AWS_LAMBDA_FUNCTION_MEMORY_SIZE",
        "AWS_LAMBDA_FUNCTION_VERSION", "AWS_LAMBDA_INITIALIZATION_TYPE", "AWS_LAMBDA_LOG_GROUP_NAME", "AWS_LAMBDA_LOG_STREAM_NAME", "AWS_ACCESS_KEY",
        "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN", "AWS_LAMBDA_RUNTIME_API", "LAMBDA_TASK_ROOT", "LAMBDA_RUNTIME_DIR",
    ];

    [GeneratedRegex(@"^arn:(aws[a-zA-Z-]*)?:iam::\d{12}:role/[a-zA-Z_0-9+=,.@\-_/]+$")]
    private static partial Regex RolePattern();
    [GeneratedRegex(@"^[a-zA-Z]([a-zA-Z0-9_])+$")]
    private static partial Regex VariablePattern();
    [GeneratedRegex(@"^(?![0-9]+$)[a-zA-Z0-9-_]+$")]
    private static partial Regex AliasPattern();

    private void RegisterFunctionRoutes()
    {
        Map("POST", "/2015-03-31/functions", "CreateFunction", CreateFunction);
        Map("GET", "/2015-03-31/functions", "ListFunctions", ListFunctions);
        Map("GET", "/2015-03-31/functions/{name}", "GetFunction", GetFunction);
        Map("DELETE", "/2015-03-31/functions/{name}", "DeleteFunction", DeleteFunction);
        Map("GET", "/2015-03-31/functions/{name}/configuration", "GetFunctionConfiguration", GetFunctionConfiguration);
        Map("PUT", "/2015-03-31/functions/{name}/code", "UpdateFunctionCode", UpdateFunctionCode);
        Map("PUT", "/2015-03-31/functions/{name}/configuration", "UpdateFunctionConfiguration", UpdateFunctionConfiguration);
        Map("POST", "/2015-03-31/functions/{name}/invocations", "Invoke", Invoke);
        Map("POST", "/2015-03-31/functions/{name}/versions", "PublishVersion", PublishVersion);
        Map("GET", "/2015-03-31/functions/{name}/versions", "ListVersionsByFunction", ListVersionsByFunction);
        Map("POST", "/2015-03-31/functions/{name}/aliases", "CreateAlias", CreateAlias);
        Map("GET", "/2015-03-31/functions/{name}/aliases", "ListAliases", ListAliases);
        Map("GET", "/2015-03-31/functions/{name}/aliases/{alias}", "GetAlias", GetAlias);
        Map("PUT", "/2015-03-31/functions/{name}/aliases/{alias}", "UpdateAlias", UpdateAlias);
        Map("DELETE", "/2015-03-31/functions/{name}/aliases/{alias}", "DeleteAlias", DeleteAlias);
        Map("POST", "/2015-03-31/functions/{name}/policy", "AddPermission", AddPermission);
        Map("GET", "/2015-03-31/functions/{name}/policy", "GetPolicy", GetPolicy);
        Map("DELETE", "/2015-03-31/functions/{name}/policy/{sid}", "RemovePermission", RemovePermission);
        Map("PUT", "/2017-10-31/functions/{name}/concurrency", "PutFunctionConcurrency", PutConcurrency);
        Map("GET", "/2019-09-30/functions/{name}/concurrency", "GetFunctionConcurrency", GetConcurrency);
        Map("DELETE", "/2017-10-31/functions/{name}/concurrency", "DeleteFunctionConcurrency", DeleteConcurrency);
        Map("PUT", "/2019-09-30/functions/{name}/provisioned-concurrency", "PutProvisionedConcurrencyConfig", PutProvisioned);
        Map("GET", "/2019-09-30/functions/{name}/provisioned-concurrency", "GetProvisionedConcurrencyConfig", GetProvisioned);
        Map("DELETE", "/2019-09-30/functions/{name}/provisioned-concurrency", "DeleteProvisionedConcurrencyConfig", DeleteProvisioned);
        Map("PUT", "/2019-09-25/functions/{name}/event-invoke-config", "PutFunctionEventInvokeConfig", (c, a) => PutEventInvokeConfig(c, a, true));
        Map("POST", "/2019-09-25/functions/{name}/event-invoke-config", "UpdateFunctionEventInvokeConfig", (c, a) => PutEventInvokeConfig(c, a, false));
        Map("GET", "/2019-09-25/functions/{name}/event-invoke-config", "GetFunctionEventInvokeConfig", GetEventInvokeConfig);
        Map("DELETE", "/2019-09-25/functions/{name}/event-invoke-config", "DeleteFunctionEventInvokeConfig", DeleteEventInvokeConfig);
        Map("GET", "/2019-09-25/functions/{name}/event-invoke-config/list", "ListFunctionEventInvokeConfigs", ListEventInvokeConfigs);
        Map("POST", "/2017-03-31/tags/{arn}", "TagResource", TagResource);
        Map("GET", "/2017-03-31/tags/{arn}", "ListTags", ListTags);
        Map("DELETE", "/2017-03-31/tags/{arn}", "UntagResource", UntagResource);
        Map("GET", "/2016-08-19/account-settings", "GetAccountSettings", GetAccountSettings);
        Map("POST", "/2021-10-31/functions/{name}/url", "CreateFunctionUrlConfig", (c, _) => throw AwsException.NotBuilt("lambda", "CreateFunctionUrlConfig: function URLs need a gateway route"), false);
        Map("POST", "/2021-11-15/functions/{name}/response-streaming-invocations", "InvokeWithResponseStream", (c, _) => throw AwsException.NotBuilt("lambda", "InvokeWithResponseStream"), false);
    }

    // ================================================================ resolution

    private sealed record Resolved(FunctionRecord Function, FunctionConfig Config, string Version, string? Qualifier);

    private static bool IsVersion(string text) => text.Length > 0 && text[0] != '0' && text.All(char.IsAsciiDigit);

    private Resolved Resolve(ServiceStore.Session s, string account, string region, string name, string? qualifier, bool weighted)
    {
        var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(account, region, name);
        if (string.IsNullOrEmpty(qualifier) || qualifier == "$LATEST") return new Resolved(fn, fn.Latest, "$LATEST", qualifier);
        if (IsVersion(qualifier))
        {
            var v = s.Get<VersionRecord>("version", $"{name}/{long.Parse(qualifier):D10}") ?? throw FunctionMissing(account, region, name, qualifier);
            return new Resolved(fn, v.Config, v.Version, qualifier);
        }
        var alias = s.Get<AliasRecord>("alias", $"{name}/{qualifier}") ?? throw FunctionMissing(account, region, name, qualifier);
        var version = alias.Version;
        if (weighted && alias.Weights.Count > 0)
        {
            var roll = Random.Shared.NextDouble();
            var cumulative = 0d;
            foreach (var (v, w) in alias.Weights)
            {
                cumulative += w;
                if (roll < cumulative) { version = v; break; }
            }
        }
        if (version == "$LATEST") return new Resolved(fn, fn.Latest, "$LATEST", qualifier);
        var record = s.Get<VersionRecord>("version", $"{name}/{long.Parse(version):D10}") ?? throw FunctionMissing(account, region, name, qualifier);
        return new Resolved(fn, record.Config, record.Version, qualifier);
    }

    private static string ConfigFingerprint(FunctionConfig f)
    {
        var copy = f.Clone();
        copy.RevisionId = "";
        copy.LastModified = default;
        copy.ReadyAt = default;
        copy.Creating = false;
        return JsonSerializer.Serialize(copy, ServiceStore.Json);
    }

    // ================================================================ code, role and settings

    private async Task<(string Blob, long Size, string Sha)> ReadCodeAsync(AwsContext c, JsonObject code)
    {
        if (code.Text("ImageUri") is not null) throw AwsException.NotBuilt("lambda", "container image packages");
        byte[]? bytes = null;
        Stream? stream = null;
        try
        {
            if (code.Text("ZipFile") is { } zip)
            {
                try { bytes = Convert.FromBase64String(zip); }
                catch (FormatException) { throw Invalid("Could not unzip uploaded file. Please check your file, then try to upload again."); }
                if (bytes.Length > MaxZipBytes) throw new AwsException("RequestEntityTooLargeException", "Request must be smaller than 50 MB for ZipFile.", 413);
                stream = new MemoryStream(bytes);
            }
            else if (code.Text("S3Bucket") is { } bucket && code.Text("S3Key") is { } key)
            {
                var source = _engine.Shared<ILambdaCodeSource>() ?? throw AwsException.NotBuilt("lambda", "code from S3: the S3 service is not connected to the function service");
                var opened = await source.OpenAsync(c.Principal, c.AccountId, bucket, key, code.Text("S3ObjectVersion"), c.Cancel)
                    ?? throw Invalid("Error occurred while GetObject. S3 Error Code: NoSuchKey. S3 Error Message: The specified key does not exist.");
                var memory = new MemoryStream();
                await using (opened)
                {
                    var buffer = new byte[81920];
                    int count;
                    while ((count = await opened.ReadAsync(buffer, c.Cancel)) > 0)
                    {
                        if (memory.Length + count > MaxZipBytes) throw new AwsException("CodeStorageExceededException", "The deployment package exceeds 50 MB.", 400);
                        memory.Write(buffer, 0, count);
                    }
                }
                memory.Position = 0;
                stream = memory;
            }
            else throw Invalid("Please provide a source for function code.");
            ZipExtractor.Validate(stream);
            stream.Position = 0;
            var blob = await _engine.Blobs.AddAsync(stream, MaxZipBytes, cancel: c.Cancel);
            return (blob.Id, blob.Length, Convert.ToBase64String(blob.Sha256));
        }
        finally { if (stream is not null) await stream.DisposeAsync(); }
    }

    private void CheckRole(AwsContext c, string roleArn)
    {
        if (!RolePattern().IsMatch(roleArn)) throw Invalid($"1 validation error detected: Value '{roleArn}' at 'role' failed to satisfy constraint: Member must satisfy regular expression pattern: arn:(aws[a-zA-Z-]*)?:iam::\\d{{12}}:role/?[a-zA-Z_0-9+=,.@\\-_/]+");
        var parts = roleArn.Split(':', 6);
        if (parts[4] != c.AccountId) throw Invalid("The role defined for the function cannot be assumed by Lambda.");
        var name = parts[5][(parts[5].LastIndexOf('/') + 1)..];
        var role = _credentials.Account(c.AccountId).Read(s => s.Get<RoleEntity>("role", name));
        var assumable = role is not null && Policy.Parse("trust", role.Trust).Statements.Any(st => st.Allow && st.Principals is not null
            && st.Principals.TryGetValue("Service", out var services) && services.Contains("lambda.amazonaws.com")
            && st.Actions.Any(a => Wildcard.Match(a, "sts:AssumeRole", true)));
        if (!assumable) throw Invalid("The role defined for the function cannot be assumed by Lambda.");
        c.Authorize("iam:PassRole", roleArn, conditions: [("iam:PassedToService", "lambda.amazonaws.com")]);
    }

    private void CheckLayers(AwsContext c, List<string> layers)
    {
        if (layers.Count > 5) throw Invalid("1 validation error detected: Value at 'layers' failed to satisfy constraint: Member must have length less than or equal to 5");
        foreach (var arn in layers)
        {
            var parts = arn.Split(':');
            if (parts.Length != 8 || parts[2] != "lambda" || parts[5] != "layer" || !long.TryParse(parts[7], out var version))
                throw Invalid($"1 validation error detected: Value '{arn}' at 'layers.1.member' failed to satisfy constraint: Member must satisfy regular expression pattern: arn:[a-zA-Z0-9-]+:lambda:[a-zA-Z0-9-]+:\\d{{12}}:layer:[a-zA-Z0-9-_]+:[0-9]+");
            if (parts[3] != c.Region || parts[4] != c.AccountId) throw Invalid($"Layer version {arn} must be in the region and the account of the function.");
            if (c.Store().Read(s => s.Get<LayerVersionRecord>("layerversion", $"{parts[6]}/{version:D10}")) is null) throw Invalid($"Layer version {arn} does not exist.");
        }
    }

    private void ApplySettings(AwsContext c, string name, JsonObject b, FunctionConfig f, bool create)
    {
        if (b.Text("PackageType") is { } package && package != "Zip") throw AwsException.NotBuilt("lambda", "container image packages");
        if (b.Object("VpcConfig") is { } vpc && ((vpc.Array("SubnetIds")?.Count ?? 0) > 0 || (vpc.Array("SecurityGroupIds")?.Count ?? 0) > 0)) throw AwsException.NotBuilt("lambda", "VpcConfig");
        if (b.Array("FileSystemConfigs") is { Count: > 0 }) throw AwsException.NotBuilt("lambda", "FileSystemConfigs");
        if (b.Text("KMSKeyArn") is { Length: > 0 }) throw AwsException.NotBuilt("lambda", "KMSKeyArn");
        if (b.Text("CodeSigningConfigArn") is not null) throw AwsException.NotBuilt("lambda", "code signing");
        if (b.Object("ImageConfig") is not null) throw AwsException.NotBuilt("lambda", "ImageConfig");
        if (b.Object("SnapStart") is { } snap && snap.Text("ApplyOn") is { } apply && apply != "None") throw AwsException.NotBuilt("lambda", "SnapStart");
        if (b.Array("Architectures") is { } arches)
        {
            if (arches.Count != 1) throw Invalid("Architectures must hold exactly one value.");
            var arch = arches[0]!.GetValue<string>();
            if (arch != "x86_64") throw AwsException.NotBuilt("lambda", "architecture " + arch);
        }
        if (b.Text("Runtime") is { } runtime) { RuntimeLocator.Get(runtime); f.Runtime = runtime; }
        if (b.Text("Handler") is { } handler)
        {
            if (handler.Length is 0 or > 128 || handler.Any(char.IsWhiteSpace)) throw Invalid($"1 validation error detected: Value '{handler}' at 'handler' failed to satisfy constraint: Member must satisfy regular expression pattern: [^\\s]+");
            f.Handler = handler;
        }
        if (b.Text("Role") is { } role) { CheckRole(c, role); f.Role = role; }
        if (b.Text("Description") is { } description)
        {
            if (description.Length > 256) throw Invalid("1 validation error detected: Value at 'description' failed to satisfy constraint: Member must have length less than or equal to 256");
            f.Description = description;
        }
        if (Int(b, "Timeout") is { } timeout)
        {
            if (timeout is < 1 or > 900) throw Invalid($"1 validation error detected: Value '{timeout}' at 'timeout' failed to satisfy constraint: Member must have value less than or equal to 900");
            f.Timeout = timeout;
        }
        if (Int(b, "MemorySize") is { } memory)
        {
            if (memory is < 128 or > 10240) throw Invalid($"1 validation error detected: Value '{memory}' at 'memorySize' failed to satisfy constraint: Member must have value less than or equal to 10240");
            f.MemorySize = memory;
        }
        if (b.Object("EphemeralStorage") is { } storage && Int(storage, "Size") is { } size)
        {
            if (size is < 512 or > 10240) throw Invalid($"1 validation error detected: Value '{size}' at 'ephemeralStorage.size' failed to satisfy constraint: Member must have value between 512 and 10240");
            f.EphemeralSize = size;
        }
        if (b.Object("Environment") is { } environment)
        {
            if (environment.Text("KMSKeyArn") is { Length: > 0 }) throw AwsException.NotBuilt("lambda", "KMSKeyArn");
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            if (environment.Object("Variables") is { } given)
                foreach (var (k, v) in given)
                {
                    if (!VariablePattern().IsMatch(k)) throw Invalid($"1 validation error detected: Value '{k}' at 'environment.variables' failed to satisfy constraint: Map keys must satisfy regular expression pattern: [a-zA-Z]([a-zA-Z0-9_])+");
                    variables[k] = v?.GetValue<string>() ?? "";
                }
            var reserved = variables.Keys.Where(k => ReservedVariables.Contains(k, StringComparer.OrdinalIgnoreCase) || k.StartsWith("AWS_LAMBDA_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("AWS_XRAY_", StringComparison.OrdinalIgnoreCase)).ToList();
            if (reserved.Count > 0) throw Invalid($"Lambda was unable to configure your environment variables because the environment variables you have provided contains reserved keys that are currently not supported for modification. Reserved keys used in this request: {string.Join(", ", reserved)}");
            if (variables.Sum(p => Encoding.UTF8.GetByteCount(p.Key) + Encoding.UTF8.GetByteCount(p.Value)) > 4096) throw Invalid("Environment variable configuration exceeds the supported size of 4096 bytes.");
            f.SealedEnvironment = variables.Count == 0 ? null : _engine.Keys.Seal(JsonSerializer.SerializeToUtf8Bytes(variables), EnvPurpose(c.AccountId, c.Region, name));
        }
        if (b.Array("Layers") is { } layerArray)
        {
            var layers = layerArray.Select(n => n!.GetValue<string>()).ToList();
            CheckLayers(c, layers);
            f.Layers = layers;
        }
        if (b.Object("TracingConfig") is { } tracing && tracing.Text("Mode") is { } mode)
        {
            if (mode is not ("Active" or "PassThrough")) throw Invalid($"1 validation error detected: Value '{mode}' at 'tracingConfig.mode' failed to satisfy constraint: Member must satisfy enum value set: [Active, PassThrough]");
            f.TracingMode = mode;
        }
        if (b.Object("DeadLetterConfig") is { } dead && dead.Text("TargetArn") is { } target)
        {
            if (target.Length > 0 && !Regex.IsMatch(target, @"^arn:aws:(sqs|sns):[a-z0-9-]+:\d{12}:.+$")) throw Invalid("The provided DeadLetterConfig TargetArn must be an SQS queue or an SNS topic.");
            f.DeadLetterTarget = target.Length == 0 ? null : target;
        }
        if (b.Object("LoggingConfig") is { } logging)
        {
            if (logging.Text("LogFormat") is { } format)
            {
                if (format is not ("Text" or "JSON")) throw Invalid($"1 validation error detected: Value '{format}' at 'loggingConfig.logFormat' failed to satisfy constraint: Member must satisfy enum value set: [Text, JSON]");
                f.LogFormat = format;
            }
            if (logging.Text("LogGroup") is { Length: > 0 } group) f.LogGroup = group;
        }
        if (create && (f.Runtime.Length == 0 || f.Handler.Length == 0)) throw Invalid("Runtime and Handler are required for Zip packages.");
    }

    // ================================================================ functions

    private async Task CreateFunction(AwsContext c, Dictionary<string, string> args)
    {
        var b = c.Json;
        var name = Str(b, "FunctionName") ?? throw Invalid("FunctionName is required.");
        if (name.StartsWith("arn:", StringComparison.Ordinal)) name = ParseFunction(c, name).Name;
        if (!NamePattern().IsMatch(name)) throw Invalid($"1 validation error detected: Value '{name}' at 'functionName' failed to satisfy constraint: Member must satisfy regular expression pattern: (arn:(aws[a-zA-Z-]*)?:lambda:)?([a-z]{{2}}(-gov)?-[a-z]+-\\d{{1}}:)?(\\d{{12}}:)?(function:)?([a-zA-Z0-9-_]+)(:(\\$LATEST|[a-zA-Z0-9-_]+))?");
        c.Authorize("lambda:CreateFunction", FunctionArn(c.AccountId, c.Region, name));
        if (Str(b, "Role") is null) throw Invalid("Role is required.");
        var now = c.Now;
        var config = new FunctionConfig { LastModified = now, ReadyAt = now + PendingFor, Creating = true, RevisionId = NewRevision() };
        ApplySettings(c, name, b, config, true);
        var (blob, size, sha) = await ReadCodeAsync(c, b.Object("Code") ?? throw Invalid("Code is required."));
        config.CodeBlob = blob;
        config.CodeSize = size;
        config.CodeSha256 = sha;
        var record = new FunctionRecord { Name = name, Latest = config, Created = now };
        if (b.Object("Tags") is { } tags) foreach (var (k, v) in tags) record.Tags[k] = v?.GetValue<string>() ?? "";
        var published = b.Flag("Publish") == true;
        c.Store().Write(s =>
        {
            if (s.Get<FunctionRecord>("function", name) is not null) throw Conflict($"Function already exist: {name}");
            if (published) PublishInternal(s, record, config, "", now);
            s.Put("function", name, record);
        });
        var version = published ? "1" : "$LATEST";
        await Reply(c, ConfigNode(c.AccountId, c.Region, name, published ? c.Store().Read(s => s.Get<VersionRecord>("version", $"{name}/{1:D10}"))!.Config : config, version, null, !published), 201);
    }

    /// <summary>Freezes the current settings as the next version. Must run inside a store write.</summary>
    private VersionRecord PublishInternal(ServiceStore.Session s, FunctionRecord record, FunctionConfig source, string description, DateTimeOffset now)
    {
        var fingerprint = ConfigFingerprint(source);
        if (record.NextVersion > 1)
        {
            var previous = s.Get<VersionRecord>("version", $"{record.Name}/{record.NextVersion - 1:D10}");
            if (previous is not null && ConfigFingerprint(previous.Config) == fingerprint && previous.Description == description) return previous;
        }
        var frozen = source.Clone();
        frozen.RevisionId = NewRevision();
        frozen.LastModified = now;
        frozen.ReadyAt = default;
        frozen.Creating = false;
        var version = new VersionRecord { Name = record.Name, Version = record.NextVersion.ToString(), Description = description, Config = frozen };
        if (description.Length > 0) frozen.Description = description;
        s.Put("version", $"{record.Name}/{record.NextVersion:D10}", version);
        record.NextVersion++;
        return version;
    }

    private Task GetFunction(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:GetFunction", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var r = c.Store().Read(s => Resolve(s, c.AccountId, c.Region, name, qualifier, false));
        var body = new JsonObject
        {
            ["Configuration"] = ConfigNode(c.AccountId, c.Region, name, r.Config, r.Version, qualifier, r.Version == "$LATEST"),
            ["Code"] = new JsonObject { ["RepositoryType"] = "S3" },
        };
        if (r.Function.Tags.Count > 0) body["Tags"] = new JsonObject(r.Function.Tags.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value)));
        if (r.Function.Reserved is { } reserved) body["Concurrency"] = new JsonObject { ["ReservedConcurrentExecutions"] = reserved };
        return Reply(c, body);
    }

    private Task GetFunctionConfiguration(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:GetFunctionConfiguration", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var r = c.Store().Read(s => Resolve(s, c.AccountId, c.Region, name, qualifier, false));
        return Reply(c, ConfigNode(c.AccountId, c.Region, name, r.Config, r.Version, qualifier, r.Version == "$LATEST"));
    }

    private Task ListFunctions(AwsContext c, Dictionary<string, string> args)
    {
        c.Authorize("lambda:ListFunctions", "*");
        var all = c.Http.Request.Query["FunctionVersion"].ToString() == "ALL";
        var max = MaxItems(c, 50, 50);
        var store = c.Store();
        var items = store.Read(s => s.List<FunctionRecord>("function").Select(f => (Key: f.Name + "/0", Name: f.Name, Config: f.Latest, Version: "$LATEST", IsLatest: true))
            .Concat(all ? s.List<VersionRecord>("version").Select(v => (Key: v.Name + "/" + long.Parse(v.Version).ToString("D10"), Name: v.Name, Config: v.Config, Version: v.Version, IsLatest: false)) : [])
            .OrderBy(x => x.Key, StringComparer.Ordinal).ToList());
        var (page, next) = Page(items, x => x.Key, Marker(c), max);
        var body = new JsonObject { ["Functions"] = new JsonArray(page.Select(x => (JsonNode)ConfigNode(c.AccountId, c.Region, x.Name, x.Config, x.Version, null, x.IsLatest)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    private Task ListVersionsByFunction(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:ListVersionsByFunction", FunctionArn(c.AccountId, c.Region, name));
        var max = MaxItems(c, 50, 50);
        var (fn, versions) = c.Store().Read(s => (s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name), s.List<VersionRecord>("version", name + "/")));
        var rows = new List<(string Key, FunctionConfig Config, string Version, bool Latest)> { ("0", fn.Latest, "$LATEST", true) };
        rows.AddRange(versions.Select(v => (long.Parse(v.Version).ToString("D10"), v.Config, v.Version, false)));
        var (page, next) = Page(rows, x => x.Key, Marker(c), max);
        var body = new JsonObject { ["Versions"] = new JsonArray(page.Select(x => (JsonNode)ConfigNode(c.AccountId, c.Region, name, x.Config, x.Version, null, x.Latest)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    private Task DeleteFunction(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:DeleteFunction", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var store = c.Store();
        if (qualifier is null)
        {
            store.Write(s =>
            {
                if (s.Get<FunctionRecord>("function", name) is null) throw FunctionMissing(c.AccountId, c.Region, name);
                s.Delete("function", name);
                foreach (var kind in new[] { "version", "alias", "provisioned", "eic" })
                    foreach (var id in s.Query("SELECT id FROM documents WHERE kind=$k AND (id=$n OR substr(id,1,length($n)+1)=$n || '/')", r => r.GetString(0), ("$k", kind), ("$n", name)))
                        s.Delete(kind, id);
                foreach (var id in s.Query("SELECT id FROM documents WHERE kind='policy' AND (id=$n OR substr(id,1,length($n)+1)=$n || ':')", r => r.GetString(0), ("$n", name))) s.Delete("policy", id);
                foreach (var m in s.List<EventSourceMapping>("esm").Where(m => m.Function == name)) s.Delete("esm", m.Uuid);
            });
            SetReserved(c.AccountId, c.Region, name, null);
            _exec.Retire(c.AccountId, c.Region, name, null);
            return NoContent(c);
        }
        if (!IsVersion(qualifier)) throw Invalid(qualifier == "$LATEST" ? "Deletion of $LATEST version is not allowed." : "Deleting by alias is not allowed. Delete an alias with DeleteAlias.");
        store.Write(s =>
        {
            var key = $"{name}/{long.Parse(qualifier):D10}";
            if (s.Get<VersionRecord>("version", key) is null) throw FunctionMissing(c.AccountId, c.Region, name, qualifier);
            if (s.List<AliasRecord>("alias", name + "/").Any(a => a.Version == qualifier || a.Weights.ContainsKey(qualifier)))
                throw Conflict($"Unable to delete non-$LATEST version {qualifier} of function {name}: an alias points to it.");
            s.Delete("version", key);
            s.Delete("policy", name + ":" + qualifier);
            s.Delete("provisioned", $"{name}/{qualifier}");
            s.Delete("eic", $"{name}/{qualifier}");
        });
        _exec.Retire(c.AccountId, c.Region, name, qualifier);
        return NoContent(c);
    }

    private async Task UpdateFunctionCode(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        var arn = FunctionArn(c.AccountId, c.Region, name);
        c.Authorize("lambda:UpdateFunctionCode", arn);
        var b = c.Json;
        if (b.Array("Architectures") is { } arches && (arches.Count != 1 || arches[0]!.GetValue<string>() != "x86_64")) throw AwsException.NotBuilt("lambda", "architecture other than x86_64");
        var dryRun = b.Flag("DryRun") == true;
        var (blob, size, sha) = await ReadCodeAsync(c, b);
        var now = c.Now;
        FunctionConfig? result = null;
        string version = "$LATEST";
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            if (Str(b, "RevisionId") is { } revision && revision != fn.Latest.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetFunction/GetAlias API to retrieve the latest Revision Id");
            if (dryRun) { result = fn.Latest; return; }
            fn.Latest.CodeBlob = blob;
            fn.Latest.CodeSize = size;
            fn.Latest.CodeSha256 = sha;
            fn.Latest.RevisionId = NewRevision();
            fn.Latest.LastModified = now;
            fn.Latest.ReadyAt = now + PendingFor;
            fn.Latest.Creating = false;
            result = fn.Latest;
            if (b.Flag("Publish") == true) { var v = PublishInternal(s, fn, fn.Latest, "", now); result = v.Config; version = v.Version; }
            s.Put("function", name, fn);
        });
        if (!dryRun) _exec.Retire(c.AccountId, c.Region, name, "$LATEST");
        await Reply(c, ConfigNode(c.AccountId, c.Region, name, result!, version, null, version == "$LATEST"));
    }

    private Task UpdateFunctionConfiguration(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:UpdateFunctionConfiguration", FunctionArn(c.AccountId, c.Region, name));
        var b = c.Json;
        var now = c.Now;
        FunctionConfig? result = null;
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            if (Str(b, "RevisionId") is { } revision && revision != fn.Latest.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetFunction/GetAlias API to retrieve the latest Revision Id");
            var updated = fn.Latest.Clone();
            ApplySettings(c, name, b, updated, false);
            updated.RevisionId = NewRevision();
            updated.LastModified = now;
            updated.ReadyAt = now + PendingFor;
            updated.Creating = false;
            fn.Latest = updated;
            s.Put("function", name, fn);
            result = updated;
        });
        _exec.Retire(c.AccountId, c.Region, name, "$LATEST");
        return Reply(c, ConfigNode(c.AccountId, c.Region, name, result!, "$LATEST", null, true));
    }

    private Task PublishVersion(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:PublishVersion", FunctionArn(c.AccountId, c.Region, name));
        var b = c.Json;
        VersionRecord? version = null;
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            if (Str(b, "RevisionId") is { } revision && revision != fn.Latest.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetFunction/GetAlias API to retrieve the latest Revision Id");
            if (Str(b, "CodeSha256") is { } sha && sha != fn.Latest.CodeSha256) throw Invalid("CodeSHA256 is different from current CodeSHA256 on $LATEST. Please try again with the CodeSHA256 in $LATEST.");
            version = PublishInternal(s, fn, fn.Latest, Str(b, "Description") ?? "", c.Now);
            s.Put("function", name, fn);
        });
        return Reply(c, ConfigNode(c.AccountId, c.Region, name, version!.Config, version.Version, null, false), 201);
    }

    // ================================================================ aliases

    private JsonObject AliasNode(AwsContext c, AliasRecord a)
    {
        var node = new JsonObject
        {
            ["AliasArn"] = FunctionArn(c.AccountId, c.Region, a.Function, a.Name), ["Name"] = a.Name, ["FunctionVersion"] = a.Version,
            ["Description"] = a.Description, ["RevisionId"] = a.RevisionId,
        };
        if (a.Weights.Count > 0) node["RoutingConfig"] = new JsonObject { ["AdditionalVersionWeights"] = new JsonObject(a.Weights.Select(w => KeyValuePair.Create(w.Key, (JsonNode?)w.Value))) };
        return node;
    }

    private static void ReadRouting(JsonObject b, AliasRecord alias)
    {
        if (!b.TryGetPropertyValue("RoutingConfig", out var routing)) return;
        alias.Weights.Clear();
        if (routing is not JsonObject r || r.Object("AdditionalVersionWeights") is not { } weights) return;
        if (weights.Count > 1) throw Invalid("Only one additional version can be given weight.");
        foreach (var (version, w) in weights)
        {
            var weight = w!.GetValue<double>();
            if (weight is < 0 or > 1) throw Invalid("Additional version weights must be between 0 and 1.");
            if (!IsVersion(version)) throw Invalid("The additional version of an alias must be a published version number.");
            if (version == alias.Version) throw Invalid("The additional version must differ from the version of the alias.");
            alias.Weights[version] = weight;
        }
    }

    private Task CreateAlias(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        var b = c.Json;
        var aliasName = Str(b, "Name") ?? throw Invalid("Name is required.");
        c.Authorize("lambda:CreateAlias", FunctionArn(c.AccountId, c.Region, name, aliasName));
        if (!AliasPattern().IsMatch(aliasName) || aliasName.Length > 128) throw Invalid($"1 validation error detected: Value '{aliasName}' at 'name' failed to satisfy constraint: Member must satisfy regular expression pattern: (?!^[0-9]+$)([a-zA-Z0-9-_]+)");
        var alias = new AliasRecord { Name = aliasName, Function = name, Version = Str(b, "FunctionVersion") ?? throw Invalid("FunctionVersion is required."), Description = Str(b, "Description") ?? "", RevisionId = NewRevision() };
        c.Store().Write(s =>
        {
            s.Get<FunctionRecord>("function", name).OrThrow(() => FunctionMissing(c.AccountId, c.Region, name));
            CheckAliasVersion(s, c, name, alias.Version);
            ReadRouting(b, alias);
            foreach (var extra in alias.Weights.Keys) CheckAliasVersion(s, c, name, extra);
            if (alias.Weights.Count > 0 && alias.Version == "$LATEST") throw Invalid("Weighted routing needs a published version as the main version.");
            if (s.Get<AliasRecord>("alias", $"{name}/{aliasName}") is not null) throw Conflict($"Alias already exists: {FunctionArn(c.AccountId, c.Region, name, aliasName)}");
            s.Put("alias", $"{name}/{aliasName}", alias);
        });
        return Reply(c, AliasNode(c, alias), 201);
    }

    private void CheckAliasVersion(ServiceStore.Session s, AwsContext c, string name, string version)
    {
        if (version == "$LATEST") return;
        if (!IsVersion(version) || s.Get<VersionRecord>("version", $"{name}/{long.Parse(version):D10}") is null)
            throw Missing($"Function not found: {FunctionArn(c.AccountId, c.Region, name, version)}");
    }

    private Task GetAlias(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:GetAlias", FunctionArn(c.AccountId, c.Region, name, args["alias"]));
        var alias = c.Store().Read(s => s.Get<AliasRecord>("alias", $"{name}/{args["alias"]}")) ?? throw Missing($"Cannot find alias arn: {FunctionArn(c.AccountId, c.Region, name, args["alias"])}");
        return Reply(c, AliasNode(c, alias));
    }

    private Task UpdateAlias(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:UpdateAlias", FunctionArn(c.AccountId, c.Region, name, args["alias"]));
        var b = c.Json;
        AliasRecord? updated = null;
        c.Store().Write(s =>
        {
            var alias = s.Get<AliasRecord>("alias", $"{name}/{args["alias"]}") ?? throw Missing($"Cannot find alias arn: {FunctionArn(c.AccountId, c.Region, name, args["alias"])}");
            if (Str(b, "RevisionId") is { } revision && revision != alias.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetFunction/GetAlias API to retrieve the latest Revision Id");
            if (Str(b, "FunctionVersion") is { } version) { CheckAliasVersion(s, c, name, version); alias.Version = version; }
            if (Str(b, "Description") is { } description) alias.Description = description;
            ReadRouting(b, alias);
            foreach (var extra in alias.Weights.Keys) CheckAliasVersion(s, c, name, extra);
            if (alias.Weights.Count > 0 && alias.Version == "$LATEST") throw Invalid("Weighted routing needs a published version as the main version.");
            alias.RevisionId = NewRevision();
            s.Put("alias", $"{name}/{args["alias"]}", alias);
            updated = alias;
        });
        return Reply(c, AliasNode(c, updated!));
    }

    private Task DeleteAlias(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:DeleteAlias", FunctionArn(c.AccountId, c.Region, name, args["alias"]));
        c.Store().Write(s =>
        {
            if (!s.Delete("alias", $"{name}/{args["alias"]}")) throw Missing($"Cannot find alias arn: {FunctionArn(c.AccountId, c.Region, name, args["alias"])}");
            s.Delete("policy", name + ":" + args["alias"]);
            s.Delete("provisioned", $"{name}/{args["alias"]}");
            s.Delete("eic", $"{name}/{args["alias"]}");
        });
        _exec.Retire(c.AccountId, c.Region, name, null);
        return NoContent(c);
    }

    private Task ListAliases(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:ListAliases", FunctionArn(c.AccountId, c.Region, name));
        var version = c.Http.Request.Query["FunctionVersion"].ToString();
        var all = c.Store().Read(s =>
        {
            if (s.Get<FunctionRecord>("function", name) is null) throw FunctionMissing(c.AccountId, c.Region, name);
            return s.List<AliasRecord>("alias", name + "/");
        });
        var (page, next) = Page(all.Where(a => version.Length == 0 || a.Version == version).OrderBy(a => a.Name, StringComparer.Ordinal), a => a.Name, Marker(c), MaxItems(c, 50, 10000));
        var body = new JsonObject { ["Aliases"] = new JsonArray(page.Select(a => (JsonNode)AliasNode(c, a)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    // ================================================================ permissions

    private static string PolicyId(string name, string? qualifier) => string.IsNullOrEmpty(qualifier) ? name : name + ":" + qualifier;

    private static string PolicyDocument(FunctionPolicy policy) => new JsonObject
    {
        ["Version"] = "2012-10-17", ["Id"] = "default",
        ["Statement"] = new JsonArray(policy.Statements.Select(s => JsonNode.Parse(s.Document)!).ToArray()),
    }.ToJsonString(Wire.Options);

    private Task AddPermission(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        var arn = FunctionArn(c.AccountId, c.Region, name, qualifier);
        c.Authorize("lambda:AddPermission", arn);
        var b = c.Json;
        var sid = Str(b, "StatementId") ?? throw Invalid("StatementId is required.");
        var action = Str(b, "Action") ?? throw Invalid("Action is required.");
        var principal = Str(b, "Principal") ?? throw Invalid("Principal is required.");
        if (!Regex.IsMatch(sid, @"^[a-zA-Z0-9-_]+$") || sid.Length > 100) throw Invalid($"1 validation error detected: Value '{sid}' at 'statementId' failed to satisfy constraint: Member must satisfy regular expression pattern: ([a-zA-Z0-9-_]+)");
        if (!Regex.IsMatch(action, @"^lambda:[*]|lambda:[a-zA-Z]+|[*]$")) throw Invalid($"1 validation error detected: Value '{action}' at 'action' failed to satisfy constraint: Member must satisfy regular expression pattern: (lambda:[*]|lambda:[a-zA-Z]+|[*])");
        if (Str(b, "EventSourceToken") is not null) throw AwsException.NotBuilt("lambda", "EventSourceToken");
        if (Str(b, "FunctionUrlAuthType") is not null) throw AwsException.NotBuilt("lambda", "function URLs");
        JsonNode principalNode;
        if (principal == "*") principalNode = "*";
        else if (Regex.IsMatch(principal, @"^\d{12}$")) principalNode = new JsonObject { ["AWS"] = $"arn:aws:iam::{principal}:root" };
        else if (principal.StartsWith("arn:", StringComparison.Ordinal)) principalNode = new JsonObject { ["AWS"] = principal };
        else if (principal.EndsWith(".amazonaws.com", StringComparison.Ordinal)) principalNode = new JsonObject { ["Service"] = principal };
        else throw Invalid($"The provided principal was invalid. Please check the principal and try again.");
        var statement = new JsonObject { ["Sid"] = sid, ["Effect"] = "Allow", ["Principal"] = principalNode, ["Action"] = action, ["Resource"] = arn };
        var condition = new JsonObject();
        if (Str(b, "SourceArn") is { } sourceArn) condition["ArnLike"] = new JsonObject { ["AWS:SourceArn"] = sourceArn };
        var equals = new JsonObject();
        if (Str(b, "SourceAccount") is { } sourceAccount) equals["AWS:SourceAccount"] = sourceAccount;
        if (Str(b, "PrincipalOrgID") is { } org) equals["aws:PrincipalOrgID"] = org;
        if (equals.Count > 0) condition["StringEquals"] = equals;
        if (condition.Count > 0) statement["Condition"] = condition;
        var text = statement.ToJsonString(Wire.Options);
        c.Store().Write(s =>
        {
            s.Get<FunctionRecord>("function", name).OrThrow(() => FunctionMissing(c.AccountId, c.Region, name));
            if (qualifier is not null) _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            var policy = s.Get<FunctionPolicy>("policy", PolicyId(name, qualifier)) ?? new FunctionPolicy();
            if (Str(b, "RevisionId") is { } revision && policy.RevisionId.Length > 0 && revision != policy.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetPolicy API to retrieve the latest Revision Id");
            if (policy.Statements.Any(x => x.Sid == sid)) throw Conflict($"The statement id ({sid}) provided already exists. Please provide a new statement id, or remove the existing statement.");
            policy.Statements.Add(new PolicyStatement { Sid = sid, Document = text });
            policy.RevisionId = NewRevision();
            s.Put("policy", PolicyId(name, qualifier), policy);
        });
        return Reply(c, new JsonObject { ["Statement"] = text }, 201);
    }

    private Task GetPolicy(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:GetPolicy", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var policy = c.Store().Read(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            return s.Get<FunctionPolicy>("policy", PolicyId(name, qualifier));
        });
        if (policy is null || policy.Statements.Count == 0) throw Missing("The resource you requested does not exist.");
        return Reply(c, new JsonObject { ["Policy"] = PolicyDocument(policy), ["RevisionId"] = policy.RevisionId });
    }

    private Task RemovePermission(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:RemovePermission", FunctionArn(c.AccountId, c.Region, name, qualifier));
        c.Store().Write(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            var policy = s.Get<FunctionPolicy>("policy", PolicyId(name, qualifier)) ?? throw Missing("No policy is associated with the given resource.");
            if (c.Http.Request.Query["RevisionId"].ToString() is { Length: > 0 } revision && revision != policy.RevisionId)
                throw Precondition("The Revision Id provided does not match the latest Revision Id. Call the GetPolicy API to retrieve the latest Revision Id");
            if (policy.Statements.RemoveAll(x => x.Sid == args["sid"]) == 0) throw Missing($"No statement with the id {args["sid"]} was found.");
            policy.RevisionId = NewRevision();
            if (policy.Statements.Count == 0) s.Delete("policy", PolicyId(name, qualifier)); else s.Put("policy", PolicyId(name, qualifier), policy);
        });
        return NoContent(c);
    }

    // ================================================================ concurrency

    private readonly Dictionary<string, Dictionary<string, int>> _reserved = new(StringComparer.Ordinal);

    private int ReservedSum(string account, string region, string? except = null)
    {
        var key = account + "/" + region;
        lock (_reserved)
        {
            if (!_reserved.TryGetValue(key, out var map))
            {
                map = StoreOf(account, region).Read(s => s.List<FunctionRecord>("function")).Where(f => f.Reserved.HasValue).ToDictionary(f => f.Name, f => f.Reserved!.Value);
                _reserved[key] = map;
            }
            return map.Where(p => p.Key != except).Sum(p => p.Value);
        }
    }

    private void SetReserved(string account, string region, string name, int? value)
    {
        _ = ReservedSum(account, region);
        lock (_reserved)
        {
            var map = _reserved[account + "/" + region];
            if (value is { } v) map[name] = v; else map.Remove(name);
        }
    }

    private Task PutConcurrency(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:PutFunctionConcurrency", FunctionArn(c.AccountId, c.Region, name));
        var value = Int(c.Json, "ReservedConcurrentExecutions") ?? throw Invalid("ReservedConcurrentExecutions is required.");
        if (value < 0) throw Invalid($"1 validation error detected: Value '{value}' at 'reservedConcurrentExecutions' failed to satisfy constraint: Member must have value greater than or equal to 0");
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            if (ReservedSum(c.AccountId, c.Region, name) + value > AccountConcurrency - MinimumUnreserved)
                throw Invalid($"Specified ReservedConcurrentExecutions for function decreases account's UnreservedConcurrentExecution below its minimum value of [{MinimumUnreserved}].");
            fn.Reserved = value;
            s.Put("function", name, fn);
        });
        SetReserved(c.AccountId, c.Region, name, value);
        return Reply(c, new JsonObject { ["ReservedConcurrentExecutions"] = value });
    }

    private Task GetConcurrency(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:GetFunctionConcurrency", FunctionArn(c.AccountId, c.Region, name));
        var fn = c.Store().Read(s => s.Get<FunctionRecord>("function", name)) ?? throw FunctionMissing(c.AccountId, c.Region, name);
        return Reply(c, fn.Reserved is { } r ? new JsonObject { ["ReservedConcurrentExecutions"] = r } : new JsonObject());
    }

    private Task DeleteConcurrency(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:DeleteFunctionConcurrency", FunctionArn(c.AccountId, c.Region, name));
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            fn.Reserved = null;
            s.Put("function", name, fn);
        });
        SetReserved(c.AccountId, c.Region, name, null);
        return NoContent(c);
    }

    // ---------------------------------------------------------------- provisioned concurrency

    private string ResolvePoolVersion(ServiceStore.Session s, string account, string region, string name, string qualifier) =>
        Resolve(s, account, region, name, qualifier, false).Version;

    private JsonObject ProvisionedNode(AwsContext c, ProvisionedRecord p, string poolKey)
    {
        var (allocated, available) = _exec.WarmCounts(poolKey);
        var ready = Now >= p.ReadyAt && allocated >= p.Requested;
        return new JsonObject
        {
            ["RequestedProvisionedConcurrentExecutions"] = p.Requested, ["AvailableProvisionedConcurrentExecutions"] = available,
            ["AllocatedProvisionedConcurrentExecutions"] = allocated, ["Status"] = ready ? "READY" : "IN_PROGRESS", ["LastModified"] = Stamp(p.Modified),
            ["FunctionArn"] = FunctionArn(c.AccountId, c.Region, p.Function, p.Qualifier),
        };
    }

    private Task PutProvisioned(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        if (qualifier is null or "$LATEST") throw Invalid("Provisioned Concurrency Configs cannot be applied to $LATEST or an unqualified function.");
        c.Authorize("lambda:PutProvisionedConcurrencyConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var wanted = Int(c.Json, "ProvisionedConcurrentExecutions") ?? throw Invalid("ProvisionedConcurrentExecutions is required.");
        if (wanted < 1) throw Invalid($"1 validation error detected: Value '{wanted}' at 'provisionedConcurrentExecutions' failed to satisfy constraint: Member must have value greater than or equal to 1");
        var record = new ProvisionedRecord { Function = name, Qualifier = qualifier, Requested = wanted, Modified = c.Now, ReadyAt = c.Now };
        string key = "";
        c.Store().Write(s =>
        {
            var r = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            if (r.Function.Reserved is { } reserved && wanted > reserved) throw Invalid($"Specified ProvisionedConcurrentExecutions for function is greater than account's unreserved concurrency [{reserved}].");
            var others = s.List<ProvisionedRecord>("provisioned").Where(p => !(p.Function == name && p.Qualifier == qualifier)).Sum(p => p.Requested);
            if (others + wanted > AccountConcurrency - MinimumUnreserved) throw Invalid($"Specified ProvisionedConcurrentExecutions for function is greater than account's unreserved concurrency [{AccountConcurrency - MinimumUnreserved}].");
            s.Put("provisioned", $"{name}/{qualifier}", record);
            key = PoolKey(c.AccountId, c.Region, name, r.Version, r.Config);
        });
        var node = ProvisionedNode(c, record, key);
        node["Status"] = "IN_PROGRESS";
        return Reply(c, node, 202);
    }

    private Task GetProvisioned(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        if (qualifier is null) throw Invalid("Qualifier is required.");
        c.Authorize("lambda:GetProvisionedConcurrencyConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var (record, key) = c.Store().Read(s =>
        {
            var r = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            var p = s.Get<ProvisionedRecord>("provisioned", $"{name}/{qualifier}")
                ?? throw new AwsException("ProvisionedConcurrencyConfigNotFoundException", $"No Provisioned Concurrency Config found for this function", 404);
            return (p, PoolKey(c.AccountId, c.Region, name, r.Version, r.Config));
        });
        return Reply(c, ProvisionedNode(c, record, key));
    }

    private Task DeleteProvisioned(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        if (qualifier is null) throw Invalid("Qualifier is required.");
        c.Authorize("lambda:DeleteProvisionedConcurrencyConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        c.Store().Write(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            if (!s.Delete("provisioned", $"{name}/{qualifier}")) throw new AwsException("ProvisionedConcurrencyConfigNotFoundException", "No Provisioned Concurrency Config found for this function", 404);
        });
        return NoContent(c);
    }

    // ================================================================ asynchronous settings

    private JsonObject EicNode(AwsContext c, EventInvokeConfig e)
    {
        var node = new JsonObject
        {
            ["LastModified"] = Wire.Epoch(e.LastModified),
            ["FunctionArn"] = FunctionArn(c.AccountId, c.Region, e.Function, e.Qualifier == "$LATEST" ? null : e.Qualifier),
        };
        if (e.MaximumRetryAttempts is { } r) node["MaximumRetryAttempts"] = r;
        if (e.MaximumEventAgeInSeconds is { } a) node["MaximumEventAgeInSeconds"] = a;
        var destinations = new JsonObject();
        if (e.OnSuccess is { } ok) destinations["OnSuccess"] = new JsonObject { ["Destination"] = ok };
        if (e.OnFailure is { } fail) destinations["OnFailure"] = new JsonObject { ["Destination"] = fail };
        if (destinations.Count > 0) node["DestinationConfig"] = destinations;
        return node;
    }

    private static string? Destination(JsonObject b, string which)
    {
        if (b.Object("DestinationConfig") is not { } config || config.Object(which) is not { } d) return null;
        var arn = d.Text("Destination");
        if (arn is null) return null;
        if (!Regex.IsMatch(arn, @"^arn:aws:(sqs|sns|lambda|events):[a-z0-9-]+:\d{12}:.+$")) throw Invalid($"The destination ARN {arn} is not supported.");
        return arn;
    }

    private Task PutEventInvokeConfig(AwsContext c, Dictionary<string, string> args, bool replace)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize(replace ? "lambda:PutFunctionEventInvokeConfig" : "lambda:UpdateFunctionEventInvokeConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var b = c.Json;
        var retries = Int(b, "MaximumRetryAttempts");
        var age = Int(b, "MaximumEventAgeInSeconds");
        if (retries is < 0 or > 2) throw Invalid($"1 validation error detected: Value '{retries}' at 'maximumRetryAttempts' failed to satisfy constraint: Member must have value less than or equal to 2");
        if (age is < 60 or > 21600) throw Invalid($"1 validation error detected: Value '{age}' at 'maximumEventAgeInSeconds' failed to satisfy constraint: Member must have value between 60 and 21600");
        var id = $"{name}/{qualifier ?? "$LATEST"}";
        EventInvokeConfig? result = null;
        c.Store().Write(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            var existing = replace ? null : s.Get<EventInvokeConfig>("eic", id);
            var e = existing ?? new EventInvokeConfig { Function = name, Qualifier = qualifier ?? "$LATEST" };
            if (replace || b.ContainsKey("MaximumRetryAttempts")) e.MaximumRetryAttempts = retries;
            if (replace || b.ContainsKey("MaximumEventAgeInSeconds")) e.MaximumEventAgeInSeconds = age;
            if (replace || b.Object("DestinationConfig")?.ContainsKey("OnSuccess") == true) e.OnSuccess = Destination(b, "OnSuccess");
            if (replace || b.Object("DestinationConfig")?.ContainsKey("OnFailure") == true) e.OnFailure = Destination(b, "OnFailure");
            e.LastModified = c.Now;
            s.Put("eic", id, e);
            result = e;
        });
        return Reply(c, EicNode(c, result!));
    }

    private Task GetEventInvokeConfig(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:GetFunctionEventInvokeConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var e = c.Store().Read(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            return s.Get<EventInvokeConfig>("eic", $"{name}/{qualifier ?? "$LATEST"}");
        }) ?? throw Missing($"The function {FunctionArn(c.AccountId, c.Region, name, qualifier)} doesn't have an EventInvokeConfig");
        return Reply(c, EicNode(c, e));
    }

    private Task DeleteEventInvokeConfig(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        c.Authorize("lambda:DeleteFunctionEventInvokeConfig", FunctionArn(c.AccountId, c.Region, name, qualifier));
        c.Store().Write(s =>
        {
            _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
            if (!s.Delete("eic", $"{name}/{qualifier ?? "$LATEST"}")) throw Missing($"The function {FunctionArn(c.AccountId, c.Region, name, qualifier)} doesn't have an EventInvokeConfig");
        });
        return NoContent(c);
    }

    private Task ListEventInvokeConfigs(AwsContext c, Dictionary<string, string> args)
    {
        var (name, _) = ParseFunction(c, args["name"]);
        c.Authorize("lambda:ListFunctionEventInvokeConfigs", FunctionArn(c.AccountId, c.Region, name));
        var all = c.Store().Read(s =>
        {
            if (s.Get<FunctionRecord>("function", name) is null) throw FunctionMissing(c.AccountId, c.Region, name);
            return s.List<EventInvokeConfig>("eic", name + "/");
        });
        var (page, next) = Page(all.OrderBy(e => e.Qualifier, StringComparer.Ordinal), e => e.Qualifier, Marker(c), MaxItems(c, 50, 50));
        var body = new JsonObject { ["FunctionEventInvokeConfigs"] = new JsonArray(page.Select(e => (JsonNode)EicNode(c, e)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    // ================================================================ tags and account

    private string TagTarget(AwsContext c, string arn)
    {
        var parts = arn.Split(':');
        if (parts.Length != 7 || parts[2] != "lambda" || parts[5] != "function" || parts[3] != c.Region || parts[4] != c.AccountId)
            throw Invalid($"1 validation error detected: Value '{arn}' at 'resource' failed to satisfy constraint: Member must satisfy regular expression pattern: arn:(aws[a-zA-Z-]*)?:lambda:[a-z]{{2}}((-gov)|(-iso(b?)))?-[a-z]+-\\d{{1}}:\\d{{12}}:(function:[a-zA-Z0-9-_]+(:(\\$LATEST|[a-zA-Z0-9-_]+))?|layer:[a-zA-Z0-9-_]+|code-signing-config:csc-[a-z0-9]{{17}}|event-source-mapping:[a-zA-Z0-9-]+)");
        return parts[6];
    }

    private Task TagResource(AwsContext c, Dictionary<string, string> args)
    {
        var name = TagTarget(c, args["arn"]);
        c.Authorize("lambda:TagResource", args["arn"]);
        var tags = c.Json.Object("Tags") ?? throw Invalid("Tags is required.");
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            foreach (var (k, v) in tags) fn.Tags[k] = v?.GetValue<string>() ?? "";
            if (fn.Tags.Count > 50) throw Invalid("A resource may carry at most 50 tags.");
            s.Put("function", name, fn);
        });
        return NoContent(c, 204);
    }

    private Task UntagResource(AwsContext c, Dictionary<string, string> args)
    {
        var name = TagTarget(c, args["arn"]);
        c.Authorize("lambda:UntagResource", args["arn"]);
        var keys = c.Http.Request.Query["tagKeys"].ToList();
        c.Store().Write(s =>
        {
            var fn = s.Get<FunctionRecord>("function", name) ?? throw FunctionMissing(c.AccountId, c.Region, name);
            foreach (var k in keys) fn.Tags.Remove(k!);
            s.Put("function", name, fn);
        });
        return NoContent(c);
    }

    private Task ListTags(AwsContext c, Dictionary<string, string> args)
    {
        var name = TagTarget(c, args["arn"]);
        c.Authorize("lambda:ListTags", args["arn"]);
        var fn = c.Store().Read(s => s.Get<FunctionRecord>("function", name)) ?? throw FunctionMissing(c.AccountId, c.Region, name);
        return Reply(c, new JsonObject { ["Tags"] = new JsonObject(fn.Tags.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value))) });
    }

    private Task GetAccountSettings(AwsContext c, Dictionary<string, string> args)
    {
        c.Authorize("lambda:GetAccountSettings", "*");
        var (count, size) = c.Store().Read(s =>
        {
            var functions = s.List<FunctionRecord>("function");
            var versions = s.List<VersionRecord>("version");
            var layers = s.List<LayerVersionRecord>("layerversion");
            return (functions.Count, functions.Sum(f => f.Latest.CodeSize) + versions.Sum(v => v.Config.CodeSize) + layers.Sum(l => l.CodeSize));
        });
        return Reply(c, new JsonObject
        {
            ["AccountLimit"] = new JsonObject
            {
                ["TotalCodeSize"] = 80_530_636_800, ["CodeSizeUnzipped"] = ZipExtractor.MaxUnzipped, ["CodeSizeZipped"] = MaxZipBytes,
                ["ConcurrentExecutions"] = AccountConcurrency, ["UnreservedConcurrentExecutions"] = AccountConcurrency - ReservedSum(c.AccountId, c.Region),
            },
            ["AccountUsage"] = new JsonObject { ["TotalCodeSize"] = size, ["FunctionCount"] = count },
        });
    }
}

internal static class LambdaExtensions
{
    /// <summary>Throws the given error when the value is missing.</summary>
    public static T OrThrow<T>(this T? value, Func<Exception> error) where T : class => value ?? throw error();
}
