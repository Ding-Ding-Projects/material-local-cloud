# Presets, guided forms and progress

`Features/BlankEditors`: an editor that opens to nothing offers presets. `EditorDefinition` holds the real defaults once; the
"start from the real defaults" preset and reset are the same action, so they cannot disagree. Each preset lists what it sets;
applying is one recorded history revision and can be undone (previous values are restored, including keys that were unset).
Wired into the scheduled-settings editor (shown while it has no rules) and quiet hours, and listed on the presets page.

`Features/GuidedForms`: a form spec carries suggested valid defaults, one validator per field, inline errors, a clear button on every
text box and a Custom label. The direct form and the one-question-at-a-time wizard call the same validators and the same submit.
The example page saves a quick-open folder for real and says it is an example.

`Features/Progress`: `OperationTracker` refuses a second start of the same key, reports real progress and bounded output, supports
cancel, saves a checkpoint for resumable operations (offered as Resume or Discard after a restart) and shows a dock above the status
bar. A failure shows recovery beside it, with retry and a hand-off text for a coding assistant that names the situation and
forbids force-pushing, rewriting pushed commits, switching or deleting branches, deleting the data folder and discarding changes.
The real operation offered is hashing the profile folder.

Checks: 22 preset, form and operation checks. Gaps: the progress dock is a bottom-centre bar, not inside each dialog that starts an
operation (the operation page shows it where it starts); optional slow phases are modelled for the verify operation only.
