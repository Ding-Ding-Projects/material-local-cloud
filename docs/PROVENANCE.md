# Provenance

The desktop app was written for this project. Files copied from another project are listed here with
their source and licence.

| File | Source | Licence |
| --- | --- | --- |
| `src/LocalCloud.Desktop/Assets/Fonts/MaterialSymbolsRoundedOutline.ttf` | `material-docker-image`, commit `b0261decf091e8640b84d976de71b553372f0791` | Apache 2.0 |
| `src/LocalCloud.Desktop/Assets/Fonts/MaterialSymbolsRoundedFilled.ttf` | same | Apache 2.0 |
| `src/LocalCloud.Desktop/Assets/Fonts/MaterialSymbols-LICENSE.txt` | same | Apache 2.0 |
| `src/LocalCloud.Desktop/Assets/app.ico` | same (placeholder, to be replaced by an original mark) | MIT |

The icon font is a subset: only code points present in the file render. Code points used by the app
were checked against the subset in a capture.

The localization table, settings store, motion service, wording engine and shell were written fresh
for this project after reading the structure of `material-docker-image` (same owner, MIT). No other
source file was copied. Roboto Flex and JetBrains Mono are named in the font stacks but not vendored
yet, so the system fallbacks (Segoe UI Variable, Cascadia Mono) are used; see the feature inventory.

## Features A (copied logic)

The following pure-logic files were copied from `material-docker-image` (same owner, MIT) with the namespace changed
to `LocalCloud.Desktop.Features` and the stored schema names renamed to `material-local-cloud/...`. They have no
dependency on the source application.

| Files | Source | Licence |
| --- | --- | --- |
| `src/LocalCloud.Desktop/Features/RegexBuilder/RegexBuilder*.cs` (engine, explainer, flavours, converter, library, history, preferences, templates, grep, subject, operations) | `src/MaterialDockerImage/UI/RegexBuilder*.cs` | MIT |
| `src/LocalCloud.Desktop/Features/Base64/Base64Tools.cs` | `UI/Base64Tools.cs` | MIT |
| `src/LocalCloud.Desktop/Features/Exports/TableExport.cs` | `UI/TableExport.cs` | MIT |
| `src/LocalCloud.Desktop/Features/Changelog/ChangelogModel.cs` | `UI/ChangelogModel.cs` | MIT |
| `src/LocalCloud.Desktop/Features/Updates/UpdateFeed.cs` | `UI/UpdateFeed.cs` | MIT |
