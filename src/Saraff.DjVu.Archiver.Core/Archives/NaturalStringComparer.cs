using System;
using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Compares strings using natural numeric ordering.
/// </summary>
public sealed class NaturalStringComparer : IComparer<string> {

    /// <summary>
    /// Gets the shared comparer instance.
    /// </summary>
    public static NaturalStringComparer Instance { get; } = new();

    /// <inheritdoc/>
    public int Compare(string? x, string? y) {
        if (ReferenceEquals(x, y)) {
            return 0;
        }
        if (x == null) {
            return -1;
        }
        if (y == null) {
            return 1;
        }

        int i = 0;
        int j = 0;
        while (i < x.Length && j < y.Length) {
            bool xDigit = char.IsDigit(x[i]);
            bool yDigit = char.IsDigit(y[j]);
            if (xDigit && yDigit) {
                int xStart = i;
                int yStart = j;
                while (i < x.Length && char.IsDigit(x[i])) {
                    i++;
                }
                while (j < y.Length && char.IsDigit(y[j])) {
                    j++;
                }
                string xNumber = x.Substring(xStart, i - xStart).TrimStart('0');
                string yNumber = y.Substring(yStart, j - yStart).TrimStart('0');
                if (xNumber.Length != yNumber.Length) {
                    return xNumber.Length.CompareTo(yNumber.Length);
                }
                int number = string.CompareOrdinal(xNumber, yNumber);
                if (number != 0) {
                    return number;
                }
                continue;
            }

            int xChar = char.ToUpperInvariant(x[i]);
            int yChar = char.ToUpperInvariant(y[j]);
            if (xChar != yChar) {
                return xChar.CompareTo(yChar);
            }
            i++;
            j++;
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }
}
