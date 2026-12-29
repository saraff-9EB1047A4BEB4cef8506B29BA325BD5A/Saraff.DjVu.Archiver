using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Prints composed sheet PDFs through the CUPS command-line tools.
/// </summary>
public sealed class LinuxCupsPrintBackend : ISystemPrintBackend {

    private static readonly Regex JobIdRegex = new(
        @"request id is\s+(\S+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex MediaDimensionsRegex = new(
        @"(?:^|[_-])(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)(mm|in)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly Func<string, IReadOnlyList<string>, IReadOnlyDictionary<string, string>?, CancellationToken, ProcessResult> _runner;

    public LinuxCupsPrintBackend() {
        this._runner = (fileName, arguments, environment, cancellationToken) =>
            ProcessRunner.Run(fileName, arguments, environment: environment, cancellationToken: cancellationToken);
    }

    internal LinuxCupsPrintBackend(
        Func<string, IReadOnlyList<string>, IReadOnlyDictionary<string, string>?, CancellationToken, ProcessResult> runner) {
        this._runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    public string Name => "cups";

    public bool IsAvailable => this.TryRunCups("lpstat", new[] { "-d" }, out _, out _);

    public string AvailabilityDetail {
        get {
            if (!this.TryRunCups("lpstat", new[] { "-d" }, out ProcessResult result, out string? error)) {
                return error ?? "CUPS (lpstat) недоступен";
            }
            string? defaultPrinter = ParseDefaultPrinter(result.StandardOutput);
            return defaultPrinter == null
                ? "CUPS доступен, принтер по умолчанию не задан"
                : "CUPS доступен, принтер по умолчанию: " + defaultPrinter;
        }
    }

    public IReadOnlyList<PrinterInfo> ListPrinters() {
        ProcessResult result = this.RunRequired("lpstat", new[] { "-a" });
        string? defaultPrinter = null;
        if (this.TryRunCups("lpstat", new[] { "-d" }, out ProcessResult defaultResult, out _)) {
            defaultPrinter = ParseDefaultPrinter(defaultResult.StandardOutput);
        }
        if (result.ExitCode != 0
            && string.IsNullOrWhiteSpace(result.StandardOutput)
            && LooksLikeNoDestinations(result.StandardError)) {
            return Array.Empty<PrinterInfo>();
        }
        if (result.ExitCode != 0) {
            throw new InvalidOperationException(FormatCupsError("lpstat -a", result));
        }
        return ParsePrinters(result.StandardOutput, defaultPrinter);
    }

    public PrinterInfo? GetDefaultPrinter() {
        if (!this.TryRunCups("lpstat", new[] { "-d" }, out ProcessResult result, out _)) {
            return null;
        }
        string? name = ParseDefaultPrinter(result.StandardOutput);
        return string.IsNullOrWhiteSpace(name) ? null : new PrinterInfo(name!, true);
    }

    public IReadOnlyList<PaperFormat> ListPaperFormats(string printerName) {
        if (string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.Standard;
        }
        if (!this.TryRunCups(
            "lpoptions",
            new[] { "-p", printerName, "-l" },
            out ProcessResult result,
            out _)
            || result.ExitCode != 0) {
            return PaperFormats.Standard;
        }
        IReadOnlyList<PaperFormat> parsed = ParsePaperFormats(result.StandardOutput);
        return parsed.Count == 0 ? PaperFormats.Standard : parsed;
    }

    public PaperFormat GetDefaultPaperFormat(string printerName) {
        if (string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.A4;
        }
        if (!this.TryRunCups(
            "lpoptions",
            new[] { "-p", printerName, "-l" },
            out ProcessResult result,
            out _)
            || result.ExitCode != 0) {
            return PaperFormats.A4;
        }
        return ParseDefaultPaperFormat(result.StandardOutput) ?? PaperFormats.A4;
    }

    public PrintBackendResult Print(
        PrintBackendJob job,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        if (job == null) {
            throw new ArgumentNullException(nameof(job));
        }
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new ArchiveProgress("print-spool", 0, 1, "Отправка на принтер " + job.PrinterName));
        IReadOnlyList<string> arguments = BuildLpArguments(job);
        ProcessResult result = this.RunRequired("lp", arguments, cancellationToken);
        if (result.ExitCode != 0) {
            throw new InvalidOperationException(FormatCupsError("lp", result));
        }
        string? jobId = ParseJobId(result.StandardOutput + "\n" + result.StandardError);
        progress?.Report(new ArchiveProgress("print-spool", 1, 1, "Задание отправлено"));
        return new PrintBackendResult(jobId);
    }

    internal static IReadOnlyList<string> BuildLpArguments(PrintBackendJob job) {
        if (job == null) {
            throw new ArgumentNullException(nameof(job));
        }
        var arguments = new List<string> {
            "-d", job.PrinterName,
            "-n", job.Copies.ToString(CultureInfo.InvariantCulture),
            "-t", job.Title,
        };
        string? media = job.Paper.CupsMedia;
        if (!string.IsNullOrWhiteSpace(media)) {
            arguments.Add("-o");
            arguments.Add("media=" + media);
        } else {
            arguments.Add("-o");
            arguments.Add("fit-to-page");
        }
        arguments.Add(job.PdfPath);
        return arguments;
    }

    internal static IReadOnlyList<PrinterInfo> ParsePrinters(string output, string? defaultPrinter) {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string line = rawLine.Trim();
            if (line.Length == 0) {
                continue;
            }
            int space = line.IndexOf(' ');
            string name = space < 0 ? line : line.Substring(0, space);
            if (name.Length == 0 || !seen.Add(name)) {
                continue;
            }
            names.Add(name);
        }
        return names
            .Select(name => new PrinterInfo(
                name,
                string.Equals(name, defaultPrinter, StringComparison.Ordinal)))
            .ToArray();
    }

    internal static string? ParseDefaultPrinter(string output) {
        foreach (string rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string line = rawLine.Trim();
            if (line.Length == 0) {
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon >= 0) {
                string value = line.Substring(colon + 1).Trim();
                if (value.Length != 0) {
                    return value;
                }
                continue;
            }
            if (line.IndexOf("no system default", StringComparison.OrdinalIgnoreCase) >= 0) {
                return null;
            }
            string? token = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(token)) {
                return token;
            }
        }
        return null;
    }

    internal static IReadOnlyList<PaperFormat> ParsePaperFormats(string output) {
        var result = new List<PaperFormat>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) {
                continue;
            }
            string option = line.Substring(0, colon);
            int slash = option.IndexOf('/');
            if (slash > 0) {
                option = option.Substring(0, slash);
            }
            option = option.Trim();
            if (!string.Equals(option, "PageSize", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(option, "media", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            string choices = line.Substring(colon + 1);
            foreach (string rawChoice in choices.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) {
                string choice = rawChoice.Trim().TrimStart('*');
                if (choice.Length == 0) {
                    continue;
                }
                if (TryResolvePaperFormat(choice, out PaperFormat format) && seen.Add(format.Id)) {
                    result.Add(format);
                }
            }
        }
        return result;
    }

    internal static PaperFormat? ParseDefaultPaperFormat(string output) {
        foreach (string rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) {
                continue;
            }
            string option = line.Substring(0, colon);
            int slash = option.IndexOf('/');
            if (slash > 0) {
                option = option.Substring(0, slash);
            }
            option = option.Trim();
            if (!string.Equals(option, "PageSize", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(option, "media", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            foreach (string rawChoice in line.Substring(colon + 1).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)) {
                if (!rawChoice.StartsWith("*", StringComparison.Ordinal)) {
                    continue;
                }
                string choice = rawChoice.TrimStart('*');
                if (TryResolvePaperFormat(choice, out PaperFormat format)) {
                    return format;
                }
            }
        }
        return null;
    }

    private static bool TryResolvePaperFormat(string choice, out PaperFormat format) {
        if (PaperFormats.TryFind(choice, out format)) {
            return true;
        }
        Match match = MediaDimensionsRegex.Match(choice);
        if (match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double width)
            && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double height)
            && width > 0
            && height > 0) {
            if (string.Equals(match.Groups[3].Value, "in", StringComparison.OrdinalIgnoreCase)) {
                width *= 25.4;
                height *= 25.4;
            }
            if (width > height) {
                (width, height) = (height, width);
            }
            format = new PaperFormat(choice, choice, width, height, choice);
            return true;
        }
        format = PaperFormats.A4;
        return false;
    }

    internal static string? ParseJobId(string output) {
        Match match = JobIdRegex.Match(output ?? "");
        return match.Success ? match.Groups[1].Value : null;
    }

    private ProcessResult RunRequired(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();
        try {
            return this._runner(
                fileName,
                arguments,
                new Dictionary<string, string> {
                    ["LC_ALL"] = "C",
                    ["LANG"] = "C",
                },
                cancellationToken);
        } catch (Win32Exception exception) {
            throw new InvalidOperationException(
                "Не удалось запустить " + fileName + " (CUPS): " + exception.Message,
                exception);
        }
    }

    private bool TryRunCups(
        string fileName,
        IReadOnlyList<string> arguments,
        out ProcessResult result,
        out string? error) {

        try {
            result = this._runner(
                fileName,
                arguments,
                new Dictionary<string, string> {
                    ["LC_ALL"] = "C",
                    ["LANG"] = "C",
                },
                CancellationToken.None);
            error = null;
            return true;
        } catch (Win32Exception exception) {
            result = new ProcessResult(-1, "", exception.Message);
            error = "Не найдена команда CUPS: " + fileName;
            return false;
        } catch (InvalidOperationException exception) {
            result = new ProcessResult(-1, "", exception.Message);
            error = exception.Message;
            return false;
        } catch (TimeoutException exception) {
            result = new ProcessResult(-1, "", exception.Message);
            error = exception.Message;
            return false;
        }
    }

    private static bool LooksLikeNoDestinations(string error) {
        return error.Contains("No destinations added", StringComparison.OrdinalIgnoreCase)
            || error.Contains("нет принтеров", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatCupsError(string command, ProcessResult result) {
        string detail = (result.StandardError ?? "").Trim();
        if (detail.Length == 0) {
            detail = (result.StandardOutput ?? "").Trim();
        }
        if (detail.Length == 0) {
            detail = "код " + result.ExitCode.ToString(CultureInfo.InvariantCulture);
        }
        return "Ошибка печати (" + command + "): " + detail;
    }
}
