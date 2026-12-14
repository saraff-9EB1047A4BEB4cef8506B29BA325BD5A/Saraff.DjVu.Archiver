# Сборка и публикация SARAFF DjVuFolio

## Требования

- .NET SDK 10;
- Windows: VC++ Runtime для native shim/Tesseract/PDFium (входит в установщик);
- Linux: системные `libdjvulibre21`, `djvulibre-bin`, `libfontconfig1`,
  `libfreetype6`, `libX11`/Avalonia-зависимости;
  для OCR — либо совместимые зависимости встроенного TesseractOCR, либо
  системный пакет `tesseract-ocr` (+ `tesseract-ocr-rus`, `tesseract-ocr-eng`):
  приложение автоматически использует CLI-fallback, если встроенный
  Tesseract не загрузился.

## Публикация

Windows x64:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 `
  -Runtime win-x64 -Configuration Release
```

Linux x64:

```bash
dotnet publish src/Saraff.DjVu.Archiver.App/Saraff.DjVu.Archiver.App.csproj \
  -c Release -f net10.0 -r linux-x64 --self-contained false \
  -o artifacts/linux-x64/DjVuFolio
dotnet publish src/Saraff.DjVu.Archiver.Cli/Saraff.DjVu.Archiver.Cli.csproj \
  -c Release -f net10.0 -r linux-x64 --self-contained false \
  -o artifacts/linux-x64/dvfolio
```

Для self-contained добавьте `--self-contained true`; для single-file —
`-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`.
Каталог `tessdata` в single-file остаётся рядом с исполняемым файлом.

## CI и GitHub Release

- Push в `master`/`main` и pull request: `.github/workflows/ci.yml`
  выполняет сборку и тесты на `windows-latest` и `ubuntu-24.04`.
- Релиз: push тега `v<version>` (например `v1.0.0`) либо запуск
  `Release` через `workflow_dispatch` с параметром `version`.
  Workflow `.github/workflows/release.yml` тестирует проект, собирает
  Windows/Linux пакеты, Inno Setup установщик, контрольные суммы
  `SHA256SUMS.txt` и создаёт GitHub Release с этими артефактами.
  Параметр `dry_run` запускает сборку и smoke-тесты без создания релиза.
- Локальный аналог публикации с версией:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 `
  -Runtime win-x64 -Configuration Release -Version 1.0.0
```

## Проверка артефактов

В `artifacts/<rid>/DjVuFolio` должны быть:

- `DjVuFolio.dll` / `DjVuFolio` (GUI);
- `tessdata/eng.traineddata`, `tessdata/rus.traineddata`;
- `pdfium.dll` / `libpdfium.so`;
- `tesseract55.dll`, `leptonica-1.87.0.dll` (Windows) либо Linux-аналоги;
- `runtimes/<rid>/native/libdjvulibre*`, `saraff_djvu_shim*`;
- TWAIN Aux host в `hosts/twain-aux/{net10,net8,net48}/x64/`
  (`Saraff.DjVu.Archiver.Scanning.Twain.Host.exe` и `.dll`);
- `README.md`, `USER-GUIDE.md`, `THIRD-PARTY-NOTICES.md`, `LICENSE`.

Smoke-проверки после публикации:

```text
DjVuFolio.exe archive.djvu
dvfolio doctor
dvfolio profiles list
dvfolio create out.djvu --pdf input.pdf --dpi 300
dvfolio ocr out.djvu --lang rus+eng
dvfolio export-pdf out.djvu out.pdf
```

## Установка

### Windows

- Портативная установка без администратора:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\install-windows.ps1 -AddToPath
```

- Inno Setup (если установлен `iscc` из Inno Setup 6):

```text
iscc installer\SARAFF.DjVuFolio.iss
```

Результат: `artifacts\installer\SARAFF.DjVuFolio-Setup-x64.exe`.
Подпись кода не используется по ограничениям бюджета.

### Linux

```bash
tar -xzf SARAFF.DjVuFolio-linux-x64-Release.tar.gz -C SARAFF.DjVuFolio-linux
cd SARAFF.DjVuFolio-linux
sudo ./install-linux.sh
```

Устанавливается в `/opt/saraff-djvufolio`, создаются symlinks
`djvufolio`/`dvfolio` и `.desktop`-файл.

## Лицензии

Перед публикацией включите полные тексты лицензий и проверьте
совместимость GPL-2.0-or-later с Apache-2.0/BSD/LGPL компонентами.
Список компонентов — в `THIRD-PARTY-NOTICES.md`.
