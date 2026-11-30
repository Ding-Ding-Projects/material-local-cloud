# Extension host

An extension is a folder with `extension.json` (id, name, version, entry, optional description, args and permissions; unknown
fields refused) and an entry program. Installing copies and verifies the folder (at most 10 MB and 200 files); every extension is
off until the person enables it, which shows exactly the permissions it asks for and lets any be unticked. It runs out of process
(`.ps1`, `.js`, `.py` through their interpreter, anything else directly, never through a shell) with its own folder as working
directory and a clean environment, and talks JSON-RPC 2.0, one message per line, over standard input and output.

Host to extension: `ext.initialize`, `ext.runCommand`, `ext.shutdown`. Extension to host: `host.notify`, `host.getSetting` (only
names starting `ext.share.`), `host.addCommand`, `host.log`, each only with its permission (`notifications.post`, `settings.read`,
`palette.add`, `log.write`). A missing permission, bad parameters, an unknown method, garbage or an oversize line gets a proper
JSON-RPC error and nothing else happens; an extension that sends more than 60 messages in a second is stopped. Enabled extensions
start with the app and stop when it closes. Checks: 25 manifest, protocol and process checks, including a real PowerShell
extension over stdio and the same extension with no permissions.
Gaps: no signing or publisher trust (the permission review is the only gate); no per-extension settings page.
