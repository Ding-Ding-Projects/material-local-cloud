# Desktop app

`MaterialLocalCloud.exe` is a WPF app on .NET 10. It owns one engine connection and shows each
destination as a tab in a dock workspace. Pages: Home, Requests, Terminal and SDK setup, Feature
inventory, Settings, Set up.

- **Engine.** Start, stop and restart from the title bar. The engine file is `engine\mlc-engine.exe`.
- **Personal wording.** A JSON file (`schemaVersion` 1, an `entries` map) replaces phrases inside every
  displayed string. Longest phrase first, whole words, one pass. It is validated in full (2 MiB, UTF-8,
  unique keys, at most 5000 entries) before anything changes, stored sealed for the current Windows
  account in the profile folder only, and suspended by school mode. Data and technical text are marked
  literal and never reworded. Drop the file anywhere on the window or use Settings.
- **Probe.** `MaterialLocalCloud.exe --probe <folder> [--probe-wording <file>]` walks every page in three
  languages, two themes and two sizes, writes PNGs and `layout-report.json` and exits nonzero on findings.
- **State of each feature.** See `docs/parity/product-features.json` and the Feature inventory page.
