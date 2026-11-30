# Colour tools

Pick any colour with no fixed list: type a hex value, a CSS name, or `rgb()`, `hsl()`, `hsv()`, `cmyk()`, `oklab()` or
`oklch()`, or use the red, green, blue and opacity sliders. The page shows the colour in nine notations with a copy button
each (every translation parses back), a contrast check against any background (WCAG ratio with AA, AAA, large-text and UI
verdicts, over a live text sample), a "make it readable" action that moves lightness in OKLCH until the target ratio is met
while keeping hue and chroma, seven palette types, and saved colours with no limit (stored in the settings file).

A translucent foreground is judged over its background, so the ratio is what is actually seen.

## Gaps

No colour-blindness simulation and no eyedropper. Colour-wheel and gradient controls are not built; sliders and text input are the
controls. Verification: `dotnet run --project tests/LocalCloud.Features.A -- colour` (round trips over 300 random colours,
known WCAG ratios), plus a clean layout probe on a hidden desktop.
