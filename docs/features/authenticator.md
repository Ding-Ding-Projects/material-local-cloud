# Authenticator and QR pairing

`Features/Authenticator`: standards-exact RFC 6238 over RFC 4226 (SHA-1, SHA-256, SHA-512, 6 to 8 digits, any period) checked
against the published vectors. Accounts are kept in one file sealed for the Windows user, so issuers and names are protected as
well as secrets. The page shows large grouped codes with a live countdown and a next-code peek, a clock warning when the system
clock is behind this build or years ahead, search, grouping by issuer, reorder, rename, delete (with confirmation) and bulk
delete or backup. Ordinary exports leave secrets out and say so; the encrypted backup (AES-256-GCM, PBKDF2) is the only export
that holds them. Nothing touches the network.

`Features/QrPairing`: the pairing QR is drawn in process (own encoder, white border, black squares in both themes), shown beside
the grouped base32 secret, revealed only on request, and saved only after one current code is typed back. Registration also
accepts an otpauth link, a picture file, the clipboard picture and a camera scan (frames decoded and forgotten).

Checks: 29 authenticator and QR checks, including a drawn QR read back by the picture reader. Gap: the live camera route is
written but cannot be exercised on the headless desktop (no camera), so only its rules and decoder are checked.
