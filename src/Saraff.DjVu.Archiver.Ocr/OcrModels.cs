using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Ocr;

/// <summary>
/// Describes a recognized word with a top-left pixel box.
/// </summary>
public sealed record OcrWord(
    string Text,
    int X,
    int Y,
    int Width,
    int Height,
    float Confidence);

/// <summary>
/// Describes a recognized text line.
/// </summary>
public sealed record OcrLine(IReadOnlyList<OcrWord> Words);

/// <summary>
/// Describes recognized page content.
/// </summary>
public sealed record OcrPage(IReadOnlyList<OcrLine> Lines);
