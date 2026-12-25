# План внедрения Saraff.IoC в качестве DI-контейнера

Статус: реализовано. Composition root добавлен в App и CLI, адаптеры и
регистрации вынесены в `Saraff.DjVu.Archiver.Composition`, CLI создаёт
контейнер лениво и разрешает сервисы по команде, тесты переведены на
тестовый контейнер, добавлены smoke-тесты композиции и CLI-команды с
подменой сервисов через контейнер.

## 1. Цель и границы

- Использовать `Saraff.IoC` 2.0.0 как единый DI-контейнер для точек входа:
  - Avalonia-приложение `src/Saraff.DjVu.Archiver.App`;
  - CLI `src/Saraff.DjVu.Archiver.Cli`;
  - тесты (через тестовый composition root).
- Composition root создаётся на границе приложения/CLI; библиотеки
  `Core`, `Integration`, `Ocr`, `Pdf`, `Printing`, `Scanning.*` не должны
  ссылаться на `Saraff.IoC` и не должны знать о контейнере.
- Сохранить публичные статические API библиотек и поведение CLI/UI:
  существующие статические классы остаются фасадами/утилитами, чтобы не
  ломать тесты и внешних потребителей.
- Не переносить в DI чистые утилиты и глобальное состояние UI:
  `ArchivePathSanitizer`, `DjVuEnvironment`, `DocumentAccess`,
  `ProductVersion`, `NaturalStringComparer`, `TreePrinter`,
  `LocalizationManager` (на первом этапе). Их можно обернуть позже только
  при реальной необходимости подмены в тестах.

## 2. Текущие точки связности

### App

- `src/Saraff.DjVu.Archiver.App/Views/MainWindow.axaml.cs`
  - `AppSettingsService.Load()` вызывается в инициализаторе поля;
  - `new MainWindowViewModel()` создаётся напрямую;
  - `PrintSettingsStore.Load()`, `new PrintJobProcessor(...)`,
    `new PrintInboxWorker(...)` создаются в `StartPrintWatcher`;
  - диалоги (`SettingsWindow`, `CreateArchiveWindow`, `ScanWindow` и др.)
    создаются через `new` и получают зависимости вручную.
- `src/Saraff.DjVu.Archiver.App/ViewModels/MainWindowViewModel.cs`
  - внутри создаются `ArchiveSession` и `JobQueue`;
  - нет конструктора с внедряемыми зависимостями.
- `src/Saraff.DjVu.Archiver.App/Services/ArchiveSession.cs`
  - прямые вызовы статических сервисов: `ArchiveInspector.Read`,
    `ArchiveEditSession.Open`, `ArchiveCreator.Create/CreateBatch`,
    `PdfArchiveService.*`, `ArchiveOcrService.Recognize`,
    `ArchiveTextService.*`, `SkiaPdfExporter.Export`,
    `ArchiveExtractor.Extract`;
  - `CompressionProfileStore.Shared.Get(...)`.
- `src/Saraff.DjVu.Archiver.App/ViewModels/ScanViewModel.cs`
  - выбор `TwainAuxScannerProvider`/`TwainXScannerProvider` зашит в
    `CreateProvider()` и в переключении провайдера;
  - вызов `ScanAcquisitionService.CaptureAsync(...)`.
- `src/Saraff.DjVu.Archiver.App/Views/SettingsWindow.axaml.cs`
  - `CompressionProfileStore.Shared`, `VirtualPrinterManager.CreateDefault()`,
    `AppShellIntegration.Create(...)`, `ShellIntegration.CreateDefault()`,
    `PrintSettingsStore.Load()`.
- `src/Saraff.DjVu.Archiver.App/Views/CreateArchiveWindow.axaml.cs`,
  `ProfilesWindow.axaml.cs` — `CompressionProfileStore.Shared`.
- `src/Saraff.DjVu.Archiver.App/Services/AppSettings.cs` — статический
  `AppSettingsService`.
- `src/Saraff.DjVu.Archiver.App/Services/AppShellIntegration.cs` — статическая
  фабрика `ShellIntegration`.

### CLI

- `src/Saraff.DjVu.Archiver.Cli/Program.cs`
  - статический `Program` с изменяемыми статическими флагами
    `Verbose`, `Quiet`, `ProgressEnabled`, `BackupEnabled`, `LogPath`;
  - прямые вызовы статических сервисов Core/OCR/PDF/Printing/Integration;
  - `new TwainXScannerProvider(...)`, `new TwainAuxScannerProvider(...)`,
    `new PrintJobProcessor(...)`, `new PrintInboxWorker(...)`,
    `VirtualPrinterManager.CreateDefault()`,
    `ShellIntegration.CreateDefault()`;
  - `CompressionProfileStore.Shared` в нескольких командах.

### Библиотеки

- Статические сервисы: `ArchiveInspector`, `ArchiveCreator`, `ArchiveEditor`,
  `ArchiveEditSession.Open`, `ArchiveExtractor`, `ArchiveTextService`,
  `ArchiveOcrService`, `PdfArchiveService`, `SkiaPdfExporter`,
  `MultiPageTiffExporter`, `ScanAcquisitionService`, `ArchiveOutlineService`,
  `ArchiveTester`.
- Уже есть классы/интерфейсы, пригодные для DI:
  `IScannerProvider`, `TesseractOcrEngine`, `ShellIntegration`,
  `VirtualPrinterManager`, `CompressionProfileStore`,
  `PrintJobProcessor`, `PrintInboxWorker`, `ArchiveEditSession`.

### Тесты

- `new MainWindowViewModel()` встречается в `PrintingTests.cs` и
  `Stage5UiInfrastructureTests.cs` (8 мест);
- тесты сканирования создают `ScanReviewViewModel` и провайдеры напрямую;
- тесты используют статические API ядра и `CompressionProfileStore`.

## 3. Целевая архитектура

### 3.1. Проект композиции

Добавить `src/Saraff.DjVu.Archiver.Composition`:

- TFMs: `net10.0;net10.0-windows`;
- `PackageReference Include="Saraff.IoC" Version="2.0.0"`;
- ссылки на `Core`, `Integration`, `Ocr`, `Pdf`, `Printing`,
  `Scanning.TwainX`; условная ссылка на `Scanning.Twain` для
  `net10.0-windows`;
- содержимое:
  - `ArchiverContainer.cs` — создание и регистрация сервисов
    (`Create(ArchiverCompositionOptions? options = null)`), возвращает
    `ServiceContainer`/обёртку;
  - `ArchiverCompositionOptions.cs` — пути настроек, переопределения для
    тестов, флаги платформы;
  - `Registration/*.cs` — отдельные методы регистрации Core, Ocr, Pdf,
    Printing, Integration, Scanning, App/CLI-зависимостей;
  - при необходимости `CompositionException` с понятным сообщением при
    отсутствующей регистрации.
- `App`, `CLI` и тесты ссылаются на `Composition`; `Saraff.IoC` не
  добавляется в остальные библиотеки.

### 3.2. Абстракции для статических сервисов

Чтобы не переписывать ядро целиком и сохранить обратную совместимость,
ввести тонкие интерфейсы-фасады в соответствующих библиотеках, а рядом —
адаптеры, делегирующие в существующую статическую реализацию:

| Интерфейс | Реализация-адаптер | Существующий статический API |
|---|---|---|
| `IArchiveInspector` | `ArchiveInspectorAdapter` | `ArchiveInspector.Read` |
| `IArchiveCreator` | `ArchiveCreatorAdapter` | `ArchiveCreator.Create/CreateBatch` |
| `IArchiveEditor` | `ArchiveEditorAdapter` | `ArchiveEditor.*` |
| `IArchiveEditSessionFactory` | `ArchiveEditSessionFactory` | `ArchiveEditSession.Open` |
| `IArchiveExtractor` | `ArchiveExtractorAdapter` | `ArchiveExtractor.Extract` |
| `IArchiveTextService` | `ArchiveTextServiceAdapter` | `ArchiveTextService.*` |
| `IArchiveTester` | `ArchiveTesterAdapter` | `ArchiveTester.Test` |
| `IOcrEngine` | `TesseractOcrEngine` (реализует интерфейс) | — |
| `IArchiveOcrService` | `ArchiveOcrServiceAdapter` | `ArchiveOcrService.Recognize/MapPage` |
| `IPdfArchiveService` | `PdfArchiveServiceAdapter` | `PdfArchiveService.*` |
| `IPdfExporter` | `SkiaPdfExporterAdapter` | `SkiaPdfExporter.Export` |
| `IMultiPageTiffExporter` | `MultiPageTiffExporterAdapter` | `MultiPageTiffExporter.*` |
| `IScanAcquisitionService` | `ScanAcquisitionServiceAdapter` | `ScanAcquisitionService.CaptureAsync` |
| `IScannerProviderFactory` | `DefaultScannerProviderFactory` | выбор TwainAux/TwainX |
| `IAppSettingsStore` | `AppSettingsStore` | `AppSettingsService.Load/Save` |
| `IPrintSettingsStore` | `PrintSettingsStoreService` | `PrintSettingsStore.Load/Save` |
| `IPrintJobProcessorFactory` | фабрика `PrintJobProcessor` | `new PrintJobProcessor(...)` |
| `IPrintInboxWorkerFactory` | фабрика `PrintInboxWorker` | `new PrintInboxWorker(...)` |
| `IAppDialogService` | `AppDialogService` | создание диалоговых окон |

Примечания:

- Статические классы не удаляются и не меняют сигнатуры; новые
  реализации можно оставить `internal`/публичными адаптерами.
- `ArchiveOcrService` и `SkiaPdfExporter` после внедрения `IOcrEngine`
  получают движок через адаптер; статический фасад сохраняет старое
  поведение для тестов и внешнего API.
- `CompressionProfileStore` — уже обычный класс. В composition root
  регистрируется один экземпляр; использование `CompressionProfileStore.Shared`
  в App/CLI/Printing заменяется внедрённым экземпляром. Для
  `PrintSettings.CreateCreationOptions` добавить перегрузку с параметром
  `CompressionProfileStore` (старую сигнатуру можно сохранить).
- `TesseractOcrEngine.ResolveTessdata/EnsureLanguages` могут остаться
  статическими утилитами; DI нужен для экземпляра движка и подмены в
  тестах.

### 3.3. Регистрации и времени жизни

| Сервис | Время жизни | Регистрация |
|---|---|---|
| `AppSettings` | Singleton | instance, загружается в composition root |
| `PrintSettings` | Singleton | instance/фабрика из `IPrintSettingsStore` |
| `IAppSettingsStore`, `IPrintSettingsStore` | Singleton | путь по умолчанию / из options |
| `CompressionProfileStore` | Singleton | `new CompressionProfileStore(path)` |
| `IArchiveInspector`, `IArchiveCreator`, `IArchiveEditor`, `IArchiveEditSessionFactory` | Singleton | адаптеры |
| `IArchiveExtractor`, `IArchiveTextService`, `IArchiveTester` | Singleton | адаптеры |
| `IOcrEngine` | Singleton или Transient | `TesseractOcrEngine`, без состояния |
| `IArchiveOcrService`, `IPdfArchiveService`, `IPdfExporter`, `IMultiPageTiffExporter` | Singleton | адаптеры с внедрённым `IOcrEngine`/`CompressionProfileStore` |
| `IScanAcquisitionService` | Singleton | адаптер |
| `IScannerProviderFactory` | Singleton | фабрика; TwainAux только под `net10.0-windows`, иначе TwainX |
| `IScannerProvider` | Transient (или через фабрику) | `TwainAuxScannerProvider`/`TwainXScannerProvider`/`FakeScannerProvider` в тестах |
| `ShellIntegration` | Singleton | `ShellIntegration.CreateDefault()` для текущей ОС |
| `ShellIntegrationOptions` (App) | Singleton | `AppShellIntegration.Create(...)` / options |
| `VirtualPrinterManager` | Singleton | `VirtualPrinterManager.CreateDefault()` |
| `ArchiveSession` | Scoped | один экземпляр на окно/документ |
| `JobQueue` | Scoped | один экземпляр на окно |
| `MainWindowViewModel` | Scoped | конструктор с внедрением |
| `MainWindow` | Scoped/Singleton | создаётся фабрикой в `App` после старта Avalonia |
| диалоговые окна и их VM | Transient | через `IAppDialogService`/фабрики |
| `PrintJobProcessor` | Transient | фабрика с параметрами задания |
| `PrintInboxWorker` | Transient | фабрика с `PrintInboxWorkerOptions` |
| `StartupRequest` | Singleton instance | из `Program.InitialRequest` |
| `SingleInstanceCoordinator` | Singleton instance | если получен; освобождение контролирует `App`/`Program` |
| CLI `CliContext` (флаги, logger, progress, backup) | Singleton | создаётся в `CliApplication` |
| CLI command handlers | Transient | внедряются сервисы и `CliContext` |

Общие правила:

- Регистрации по умолчанию делаются в `Composition`; в тестах после них
  применяются переопределения (фабрики/`RegisterInstance`) для фейков.
  Перед использованием проверить семантику переопределения `Saraff.IoC`
  отдельным тестом (последняя регистрация vs `ResolveAll`).
- Контейнер не передаётся в бизнес-логику и не используется как service
  locator. `Resolve` допускается только в composition root и фабриках
  окон/команд.
- `Saraff.IoC` выбирает конструктор с атрибутом `[ServiceRequired]`,
  иначе — безпараметровый. Все конструкторы с зависимостями пометить
  `[ServiceRequired]` и покрыть тестами на разрешение.
- Область (`CreateScope`) создаётся на окно/операцию и освобождается при
  закрытии; `Dispose`/`DisposeAsync` контейнера вызывать при выходе из
  приложения/CLI.

## 4. Этапы работ

### Этап 0. Подключение и проверка контейнера

1. Добавить проект `Composition` в `Saraff.DjVu.Archiver.slnx`, подключить
   `Saraff.IoC` 2.0.0 и ссылки на библиотеки (с учётом `net10.0-windows`).
2. Добавить smoke-тесты контейнера:
   - регистрация/разрешение интерфейса;
   - Singleton vs Scoped vs Transient;
   - фабричная регистрация и переопределение фейком;
   - выбор конструктора с `[ServiceRequired]`;
   - освобождение `IDisposable`/`IAsyncDisposable` сервисов.
3. Обновить `THIRD-PARTY-NOTICES.md` с учётом `Saraff.IoC`
   (LGPL-3.0-or-later) и транзитивных зависимостей.

Критерий: решение собирается для обоих TFM, smoke-тесты зелёные.

### Этап 1. Адаптеры и регистрация сервисов библиотек

1. Добавить интерфейсы-адаптеры из §3.2 в соответствующие библиотеки.
2. Реализовать адаптеры поверх существующих статических API; логику не
   менять.
3. В `Composition` зарегистрировать Core/OCR/PDF/Extraction/Scanning/
   Integration/Printing-сервисы и `CompressionProfileStore`.
4. Добавить перегрузки, принимающие `CompressionProfileStore`, для
   `PrintSettings.CreateCreationOptions` и мест, где сейчас используется
   `Shared` в App/CLI/Printing.
5. Проверить, что `Core` и остальные библиотеки не получили ссылку на
   `Saraff.IoC`.

Критерий: существующие тесты проходят без изменений поведения; новый
composition root разрешает все зарегистрированные сервисы; в App/CLI/
Printing нет обращений к `CompressionProfileStore.Shared`.

### Этап 2. Composition root приложения Avalonia

1. В `Program.Main`:
   - разобрать `StartupRequest` и single-instance как сейчас;
   - создать `ServiceContainer` через `ArchiverContainer.Create(...)`;
   - зарегистрировать `StartupRequest`/`SingleInstanceCoordinator`;
   - передать контейнер в `App` (через свойство/фабрику, без глобального
     service locator в VM);
   - освобождать контейнер при `desktop.Exit`.
2. В `App.OnFrameworkInitializationCompleted` разрешать `MainWindow`
   (или создавать через `IAppDialogService`) и подписывать
   `StartupRequestReceived` как сейчас.
3. `MainWindow`:
   - добавить конструктор с зависимостями (`[ServiceRequired]`):
     `MainWindowViewModel`, `AppSettings`, `IAppSettingsStore`,
     `IPrintSettingsStore`, `IPrintJobProcessorFactory`,
     `IPrintInboxWorkerFactory`, `CompressionProfileStore` и т.п.;
   - убрать инициализатор поля `AppSettingsService.Load()`;
   - загрузку print settings и создание processor/worker выполнять через
     внедрённые сервисы/фабрики;
   - диалоги создавать через `IAppDialogService`/фабрики, передавая нужные
     зависимости.
4. `MainWindowViewModel`:
   - конструктор `[ServiceRequired]` с `ArchiveSession` и `JobQueue`;
   - `MainWindow` больше не делает `new MainWindowViewModel()`.
5. `ArchiveSession`:
   - конструктор с `IArchiveInspector`, `IArchiveCreator`,
     `IArchiveEditSessionFactory`, `IArchiveExtractor`,
     `IArchiveTextService`, `IArchiveOcrService`, `IPdfArchiveService`,
     `IPdfExporter`, `CompressionProfileStore`;
   - заменить прямые статические вызовы на внедрённые зависимости.
6. `ScanViewModel`:
   - конструктор с `AppSettings?` и `IScannerProviderFactory`;
   - убрать `CreateProvider()`/жёсткое создание TwainAux/TwainX; фабрика
     выбирает провайдера по платформе и доступности.
7. `SettingsWindow`, `CreateArchiveWindow`, `ProfilesWindow` и др.:
   - получать `CompressionProfileStore`, `IAppSettingsStore`,
     `IPrintSettingsStore`, `ShellIntegration`, `ShellIntegrationOptions`,
     `VirtualPrinterManager` через конструкторы/фабрики;
   - убрать `Shared` и прямые `CreateDefault()`.
8. Тесты:
   - добавить хелпер `TestContainer.Create(...)` с переопределениями;
   - заменить `new MainWindowViewModel()` в `PrintingTests` и
     `Stage5UiInfrastructureTests` на разрешение из тестового scope;
   - добавить тесты композиции App: разрешение `MainWindowViewModel`,
     `ScanViewModel` с фейковым провайдером, singleton/scoped/transient.

Критерий: приложение запускается, открывает/сохраняет архив,
обрабатывает print inbox, настройки и сканирование; тесты зелёные; в
`App` нет `new MainWindowViewModel`, `new ArchiveSession`, `new JobQueue`,
`CompressionProfileStore.Shared`.

### Этап 3. Composition root CLI

1. Ввести `CliApplication` и `CliContext`:
   - `CliContext` содержит разобранные общие опции (`Quiet`, `Verbose`,
     `ProgressEnabled`, `BackupEnabled`, `LogPath`), `Console`/логгер и
     прогресс;
   - `Main` создаёт контейнер, регистрирует `CliContext`, разрешает
     `CliApplication` и возвращает его код выхода.
2. Преобразовать команды из статических методов `Program` в методы
   `CliApplication`/отдельные handler-классы с внедрением:
   - `IArchiveInspector`, `IArchiveCreator`, `IArchiveEditor`,
     `IArchiveExtractor`, `IArchiveTextService`, `IArchiveTester`,
     `IArchiveOcrService`, `IPdfArchiveService`, `IPdfExporter`,
     `IMultiPageTiffExporter`;
   - `CompressionProfileStore`, `IScannerProviderFactory`,
     `IScanAcquisitionService`, `ShellIntegration`,
     `VirtualPrinterManager`, `IPrintJobProcessorFactory`,
     `IPrintInboxWorkerFactory`.
3. Убрать статические изменяемые поля `Program`; общие опции передавать
   через `CliContext`/параметры.
4. Сохранить текущую обработку исключений и коды возврата
   (`Main`/`CliApplication.Run`).
5. Тесты CLI:
   - smoke-тесты `version`, `help`, `doctor`, `profiles list`;
   - тест с фейковым `IArchiveInspector`/`IArchiveOcrService` для проверки
     внедрения зависимостей;
   - регрессия кодов возврата.

Критерий: `dvfolio` ведёт себя идентично; в `Program`/handler-ах нет
прямых вызовов статических сервисов, кроме чистых утилит; контейнер
создаётся один раз в `Main`.

### Этап 4. Уборка, документация, финальная проверка

1. Проверить отсутствие `CompressionProfileStore.Shared` и
   `AppSettingsService`/`PrintSettingsStore` в App/CLI/Printing.
2. При необходимости пометить старые статические фасады как
   устаревшие, но не удалять без отдельного решения.
3. Обновить `docs/SARAFF.DjVuFolio-plan.md` (раздел архитектуры),
   `README.md`/`README.en.md` при описании структуры проекта,
   `THIRD-PARTY-NOTICES.md`.
4. Финальные проверки:
   - `dotnet build Saraff.DjVu.Archiver.slnx -c Debug` — 0 ошибок,
     0 предупреждений (с учётом `TreatWarningsAsErrors`);
   - `dotnet test tests/Saraff.DjVu.Archiver.Tests` — все тесты;
   - smoke-запуск CLI;
   - ручная проверка запуска App, настроек, сканирования, print watcher.

Критерий готовности: App и CLI используют единый `ServiceContainer`,
новые сервисы внедряются через конструкторы, поведение и коды возврата
не изменились, тесты и сборка зелёные.

## 5. Риски и меры

| Риск | Мера |
|---|---|
| `Saraff.IoC` требует `[ServiceRequired]` на конструкторе с параметрами | Пометить все внедряемые конструкторы и покрыть разрешение тестами |
| Multi-target: Twain доступен только в `net10.0-windows` | `Composition` мультитаргетный, условная ссылка/регистрация Twain; проверить сборку обоих TFM |
| Массовые изменения конструкторов сломают тесты | Сохранить адаптеры/фасады, обновить тесты через `TestContainer`, делать этапами |
| UI-поток и окна | Создавать окна/VM на UI-потоке; не разрешать UI-сервисы из фоновых потоков |
| Двойное освобождение и утечки scope | Явный scope на окно/операцию, `Dispose` контейнера на выходе, проверить `Dispose` сессии |
| Service locator в бизнес-логике | `Resolve` только в composition root и фабриках; зависимости — через конструкторы |
| Изменение поведения при рефакторинге | Адаптеры делегируют существующим реализациям; отдельный шаг на замену статических вызовов |
| Лицензия и транзитивные пакеты | Зафиксировать `Saraff.IoC` 2.0.0 и обновить `THIRD-PARTY-NOTICES.md` |

## 6. Основные изменяемые/добавляемые файлы

- Новый проект: `src/Saraff.DjVu.Archiver.Composition/` (`*.csproj`,
  `ArchiverContainer.cs`, `ArchiverCompositionOptions.cs`,
  `Registration/*.cs`).
- `Saraff.DjVu.Archiver.slnx`.
- Библиотеки: новые файлы абстракций/адаптеров в `Core`, `Ocr`, `Pdf`,
  `Integration`, `Printing`.
- `src/Saraff.DjVu.Archiver.App/Program.cs`,
  `App.axaml.cs`, `Views/MainWindow.axaml.cs`, `Views/SettingsWindow.axaml.cs`,
  `Views/CreateArchiveWindow.axaml.cs`, `Views/ProfilesWindow.axaml.cs`,
  `ViewModels/MainWindowViewModel.cs`, `ViewModels/ScanViewModel.cs`,
  `Services/ArchiveSession.cs`, `Services/AppSettings.cs`,
  `Services/AppShellIntegration.cs`, новые `Services/*Factory*/Dialog*`.
- `src/Saraff.DjVu.Archiver.Cli/Program.cs` и новые
  `CliApplication.cs`, `CliContext.cs`, `Commands/*.cs`.
- `tests/Saraff.DjVu.Archiver.Tests/*` — тестовый composition root и
  обновление конструкторов.
