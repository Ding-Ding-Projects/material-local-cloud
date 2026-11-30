# Base64 toolkit

Encode and decode text and files with the standard, URL-safe and MIME alphabets, with padding on or off and a strict or
lenient decoder. All work is local.

- **Text**: choose the alphabet and the text encoding (UTF-8, UTF-16 LE, Latin-1, ASCII), encode or decode, swap output
  into input, copy, or save the decoded bytes. The byte count and SHA-256 are shown after every operation.
- **File**: stream a file to a Base64 text file in chunks with progress and cancel, or decode a text file to a file on a
  background thread with progress and cancel. A cancelled encode removes its partial output.
- **Data URL**: build a `data:` URL from a file with a chosen MIME type, or parse one and save its bytes.

Strict mode accepts only the alphabet of the chosen variant, exact padding, canonical trailing bits and, for MIME, CRLF line
breaks of at most 76 characters. Lenient mode accepts either alphabet, ignores whitespace and tolerates missing padding.
Errors report the byte offset of the first problem.

## Verification

`dotnet run --project tests/LocalCloud.Features.A -- base64` covers known vectors, round trips for every alphabet, strict and
lenient refusal, MIME line length, data URLs, streamed encoding with hash and cancellation.
