# Logo studio

Four built-in presets (cloud, stack, key, hexagon, drawn in the accent colour) or the person's own picture. The picture is framed with fit
(whole picture or fill the square), zoom to 4x, a focal point that chooses which part of a zoomed picture stays, a safe margin and a background
colour, and shown at 128, 64, 32 and 16 pixels before activation. A report lists everything the conversion changes: a small source, cropping,
zoom and an opaque background replacing transparency.

## Safe reading of a picture

The real bytes are checked, never the file name: PNG, JPEG, BMP or single-frame GIF by signature; the claimed extension must match; the header
size is read first so a picture claiming too many pixels (over 8192 per side or 24 million in all) is refused before anything is decoded; a PNG
header checksum mismatch, a header that disagrees with the decoded picture, damaged data and animated GIFs are refused; 5 MB maximum. Nothing is
sent anywhere.

## Activation

Activation writes `logo-<size>.png` for 16 to 512 pixels and a multi-size `logo.ico` (PNG images inside a valid icon directory) into a staging
folder and moves them into place only after all were written. A refused picture or invalid setting changes nothing, and the previous logo stays.
Reset removes the custom logo. Settings persist.

## Gaps

The shell does not yet read the activated logo for the title bar, window icon, installer or update metadata; the files are written to the
`logo` folder of the settings directory for it to consume. No named-colour picker beyond a hex field, and no history entry per change.
Verification: `dotnet run --project tests/LocalCloud.Features.A -- logo`.
