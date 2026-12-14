using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using PDFiumCore;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Extracts the text layer of a PDF page using PDFium.
/// </summary>
public static class PdfTextLayerExtractor {

    private const double PointsPerInch = 72d;

    /// <summary>
    /// Extracts the text layer of a PDF page.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="dpi">Render DPI used to convert PDF points to pixels.</param>
    /// <param name="password">Optional document password.</param>
    /// <returns>
    /// The extracted page text with bounds in bottom-left pixel coordinates,
    /// or <see langword="null"/> when the page has no extractable text.
    /// </returns>
    public static DjVuPageText? ExtractTextLayer(
        string pdfPath,
        int pageIndex,
        int dpi,
        string? password = null) {

        if (pdfPath == null) {
            throw new ArgumentNullException(nameof(pdfPath));
        }
        if (dpi <= 0) {
            throw new ArgumentOutOfRangeException(nameof(dpi));
        }

        lock (PdfiumRasterizer.Gate) {
            PdfiumRasterizer.EnsureInitialized();
            FpdfDocumentT? document = OpenDocument(pdfPath, password);
            FpdfPageT? page = null;
            FpdfTextpageT? textPage = null;
            try {
                ValidatePageIndex(document, pageIndex);
                page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page == null) {
                    throw new InvalidOperationException("Не удалось загрузить страницу PDF: " + pageIndex);
                }

                int pageWidth = Math.Max(
                    1,
                    (int)Math.Ceiling(fpdfview.FPDF_GetPageWidthF(page) / PointsPerInch * dpi));
                int pageHeight = Math.Max(
                    1,
                    (int)Math.Ceiling(fpdfview.FPDF_GetPageHeightF(page) / PointsPerInch * dpi));

                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null) {
                    return null;
                }

                int count = fpdf_text.FPDFTextCountChars(textPage);
                if (count <= 0) {
                    return null;
                }

                double scale = dpi / PointsPerInch;
                var rawWords = ExtractWords(textPage, count, scale, pageWidth, pageHeight);
                if (rawWords.Count == 0) {
                    return null;
                }

                var lines = GroupLines(rawWords);
                if (lines.Count == 0) {
                    return null;
                }

                return new DjVuPageText(0, 0, pageWidth, pageHeight, lines);
            } finally {
                if (textPage != null) {
                    fpdf_text.FPDFTextClosePage(textPage);
                }
                if (page != null) {
                    fpdfview.FPDF_ClosePage(page);
                }
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    /// <summary>
    /// Checks whether a PDF page contains any extractable text characters.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="password">Optional document password.</param>
    public static bool HasExtractableText(
        string pdfPath,
        int pageIndex,
        string? password = null) {

        if (pdfPath == null) {
            throw new ArgumentNullException(nameof(pdfPath));
        }

        lock (PdfiumRasterizer.Gate) {
            PdfiumRasterizer.EnsureInitialized();
            FpdfDocumentT? document = OpenDocument(pdfPath, password);
            FpdfPageT? page = null;
            FpdfTextpageT? textPage = null;
            try {
                ValidatePageIndex(document, pageIndex);
                page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page == null) {
                    throw new InvalidOperationException("Не удалось загрузить страницу PDF: " + pageIndex);
                }

                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null) {
                    return false;
                }

                int count = fpdf_text.FPDFTextCountChars(textPage);
                for (int i = 0; i < count; i++) {
                    int codePoint = (int)fpdf_text.FPDFTextGetUnicode(textPage, i);
                    if (IsExtractableChar(codePoint)) {
                        return true;
                    }
                }
                return false;
            } finally {
                if (textPage != null) {
                    fpdf_text.FPDFTextClosePage(textPage);
                }
                if (page != null) {
                    fpdfview.FPDF_ClosePage(page);
                }
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    private static FpdfDocumentT OpenDocument(string pdfPath, string? password) {
        FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(pdfPath, password);
        if (document == null) {
            throw new InvalidOperationException(
                "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + pdfPath);
        }
        return document;
    }

    private static void ValidatePageIndex(FpdfDocumentT document, int pageIndex) {
        int pageCount = fpdfview.FPDF_GetPageCount(document);
        if (pageIndex < 0 || pageIndex >= pageCount) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
    }

    private static List<RawWord> ExtractWords(
        FpdfTextpageT textPage,
        int count,
        double scale,
        int pageWidth,
        int pageHeight) {

        var words = new List<RawWord>();
        var builder = new StringBuilder();
        bool hasBox = false;
        double wordLeft = 0;
        double wordRight = 0;
        double wordBottom = 0;
        double wordTop = 0;
        double previousRight = 0;
        double previousHeight = 0;

        for (int i = 0; i < count; i++) {
            int codePoint = (int)fpdf_text.FPDFTextGetUnicode(textPage, i);
            if (codePoint <= 0) {
                FlushWord();
                continue;
            }
            if (IsWhiteSpace(codePoint)) {
                FlushWord();
                continue;
            }
            if (!IsExtractableChar(codePoint)) {
                continue;
            }

            double left = 0;
            double right = 0;
            double bottom = 0;
            double top = 0;
            fpdf_text.FPDFTextGetCharBox(
                textPage,
                i,
                ref left,
                ref right,
                ref bottom,
                ref top);
            if (double.IsNaN(left) || double.IsNaN(right) || double.IsNaN(bottom) || double.IsNaN(top)
                || double.IsInfinity(left) || double.IsInfinity(right)
                || double.IsInfinity(bottom) || double.IsInfinity(top)) {
                continue;
            }

            double x0 = Math.Min(left, right) * scale;
            double x1 = Math.Max(left, right) * scale;
            double y0 = Math.Min(bottom, top) * scale;
            double y1 = Math.Max(bottom, top) * scale;
            if (x1 - x0 <= 0 && y1 - y0 <= 0) {
                continue;
            }

            x0 = Clamp(x0, 0, pageWidth);
            x1 = Clamp(x1, 0, pageWidth);
            y0 = Clamp(y0, 0, pageHeight);
            y1 = Clamp(y1, 0, pageHeight);
            if (x1 <= x0 && y1 <= y0) {
                continue;
            }

            double charHeight = y1 - y0;
            if (hasBox && builder.Length > 0) {
                double referenceHeight = Math.Max(charHeight, previousHeight);
                double gapThreshold = Math.Max(1d, 0.5 * referenceHeight);
                double gap = x0 - previousRight;
                if (gap > gapThreshold) {
                    FlushWord();
                }
            }

            AppendCodePoint(builder, codePoint);
            if (!hasBox) {
                wordLeft = x0;
                wordRight = x1;
                wordBottom = y0;
                wordTop = y1;
                hasBox = true;
            } else {
                wordLeft = Math.Min(wordLeft, x0);
                wordRight = Math.Max(wordRight, x1);
                wordBottom = Math.Min(wordBottom, y0);
                wordTop = Math.Max(wordTop, y1);
            }
            previousRight = x1;
            previousHeight = charHeight;
        }
        FlushWord();

        return words;

        void FlushWord() {
            if (hasBox && builder.Length > 0) {
                int x = ClampToInt(Math.Floor(wordLeft), pageWidth);
                int y = ClampToInt(Math.Floor(wordBottom), pageHeight);
                int rightInt = ClampToInt(Math.Ceiling(wordRight), pageWidth);
                int topInt = ClampToInt(Math.Ceiling(wordTop), pageHeight);
                if (rightInt <= x) {
                    rightInt = Math.Min(pageWidth, x + 1);
                }
                if (topInt <= y) {
                    topInt = Math.Min(pageHeight, y + 1);
                }
                int width = rightInt - x;
                int height = topInt - y;
                if (width > 0 && height > 0) {
                    words.Add(new RawWord(
                        builder.ToString(),
                        x,
                        y,
                        width,
                        height));
                }
            }
            builder.Clear();
            hasBox = false;
            previousRight = 0;
            previousHeight = 0;
        }
    }

    private static List<DjVuTextLine> GroupLines(List<RawWord> rawWords) {
        var lineGroups = new List<LineGroup>();

        foreach (RawWord word in rawWords
            .OrderByDescending(word => word.Bottom + word.Height / 2d)
            .ThenBy(word => word.Left)) {

            double bottom = word.Bottom;
            double top = word.Bottom + word.Height;
            double center = (bottom + top) / 2d;
            LineGroup? best = null;
            double bestDistance = double.MaxValue;

            foreach (LineGroup group in lineGroups) {
                double overlap = Math.Min(top, group.Top) - Math.Max(bottom, group.Bottom);
                double minHeight = Math.Min(top - bottom, group.Top - group.Bottom);
                double maxHeight = Math.Max(top - bottom, group.Top - group.Bottom);
                if (overlap < 0.5 * minHeight) {
                    continue;
                }
                double distance = Math.Abs(center - group.Center);
                if (distance > 0.75 * maxHeight) {
                    continue;
                }
                if (distance < bestDistance) {
                    bestDistance = distance;
                    best = group;
                }
            }

            if (best == null) {
                best = new LineGroup(word);
                lineGroups.Add(best);
            } else {
                best.Add(word);
            }
        }

        var lines = new List<DjVuTextLine>(lineGroups.Count);
        foreach (LineGroup group in lineGroups
            .OrderByDescending(group => group.Center)
            .ThenBy(group => group.Left)) {

            List<DjVuTextWord> words = group.Words
                .OrderBy(word => word.Left)
                .ThenBy(word => word.Bottom)
                .Select(word => new DjVuTextWord(word.Text, word.Left, word.Bottom, word.Width, word.Height))
                .ToList();
            if (words.Count == 0) {
                continue;
            }
            int minX = words.Min(word => word.X);
            int minY = words.Min(word => word.Y);
            int maxRight = words.Max(word => word.X + word.Width);
            int maxTop = words.Max(word => word.Y + word.Height);
            lines.Add(new DjVuTextLine(
                minX,
                minY,
                maxRight - minX,
                maxTop - minY,
                words));
        }
        return lines;
    }

    private static bool IsWhiteSpace(int codePoint) {
        if (codePoint == '\t' || codePoint == '\r' || codePoint == '\n'
            || codePoint == '\v' || codePoint == '\f') {
            return true;
        }
        if (codePoint <= 0xFFFF) {
            return char.IsWhiteSpace((char)codePoint);
        }
        return codePoint == 0x00A0 || codePoint == 0x2000 || codePoint == 0x2001
            || codePoint == 0x2002 || codePoint == 0x2003 || codePoint == 0x2004
            || codePoint == 0x2005 || codePoint == 0x2006 || codePoint == 0x2007
            || codePoint == 0x2008 || codePoint == 0x2009 || codePoint == 0x200A
            || codePoint == 0x202F || codePoint == 0x205F || codePoint == 0x3000;
    }

    private static bool IsExtractableChar(int codePoint) {
        if (codePoint <= 0) {
            return false;
        }
        if (codePoint < 0x20 || codePoint == 0x7F) {
            return false;
        }
        if (codePoint >= 0xD800 && codePoint <= 0xDFFF) {
            return false;
        }
        if (codePoint > 0x10FFFF) {
            return false;
        }
        return !IsWhiteSpace(codePoint);
    }

    private static void AppendCodePoint(StringBuilder builder, int codePoint) {
        if (codePoint <= 0xFFFF) {
            builder.Append((char)codePoint);
        } else {
            builder.Append(char.ConvertFromUtf32(codePoint));
        }
    }

    private static double Clamp(double value, double min, double max) {
        return Math.Min(max, Math.Max(min, value));
    }

    private static int ClampToInt(double value, int max) {
        if (value <= 0) {
            return 0;
        }
        if (value >= max) {
            return max;
        }
        return (int)value;
    }

    private sealed class RawWord {
        public RawWord(string text, int left, int bottom, int width, int height) {
            this.Text = text;
            this.Left = left;
            this.Bottom = bottom;
            this.Width = width;
            this.Height = height;
        }

        public string Text { get; }
        public int Left { get; }
        public int Bottom { get; }
        public int Width { get; }
        public int Height { get; }
    }

    private sealed class LineGroup {
        public LineGroup(RawWord word) {
            this.Left = word.Left;
            this.Bottom = word.Bottom;
            this.Right = word.Left + word.Width;
            this.Top = word.Bottom + word.Height;
            this.Center = (this.Bottom + this.Top) / 2d;
            this.Words.Add(word);
        }

        public double Left { get; private set; }
        public double Bottom { get; private set; }
        public double Right { get; private set; }
        public double Top { get; private set; }
        public double Center { get; private set; }
        public List<RawWord> Words { get; } = new();

        public void Add(RawWord word) {
            this.Words.Add(word);
            this.Left = Math.Min(this.Left, word.Left);
            this.Bottom = Math.Min(this.Bottom, word.Bottom);
            this.Right = Math.Max(this.Right, word.Left + word.Width);
            this.Top = Math.Max(this.Top, word.Bottom + word.Height);
            this.Center = (this.Bottom + this.Top) / 2d;
        }
    }
}
