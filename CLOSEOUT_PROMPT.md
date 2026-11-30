# Continuation prompt

Continue Material Local Cloud from `ROADMAP.md`. The current state follows.

## State (2026-11-30)
- `main`: dockview workspace proof, engine core, IAM and STS, local client, `mlc` command.
- In progress on branches: `ai/feature/20261130-s3`, `ai/feature/20261130-messaging` (SQS, SNS), `ai/feature/20261130-dynamodb`.
- In progress outside the repository: the first design boards.
- Services on `main`: 2 of the 12 first-release areas are started (IAM and STS count as one area).
- No desktop shell, no installer, no release workflow and no release yet.

## Verification
- `dotnet test tests/LocalCloud.Tests`: 32 passed. Signature, deny and no-outbound rules were each broken on purpose and turned red.
- `tests/WorkspaceProbe`: 18 of 18 at 150% scale on a hidden desktop.
- Not verified: other display scales, screen-reader order, the first web frame trailing native panes, AWS CLI, JavaScript and Python SDK runs.

## Next
1. Review and merge each service branch after its own tests and a publication scan.
2. Check and publish the design boards into `design/`, then build the desktop shell to match.
3. Add `build.bat`, `build-installer.bat` and the release workflow once the desktop project builds.
4. KMS, Secrets Manager, SSM, CloudWatch, EventBridge, then Lambda and CloudFormation.
