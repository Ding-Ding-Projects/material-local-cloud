# EC2 and Auto Scaling parity

Status: work in progress. The compute service class is not written yet, so no EC2 or Auto Scaling
operation is built, and no operation is proved with a test host or with a real machine.

## Built
- IAM instance profiles (create, get, list, delete, add and remove a role, tags) with the one-role limit,
  proved with the official SDK. Listed here because `docs/parity/iam.md` still names them unbuilt.
- Core hooks: `IQueryErrorShape` (EC2 error envelope) and `IComputeControl` (Auto Scaling to compute).

## Partial
- `src/LocalCloud.Services.Ec2`: project file and persisted resource model only. Nothing is registered.

## Unbuilt
Every EC2 and Auto Scaling operation: instances and their launch workflow, images, volumes, snapshots,
networking, security groups, network ACLs, key pairs, launch templates, instance metadata, scaling groups.
Planned limits to state when built: volume encryption refused (the host contract cannot encrypt disks),
ED25519 key creation unbuilt (import planned), network interface hot attach unbuilt.
