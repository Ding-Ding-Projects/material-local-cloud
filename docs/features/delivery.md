# Delivery

How Material Local Cloud is built, packaged, released and documented.

## Build entrypoints

`build.bat`, `build-installer.bat` and `download-dependencies.bat` take a fresh Windows 11 PC to a
result. They detect first, install what is missing, refresh the PATH for the same run, verify each
version and pass exit codes through. See [Build from source](../guides/build-from-source.md).

Failure modes: a declined permission prompt falls back to portable downloads; an offline host stops
with the download that failed; a source tree without `src/LocalCloud.Desktop` builds the engine and
command line, and `build-installer.bat` exits with code 3.

## Packaging

Squirrel.Windows 2.0.1, package id `MaterialLocalCloud`, unsigned. The packaging step binds to the
build receipt: if any source file or published file changed after the build, it refuses. A delta
package is made when a previous full package is in `out\releases`.

## Release workflow

`.github/workflows/release.yml` runs on every branch push and on demand, on Windows only. It does
nothing until `src/LocalCloud.Desktop` exists. Then it builds the installer, the documentation and
both companions, creates one normal release with a unique tag on the exact commit, reads the release
back and checks every expected file. Task branches never take the Latest badge. It runs no tests or
lint; those run locally.

## Portable companions

| Program | Purpose |
| --- | --- |
| `MaterialLocalCloudBuild.exe` | Carries the complete source of its commit, checks every file hash on unpack and runs `build.bat`, `build.bat --run` and `build-installer.bat`. |
| `MaterialLocalCloudDocs.exe` | Shows the whole documentation site offline, with search and every article. |

Both are single portable files built with Electron, with context isolation on and Node access off.
Their sources are in `companions/`.

## Documentation website

`website/render.mjs` composes the site from `docs/`, `wiki/`, the README and the roadmap. The site has
guided walkthroughs, a permissions simulator, per-service guides generated from `docs/parity`, a
search bar with an adjacent regex builder, English, Cantonese and bilingual modes, light and dark
themes, a reduced motion setting and a wide-screen tabbed workspace. Walkthroughs and the simulator are
demonstrations and say so. They never run the engine.

## PDF edition

`build/package-docs.ps1` prints every article and wiki page into a phone-size PDF with a tappable table
of contents and working links. The release workflow attaches it.

## Verification state

Verified on the author's PC: `build.bat /s` (self-contained desktop app, engine and command line), the published
app run from a copy outside the repository on a hidden desktop (86 captures, no layout findings), `build-installer.bat /s`
producing a Squirrel.Windows package whose extracted payload was launched the same way, the site at 360 and 1440
pixels in both themes, the PDF's page size, outline and links, and both companions launching on a hidden desktop.
Not verified: installing `Setup.exe` (and so updating), the release workflow on GitHub, and the Pages deployment.
