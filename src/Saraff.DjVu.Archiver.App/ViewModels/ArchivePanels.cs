using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed class PropertyItemViewModel {

    public PropertyItemViewModel(string name, string value, bool isHeader = false) {
        this.Name = name;
        this.Value = value;
        this.IsHeader = isHeader;
    }

    public string Name { get; }

    public string Value { get; }

    public bool IsHeader { get; }
}

public sealed class OutlineItemViewModel {

    public OutlineItemViewModel(DjVuBookmark bookmark) {
        this.Title = bookmark.Title;
        this.Target = bookmark.Target;
        this.PageNumber = bookmark.PageNumber;
        this.Children = new ObservableCollection<OutlineItemViewModel>();
        foreach (DjVuBookmark child in bookmark.Children) {
            this.Children.Add(new OutlineItemViewModel(child));
        }
    }

    public string Title { get; }

    public string Target { get; }

    public int? PageNumber { get; }

    public ObservableCollection<OutlineItemViewModel> Children { get; }

    public bool IsExpanded { get; set; } = true;

    public string TargetLabel => this.PageNumber.HasValue
        ? "#" + this.PageNumber.Value.ToString(CultureInfo.InvariantCulture)
        : this.Target;
}
