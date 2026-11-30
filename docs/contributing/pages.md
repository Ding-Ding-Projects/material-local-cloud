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

# Adding a feature

A feature is a class under `src/LocalCloud.Desktop/Features/<Name>/` that implements `IFeature` and carries
`[Feature("id")]`. The shell finds every such class at start, creates it and calls `Init(FeatureContext)`. A
feature plugs in without editing any shell file. One feature that throws while starting never stops the others;
its message is kept in `FeatureHost.Failures`.

```csharp
[Feature("example", Order = 50)]
public sealed class ExampleFeature : IFeature, ISettingsSection, ICommandSource, IContextMenuSource, IShellContributor
{
    private FeatureContext _c = null!;
    public void Init(FeatureContext context) => _c = context;
    public IReadOnlyDictionary<string, Str> Strings => ExampleStrings.All;

    public string TitleKey => "example.settings";
    public FrameworkElement Build(PageContext context) => Ui.Switch(Loc.T("example.on"), context.Settings.GetBool(_c.Key("on"), true), v => context.Settings.Set(_c.Key("on"), v));

    public IEnumerable<FeatureCommand> Commands() => [new("example.run", Loc.T("example.run"), null, 0xe037, () => _c.Notify("done"), "Ctrl+Shift+E")];
    public IEnumerable<ContextMenuItem> Items(string surface, object? target) => surface == "requests.row" ? [new(Loc.T("example.copy"), 0xe14d, () => { })] : [];
    public IEnumerable<ShellItem> TitleItems() => [];
    public IEnumerable<ShellItem> StatusItems() => [new("example", "ready", Literal: true)];
}
```

| Seam | What it adds |
| --- | --- |
| `IFeature.Strings` | The feature's English and Cantonese text, registered once. Keep it in a file named after the feature. |
| `ISettingsSection` | A titled card at the end of the Settings page. Rebuilt on language, wording and theme changes. |
| `ICommandSource` | Commands in the palette. A `Shortcut` such as `Ctrl+Shift+L` also runs the command from the keyboard anywhere in the window. `Commands()` is called each time the palette opens, so titles follow the language. |
| `IContextMenuSource` | Entries for a named surface. A page offers a surface with `ContextMenus.Attach(element, "requests.row", () => item)` or `ContextMenus.Show(anchor, surface, target)`. |
| `IShellContributor` | Items in the title bar and the status bar. Call `FeatureContext.ShellChanged()` after they change. |

Settings keys of a feature are `FeatureContext.Key("name")`, which gives `feature.<id>.<name>`, so two features never
collide. A feature uses `FeatureContext` for settings, the engine, notifications, dialogs and the inspector and never
reaches into the shell. All the page rules above (strings, literals, dynamic colours, accessible names, motion,
wording) apply to everything a feature draws.

## Launch switches for checks

`--open-page <id>` opens that page after start. `--engine-data <folder>` points the engine connection at that
data folder without touching saved settings. `--profile <folder>` makes settings, wording, the web layer and (unless `--engine-data` says otherwise) the engine data live under that folder, so a check never touches the real per-user profile. Every check passes it; features read it from `FeatureContext.ProfileFolder`. `--probe <folder>` runs the layout probe; `--probe-wording <file>`
adds the personal-wording seam check over every page; `--probe-dock` runs the probe against the real dockview workspace.

## Navigation groups

`[Page(..., Group = "...")]` puts a page in one of the rail groups: `main`, `build`, `tools`, `customise` or `help`. Group headers fold and unfold and the choice is saved; the group that holds the open page never folds shut. Group titles are `group.<name>` strings in `ShellStrings`.

## Shell hooks for shared controls

`SearchBox.WithBuilder(owner)` returns the field with the full regex builder beside it; use it for every search field, with a stable owner key. `ShellHooks.Context` gives shared controls the window's page context. Appearance (colour overrides, the two typefaces, density), `MotionStore.Load`, the logo from the logo studio and the engine start and failure takeover are applied by the shell at start and after every settings change.
