namespace LocalCloud.Services.CloudFormation;

/// <summary>Who started an operation, so work that resumes after a restart acts as the same identity.</summary>
public sealed class CallerDoc
{
    public string Kind { get; set; } = "root";
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
}

public sealed class ParameterDoc
{
    public string Key { get; set; } = "";
    public string? Value { get; set; }
    public string? Sealed { get; set; }
    public bool NoEcho { get; set; }
}

public sealed class OutputDoc
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public string? Description { get; set; }
    public string? ExportName { get; set; }
}

public sealed class DriftDifference
{
    public string Path { get; set; } = "";
    public string? Expected { get; set; }
    public string? Actual { get; set; }
    public string Type { get; set; } = "NOT_EQUAL";
}

public sealed class ResourceDoc
{
    public string Logical { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Physical { get; set; }
    public string NameHint { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public DateTimeOffset Updated { get; set; }
    public string? PropertiesSealed { get; set; }

    /// <summary>The properties an update is applying. They replace the current ones only once the update succeeds.</summary>
    public string? PendingSealed { get; set; }
    public Dictionary<string, string> Attributes { get; set; } = new();
    public string DeletionPolicy { get; set; } = "Delete";
    public string UpdateReplacePolicy { get; set; } = "Delete";
    public List<string> DependsOn { get; set; } = [];
    public string? DriftStatus { get; set; }
    public DateTimeOffset? DriftTime { get; set; }
    public List<DriftDifference> Drift { get; set; } = [];
    public string? ChildStackId { get; set; }

    /// <summary>The resource a replacement left behind, kept until the update succeeds.</summary>
    public ResourceDoc? Replaced { get; set; }
}

public sealed class TaskDoc
{
    public string Logical { get; set; } = "";

    /// <summary>Apply, Delete, Restore, DeleteNew or Cleanup.</summary>
    public string Action { get; set; } = "Apply";

    /// <summary>Pending, Running, Done, Failed or Skipped.</summary>
    public string State { get; set; } = "Pending";

    /// <summary>What Apply decided: Create, Update, Replace or None.</summary>
    public string Decision { get; set; } = "";
    public string? Error { get; set; }

    /// <summary>True when the engine stopped while the task ran, so its work may already exist.</summary>
    public bool Resumed { get; set; }
}

public sealed class OperationDoc
{
    /// <summary>Create, Update, Delete or ContinueRollback.</summary>
    public string Kind { get; set; } = "Create";

    /// <summary>Forward, Rollback or Cleanup.</summary>
    public string Phase { get; set; } = "Forward";
    public List<TaskDoc> Tasks { get; set; } = [];
    public DateTimeOffset Started { get; set; }
    public string? Failure { get; set; }
    public string? Token { get; set; }
    public bool CancelRequested { get; set; }
    public bool DeleteAfterRollback { get; set; }
    public bool Rollback { get; set; } = true;
    public string? ChangeSetId { get; set; }
    public List<string> Retain { get; set; } = [];
    public List<string> Skip { get; set; } = [];
    public string? PolicyOverride { get; set; }
}

public sealed class StackSnapshot
{
    public string Template { get; set; } = "";
    public List<ParameterDoc> Parameters { get; set; } = [];
    public Dictionary<string, string> Tags { get; set; } = new();
    public List<string> Capabilities { get; set; } = [];
    public string? RoleArn { get; set; }
    public List<OutputDoc> Outputs { get; set; } = [];
    public List<ResourceDoc> Resources { get; set; } = [];
    public string? Description { get; set; }
    public List<string> Imports { get; set; } = [];
    public List<string> NotificationArns { get; set; } = [];
}

public sealed class StackDoc
{
    public string StackId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Status { get; set; } = "CREATE_IN_PROGRESS";
    public string? StatusReason { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? Updated { get; set; }
    public DateTimeOffset? Deleted { get; set; }
    public string Template { get; set; } = "";
    public List<ParameterDoc> Parameters { get; set; } = [];
    public Dictionary<string, string> Tags { get; set; } = new();
    public List<string> Capabilities { get; set; } = [];
    public string? RoleArn { get; set; }
    public List<string> NotificationArns { get; set; } = [];
    public bool DisableRollback { get; set; }
    public string? OnFailure { get; set; }
    public int? TimeoutMinutes { get; set; }
    public bool TerminationProtection { get; set; }
    public string? StackPolicy { get; set; }
    public List<OutputDoc> Outputs { get; set; } = [];
    public List<ResourceDoc> Resources { get; set; } = [];
    public List<string> Imports { get; set; } = [];
    public OperationDoc? Operation { get; set; }
    public StackSnapshot? Previous { get; set; }
    public CallerDoc Caller { get; set; } = new();
    public string? ParentId { get; set; }
    public string? RootId { get; set; }
    public string? ClientToken { get; set; }
    public string? DriftStatus { get; set; }
    public DateTimeOffset? DriftTime { get; set; }
    public long EventSeq { get; set; }
    public string? CurrentChangeSet { get; set; }
}

public sealed class EventDoc
{
    public string StackId { get; set; } = "";
    public string StackName { get; set; } = "";
    public string EventId { get; set; } = "";
    public string Logical { get; set; } = "";
    public string? Physical { get; set; }
    public string Type { get; set; } = "";
    public DateTimeOffset Time { get; set; }
    public string Status { get; set; } = "";
    public string? Reason { get; set; }
    public string? Token { get; set; }
}

public sealed class ChangeDoc
{
    public string Action { get; set; } = "Add";
    public string Logical { get; set; } = "";
    public string? Physical { get; set; }
    public string Type { get; set; } = "";
    public string? Replacement { get; set; }
    public List<string> Scope { get; set; } = [];
    public List<ChangeDetail> Details { get; set; } = [];
}

public sealed class ChangeDetail
{
    public string Name { get; set; } = "";
    public string Requires { get; set; } = "Never";
    public string Evaluation { get; set; } = "Static";
    public string? Causing { get; set; }
}

public sealed class ChangeSetDoc
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string StackId { get; set; } = "";
    public string StackName { get; set; } = "";
    public string Type { get; set; } = "UPDATE";
    public string Status { get; set; } = "CREATE_COMPLETE";
    public string ExecutionStatus { get; set; } = "AVAILABLE";
    public string? StatusReason { get; set; }
    public string? Description { get; set; }
    public string Template { get; set; } = "";
    public List<ParameterDoc> Parameters { get; set; } = [];
    public Dictionary<string, string> Tags { get; set; } = new();
    public List<string> Capabilities { get; set; } = [];
    public string? RoleArn { get; set; }
    public List<string> NotificationArns { get; set; } = [];
    public DateTimeOffset Created { get; set; }
    public List<ChangeDoc> Changes { get; set; } = [];
}

public sealed class DriftDetectionDoc
{
    public string Id { get; set; } = "";
    public string StackId { get; set; } = "";
    public string Status { get; set; } = "STACK_DRIFT_STATUS_UNKNOWN";
    public string Detection { get; set; } = "DETECTION_COMPLETE";
    public int Drifted { get; set; }
    public DateTimeOffset Time { get; set; }
}
