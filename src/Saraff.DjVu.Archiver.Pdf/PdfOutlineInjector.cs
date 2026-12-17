using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// One entry of the PDF outline (bookmarks).
/// </summary>
internal sealed record PdfOutlineEntry(
    string Title,
    int? PageIndex,
    string? Uri,
    IReadOnlyList<PdfOutlineEntry> Children);

/// <summary>
/// Appends a PDF outline (bookmarks) to a PDF document using an incremental update.
/// </summary>
internal static class PdfOutlineInjector {

    private static readonly Regex RootRefRegex = new(
        @"/Root\s+(\d+)\s+(\d+)\s+R",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SizeRegex = new(
        @"/Size\s+(\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PrevRegex = new(
        @"/Prev\s+\d+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PagesReferenceRegex = new(
        @"/Pages\s+(\d+)\s+\d+\s+R",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TypePagesRegex = new(
        @"/Type\s*/Pages(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TypePageRegex = new(
        @"/Type\s*/Page(?![A-Za-z])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KidsRegex = new(
        @"/Kids\s*\[(?<kids>[^\]]*)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex ReferenceRegex = new(
        @"(\d+)\s+\d+\s+R",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Writes the source PDF with an appended outline to the output stream.
    /// </summary>
    public static void Apply(
        string pdfPath,
        Stream output,
        IReadOnlyList<PdfOutlineEntry> entries,
        int expectedPageCount,
        CancellationToken cancellationToken = default) {

        if (pdfPath == null) {
            throw new ArgumentNullException(nameof(pdfPath));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        if (entries == null) {
            throw new ArgumentNullException(nameof(entries));
        }
        if (expectedPageCount <= 0) {
            throw new ArgumentOutOfRangeException(nameof(expectedPageCount));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using FileStream source = new(pdfPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long fileLength = source.Length;
        long startXref = FindStartXref(source);
        XrefInfo xref = ReadXref(source, startXref, fileLength);
        string catalogDictionary = ReadObjectDictionary(source, xref.GetOffset(xref.RootObject));
        Match pagesMatch = PagesReferenceRegex.Match(catalogDictionary);
        if (!pagesMatch.Success) {
            throw new InvalidOperationException("Не удалось найти дерево страниц PDF.");
        }
        int pagesObject = int.Parse(pagesMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        var pageObjects = new List<int>();
        CollectPageObjects(source, xref, pagesObject, pageObjects, new HashSet<int>());
        if (pageObjects.Count != expectedPageCount) {
            throw new InvalidOperationException(
                "Структура PDF не соответствует числу экспортированных страниц: "
                + pageObjects.Count.ToString(CultureInfo.InvariantCulture)
                + " вместо "
                + expectedPageCount.ToString(CultureInfo.InvariantCulture) + ".");
        }
        if (entries.Count == 0) {
            source.Position = 0;
            CopyWithCancellation(source, output, cancellationToken);
            return;
        }

        int nextObjectId = xref.Size;
        int outlineRootId = nextObjectId++;
        var topLevel = new List<PdfOutlineNode>(entries.Count);
        foreach (PdfOutlineEntry entry in entries) {
            topLevel.Add(CreateNode(entry, outlineRootId, ref nextObjectId));
        }
        foreach (PdfOutlineNode node in EnumerateNodes(topLevel)) {
            if (node.PageIndex.HasValue
                && (node.PageIndex.Value < 0 || node.PageIndex.Value >= pageObjects.Count)) {
                throw new InvalidOperationException("Закладка ссылается на несуществующую страницу PDF.");
            }
        }

        using var update = new MemoryStream();
        var offsets = new Dictionary<int, XrefEntry>();
        WriteObject(
            update,
            offsets,
            fileLength,
            outlineRootId,
            0,
            BuildRootOutline(topLevel));
        WriteNodeObjects(update, offsets, fileLength, topLevel, pageObjects);

        string catalog = UpdateCatalogDictionary(catalogDictionary, outlineRootId);
        WriteObject(
            update,
            offsets,
            fileLength,
            xref.RootObject,
            xref.RootGeneration,
            catalog);

        long xrefOffset = fileLength + update.Length;
        WriteXrefAndTrailer(
            update,
            offsets,
            xref,
            startXref,
            nextObjectId,
            xrefOffset);

        cancellationToken.ThrowIfCancellationRequested();
        source.Position = 0;
        CopyWithCancellation(source, output, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        output.Write(update.GetBuffer(), 0, checked((int)update.Length));
    }

    private static void CopyWithCancellation(
        Stream source,
        Stream destination,
        CancellationToken cancellationToken) {

        byte[] buffer = new byte[81920];
        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(buffer, 0, buffer.Length);
            if (read == 0) {
                return;
            }
            destination.Write(buffer, 0, read);
        }
    }

    private static PdfOutlineNode CreateNode(
        PdfOutlineEntry entry,
        int parentId,
        ref int nextObjectId) {

        var node = new PdfOutlineNode(
            nextObjectId++,
            entry.Title,
            entry.PageIndex,
            entry.Uri,
            parentId);
        foreach (PdfOutlineEntry child in entry.Children) {
            node.Children.Add(CreateNode(child, node.ObjectId, ref nextObjectId));
        }
        return node;
    }

    private static IEnumerable<PdfOutlineNode> EnumerateNodes(IEnumerable<PdfOutlineNode> nodes) {
        foreach (PdfOutlineNode node in nodes) {
            yield return node;
            foreach (PdfOutlineNode child in EnumerateNodes(node.Children)) {
                yield return child;
            }
        }
    }

    private static string BuildRootOutline(IReadOnlyList<PdfOutlineNode> topLevel) {
        var builder = new StringBuilder("<< /Type /Outlines");
        if (topLevel.Count != 0) {
            builder.Append(" /First ").Append(topLevel[0].ObjectId.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
            builder.Append(" /Last ").Append(topLevel[^1].ObjectId.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
            builder.Append(" /Count ").Append(CountDescendants(topLevel).ToString(CultureInfo.InvariantCulture));
        }
        builder.Append(" >>");
        return builder.ToString();
    }

    private static void WriteNodeObjects(
        Stream update,
        Dictionary<int, XrefEntry> offsets,
        long baseLength,
        IReadOnlyList<PdfOutlineNode> siblings,
        IReadOnlyList<int> pageObjects) {

        for (int i = 0; i < siblings.Count; i++) {
            PdfOutlineNode node = siblings[i];
            int? previous = i > 0 ? siblings[i - 1].ObjectId : null;
            int? next = i + 1 < siblings.Count ? siblings[i + 1].ObjectId : null;
            WriteObject(
                update,
                offsets,
                baseLength,
                node.ObjectId,
                0,
                BuildNodeDictionary(node, previous, next, pageObjects));
            if (node.Children.Count != 0) {
                WriteNodeObjects(update, offsets, baseLength, node.Children, pageObjects);
            }
        }
    }

    private static string BuildNodeDictionary(
        PdfOutlineNode node,
        int? previousId,
        int? nextId,
        IReadOnlyList<int> pageObjects) {

        var builder = new StringBuilder("<< /Title ");
        builder.Append(EncodeUnicodeString(node.Title));
        builder.Append(" /Parent ").Append(node.ParentId.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
        if (previousId.HasValue) {
            builder.Append(" /Prev ").Append(previousId.Value.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
        }
        if (nextId.HasValue) {
            builder.Append(" /Next ").Append(nextId.Value.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
        }
        if (node.Children.Count != 0) {
            builder.Append(" /First ").Append(node.Children[0].ObjectId.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
            builder.Append(" /Last ").Append(node.Children[^1].ObjectId.ToString(CultureInfo.InvariantCulture)).Append(" 0 R");
            builder.Append(" /Count ").Append(CountDescendants(node.Children).ToString(CultureInfo.InvariantCulture));
        }
        if (node.PageIndex.HasValue) {
            builder.Append(" /Dest [")
                .Append(pageObjects[node.PageIndex.Value].ToString(CultureInfo.InvariantCulture))
                .Append(" 0 R /Fit]");
        } else if (!string.IsNullOrEmpty(node.Uri)) {
            builder.Append(" /A << /S /URI /URI ").Append(EncodeLiteralString(node.Uri!)).Append(" >>");
        }
        builder.Append(" >>");
        return builder.ToString();
    }

    private static int CountDescendants(IEnumerable<PdfOutlineNode> nodes) {
        int count = 0;
        foreach (PdfOutlineNode node in nodes) {
            count += 1 + CountDescendants(node.Children);
        }
        return count;
    }

    private static string EncodeUnicodeString(string value) {
        byte[] bytes = Encoding.BigEndianUnicode.GetBytes(value ?? "");
        var builder = new StringBuilder(bytes.Length * 2 + 8);
        builder.Append("<FEFF");
        foreach (byte valueByte in bytes) {
            builder.Append(valueByte.ToString("X2", CultureInfo.InvariantCulture));
        }
        builder.Append('>');
        return builder.ToString();
    }

    private static string EncodeLiteralString(string value) {
        var builder = new StringBuilder("(");
        foreach (byte valueByte in Encoding.UTF8.GetBytes(value ?? "")) {
            char character = (char)valueByte;
            if (character == '\\' || character == '(' || character == ')') {
                builder.Append('\\').Append(character);
            } else if (valueByte >= 0x20 && valueByte <= 0x7E) {
                builder.Append(character);
            } else {
                builder.Append('\\')
                    .Append(Convert.ToString(valueByte, 8).PadLeft(3, '0'));
            }
        }
        builder.Append(')');
        return builder.ToString();
    }

    private static string UpdateCatalogDictionary(string catalogDictionary, int outlineRootId) {
        string inner = catalogDictionary.Substring(2, catalogDictionary.Length - 4);
        inner = Regex.Replace(inner, @"/Outlines\s+\d+\s+\d+\s+R", "");
        inner = Regex.Replace(inner, @"/PageMode\s*/\w+", "");
        return "<< "
            + inner.Trim()
            + " /Outlines " + outlineRootId.ToString(CultureInfo.InvariantCulture) + " 0 R"
            + " /PageMode /UseOutlines >>";
    }

    private static void WriteObject(
        Stream update,
        Dictionary<int, XrefEntry> offsets,
        long baseLength,
        int objectId,
        int generation,
        string dictionary) {

        update.WriteByte((byte)'\n');
        long offset = baseLength + update.Position;
        string text = objectId.ToString(CultureInfo.InvariantCulture)
            + " " + generation.ToString(CultureInfo.InvariantCulture)
            + " obj\n" + dictionary + "\nendobj\n";
        byte[] bytes = Encoding.Latin1.GetBytes(text);
        update.Write(bytes, 0, bytes.Length);
        offsets[objectId] = new XrefEntry(offset, generation);
    }

    private static void WriteXrefAndTrailer(
        MemoryStream update,
        IReadOnlyDictionary<int, XrefEntry> entries,
        XrefInfo xref,
        long previousXref,
        int newSize,
        long xrefOffset) {

        var builder = new StringBuilder("xref\n");
        int[] ids = entries.Keys.OrderBy(id => id).ToArray();
        int index = 0;
        while (index < ids.Length) {
            int start = ids[index];
            int end = index;
            while (end + 1 < ids.Length && ids[end + 1] == ids[end] + 1) {
                end++;
            }
            int count = end - index + 1;
            builder.Append(start.ToString(CultureInfo.InvariantCulture))
                .Append(' ')
                .Append(count.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
            for (int i = index; i <= end; i++) {
                XrefEntry entry = entries[ids[i]];
                builder.Append(entry.Offset.ToString("0000000000", CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(entry.Generation.ToString("00000", CultureInfo.InvariantCulture))
                    .Append(" n \n");
            }
            index = end + 1;
        }

        string trailerInner = xref.TrailerDictionary.Substring(
            2,
            xref.TrailerDictionary.Length - 4);
        trailerInner = Regex.Replace(trailerInner, @"/Size\s+\d+", "");
        trailerInner = PrevRegex.Replace(trailerInner, "");
        builder.Append("trailer\n<< ")
            .Append(trailerInner.Trim())
            .Append(" /Size ").Append(newSize.ToString(CultureInfo.InvariantCulture))
            .Append(" /Prev ").Append(previousXref.ToString(CultureInfo.InvariantCulture))
            .Append(" >>\nstartxref\n")
            .Append(xrefOffset.ToString(CultureInfo.InvariantCulture))
            .Append("\n%%EOF\n");
        byte[] bytes = Encoding.Latin1.GetBytes(builder.ToString());
        update.Write(bytes, 0, bytes.Length);
    }

    private static long FindStartXref(FileStream source) {
        int tailLength = (int)Math.Min(source.Length, 4096);
        if (tailLength <= 0) {
            throw new InvalidOperationException("PDF-документ пуст.");
        }
        source.Position = source.Length - tailLength;
        byte[] tail = ReadExactly(source, tailLength);
        string text = Encoding.Latin1.GetString(tail);
        int index = text.LastIndexOf("startxref", StringComparison.Ordinal);
        if (index < 0) {
            throw new InvalidOperationException("Не удалось найти таблицу ссылок PDF.");
        }
        int position = index + "startxref".Length;
        SkipWhitespace(text, ref position);
        string token = ReadToken(text, ref position);
        if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long offset)) {
            throw new InvalidOperationException("Некорректный указатель таблицы ссылок PDF.");
        }
        return offset;
    }

    private static XrefInfo ReadXref(FileStream source, long xrefOffset, long fileLength) {
        if (xrefOffset < 0 || xrefOffset >= fileLength) {
            throw new InvalidOperationException("Некорректный указатель таблицы ссылок PDF.");
        }
        long remaining = Math.Min(fileLength - xrefOffset, 64L * 1024 * 1024);
        source.Position = xrefOffset;
        string text = Encoding.Latin1.GetString(ReadExactly(source, checked((int)remaining)));
        int position = 0;
        SkipWhitespace(text, ref position);
        if (!StartsWith(text, position, "xref")) {
            throw new NotSupportedException("Поддерживаются только PDF с классической таблицей ссылок.");
        }
        position += "xref".Length;
        var offsets = new Dictionary<int, long>();
        while (true) {
            SkipWhitespace(text, ref position);
            if (StartsWith(text, position, "trailer")) {
                position += "trailer".Length;
                break;
            }
            int first = ReadInt(text, ref position);
            int count = ReadInt(text, ref position);
            for (int i = 0; i < count; i++) {
                long entryOffset = ReadLong(text, ref position);
                ReadInt(text, ref position);
                string type = ReadToken(text, ref position);
                if (type == "n") {
                    offsets[first + i] = entryOffset;
                }
            }
        }
        SkipWhitespace(text, ref position);
        int dictionaryStart = text.IndexOf("<<", position, StringComparison.Ordinal);
        if (dictionaryStart < 0) {
            throw new InvalidOperationException("Не удалось найти словарь trailer PDF.");
        }
        int dictionaryEnd = FindDictionaryEnd(text, dictionaryStart);
        string trailerDictionary = text.Substring(
            dictionaryStart,
            dictionaryEnd - dictionaryStart);
        Match rootMatch = RootRefRegex.Match(trailerDictionary);
        Match sizeMatch = SizeRegex.Match(trailerDictionary);
        if (!rootMatch.Success || !sizeMatch.Success) {
            throw new InvalidOperationException("Словарь trailer PDF не содержит ссылку на корневой объект.");
        }
        return new XrefInfo(
            int.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(rootMatch.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(rootMatch.Groups[2].Value, CultureInfo.InvariantCulture),
            offsets,
            trailerDictionary);
    }

    private static string ReadObjectDictionary(FileStream source, long offset) {
        string text = ReadTextUntil(source, offset, "endobj");
        int objectKeyword = text.IndexOf("obj", StringComparison.Ordinal);
        if (objectKeyword < 0) {
            throw new InvalidOperationException("Некорректный объект PDF.");
        }
        int dictionaryStart = text.IndexOf("<<", objectKeyword + 3, StringComparison.Ordinal);
        if (dictionaryStart < 0) {
            throw new InvalidOperationException("Объект PDF не содержит словарь.");
        }
        int dictionaryEnd = FindDictionaryEnd(text, dictionaryStart);
        return text.Substring(dictionaryStart, dictionaryEnd - dictionaryStart);
    }

    private static string ReadTextUntil(FileStream source, long offset, string terminator) {
        source.Position = offset;
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true) {
            int read = source.Read(chunk, 0, chunk.Length);
            if (read <= 0) {
                break;
            }
            buffer.Write(chunk, 0, read);
            string text = Encoding.Latin1.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
            if (text.IndexOf(terminator, StringComparison.Ordinal) >= 0) {
                return text;
            }
            if (buffer.Length > 16 * 1024 * 1024) {
                throw new InvalidOperationException("Объект PDF слишком велик.");
            }
        }
        return Encoding.Latin1.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    private static void CollectPageObjects(
        FileStream source,
        XrefInfo xref,
        int objectId,
        List<int> pages,
        HashSet<int> visited) {

        if (!visited.Add(objectId)) {
            throw new InvalidOperationException("Циклическая ссылка в дереве страниц PDF.");
        }
        string dictionary = ReadObjectDictionary(source, xref.GetOffset(objectId));
        if (TypePagesRegex.IsMatch(dictionary)) {
            Match kidsMatch = KidsRegex.Match(dictionary);
            if (!kidsMatch.Success) {
                throw new InvalidOperationException("Узел страниц PDF не содержит списка дочерних страниц.");
            }
            foreach (Match reference in ReferenceRegex.Matches(kidsMatch.Groups["kids"].Value)) {
                int childId = int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture);
                CollectPageObjects(source, xref, childId, pages, visited);
            }
        } else if (TypePageRegex.IsMatch(dictionary)) {
            pages.Add(objectId);
        } else {
            throw new InvalidOperationException("Некорректный объект дерева страниц PDF.");
        }
    }

    private static int FindDictionaryEnd(string text, int start) {
        if (start + 1 >= text.Length || text[start] != '<' || text[start + 1] != '<') {
            throw new InvalidOperationException("Некорректный словарь PDF.");
        }
        int depth = 1;
        int index = start + 2;
        while (index < text.Length) {
            char character = text[index];
            if (character == '(') {
                index = SkipLiteralString(text, index);
            } else if (character == '%') {
                while (index < text.Length && text[index] != '\n' && text[index] != '\r') {
                    index++;
                }
            } else if (character == '<' && index + 1 < text.Length && text[index + 1] == '<') {
                depth++;
                index += 2;
            } else if (character == '>' && index + 1 < text.Length && text[index + 1] == '>') {
                depth--;
                index += 2;
                if (depth == 0) {
                    return index;
                }
            } else if (character == '<') {
                index++;
                while (index < text.Length && text[index] != '>') {
                    index++;
                }
                index++;
            } else {
                index++;
            }
        }
        throw new InvalidOperationException("Незавершённый словарь PDF.");
    }

    private static int SkipLiteralString(string text, int start) {
        int index = start + 1;
        int depth = 1;
        while (index < text.Length) {
            char character = text[index];
            if (character == '\\') {
                index += 2;
                continue;
            }
            if (character == '(') {
                depth++;
            } else if (character == ')') {
                depth--;
                if (depth == 0) {
                    return index + 1;
                }
            }
            index++;
        }
        throw new InvalidOperationException("Незавершённая строка PDF.");
    }

    private static bool StartsWith(string text, int position, string value) {
        return position + value.Length <= text.Length
            && string.CompareOrdinal(text, position, value, 0, value.Length) == 0;
    }

    private static void SkipWhitespace(string text, ref int position) {
        while (position < text.Length && IsWhitespace(text[position])) {
            position++;
        }
    }

    private static bool IsWhitespace(char character) {
        return character == '\0'
            || character == '\t'
            || character == '\n'
            || character == '\f'
            || character == '\r'
            || character == ' ';
    }

    private static string ReadToken(string text, ref int position) {
        SkipWhitespace(text, ref position);
        int start = position;
        while (position < text.Length && !IsWhitespace(text[position])) {
            position++;
        }
        if (start == position) {
            throw new InvalidOperationException("Некорректный токен PDF.");
        }
        return text.Substring(start, position - start);
    }

    private static int ReadInt(string text, ref int position) {
        string token = ReadToken(text, ref position);
        if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) {
            throw new InvalidOperationException("Некорректное число в PDF.");
        }
        return value;
    }

    private static long ReadLong(string text, ref int position) {
        string token = ReadToken(text, ref position);
        if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long value)) {
            throw new InvalidOperationException("Некорректное число в PDF.");
        }
        return value;
    }

    private static byte[] ReadExactly(FileStream source, int count) {
        var buffer = new byte[count];
        int total = 0;
        while (total < count) {
            int read = source.Read(buffer, total, count - total);
            if (read <= 0) {
                break;
            }
            total += read;
        }
        if (total != count) {
            Array.Resize(ref buffer, total);
        }
        return buffer;
    }

    private sealed record XrefEntry(long Offset, int Generation);

    private sealed class XrefInfo {

        public XrefInfo(
            int size,
            int rootObject,
            int rootGeneration,
            IReadOnlyDictionary<int, long> offsets,
            string trailerDictionary) {

            this.Size = size;
            this.RootObject = rootObject;
            this.RootGeneration = rootGeneration;
            this.Offsets = offsets;
            this.TrailerDictionary = trailerDictionary;
        }

        public int Size { get; }

        public int RootObject { get; }

        public int RootGeneration { get; }

        public IReadOnlyDictionary<int, long> Offsets { get; }

        public string TrailerDictionary { get; }

        public long GetOffset(int objectId) {
            if (!this.Offsets.TryGetValue(objectId, out long offset)) {
                throw new InvalidOperationException(
                    "Объект PDF не найден: " + objectId.ToString(CultureInfo.InvariantCulture));
            }
            return offset;
        }
    }

    private sealed class PdfOutlineNode {

        public PdfOutlineNode(
            int objectId,
            string title,
            int? pageIndex,
            string? uri,
            int parentId) {

            this.ObjectId = objectId;
            this.Title = title;
            this.PageIndex = pageIndex;
            this.Uri = uri;
            this.ParentId = parentId;
        }

        public int ObjectId { get; }

        public string Title { get; }

        public int? PageIndex { get; }

        public string? Uri { get; }

        public int ParentId { get; }

        public List<PdfOutlineNode> Children { get; } = new();
    }
}
