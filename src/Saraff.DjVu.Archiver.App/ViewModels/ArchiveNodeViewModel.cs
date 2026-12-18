using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class ArchiveNodeViewModel : ObservableObject {

    [ObservableProperty]
    private bool isDropTarget;

    [ObservableProperty]
    private bool isExpanded;

    public ArchiveNodeViewModel(ArchiveNode node, ISet<string>? expandedPaths = null) {
        this.Node = node;
        this.Name = node.Name;
        this.Path = node.Path;
        this.IsFolder = node.Kind == ArchiveNodeKind.Folder;
        this.KindLabel = Loc.T(this.IsFolder ? "Properties.KindFolder" : "Properties.KindPage");
        this.PageIndex = (node as ArchivePage)?.PageIndex ?? -1;
        this.IsExpanded = this.IsFolder && expandedPaths != null && expandedPaths.Contains(this.Path);
        this.Children = new ObservableCollection<ArchiveNodeViewModel>();
        if (node is ArchiveFolder folder) {
            foreach (ArchiveNode child in folder.Children) {
                this.Children.Add(new ArchiveNodeViewModel(child, expandedPaths));
            }
        }
    }

    public ArchiveNode Node { get; }

    public string Name { get; }

    public string Path { get; }

    public bool IsFolder { get; }

    public string KindLabel { get; }

    public int PageIndex { get; }

    public ObservableCollection<ArchiveNodeViewModel> Children { get; }

    public string PageLabel => this.PageIndex >= 0
        ? "#" + (this.PageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
        : "";
}
