namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes progress of a long-running archive operation.
/// </summary>
public sealed record ArchiveProgress(
    string Stage,
    int Current,
    int Total,
    string? Message = null) {
    /// <summary>
    /// Gets the completion fraction in the range 0..1.
    /// </summary>
    public double Fraction => this.Total <= 0
        ? 0
        : (double)this.Current / this.Total;
}
