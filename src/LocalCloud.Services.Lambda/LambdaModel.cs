using System.Text.Json;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

/// <summary>The settings of one function version. $LATEST holds a mutable copy; a published version holds a frozen one.</summary>
public sealed class FunctionConfig
{
    public string Runtime { get; set; } = "";
    public string Handler { get; set; } = "";
    public string Role { get; set; } = "";
    public string Description { get; set; } = "";
    public int Timeout { get; set; } = 3;
    public int MemorySize { get; set; } = 128;
    public int EphemeralSize { get; set; } = 512;
    public string Architecture { get; set; } = "x86_64";

    /// <summary>Environment variables as a JSON object sealed with the engine key. Never stored in the clear.</summary>
    public string? SealedEnvironment { get; set; }
    public List<string> Layers { get; set; } = [];
    public string CodeSha256 { get; set; } = "";
    public long CodeSize { get; set; }
    public string CodeBlob { get; set; } = "";
    public string TracingMode { get; set; } = "PassThrough";
    public string? DeadLetterTarget { get; set; }
    public string LogFormat { get; set; } = "Text";
    public string? LogGroup { get; set; }
    public string RevisionId { get; set; } = "";
    public DateTimeOffset LastModified { get; set; }

    /// <summary>When the function stops reporting Pending or InProgress.</summary>
    public DateTimeOffset ReadyAt { get; set; }
    public string StateReason { get; set; } = "";

    /// <summary>True until the first Pending period after creation ends; later changes report InProgress instead of Pending.</summary>
    public bool Creating { get; set; }

    public FunctionConfig Clone() => JsonSerializer.Deserialize<FunctionConfig>(JsonSerializer.Serialize(this, ServiceStore.Json), ServiceStore.Json)!;
}

public sealed class FunctionRecord
{
    public string Name { get; set; } = "";
    public FunctionConfig Latest { get; set; } = new();
    public int NextVersion { get; set; } = 1;
    public int? Reserved { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
    public DateTimeOffset Created { get; set; }
}

public sealed class VersionRecord
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public FunctionConfig Config { get; set; } = new();
}

public sealed class AliasRecord
{
    public string Name { get; set; } = "";
    public string Function { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public Dictionary<string, double> Weights { get; set; } = new();
    public string RevisionId { get; set; } = "";
}

public sealed class PolicyStatement
{
    public string Sid { get; set; } = "";
    public string Document { get; set; } = "";
}

public sealed class FunctionPolicy
{
    public List<PolicyStatement> Statements { get; set; } = [];
    public string RevisionId { get; set; } = "";
}

public sealed class ProvisionedRecord
{
    public string Function { get; set; } = "";
    public string Qualifier { get; set; } = "";
    public int Requested { get; set; }
    public DateTimeOffset Modified { get; set; }
    public DateTimeOffset ReadyAt { get; set; }
}

public sealed class EventInvokeConfig
{
    public string Function { get; set; } = "";
    public string Qualifier { get; set; } = "$LATEST";
    public int? MaximumRetryAttempts { get; set; }
    public int? MaximumEventAgeInSeconds { get; set; }
    public string? OnSuccess { get; set; }
    public string? OnFailure { get; set; }
    public DateTimeOffset LastModified { get; set; }
}

public sealed class LayerVersionRecord
{
    public string Layer { get; set; } = "";
    public long Version { get; set; }
    public string Description { get; set; } = "";
    public string LicenseInfo { get; set; } = "";
    public List<string> Runtimes { get; set; } = [];
    public List<string> Architectures { get; set; } = [];
    public string CodeSha256 { get; set; } = "";
    public long CodeSize { get; set; }
    public string CodeBlob { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public List<PolicyStatement> Statements { get; set; } = [];
    public string RevisionId { get; set; } = "";

    /// <summary>A deleted version stays in storage so functions that already use it keep running, but it is hidden and cannot be added anywhere new.</summary>
    public bool Deleted { get; set; }
}

public sealed class LayerRecord
{
    public string Name { get; set; } = "";
    public long NextVersion { get; set; } = 1;
}

public sealed class EventSourceMapping
{
    public string Uuid { get; set; } = "";
    public string Function { get; set; } = "";
    public string Qualifier { get; set; } = "";
    public string SourceArn { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int BatchSize { get; set; }
    public int BatchingWindow { get; set; }
    public int? MaximumConcurrency { get; set; }
    public List<string> FilterPatterns { get; set; } = [];
    public bool ReportBatchItemFailures { get; set; }
    public string StartingPosition { get; set; } = "";
    public long? StartingTimestamp { get; set; }
    public int MaximumRetryAttempts { get; set; } = -1;
    public int MaximumRecordAgeInSeconds { get; set; } = -1;
    public bool BisectBatchOnFunctionError { get; set; }
    public int ParallelizationFactor { get; set; } = 1;
    public string? OnFailureDestination { get; set; }
    public string State { get; set; } = "Creating";
    public string StateTransitionReason { get; set; } = "User action";
    public string LastProcessingResult { get; set; } = "No records processed";
    public DateTimeOffset LastModified { get; set; }
    public DateTimeOffset ReadyAt { get; set; }
    public DateTimeOffset? DeleteAt { get; set; }
}

/// <summary>The saved position of one shard.</summary>
public sealed class ShardCheckpoint
{
    public string Position { get; set; } = "";
}

/// <summary>An asynchronous invocation waiting for its turn or its next retry.</summary>
public sealed class AsyncItem
{
    public string Id { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string Function { get; set; } = "";
    public string Qualifier { get; set; } = "";
    public string Payload { get; set; } = "";
    public string? ClientContext { get; set; }
    public DateTimeOffset Enqueued { get; set; }
    public int Attempts { get; set; }
    public int Throttles { get; set; }
    public string SourceArn { get; set; } = "";
}
