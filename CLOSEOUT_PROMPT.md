# Continuation prompt

Continue Material Local Cloud from `ROADMAP.md`.

## On main (2026-11-30, evening)
- Engine: IAM, STS, S3, SQS, SNS, DynamoDB, KMS, Secrets Manager, Parameter Store, CloudWatch, EventBridge, and partial Lambda and
  CloudFormation (no console page for either). 1157 of 1158 tests passed in the last full run, 2 skipped; the Node Lambda check is intermittent; Lambda tests need `build/get-lambda-runtimes.ps1` first.
- Desktop: console shell, a page for every built service, two-key confirmation, close and crash guard, product tools.
- Delivery: build entrypoints, Squirrel installer, companions, documentation site, phone PDF and workflows.

## Released
`v0.10.1` (normal release of fa2abad) with the installer, companions, documentation PDF and package. The site is live.

## Not proved
Installation, update and uninstall on a real profile; sign-out handling; the live window and guard screens by eye;
AWS CLI, JavaScript and Python clients; an independent review of signing, policy evaluation and expressions.

## On branches
ec2 (model), machines (drivers, no real machine proof).
Machines will be stored in a folder on the D drive and need at least 8 GB of free memory.

## Next
Lambda and CloudFormation pages and remaining proof, desktop polish, reviews, machines and EC2.
