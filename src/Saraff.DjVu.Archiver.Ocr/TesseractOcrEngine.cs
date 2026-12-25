using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TesseractOCR;
using TesseractOCR.Enums;

namespace Saraff.DjVu.Archiver.Ocr;

/// <summary>
/// Recognizes page images with the in-process Tesseract engine.
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine {

    private const int CliTimeoutMilliseconds = 300_000;

    /// <summary>
    /// Recognizes a PNG file.
    /// </summary>
    public OcrPage RecognizePng(
        string pngPath,
        string language = "rus+eng",
        string? tessdataPath = null) {

        if (pngPath == null) {
            throw new ArgumentNullException(nameof(pngPath));
        }
        string dataPath = ResolveTessdata(tessdataPath);
        EnsureLanguages(dataPath, language);
        try {
            return RecognizeInProcess(pngPath, language, dataPath);
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            if (TryRecognizeWithCli(pngPath, language, dataPath, out OcrPage? page)) {
                return page!;
            }
            throw new InvalidOperationException(
                "Встроенный Tesseract не загрузился: " + exception.Message
                + ". Установите системный tesseract (CLI) или зависимости TesseractOCR.",
                exception);
        }
    }

    private static OcrPage RecognizeInProcess(
        string pngPath,
        string language,
        string dataPath) {

        using var engine = new Engine(dataPath, language, EngineMode.Default);
        using TesseractOCR.Pix.Image image = TesseractOCR.Pix.Image.LoadFromFile(pngPath);
        using Page page = engine.Process(image);
        var lines = new List<OcrLine>();
        foreach (TesseractOCR.Layout.Block block in page.Layout) {
            foreach (TesseractOCR.Layout.Paragraph paragraph in block.Paragraphs) {
                foreach (TesseractOCR.Layout.TextLine textLine in paragraph.TextLines) {
                    var words = new List<OcrWord>();
                    foreach (TesseractOCR.Layout.Word word in textLine.Words) {
                        Rect? box = word.BoundingBox;
                        if (box == null || string.IsNullOrWhiteSpace(word.Text)) {
                            continue;
                        }
                        Rect value = box.Value;
                        words.Add(new OcrWord(
                            word.Text,
                            value.X1,
                            value.Y1,
                            Math.Max(1, value.X2 - value.X1),
                            Math.Max(1, value.Y2 - value.Y1),
                            word.Confidence));
                    }
                    if (words.Count != 0) {
                        lines.Add(new OcrLine(words));
                    }
                }
            }
        }
        return new OcrPage(lines);
    }

    private static bool TryRecognizeWithCli(
        string pngPath,
        string language,
        string dataPath,
        out OcrPage? result) {

        result = null;
        try {
            ProcessStartInfo startInfo = CreateCliStartInfo(pngPath, language, dataPath);
            using Process? process = Process.Start(startInfo);
            if (process == null) {
                return false;
            }
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(CliTimeoutMilliseconds)) {
                KillProcess(process);
                CompleteReaderTasks(outputTask, errorTask);
                return false;
            }
            string output = outputTask.GetAwaiter().GetResult();
            _ = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0) {
                return false;
            }
            result = ParseTsv(output);
            return true;
        } catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception
            || exception is IOException
            || exception is InvalidOperationException) {
            return false;
        }
    }

    internal static ProcessStartInfo CreateCliStartInfo(
        string pngPath,
        string language,
        string dataPath) {

        var startInfo = new ProcessStartInfo {
            FileName = "tesseract",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(pngPath);
        startInfo.ArgumentList.Add("stdout");
        startInfo.ArgumentList.Add("-l");
        startInfo.ArgumentList.Add(language);
        startInfo.ArgumentList.Add("--tessdata-dir");
        startInfo.ArgumentList.Add(dataPath);
        startInfo.ArgumentList.Add("tsv");
        startInfo.Environment["OMP_THREAD_LIMIT"] = "1";
        return startInfo;
    }

    private static void KillProcess(Process process) {
        try {
            process.Kill(entireProcessTree: true);
        } catch (InvalidOperationException) {
        } catch (System.ComponentModel.Win32Exception) {
        }
    }

    private static void CompleteReaderTasks(Task<string> output, Task<string> error) {
        try {
            Task.WaitAll(new[] { output, error }, TimeSpan.FromSeconds(5));
        } catch (AggregateException) {
        }
    }

    internal static OcrPage ParseTsv(string tsv) {
        var linesByKey = new Dictionary<string, List<OcrWord>>(StringComparer.Ordinal);
        var order = new List<string>();
        using var reader = new StringReader(tsv);
        reader.ReadLine();
        string? row;
        while ((row = reader.ReadLine()) != null) {
            string[] columns = row.Split('\t');
            if (columns.Length < 12 || columns[0] != "5") {
                continue;
            }
            if (!int.TryParse(columns[6], out int left)
                || !int.TryParse(columns[7], out int top)
                || !int.TryParse(columns[8], out int width)
                || !int.TryParse(columns[9], out int height)
                || !float.TryParse(
                    columns[10],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out float confidence)) {
                continue;
            }
            string text = columns[11].Trim();
            if (text.Length == 0) {
                continue;
            }
            string key = columns[2] + "/" + columns[3] + "/" + columns[4];
            if (!linesByKey.TryGetValue(key, out List<OcrWord>? words)) {
                words = new List<OcrWord>();
                linesByKey[key] = words;
                order.Add(key);
            }
            words.Add(new OcrWord(text, left, top, Math.Max(1, width), Math.Max(1, height), confidence));
        }
        var lines = new List<OcrLine>(order.Count);
        foreach (string key in order) {
            lines.Add(new OcrLine(linesByKey[key]));
        }
        return new OcrPage(lines);
    }

    /// <summary>
    /// Ensures that all requested language model files exist.
    /// </summary>
    public static void EnsureLanguages(string tessdataPath, string language) {
        if (string.IsNullOrWhiteSpace(language)) {
            throw new ArgumentException("Язык OCR не указан.", nameof(language));
        }
        string[] missing = language
            .Split('+', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => item.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(item => !File.Exists(Path.Combine(tessdataPath, item + ".traineddata")))
            .ToArray();
        if (missing.Length != 0) {
            throw new FileNotFoundException(
                "Не найдены языковые модели OCR: "
                + string.Join(", ", missing.Select(item => item + ".traineddata"))
                + " в " + tessdataPath);
        }
    }

    /// <summary>
    /// Resolves the tessdata directory.
    /// </summary>
    public static string ResolveTessdata(string? configuredPath = null) {
        if (!string.IsNullOrWhiteSpace(configuredPath)) {
            if (Directory.Exists(configuredPath)) {
                return configuredPath!;
            }
            throw new DirectoryNotFoundException("Каталог tessdata не найден: " + configuredPath);
        }
        string? environment = System.Environment.GetEnvironmentVariable("TESSDATA_PREFIX");
        if (!string.IsNullOrWhiteSpace(environment) && Directory.Exists(environment)) {
            return environment!;
        }
        string[] candidates = {
            Path.Combine(AppContext.BaseDirectory, "tessdata"),
            Path.Combine(AppContext.BaseDirectory, "..", "tessdata"),
        };
        foreach (string candidate in candidates) {
            string full = Path.GetFullPath(candidate);
            if (Directory.Exists(full)) {
                return full;
            }
        }
        throw new DirectoryNotFoundException(
            "Каталог tessdata не найден. Укажите --tessdata или переменную TESSDATA_PREFIX.");
    }
}
