using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Providers;

public sealed class LambdaFunctionProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::Function";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("FunctionName", false, true), P("Role", true), P("Handler"), P("Runtime"), P("Code", true), P("Description"), P("Timeout"), P("MemorySize"),
        P("Environment"), P("Layers"), P("Architectures", false, true), P("Tags"), P("PackageType", false, true));

    private static readonly string[] Configuration = ["Role", "Handler", "Runtime", "Description", "Timeout", "MemorySize", "Environment", "Layers"];

    /// <summary>Inline code is source text; the Lambda API takes a zip, so the text becomes the one file of an archive.</summary>
    internal static string ZipFile(string source, string runtime)
    {
        var file = runtime.StartsWith("python", StringComparison.Ordinal) ? "index.py" : runtime.StartsWith("nodejs", StringComparison.Ordinal) ? "index.js" : runtime.StartsWith("ruby", StringComparison.Ordinal) ? "index.rb" : "index.txt";
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry(file);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(source);
        }
        return Convert.ToBase64String(memory.ToArray());
    }

    private static JsonObject Code(ProviderContext c)
    {
        var code = c.Object("Code") ?? throw new AwsException("ValidationError", "Code is required.");
        if (code["ZipFile"] is { } source) return new JsonObject { ["ZipFile"] = ZipFile(Template.Evaluator.Text(source), c.Text("Runtime") ?? "") };
        return Copy(code, "S3Bucket", "S3Key", "S3ObjectVersion", "ImageUri");
    }

    private static JsonObject Settings(ProviderContext c)
    {
        var s = Copy(c.Properties, Configuration);
        foreach (var n in new[] { "Timeout", "MemorySize" }) if (s[n] is { } v) s[n] = long.Parse(Template.Evaluator.Text(v));
        return s;
    }

    private static ProviderResult Result(string name, JsonObject configuration) => new() { Physical = name, Attributes = { ["Arn"] = configuration.Text("FunctionArn") ?? "" } };

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("FunctionName") ?? c.NameHint;
        var body = Settings(c);
        body["FunctionName"] = name;
        body["Code"] = Code(c);
        if (c.Array("Architectures") is { } arch) body["Architectures"] = arch.DeepClone();
        if (c.Text("PackageType") is { } package) body["PackageType"] = package;
        if (c.Array("Tags") is { } tags) body["Tags"] = TagMap(tags);
        var created = (await c.Rest("lambda", "POST", "/2015-03-31/functions", body));
        return Result(name, ParseObject(created.Text));
    }

    internal static JsonObject ParseObject(string text) => text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? new JsonObject();

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        var configuration = ParseObject((await c.Rest("lambda", "PUT", $"/2015-03-31/functions/{physical}/configuration", Settings(c))).Text);
        if (!Same(previous["Code"], c.Properties["Code"]))
            configuration = ParseObject((await c.Rest("lambda", "PUT", $"/2015-03-31/functions/{physical}/code", Code(c))).Text);
        return Result(physical, configuration);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2015-03-31/functions/{physical}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result(physical, ParseObject((await c.Rest("lambda", "GET", $"/2015-03-31/functions/{physical}/configuration")).Text)));

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var configuration = await Absent(async () => ParseObject((await c.Rest("lambda", "GET", $"/2015-03-31/functions/{physical}/configuration")).Text));
        if (configuration is null) return null;
        var actual = new JsonObject { ["Role"] = configuration["Role"]?.DeepClone() };
        foreach (var n in new[] { "Handler", "Runtime", "Description", "Timeout", "MemorySize" }) if (properties[n] is not null) actual[n] = configuration[n]?.DeepClone();
        return actual;
    }
}

public sealed class LambdaPermissionProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::Permission";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("FunctionName", true, true), P("Action", true, true), P("Principal", true, true), P("SourceArn", false, true), P("SourceAccount", false, true), P("EventSourceToken", false, true));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = new JsonObject { ["StatementId"] = c.NameHint, ["Action"] = c.Text("Action"), ["Principal"] = c.Text("Principal") };
        foreach (var n in new[] { "SourceArn", "SourceAccount", "EventSourceToken" }) if (c.Text(n) is { } v) body[n] = v;
        await c.Rest("lambda", "POST", $"/2015-03-31/functions/{c.Text("FunctionName")}/policy", body);
        return new ProviderResult { Physical = c.NameHint };
    }

    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => Task.FromResult(new ProviderResult { Physical = physical });

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/policy/{physical}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var policy = await Absent(() => c.Rest("lambda", "GET", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/policy"));
        return policy is not null && policy.Text.Contains(physical, StringComparison.Ordinal) ? new ProviderResult { Physical = physical } : null;
    }
}

public sealed class LambdaEventSourceMappingProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::EventSourceMapping";
    public override IReadOnlyCollection<string> Attributes => ["Id"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("FunctionName", true), P("EventSourceArn", false, true), P("BatchSize"), P("Enabled"), P("MaximumBatchingWindowInSeconds"), P("StartingPosition", false, true));

    private static JsonObject Body(ProviderContext c)
    {
        var body = new JsonObject { ["FunctionName"] = c.Text("FunctionName") };
        if (c.Number("BatchSize") is { } batch) body["BatchSize"] = batch;
        if (c.Flag("Enabled") is { } enabled) body["Enabled"] = enabled;
        if (c.Number("MaximumBatchingWindowInSeconds") is { } window) body["MaximumBatchingWindowInSeconds"] = window;
        return body;
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = Body(c);
        body["EventSourceArn"] = c.Text("EventSourceArn");
        if (c.Text("StartingPosition") is { } start) body["StartingPosition"] = start;
        var id = ParseObject(await c.Rest("lambda", "POST", "/2015-03-31/event-source-mappings", body)).Text("UUID")!;
        return new ProviderResult { Physical = id, Attributes = { ["Id"] = id } };
    }

    private static JsonObject ParseObject(InProcessCaller.RestResponse r) => LambdaFunctionProvider.ParseObject(r.Text);

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await c.Rest("lambda", "PUT", $"/2015-03-31/event-source-mappings/{physical}", Body(c));
        return new ProviderResult { Physical = physical, Attributes = { ["Id"] = physical } };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2015-03-31/event-source-mappings/{physical}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Rest("lambda", "GET", $"/2015-03-31/event-source-mappings/{physical}"); return new ProviderResult { Physical = physical, Attributes = { ["Id"] = physical } }; });
}

public sealed class LambdaVersionProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::Version";
    public override IReadOnlyCollection<string> Attributes => ["Version", "FunctionArn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("FunctionName", true, true), P("Description", false, true), P("CodeSha256", false, true));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = new JsonObject();
        if (c.Text("Description") is { } d) body["Description"] = d;
        var version = LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "POST", $"/2015-03-31/functions/{c.Text("FunctionName")}/versions", body)).Text);
        var arn = version.Text("FunctionArn") ?? "";
        return new ProviderResult { Physical = arn, Attributes = { ["Version"] = version.Text("Version") ?? "", ["FunctionArn"] = arn } };
    }

    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => Task.FromResult(new ProviderResult { Physical = physical });

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/versions/{physical[(physical.LastIndexOf(':') + 1)..]}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Rest("lambda", "GET", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/configuration", null, [new("Qualifier", physical[(physical.LastIndexOf(':') + 1)..])]); return new ProviderResult { Physical = physical, Attributes = { ["Version"] = physical[(physical.LastIndexOf(':') + 1)..], ["FunctionArn"] = physical } }; });
}

public sealed class LambdaAliasProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::Alias";
    public override IReadOnlyCollection<string> Attributes => ["AliasArn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("FunctionName", true, true), P("FunctionVersion", true), P("Name", true, true), P("Description"));

    private static ProviderResult Result(JsonObject alias) => new() { Physical = alias.Text("AliasArn") ?? "", Attributes = { ["AliasArn"] = alias.Text("AliasArn") ?? "" } };

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = new JsonObject { ["Name"] = c.Text("Name"), ["FunctionVersion"] = c.Text("FunctionVersion") };
        if (c.Text("Description") is { } d) body["Description"] = d;
        return Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "POST", $"/2015-03-31/functions/{c.Text("FunctionName")}/aliases", body)).Text));
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        var body = new JsonObject { ["FunctionVersion"] = c.Text("FunctionVersion") };
        if (c.Text("Description") is { } d) body["Description"] = d;
        return Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "PUT", $"/2015-03-31/functions/{c.Text("FunctionName")}/aliases/{c.Text("Name")}", body)).Text));
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/aliases/{Template.Evaluator.Text(properties["Name"])}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "GET", $"/2015-03-31/functions/{Template.Evaluator.Text(properties["FunctionName"])}/aliases/{Template.Evaluator.Text(properties["Name"])}")).Text)));
}

public sealed class LambdaLayerVersionProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::LayerVersion";
    public override IReadOnlyCollection<string> Attributes => [];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("LayerName", false, true), P("Content", true, true), P("CompatibleRuntimes", false, true), P("Description", false, true), P("LicenseInfo", false, true));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("LayerName") ?? c.NameHint;
        var body = Copy(c.Properties, "CompatibleRuntimes", "Description", "LicenseInfo");
        body["Content"] = Copy(c.Object("Content")!, "S3Bucket", "S3Key", "S3ObjectVersion");
        var layer = LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "POST", $"/2018-10-31/layers/{name}/versions", body)).Text);
        return new ProviderResult { Physical = layer.Text("LayerVersionArn") ?? "" };
    }

    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => Task.FromResult(new ProviderResult { Physical = physical });

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var parts = physical.Split(':');
        if (parts.Length < 8) return;
        try { await c.Rest("lambda", "DELETE", $"/2018-10-31/layers/{parts[6]}/versions/{parts[7]}"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var parts = physical.Split(':');
        if (parts.Length < 8) return null;
        return await Absent(async () => { await c.Rest("lambda", "GET", $"/2018-10-31/layers/{parts[6]}/versions/{parts[7]}"); return new ProviderResult { Physical = physical }; });
    }
}

public sealed class LambdaUrlProvider : ResourceProvider
{
    public override string Type => "AWS::Lambda::Url";
    public override IReadOnlyCollection<string> Attributes => ["FunctionArn", "FunctionUrl"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("TargetFunctionArn", true, true), P("AuthType", true), P("Qualifier", false, true), P("InvokeMode"), P("Cors"));

    private static string Function(ProviderContext c) => c.Text("TargetFunctionArn")!;
    private static ProviderResult Result(JsonObject url) => new() { Physical = url.Text("FunctionArn") ?? "", Attributes = { ["FunctionArn"] = url.Text("FunctionArn") ?? "", ["FunctionUrl"] = url.Text("FunctionUrl") ?? "" } };
    private static JsonObject Body(ProviderContext c) => Copy(c.Properties, "AuthType", "InvokeMode", "Cors");

    public override async Task<ProviderResult> CreateAsync(ProviderContext c) =>
        Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "POST", $"/2021-10-31/functions/{Function(c)}/url", Body(c), c.Text("Qualifier") is { } q ? [new("Qualifier", q)] : null)).Text));

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) =>
        Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "PUT", $"/2021-10-31/functions/{Function(c)}/url", Body(c), c.Text("Qualifier") is { } q ? [new("Qualifier", q)] : null)).Text));

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("lambda", "DELETE", $"/2021-10-31/functions/{Template.Evaluator.Text(properties["TargetFunctionArn"])}/url"); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result(LambdaFunctionProvider.ParseObject((await c.Rest("lambda", "GET", $"/2021-10-31/functions/{Template.Evaluator.Text(properties["TargetFunctionArn"])}/url")).Text)));
}

public sealed class KmsKeyProvider : ResourceProvider
{
    public override string Type => "AWS::KMS::Key";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "KeyId"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("KeyPolicy"), P("Description"), P("Enabled"), P("EnableKeyRotation"), P("KeySpec", false, true), P("KeyUsage", false, true), P("PendingWindowInDays"), P("Tags"));

    private static ProviderResult Result(JsonObject metadata) => new() { Physical = metadata.Text("KeyId") ?? "", Attributes = { ["Arn"] = metadata.Text("Arn") ?? "", ["KeyId"] = metadata.Text("KeyId") ?? "" } };

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = new JsonObject();
        if (c.Text("Description") is { } d) body["Description"] = d;
        if (c.Text("KeySpec") is { } spec) body["KeySpec"] = spec;
        if (c.Text("KeyUsage") is { } usage) body["KeyUsage"] = usage;
        if (c.Properties["KeyPolicy"] is { } policy) body["Policy"] = Document(policy);
        if (c.Array("Tags") is { } tags) body["Tags"] = TagList(tags, "TagKey", "TagValue");
        var created = (await c.Json("kms", "CreateKey", body)).Object("KeyMetadata") ?? new JsonObject();
        var id = created.Text("KeyId")!;
        if (c.Flag("EnableKeyRotation") == true) await c.Json("kms", "EnableKeyRotation", new JsonObject { ["KeyId"] = id });
        if (c.Flag("Enabled") == false) await c.Json("kms", "DisableKey", new JsonObject { ["KeyId"] = id });
        return Result(created);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        if (!Same(previous["Description"], c.Properties["Description"])) await c.Json("kms", "UpdateKeyDescription", new JsonObject { ["KeyId"] = physical, ["Description"] = c.Text("Description") ?? "" });
        if (!Same(previous["KeyPolicy"], c.Properties["KeyPolicy"]) && c.Properties["KeyPolicy"] is { } policy) await c.Json("kms", "PutKeyPolicy", new JsonObject { ["KeyId"] = physical, ["PolicyName"] = "default", ["Policy"] = Document(policy) });
        if (!Same(previous["EnableKeyRotation"], c.Properties["EnableKeyRotation"]))
            await c.Json("kms", c.Flag("EnableKeyRotation") == true ? "EnableKeyRotation" : "DisableKeyRotation", new JsonObject { ["KeyId"] = physical });
        if (!Same(previous["Enabled"], c.Properties["Enabled"])) await c.Json("kms", c.Flag("Enabled") == false ? "DisableKey" : "EnableKey", new JsonObject { ["KeyId"] = physical });
        return Result((await c.Json("kms", "DescribeKey", new JsonObject { ["KeyId"] = physical })).Object("KeyMetadata") ?? new JsonObject());
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("kms", "ScheduleKeyDeletion", new JsonObject { ["KeyId"] = physical, ["PendingWindowInDays"] = Math.Clamp(properties.Number("PendingWindowInDays") ?? 30, 7, 30) }); }
        catch (AwsException e) when (Missing(e) || e.Code == "KMSInvalidStateException") { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result((await c.Json("kms", "DescribeKey", new JsonObject { ["KeyId"] = physical })).Object("KeyMetadata") ?? new JsonObject()));

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var meta = await Absent(async () => (await c.Json("kms", "DescribeKey", new JsonObject { ["KeyId"] = physical })).Object("KeyMetadata"));
        if (meta is null) return null;
        var actual = new JsonObject();
        if (properties["Description"] is not null) actual["Description"] = meta["Description"]?.DeepClone();
        if (properties["Enabled"] is not null) actual["Enabled"] = meta["Enabled"]?.DeepClone();
        return actual;
    }
}

public sealed class KmsAliasProvider : ResourceProvider
{
    public override string Type => "AWS::KMS::Alias";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("AliasName", true, true), P("TargetKeyId", true));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("AliasName")!;
        if (!name.StartsWith("alias/", StringComparison.Ordinal)) throw new AwsException("ValidationError", "AliasName must begin with alias/.");
        await c.Json("kms", "CreateAlias", new JsonObject { ["AliasName"] = name, ["TargetKeyId"] = c.Text("TargetKeyId") });
        return new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await c.Json("kms", "UpdateAlias", new JsonObject { ["AliasName"] = physical, ["TargetKeyId"] = c.Text("TargetKeyId") });
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("kms", "DeleteAlias", new JsonObject { ["AliasName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var list = await Absent(() => c.Json("kms", "ListAliases", new JsonObject()));
        return list?.Array("Aliases")?.OfType<JsonObject>().Any(a => a.Text("AliasName") == physical) == true ? new ProviderResult { Physical = physical } : null;
    }
}

public sealed class SecretProvider : ResourceProvider
{
    public override string Type => "AWS::SecretsManager::Secret";
    public override IReadOnlyCollection<string> Attributes => ["Id"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Name", false, true), P("Description"), P("SecretString"), P("GenerateSecretString"), P("KmsKeyId"), P("Tags"));

    private static async Task<string?> Content(ProviderContext c)
    {
        if (c.Text("SecretString") is { } literal) return literal;
        if (c.Object("GenerateSecretString") is not { } g) return null;
        var request = new JsonObject();
        foreach (var n in new[] { "PasswordLength", "ExcludeCharacters", "ExcludeLowercase", "ExcludeNumbers", "ExcludePunctuation", "ExcludeUppercase", "IncludeSpace", "RequireEachIncludedType" })
            if (g[n] is { } v) request[n] = n is "PasswordLength" ? long.Parse(Template.Evaluator.Text(v)) : n is "ExcludeCharacters" ? Template.Evaluator.Text(v) : Template.Evaluator.Text(v) == "true";
        var password = (await c.Json("secretsmanager", "GetRandomPassword", request)).Text("RandomPassword") ?? "";
        if (g["GenerateStringKey"] is { } key && g["SecretStringTemplate"] is { } template)
        {
            var parsed = JsonNode.Parse(Template.Evaluator.Text(template)) as JsonObject ?? throw new AwsException("ValidationError", "SecretStringTemplate must be a JSON object.");
            parsed[Template.Evaluator.Text(key)] = password;
            return parsed.ToJsonString(Wire.Options);
        }
        return password;
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var body = new JsonObject { ["Name"] = c.Text("Name") ?? c.NameHint, ["ClientRequestToken"] = Guid.NewGuid().ToString() };
        if (c.Text("Description") is { } d) body["Description"] = d;
        if (c.Text("KmsKeyId") is { } k) body["KmsKeyId"] = k;
        if (await Content(c) is { } text) body["SecretString"] = text;
        if (c.Array("Tags") is { } tags) body["Tags"] = TagList(tags);
        var created = await c.Json("secretsmanager", "CreateSecret", body);
        return new ProviderResult { Physical = created.Text("ARN")!, Attributes = { ["Id"] = created.Text("ARN")! } };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        var body = new JsonObject { ["SecretId"] = physical, ["ClientRequestToken"] = Guid.NewGuid().ToString() };
        if (c.Text("Description") is { } d) body["Description"] = d;
        if (c.Text("KmsKeyId") is { } k) body["KmsKeyId"] = k;
        if (c.Properties["SecretString"] is not null && !Same(previous["SecretString"], c.Properties["SecretString"])) body["SecretString"] = c.Text("SecretString");
        await c.Json("secretsmanager", "UpdateSecret", body);
        return new ProviderResult { Physical = physical, Attributes = { ["Id"] = physical } };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("secretsmanager", "DeleteSecret", new JsonObject { ["SecretId"] = physical, ["ForceDeleteWithoutRecovery"] = true }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Json("secretsmanager", "DescribeSecret", new JsonObject { ["SecretId"] = physical }); return new ProviderResult { Physical = physical, Attributes = { ["Id"] = physical } }; });

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var secret = await Absent(() => c.Json("secretsmanager", "DescribeSecret", new JsonObject { ["SecretId"] = physical }));
        if (secret is null) return null;
        var actual = new JsonObject();
        if (properties["Description"] is not null) actual["Description"] = secret["Description"]?.DeepClone();
        return actual;
    }
}

public sealed class SecretResourcePolicyProvider : ResourceProvider
{
    public override string Type => "AWS::SecretsManager::ResourcePolicy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("SecretId", true, true), P("ResourcePolicy", true), P("BlockPublicPolicy"));

    private static Task Put(ProviderContext c)
    {
        var body = new JsonObject { ["SecretId"] = c.Text("SecretId"), ["ResourcePolicy"] = Document(c.Properties["ResourcePolicy"]) };
        if (c.Flag("BlockPublicPolicy") is { } block) body["BlockPublicPolicy"] = block;
        return c.Json("secretsmanager", "PutResourcePolicy", body);
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        await Put(c);
        return new ProviderResult { Physical = c.Text("SecretId")! };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("secretsmanager", "DeleteResourcePolicy", new JsonObject { ["SecretId"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Json("secretsmanager", "GetResourcePolicy", new JsonObject { ["SecretId"] = physical }); return new ProviderResult { Physical = physical }; });
}

public sealed class SsmParameterProvider : ResourceProvider
{
    public override string Type => "AWS::SSM::Parameter";
    public override IReadOnlyCollection<string> Attributes => ["Type", "Value"];
    public override IReadOnlyCollection<string> Sensitive => ["Value"];
    public override string GuessPhysical(ProviderContext c) => c.Text("Name") ?? "/" + c.NameHint;
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Name", false, true), P("Type", true, true), P("Value", true), P("Description"), P("AllowedPattern"), P("Tier"), P("Tags"));

    private static ProviderResult Result(ProviderContext c, string name) => new() { Physical = name, Attributes = { ["Type"] = c.Text("Type") ?? "", ["Value"] = c.Text("Value") ?? "" } };

    private static JsonObject Body(ProviderContext c, string name, bool overwrite)
    {
        var body = new JsonObject { ["Name"] = name, ["Type"] = c.Text("Type"), ["Value"] = c.Text("Value") };
        foreach (var n in new[] { "Description", "AllowedPattern", "Tier" }) if (c.Text(n) is { } v) body[n] = v;
        if (overwrite) body["Overwrite"] = true;
        return body;
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("Name") ?? "/" + c.NameHint;
        var body = Body(c, name, false);
        if (c.Properties["Tags"] is JsonObject map) body["Tags"] = new JsonArray(map.Select(p => (JsonNode?)new JsonObject { ["Key"] = p.Key, ["Value"] = Template.Evaluator.Text(p.Value) }).ToArray());
        else if (c.Array("Tags") is { } tags) body["Tags"] = TagList(tags);
        await c.Json("ssm", "PutParameter", body);
        return Result(c, name);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await c.Json("ssm", "PutParameter", Body(c, physical, true));
        return Result(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("ssm", "DeleteParameter", new JsonObject { ["Name"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Json("ssm", "GetParameter", new JsonObject { ["Name"] = physical }); return Result(c, physical); });

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var parameter = await Absent(async () => (await c.Json("ssm", "GetParameter", new JsonObject { ["Name"] = physical })).Object("Parameter"));
        if (parameter is null) return null;
        return new JsonObject { ["Type"] = parameter["Type"]?.DeepClone(), ["Value"] = parameter["Value"]?.DeepClone() };
    }
}
