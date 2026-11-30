# Motion editor

Every animated element kind (page entry, list stagger, dialog, menu, sheet, toast, tab change, progress, live pulse, hover lift)
has its own card: on or off, duration, delay, stagger, easing (standard, emphasized, spring, linear), distance and scale, a
drawn easing curve and a Play button that runs the real motion service on a sample element. Above them sit the master switch,
a speed multiplier (0.25x to 4x), four ready-made profiles (Calm, Standard, Expressive, Playful), import and export as JSON, and
reset for one kind or everything.

- Reduced motion always wins. When Windows asks for it, or the master switch is off, every duration is zero whatever is set,
  and the page says so.
- Values are validated before use. An imported file is checked whole and applied only if every kind in it is valid; a refused file
  changes nothing and the reason is shown. An out-of-range saved value falls back to that kind's default.
- Values persist in the settings file under `motion.kind.<id>.*`, `motion.master` and `motion.speed`.

## Gaps

- The shell must call `MotionStore.Load(settings)` at start; until the Shell feature seam lands, values are loaded when this page
  opens. The shipped motion service does not yet read scale, so Scale is stored and previewed only through the setting.
- The curve is drawn from the four named easings; custom cubic-bezier editing is not built.
- Defaults are snapshotted the first time the store is used.

Verification: `dotnet run --project tests/LocalCloud.Features.A -- motion`.
