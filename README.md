# Material Local Cloud

A cloud that lives on your own Windows PC. Material Local Cloud is a C# WPF desktop application
with a local engine that answers the same requests as the AWS API, so ordinary AWS SDKs and the
AWS CLI can work against `http://127.0.0.1:4566` with no cloud account, no sign-in and no internet.

> Early development. Nothing is released yet. [ROADMAP.md](ROADMAP.md) shows what is finished.

Not affiliated with, endorsed by or connected to Amazon Web Services.

## What the first release contains

| Area | Services |
| --- | --- |
| Storage and data | S3, DynamoDB |
| Identity and protection | IAM, STS, KMS, Secrets Manager |
| Messaging and events | SQS, SNS, EventBridge |
| Compute | Lambda |
| Operations | CloudWatch, SSM Parameter Store, CloudFormation |

The engine is our own. It stores everything on this PC and opens no outbound connection. It is a
development equivalent and not a certified security product.

## Licence

[MIT](LICENSE)
