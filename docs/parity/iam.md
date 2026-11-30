# IAM and STS parity

## Built
Users, groups, roles, access keys, managed policies and versions, inline policies, attachments, tags,
permissions boundaries, account summary, policy simulation, `GetCallerIdentity`, `AssumeRole`,
`GetSessionToken`, `GetFederationToken`, `GetAccessKeyInfo`.

## Partial
- The policy simulator does not report missing context values or split results per resource.
- Built-in managed policies are a small local set.
- `SourceIdentity` and transitive session tags are ignored by `AssumeRole`.

## Unbuilt
Login profiles, MFA, SAML and OIDC providers, instance profiles, server certificates, service-linked
roles, credential reports, last-accessed data and `AssumeRoleWith*`.
