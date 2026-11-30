# App name

The person can rename the app. The new name shows in the title bar text and the window title and is stored with the settings;
the data folder, installer and package ids and update feed stay derived from the shipped name (`AppIdentity.ShippedName`), and
diagnostics still carry `AppIdentity.DiagnosticsName`. A rename or reset is applied at once, is limited to 1 to 80 characters
without control characters, resets to the shipped name in one action and records exactly one revision in the version history.
Check: 9 name checks inside `ScheduleChecks`. Gap: names inside other pages' prose are not yet templated through the name.
