[Русский](README.md) | **English** | [Product page](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/)

# SARAFF DjVuFolio

[![Release](https://img.shields.io/github/v/release/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver?style=flat-square)](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest)
[![Product page](https://img.shields.io/badge/website-SARAFF%20DjVuFolio-2ea44f?style=flat-square)](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/)

DjVu page archiver: images, folders and PDF → `.djvu`, outline management as
an internal file system, scanning, OCR, and extraction with path restoration.

![SARAFF DjVuFolio main window](docs/images/dvufolio-main.webp)

## Download

- [Latest GitHub release](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest) —
  Windows x64 installer, portable ZIP, Linux x64 archive and `SHA256SUMS.txt`.
- [Product page](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/en/) —
  features, screenshots, FAQ and documentation.

## Repository layout

```text
src/
  Saraff.DjVu.Archiver.Core/               domain, tree, manifest, import, extraction
  Saraff.DjVu.Archiver.Composition/        DI composition (Saraff.IoC)
  Saraff.DjVu.Archiver.Pdf/                PDF import/export (PDFium, SkiaSharp)
  Saraff.DjVu.Archiver.Printing/           virtual printer, print inbox and outbound printing
  Saraff.DjVu.Archiver.Printing.Windows/   WinSpool/GDI printing backend for Windows
  Saraff.DjVu.Archiver.Ocr/                OCR (Tesseract) and text layer
  Saraff.DjVu.Archiver.App/                Avalonia 11 UI
  Saraff.DjVu.Archiver.Cli/                CLI dvfolio
  Saraff.DjVu.Archiver.Integration/        shell integration (Windows/Linux)
  Saraff.DjVu.Archiver.VirtualFileSystem/  read-only virtual file system and page cache
  Saraff.DjVu.Archiver.Mounting/           WinFsp (Windows) and FUSE3 (Linux) mount drivers
  Saraff.DjVu.Archiver.Scanning.Twain/     TwainAux provider (Windows)
  Saraff.DjVu.Archiver.Scanning.TwainX/    TwainX provider (Windows/Linux)
  Saraff.DjVu.Archiver.Scanning.Twain.Host/ out-of-process TWAIN host
tests/
  Saraff.DjVu.Archiver.Tests/
docs/
  SARAFF.DjVuFolio-plan.md
  SARAFF.DjVuFolio-user-guide.md
  SARAFF.DjVuFolio-qa-m2.md
  SARAFF.DjVuFolio-qa-m5.md
  RELEASE.md
```

## Requirements

- .NET SDK 10;
- Windows 10/11 x64 or Linux x64;
- for rendering/editing: `libdjvulibre`, the native shim (direct
  bundled/indirect container editor), and DjVuLibre CLI tools (`cjb2`, `c44`,
  `cpaldjvu`, `djvm`, `djvused`) for fallback rebuilding; `dvfolio doctor`
  reports availability;
- for scanning: TWAIN DSM and a scanner driver; the TWAIN Aux host is
  shipped for `net10`/`net8`/`net48` in `x64` and `x86` variants;
- for the virtual disk (optional): WinFsp on Windows (installed separately;
  driver installation requires administrator rights) or `fuse3`
  (`libfuse3.so.3` and `fusermount3`) on x64 Linux; `dvfolio doctor` reports
  availability.

The `Saraff.DjVu` (`0.3.0`) and `Saraff.DjVu.Tiff` (`0.3.0`) libraries are
referenced as NuGet packages; source code lives in the `Saraff.DjVu.NET` repository.

## Build and tests

```text
dotnet build Saraff.DjVu.Archiver.slnx -c Debug
dotnet test tests/Saraff.DjVu.Archiver.Tests -c Debug
```

Tests include integration scenarios with DjVuLibre, PDFium and OCR.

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
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- add out.djvu --pdf input.pdf --at "Документы" --pages 1-5
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- extract out.djvu --out D:\restore --format png
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- profiles list
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- print watch --output D:\Printed --dpi 300
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- print printer install
```

`info` and `test` (archive verification), `plan create|extract` (dry preview),
`mkdir`, `rename`, `move`, `rm`, `ocr`, `export-pdf`, `export-tiff`, `scan`,
`integrate`, `version`, and `help` are also available. Extraction restores
original paths by default; disable this with `--no-restore-paths`, and use
`--dry-run` to preview the extraction plan without writing files (supported
only by `plan` and `extract`). Additional options: `--sort name|date|size`,
`--no-reencode` (copy `.djvu` page container slices verbatim where possible),
`--multipage` and `--sidecar` for extraction, `--keep-extension`,
`--merge-policy merge|replace|suffix` for folder merges; common options
(applied by commands that have the corresponding operation): `--jobs`,
`--temp`, `--log`, `--progress`, `--yes`, `--backup`, `--quiet`, `--verbose`.

Windows CLI build (TwainAux):

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --list --backend twain-aux
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --source 0 --dpi 300 --pixel-type color --output scan.djvu
```

## Virtual disk (mounting)

An archive can be mounted as a read-only disk (Windows) or directory (Linux)
and its internal tree becomes available as a regular file system:

```text
dvfolio mount archive.djvu
dvfolio mount archive.djvu X: --view djvu
dvfolio mount archive.djvu --view original --dpi 300
dvfolio mount archive.djvu --view rendered --format png --dpi 150
dvfolio mount archive.djvu --writable --dpi 300
dvfolio mount archive.djvu --writable --dpi 300 --conflict replace --allow-delete
dvfolio mounts
dvfolio unmount X:
```

- the default `--view djvu` exposes each page as a standalone `.djvu` file
  without re-encoding; `original` keeps source names/extensions (raster pages
  are rendered to the matching format) and `rendered` renders all pages to the
  selected format; the user selects DPI and format for these two modes;
- mounts are read-only by default; writing is opt-in with `--writable`
  (`--view original` and `--dpi` are required): new files (images/TIFF/DjVu)
  are spooled and imported as pages, folders can be created and nodes
  renamed/moved; deletion requires `--allow-delete` and replacing existing
  pages requires `--conflict replace` (default `error`); changes are saved in
  batches (on close/timeout/Flush/unmount) through `ArchiveEditSession` with a
  journal under `%AppData%\SARAFF\DjVuFolio\MountWork` and crash recovery;
  PDF import and editing pages with a PDF source are not supported in this
  mode;
- background `--detach` is not implemented yet; by default Windows picks a free
  drive letter from `Z:` down, Linux mounts under `~/mnt/<archive-stem>`;
- Windows requires WinFsp installed (https://winfsp.dev/), x64 Linux requires
  the `fuse3` package; `dvfolio doctor` reports missing prerequisites;
- the GUI provides Archive → Mount as disk…, a list of active mounts and
  unmounting; a Mount as disk context-menu item is registered for
  `.djvu`/`.djv`; mounts owned by the GUI are unmounted on exit;
- materialized page content is cached under
  `%LocalAppData%\SARAFF\DjVuFolio\MountCache` (Linux:
  `~/.cache/saraff-djvufolio/mount-cache`) with a `--cache-limit` option;
- if the archive changes after mounting, the mount becomes stale (`STALE`) and
  must be remounted; there is no automatic reload.

## Virtual printer (print to DjVu)

Printing from any application is converted to `.djvu` automatically:

```text
dvfolio print printer install
dvfolio print watch --output D:\Printed --dpi 300
dvfolio print watch --archive archive.djvu --at "Printed" --ocr
dvfolio print convert input.pdf --output D:\Printed
dvfolio print printer status
dvfolio print printer uninstall
```

- `print printer install` creates the **SARAFF DjVuFolio** printer: on Windows
  it uses the built-in `Microsoft Print To PDF` driver with a local file port
  `PrintInbox\print.pdf` (UAC confirmation is required); on Linux it installs
  a CUPS `dvfolio` backend and PPD (via `pkexec`, or run as root); on Windows
  the driver writes to a single fixed file, so concurrently submitted jobs may
  overwrite each other — print one job at a time (on Linux every job gets a
  unique name);
- `print watch` monitors the inbox (default `%AppData%\SARAFF\DjVuFolio\PrintInbox`,
  on Linux the user configuration directory) and converts ready PDFs into a
  new archive in `--output` or appends pages to `--archive --at <folder>`;
  `--once` processes current files once, `--keep-source` keeps the source PDFs;
- Settings → Virtual printer enables print receiving and installs/removes the
  printer; when enabled, the GUI starts the receiver on launch; settings are
  stored in `printing.json`;
- failed jobs are moved to `PrintInbox\failed` with a matching `.error.txt`;
  successful jobs are deleted (or stored in `processed`).

## Printing archive pages

Print a selected page, a range (`1-5, 8`), selected nodes, or the whole archive
to a system printer:

```text
dvfolio print pages archive.djvu --pages 1-5,8
dvfolio print pages archive.djvu --node "Documents" --paper A4 --orientation auto --pages-per-sheet 2 --copies 2
dvfolio print pages --list-printers
dvfolio print pages --list-printers --paper-for "Microsoft Print to PDF"
```

- GUI: "Pages → Print…" (`Ctrl+P`), "Print…" in the "More" menu, tree/page
  list context menus, and the full-screen viewer button; the dialog shows a
  sheet preview;
- choose printer, paper format, orientation (auto/portrait/landscape), pages
  per sheet (1/2/4/6/9), and copies (1–99);
- Windows uses a direct WinSpool/GDI backend (`net10.0-windows`); Linux uses
  CUPS (`lp`, `lpstat`, `lpoptions`); missing printers/backends produce a clear
  error, and `dvfolio doctor` reports printing availability;
- GUI printing saves pending edits first; the archive itself is not modified;
  temporary sheet PDFs are deleted after the job, `--keep-pdf <file>` keeps
  the prepared PDF;
- cancel stops preparation or printing between sheets; a job already sent to
  the spooler is not recalled.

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
`--create <path>`, `--create-quick <path>` or `--mount <path>`, and a second
launch forwards the request to the running window. Windows protects the default app choice, so the
default handler is selected via Settings → System integration → Default app or
Windows Settings. On Linux a `.desktop` file with
`image/vnd.djvu;image/vnd.djvu+multipage`, a Dolphin service menu and Nautilus
scripts are created.

## PDF, OCR, PDF export and multipage TIFF

```text
dvfolio create out.djvu --pdf input.pdf --pages 1-10 --dpi 300
dvfolio add archive.djvu --pdf input.pdf --at "Документы" --pages 1-5
dvfolio ocr archive.djvu --pages all --lang rus+eng --min-confidence 60
dvfolio languages list
dvfolio languages add /path/to/deu.traineddata
dvfolio search archive.djvu "text to find" --json
dvfolio export-text archive.djvu book.txt --node "Документы" --page-markers
dvfolio export-pdf archive.djvu out.pdf
dvfolio export-tiff archive.djvu out.tif --node "Документы" --pages 1-5,8
```

- `export-pdf` includes the invisible text layer, archive metadata and
  transfers the archive outline to PDF bookmarks by default; `--no-text`
  exports images only, `--no-outline` disables bookmarks, `--compression`,
  `--quality`, `--rotate` and `--use-page-rotation` control compression and
  page rotation, and `--title`/`--author`/`--subject`/`--keywords`/`--creator`/
  `--producer` override metadata;
- PDF import transfers document metadata (disable with `--no-pdf-metadata`);
  OCR on PDF import and before PDF export runs only with an explicit `--ocr`
  (or the matching UI checkbox), while the separate `dvfolio ocr` command
  remains available;
- OCR supports page/node selection (`--pages`, `--node`), languages
  (`--lang`), a `tessdata` directory (`--tessdata`), a word confidence
  threshold (`--min-confidence`, 0–100), `--no-replace` to skip pages that
  already have text, and a language model manager
  (`dvfolio languages list|add|remove`);
- `search` searches the text layer with optional case sensitivity, whole-word
  mode, node and page scopes; `export-text` writes selected page text as UTF-8
  (optionally with page headers);
- the UI provides an OCR language manager, confidence threshold, text search
  (Ctrl+Shift+F), and text export.

## Features

- creation of bundled DjVu from TIFF (including multipage), PNG/JPEG/BMP/WebP/GIF,
  and PNM;
- folder import modes: single document, one document per file (`per-file`),
  folder mirror (`mirror`), and one document per folder (`per-folder`) — in
  the CLI (`--mode`) and the Create Archive wizard;
- folder and file hierarchy in the manifest (`Saraff_Archiver_Tree`) and
  outline (`NAVM`), including empty folders;
- adding, inserting, renaming, moving, and deleting nodes;
- direct editing of bundled/indirect containers with byte-for-byte copying of
  unchanged pages and indirect structure preservation, including documents
  with a shared `FORM:DJVI` component, plus batched edits via
  `ArchiveEditSession` saved in a single pass;
- drag-and-drop of pages and folders with multi-selection, dropping external
  files and folders;
- extraction to DjVu, TIFF, PNG, JPEG, BMP, WebP with path restoration,
  `--strip-root`/`--flat`, conflict resolution (skip, overwrite, rename), and
  cleanup of partially created files on cancellation;
- multipage TIFF export (`export-tiff` and a UI command);
- PDF import via PDFium (page selection, DPI, password) with PDF metadata
  import (disable with `--no-pdf-metadata`) and existing text layer
  preservation; OCR on import and export runs only on explicit request
  (`--ocr` or the UI checkbox);
- OCR via Tesseract with bundled `rus`/`eng` models, text layer writing,
  confidence threshold, language model manager, and a `tesseract`/`djvused`
  fallback when the native shim is unavailable; text search and text export;
- PDF export via SkiaSharp with an invisible text layer and PDF bookmarks
  from the archive outline (or without them);
- scanning via TwainAux (Windows, out-of-process host) and TwainX
  (Windows/Linux), automatic device capability discovery (DPI, mode, page
  size, brightness/contrast `--page-size`/`--brightness`/`--contrast`, ADF,
  duplex, page limit, driver UI) with unsupported controls disabled and
  TwainAux → TwainX fallback;
- scanner as a source in the Create Archive wizard, scanning into a new
  archive or adding to the current one;
- virtual printer: printing from any application is captured as PDF by the
  receiver (`dvfolio print watch`, UI settings) and automatically packed into
  a new `.djvu` or appended to an existing archive;
- scanned-page preview with rotation, deletion, reordering, and
  brightness/contrast adjustments; cancelling a scan preserves already
  acquired pages;
- Create Archive wizard: files, folders, PDF and scanner; compression profile,
  DPI, hierarchy and root folder;
- asynchronous thumbnails, zoomable preview (Ctrl+wheel), fullscreen page
  viewer, page-number navigation;
- operation progress and cancellation, archive check, environment diagnostics;
- settings in `%AppData%/SARAFF/DjVuFolio/settings.json` (theme, profile/DPI,
  scanning, PDF/OCR, shell integration);
- user compression profiles in `%AppData%/SARAFF/DjVuFolio/profiles.json`
  (editor in "Settings → Profiles...", CLI `profiles`);
- shell integration: context menu for files/folders and `.djvu`/`.djv`
  association (`dvfolio integrate`, installer and UI settings);
- RU/EN UI localization with a language switch in settings; RU/EN documentation
  and bilingual shell integration labels.

## Limitations

- a full rebuild as bundled is used for nonstandard documents and when the
  native shim is missing; Save As copies are always saved as bundled;
- OCR on PDF import and export does not start automatically — it requires an
  explicit `--ocr` (or the UI checkbox);
- OCR bundles only `rus` and `eng`; additional languages are connected via
  `tessdata` (`TESSDATA_PREFIX`, `--tessdata`, the `languages` command, or the
  UI language manager);
- outline editing and extended page properties (DPI/rotation) are not yet in
  the UI;
- the job queue runs operations sequentially with cooperative pause (takes
  effect at the next progress report);
- page size, brightness, and contrast availability during scanning depends on
  TWAIN driver capabilities;
- Windows 11 shows registry verbs under "Show more options"; classic verbs
  receive one item while Linux Dolphin actions pass the whole selection (quick
  create uses the first source).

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
tessdata (Apache-2.0), Leptonica (BSD-2-Clause). Component and license notices
are listed in `THIRD-PARTY-NOTICES.md`; the final distribution must remain
GPL-compatible and include the corresponding notices.
