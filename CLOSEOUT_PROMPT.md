# Continuation prompt

Continue Material Local Cloud from `ROADMAP.md`.

## On main (2026-11-30, afternoon)
- Engine: IAM, STS, S3, SQS, DynamoDB, KMS, CloudWatch Logs.
- Desktop: console shell, two-key confirmation, feature seam, close and crash guard, 17 product tools.
- Checks: 564 engine tests pass, 2 skipped; desktop and feature checks pass; 17 guard process tests pass.
- Known defects in the merged app: 186 layout findings (unstyled drop-down lists, swatch contrast), the guard file is
  not copied beside a plain build, duplicate menu entry, plain feature pages, Home not yet to its design.
- A data folder written before the S3 encryption change is not compatible.

## On branches
desktop (fixes in progress), pages (service pages), features-b, delivery (installer built, held), messaging (SNS empty),
security (Secrets Manager and Parameter Store not written), observe (metrics and EventBridge not written), lambda and
cloudformation (do not compile), ec2 (model), machines (drivers, no real machine proof).

## Next
Fix the merged-app defects, merge the remaining pages and features, then the installer and first release.
