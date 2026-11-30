# Appearance editor

Theme mode, accent colour, high contrast, density, fonts, and the colour of each of 24 theme elements (backgrounds, text levels, outlines,
accent, status colours, selection and the top bar), with a live contrast check of the pairs that must stay readable (4.5:1 for text, 3:1 for
outlines and status colours) and PASS or FAIL for each. Overrides are validated (`#RRGGBB` or `#RRGGBBAA`), applied at once through the
application resources, and saved. Reset works for one element or everything, and the whole appearance can be exported and imported as JSON.
An import is checked whole and applied only if every part is valid; a refused file changes nothing and the reason is shown. Bad saved values
fall back to the theme colour.

Bare three-letter words such as `bad` are not read as colours; a bare hex value needs six or eight digits, or a leading `#`.

## Gaps

Fonts and density are saved but not applied: the shipped window reads its fonts and spacing from fixed values, so applying them needs the shell
to adopt the appearance settings. The shell re-applies the base theme on a theme change, so overrides are re-applied when this page opens; a shell
call to `AppearancePage.ApplyOverrides` after each theme apply is needed for them to survive other pages. Per-element sets are not yet grouped into
saved named themes. Verification: `dotnet run --project tests/LocalCloud.Features.A -- appearance`.
