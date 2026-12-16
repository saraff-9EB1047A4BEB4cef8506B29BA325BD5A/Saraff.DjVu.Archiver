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
}
