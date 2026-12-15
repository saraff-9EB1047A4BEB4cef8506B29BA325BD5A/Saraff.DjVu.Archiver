[Русский](README.md) | **English** | [Product page](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/)

# SARAFF DjVuFolio

[![Release](https://img.shields.io/github/v/release/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver?style=flat-square)](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest)
[![Product page](https://img.shields.io/badge/website-SARAFF%20DjVuFolio-2ea44f?style=flat-square)](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/)

DjVu page archiver: images and folders → `.djvu`, outline management as an
internal file system, scanning, and extraction with path restoration.

![SARAFF DjVuFolio main window](docs/images/dvufolio-main.webp)

## Download

- [Latest GitHub release](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest) —
  Windows x64 installer, portable ZIP, Linux x64 archive and `SHA256SUMS.txt`.
- [Product page](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/) —
  features, screenshots, FAQ and documentation.

## Repository layout

```text
src/
  Saraff.DjVu.Archiver.Core/          domain, tree, manifest, import, extraction
  Saraff.DjVu.Archiver.App/           Avalonia 11 UI
  Saraff.DjVu.Archiver.Cli/           CLI dvfolio
  Saraff.DjVu.Archiver.Scanning.Twain/     TwainAux provider (Windows)
  Saraff.DjVu.Archiver.Scanning.TwainX/    TwainX provider (Windows/Linux)
  Saraff.DjVu.Archiver.Scanning.Twain.Host/ out-of-process TWAIN host
tests/
  Saraff.DjVu.Archiver.Tests/
docs/
  SARAFF.DjVuFolio-plan.md
  SARAFF.DjVuFolio-user-guide.md
```

## Requirements

- .NET SDK 10;
- Windows 10/11 x64 or Linux x64;
- for rendering/editing: `libdjvulibre` and DjVuLibre CLI tools
  (`cjb2`, `c44`, `cpaldjvu`, `djvm`, `djvused`); `dvfolio doctor`
  reports availability;
- for scanning: TWAIN DSM and a scanner driver.

The `Saraff.DjVu` and `Saraff.DjVu.Tiff` libraries are referenced as NuGet
packages (`0.2.0`); source code lives in the `Saraff.DjVu.NET` repository.

## Build and tests

```text
dotnet build Saraff.DjVu.Archiver.slnx -c Debug
dotnet test tests/Saraff.DjVu.Archiver.Tests -c Debug
```

## Running the UI

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.App
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.App
```

An archive path can be passed as a command-line argument.

## CLI

```text
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- doctor
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- create out.djvu D:\scans --json
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- tree out.djvu
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- add out.djvu new.tif --at "2024/01"
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- extract out.djvu --out D:\restore --format png
```

Windows CLI build (TwainAux):

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --list --backend twain-aux
```

## Shell integration

Explorer context menu entries (files, folders, folder background, `.djvu`)
and `.djvu`/`.djv` association are registered per user:

```text
dvfolio integrate install
dvfolio integrate status
dvfolio integrate uninstall
dvfolio integrate open-default-apps
```

`--app <path>` overrides the GUI executable path; `--no-context-menu` and
`--no-assoc` toggle individual parts. Menu commands launch the GUI with
`--create <path>` or `--create-quick <path>`, and a second launch forwards the
request to the running window. Windows protects the default app choice, so the
default handler is selected via Settings → System integration → Default app or
Windows Settings. On Linux a `.desktop` file with
`image/vnd.djvu;image/vnd.djvu+multipage`, a Dolphin service menu and Nautilus
scripts are created.

## PDF, OCR, PDF and multipage TIFF export

```text
dvfolio create out.djvu --pdf input.pdf --pages 1-10 --dpi 300
dvfolio add archive.djvu --pdf input.pdf --at "Документы"
dvfolio ocr archive.djvu --pages all --lang rus+eng
dvfolio export-pdf archive.djvu out.pdf --text-layer
dvfolio export-tiff archive.djvu out.tif --node "Документы" --pages 1-5,8
```

## Features

- creation of bundled DjVu from TIFF/PNG/JPEG/BMP/WebP/GIF;
- folder and file hierarchy in the manifest (`Saraff_Archiver_Tree`) and
  outline (`NAVM`);
- adding, inserting, renaming, moving, and deleting nodes;
- extraction to DjVu, TIFF, PNG, JPEG, BMP, WebP with path restoration;
- PDF import via PDFium with existing text layer preservation,
  OCR via Tesseract, PDF export via SkiaSharp, and multipage TIFF export;
- scanning via TwainAux/TwainX;
- asynchronous thumbnails and preview;
- operation progress and cancellation;
- settings in `%AppData%/SARAFF/DjVuFolio/settings.json`;
- user compression profiles in `%AppData%/SARAFF/DjVuFolio/profiles.json`;
- shell integration: context menu for files/folders and `.djvu`/`.djv`
  association (`dvfolio integrate`, installer and UI settings).

## Limitations

- folder modes other than "single document" are not implemented yet;
- PDF/OCR/PDF and multipage TIFF export are available in Core, CLI, and UI;
- OCR requires the native shim or fallback via `djvused` + tessdata;
  `rus` and `eng` languages are bundled; PDF export does not carry the outline;
- user compression profiles are stored in `profiles.json` and edited in
  "Settings → Profiles...";
- cancelling a scan deletes already acquired temporary pages;
- editing a document rebuilds it completely;
- Windows 11 shows registry context-menu verbs under "Show more options";
  multi-selection uses the first source for classic single-item verbs (Linux
  Dolphin actions pass the selection).

## Editions and support

- **Community** — free build under GNU GPL v2. The license permits use for
  any purpose, including commercial; support is provided via GitHub Issues
  with no guaranteed response time.
- **Pro Support** — annual support subscription for organizations: SLA,
  priority fixes, security fixes, deployment artifacts, and closing
  documents. This is a service agreement; the software itself remains under
  GPL, and fixes go into public releases.

Terms, SLA and pricing: [docs/commercial.en.md](docs/commercial.en.md)
(RU: [docs/commercial.md](docs/commercial.md)).
How to reach us: GitHub Issues. Donations are welcome.

## Code signing policy

Code signing is not used due to budget constraints. Builds and the installer
are published unsigned. If the project revisits signing, the primary path is
a renewed SignPath Foundation application after growing public visibility;
commercial CAs are unavailable to applicants from the region. This section
will be updated once signing is enabled.

Releases are built only in GitHub Actions (`v*` tags or `workflow_dispatch`);
download authenticity can be verified using `SHA256SUMS.txt` checksums in
GitHub Releases. Technical details are in `docs/RELEASE.md`.

## Native PDF/OCR dependencies

- PDFium: `pdfium.dll` / `libpdfium.so` (PDFiumCore RID assets);
- Tesseract: `tesseract55.dll`, `leptonica-1.87.0.dll` (Windows) or
  system libraries (Linux);
- OCR models: `tessdata` directory (`eng.traineddata`, `rus.traineddata`)
  next to the application; additional languages via `TESSDATA_PREFIX`
  or `--tessdata`;
- with single-file publish, native libraries must be extracted
  (`IncludeNativeLibrariesForSelfExtract`) or placed next to the executable.

## Publishing

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Runtime win-x64 -Configuration Release
```

Windows/Linux instructions, artifact verification, and smoke tests are in
`docs/RELEASE.md`. Third-party components are listed in
`THIRD-PARTY-NOTICES.md`.

CI (`.github/workflows/ci.yml`) builds the solution and runs tests on
Windows and Linux. Releases are created by a `v*` tag or manually via
`workflow_dispatch` (`.github/workflows/release.yml`): it builds
`SARAFF.DjVuFolio-<version>-win-x64.zip`,
`SARAFF.DjVuFolio-Setup-<version>-x64.exe`,
`SARAFF.DjVuFolio-<version>-linux-x64.tar.gz`, `SHA256SUMS.txt`, and
publishes a GitHub Release.

## License

The project uses GPL components (`Saraff.DjVu`, DjVuLibre), as well as
PDFium (BSD-3-Clause), PDFiumCore/bblanchon (Apache-2.0), TesseractOCR and
tessdata (Apache-2.0), Leptonica (BSD-2-Clause). The final distribution must
include the corresponding notices and be compatible with GPL; legal review
of Apache-2.0 and GPL-2.0-or-later compatibility is required before release.
