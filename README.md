**Русский** | [English](README.en.md) | [Страница продукта](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/)

# SARAFF DjVuFolio

[![Release](https://img.shields.io/github/v/release/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver?style=flat-square)](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest)
[![Product page](https://img.shields.io/badge/website-SARAFF%20DjVuFolio-2ea44f?style=flat-square)](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/)

Архиватор страниц DjVu: графические файлы и папки → `.djvu`, работа с
оглавлением как с внутренней файловой системой, сканирование, извлечение с
восстановлением путей.

![Главное окно SARAFF DjVuFolio](docs/images/dvufolio-main.webp)

## Скачать

- [Последний релиз на GitHub](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest) —
  установщик Windows x64, портативный ZIP, архив Linux x64 и `SHA256SUMS.txt`.
- [Страница продукта](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/) —
  возможности, скриншоты, FAQ и документация.

## Состав репозитория

```text
src/
  Saraff.DjVu.Archiver.Core/          домен, дерево, манифест, импорт, извлечение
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

## Требования

- .NET SDK 10;
- Windows 10/11 x64 или Linux x64;
- для рендера/редактирования: `libdjvulibre` и DjVuLibre CLI
  (`cjb2`, `c44`, `cpaldjvu`, `djvm`, `djvused`); `dvfolio doctor`
  показывает доступность;
- для сканирования: TWAIN DSM и драйвер сканера.

Библиотеки `Saraff.DjVu` и `Saraff.DjVu.Tiff` подключаются из NuGet-пакетов
(`0.2.0`); исходный код — в репозитории `Saraff.DjVu.NET`.

## Сборка и тесты

```text
dotnet build Saraff.DjVu.Archiver.slnx -c Debug
dotnet test tests/Saraff.DjVu.Archiver.Tests -c Debug
```

## Запуск UI

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.App
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.App
```

Можно передать путь к архиву аргументом командной строки.

## CLI

```text
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- doctor
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- create out.djvu D:\scans --json
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- tree out.djvu
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- add out.djvu new.tif --at "2024/01"
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- extract out.djvu --out D:\restore --format png
```

Windows-сборка CLI (TwainAux):

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --list --backend twain-aux
```

## Интеграция с системой

Контекстное меню Проводника (папки, фон папки, изображения, PDF, `.djvu`)
и ассоциация `.djvu`/`.djv` регистрируются в профиле текущего пользователя:

```text
dvfolio integrate install
dvfolio integrate status
dvfolio integrate uninstall
dvfolio integrate open-default-apps
```

- `--app <path>` задаёт путь к `DjVuFolio.exe`/`DjVuFolio`, если его не удалось
  найти рядом с `dvfolio`;
- `--no-context-menu`, `--no-assoc` отключают соответствующую часть;
- пункты меню вызывают GUI с `--create <path>` (мастер создания) или
  `--create-quick <path>` (создать `.djvu` рядом с источником); повторный
  запуск передаёт запрос уже открытому окну;
- Windows 10/11 не позволяют тихо менять приложение по умолчанию: установщик
  и `integrate install` регистрируют ProgID и пункт «Открыть с помощью», а
  назначение по умолчанию выполняется через «Настройки → Интеграция с
  системой → Приложение по умолчанию…»;
- на Linux создаются `.desktop`-файл с `image/vnd.djvu;image/vnd.djvu+multipage`,
  сервисное меню Dolphin и скрипты Nautilus.

## PDF, OCR, экспорт в PDF и многостраничный TIFF

```text
dvfolio create out.djvu --pdf input.pdf --pages 1-10 --dpi 300
dvfolio add archive.djvu --pdf input.pdf --at "Документы"
dvfolio ocr archive.djvu --pages all --lang rus+eng
dvfolio export-pdf archive.djvu out.pdf --text-layer
dvfolio export-tiff archive.djvu out.tif --node "Документы" --pages 1-5,8
```

## Возможности

- создание bundled DjVu из TIFF/PNG/JPEG/BMP/WebP/GIF;
- иерархия папок и файлов в манифесте (`Saraff_Archiver_Tree`) и
  оглавлении `NAVM`;
- добавление, вставка, переименование, перемещение и удаление узлов;
- извлечение в DjVu, TIFF, PNG, JPEG, BMP, WebP с восстановлением путей;
- импорт PDF через PDFium с переносом существующего текстового слоя,
  OCR через Tesseract, экспорт в PDF через SkiaSharp и в многостраничный
  TIFF;
- сканирование через TwainAux/TwainX;
- асинхронные миниатюры и предпросмотр;
- прогресс и отмена операций;
- настройки в `%AppData%/SARAFF/DjVuFolio/settings.json`;
- пользовательские профили сжатия в `%AppData%/SARAFF/DjVuFolio/profiles.json`;
- интеграция с системой: контекстное меню для файлов/папок и ассоциация
  `.djvu`/`.djv` (CLI `dvfolio integrate`, установщик и настройки UI).

## Ограничения

- режимы папки кроме «один документ» пока не реализованы;
- PDF/OCR/экспорт в PDF и многостраничный TIFF доступны в Core, CLI и UI;
- OCR требует native shim или fallback через `djvused` + tessdata;
  поставляются языки `rus` и `eng`; экспорт PDF не переносит оглавление;
- пользовательские профили сжатия хранятся в `profiles.json` и
  редактируются в окне «Настройки → Профили...»;
- отмена сканирования удаляет уже полученные временные страницы;
- при редактировании документ пересобирается целиком;
- Windows 11 показывает пункты реестра в «Показать дополнительные параметры»;
  классические команды получают один элемент, а Linux-действия Dolphin
  передают весь выбор (для быстрого создания берётся первый источник).

## Издания и поддержка

- **Community** — бесплатная сборка под GNU GPL v2. Лицензия разрешает
  использование в любых целях, включая коммерческие; поддержка — через
  GitHub Issues без гарантированного времени ответа.
- **Pro Support** — годовая подписка на поддержку для организаций: SLA,
  приоритетные исправления, security-фиксы, артефакты для развёртывания и
  закрывающие документы. Это договор на услуги; само ПО остаётся под GPL,
  а исправления попадают в публичные релизы.

Условия, SLA и тарифы: [docs/commercial.md](docs/commercial.md)
(EN: [docs/commercial.en.md](docs/commercial.en.md)).
Порядок обращения: GitHub Issues. Донаты приветствуются.

## Code signing policy

Подпись кода не используется по ограничениям бюджета. Сборки и установщик
публикуются без подписи. Если проект вернётся к вопросу, основной путь —
повторная заявка в SignPath Foundation после роста публичной известности;
коммерческие CA недоступны заявителям из региона. После включения подписи
раздел будет обновлён.

Релизы собираются только в GitHub Actions (теги `v*` или `workflow_dispatch`);
подлинность загрузок можно проверить по контрольным суммам `SHA256SUMS.txt`
в GitHub Releases. Технические детали — в `docs/RELEASE.md`.

## Нативные зависимости PDF/OCR

- PDFium: `pdfium.dll` / `libpdfium.so` (RID-ассеты PDFiumCore);
- Tesseract: `tesseract55.dll`, `leptonica-1.87.0.dll` (Windows) или
  системные библиотеки (Linux);
- OCR-модели: каталог `tessdata` (`eng.traineddata`, `rus.traineddata`)
  рядом с приложением; дополнительные языки — через `TESSDATA_PREFIX`
  или `--tessdata`;
- при single-file publish нативные библиотеки должны извлекаться
  (`IncludeNativeLibrariesForSelfExtract`) либо лежать рядом с exe.

## Публикация

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 -Runtime win-x64 -Configuration Release
```

Инструкции для Windows/Linux, проверка артефактов и smoke-тесты — в
`docs/RELEASE.md`. Список сторонних компонентов — в
`THIRD-PARTY-NOTICES.md`.

CI (`.github/workflows/ci.yml`) собирает решение и запускает тесты на
Windows и Linux. Релиз создаётся тегом `v*` или вручную через
`workflow_dispatch` (`.github/workflows/release.yml`): собираются
`SARAFF.DjVuFolio-<version>-win-x64.zip`,
`SARAFF.DjVuFolio-Setup-<version>-x64.exe`,
`SARAFF.DjVuFolio-<version>-linux-x64.tar.gz`, `SHA256SUMS.txt` и
публикуется GitHub Release.

## Лицензия

Проект использует GPL-компоненты (`Saraff.DjVu`, DjVuLibre), а также
PDFium (BSD-3-Clause), PDFiumCore/bblanchon (Apache-2.0), TesseractOCR и
tessdata (Apache-2.0), Leptonica (BSD-2-Clause). Итоговая поставка должна
включать соответствующие уведомления и быть совместимой с GPL; перед
публикацией требуется юридическая проверка совместимости Apache-2.0 и
GPL-2.0-or-later.
