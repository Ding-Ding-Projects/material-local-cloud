# Continuation prompt

Continue Material Local Cloud from `ROADMAP.md`. The current state follows.

## On main (2026-11-30)
- Engine core, IAM with instance profiles, STS, SQS, DynamoDB, KMS, CloudWatch Logs.
- The first desktop shell: title bar, engine control, workspace, Home, Requests, Terminal and SDK setup, Feature inventory, Settings, Set up, local wording import.
- `mlc` command, loopback-only client, in-process caller (no test of its own yet).

## Verification
- `dotnet test tests/LocalCloud.Tests`: 369 passed, 2 skipped (DynamoDB expiry and 24 hour trim), 0 failed.
- `tests/LocalCloud.Desktop.Checks`: all passed. Layout probe: 72 captures, 0 findings; it reports 1140 findings when the filter field is broken on purpose.
- Not verified: AWS CLI, JavaScript and Python SDK runs; other display scales; screen reader; installer; updates. Deliberate-failure proof is missing for SQS and DynamoDB.

## Preserved on branches, not merged
| Branch | State |
| --- | --- |
| `ai/feature/20261130-s3` | Service written; 71 of 74 checks pass, 3 listing and versioning checks fail; access, website, lifecycle, upload form and notifications have never been run |
| `ai/feature/20261130-messaging` | SNS is an empty project |
| `ai/feature/20261130-security` | Secrets Manager and Parameter Store not written |
| `ai/feature/20261130-observe` | Metric math only; CloudWatch metrics and EventBridge not written |
| `ai/feature/20261130-lambda` | Does not compile |
| `ai/feature/20261130-cloudformation` | Does not compile |
| `ai/feature/20261130-ec2` | Data model only |
| `ai/feature/20261130-machines` | Hypervisor drivers and 4 checks; the machine host, guest agent and every real-machine proof are missing |
| `ai/feature/20261130-delivery` | Build entrypoints run; packaging, workflows, companions and site unproved; two scripts the release needs are missing |

## Product features
0 built, 22 partial and 64 unbuilt in `docs/parity/product-features.json`. Reconcile its row count with the full catalogue.

## Next
1. Console layout, shared controls, two-key confirmation and motion in the desktop.
2. Finish S3, then SNS, Secrets Manager, Parameter Store, CloudWatch metrics, EventBridge, Lambda, CloudFormation.
3. Machine host, EC2, one real machine proof.
4. Delivery scripts, installer, release, site.
