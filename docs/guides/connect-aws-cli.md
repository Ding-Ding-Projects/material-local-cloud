# Connect the AWS CLI

The AWS CLI talks to the local engine when you give it the local endpoint and the engine's keys.
`mlc env` prints exactly those settings for the running engine, so you never copy a key by hand.

## Set the environment for one terminal

```powershell
mlc start
mlc env | Invoke-Expression
aws sts get-caller-identity
```

`mlc env` prints `AWS_ENDPOINT_URL`, the access key pair, the region and
`AWS_EC2_METADATA_DISABLED`. Use `--shell cmd` or `--shell bash` for other shells.

The keys belong to the local root user and only work against this engine. They are not real AWS
credentials.

## What to expect

`aws sts get-caller-identity` answers with the local account and the root user. Operations whose
service is not built yet answer with a clear "not built" error, never a made-up success. The status of
every operation is in the service guides.

## If it does not work

| Symptom | Likely cause |
| --- | --- |
| Connection refused | The engine is not running. Run `mlc status`. |
| Signature does not match | The terminal still has older keys. Run `mlc env | Invoke-Expression` again. |
| Access denied | Permissions are in `enforce` mode and the user has no policy for the call. See [permissions](permissions.md). |
| Operation not built | That operation is listed as partial or unbuilt in its service guide. |
