# Toy locks, unlock ladder and Support Tickets

`Features/Locks`: six policies (PIN, password, PIN plus password, password plus code, PIN plus code, all three), each lock with
its own credentials (salted PBKDF2 hashes, authenticator secret sealed for the Windows user, single-use recovery codes). A locked
element is really disabled and a click on it opens its own anchored unlock prompt; tabs are locked by page id. The palette,
`Ctrl+Shift+U` and the page list all go through the same `Guard`. Context menu and `Ctrl+Shift+L` open the anchored wizard.
Keypad and manual PIN feed one entry and one attempt. Unlock durations: this action only, 5 minutes, 1 hour, until the app
closes; locks are closed again at launch. Every lock says it is just for fun and names the folder to delete.

`Features/UnlockLadder`: a dish, ten sums, whack-a-mole, then the clock. Every question is graded against a single-use code,
timed rounds cannot be won early, each mole counts once, three waits per rolling hour, and winning clears the wait only (the
failure count and credential are untouched). School mode starts at the sums.

`Features/SupportDesk`: a local ticket desk that advances on a timer; the resolution opens the data folder and never deletes.
The disclosure line is plain at every funny level and in every language. Tickets are searchable, exportable and removable.

Checks: 56 lock, ladder, ticket, RFC 6238 and QR checks. The credential store is a Windows-user-sealed file (DPAPI), not the
Windows Credential Manager. Gaps: locking appearance properties individually (no appearance editor in this app yet); disabled
state is applied by walking named elements about once per layout pass.
