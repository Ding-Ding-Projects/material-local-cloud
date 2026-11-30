# Publish to GitHub

Uses only `git` and `gh`, run as a program with an argument list (never a shell), so every command can be listed before it runs.
Several accounts can be signed in at once: `gh auth status --json hosts` lists them, and the page can make one active, sign one
out, refresh the list and sign in through gh's browser device flow (the one-time code and link are shown; the sign-in itself stays
in gh's own credential store and this app never reads, prints or saves it).

Publishing a folder: choose the folder, account, owner (the account or one of its organisations), name, visibility (private by
default) and route: create a new repository, link an existing one, make your own copy of another repository (`gh repo fork`), or
copy and send when a copy cannot be made. Review shows the exact commands and any files whose names suggest they hold credentials
(publishing stays blocked until they are acknowledged), and needs the typed repository name; making it public also needs its own
acknowledgement and the two-key confirmation. The run goes through the operations dock, stops at the first failing step and names
it, switches to the chosen account for the work and always puts the previously active account back, and reports the route taken.

Checks: 22 plan, confirmation and publisher checks against a fake runner (no network and no account is touched).
Gaps: no pull-request or release publishing; the device sign-in and real publishing could not be exercised on the headless
desktop (they need a person and an account).
