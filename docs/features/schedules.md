# Scheduled settings

Rules lend a setting a value during a daily window on chosen weekdays and dates (windows may pass midnight; higher priority
wins). Settings: language, theme, density, accent, font size, motion and app name. While a rule is active its value shows and the
person's saved choice is kept aside and restored when the rule ends; a change made during a rule wins until it ends; School
mode keeps the language English. A local JSON file can supply the values and is validated as a whole (version 1, known fields
only, bounded size). Checks: 22 rule, apply, override, School mode and file checks.
Gaps: the HTTPS and Home Assistant sources are not built (the rule model has them; the page offers Local and File only);
density and font size are stored (`ui.density`, `acc.fontSize`) and consumed by the accessibility menu.
