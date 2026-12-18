using System;
using System.Collections.Generic;
using System.Linq;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Normalizes raw TWAIN capability values for use by scanner providers and UI.
/// </summary>
public static class ScannerCapabilityNormalizer {

    private const double IntegerTolerance = 0.01;
    private const int MaxDpiValues = 4096;
    private const int MaxRangeIterations = 200000;

    /// <summary>
    /// Converts a raw DPI value to an integer when it represents a whole number.
    /// </summary>
    public static int? NormalizeDpi(double? value) {
        if (value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) {
            return null;
        }
        double rounded = Math.Round(value.Value, MidpointRounding.AwayFromZero);
        if (Math.Abs(value.Value - rounded) > IntegerTolerance) {
            return null;
        }
        if (rounded <= 0 || rounded > int.MaxValue) {
            return null;
        }
        return (int)rounded;
    }

    /// <summary>
    /// Normalizes a discrete list of raw DPI values.
    /// </summary>
    public static IReadOnlyList<int> NormalizeDpiValues(IEnumerable<double>? values) {
        if (values == null) {
            return Array.Empty<int>();
        }
        var result = new SortedSet<int>();
        foreach (double value in values) {
            int? normalized = NormalizeDpi(value);
            if (normalized.HasValue) {
                result.Add(normalized.Value);
                if (result.Count >= MaxDpiValues) {
                    break;
                }
            }
        }
        return result.ToArray();
    }

    /// <summary>
    /// Expands a TWAIN DPI range into an ascending list of whole-number values.
    /// </summary>
    public static IReadOnlyList<int> ExpandDpiRange(double minimum, double maximum, double step) {
        if (double.IsNaN(minimum) || double.IsNaN(maximum) || double.IsNaN(step)
            || double.IsInfinity(minimum) || double.IsInfinity(maximum) || double.IsInfinity(step)
            || maximum < minimum) {
            return Array.Empty<int>();
        }
        if (step == 0) {
            if (maximum != minimum) {
                return Array.Empty<int>();
            }
            int? singleton = NormalizeDpi(minimum);
            return singleton.HasValue ? new[] { singleton.Value } : Array.Empty<int>();
        }
        if (step < 0) {
            return Array.Empty<int>();
        }

        var result = new SortedSet<int>();
        double epsilon = Math.Max(step, 1.0) * 1e-6;
        int iterations = 0;
        for (int index = 0; iterations < MaxRangeIterations && result.Count < MaxDpiValues; index++, iterations++) {
            double raw = minimum + (step * index);
            if (raw > maximum + epsilon) {
                break;
            }
            int? normalized = NormalizeDpi(raw);
            if (normalized.HasValue) {
                result.Add(normalized.Value);
            }
        }
        return result.ToArray();
    }

    /// <summary>
    /// Returns the whole-number DPI values supported by both axes.
    /// </summary>
    public static IReadOnlyList<int> IntersectDpiValues(
        IReadOnlyList<int> first,
        IReadOnlyList<int> second) {

        if (first == null) {
            throw new ArgumentNullException(nameof(first));
        }
        if (second == null) {
            throw new ArgumentNullException(nameof(second));
        }
        if (first.Count == 0 || second.Count == 0) {
            return Array.Empty<int>();
        }

        var supported = new HashSet<int>(first);
        return new SortedSet<int>(second.Where(supported.Contains)).ToArray();
    }

    /// <summary>
    /// Maps a TWAIN pixel type value to a supported scan pixel type.
    /// </summary>
    public static bool TryMapPixelType(long value, out ScanPixelType pixelType) {
        switch (value) {
            case 0:
                pixelType = ScanPixelType.Bilevel;
                return true;
            case 1:
                pixelType = ScanPixelType.Gray;
                return true;
            case 2:
                pixelType = ScanPixelType.Color;
                return true;
            default:
                pixelType = default;
                return false;
        }
    }

    /// <summary>
    /// Normalizes supported pixel types into the UI order.
    /// </summary>
    public static IReadOnlyList<ScanPixelType> NormalizePixelTypes(IEnumerable<ScanPixelType>? values) {
        if (values == null) {
            return Array.Empty<ScanPixelType>();
        }
        var supported = new HashSet<ScanPixelType>(values);
        return new[] { ScanPixelType.Color, ScanPixelType.Gray, ScanPixelType.Bilevel }
            .Where(supported.Contains)
            .ToArray();
    }

    /// <summary>
    /// Maps a TWAIN ICAP_SUPPORTEDSIZES value to a known page size.
    /// </summary>
    public static bool TryMapPageSize(long value, out ScanPageSize pageSize) {
        switch (value) {
            case 1: pageSize = ScanPageSize.A4; return true;
            case 2: pageSize = ScanPageSize.B5; return true;
            case 3: pageSize = ScanPageSize.USLetter; return true;
            case 4: pageSize = ScanPageSize.USLegal; return true;
            case 5: pageSize = ScanPageSize.A5; return true;
            case 6: pageSize = ScanPageSize.B4; return true;
            case 7: pageSize = ScanPageSize.B6; return true;
            case 9: pageSize = ScanPageSize.USLedger; return true;
            case 10: pageSize = ScanPageSize.USExecutive; return true;
            case 11: pageSize = ScanPageSize.A3; return true;
            case 12: pageSize = ScanPageSize.B3; return true;
            case 13: pageSize = ScanPageSize.A6; return true;
            case 14: pageSize = ScanPageSize.C4; return true;
            case 15: pageSize = ScanPageSize.C5; return true;
            case 16: pageSize = ScanPageSize.C6; return true;
            case 19: pageSize = ScanPageSize.A0; return true;
            case 20: pageSize = ScanPageSize.A1; return true;
            case 21: pageSize = ScanPageSize.A2; return true;
            case 22: pageSize = ScanPageSize.A7; return true;
            case 23: pageSize = ScanPageSize.A8; return true;
            case 24: pageSize = ScanPageSize.A9; return true;
            case 25: pageSize = ScanPageSize.A10; return true;
            case 26: pageSize = ScanPageSize.ISOB0; return true;
            case 27: pageSize = ScanPageSize.ISOB1; return true;
            case 28: pageSize = ScanPageSize.ISOB2; return true;
            case 29: pageSize = ScanPageSize.ISOB5; return true;
            case 30: pageSize = ScanPageSize.ISOB7; return true;
            case 31: pageSize = ScanPageSize.ISOB8; return true;
            case 32: pageSize = ScanPageSize.ISOB9; return true;
            case 33: pageSize = ScanPageSize.ISOB10; return true;
            case 34: pageSize = ScanPageSize.JISB0; return true;
            case 35: pageSize = ScanPageSize.JISB1; return true;
            case 36: pageSize = ScanPageSize.JISB2; return true;
            case 37: pageSize = ScanPageSize.JISB3; return true;
            case 38: pageSize = ScanPageSize.JISB4; return true;
            case 39: pageSize = ScanPageSize.JISB6; return true;
            case 40: pageSize = ScanPageSize.JISB7; return true;
            case 41: pageSize = ScanPageSize.JISB8; return true;
            case 42: pageSize = ScanPageSize.JISB9; return true;
            case 43: pageSize = ScanPageSize.JISB10; return true;
            case 44: pageSize = ScanPageSize.C0; return true;
            case 45: pageSize = ScanPageSize.C1; return true;
            case 46: pageSize = ScanPageSize.C2; return true;
            case 47: pageSize = ScanPageSize.C3; return true;
            case 48: pageSize = ScanPageSize.C7; return true;
            case 49: pageSize = ScanPageSize.C8; return true;
            case 50: pageSize = ScanPageSize.C9; return true;
            case 51: pageSize = ScanPageSize.C10; return true;
            case 52: pageSize = ScanPageSize.USStatement; return true;
            case 53: pageSize = ScanPageSize.BusinessCard; return true;
            default:
                pageSize = ScanPageSize.Auto;
                return false;
        }
    }

    /// <summary>
    /// Maps a TWAIN page size name or code to a known page size.
    /// </summary>
    public static bool TryParsePageSize(string? value, out ScanPageSize pageSize) {
        if (string.IsNullOrWhiteSpace(value)) {
            pageSize = ScanPageSize.Auto;
            return false;
        }
        string normalized = value.Trim();
        if (long.TryParse(normalized, out long number)) {
            return TryMapPageSize(number, out pageSize);
        }
        if (string.Equals(normalized, "Auto", StringComparison.OrdinalIgnoreCase)) {
            pageSize = ScanPageSize.Auto;
            return true;
        }
        if (string.Equals(normalized, "letter", StringComparison.OrdinalIgnoreCase)) {
            pageSize = ScanPageSize.USLetter;
            return true;
        }
        if (string.Equals(normalized, "legal", StringComparison.OrdinalIgnoreCase)) {
            pageSize = ScanPageSize.USLegal;
            return true;
        }
        if (Enum.TryParse(normalized, ignoreCase: true, out pageSize) && Enum.IsDefined(typeof(ScanPageSize), pageSize)) {
            return true;
        }
        pageSize = ScanPageSize.Auto;
        return false;
    }

    /// <summary>
    /// Normalizes supported page sizes into a stable UI order.
    /// </summary>
    public static IReadOnlyList<ScanPageSize> NormalizePageSizes(IEnumerable<ScanPageSize>? values) {
        if (values == null) {
            return Array.Empty<ScanPageSize>();
        }
        var supported = new HashSet<ScanPageSize>(values);
        supported.Remove(ScanPageSize.Auto);
        return supported
            .OrderBy(value => (int)value)
            .ToArray();
    }

    /// <summary>
    /// Normalizes a numeric range received from a TWAIN capability.
    /// </summary>
    public static ScanValueRange? NormalizeRange(
        double? minimum,
        double? maximum,
        double? step,
        double? current,
        double? defaultValue) {

        if (!IsFinite(minimum) || !IsFinite(maximum)) {
            return null;
        }
        double min = minimum!.Value;
        double max = maximum!.Value;
        if (max < min) {
            double swap = min;
            min = max;
            max = swap;
        }
        double rangeStep = IsFinite(step) && step!.Value > 0 ? step.Value : 0;
        double normalizedDefault = IsFinite(defaultValue) ? defaultValue!.Value : min;
        double normalizedCurrent = IsFinite(current) ? current!.Value : normalizedDefault;
        var range = new ScanValueRange(min, max, rangeStep, normalizedCurrent, normalizedDefault);
        return new ScanValueRange(
            range.Minimum,
            range.Maximum,
            range.Step,
            range.Clamp(range.Current),
            range.Clamp(range.Default));
    }

    /// <summary>
    /// Clamps a requested value to a capability range when the range is known.
    /// </summary>
    public static double ClampToRange(ScanValueRange? range, double value) {
        return range == null ? value : range.Clamp(value);
    }

    private static bool IsFinite(double? value) {
        return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
    }
}
