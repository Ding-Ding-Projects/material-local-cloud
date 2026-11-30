# Material Local Cloud

A cloud that lives on your own Windows PC. Material Local Cloud is a C# WPF desktop application
with a local engine that answers the same requests as the AWS API, so ordinary AWS SDKs and the
AWS CLI can work against a loopback address with no cloud account, no sign-in and no internet.

> Early development. [ROADMAP.md](ROADMAP.md) shows what is finished and `docs/parity/` lists, per
> service, which operations are built, partial or unbuilt. Nothing is presented as available that is not.

Not affiliated with, endorsed by or connected to Amazon Web Services.

## What it looks like

These are captures of the published desktop app, taken from a copy run outside the repository folder on a
hidden desktop. The engine was stopped for the captures, so the pages show their empty states.

| Home | Feature inventory |
| --- | --- |
| ![Home page in the light theme](docs/captures/home-light.png) | ![Feature inventory in the light theme](docs/captures/features-light.png) |
| **Terminal and SDK setup** | **Settings, dark theme** |
| ![Terminal and SDK setup page](docs/captures/terminal-light.png) | ![Settings page in the dark theme](docs/captures/settings-dark.png) |

The narrow layout and the bilingual setup page are in [docs/captures](docs/captures).

## How the parts fit

```mermaid
flowchart LR
  A[AWS CLI or SDK] -->|signed requests, loopback only| E[mlc-engine]
  D[Desktop app] -->|control and live requests| E
  C[mlc command line] --> E
  E --> S[(State on this PC)]
  D --- W[Workspace tabs]
```

## Services

| Area | Services | State today |
| --- | --- | --- |
| Identity and protection | IAM, STS, KMS | Partly built, with passing checks |
| Messaging and events | SQS | Built for the listed operations |
| Storage and data | DynamoDB | Partly built, with passing checks |
| Operations | CloudWatch Logs | Partly built, with passing checks |
| Everything else | S3, SNS, Secrets Manager, EventBridge, Lambda, SSM Parameter Store, CloudFormation | Not built yet |

The engine is our own. It stores everything on this PC and opens no outbound connection. It is a
development equivalent and not a certified security product.

## Get it

Every push to `main` publishes a release with:

- `Setup.exe`, an unsigned Squirrel.Windows installer that also updates the installed app. Windows may show an
  unknown-publisher warning.
- `MaterialLocalCloudBuild.exe`, a portable build tool that carries the complete source of its commit.
- `MaterialLocalCloudDocs.exe`, a portable offline documentation reader.
- `MaterialLocalCloudDocs.pdf`, the documentation as a phone-size PDF with a tappable table of contents.

The documentation site is published from this repository with GitHub Pages.

## Build it

```
build.bat          builds the desktop app, engine and command line into out\publish
build-installer.bat  builds, then packages the Squirrel installer into out\releases
```

Both fetch missing tools themselves; pass `/s` to run without prompts. See `docs/guides/build-from-source.md`.

## Licence

[MIT](LICENSE)
