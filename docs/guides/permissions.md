# How permissions work

The engine evaluates policies the way the real service describes: an explicit deny always wins, an
allow is needed otherwise, and anything not allowed is denied.

## The rules in one minute

1. Start from "denied".
2. If any statement that matches the request has `Effect: Deny`, the answer is denied.
3. Otherwise, if any matching statement has `Effect: Allow`, the answer is allowed.
4. Otherwise the answer stays denied.

A statement matches when its `Action` matches the call and its `Resource` matches the target.
`*` matches any run of characters and `?` matches one.

## Try it

The documentation website has a permissions simulator. Paste a policy, choose an action and a
resource, and it shows which statement decided. It is a demonstration written for the website. It does
not run the engine and it does not support conditions, principals or permissions boundaries.

For the real engine, IAM exposes a policy simulation operation. Its limits are listed in the
[IAM and STS guide](../parity/iam.md).

## Modes

`mlc start --iam enforce|log|off` chooses what the engine does with a denial. See
[start the cloud](getting-started.md).

## Good habits

- Begin in `log` mode while you learn which calls your code makes, then move to `enforce`.
- Give each test user only the actions it needs.
- Test the denial as well as the allow. A policy that allows everything passes every test.
