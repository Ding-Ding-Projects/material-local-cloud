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

## Account-level features (features B)

Copied from `material-docker-image` (same owner, MIT), commit `b0261decf091e8640b84d976de71b553372f0791`, with namespaces renamed
and small adaptations (data folder lookup, localisation keys, an own identity constant). Everything else under `Features/` and
`Pages/` for these features was written for this project.

| File | Source file |
| --- | --- |
| `Features/Locks/Credentials.cs` | `UI/SettingsSafety.Credentials.cs` |
| `Features/Locks/LockStore.cs`, `LockPolicies.cs`, `LockLadderKey.cs`, `PinKeypad.cs` | `UI/SettingsSafety.LockStore.cs`, `.LockPolicies.cs`, `.LockLadder.cs`, `.PinKeypad.cs` |
| `Features/Locks/WindowsHello.cs` | `Services/WindowsHello.cs` |
| `Features/SchoolMode/SchoolMode.cs`, `SchoolPasskey.cs` | `UI/SchoolMode.cs`, `UI/SchoolPasskey.cs` |
| `Features/UnlockLadder/UnlockLadderGames.cs` | `UI/UnlockLadderGames.cs` |
| `Features/SupportDesk/SupportTickets.cs` | `UI/SettingsSafety.SupportTickets.cs` |
| `Features/Authenticator/Totp.cs`, `AuthenticatorAccounts.cs` | `UI/SettingsSafety.Totp.cs`, `UI/SettingsSafety.AuthenticatorAccounts.cs` (backup format name changed) |
| `Features/QrPairing/Qr.cs`, `CameraQrScan.cs`, `OtpQrImport.cs` | `UI/SettingsSafety.Qr.cs`, `UI/CameraQrScan.cs`, `UI/OtpQrImport.cs` |
| `Features/Schedules/ScheduleRules.cs`, `ScheduleSources.cs` | `UI/SettingsSafety.Schedule.cs`, `UI/SettingsSafety.ScheduleSources.cs` |
| `Features/DimSum/DimSumRules.cs` | `UI/DimSumSurprise.cs` |
| `Features/Sounds/ActionSounds.cs` (the `WavScaler` class) | `UI/SettingsSafety.Wav.cs` |

New NuGet references for these features: LibGit2Sharp 0.32.0 (MIT) for version history, ZXing.Net 0.16.10 (Apache 2.0) to read QR pictures.
QRCoder and Otp.NET were evaluated and not used.
