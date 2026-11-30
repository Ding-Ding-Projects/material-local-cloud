# File converter

Converts many files at once with converters that are built into the app. Nothing is uploaded, nothing is downloaded and no
outside converter program is run.

## Enabled conversions

Text re-encoding (UTF-8, UTF-16, UTF-32, Latin-1, ASCII; a byte order mark is honoured when reading), CSV to JSON, JSON to CSV, JSON
to XML, XML to JSON (DTDs are refused), JSON to YAML, CSV and TSV both ways, JSON formatting and minifying, images
(BMP, JPEG, GIF, TIFF, PNG) to PNG, JPEG, BMP, GIF or TIFF with the Windows imaging codecs (JPEG quality is a setting and
transparency is flattened to white), ZIP and TAR both ways, and gzip and gunzip.

## Not available (listed, disabled, with the reason)

Word-processor documents and PDF, audio and video, HEIC/WebP/AVIF/RAW images, 7z and RAR, spreadsheets to CSV, and Markdown to
HTML or PDF. The page lists each with the reason instead of pretending.

## Queue behaviour

Files are converted one at a time with progress and cancel. Each file succeeds or fails on its own with its own message. Output files
never overwrite an existing file (a numeric suffix is added). Limits: 64 MiB per input; archive conversions refuse entry names that
escape the folder and refuse archives that expand beyond the limit.

## Gaps

Conversions run one file at a time. No hidden-desktop interaction beyond the layout probe. Verification:
`dotnet run --project tests/LocalCloud.Features.A -- converter`.
