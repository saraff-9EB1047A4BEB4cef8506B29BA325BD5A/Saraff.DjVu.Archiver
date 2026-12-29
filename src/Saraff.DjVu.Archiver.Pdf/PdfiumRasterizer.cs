using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using PDFiumCore;
using Saraff.DjVu;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Renders PDF pages with PDFium.
/// </summary>
public static class PdfiumRasterizer {

    private const long MaxPageDimension = 65535;
    private const long MaxPagePixels = 150_000_000;
    private const int RenderFlags = 0x01 | 0x02;

    internal static readonly object Gate = new();
    private static bool _initialized;

    internal static void EnsureInitialized() {
        lock (Gate) {
            if (!_initialized) {
                fpdfview.FPDF_InitLibrary();
                _initialized = true;
            }
        }
    }

    /// <summary>
    /// Gets the page count of a PDF document.
    /// </summary>
    public static int GetPageCount(string path, string? password = null) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        lock (Gate) {
            EnsureInitialized();
            FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, password);
            if (document == null) {
                throw new InvalidOperationException(
                    "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + path);
            }
            try {
                return fpdfview.FPDF_GetPageCount(document);
            } finally {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    /// <summary>
    /// Gets the page size in PDF points (1/72 inch).
    /// </summary>
    public static (double WidthPoints, double HeightPoints) GetPageSize(
        string path,
        int pageIndex,
        string? password = null) {

        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        lock (Gate) {
            EnsureInitialized();
            FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, password);
            if (document == null) {
                throw new InvalidOperationException(
                    "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + path);
            }
            try {
                int pageCount = fpdfview.FPDF_GetPageCount(document);
                if (pageIndex < 0 || pageIndex >= pageCount) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndex));
                }
                FpdfPageT? page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page == null) {
                    throw new InvalidOperationException("Не удалось загрузить страницу PDF: " + pageIndex);
                }
                try {
                    return (
                        fpdfview.FPDF_GetPageWidthF(page),
                        fpdfview.FPDF_GetPageHeightF(page));
                } finally {
                    fpdfview.FPDF_ClosePage(page);
                }
            } finally {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    /// <summary>
    /// Reads the standard document information metadata of a PDF document.
    /// </summary>
    public static PdfMetadata GetMetadata(string path, string? password = null) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        lock (Gate) {
            EnsureInitialized();
            FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, password);
            if (document == null) {
                throw new InvalidOperationException(
                    "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + path);
            }
            try {
                return new PdfMetadata {
                    Title = ReadMetaText(document, "Title"),
                    Author = ReadMetaText(document, "Author"),
                    Subject = ReadMetaText(document, "Subject"),
                    Keywords = ReadMetaText(document, "Keywords"),
                    Creator = ReadMetaText(document, "Creator"),
                    Producer = ReadMetaText(document, "Producer"),
                    CreationDate = ReadMetaText(document, "CreationDate"),
                    ModDate = ReadMetaText(document, "ModDate"),
                };
            } finally {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    private static string? ReadMetaText(FpdfDocumentT document, string tag) {
        ulong length = fpdf_doc.FPDF_GetMetaText(document, tag, IntPtr.Zero, 0);
        if (length <= 2 || length > int.MaxValue) {
            return null;
        }
        var buffer = new byte[checked((int)length)];
        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try {
            ulong written = fpdf_doc.FPDF_GetMetaText(
                document,
                tag,
                handle.AddrOfPinnedObject(),
                length);
            if (written <= 2) {
                return null;
            }
        } finally {
            handle.Free();
        }
        int charCount = buffer.Length / 2;
        while (charCount > 0 && buffer[(charCount - 1) * 2] == 0 && buffer[(charCount - 1) * 2 + 1] == 0) {
            charCount--;
        }
        if (charCount == 0) {
            return null;
        }
        return Encoding.Unicode.GetString(buffer, 0, charCount * 2).TrimEnd('\0');
    }

    /// <summary>
    /// Extracts text from one PDF page.
    /// </summary>
    public static string ExtractText(string path, int pageIndex, string? password = null) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        lock (Gate) {
            EnsureInitialized();
            FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, password);
            if (document == null) {
                throw new InvalidOperationException(
                    "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + path);
            }
            FpdfPageT? page = null;
            FpdfTextpageT? textPage = null;
            try {
                page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page == null) {
                    return "";
                }
                textPage = fpdf_text.FPDFTextLoadPage(page);
                if (textPage == null) {
                    return "";
                }
                int count = fpdf_text.FPDFTextCountChars(textPage);
                if (count <= 0) {
                    return "";
                }
                var buffer = new ushort[count + 1];
                int written = fpdf_text.FPDFTextGetText(textPage, 0, count, ref buffer[0]);
                if (written <= 1) {
                    return "";
                }
                var chars = new char[written - 1];
                for (int i = 0; i < chars.Length; i++) {
                    chars[i] = (char)buffer[i];
                }
                return new string(chars);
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
    /// Extracts the text layer of one PDF page.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="dpi">Render DPI used to convert PDF points to pixels.</param>
    /// <param name="password">Optional document password.</param>
    /// <returns>
    /// The extracted page text in bottom-left pixel coordinates,
    /// or <see langword="null"/> when the page has no extractable text.
    /// </returns>
    public static DjVuPageText? ExtractTextLayer(
        string pdfPath,
        int pageIndex,
        int dpi,
        string? password = null) {

        return PdfTextLayerExtractor.ExtractTextLayer(pdfPath, pageIndex, dpi, password);
    }

    /// <summary>
    /// Checks whether a PDF page contains any extractable text.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="password">Optional document password.</param>
    public static bool HasExtractableText(
        string pdfPath,
        int pageIndex,
        string? password = null) {

        return PdfTextLayerExtractor.HasExtractableText(pdfPath, pageIndex, password);
    }

    /// <summary>
    /// Renders one page to an Skia bitmap.
    /// </summary>
    public static SKBitmap RenderPage(
        string path,
        int pageIndex,
        int dpi,
        string? password = null,
        CancellationToken cancellationToken = default) {

        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (dpi <= 0) {
            throw new ArgumentOutOfRangeException(nameof(dpi));
        }
        cancellationToken.ThrowIfCancellationRequested();

        lock (Gate) {
            EnsureInitialized();
            FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, password);
            if (document == null) {
                throw new InvalidOperationException(
                    "Не удалось открыть PDF (код PDFium " + fpdfview.FPDF_GetLastError() + "): " + path);
            }
            using var formInfo = new FPDF_FORMFILLINFO { Version = 2 };
            FpdfFormHandleT? formHandle = null;
            FpdfPageT? page = null;
            FpdfBitmapT? pdfBitmap = null;
            try {
                formHandle = fpdf_formfill.FPDFDOC_InitFormFillEnvironment(document, formInfo);
                if (formHandle == null) {
                    throw new InvalidOperationException("Не удалось инициализировать форму PDF.");
                }
                int pageCount = fpdfview.FPDF_GetPageCount(document);
                if (pageIndex < 0 || pageIndex >= pageCount) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndex));
                }
                page = fpdfview.FPDF_LoadPage(document, pageIndex);
                if (page == null) {
                    throw new InvalidOperationException("Не удалось загрузить страницу PDF: " + pageIndex);
                }
                fpdf_formfill.FORM_OnAfterLoadPage(page, formHandle);

                double widthPixels = fpdfview.FPDF_GetPageWidthF(page) / 72d * dpi;
                double heightPixels = fpdfview.FPDF_GetPageHeightF(page) / 72d * dpi;
                if (!double.IsFinite(widthPixels)
                    || !double.IsFinite(heightPixels)
                    || widthPixels > MaxPageDimension
                    || heightPixels > MaxPageDimension) {
                    throw new DjVuLimitExceededException(
                        "Страница PDF слишком велика для рендеринга: "
                        + widthPixels.ToString("0", CultureInfo.InvariantCulture)
                        + "x"
                        + heightPixels.ToString("0", CultureInfo.InvariantCulture)
                        + " px при " + dpi.ToString(CultureInfo.InvariantCulture) + " DPI.");
                }
                long widthValue = (long)Math.Ceiling(Math.Max(1d, widthPixels));
                long heightValue = (long)Math.Ceiling(Math.Max(1d, heightPixels));
                if (widthValue * heightValue > MaxPagePixels) {
                    throw new DjVuLimitExceededException(
                        "Страница PDF слишком велика для рендеринга: " + widthValue + "x" + heightValue
                        + " px при " + dpi.ToString(CultureInfo.InvariantCulture) + " DPI (максимум "
                        + MaxPagePixels.ToString(CultureInfo.InvariantCulture) + " пикселей).");
                }
                int width = (int)widthValue;
                int height = (int)heightValue;
                pdfBitmap = fpdfview.FPDFBitmapCreateEx(width, height, 4, IntPtr.Zero, 0);
                if (pdfBitmap == null) {
                    throw new InvalidOperationException("Не удалось создать PDFium bitmap.");
                }
                fpdfview.FPDFBitmapFillRect(pdfBitmap, 0, 0, width, height, 0xFFFFFFFF);
                fpdfview.FPDF_RenderPageBitmap(
                    pdfBitmap,
                    page,
                    0,
                    0,
                    width,
                    height,
                    0,
                    RenderFlags);
                fpdf_formfill.FPDF_FFLDraw(
                    formHandle,
                    pdfBitmap,
                    page,
                    0,
                    0,
                    width,
                    height,
                    0,
                    RenderFlags);

                IntPtr buffer = fpdfview.FPDFBitmapGetBuffer(pdfBitmap);
                int stride = fpdfview.FPDFBitmapGetStride(pdfBitmap);
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                var result = new SKBitmap(info);
                try {
                    int rowBytes = width * 4;
                    var row = new byte[rowBytes];
                    for (int y = 0; y < height; y++) {
                        cancellationToken.ThrowIfCancellationRequested();
                        Marshal.Copy(IntPtr.Add(buffer, y * stride), row, 0, rowBytes);
                        Marshal.Copy(row, 0, destinationRow(result, y), rowBytes);
                    }
                    return result;
                } catch {
                    result.Dispose();
                    throw;
                }
            } finally {
                if (pdfBitmap != null) {
                    fpdfview.FPDFBitmapDestroy(pdfBitmap);
                }
                if (page != null) {
                    if (formHandle != null) {
                        fpdf_formfill.FORM_OnBeforeClosePage(page, formHandle);
                    }
                    fpdfview.FPDF_ClosePage(page);
                }
                if (formHandle != null) {
                    fpdf_formfill.FPDFDOC_ExitFormFillEnvironment(formHandle);
                }
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    private static IntPtr destinationRow(SKBitmap bitmap, int y) {
        return IntPtr.Add(bitmap.GetPixels(), y * bitmap.RowBytes);
    }
}
