# Workspace

Tabs, splits, drag and saved layouts come from a bundled copy of the public `dockview-core`
package. It runs offline in a WebView2 composition control. Application pages stay native WPF and
are placed over the panel rectangles that dockview reports.

- A tab close button asks the native side first, so unsaved work is never closed silently.
- While a tab or splitter is dragged, native panes fade and stop taking input.
- The web layer can load only its own bundled files. Every other address is refused.
- A damaged saved layout is refused and the workspace stays usable.

## Verification

`tests/WorkspaceProbe <folder>` drives the real control and writes `result.json`. On 2026-11-30 it
passed 18 of 18 checks on .NET 10.0.9 at 150% scale.

Not verified yet: 100%, 125% and 200% scale, screen-reader order, and the first web frame, which was
seen one tab behind its native panes.
