# Version history and data folders

`Features/History`: the profile folder is a local repository (LibGit2Sharp). A revision is recorded about three seconds after
the last settings change, on a worker thread. Restores are new revisions; nothing is rewritten. Secret stores, caches, locks,
logs and temporary files are kept out by a `.gitignore` the app keeps current. The page lists, filters and searches revisions
and restores settings from any revision through the normal settings store.

`Features/DataFolders`: profile and save folders are chosen with the native folder picker, validated (writable, not a system
folder, outside the install folder, not nested in each other, enough space), copied and verified by SHA-256, and only then
is removal of the old folder offered as its own step. The choice is stored in `profile-location.json` and an unreachable
folder is reported, never silently replaced.

- Checks: 43 history, folder-rule, move and location checks, including history intact after a move.
- Gaps: the shell must read `ProfileLocation.Resolve()` in `Program.cs` before opening the settings store (a shell file); until
  then the chosen profile folder is recorded and verified but not yet used at launch. The optional push to a remote is not built.
