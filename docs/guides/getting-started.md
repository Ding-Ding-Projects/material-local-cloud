# Start the cloud

Material Local Cloud is a local engine that answers AWS-style requests on your own PC. This guide
starts it and checks that it answers. These steps use the
`mlc` command, which ships with every build; the desktop app starts and stops the same engine from its title bar.

## Before you start

- A Windows 11 PC. The engine uses about 150 MB on disk and stores its data under
  `%LOCALAPPDATA%\MaterialLocalCloud\engine`.
- Nothing else is needed. No cloud account, no sign-in and no internet connection.

## Start and check

```powershell
mlc start
mlc status
```

`mlc start` prints the address, which is `http://127.0.0.1:4566` unless you pass `--port`. `mlc status`
shows whether permission checks are on and lists the services that are loaded.

The engine listens on this PC only. `--allow-lan` on the engine opens it to other machines on your
network, and nothing in the documentation recommends it.

## Choose how strict permissions are

| Mode | What it does |
| --- | --- |
| `enforce` | Requests are checked against policies, like the real service. |
| `log` | Requests are checked and a denial is written to the request log, but the request goes through. |
| `off` | No permission checks. Useful for first experiments only. |

```powershell
mlc start --iam enforce
```

## Stop

```powershell
mlc stop
```

Your data stays in the data folder. Starting again continues where you stopped.

## Next steps

- [Connect the AWS CLI](connect-aws-cli.md)
- [Connect an SDK](connect-sdk.md)
- [How permissions work](permissions.md)
