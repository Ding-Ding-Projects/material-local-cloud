# Command palette, context menus and info icons

- `Features/Palette`: `PaletteRegistry` lists every page, service, registered setting and command; fuzzy ranking with
  recents; the dialog has a regex switch (the shared search box). Shortcuts are data (`Gesture`), editable per command on the
  palette page, conflicts are refused, and the key handler really runs them (default `Ctrl+Shift+P`).
- `Features/ContextMenus`: every element gets a menu on right-click or `Shift+F10`/Menu key: text editing for inputs, copy
  for labels, copy name and "What is this?" for named controls, plus lines other features register with `ContextMenuRegistry`.
- `Features/InfoIcons`: `InfoIcon` and `FeatureUi.Setting` give each setting a one-line description and an info popup; the
  switch `info.icons` hides the icons. The explanations page lists and searches every `.help` text.
- Checks: 19 palette/gesture/registry checks. Popups open in their own window, so the context menu popup is verified by
  logic checks, not a capture.
- Gap: resource teleport lists the service catalogue; per-resource teleport needs providers from the service pages
  (`PaletteRegistry.AddProvider`).
