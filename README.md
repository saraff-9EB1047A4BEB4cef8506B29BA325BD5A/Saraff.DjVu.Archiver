**Русский** | [English](README.en.md) | [Страница продукта](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/)

# SARAFF DjVuFolio

[![Release](https://img.shields.io/github/v/release/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver?style=flat-square)](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest)
[![Product page](https://img.shields.io/badge/website-SARAFF%20DjVuFolio-2ea44f?style=flat-square)](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/)

Архиватор страниц DjVu: графические файлы, папки и PDF → `.djvu`, работа с
оглавлением как с внутренней файловой системой, сканирование, OCR и
извлечение с восстановлением путей.

![Главное окно SARAFF DjVuFolio](docs/images/dvufolio-main.webp)

## Скачать

- [Последний релиз на GitHub](https://github.com/saraff-9EB1047A4BEB4cef8506B29BA325BD5A/Saraff.DjVu.Archiver/releases/latest) —
  установщик Windows x64, портативный ZIP, архив Linux x64 и `SHA256SUMS.txt`.
- [Страница продукта](https://saraff-9eb1047a4beb4cef8506b29ba325bd5a.github.io/dvfolio/) —
  возможности, скриншоты, FAQ и документация.

## Состав репозитория

```text
src/
  Saraff.DjVu.Archiver.Core/               домен, дерево, манифест, импорт, извлечение
  Saraff.DjVu.Archiver.Composition/        DI-композиция сервисов (Saraff.IoC)
  Saraff.DjVu.Archiver.Pdf/                импорт/экспорт PDF (PDFium, SkiaSharp)
  Saraff.DjVu.Archiver.Printing/           виртуальный принтер, приёмник и исходящая печать
  Saraff.DjVu.Archiver.Printing.Windows/   WinSpool/GDI-бэкенд печати для Windows
  Saraff.DjVu.Archiver.Ocr/                OCR (Tesseract) и текстовый слой
  Saraff.DjVu.Archiver.App/                Avalonia 11 UI
  Saraff.DjVu.Archiver.Cli/                CLI dvfolio
  Saraff.DjVu.Archiver.Integration/        интеграция с системой (Windows/Linux)
  Saraff.DjVu.Archiver.VirtualFileSystem/  read-only виртуальная ФС и кэш страниц
  Saraff.DjVu.Archiver.Mounting/           драйверы WinFsp (Windows) и FUSE3 (Linux)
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

## Требования

- .NET SDK 10;
- Windows 10/11 x64 или Linux x64;
- для рендера/редактирования: `libdjvulibre`, native shim (прямой редактор
  bundled/indirect-контейнера) и DjVuLibre CLI (`cjb2`, `c44`, `cpaldjvu`,
  `djvm`, `djvused`) для fallback-пересборки; `dvfolio doctor` показывает
  доступность;
- для сканирования: TWAIN DSM и драйвер сканера; TWAIN Aux host
  поставляется для `net10`/`net8`/`net48` в вариантах `x64` и `x86`;
- для виртуального диска (опционально): WinFsp на Windows (устанавливается
  отдельно, требует прав администратора при установке драйвера) или `fuse3`
  (`libfuse3.so.3` и `fusermount3`) на Linux x64; `dvfolio doctor` показывает
  доступность.

Библиотеки `Saraff.DjVu` (`0.3.0`) и `Saraff.DjVu.Tiff` (`0.3.0`)
подключаются из NuGet-пакетов; исходный код — в репозитории `Saraff.DjVu.NET`.

## Сборка и тесты

```text
dotnet build Saraff.DjVu.Archiver.slnx -c Debug
dotnet test tests/Saraff.DjVu.Archiver.Tests -c Debug
```

Тесты включают интеграционные сценарии с DjVuLibre, PDFium и OCR.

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
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- add out.djvu --pdf input.pdf --at "Документы" --pages 1-5
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- extract out.djvu --out D:\restore --format png
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- profiles list
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- print watch --output D:\Printed --dpi 300
dotnet run -f net10.0 --project src/Saraff.DjVu.Archiver.Cli -- print printer install
```

Доступны также `info` и `test` (проверка архива), `plan create|extract`
(предпросмотр без записи), `mkdir`, `rename`, `move`, `rm`, `ocr`,
`export-pdf`, `export-tiff`, `scan`, `integrate`, `version` и `help`.
Пути при извлечении восстанавливаются по умолчанию; отключает это опция
`--no-restore-paths`, а `--dry-run` показывает план извлечения без создания
файлов (поддерживается только у `plan` и `extract`). Дополнительно:
`--sort name|date|size`, `--no-reencode` (прямое копирование страниц
`.djvu` из контейнера, где это возможно), `--multipage` и `--sidecar` для
извлечения, `--keep-extension`, `--merge-policy merge|replace|suffix` для
добавления папок; общие опции (применяются в командах, где есть
соответствующая операция): `--jobs`, `--temp`, `--log`, `--progress`,
`--yes`, `--backup`, `--quiet`, `--verbose`.

Windows-сборка CLI (TwainAux):

```text
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --list --backend twain-aux
dotnet run -f net10.0-windows --project src/Saraff.DjVu.Archiver.Cli -- scan --source 0 --dpi 300 --pixel-type color --output scan.djvu
```

## Виртуальный диск (монтирование)

Документ `.djvu` можно подключить как read-only диск (Windows) или каталог
(Linux) и работать с его внутренним деревом как с обычной файловой системой:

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

- основное представление `--view djvu` (по умолчанию) отдаёт каждую страницу
  отдельным `.djvu`-файлом без перекодирования; `original` сохраняет исходные
  имена/расширения (растровые страницы рендерятся в соответствующий формат), а
  `rendered` рендерит все страницы в выбранный формат; DPI и формат для этих
  режимов выбирает пользователь;
- по умолчанию монтирование read-only; запись включается явно `--writable`
  (только с `--view original` и `--dpi`): новые файлы (изображения/TIFF/DjVu)
  пишутся в spool и импортируются страницами, поддерживаются создание папок,
  переименование/перемещение; удаление — только с `--allow-delete`, замена
  существующих страниц — с `--conflict replace` (по умолчанию `error`);
  изменения сохраняются пакетно (по закрытию/таймауту/Flush/отмонтированию)
  через `ArchiveEditSession` с журналом в
  `%AppData%\SARAFF\DjVuFolio\MountWork` и восстановлением после сбоя;
  импорт PDF и правка страниц с исходным PDF в этом режиме не поддерживаются;
- фоновый `--detach` пока не реализован; по умолчанию Windows выбирает
  свободную букву от `Z:` вниз, Linux монтирует в `~/mnt/<имя-архива>`;
- Windows требует установленного WinFsp (https://winfsp.dev/), Linux x64 —
  пакета `fuse3`; при отсутствии зависимостей `dvfolio doctor` подскажет, что
  установить;
- в GUI доступны команда «Архив → Подключить как диск…», список активных
  монтирований и отмонтирование; пункт «Подключить как диск» добавлен в
  контекстное меню `.djvu`/`.djv`; при выходе GUI его монтирования
  освобождаются;
- кэш материализованных страниц хранится в
  `%LocalAppData%\SARAFF\DjVuFolio\MountCache` (Linux:
  `~/.cache/saraff-djvufolio/mount-cache`), лимит задаётся `--cache-limit`;
- если архив изменился после монтирования, монтирование помечается
  устаревшим (`STALE`) и требует перемонтирования — автоматической
  перезагрузки нет.

## Виртуальный принтер (печать в DjVu)

Печать из любого приложения превращается в `.djvu` автоматически:

```text
dvfolio print printer install
dvfolio print watch --output D:\Printed --dpi 300
dvfolio print watch --archive archive.djvu --at "Печать" --ocr
dvfolio print convert input.pdf --output D:\Printed
dvfolio print printer status
dvfolio print printer uninstall
```

- `print printer install` создаёт принтер **SARAFF DjVuFolio**: на Windows
  используется встроенный драйвер `Microsoft Print To PDF` с локальным
  портом-файлом `PrintInbox\print.pdf` (требуется подтверждение UAC), на Linux
  — CUPS backend `dvfolio` и PPD (через `pkexec`, либо запускать от root);
  на Windows драйвер пишет в один фиксированный файл, поэтому задания,
  отправленные одновременно, могут перезаписать друг друга — печатайте по
  одному (на Linux каждое задание получает уникальное имя);
- `print watch` отслеживает папку входящих (по умолчанию
  `%AppData%\SARAFF\DjVuFolio\PrintInbox`, на Linux — в конфигурационном
  каталоге пользователя) и упаковывает готовые PDF в новый архив в `--output`
  или добавляет страницы в `--archive --at <папка>`; `--once` обрабатывает
  текущие файлы разово, `--keep-source` сохраняет исходные PDF;
- в окне «Настройки → Виртуальный принтер» можно включить приём печати и
  установить/удалить принтер; при включённом приёме GUI запускает приёмник
  при старте; настройки хранятся в `printing.json`;
- ошибочные задания переносятся в `PrintInbox\failed` с рядом
  `.error.txt`, успешные — удаляются (или попадают в `processed`).

## Печать страниц архива

Печать выбранной страницы, диапазона (`1-5, 8`), выбранных узлов или всего
архива на системный принтер:

```text
dvfolio print pages archive.djvu --pages 1-5,8
dvfolio print pages archive.djvu --node "Документы" --paper A4 --orientation auto --pages-per-sheet 2 --copies 2
dvfolio print pages --list-printers
dvfolio print pages --list-printers --paper-for "Microsoft Print to PDF"
```

- в GUI: «Страницы → Печать…» (`Ctrl+P`), пункт «Печать…» в меню «Ещё»,
  контекстное меню дерева/списка страниц и кнопка в полноэкранном просмотре;
  диалог показывает предпросмотр листов;
- выбор принтера, формата бумаги, ориентации (авто/книжная/альбомная),
  количества страниц на листе (1/2/4/6/9) и копий (1–99);
- Windows: прямой WinSpool/GDI-бэкенд (`net10.0-windows`); Linux: CUPS
  (`lp`, `lpstat`, `lpoptions`); при отсутствии принтера/бэкенда выводится
  понятная ошибка, `dvfolio doctor` показывает состояние печати;
- перед печатью из GUI отложенные правки сохраняются; архив не изменяется;
  временный PDF с листами удаляется после задания; `--keep-pdf <file>`
  сохраняет подготовленный PDF;
- отмена прерывает подготовку/печать до отправки или между листами; уже
  отправленное в спулер задание не отзывается.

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
- пункты меню вызывают GUI с `--create <path>` (мастер создания),
  `--create-quick <path>` (создать `.djvu` рядом с источником) или
  `--mount <path>` (диалог подключения как диска); повторный запуск передаёт
  запрос уже открытому окну;
- Windows 10/11 не позволяют тихо менять приложение по умолчанию: установщик
  и `integrate install` регистрируют ProgID и пункт «Открыть с помощью», а
  назначение по умолчанию выполняется через «Настройки → Интеграция с
  системой → Приложение по умолчанию…»;
- на Linux создаются `.desktop`-файл с `image/vnd.djvu;image/vnd.djvu+multipage`,
  сервисное меню Dolphin и скрипты Nautilus.

## PDF, OCR, экспорт в PDF и многостраничный TIFF

```text
dvfolio create out.djvu --pdf input.pdf --pages 1-10 --dpi 300
dvfolio add archive.djvu --pdf input.pdf --at "Документы" --pages 1-5
dvfolio ocr archive.djvu --pages all --lang rus+eng --min-confidence 60
dvfolio languages list
dvfolio languages add /path/to/deu.traineddata
dvfolio search archive.djvu "поиск по тексту" --json
dvfolio export-text archive.djvu book.txt --node "Документы" --page-markers
dvfolio export-pdf archive.djvu out.pdf
dvfolio export-tiff archive.djvu out.tif --node "Документы" --pages 1-5,8
```

- `export-pdf` по умолчанию переносит невидимый текстовый слой, метаданные
  архива и оглавление в закладки PDF; `--no-text` экспортирует только
  изображения, `--no-outline` отключает закладки, `--compression`,
  `--quality`, `--rotate` и `--use-page-rotation` управляют сжатием и
  поворотом страниц, а `--title`/`--author`/`--subject`/`--keywords`/
  `--creator`/`--producer` переопределяют метаданные;
- импорт PDF переносит метаданные документа (отключается
  `--no-pdf-metadata`); OCR при импорте PDF и перед экспортом выполняется
  только при явном `--ocr` (или соответствующем флажке в UI), отдельная
  команда `dvfolio ocr` по-прежнему доступна;
- для OCR доступны выбор страниц/узла (`--pages`, `--node`), языки
  (`--lang`), каталог `tessdata` (`--tessdata`), порог уверенности слов
  (`--min-confidence`, 0–100), режим `--no-replace` (пропускать страницы с
  уже существующим текстом) и менеджер языковых моделей
  (`dvfolio languages list|add|remove`);
- `search` ищет по текстовому слою с учётом/без учёта регистра, целых слов,
  узла и страниц; `export-text` сохраняет текст выбранных страниц в UTF-8
  (опционально с заголовками страниц);
- в UI доступны менеджер языков OCR, порог уверенности, поиск по тексту
  (Ctrl+Shift+F) и экспорт текста.

## Возможности

- создание bundled DjVu из TIFF (включая многостраничные), PNG/JPEG/BMP/WebP/GIF
  и PNM;
- режимы импорта папки: один документ, документ на файл (`per-file`),
  зеркало папки (`mirror`) и документ на папку (`per-folder`) — в CLI
  (`--mode`) и мастере создания UI;
- иерархия папок и файлов в манифесте (`Saraff_Archiver_Tree`) и
  оглавлении `NAVM`, включая пустые папки;
- добавление, вставка, переименование, перемещение и удаление узлов;
- прямое редактирование bundled/indirect-контейнера с побайтовым копированием
  неизменённых страниц и сохранением indirect-структуры, включая документы
  с общим компонентом `FORM:DJVI`; пакетные правки через
  `ArchiveEditSession` с одним сохранением;
- drag-and-drop страниц и папок с мультивыбором, приём внешних файлов и папок;
- извлечение в DjVu, TIFF, PNG, JPEG, BMP, WebP с восстановлением путей,
  `--strip-root`/`--flat`, разрешением конфликтов (пропуск, перезапись,
  переименование) и очисткой частично созданных файлов при отмене;
- экспорт в многостраничный TIFF (`export-tiff` и пункт UI);
- импорт PDF через PDFium (выбор страниц, DPI, пароль) с переносом
  метаданных PDF (отключается `--no-pdf-metadata`) и существующего текстового
  слоя; OCR при импорте и экспорте PDF выполняется по явному запросу
  (`--ocr` или флажок в UI);
- OCR через Tesseract с поставляемыми языками `rus`/`eng`, записью
  текстового слоя, порогом уверенности, менеджером языковых моделей,
  fallback через `tesseract`/`djvused` при отсутствии native shim;
  поиск и экспорт текста;
- экспорт в PDF через SkiaSharp с невидимым текстовым слоем и закладками
  из оглавления архива (или без них);
- сканирование через TwainAux (Windows, out-of-process host) и TwainX
  (Windows/Linux), автоматический выбор возможностей устройства (DPI, режим,
  размер страницы, яркость/контраст `--page-size`/`--brightness`/`--contrast`,
  ADF, duplex, лимит страниц, UI драйвера) с блокировкой неподдерживаемых
  параметров и fallback TwainAux → TwainX;
- источник «сканер» в мастере создания архива, сканирование в новый архив
  или добавление в текущий;
- виртуальный принтер: печать из любого приложения в PDF перехватывается
  приёмником (`dvfolio print watch`, настройки UI) и автоматически
  упаковывается в новый `.djvu` или добавляется в существующий архив;
- предпросмотр отсканированных страниц с поворотом, удалением,
  перестановкой и коррекцией яркости/контраста; при отмене сканирования
  сохраняются уже полученные страницы;
- мастер создания: файлы, папки, PDF и сканер; профиль сжатия, DPI,
  иерархия и корневая папка;
- асинхронные миниатюры, предпросмотр с зумом (Ctrl+колесо), полноэкранный
  просмотр страницы, навигация по номеру страницы;
- вкладки «Дерево», «Оглавление» (закладки/цели), «Журнал» и «Очередь» в
  левой панели, «Страницы» и «Свойства» — в средней; поиск по имени в дереве;
  «Скопировать как CLI-команду» для текущего архива/узла;
- очередь заданий с последовательным выполнением, кооперативной паузой/
  возобновлением, отменой, повтором неудачных, логом задания, открытием
  результата и экспортом отчёта; окно очереди и журнала доступно и до
  открытия первого архива;
- undo/redo отложенных правок дерева до сохранения (Ctrl+Z/Ctrl+Y),
  индикатор несохранённых изменений, явное сохранение (Ctrl+S), сохранение
  как отдельной копии без изменения исходного архива (Ctrl+Shift+S),
  горячие клавиши (Ctrl+N/O/S/E, Insert, Delete, F5, Space, +/-, PgUp/PgDn);
- RU/EN-локализация интерфейса с переключением языка в настройках;
- прогресс и отмена операций, проверка архива, диагностика окружения;
- настройки в `%AppData%/SARAFF/DjVuFolio/settings.json` (язык, тема, профиль/DPI,
  сканирование, PDF/OCR, интеграция);
- пользовательские профили сжатия в `%AppData%/SARAFF/DjVuFolio/profiles.json`
  (редактор в окне «Настройки → Профили...», CLI `profiles`);
- интеграция с системой: контекстное меню для файлов/папок, ассоциация
  `.djvu`/`.djv` (CLI `dvfolio integrate`, установщик и настройки UI);
- документация RU/EN и двуязычные подписи системной интеграции.

## Ограничения

- полная пересборка в bundled выполняется для нестандартных документов и при
  отсутствии native shim; копия через «Сохранить как» всегда сохраняется как
  bundled;
- OCR при импорте и экспорте PDF не запускается автоматически — требуется
  явный `--ocr` (или флажок в UI);
- для OCR поставляются только языки `rus` и `eng`; дополнительные языки
  подключаются через `tessdata` (`TESSDATA_PREFIX`, `--tessdata`, команду
  `languages` или менеджер языков в UI);
- в UI пока нет редактирования оглавления и расширенных свойств страниц
  (DPI/поворот);
- очередь заданий выполняет операции последовательно, пауза кооперативная
  (срабатывает на ближайшем отчёте о прогрессе);
- доступность размера страницы, яркости и контраста при сканировании зависит
  от возможностей TWAIN-драйвера;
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
tessdata (Apache-2.0), Leptonica (BSD-2-Clause). Список компонентов и
лицензий — в `THIRD-PARTY-NOTICES.md`; итоговая поставка должна оставаться
совместимой с GPL и включать соответствующие уведомления.
