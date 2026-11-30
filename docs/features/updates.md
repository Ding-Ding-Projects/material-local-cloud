# Updates

The engine stays offline. Everything on the Updates page that uses a network is off until the person switches it on.

- **Feed check**: reads a Squirrel `RELEASES` file from a folder or file on this computer, or from an https address when the network
  setting is on, validates every line, and says whether a newer full package exists for the package id. Redirects are not followed and the
  feed size is limited.
- **Update coming soon**: when switched on, reads the public workflow runs of the repository from `api.github.com` only (https, no
  redirects, names validated) and shows the build in progress: build number, commit, state, start time and measured elapsed time (24-hour
  clock). The estimate is the median of the last successful runs, shown only when there are at least three, and is labelled an estimate.
  It never installs anything and shows nothing invented when no build is running.
- **Result screens**: a success screen that names what was installed, where, the exit code and the time taken, leaves on a click, Escape or
  after seven seconds; a failure screen stays until dismissed and shows the exact command (secrets masked by pattern), the exit code and the
  last lines of real output. The page has two buttons that preview these screens, clearly labelled as previews that install nothing. Motion
  follows the reduced-motion setting.

## Gaps

The installer is the shell's; nothing here runs an install, so the result screens are shown only by the preview buttons until the shell calls
`UpdateTakeover.Show` with a real result. Per-stage progress of a build needs the jobs feed and is not read, so only the run as a whole is shown.
Masking works by pattern and cannot find every secret. Action sounds are not wired.
Verification: `dotnet run --project tests/LocalCloud.Features.A -- updates`.
