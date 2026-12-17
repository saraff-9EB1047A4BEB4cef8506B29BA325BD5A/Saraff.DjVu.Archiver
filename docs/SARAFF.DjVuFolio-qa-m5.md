# SARAFF DjVuFolio — QA M5

Дата: 2026-12-14.

## Автоматические проверки

```text
dotnet build Saraff.DjVu.Archiver.slnx -c Debug
dotnet test tests/Saraff.DjVu.Archiver.Tests -c Debug
```

- сборка: без ошибок;
- тесты: 62 пройдено;
- M5 покрыт тестами PDF → DjVu → PDF, разреженными страницами,
  DPI-тегом, OCR-текстовым слоем, поиском текста в экспортированном PDF
  через PDFium и отсутствием текста при `--no-text`.

## Проверено

- PDF импортируется через PDFium с выбором DPI и списка страниц;
- экспорт PDF создаёт валидный PDF с изображениями страниц;
- невидимый текстовый слой извлекается PDFium как обычный текст;
- `includeTextLayer=false` даёт PDF без текстового слоя;
- оглавление архива переносится в закладки PDF (иерархия, цели страниц и
  внешние ссылки), `includeOutline=false`/`--no-outline` отключает закладки;
  закладки читаются через PDFium в автотестах;
- OCR добавляет `DjVuPageText` и сохраняет его в архиве;
- `doctor` проверяет PDFium, tessdata, native shim и DjVuLibre.

## Release smoke

- Windows установщик `SARAFF.DjVuFolio-Setup-x64.exe` собран через Inno Setup 6,
  проверена silent install/uninstall, установленный `dvfolio doctor` успешен.
- Опубликованный `artifacts/win-x64/dvfolio` прошёл smoke-сценарий:
  `doctor` → `create` PNG → `tree` → `extract` PNG → `export-pdf` → `ocr`.
- Linux x64 опубликован и проверен в Docker (`mcr.microsoft.com/dotnet/runtime:10.0`)
  с системными зависимостями: `doctor`, `create`, `tree`, `extract`, `export-pdf`,
  `ocr` (через системный `tesseract` CLI-fallback).
- TWAIN Aux host опубликованы для `net10/net8/net48` и `x64/x86`.

## Ограничения

- существующий текстовый слой PDF переносится в DjVu при импорте;
- OCR использует native shim, при его отсутствии — совместимый режим\n  пересборки через single-page и `djvused`;
- новые языки OCR требуют установки/указания tessdata.

## Упаковка

- PDFium: нативные `pdfium.dll` / `libpdfium.so` из RID-ассетов;
- Tesseract: `tesseract55.dll`, `leptonica-1.87.0.dll` (Windows) или
  системные `libtesseract`/`libleptonica` (Linux);
- `tessdata`: `eng.traineddata`, `rus.traineddata` рядом с приложением;
- для single-file publish включить `IncludeNativeLibrariesForSelfExtract`
  либо поставлять нативные файлы рядом с исполняемым файлом;
- включить уведомления PDFium (BSD), PDFiumCore/bblanchon (Apache-2.0),
  TesseractOCR (Apache-2.0), Leptonica (BSD-2-Clause), tessdata (Apache-2.0).
