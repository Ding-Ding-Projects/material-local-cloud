# School mode

One shared record (`%LOCALAPPDATA%\DingDingProjects\shared\school-mode.json`, or the profile folder in probe and capture
runs) holds the on state, the chosen name, a salted PBKDF2 hash of the PIN or password and the off method (secret or Windows
Hello). Every running app re-reads it every two seconds, so turning it on or off anywhere applies live.

- While on: language forced to English with plain tone, personal wording suspended, Cantonese and language commands omitted
  from the palette, saved language and tone restored when it is turned off.
- Turning off needs the secret (two free wrong answers, then 30 s doubling to an hour), or Windows Hello when chosen; an
  unavailable Windows Hello falls back to the secret. Without a secret the mode turns off freely, and the page says it is a
  lock you set for yourself, not security.
- Rename: after renaming only the chosen name appears, including in the tab title.
- Schedule: weekdays and a daily window turn it on by itself and off again only if the schedule turned it on.
- Checks: 28 school and schedule checks. Gaps: the unlock ladder games (feature Locks) are not wired to the off prompt yet;
  funny levels in the shell Settings page are not hidden because that page belongs to the shell.
