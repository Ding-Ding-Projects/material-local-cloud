# Minecraft servers

A local process manager: each server is a folder under the profile (`minecraft/<name>`) with its own jar, `server.properties`, world and
backups. Target: a local process only (no container and no remote host).

- Jar: add one from a file (its SHA-1 is computed and recorded for comparison) or, only when the person turns on the off-by-default
  download switch, load the official version list from Mojang and download a server jar. The list and the download are asked for
  one at a time, the download shows its host, size and SHA-1 first, is checked against the hash the list gives and is discarded on a
  mismatch. Links must be https on the official hosts.
- Java: detected with `java -version` and a configurable path; missing Java is reported, not installed.
- EULA: written as accepted only when the person ticks the box; a server will not start without it.
- Run: memory limit (512 to 65536 MB), start and stop (the game's own `stop` command, then a kill after 30 seconds), uptime, a
  bounded console with a command box (blank and multi-line input refused). A non-zero exit shows as stopped unexpectedly.
- Settings: typed controls for the common `server.properties` keys with range checks; other lines, comments and blank lines are
  kept exactly; the previous file is kept as `.bak`; an all-lines view with search and regex.
- Backups: zip of the world with a recorded SHA-256 (the running server is asked to `save-off` and `save-all flush` first), verify
  on listing, restore only while stopped (the current world is moved aside, never deleted; a changed backup is refused), delete.
- Deleting a server goes through the two-key confirmation.

Checks: 33 properties, version list, hash, launch, backup and process checks, including a stand-in console process and a local
download. Gaps: no mod or plugin flavours, no world generation tools, no Docker or SSH targets, no player or performance
monitoring; a real Minecraft jar was not run (the process is checked with a stand-in).
