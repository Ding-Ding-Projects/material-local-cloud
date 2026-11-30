# Adding a page

A page is a class that derives from `PageBase` and carries `[Page("id", order, "title.key")]`. The
shell finds every such class at start. Put each page under `src/LocalCloud.Desktop/Pages/<Area>/`
and give it its own strings file named after the page. Nothing else needs editing.

```csharp
[Page("queues", 30, "queues.title", Icon = 0xe9b0, Group = "main")]
public sealed class QueuesPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => QueuesStrings.All;
    public override FrameworkElement Build() => Ui.PageFrame(Loc.T("queues.title"), Loc.T("queues.help"), body);
    public override void Refresh() { /* called when the tab is shown and about every 2 seconds */ }
}
```

## Rules

1. Create new controls inside `Build()`. The shell calls `Build()` again on every language, wording or
   theme-structure change, so never keep an element in a field that survives a rebuild.
2. Every visible string comes from `Loc.T(key)`. Register English and Cantonese text together in
   `Str`; the optional third value is the playful English variant. A page never concatenates a
   translated sentence from pieces.
3. Data that must not be reworded (resource names, ARNs, commands, paths, ids, JSON, logs, service
   names) is shown with `t.Tag = "literal"`. The personal wording engine and the probe both honour it.
4. Colours are dynamic resources only (`Ui.Paint(element, property, "S1")`); never a literal colour.
5. Every button, switch and input has an accessible name (the `Ui` helpers set it).
6. Use `Motion.Enter(element, kind)` for entry animation. It is a no-op under reduced motion.
7. Use `PageContext` for settings, the engine and notifications. A page never reaches into the shell.
8. Override `HasUnsavedWork` and `Discard()` if the page holds edits; the shell asks before closing.
9. Run the probe before pushing: `MaterialLocalCloud.exe --probe <folder>` on a hidden desktop. It
   fails on clipped text, controls outside the window, missing names and wording that skipped the seam.

## Shared controls

`Theme/Ui.cs` provides `PageFrame` (breadcrumbs, `PageHeader`, help line and body; pass a count, an Info
action and header buttons), `Card`, `Action` (styles `Filled`, `Tonal`, `Outlined`, `Quiet`), `IconButton`,
`Switch`, `Segments`, `Input`, `Pill`, `Link` and `Scroll`. `Theme/SearchBox.cs` is the filter field with
regex and case switches. `Theme/Menu.cs` holds `MenuPanel` and `Popups.Show` for menus under a control.

The console controls live in `Theme/Controls/` and take their text from `ControlStrings`:

| Control | Use |
| --- | --- |
| `PageHeader` | Title, count, Info link and page actions. Used by `PageFrame`. |
| `ResourceTable<T>` | Columns (`Column<T>`), filter, sort, paging, checkbox selection, column preferences saved per `prefsKey`, bulk actions (`BulkActions`, `ActionsButton()`), `RefreshButton()`, and `SetItems`, `SetLoading`, `SetError` states. It never calls the engine; the page does. |
| `SplitPanel` | A main area with a resizable details panel below it. `Open(details)` and `Close()`. |
| `KeyValueSummary` | Label and value columns for the selected resource. |
| `Container` | A card with a title, description and actions. |
| `TabStrip` | Underline tabs; each tab builds its content once. |
| `Wizard` | Numbered steps, Back, Next and a final action that returns an error message or null. Show it with `Context.ShowDialog(wizard)`. |
| `Flashbar` | Stacked dismissible messages. |
| `TagEditor` | Editable key and value pairs. |
| `StatusIndicator` | A dot and a word for good, warn, bad, info or stopped. |

A page can supply its own left navigation by overriding `Nav`, `NavSelected` and `NavGo`; call `NavChanged`
when the entries change. Without it the shell lists every page.
