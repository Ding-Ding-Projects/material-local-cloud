# Drawing and annotation

Draw on a blank board or on a picture, modelled on the Drawesome toolset and built natively (no web view, no package).

- **Pens**: Pencil, Pen and Brush thin as the stroke speeds up; Fineliner and Highlighter keep a constant width (the Highlighter is
  translucent); Marker is broad; Fountain pen varies with the direction of travel. Every pen has a shortcut (P, N, F, M, H, B, U), the Eraser is E,
  and each shortcut is shown in the tooltip, the accessible name and the right-click menu. Undo and redo are Ctrl+Z and Ctrl+Y.
- **Eraser**: an area eraser that cuts part of a stroke away, splitting it in two when it hits the middle, and removes a stroke it covers
  completely. Erasing can be undone.
- **Shift** locks a stroke to the nearest of eight directions.
- **Toolbar** changes shape instead of opening panels: tools, a colour palette with a hex field, size sliders, or a minimised disc that shows the
  active tool. Changes use the tab-change motion and are instant under reduced motion.
- **Records**: undo, redo, and Clear behind the two-key confirmation. SVG export of exactly what is shown (erasing included) and PNG export at 1x,
  2x or 3x rendered by the same drawing code as the screen. Strokes are saved as you draw and restored after a restart.
- Everything is local; nothing is uploaded.

## Gaps

Undo history is not saved across a restart (only the strokes are). Touch and pen input arrive as mouse input; pressure is not read. The
chrome takes theme tokens but not the per-element appearance editor or element locks of the shell. Not joined to the export catalogue or local
history. Verification: `dotnet run --project tests/LocalCloud.Features.A -- drawing`, including a PNG rendered and decoded back.
