# Virtual disk manager

Looks inside, creates, attaches, detaches and deletes VHD, VHDX and ISO files.

- **Inspect** reads the file header itself, with no Windows call and no elevation: VHD footer (type fixed, dynamic or differencing, virtual size),
  VHDX region and metadata tables (virtual size), and the ISO 9660 volume descriptor (label and size). Unrecognised, empty and missing files are
  reported, never guessed.
- **Create** makes an empty VHD or VHDX with the Windows virtual disk API (`virtdisk.dll`), dynamic or fixed. It validates the path (full local
  path, no network path), extension, size range (3 MB to 2040 GB for VHD, 64 TB for VHDX), 512-byte alignment for VHD, free space for fixed disks,
  and refuses to overwrite an existing file. It only creates the file; it never attaches, initialises or formats anything.
- **Attach and detach** use Windows own PowerShell storage commands, started through the native elevation prompt. The person answers that prompt;
  the app never answers it, and cancelling changes nothing. The command is built only from an existing disk file and the path is quoted as one
  literal so a hostile file name cannot add a command. The result is confirmed by reading the real attached state back without elevation.
- **Delete file** is destructive and goes through the two-key confirmation with the slider. It is refused when the disk is attached or its state
  cannot be read, and only a readable disk file can be deleted.

## Verification

`dotnet run --project tests/LocalCloud.Features.A -- disks` creates a real VHD and VHDX with the Windows API in a temporary folder and reads their
sizes back from the headers, parses hand-built ISO and VHD files, and checks the validation and quoting rules. Attach and detach through the
elevation prompt were not exercised, because answering that prompt belongs to the person, so they are unverified here.

## Gaps

Differencing disks, converting between formats, resizing, and showing the drive letter after attaching are not built.
