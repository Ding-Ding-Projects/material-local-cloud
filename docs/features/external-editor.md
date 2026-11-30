# External editor hand-off

Sends text to the editor the person prefers. The text is written to a private temporary file, the editor opens it, and every save in
the editor is read back into the app. Installed editors are detected (Visual Studio Code, Notepad++, Sublime Text, Notepad); any other
program can be used with its full path and an argument template where `{file}` marks the file.

- No shell is involved: the template is split into arguments and the file path is substituted into one argument, so spaces and shell
  characters in the path cannot add commands.
- A template without `{file}`, a missing program or an unclosed quote is refused with a reason.
- Saves are detected with a file watcher; a file the editor still holds is retried briefly. Stopping removes the temporary file.
- The choice is kept in the settings file.

## Gaps

The page demonstrates the hand-off on a scratch text box; the `ExternalEditor.Open` and `EditSession` API is what other pages call to hand
their own text off, and no existing page uses it yet. Verification: `dotnet run --project tests/LocalCloud.Features.A -- editor`,
which launches a real program that edits the file.
