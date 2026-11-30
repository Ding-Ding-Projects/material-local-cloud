# Roadmap

A tick means implemented and verified.

## 0. Bootstrap
- [x] Public repository, licence, instructions and publication scan

## 1. Workspace proof and design
- [ ] dockview hosted in WPF with native panels (18 of 18 checks at 150% scale; other scales and screen-reader order open)
- [ ] Reviewed design boards for the shell, Home and S3

## 2. Platform
- [x] Local gateway, protocol families, request signing checks
- [ ] Storage, accounts, regions and snapshots
- [x] IAM and STS with policy evaluation (first operation set, see docs/parity/iam.md)
- [ ] Generated parity inventory
- [ ] Build entrypoints and release workflow

## 3. Desktop shell
- [ ] Theme, languages, settings, command palette, onboarding, notifications

## 4. Services A
- [ ] S3
- [ ] SQS
- [ ] SNS
- [ ] DynamoDB

## 5. Services B
- [ ] KMS
- [ ] Secrets Manager
- [ ] SSM Parameter Store
- [ ] CloudWatch
- [ ] EventBridge

## 6. Services C
- [ ] Lambda
- [ ] CloudFormation
- [ ] Request inspector, topology map and snapshots

## 7. Delivery
- [ ] Installer and automatic updates
- [ ] Build tool and offline documentation companions
- [ ] Documentation site, PDF edition, wiki and Postman collections
- [ ] Fresh-Windows verification

## 8. Breadth
- [ ] Every remaining shared product feature
- [ ] API Gateway, Step Functions, Kinesis, Cognito, Route 53, ACM, ECR
- [ ] EC2, EBS, VPC, RDS, ElastiCache, load balancing
- [ ] ECS, EKS, OpenSearch, EMR, Athena, Glue and the remaining services
