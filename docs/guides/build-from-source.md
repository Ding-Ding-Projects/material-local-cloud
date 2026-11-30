# Build from source

A fresh Windows 11 PC is enough. The build scripts find or install everything else.

## One click

```powershell
git clone https://github.com/Ding-Ding-Projects/material-local-cloud.git
cd material-local-cloud
build.bat
```

`build.bat` publishes the engine and the `mlc` command into `out\publish`. Add `--run` to start the
desktop app afterwards. Add `/s` (or `--silent`, or set `SILENT=1`) to build without ever waiting for a
prompt; this is what automation uses.

`build-installer.bat` does the same and then packages the Squirrel.Windows installer into
`out\releases`. It stops with exit code 3 and a clear message while the desktop app is not in the
source.

## What gets installed

Missing tools are installed in this order. A tool that is already present at a usable version is used
as it is.

1. With Chocolatey, in an interactive run: Node.js and the pinned .NET SDK. If Chocolatey itself is
   missing, it is installed from its official script. Windows asks for permission once. If you decline,
   or the run is silent, the next step is used.
2. Pinned portable downloads into `.tools`, each checked against a SHA before use. No administrator
   rights and no change to your PATH.

Every step prints what it did and the version it found.

## Output

| Path | Content |
| --- | --- |
| `out\publish` | The published program: `engine\mlc-engine.exe`, `mlc.exe`, and `MaterialLocalCloud.exe` when the desktop app exists |
| `out\releases` | `Setup.exe`, `RELEASES`, the full and delta packages and the receipts |
| `out\receipts` | `build.json` and `package.json` with the source commit and the hash of every file |

The size of the published program is printed at the end of the build.

## Check the installer without installing it

```powershell
powershell -File build\dry-run-installer.ps1
```

It verifies every hash, the package contents and the version resource. It installs nothing.
