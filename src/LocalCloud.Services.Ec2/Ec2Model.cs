namespace LocalCloud.Services.Ec2;

/// <summary>Anything that carries an identifier and tags.</summary>
public abstract class Ec2Resource
{
    public string Id { get; set; } = "";
    public Dictionary<string, string> Tags { get; set; } = new();
}

public sealed class Ec2Instance : Ec2Resource
{
    public string ReservationId { get; set; } = "";
    public int LaunchIndex { get; set; }
    public string ImageId { get; set; } = "";
    public string Type { get; set; } = "";
    public string State { get; set; } = "pending";
    public string? ReasonCode { get; set; }
    public string? ReasonMessage { get; set; }
    public string TransitionReason { get; set; } = "";
    public DateTimeOffset? StateChanged { get; set; }
    public DateTimeOffset Launched { get; set; }
    public string SubnetId { get; set; } = "";
    public string VpcId { get; set; } = "";
    public string Zone { get; set; } = "";
    public string PrivateIp { get; set; } = "";
    public string? PublicIp { get; set; }
    public string? PublicAllocationId { get; set; }
    public List<string> InterfaceIds { get; set; } = [];
    public string RootVolumeId { get; set; } = "";
    public string RootDevice { get; set; } = "/dev/sda1";
    public List<string> VolumeIds { get; set; } = [];
    public string? KeyName { get; set; }
    public List<string> GroupIds { get; set; } = [];
    public string? UserData { get; set; }
    public string? ProfileArn { get; set; }
    public string TokensMode { get; set; } = "optional";
    public int HopLimit { get; set; } = 1;
    public string HttpEndpoint { get; set; } = "enabled";
    public string TagsInMetadata { get; set; } = "disabled";
    public string ShutdownBehavior { get; set; } = "stop";
    public bool DisableApiTermination { get; set; }
    public bool DisableApiStop { get; set; }
    public bool MonitoringEnabled { get; set; }
    public string? Platform { get; set; }
    public string Architecture { get; set; } = "x86_64";
    public bool Spot { get; set; }
    public string? PlacementGroup { get; set; }
    public string? ClientToken { get; set; }
    public string? LaunchTemplateId { get; set; }
    public string? LaunchTemplateVersion { get; set; }
    public string? PasswordSealed { get; set; }
    public string? MetadataTokenSealed { get; set; }
    public string MacAddress { get; set; } = "";

    /// <summary>The work still to do: launch, start, stop, reboot or terminate. Null when settled.</summary>
    public string? Op { get; set; }
    public bool OpForce { get; set; }
    public bool OpHibernate { get; set; }
    public List<string> Steps { get; set; } = [];
    public int Step { get; set; }
    public ImageSourceRecord Source { get; set; } = new();
    public long RootBytes { get; set; }
}

public sealed class ImageSourceRecord
{
    public string Kind { get; set; } = "iso";
    public string? IsoPath { get; set; }
    public string? Edition { get; set; }
    public string? SnapshotId { get; set; }
    public string Platform { get; set; } = "linux";
}

public sealed class Ec2Image : Ec2Resource
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string State { get; set; } = "available";
    public string Platform { get; set; } = "linux";
    public string Architecture { get; set; } = "x86_64";
    public string RootDevice { get; set; } = "/dev/sda1";
    public ImageSourceRecord Source { get; set; } = new();
    public long RootGiB { get; set; } = 8;
    public bool Public { get; set; }
    public List<string> LaunchPermissions { get; set; } = [];
    public DateTimeOffset Created { get; set; }
    public string? SourceImageId { get; set; }
    public string? SourceRegion { get; set; }
    public string? SourceInstanceId { get; set; }
    public List<ImageDevice> Devices { get; set; } = [];
    public string Owner { get; set; } = "";

    /// <summary>Set while CreateImage still has to stop, snapshot and restart.</summary>
    public string? Op { get; set; }
    public bool OpNoReboot { get; set; }
    public bool OpRestart { get; set; }
}

public sealed class ImageDevice
{
    public string Device { get; set; } = "";
    public string? SnapshotId { get; set; }
    public long SizeGiB { get; set; }
    public string VolumeType { get; set; } = "gp3";
    public bool DeleteOnTermination { get; set; } = true;
    public bool Root { get; set; }
}

public sealed class Ec2Volume : Ec2Resource
{
    public string Type { get; set; } = "gp3";
    public long SizeGiB { get; set; }
    public int? Iops { get; set; }
    public int? Throughput { get; set; }
    public string State { get; set; } = "creating";
    public string Zone { get; set; } = "";
    public string? SnapshotId { get; set; }
    public DateTimeOffset Created { get; set; }
    public string DiskId { get; set; } = "";
    public bool DiskCreated { get; set; }
    public string? InstanceId { get; set; }
    public string? Device { get; set; }
    public bool DeleteOnTermination { get; set; }
    public DateTimeOffset? AttachTime { get; set; }
    public string? AttachState { get; set; }
    public string? Op { get; set; }
    public bool OpForce { get; set; }
    public ModificationRecord? Modification { get; set; }
}

public sealed class ModificationRecord
{
    public string State { get; set; } = "completed";
    public long OriginalSize { get; set; }
    public long TargetSize { get; set; }
    public string OriginalType { get; set; } = "";
    public string TargetType { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
}

public sealed class Ec2Snapshot : Ec2Resource
{
    public string? VolumeId { get; set; }
    public long SizeGiB { get; set; }
    public string State { get; set; } = "pending";
    public DateTimeOffset Started { get; set; }
    public string? Description { get; set; }
    public string HostSnapshotId { get; set; } = "";
    public string? SourceSnapshotId { get; set; }
    public string? SourceRegion { get; set; }
    public string? Op { get; set; }
    public string? DiskId { get; set; }
    public string Owner { get; set; } = "";
    public List<string> CreateVolumePermissions { get; set; } = [];
}

public sealed class Vpc : Ec2Resource
{
    public string Cidr { get; set; } = "";
    public bool IsDefault { get; set; }
    public string DhcpOptionsId { get; set; } = "";
    public string Tenancy { get; set; } = "default";
    public bool DnsSupport { get; set; } = true;
    public bool DnsHostnames { get; set; }
    public string MainRouteTableId { get; set; } = "";
    public string DefaultSecurityGroupId { get; set; } = "";
    public string DefaultAclId { get; set; } = "";
}

public sealed class Subnet : Ec2Resource
{
    public string VpcId { get; set; } = "";
    public string Cidr { get; set; } = "";
    public string Zone { get; set; } = "";
    public bool MapPublicIp { get; set; }
    public bool IsDefaultForZone { get; set; }
    public string AclAssociationId { get; set; } = "";
    public string AclId { get; set; } = "";
    public string HostNetworkId { get; set; } = "";
}

public sealed class RouteTable : Ec2Resource
{
    public string VpcId { get; set; } = "";
    public bool Main { get; set; }
    public List<Route> Routes { get; set; } = [];
    public List<RouteAssociation> Associations { get; set; } = [];
}

public sealed class Route
{
    public string Destination { get; set; } = "";
    public string? GatewayId { get; set; }
    public string? NatGatewayId { get; set; }
    public string? InterfaceId { get; set; }
    public string? InstanceId { get; set; }
    public string? PeeringId { get; set; }
    public string Origin { get; set; } = "CreateRoute";
}

public sealed class RouteAssociation
{
    public string Id { get; set; } = "";
    public string? SubnetId { get; set; }
    public bool Main { get; set; }
}

public sealed class InternetGateway : Ec2Resource
{
    public string? VpcId { get; set; }
}

public sealed class NatGateway : Ec2Resource
{
    public string SubnetId { get; set; } = "";
    public string VpcId { get; set; } = "";
    public string? AllocationId { get; set; }
    public string State { get; set; } = "available";
    public string PrivateIp { get; set; } = "";
    public string? PublicIp { get; set; }
    public string Connectivity { get; set; } = "public";
    public DateTimeOffset Created { get; set; }
}

public sealed class NetworkInterface : Ec2Resource
{
    public string SubnetId { get; set; } = "";
    public string VpcId { get; set; } = "";
    public string Zone { get; set; } = "";
    public string PrivateIp { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> GroupIds { get; set; } = [];
    public string Status { get; set; } = "available";
    public string? InstanceId { get; set; }
    public string? AttachmentId { get; set; }
    public int DeviceIndex { get; set; }
    public bool DeleteOnTermination { get; set; }
    public bool SourceDestCheck { get; set; } = true;
    public string? PublicIp { get; set; }
    public string? AllocationId { get; set; }
    public string? AssociationId { get; set; }
}

public sealed class ElasticAddress : Ec2Resource
{
    public string PublicIp { get; set; } = "";
    public string? InstanceId { get; set; }
    public string? InterfaceId { get; set; }
    public string? AssociationId { get; set; }
}

public sealed class SecurityGroup : Ec2Resource
{
    public string VpcId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<SgRule> Ingress { get; set; } = [];
    public List<SgRule> Egress { get; set; } = [];
}

public sealed class SgRule
{
    public string Id { get; set; } = "";
    public string Protocol { get; set; } = "-1";
    public int From { get; set; } = -1;
    public int To { get; set; } = -1;
    public string? Cidr4 { get; set; }
    public string? Cidr6 { get; set; }
    public string? GroupId { get; set; }
    public string? PrefixListId { get; set; }
    public string? Description { get; set; }
}

public sealed class NetworkAcl : Ec2Resource
{
    public string VpcId { get; set; } = "";
    public bool IsDefault { get; set; }
    public List<AclEntry> Entries { get; set; } = [];
}

public sealed class AclEntry
{
    public int Number { get; set; }
    public bool Egress { get; set; }
    public string Protocol { get; set; } = "-1";
    public bool Allow { get; set; }
    public string Cidr { get; set; } = "0.0.0.0/0";
    public int From { get; set; }
    public int To { get; set; } = 65535;
    public int IcmpType { get; set; } = -1;
    public int IcmpCode { get; set; } = -1;
}

public sealed class KeyPair : Ec2Resource
{
    public string Name { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Type { get; set; } = "rsa";
    public string PublicKey { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public sealed class DhcpOptions : Ec2Resource
{
    public Dictionary<string, List<string>> Configuration { get; set; } = new();
}

public sealed class PrefixList : Ec2Resource
{
    public string Name { get; set; } = "";
    public string Family { get; set; } = "IPv4";
    public int MaxEntries { get; set; }
    public int Version { get; set; } = 1;
    public List<PrefixEntry> Entries { get; set; } = [];
}

public sealed class PrefixEntry
{
    public string Cidr { get; set; } = "";
    public string? Description { get; set; }
}

public sealed class LaunchTemplate : Ec2Resource
{
    public string Name { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public string CreatedBy { get; set; } = "";
    public int DefaultVersion { get; set; } = 1;
    public int LatestVersion { get; set; } = 1;
    public List<LaunchTemplateVersion> Versions { get; set; } = [];
}

public sealed class LaunchTemplateVersion
{
    public int Number { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset Created { get; set; }
    public string CreatedBy { get; set; } = "";

    /// <summary>The template data as the flat request parameters it was sent with, without their prefix.</summary>
    public Dictionary<string, string> Data { get; set; } = new();
}

public sealed class IdempotentToken
{
    public string ReservationId { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public List<string> InstanceIds { get; set; } = [];
}

public sealed class Marker
{
    public bool Done { get; set; }
}

/// <summary>An ENI whose firewall rules must be compiled and applied again.</summary>
public sealed class DirtyRules
{
    public string InterfaceId { get; set; } = "";
}
