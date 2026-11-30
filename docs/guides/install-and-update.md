# Install and update

> **Status.** No release exists yet. The installer is built by the release workflow only after the
> desktop app is part of the source. This page describes how it will behave.

## Install

The installer is a standard Squirrel.Windows `Setup.exe`. It installs for the current user, needs no
administrator rights and creates a Start menu entry. It is not code signed, so Windows may show an
unknown-publisher or SmartScreen warning. Check the file's SHA-256 against the release's
`package.json` before running it if you want to be sure.

## Update

The app checks the release feed and downloads a delta package when one is available. It never installs
an update while you have unsaved work, and an update never touches your data folder.

## Uninstall

Use Windows Settings, then Installed apps. Your data stays in
`%LOCALAPPDATA%\MaterialLocalCloud\engine` until you delete that folder.

## Portable companions

Each release also carries two portable programs. Neither needs an installer.

| File | What it is |
| --- | --- |
| `MaterialLocalCloudBuild.exe` | Builds the product from the source it carries. |
| `MaterialLocalCloudDocs.exe` | Reads the complete documentation offline. |

A phone-size PDF of the documentation, `MaterialLocalCloudDocs.pdf`, is attached as well.
