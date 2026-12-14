using System;
using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Represents one or more archive tree validation errors.
/// </summary>
public sealed class ArchiveValidationException : Exception {

    /// <summary>
    /// Initializes a new validation exception.
    /// </summary>
    public ArchiveValidationException(IReadOnlyList<string> errors)
        : base(string.Join(System.Environment.NewLine, errors)) {
        this.Errors = errors ?? throw new ArgumentNullException(nameof(errors));
    }

    /// <summary>
    /// Gets the validation errors.
    /// </summary>
    public IReadOnlyList<string> Errors { get; }
}
