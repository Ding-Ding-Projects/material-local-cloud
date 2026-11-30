# Engine and command line

## Engine

`mlc-engine.exe` is a headless process that serves an AWS-compatible API on loopback. It takes these
options: `--data FOLDER`, `--port N` (default 4566), `--region NAME`, `--iam enforce|log|off` and
`--allow-lan`. It refuses to start when another engine uses the same data folder (exit 3) or the port
is taken (exit 4).

On start it writes `connection.json` in the data folder with the endpoint, the local keys and a control
token, readable only by the current user. It deletes the file when it stops.

## Command line

| Command | What it does |
| --- | --- |
| `mlc start [--port N] [--iam MODE] [--data FOLDER]` | Starts the engine and prints its address. |
| `mlc stop` | Stops it. |
| `mlc status` | Shows the address, the permission mode and the loaded services. Exit code 3 when it is not running. |
| `mlc env [--shell powershell\|cmd\|bash]` | Prints the settings the AWS CLI and SDKs need. |

## Failure modes

- `mlc-engine.exe` missing beside `mlc.exe`: exit 5 with a message.
- The engine does not answer in time: exit 1 with the reason.
- Unknown command: usage on standard error and exit 2.

## Security notes

The engine opens no outbound connection. Control calls need the token from `connection.json`. Secrets at
rest are encrypted. See [Privacy and safety](../guides/privacy-and-safety.md).
