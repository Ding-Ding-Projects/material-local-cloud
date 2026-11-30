# Build and package

Use the root scripts and nothing else.

| Script | Result |
| --- | --- |
| `build.bat` | Publishes the engine and `mlc.exe` into `out\publish` |
| `build.bat --run` | Builds, then starts the desktop app when it exists |
| `build-installer.bat` | Builds, then packages the Squirrel.Windows installer into `out\releases` |
| `download-dependencies.bat` | Finds or installs the tools, nothing more |

Add `/s` for a run that never waits for a prompt.

Missing tools are installed with Chocolatey in an interactive run, and from pinned portable downloads
otherwise. Every download is checked against a SHA before use.

## Receipts

`out\receipts\build.json` and `package.json` name the source commit and the SHA-256 of every file. The
packaging step refuses to run if anything changed after the build.
