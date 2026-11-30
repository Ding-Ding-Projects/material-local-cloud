# Service pages: KMS, IAM, policy simulator and CloudWatch Logs

These pages use the shared console kit in `src/LocalCloud.Desktop/Pages/Kit`: left navigation per service, flash
messages, resource tables with a details panel, create wizards with an info card and review, JSON policy editors
with structure checks, and the two-key confirmation before anything is erased. Strings are English and Cantonese
in each area's `*Strings.cs`; data is marked literal. A secret is never logged; a new access key shows its secret
once, with copy buttons.

## KMS

- **Keys.** Alias, key id, state, spec, usage. Enable, disable, schedule deletion (7 to 30 days, two-key
  confirmation), cancel deletion, copy ARN.
- **Create wizard.** Symmetric or asymmetric (RSA and elliptic-curve specs), alias and description, default or
  custom key policy, tags, review.
- **Details tabs.** General, key policy editor, aliases (add, delete), rotation (automatic period, rotate now),
  grants (create with operations, revoke), tags.
- **Crypto tool.** Encrypt and decrypt with an encryption context, generate a data key, sign and verify.
- **Aliases.** A list of every alias with delete.

## IAM

- **Users, groups, roles.** Create wizards with permissions step and review. Tabs for summary, permissions
  (attach and detach managed policies, inline policies with an editor, permissions boundary), groups or members,
  access keys (create, activate, deactivate, delete), trust policy for roles, tags.
- **Policies.** Managed policies including the built-in ones, document, versions (new version, make default,
  delete a version), create wizard with templates.
- **Instance profiles.** Create, add or remove the role, delete.

## Policy simulator

Pick a user, group or role, list actions and resources, optionally add a what-if policy or a boundary, and see for
each request whether it was allowed, explicitly denied or denied because nothing allows it, drawn as a path with
the policies that matched.

## CloudWatch Logs

- **Log groups.** Retention, stored size, KMS key. Create, set retention, delete. Tabs for details, streams (view,
  delete, write a test event), metric filters (with a pattern test), subscription filters, tags.
- **Log events.** Search with a filter pattern (words, `?a ?b`, phrases, JSON conditions), stream and time range,
  follow new events, export as text, JSON or CSV.
- **Insights.** Choose groups and a time range, edit a query, see rows, a bar chart for a numeric column, export CSV.

## Checks

`tests/LocalCloud.Desktop.Pages` runs the operations classes against a real engine (`kms`, `iam`, `logs` suites),
including a user with no permission. The IAM suite covers simulation with an extra deny. The UI smoke run writes
PNGs of every page in light and dark and in English and Cantonese.

## Not built

- KMS: key import, multi-region keys and key agreement have no page.
- IAM: no console sign-in profile, no MFA, no OIDC or SAML providers.
- Logs: no live tail across several groups, no log anomaly features.
