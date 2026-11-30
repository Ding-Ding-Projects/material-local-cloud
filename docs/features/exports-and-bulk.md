# Table exports and bulk actions

## Exports

`TableExporter` writes any table as CSV, TSV, JSON, XML, YAML, Markdown, HTML, XLSX or PDF. `ExportAttach.Button` is a
drop-in Export button: a table gives it a name and a function that returns its headers and rows, and the button offers the
nine formats and a save dialog. The **Table exports** page is the same exporter over pasted or opened CSV/TSV text.

- Cell values are the display text, never a hidden raw value. Equal column names get a numeric suffix so no column is lost.
- XLSX is a real Office Open XML zip (workbook, styles, one worksheet with inline strings and a bold header row).
- XML drops characters that XML 1.0 forbids instead of writing a file no parser accepts. YAML scalars are always double quoted.
- PDF is a small multi-page document in the built-in Helvetica font. It draws printable ASCII only and shows other characters as
  question marks; this is stated on the page. Use XLSX or HTML for full Unicode.

## Bulk actions

`BulkRunner.RunAsync` runs one action over every selected item. A failure is recorded with its reason and the run goes on;
cancelling marks the remaining items skipped, so the summary always accounts for every selected item. `BulkRunner.Select`
implements select all, clear and invert over the items currently shown.

## Gaps

The shell's `ResourceTable` is not edited by this work, so the Export button and the bulk-result summary dialog are not yet
wired into the service tables; they are ready to attach. No hidden-desktop capture yet.

## Verification

`dotnet run --project tests/LocalCloud.Features.A -- exports`.
