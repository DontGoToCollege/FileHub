using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using FileHub.Core.Search;
using FileHub.Core.Shell;

namespace FileHub.UI.Tools;

/// <summary>Every name that's taken at the target, in one list: size and date of both files, and replace, skip or keep both for each or for all.</summary>
public sealed class FileClashWindow : Window
{
    /// <summary>One clash with its answer as the list's drop-down has it.</summary>
    public sealed class Line(FileClash c) : FileHub.UI.Common.ObservableObject
    {
        private const string ReplaceIt = "Replace", SkipIt = "Skip", Both = "Keep both";
        public FileClash Clash { get; } = c;
        public string Name => Path.GetFileName(Clash.From);
        public string From => Clash.From;
        public string New => Says(Clash.IsFolder, Clash.Size, Clash.Written) + (Clash.IsFolder || Clash.OldIsFolder || Clash.Written == Clash.OldWritten ? "" : Clash.Written > Clash.OldWritten ? " (newer)" : " (older)");
        public string Old => Says(Clash.OldIsFolder, Clash.OldSize, Clash.OldWritten);
        public IReadOnlyList<string> Choices { get; } = c.CanReplace ? new[] { ReplaceIt, SkipIt, Both } : new[] { SkipIt, Both };
        public string Choice
        {
            get => Clash.Answer switch { ClashAnswer.Replace => ReplaceIt, ClashAnswer.KeepBoth => Both, _ => SkipIt };
            set { Clash.Answer = value == ReplaceIt && Clash.CanReplace ? ClashAnswer.Replace : value == Both ? ClashAnswer.KeepBoth : ClashAnswer.Skip; OnPropertyChanged(nameof(Choice)); }
        }
        private static string Says(bool folder, long size, DateTime utc) => folder ? "Folder" : $"{SizeRange.Format(size)}, {utc.ToLocalTime():g}";
    }

    private bool _ok;

    private FileClashWindow(List<FileClash> clashes)
    {
        Title = clashes.Count == 1 ? "That name is taken" : $"{clashes.Count:N0} names are taken";
        FileReportWindow.Dress(this);
        Width = 880; Height = Math.Min(660, 260 + clashes.Count * 40); MinWidth = 600; MinHeight = 300;
        var lines = clashes.Select(c => new Line(c)).ToList();

        var grid = new GridView();
        void Column(string head, string path, double width)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            text.SetBinding(ToolTipProperty, new Binding(nameof(Line.From)) { Mode = BindingMode.OneWay });
            grid.Columns.Add(new GridViewColumn { Header = head, Width = width, CellTemplate = new DataTemplate { VisualTree = text } });
        }
        Column("Name", nameof(Line.Name), 230);
        Column("New one", nameof(Line.New), 240);
        Column("There now", nameof(Line.Old), 200);
        var pick = new FrameworkElementFactory(typeof(ComboBox));
        pick.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(Line.Choices)) { Mode = BindingMode.OneWay });
        pick.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(Line.Choice)) { Mode = BindingMode.TwoWay });
        pick.SetValue(WidthProperty, 110.0);
        grid.Columns.Add(new GridViewColumn { Header = "Do", Width = 125, CellTemplate = new DataTemplate { VisualTree = pick } });
        var list = new ListView { View = grid, ItemsSource = lines };
        list.SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        list.SetResourceReference(ForegroundProperty, "TextBrush");
        VirtualizingPanel.SetIsVirtualizing(list, true);
        // Windows' own GridView row is a pale highlight under the theme's light text; a Line has no Opacity for the file list's binding.
        list.ItemContainerStyle = new Style(typeof(ListViewItem), (Style)FindResource("DetailsItemStyle")) { Setters = { new Setter(OpacityProperty, 1.0) } };

        Button Make(string name, string says, Action click)
        {
            var b = new Button { Name = name, Content = says, MinWidth = 90, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => click();
            return b;
        }
        void All(string choice) => lines.ForEach(l => l.Choice = choice);
        var all = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        all.Children.Add(new TextBlock { Text = "For all:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        all.Children.Add(Make("ClashReplaceAll", "Replace", () => All("Replace")));
        all.Children.Add(Make("ClashSkipAll", "Skip", () => All("Skip")));
        all.Children.Add(Make("ClashBothAll", "Keep both", () => All("Keep both")));
        var ok = Make("ClashOk", "Continue", () => { _ok = true; Close(); }); ok.IsDefault = true;
        var cancel = Make("ClashCancel", "Cancel", Close); cancel.IsCancel = true; cancel.Margin = default;
        var end = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { ok, cancel } };
        var note = new TextBlock { Text = "A replaced file goes to the Recycle Bin once the new one is checked and ready beside it.", Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(all, Dock.Top); DockPanel.SetDock(end, Dock.Bottom); DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(all); root.Children.Add(end); root.Children.Add(note); root.Children.Add(list);
        Content = root;
    }

    /// <summary>Fills in the answers (Skip until one is picked); false when it was cancelled or closed.</summary>
    public static bool Ask(IntPtr owner, List<FileClash> clashes)
    {
        var w = new FileClashWindow(clashes);
        FileReportWindow.Wait(w, owner);
        return w._ok;
    }
}
