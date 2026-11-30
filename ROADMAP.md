# Roadmap

A tick means implemented and verified.

## 0. Bootstrap
- [x] Public repository, licence, instructions and publication scan

## 1. Workspace proof and design
- [ ] dockview hosted in WPF with native panels (18 of 18 checks at 150% scale; other scales and screen-reader order open)
- [ ] Reviewed design boards (32 drafts in design/canvas; independent review open)

## 2. Platform
- [x] Local gateway, protocol families, request signing checks
- [ ] Storage, accounts, regions and snapshots
- [x] IAM and STS with policy evaluation (first operation set, see docs/parity/iam.md)
- [ ] Generated parity inventory
- [ ] Build entrypoints and release workflow

## 3. Desktop shell
- [ ] Theme, languages, settings, command palette, onboarding, notifications (first shell on main; console layout and shared controls open)

## 4. Services A
- [x] S3 (first operation set, see docs/parity/s3.md)
- [x] SQS (first operation set, see docs/parity/sqs.md)
- [x] SNS (first operation set)
- [ ] DynamoDB (on main; expiry, fuzz and deliberate-failure proof open)

## 5. Services B
- [x] KMS (first operation set, see docs/parity/kms.md)
- [x] Secrets Manager (first operation set)
- [x] SSM Parameter Store (first operation set)
- [x] CloudWatch (first operation set)
- [x] EventBridge (first operation set; the separate Scheduler service is open)

## 6. Services C
- [ ] Lambda
- [ ] CloudFormation
- [ ] Request inspector, topology map and snapshots

## 7. Delivery
- [ ] Installer and automatic updates
- [ ] Build tool and offline documentation companions
- [ ] Documentation site, PDF edition, wiki and Postman collections
- [ ] Fresh-Windows verification

## First preview (2026-12-01)
- [ ] A working desktop application with the first services running fully on this computer
- [ ] Shared product features, each marked built only after a real check
- [ ] Local wording import that applies to every displayed string

## 8. Breadth

Full service parity is a standing goal with no end date. Waves continue after the preview, in this
order, and every service and operation stays in the parity inventory until it is proved.

- [ ] Every remaining shared product feature
- [ ] Wave 2: API Gateway, Step Functions, Kinesis, Firehose, Cognito, Route 53, ACM, ECR, SES, X-Ray
- [ ] EC2, EBS and VPC on real virtual machines (VMware Workstation first, VirtualBox as fallback)
- [ ] Wave 3: load balancing, RDS, Aurora, ElastiCache, EFS, Auto Scaling, Backup
- [ ] Wave 4: ECS, EKS, Batch, App Runner, OpenSearch, MSK, MQ, Redshift, Athena, Glue, EMR
- [ ] Wave 5: Bedrock-shaped local models, SageMaker, Transcribe, Polly, Rekognition, Textract, Comprehend, Translate equivalents
- [ ] Wave 6: Organizations, Config, CloudTrail, WAF, GuardDuty, Inspector, Macie, Systems Manager, Service Catalog
- [ ] Wave 7: every remaining service in the published catalogue
