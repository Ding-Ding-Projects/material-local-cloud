# Regex builder

Every search field can open its own regular expression builder. The builder keeps a separate pattern, flags,
sample text, replacement, test cases and recent patterns for each owning search, so editing one search never
changes another.

## What it does

- **Test**: pattern, eight .NET flags, sample text, live matches with named and numbered groups, engine used.
- **Test cases**: lines starting with `+` must match and lines starting with `-` must not.
- **Explain**: a tree explanation of the pattern (English only).
- **Replace** and **Split**: previews with group references.
- **Convert**: the pattern as a string or as code for 17 targets (C#, PowerShell, JavaScript, Python, Java, Go, PHP,
  Perl, Ruby, grep, ripgrep and others), with a note when the conversion is lossy.
- **Library**: ready-made patterns and saved patterns (stored in the data folder).
- **History**: saved experiments (pattern, flags, sample, replacement, test cases) and recent patterns.
- **Flavours**: which constructs each regex flavour supports.
- **Diagnose**: static backtracking warnings and measured timings on growing input. The .NET engine exposes no step count and
  the panel says so.

## Boundaries

Every match runs through the bounded engine: the linear-time engine when the pattern allows it, otherwise the backtracking
engine with a per-match timeout, a sample size limit and a total evaluation budget. A catastrophic pattern stops and says so.

## Attaching to a search

`RegexBuilderAttach.Wrap(searchBox, ownerKey, context)` puts the builder button beside a `SearchBox`; applying a pattern
fills the field and switches it to regex mode. The `regex-builder` page is the same builder as a standalone workspace.

## Gaps

Folder search (grep), the replacement-token editor and the visual layout editor from the source builder are present as
logic but have no panel yet. The explanation text is English only.

## Verification

`dotnet run --project tests/LocalCloud.Features.A -- regex`.
