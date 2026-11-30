# Guard

Nothing is lost when the desktop app closes or crashes.

## Parts

- `mlc-guard.exe` (`src/LocalCloud.Guard`): a small helper that the app starts and keeps alive. It ships in
  `guard\` beside the app. No window, no service, no scheduled task, no startup entry, no network listener,
  no elevation. It polls every two seconds at most, trims its working set (about 3 MB measured) and exits when
  both the app and the engine are gone or when the person turns it off.
- Shared code in `LocalCloud.Client/Guard`: process identity, state files, `DraftStore`, `SingleInstance`,
  `CrashReport`, `GuardLauncher`.
- Desktop side in `Features/Guard` (plugs in through the feature seam) and the page in `Pages/Guard`.

## Behaviour

- **Normal close.** If work is running or edits are unsaved the app asks: keep the engine running in the
  background (default), stop everything safely, or cancel; the choice can be remembered. Layout, tabs, active tab,
  scroll positions and drafts are saved first. Windows sign-out and shutdown save quickly (under one second) and
  never cancel or delay the shutdown.
- **Crash.** The app writes a heartbeat from its UI thread. A vanished app without a clean-exit mark is a crash:
  a report is saved (exception type, stack, version; no messages, data or bodies), the app restarts with the
  restored session and a recovery message. At most 3 automatic restarts in 10 minutes, then the guard stops and
  explains. A deliberate close is never a crash.
- **Hang.** No heartbeat for the timeout and, in the app, Windows reporting the window as not responding: the
  guard offers a restart and never ends the app by itself.
- **Engine.** A crashed engine restarts on the same data folder and port with backoff (1, 2, 4, 8, 16 s), at most
  5 in 10 minutes, and a signed call proves it. A stop requested in the app, or an engine that removed its own
  connection file, is deliberate and is not restarted. The engine keeps running if the app dies.
- **Drafts.** `DraftStore.Save/Load/Clear`: sealed for the current Windows user, atomic replace, bounded
  (1 MiB each, 200, 64 MiB). A corrupt draft is set aside. Pages register capture functions with
  `GuardRuntime.Current.RegisterDraftSource`, report long operations with `WorkTracker.Begin` and unsaved edits
  with `WorkTracker.SetUnsaved`.
- **Handlers.** Dispatcher, AppDomain and task-scheduler exceptions save drafts first, log, and show a recovery
  panel. The app keeps running only for non-fatal errors, fewer than four a minute.
- **Single instance.** A second launch asks the first, through a user-only pipe, to come forward and exits.
- **Matching.** Processes are matched by id, start time and executable path together; a recycled id never matches.

## Verification

`tests/LocalCloud.Guard.Tests` runs real processes (disposable app, the real engine on temporary data, the real
guard). Three deliberate mutations were watched red: a clean close treated as a crash, the restart limit off, and
id-only matching. Not verified: a real window reported as hung by Windows (the tests use the heartbeat only), the
recovery panel and close dialog pixels (the hidden-desktop capture of the WebView-hosted window came back blank),
and sign-out handling.
