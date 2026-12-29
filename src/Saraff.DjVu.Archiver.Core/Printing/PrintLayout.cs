using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Saraff.DjVu.Archiver.Printing;

public enum PrintOrientation {
    Auto,
    Portrait,
    Landscape,
}

public sealed record PaperFormat(
    string Id,
    string Name,
    double WidthMm,
    double HeightMm,
    string? CupsMedia = null) {

    public bool Matches(string? name) {
        if (string.IsNullOrWhiteSpace(name)) {
            return false;
        }
        string trimmed = name!.Trim();
        return string.Equals(this.Id, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(this.Name, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(this.CupsMedia, trimmed, StringComparison.OrdinalIgnoreCase);
    }
}

public static class PaperFormats {

    public static IReadOnlyList<PaperFormat> Standard { get; } = new[] {
        new PaperFormat("A3", "A3", 297, 420, "iso_a3_297x420mm"),
        new PaperFormat("A4", "A4", 210, 297, "iso_a4_210x297mm"),
        new PaperFormat("A5", "A5", 148, 210, "iso_a5_148x210mm"),
        new PaperFormat("B5", "B5", 176, 250, "iso_b5_176x250mm"),
        new PaperFormat("Letter", "Letter", 215.9, 279.4, "na_letter_8.5x11in"),
        new PaperFormat("Legal", "Legal", 215.9, 355.6, "na_legal_8.5x14in"),
    };

    public static PaperFormat A4 => Standard[1];

    public static bool TryFind(string? name, out PaperFormat format) {
        format = A4;
        if (string.IsNullOrWhiteSpace(name)) {
            return false;
        }
        foreach (PaperFormat item in Standard) {
            if (item.Matches(name)) {
                format = item;
                return true;
            }
        }
        return false;
    }

    public static PaperFormat Resolve(string? name, PaperFormat? fallback = null) {
        return TryFind(name, out PaperFormat format) ? format : fallback ?? A4;
    }

    public static PaperFormat FromDimensions(string id, string name, double widthMm, double heightMm) {
        return new PaperFormat(id, name, widthMm, heightMm, id);
    }
}

public sealed record PrintLayoutOptions {
    public PaperFormat Paper { get; set; } = PaperFormats.A4;

    public PrintOrientation Orientation { get; set; } = PrintOrientation.Auto;

    public int PagesPerSheet { get; set; } = 1;

    public double MarginMm { get; set; } = 5;

    public static bool IsSupportedPagesPerSheet(int pagesPerSheet) {
        return pagesPerSheet is 1 or 2 or 4 or 6 or 9;
    }
}

public sealed record PrintLayoutPage(int PageIndex, double WidthMm, double HeightMm);

public sealed record PrintPagePlacement(
    int PageIndex,
    double XMm,
    double YMm,
    double WidthMm,
    double HeightMm);

public sealed record PrintSheet(
    int SheetIndex,
    double WidthMm,
    double HeightMm,
    IReadOnlyList<PrintPagePlacement> Pages);

public static class PrintLayoutEngine {

    public static IReadOnlyList<PrintSheet> Calculate(
        IReadOnlyList<PrintLayoutPage> pages,
        PrintLayoutOptions options) {

        if (pages == null) {
            throw new ArgumentNullException(nameof(pages));
        }
        if (options == null) {
            throw new ArgumentNullException(nameof(options));
        }
        if (!PrintLayoutOptions.IsSupportedPagesPerSheet(options.PagesPerSheet)) {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Поддерживаются 1, 2, 4, 6 или 9 страниц на листе.");
        }
        if (options.Paper == null || options.Paper.WidthMm <= 0 || options.Paper.HeightMm <= 0) {
            throw new ArgumentException("Некорректный формат бумаги.", nameof(options));
        }
        double margin = Math.Max(0, options.MarginMm);
        PaperFormat paper = options.Paper;
        bool? fixedLandscape = options.Orientation switch {
            PrintOrientation.Landscape => true,
            PrintOrientation.Portrait => false,
            _ => options.PagesPerSheet == 1 ? null : false,
        };
        var result = new List<PrintSheet>();
        for (int start = 0; start < pages.Count; start += options.PagesPerSheet) {
            bool landscape;
            if (fixedLandscape is bool fixedValue) {
                landscape = fixedValue;
            } else {
                PrintLayoutPage firstPage = pages[start];
                landscape = firstPage.WidthMm > 0
                    && firstPage.HeightMm > 0
                    && firstPage.WidthMm > firstPage.HeightMm;
            }
            double sheetWidth = landscape ? paper.HeightMm : paper.WidthMm;
            double sheetHeight = landscape ? paper.WidthMm : paper.HeightMm;
            double effectiveMargin = margin * 2 >= sheetWidth || margin * 2 >= sheetHeight ? 0 : margin;
            double usableWidth = sheetWidth - effectiveMargin * 2;
            double usableHeight = sheetHeight - effectiveMargin * 2;
            (int columns, int rows) = GetGrid(options.PagesPerSheet, landscape);
            double cellWidth = usableWidth / columns;
            double cellHeight = usableHeight / rows;
            var placements = new List<PrintPagePlacement>(options.PagesPerSheet);
            for (int slot = 0; slot < options.PagesPerSheet && start + slot < pages.Count; slot++) {
                PrintLayoutPage page = pages[start + slot];
                double sourceWidth = page.WidthMm > 0 ? page.WidthMm : sheetWidth;
                double sourceHeight = page.HeightMm > 0 ? page.HeightMm : sheetHeight;
                double scale = Math.Min(cellWidth / sourceWidth, cellHeight / sourceHeight);
                if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) {
                    scale = 1;
                }
                double width = sourceWidth * scale;
                double height = sourceHeight * scale;
                int column = slot % columns;
                int row = slot / columns;
                double cellX = effectiveMargin + column * cellWidth;
                double cellY = effectiveMargin + row * cellHeight;
                double x = cellX + (cellWidth - width) / 2;
                double y = cellY + (cellHeight - height) / 2;
                placements.Add(new PrintPagePlacement(page.PageIndex, x, y, width, height));
            }
            result.Add(new PrintSheet(result.Count, sheetWidth, sheetHeight, placements));
        }
        return result;
    }

    public static PrintOrientation ResolveOrientation(
        PrintOrientation requested,
        IReadOnlyList<PrintLayoutPage> pages,
        int pagesPerSheet) {

        if (requested != PrintOrientation.Auto) {
            return requested;
        }
        if (pagesPerSheet == 1 && pages != null && pages.Count > 0) {
            PrintLayoutPage first = pages[0];
            if (first.WidthMm > 0 && first.HeightMm > 0 && first.WidthMm > first.HeightMm) {
                return PrintOrientation.Landscape;
            }
        }
        return PrintOrientation.Portrait;
    }

    public static (int Columns, int Rows) GetGrid(int pagesPerSheet, bool landscape) {
        return pagesPerSheet switch {
            1 => (1, 1),
            2 => landscape ? (2, 1) : (1, 2),
            4 => (2, 2),
            6 => landscape ? (3, 2) : (2, 3),
            9 => (3, 3),
            _ => throw new ArgumentOutOfRangeException(nameof(pagesPerSheet)),
        };
    }

    public static string FormatSize(double widthMm, double heightMm) {
        return widthMm.ToString("0.#", CultureInfo.InvariantCulture)
            + "×"
            + heightMm.ToString("0.#", CultureInfo.InvariantCulture)
            + " мм";
    }
}
