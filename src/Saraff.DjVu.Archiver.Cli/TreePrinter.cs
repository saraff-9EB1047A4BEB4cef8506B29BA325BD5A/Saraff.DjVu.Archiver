using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Cli;

internal static class TreePrinter {

    public static void Print(ArchiveTree tree, string rootLabel, TextWriter writer) {
        writer.WriteLine(rootLabel);
        PrintChildren(tree.Root, "", writer);
    }

    private static void PrintChildren(ArchiveFolder folder, string indent, TextWriter writer) {
        for (int i = 0; i < folder.Children.Count; i++) {
            ArchiveNode node = folder.Children[i];
            bool last = i == folder.Children.Count - 1;
            string connector = last ? "└── " : "├── ";
            writer.WriteLine(indent + connector + Format(node));
            if (node is ArchiveFolder childFolder) {
                PrintChildren(childFolder, indent + (last ? "    " : "│   "), writer);
            }
        }
    }

    private static string Format(ArchiveNode node) {
        if (node is ArchiveFolder folder) {
            int pages = CountPages(folder);
            return folder.Name + "/  (" + pages + " стр.)";
        }
        var page = (ArchivePage)node;
        return page.Name + "  [#" + (page.PageIndex + 1) + "]";
    }

    private static int CountPages(ArchiveFolder folder) {
        int count = 0;
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchivePage) {
                count++;
            } else if (child is ArchiveFolder nested) {
                count += CountPages(nested);
            }
        }
        return count;
    }
}
