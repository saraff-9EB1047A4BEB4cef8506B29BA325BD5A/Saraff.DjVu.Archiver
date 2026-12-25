using System;
using System.Collections.Generic;
using System.IO;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

internal static class MountTreeBuilder {

    public static MountNode Build(
        ArchiveInfo info,
        MountOptions options,
        DateTimeOffset archiveModifiedUtc,
        Dictionary<string, MountNode> nodes) {

        int nextIndex = 1;
        var root = new MountNode(
            "",
            "",
            null,
            true,
            info.Tree.Root,
            nextIndex++,
            archiveModifiedUtc);
        nodes[root.Path] = root;
        BuildFolder(root, info.Tree.Root, options, archiveModifiedUtc, nodes, ref nextIndex);
        return root;
    }

    private static void BuildFolder(
        MountNode parent,
        ArchiveFolder folder,
        MountOptions options,
        DateTimeOffset archiveModifiedUtc,
        Dictionary<string, MountNode> nodes,
        ref int nextIndex) {

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchiveFolder childFolder) {
                string name = VfsNameSanitizer.MakeUnique(
                    VfsNameSanitizer.Sanitize(childFolder.Name),
                    usedNames);
                string path = CombinePath(parent.Path, name);
                var node = new MountNode(
                    name,
                    path,
                    parent,
                    true,
                    childFolder,
                    nextIndex++,
                    archiveModifiedUtc);
                parent.AddChild(node);
                nodes[path] = node;
                BuildFolder(node, childFolder, options, archiveModifiedUtc, nodes, ref nextIndex);
            } else if (child is ArchivePage page) {
                (string rawName, MountContentSpec content) = DescribePage(page, options);
                string name = VfsNameSanitizer.MakeUnique(
                    VfsNameSanitizer.Sanitize(rawName),
                    usedNames);
                string path = CombinePath(parent.Path, name);
                var node = new MountNode(
                    name,
                    path,
                    parent,
                    false,
                    page,
                    nextIndex++,
                    page.SourceModifiedUtc ?? archiveModifiedUtc) {
                    Content = content,
                };
                parent.AddChild(node);
                nodes[path] = node;
            }
        }
    }

    private static (string Name, MountContentSpec Content) DescribePage(ArchivePage page, MountOptions options) {
        switch (options.View) {
            case MountView.DjVu:
                return (
                    EndsWithDjVu(page.Name) ? page.Name : page.Name + ".djvu",
                    new MountContentSpec(true, null, 0));

            case MountView.Rendered: {
                MountImageFormat format = options.Format
                    ?? throw new InvalidOperationException("A raster format is required for the rendered view.");
                string stem = Path.GetFileNameWithoutExtension(page.Name);
                if (string.IsNullOrWhiteSpace(stem)) {
                    stem = page.Name;
                }
                return (
                    stem + format.Extension(),
                    new MountContentSpec(false, format, options.Dpi ?? 0));
            }

            case MountView.Original: {
                string extension = Path.GetExtension(page.Name);
                string name = page.Name;
                if (string.IsNullOrEmpty(extension)
                    && !string.IsNullOrWhiteSpace(page.OriginalExtension)) {
                    extension = page.OriginalExtension!;
                    name = page.Name + extension;
                }
                if (MountImageFormatExtensions.TryFromExtension(extension, out MountImageFormat imageFormat)) {
                    return (
                        name,
                        new MountContentSpec(false, imageFormat, options.Dpi ?? 0));
                }
                if (IsDjVuExtension(extension)) {
                    return (name, new MountContentSpec(true, null, 0));
                }
                string originalStem = Path.GetFileNameWithoutExtension(name);
                if (string.IsNullOrWhiteSpace(originalStem)) {
                    originalStem = page.Name;
                }
                return (originalStem + ".djvu", new MountContentSpec(true, null, 0));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    private static bool EndsWithDjVu(string name) {
        return IsDjVuExtension(Path.GetExtension(name));
    }

    private static bool IsDjVuExtension(string? extension) {
        return string.Equals(extension, ".djvu", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".djv", StringComparison.OrdinalIgnoreCase);
    }

    private static string CombinePath(string parent, string name) {
        return string.IsNullOrEmpty(parent) ? name : parent + "/" + name;
    }
}
