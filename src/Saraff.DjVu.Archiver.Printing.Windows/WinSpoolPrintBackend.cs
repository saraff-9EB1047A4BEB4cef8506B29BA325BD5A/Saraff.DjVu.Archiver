using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Pdf;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Printing.Windows;

/// <summary>
/// Prints composed sheet PDFs directly through WinSpool and GDI.
/// </summary>
public sealed class WinSpoolPrintBackend : ISystemPrintBackend {

    private const int PRINTER_ENUM_LOCAL = 0x00000002;
    private const int PRINTER_ENUM_CONNECTIONS = 0x00000004;
    private const int DC_PAPERS = 2;
    private const int DC_PAPERSIZE = 3;
    private const int DC_PAPERNAMES = 16;
    private const int DM_OUT_BUFFER = 0x00000002;
    private const int DM_IN_BUFFER = 0x00000008;
    private const int DM_ORIENTATION = 0x00000001;
    private const int DM_PAPERSIZE = 0x00000002;
    private const int DM_PAPERLENGTH = 0x00000004;
    private const int DM_PAPERWIDTH = 0x00000008;
    private const int DM_COPIES = 0x00000100;
    private const int DM_COLLATE = 0x00008000;
    private const short DMPAPER_USER = 256;
    private const short DMCOLLATE_TRUE = 1;
    private const short DMCOLLATE_FALSE = 0;
    private const int HORZRES = 8;
    private const int VERTRES = 10;
    private const int LOGPIXELSX = 88;
    private const int HALFTONE = 4;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint DIB_RGB_COLORS = 0;
    private const long MaxRasterPixels = 40_000_000;

    public string Name => "winspool";

    public bool IsAvailable => OperatingSystem.IsWindows();

    public string AvailabilityDetail {
        get {
            if (!OperatingSystem.IsWindows()) {
                return "WinSpool доступен только в Windows-сборке";
            }
            try {
                IReadOnlyList<PrinterInfo> printers = this.ListPrinters();
                PrinterInfo? defaultPrinter = printers.FirstOrDefault(printer => printer.IsDefault);
                return defaultPrinter == null
                    ? "WinSpool доступен, принтер по умолчанию не задан"
                    : "WinSpool доступен, принтер по умолчанию: " + defaultPrinter.Name;
            } catch (Exception exception) {
                return exception.Message;
            }
        }
    }

    public IReadOnlyList<PrinterInfo> ListPrinters() {
        if (!OperatingSystem.IsWindows()) {
            throw new PlatformNotSupportedException("WinSpool printing is available on Windows only.");
        }
        string? defaultPrinter = this.GetDefaultPrinterName();
        EnumPrintersW(
            PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS,
            null,
            4,
            IntPtr.Zero,
            0,
            out int needed,
            out _);
        if (needed <= 0) {
            return Array.Empty<PrinterInfo>();
        }
        IntPtr buffer = Marshal.AllocHGlobal(needed);
        try {
            if (!EnumPrintersW(
                PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS,
                null,
                4,
                buffer,
                needed,
                out _,
                out int returned)) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось получить список принтеров.");
            }
            int structureSize = Marshal.SizeOf<PRINTER_INFO_4>();
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < returned; i++) {
                IntPtr item = IntPtr.Add(buffer, i * structureSize);
                PRINTER_INFO_4 info = Marshal.PtrToStructure<PRINTER_INFO_4>(item);
                string? name = Marshal.PtrToStringUni(info.pPrinterName);
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name!)) {
                    names.Add(name!);
                }
            }
            return names
                .Select(name => new PrinterInfo(
                    name,
                    string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
        } finally {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public PrinterInfo? GetDefaultPrinter() {
        if (!OperatingSystem.IsWindows()) {
            return null;
        }
        string? name = this.GetDefaultPrinterName();
        return string.IsNullOrWhiteSpace(name) ? null : new PrinterInfo(name!, true);
    }

    public IReadOnlyList<PaperFormat> ListPaperFormats(string printerName) {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.Standard;
        }
        try {
            IReadOnlyList<PaperFormat> formats = ReadPaperFormats(printerName);
            return formats.Count == 0 ? PaperFormats.Standard : formats;
        } catch (Exception exception) when (
            exception is Win32Exception
            || exception is InvalidOperationException) {
            return PaperFormats.Standard;
        }
    }

    public PaperFormat GetDefaultPaperFormat(string printerName) {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.A4;
        }
        try {
            IntPtr printerHandle = IntPtr.Zero;
            if (!OpenPrinterW(printerName, out printerHandle, IntPtr.Zero)) {
                return PaperFormats.A4;
            }
            try {
                IntPtr devMode = ReadDefaultDevMode(printerHandle, printerName);
                if (devMode == IntPtr.Zero) {
                    return PaperFormats.A4;
                }
                try {
                    DEVMODEW dev = Marshal.PtrToStructure<DEVMODEW>(devMode);
                    PaperFormat? paper = ResolvePaperFormat(dev, ReadPaperFormats(printerName));
                    return paper ?? PaperFormats.A4;
                } finally {
                    Marshal.FreeHGlobal(devMode);
                }
            } finally {
                ClosePrinter(printerHandle);
            }
        } catch (Exception exception) when (
            exception is Win32Exception
            || exception is InvalidOperationException) {
            return PaperFormats.A4;
        }
    }

    public PrintBackendResult Print(
        PrintBackendJob job,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        if (job == null) {
            throw new ArgumentNullException(nameof(job));
        }
        if (!OperatingSystem.IsWindows()) {
            throw new PlatformNotSupportedException("WinSpool printing is available on Windows only.");
        }
        if (string.IsNullOrWhiteSpace(job.PdfPath) || !File.Exists(job.PdfPath)) {
            throw new FileNotFoundException("Подготовленный PDF для печати не найден.", job.PdfPath);
        }
        cancellationToken.ThrowIfCancellationRequested();
        IntPtr printerHandle = IntPtr.Zero;
        if (!OpenPrinterW(job.PrinterName, out printerHandle, IntPtr.Zero)) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Принтер не найден: " + job.PrinterName);
        }
        IntPtr devMode = IntPtr.Zero;
        IntPtr hdc = IntPtr.Zero;
        bool documentStarted = false;
        bool documentCompleted = false;
        try {
            devMode = ReadDefaultDevMode(printerHandle, job.PrinterName);
            if (devMode == IntPtr.Zero) {
                throw new InvalidOperationException(
                    "Не удалось получить параметры принтера: " + job.PrinterName);
            }
            DEVMODEW dev = Marshal.PtrToStructure<DEVMODEW>(devMode);
            ApplyJobSettings(ref dev, job);
            Marshal.StructureToPtr(dev, devMode, false);
            int merged = DocumentPropertiesW(
                IntPtr.Zero,
                printerHandle,
                job.PrinterName,
                devMode,
                devMode,
                DM_IN_BUFFER | DM_OUT_BUFFER);
            if (merged < 0) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось применить параметры печати.");
            }

            hdc = CreateDCW("WINSPOOL", job.PrinterName, null, devMode);
            if (hdc == IntPtr.Zero) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось создать контекст принтера.");
            }
            int printableWidth = GetDeviceCaps(hdc, HORZRES);
            int printableHeight = GetDeviceCaps(hdc, VERTRES);
            if (printableWidth <= 0 || printableHeight <= 0) {
                throw new InvalidOperationException("Принтер сообщил некорректную печатную область.");
            }
            int printerDpi = GetDeviceCaps(hdc, LOGPIXELSX);
            if (printerDpi <= 0) {
                printerDpi = 300;
            }
            int dpi = ChooseRasterDpi(job.SheetWidthMm, job.SheetHeightMm, printerDpi);
            SetStretchBltMode(hdc, HALFTONE);

            var docInfo = new DOCINFOW {
                cbSize = Marshal.SizeOf<DOCINFOW>(),
                lpszDocName = string.IsNullOrWhiteSpace(job.Title) ? "SARAFF DjVuFolio" : job.Title,
                lpszOutput = null,
                lpszDatatype = null,
                fwType = 0,
            };
            int jobId = StartDocW(hdc, ref docInfo);
            if (jobId <= 0) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось начать задание печати.");
            }
            documentStarted = true;
            for (int sheetIndex = 0; sheetIndex < job.SheetCount; sheetIndex++) {
                if (cancellationToken.IsCancellationRequested) {
                    throw new OperationCanceledException(cancellationToken);
                }
                if (StartPage(hdc) <= 0) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось начать страницу печати.");
                }
                using (SKBitmap bitmap = PdfiumRasterizer.RenderPage(
                    job.PdfPath,
                    sheetIndex,
                    dpi,
                    null,
                    cancellationToken)) {
                    DrawBitmap(hdc, bitmap, printableWidth, printableHeight);
                }
                if (EndPage(hdc) <= 0) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось завершить страницу печати.");
                }
                progress?.Report(new ArchiveProgress(
                    "print-spool",
                    sheetIndex + 1,
                    job.SheetCount,
                    "Лист " + (sheetIndex + 1) + " из " + job.SheetCount));
            }
            if (EndDoc(hdc) <= 0) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось завершить задание печати.");
            }
            documentCompleted = true;
            return new PrintBackendResult(jobId > 0 ? jobId.ToString(CultureInfo.InvariantCulture) : null);
        } catch {
            if (documentStarted && !documentCompleted && hdc != IntPtr.Zero) {
                try {
                    AbortDoc(hdc);
                } catch (Exception) {
                }
            }
            throw;
        } finally {
            if (hdc != IntPtr.Zero) {
                DeleteDC(hdc);
            }
            if (devMode != IntPtr.Zero) {
                Marshal.FreeHGlobal(devMode);
            }
            if (printerHandle != IntPtr.Zero) {
                ClosePrinter(printerHandle);
            }
        }
    }

    private string? GetDefaultPrinterName() {
        int size = 0;
        GetDefaultPrinterW(null, ref size);
        if (size <= 0) {
            return null;
        }
        var builder = new StringBuilder(size);
        return GetDefaultPrinterW(builder, ref size) ? builder.ToString() : null;
    }

    private static IntPtr ReadDefaultDevMode(IntPtr printerHandle, string printerName) {
        int size = DocumentPropertiesW(
            IntPtr.Zero,
            printerHandle,
            printerName,
            IntPtr.Zero,
            IntPtr.Zero,
            0);
        if (size <= 0) {
            return IntPtr.Zero;
        }
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try {
            int result = DocumentPropertiesW(
                IntPtr.Zero,
                printerHandle,
                printerName,
                buffer,
                IntPtr.Zero,
                DM_OUT_BUFFER);
            if (result < 0) {
                Marshal.FreeHGlobal(buffer);
                return IntPtr.Zero;
            }
            return buffer;
        } catch {
            Marshal.FreeHGlobal(buffer);
            throw;
        }
    }

    private static IReadOnlyList<PaperFormat> ReadPaperFormats(string printerName) {
        int count = DeviceCapabilitiesW(printerName, null, DC_PAPERS, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0) {
            return Array.Empty<PaperFormat>();
        }
        IntPtr papersPtr = IntPtr.Zero;
        IntPtr namesPtr = IntPtr.Zero;
        IntPtr sizesPtr = IntPtr.Zero;
        try {
            papersPtr = Marshal.AllocHGlobal(count * sizeof(ushort));
            namesPtr = Marshal.AllocHGlobal(count * 64 * sizeof(char));
            sizesPtr = Marshal.AllocHGlobal(count * Marshal.SizeOf<POINT>());
            int paperCount = DeviceCapabilitiesW(printerName, null, DC_PAPERS, papersPtr, IntPtr.Zero);
            int nameCount = DeviceCapabilitiesW(printerName, null, DC_PAPERNAMES, namesPtr, IntPtr.Zero);
            int sizeCount = DeviceCapabilitiesW(printerName, null, DC_PAPERSIZE, sizesPtr, IntPtr.Zero);
            if (paperCount <= 0 || nameCount <= 0 || sizeCount <= 0) {
                return Array.Empty<PaperFormat>();
            }
            int actual = Math.Min(count, Math.Min(Math.Min(paperCount, nameCount), sizeCount));
            var result = new List<PaperFormat>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new char[64];
            for (int i = 0; i < actual; i++) {
                Marshal.Copy(IntPtr.Add(namesPtr, i * 64 * sizeof(char)), names, 0, 64);
                string name = new string(names).TrimEnd('\0').Trim();
                if (name.Length == 0) {
                    continue;
                }
                POINT size = Marshal.PtrToStructure<POINT>(IntPtr.Add(sizesPtr, i * Marshal.SizeOf<POINT>()));
                double width = size.X / 10.0;
                double height = size.Y / 10.0;
                if (width <= 0 || height <= 0) {
                    continue;
                }
                if (width > height) {
                    (width, height) = (height, width);
                }
                PaperFormat? standard = FindStandardByDimensions(width, height);
                PaperFormat format = standard ?? PaperFormats.FromDimensions(name, name, width, height);
                if (seen.Add(format.Id)) {
                    result.Add(format);
                }
            }
            return result;
        } finally {
            if (papersPtr != IntPtr.Zero) {
                Marshal.FreeHGlobal(papersPtr);
            }
            if (namesPtr != IntPtr.Zero) {
                Marshal.FreeHGlobal(namesPtr);
            }
            if (sizesPtr != IntPtr.Zero) {
                Marshal.FreeHGlobal(sizesPtr);
            }
        }
    }

    private static PaperFormat? ResolvePaperFormat(
        DEVMODEW dev,
        IReadOnlyList<PaperFormat> printerFormats) {

        PaperFormat? byDmPaperSize = dev.dmPaperSize switch {
            1 => FindStandard("Letter"),
            5 => FindStandard("Legal"),
            8 => FindStandard("A3"),
            9 => FindStandard("A4"),
            11 => FindStandard("A5"),
            13 => FindStandard("B5"),
            _ => null,
        };
        if (byDmPaperSize != null) {
            return byDmPaperSize;
        }
        if (dev.dmPaperWidth > 0 && dev.dmPaperLength > 0) {
            double width = dev.dmPaperWidth / 10.0;
            double height = dev.dmPaperLength / 10.0;
            if (width > height) {
                (width, height) = (height, width);
            }
            PaperFormat? matched = FindStandardByDimensions(width, height);
            if (matched != null) {
                return matched;
            }
            foreach (PaperFormat format in printerFormats) {
                if (Math.Abs(format.WidthMm - width) <= 2
                    && Math.Abs(format.HeightMm - height) <= 2) {
                    return format;
                }
            }
            return PaperFormats.FromDimensions("custom", "Custom", width, height);
        }
        return printerFormats.FirstOrDefault() ?? PaperFormats.A4;
    }

    private static PaperFormat? FindStandard(string id) {
        return PaperFormats.Standard.FirstOrDefault(
            format => string.Equals(format.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static PaperFormat? FindStandardByDimensions(double width, double height) {
        foreach (PaperFormat format in PaperFormats.Standard) {
            if (Math.Abs(format.WidthMm - width) <= 2
                && Math.Abs(format.HeightMm - height) <= 2) {
                return format;
            }
        }
        return null;
    }

    private static void ApplyJobSettings(ref DEVMODEW dev, PrintBackendJob job) {
        int copies = Math.Clamp(job.Copies, 1, 99);
        dev.dmFields |= DM_ORIENTATION | DM_COPIES | DM_COLLATE;
        dev.dmOrientation = (short)(job.Orientation == PrintOrientation.Landscape ? 2 : 1);
        dev.dmCopies = (short)copies;
        dev.dmCollate = copies > 1 ? DMCOLLATE_TRUE : DMCOLLATE_FALSE;
        short paperId = job.Paper.Id.ToUpperInvariant() switch {
            "LETTER" => 1,
            "LEGAL" => 5,
            "A3" => 8,
            "A4" => 9,
            "A5" => 11,
            "B5" => 13,
            _ => 0,
        };
        if (paperId != 0) {
            dev.dmFields |= DM_PAPERSIZE;
            dev.dmFields &= ~(DM_PAPERWIDTH | DM_PAPERLENGTH);
            dev.dmPaperSize = paperId;
            dev.dmPaperWidth = 0;
            dev.dmPaperLength = 0;
        } else {
            dev.dmFields &= ~DM_PAPERSIZE;
            dev.dmFields |= DM_PAPERWIDTH | DM_PAPERLENGTH;
            dev.dmPaperSize = DMPAPER_USER;
            dev.dmPaperWidth = (short)Math.Round(job.Paper.WidthMm * 10.0);
            dev.dmPaperLength = (short)Math.Round(job.Paper.HeightMm * 10.0);
        }
    }

    private static int ChooseRasterDpi(double widthMm, double heightMm, int printerDpi) {
        int dpi = Math.Clamp(printerDpi, 150, 600);
        double widthInches = Math.Max(0.1, widthMm / 25.4);
        double heightInches = Math.Max(0.1, heightMm / 25.4);
        while (dpi > 150) {
            double pixels = widthInches * dpi * heightInches * dpi;
            if (pixels <= MaxRasterPixels) {
                break;
            }
            dpi = Math.Max(150, (int)Math.Floor(dpi * 0.85));
        }
        return dpi;
    }

    private static void DrawBitmap(IntPtr hdc, SKBitmap bitmap, int printableWidth, int printableHeight) {
        double scale = Math.Min(
            (double)printableWidth / bitmap.Width,
            (double)printableHeight / bitmap.Height);
        int destinationWidth = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        int destinationHeight = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        int x = Math.Max(0, (printableWidth - destinationWidth) / 2);
        int y = Math.Max(0, (printableHeight - destinationHeight) / 2);
        var header = new BITMAPINFOHEADER {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = bitmap.Width,
            biHeight = -bitmap.Height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
            biSizeImage = 0,
            biXPelsPerMeter = 0,
            biYPelsPerMeter = 0,
            biClrUsed = 0,
            biClrImportant = 0,
        };
        int result = StretchDIBits(
            hdc,
            x,
            y,
            destinationWidth,
            destinationHeight,
            0,
            0,
            bitmap.Width,
            bitmap.Height,
            bitmap.GetPixels(),
            ref header,
            DIB_RGB_COLORS,
            SRCCOPY);
        if (result == 0 || result == -1) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось вывести лист на принтер.");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public int dmFields;
        public short dmOrientation;
        public short dmPaperSize;
        public short dmPaperLength;
        public short dmPaperWidth;
        public short dmScale;
        public short dmCopies;
        public short dmDefaultSource;
        public short dmPrintQuality;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PRINTER_INFO_4 {
        public IntPtr pPrinterName;
        public IntPtr pServerName;
        public int Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DOCINFOW {
        public int cbSize;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszDocName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszOutput;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszDatatype;
        public int fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool EnumPrintersW(
        int Flags,
        string? Name,
        int Level,
        IntPtr pPrinterEnum,
        int cbBuf,
        out int pcbNeeded,
        out int pcReturned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetDefaultPrinterW(StringBuilder? pszBuffer, ref int pcchBuffer);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true, ExactSpelling = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern int DocumentPropertiesW(
        IntPtr hwnd,
        IntPtr hPrinter,
        string? pDeviceName,
        IntPtr pDevModeOutput,
        IntPtr pDevModeInput,
        int fMode);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern int DeviceCapabilitiesW(
        string? pDevice,
        string? pPort,
        int fwCapability,
        IntPtr pOutput,
        IntPtr pDevMode);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateDCW(
        string? pwszDriver,
        string? pwszDevice,
        string? pszPort,
        IntPtr pdm);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern int StartDocW(IntPtr hdc, ref DOCINFOW lpdi);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int EndDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int AbortDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int StartPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int EndPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern int StretchDIBits(
        IntPtr hdc,
        int xDest,
        int yDest,
        int DestWidth,
        int DestHeight,
        int xSrc,
        int ySrc,
        int SrcWidth,
        int SrcHeight,
        IntPtr lpBits,
        ref BITMAPINFOHEADER lpbmi,
        uint iUsage,
        uint rop);
}
