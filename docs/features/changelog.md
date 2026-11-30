# Changelog viewer

Shows what changed, taken from git history and not rewritten: original commit subjects, dated by commit, grouped under the tag
that first contains them, with an "Unreleased" group for commits after the newest tag. Categories (Added, Changed, Fixed, Removed,
Documentation, Other) come from the verb the subject starts with; anything else is "Other" rather than a guess.

- Search uses the shared search field with its regex builder attached (owner `changelog.search`), and composes with a date range.
- Sources: the history of the checkout the app is running from (needs git), or any changelog JSON file in the
  `material-local-cloud/changelog` schema. `ChangelogGit.ToJson` writes that schema so a build step can bundle it.
- Copy a commit id, copy the filtered view as Markdown, or save it as a file. The Markdown states the range, the search and how many
  of the total are shown, and keeps full commit ids as text.

## Gaps

The build step that bundles a generated changelog is not wired (the project file is not edited here); until then an installed app with
no checkout shows an empty-state message with the two ways to load one. Verification:
`dotnet run --project tests/LocalCloud.Features.A -- changelog` (includes reading this checkout real history).
