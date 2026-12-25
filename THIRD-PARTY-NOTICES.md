# Third-party notices

SARAFF DjVuFolio использует следующие сторонние компоненты. Перед
публикацией бинарной поставки необходимо включить полные тексты
соответствующих лицензий и проверить совместимость (особенно GPL-2.0-or-later
и Apache-2.0).

## Основные библиотеки

| Компонент | Назначение | Лицензия |
|---|---|---|
| Saraff.DjVu | Работа с DjVu, native shim | GPL-2.0-or-later |
| Saraff.DjVu.Tiff | TIFF ↔ DjVu | GPL-2.0-or-later |
| DjVuLibre / libdjvulibre | DjVu runtime и утилиты | GPL-2.0-or-later |
| Saraff.Tiff | Чтение/запись TIFF | LGPL |
| Saraff.Twain, Saraff.Twain.Aux | TWAIN на Windows | LGPL-3.0-or-later |
| Saraff.TwainX | TWAIN на Windows/Linux | LGPL |
| Saraff.IoC | DI-контейнер | LGPL-3.0-or-later |
| Avalonia | UI-фреймворк | MIT |
| CommunityToolkit.Mvvm | MVVM | MIT |
| SkiaSharp | Растровые изображения и PDF | MIT |
| PDFiumCore, bblanchon.PDFium | PDFium bindings/native | Apache-2.0 |
| PDFium | Рендер PDF | BSD-3-Clause |
| TesseractOCR | OCR wrapper | Apache-2.0 |
| Tesseract | OCR engine | Apache-2.0 |
| Leptonica | Обработка изображений для Tesseract | BSD-2-Clause |
| tessdata_fast (eng, rus) | Языковые модели OCR | Apache-2.0 |
| Microsoft.Bcl.AsyncInterfaces | Транзитивная зависимость Saraff.IoC | MIT |

## Нативные артефакты

При публикации приложения и CLI необходимо сохранять:

- `runtimes/<rid>/native/libdjvulibre*`, `saraff_djvu_shim*`, `libjpeg*`
  из `Saraff.DjVu`;
- `pdfium.dll` / `libpdfium.so` из PDFiumCore;
- `tesseract55.dll`, `leptonica-1.87.0.dll` (Windows) или
  `libtesseract.so.*`, `libleptonica.so.*` (Linux);
- `tessdata/eng.traineddata`, `tessdata/rus.traineddata`;
- TWAIN Aux host: `hosts/twain-aux/net10`, `net8`, `net48`.

## Примечания

- Приложение распространяется под GPL-2.0-or-later, так как использует
  Saraff.DjVu и DjVuLibre.
- Компоненты Apache-2.0 (PDFiumCore, Tesseract и др.) требуют сохранения
  уведомлений и могут требовать юридической проверки совместимости с
  GPL-2.0-or-later при совместной поставке.
- Для LGPL-компонентов (Saraff.Tiff, Saraff.Twain*, Saraff.IoC) необходимо обеспечить
  возможность замены библиотек и доступность исходного кода в соответствии
  с LGPL.
- Полные тексты лицензий поставляются в NuGet-пакетах и исходных
  репозиториях соответствующих проектов; перед релизом их нужно скопировать
  в дистрибутив.
