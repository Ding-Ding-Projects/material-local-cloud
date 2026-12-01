# CloudFormation parity

## Partial
Stacks, change sets, drift, exports, nested stacks, stack policies, rollback and resume after an engine stop. Resource
types for IAM, S3, SQS, SNS, DynamoDB, KMS, Secrets Manager, Parameter Store and Logs are proved by creating, updating,
replacing, checking drift and deleting them.

- Types for Lambda, CloudWatch alarms and EventBridge are registered and not yet proved.
- Custom resources are refused. A key description cannot change in place.
- The operation list is wider than the tested set. Notification delivery is not proved.

## Unbuilt
Console page, sample templates, macros, stack sets and the serverless transform.
